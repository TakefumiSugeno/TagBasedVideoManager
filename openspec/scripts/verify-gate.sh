#!/usr/bin/env bash
# =============================================================================
# openspec-kit/scripts/verify-gate.sh
#   OpenSpec SDD/TDD ワークフローのフェーズゲート（完了基準 / Definition of Done）を
#   機械的に検証する（Bash 版: Linux / macOS / Git Bash / WSL 対応）。
#
# 使い方:
#   ./openspec/scripts/verify-gate.sh --gate pre-propose
#   ./openspec/scripts/verify-gate.sh --gate propose --change-name <name> [--level L2]
#   ./openspec/scripts/verify-gate.sh --gate apply   --change-name <name>
#   ./openspec/scripts/verify-gate.sh --gate archive --change-name <name> [--evidence-dir <dir>]
#   ※ PowerShell 版と同じ引数名（-Gate, -ChangeName, -Level, -TargetPath, -BaseBranch, -EvidenceDir, -SkipGitCheck）も指定可能
# =============================================================================
set -euo pipefail

GATE=""
CHANGE_NAME=""
LEVEL=""
TARGET_PATH="."
BASE_BRANCH="develop"
EVIDENCE_DIR=""
SKIP_GIT_CHECK=0

FAILURES=0
TMP_DIR=""

trap '[[ -n "${TMP_DIR:-}" ]] && rm -rf "$TMP_DIR" 2>/dev/null || true' EXIT INT TERM

ensure_tmp_dir() {
    if [[ -z "$TMP_DIR" ]]; then
        TMP_DIR="$(mktemp -d)"
    fi
}

pass() {
    echo "  [PASS] $1"
}

fail() {
    echo "  [FAIL] $1"
    FAILURES=$((FAILURES + 1))
}

warn() {
    echo "  [WARN] $1"
}

usage() {
    cat <<'EOF'
Usage:
  verify-gate.sh --gate <pre-propose|propose|apply|archive> [--change-name <name>] [options]

Options:
  -g, --gate, -Gate <gate>                  検証ゲート（pre-propose | propose | apply | archive）
  -c, --change-name, -ChangeName <name>     対象の OpenSpec change 名（pre-propose 以外は必須）
  -l, --level, -Level <L1|L2|L3>            適用規模レベル（省略時は自動判定、既定: L2）
  -t, --target-path, -TargetPath <path>     プロジェクトルートパス（既定: .）
  -b, --base-branch, -BaseBranch <branch>   ベースブランチ名（既定: develop）
  -e, --evidence-dir, -EvidenceDir <dir>    テストエビデンス出力先（省略時は自動解決）
      --skip-git-check, -SkipGitCheck       Git ブランチ・未コミット変更の検証をスキップ
  -h, --help                                このヘルプを表示
EOF
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        -g|--gate|-Gate)
            GATE="${2:-}"; shift 2 ;;
        -c|--change-name|-ChangeName)
            CHANGE_NAME="${2:-}"; shift 2 ;;
        -l|--level|-Level)
            LEVEL="${2:-}"; shift 2 ;;
        -t|--target-path|-TargetPath)
            TARGET_PATH="${2:-}"; shift 2 ;;
        -b|--base-branch|-BaseBranch)
            BASE_BRANCH="${2:-}"; shift 2 ;;
        -e|--evidence-dir|-EvidenceDir)
            EVIDENCE_DIR="${2:-}"; shift 2 ;;
        --skip-git-check|-SkipGitCheck)
            SKIP_GIT_CHECK=1; shift ;;
        -h|--help|-Help)
            usage; exit 0 ;;
        *)
            echo "Error: 未知の引数: $1" >&2
            usage >&2
            exit 1 ;;
    esac
done

case "$GATE" in
    pre-propose|propose|apply|archive) ;;
    *)
        echo "Error: --gate (-Gate) には pre-propose | propose | apply | archive のいずれかを指定してください。" >&2
        exit 1 ;;
esac

ROOT="$(cd "$TARGET_PATH" && pwd)"
echo "=== OpenSpec Phase Gate Verification: [$GATE] ==="

# --- ユーティリティ関数 -------------------------------------------------------
STAT_FLAVOR=""
if stat -c '%Y' "$ROOT" >/dev/null 2>&1; then
    STAT_FLAVOR="gnu"
elif stat -f '%m' "$ROOT" >/dev/null 2>&1; then
    STAT_FLAVOR="bsd"
fi

trim_ws() {
    local s="$1"
    s="${s#"${s%%[![:space:]]*}"}"
    s="${s%"${s##*[![:space:]]}"}"
    printf '%s' "$s"
}

get_mtime_epoch() {
    local f="$1"
    if [[ "$STAT_FLAVOR" == "gnu" ]]; then
        stat -c '%Y' "$f" 2>/dev/null
    elif [[ "$STAT_FLAVOR" == "bsd" ]]; then
        stat -f '%m' "$f" 2>/dev/null
    else
        return 1
    fi
}

format_epoch_utc() {
    local ts="$1"
    if date -u -d "@$ts" '+%Y-%m-%dT%H:%M:%SZ' 2>/dev/null; then
        return 0
    else
        date -u -r "$ts" '+%Y-%m-%dT%H:%M:%SZ' 2>/dev/null || echo "$ts"
    fi
}

strip_comments_and_fences_file() {
    local file_path="$1"
    awk '
    BEGIN { in_fence = 0; fence_char = ""; fence_len = 0 }
    {
        gsub(/\r/, "", $0)
        line = $0
        if (!in_fence) {
            if (match(line, /^[[:space:]]*(`{3,}|~{3,})/)) {
                trimmed = line
                sub(/^[[:space:]]+/, "", trimmed)
                fc = substr(trimmed, 1, 1)
                mlen = 0
                while (substr(trimmed, mlen + 1, 1) == fc) mlen++
                rest = substr(trimmed, mlen + 1)
                if (fc == "~" || index(rest, "`") == 0) {
                    in_fence = 1
                    fence_char = fc
                    fence_len = mlen
                    next
                }
            }
            print line
        } else {
            if (match(line, /^[[:space:]]*(`{3,}|~{3,})[[:space:]]*$/)) {
                trimmed = line
                gsub(/^[[:space:]]+|[[:space:]]+$/, "", trimmed)
                fc = substr(trimmed, 1, 1)
                mlen = length(trimmed)
                if (fc == fence_char && mlen >= fence_len) {
                    in_fence = 0
                    fence_char = ""
                    fence_len = 0
                }
            }
        }
    }' "$file_path" | awk '
    BEGIN { in_comment = 0 }
    {
        line = $0
        out = ""
        while (length(line) > 0) {
            if (in_comment) {
                idx = index(line, "-->")
                if (idx == 0) {
                    line = ""
                } else {
                    line = substr(line, idx + 3)
                    in_comment = 0
                }
            } else {
                idx = index(line, "<!--")
                if (idx == 0) {
                    out = out line
                    line = ""
                } else {
                    out = out substr(line, 1, idx - 1)
                    line = substr(line, idx + 4)
                    in_comment = 1
                }
            }
        }
        print out
    }'
}

EV_IS_INVALID=0
EV_ERROR_MSG=""
EV_IS_EXPLICIT=0
EV_RELS=()
EV_FULLS=()
EV_EXCLUDE_RELS=()
EV_EXCLUDE_PREFIXES=()

add_evidence_root() {
    local rel="$1"
    local full="$2"
    rel="${rel//\\//}"
    while [[ "$rel" != "/" && "$rel" == */ ]]; do
        rel="${rel%/}"
    done
    [[ -z "$rel" ]] && rel="."
    local ex_rel=""
    local ex_prefix=""
    if [[ "$rel" != "." ]]; then
        ex_rel="$rel"
        ex_prefix="$rel/"
    fi
    EV_RELS+=("$rel")
    EV_FULLS+=("$full")
    EV_EXCLUDE_RELS+=("$ex_rel")
    EV_EXCLUDE_PREFIXES+=("$ex_prefix")
}

resolve_evidence_dirs() {
    local requested
    requested="$(trim_ws "$EVIDENCE_DIR")"
    local ev_placeholder="{{"'EVIDENCE_DIR}}'
    EV_IS_INVALID=0
    EV_ERROR_MSG=""
    EV_IS_EXPLICIT=0
    EV_RELS=()
    EV_FULLS=()
    EV_EXCLUDE_RELS=()
    EV_EXCLUDE_PREFIXES=()

    if [[ -z "$requested" || "$requested" == "$ev_placeholder" ]]; then
        if [[ -d "$ROOT/test-results" ]]; then
            add_evidence_root "test-results" "$ROOT/test-results"
            return
        fi

        local -a raw_rels=()
        if [[ -d "$ROOT/test/TestResults" ]]; then
            raw_rels+=("test/TestResults")
        fi
        if [[ -d "$ROOT/test" ]]; then
            local sub
            for sub in "$ROOT/test"/*/; do
                [[ -d "${sub}TestResults" ]] || continue
                local bname
                bname="$(basename "${sub%/}")"
                raw_rels+=("test/${bname}/TestResults")
            done
        fi

        if [[ "${#raw_rels[@]}" -gt 0 ]]; then
            local sorted_line
            while IFS= read -r sorted_line; do
                [[ -z "$sorted_line" ]] && continue
                add_evidence_root "$sorted_line" "$ROOT/$sorted_line"
            done < <(printf '%s\n' "${raw_rels[@]}" | LC_ALL=C sort -u)
        fi
        return
    fi

    EV_IS_EXPLICIT=1

    if [[ "$requested" =~ (^|[/\\])\.\.([/\\]|$) ]]; then
        EV_IS_INVALID=1
        EV_ERROR_MSG="不正な --evidence-dir 指定です（'..' を含むパス参照は許可されていません）: $requested"
        return
    fi

    local norm="${requested//\\//}"
    while [[ "$norm" != "/" && "$norm" == */ ]]; do
        norm="${norm%/}"
    done
    while [[ "$norm" == ./* ]]; do
        norm="${norm#./}"
    done
    [[ -z "$norm" ]] && norm="."

    if [[ "$norm" == /* || "$norm" =~ ^[A-Za-z]:/ ]]; then
        local ev_full
        if [[ -d "$norm" ]]; then
            ev_full="$(cd "$norm" && pwd)"
        else
            ev_full="$norm"
        fi
        local root_slash="${ROOT%/}/"
        if [[ "$ev_full" == "$ROOT" ]]; then
            add_evidence_root "." "$ev_full"
        elif [[ "$ev_full" == "$root_slash"* ]]; then
            local ev_rel="${ev_full#"$root_slash"}"
            add_evidence_root "$ev_rel" "$ev_full"
        else
            EV_IS_INVALID=1
            EV_ERROR_MSG="不正な --evidence-dir 指定です（プロジェクトルート外への参照は許可されていません）: $requested"
        fi
    else
        add_evidence_root "$norm" "$ROOT/$norm"
    fi
}

# --- Gate 0: Git ブランチ安全チェック -----------------------------------------
if [[ "$SKIP_GIT_CHECK" -eq 0 && -e "$ROOT/.git" ]]; then
    ensure_tmp_dir
    TMP_BR_OUT="$TMP_DIR/git_branch.out"
    TMP_BR_ERR="$TMP_DIR/git_branch.err"
    br_rc=0
    git -C "$ROOT" branch --show-current >"$TMP_BR_OUT" 2>"$TMP_BR_ERR" || br_rc=$?
    if [[ "$br_rc" -ne 0 ]]; then
        br_err="$(tr '\r\n' '  ' < "$TMP_BR_ERR")"
        br_err="$(trim_ws "$br_err")"
        fail "git branch --show-current の実行に失敗しました（終了コード: ${br_rc}）: ${br_err}"
    else
        BRANCH="$(tr -d '\r\n' < "$TMP_BR_OUT")"
        BRANCH="$(trim_ws "$BRANCH")"
        if [[ -z "$BRANCH" ]]; then
            fail "Git ブランチを特定できません（Detached HEAD の可能性があります）"
        elif [[ "$BRANCH" == "main" || "$BRANCH" == "master" || "$BRANCH" == "develop" || "$BRANCH" == "$BASE_BRANCH" ]]; then
            fail "ベースブランチ '$BRANCH' 上で直接作業しています。feature/<name> または fix/<name> ブランチへ切り替えてください"
        elif [[ ! "$BRANCH" =~ ^(feature|fix|refactor|chore)/.+ ]]; then
            warn "ブランチ名 '$BRANCH' が標準規約（feature/*, fix/*, refactor/*, chore/*）に従っていません"
        else
            pass "トピックブランチ確認: $BRANCH"
        fi
    fi
fi

if [[ "$GATE" == "pre-propose" ]]; then
    if [[ "$FAILURES" -gt 0 ]]; then
        echo "Gate [pre-propose] NG: ${FAILURES} 件の違反があります。"
        exit 1
    fi
    echo "Gate [pre-propose] OK"
    exit 0
fi

# --- ChangeName 必須確認 ------------------------------------------------------
if [[ -z "$CHANGE_NAME" ]]; then
    echo "Error: -Gate $GATE には -ChangeName (--change-name) <name> の指定が必須です。" >&2
    exit 1
fi

CHANGE_DIR="$ROOT/openspec/changes/$CHANGE_NAME"
if [[ ! -d "$CHANGE_DIR" ]]; then
    fail "変更ディレクトリが存在しません: $CHANGE_DIR"
    exit 1
fi

# --- 適用規模レベル（L1/L2/L3）と skip_specs の解決 --------------------------
OPENSPEC_YAML="$CHANGE_DIR/.openspec.yaml"
OPENSPEC_YAML_TEXT=""
if [[ -f "$OPENSPEC_YAML" ]]; then
    OPENSPEC_YAML_TEXT="$(LC_ALL=C awk 'BEGIN{bom=sprintf("%c%c%c",239,187,191)} {if(NR==1 && substr($0,1,3)==bom) $0=substr($0,4); gsub(/\r/,"",$0); print}' "$OPENSPEC_YAML")"
fi

SKIP_SPECS="False"
if [[ -n "$OPENSPEC_YAML_TEXT" ]] && printf '%s\n' "$OPENSPEC_YAML_TEXT" | grep -Eq '^[[:space:]]*skip_specs:[[:space:]]*true([[:space:]]|$)'; then
    SKIP_SPECS="True"
fi

PROPOSAL_PATH="$CHANGE_DIR/proposal.md"
if [[ -z "$LEVEL" ]]; then
    if [[ -n "$OPENSPEC_YAML_TEXT" ]]; then
        DETECTED="$(printf '%s\n' "$OPENSPEC_YAML_TEXT" | sed -nE 's/^[[:space:]]*(x-)?level:[[:space:]]*["'\'']?(L[123])["'\'']?([[:space:]]|#|$).*$/\2/p' | head -n 1)"
        [[ -n "$DETECTED" ]] && LEVEL="$DETECTED"
    fi
    if [[ -z "$LEVEL" && -f "$PROPOSAL_PATH" ]]; then
        DETECTED="$(grep -Eo '\bL[123]\b' "$PROPOSAL_PATH" | head -n 1 || true)"
        [[ -n "$DETECTED" ]] && LEVEL="$DETECTED"
    fi
    [[ -z "$LEVEL" ]] && LEVEL="L2"
fi

echo "  Change: $CHANGE_NAME / Level: $LEVEL / skip_specs: $SKIP_SPECS"

# --- 共通関数: reviews.md の検証 ----------------------------------------------
REV_PARSED_OK=0
REV_BLOCK_COUNT=0
REV_LAST_PHASE=""
REV_LAST_ROLES=""
REV_LAST_LGTM=""
REV_ACTIVE_HOLD_TAGS=""

analyze_reviews_stream() {
    awk '
    function trim(s) {
        gsub(/^[[:space:]]+|[[:space:]]+$/, "", s)
        return s
    }
    function strip_ticks(s) {
        s = trim(s)
        gsub(/^`+|`+$/, "", s)
        return trim(s)
    }
    function extract_roles(raw,    low, s, tok, out, seen_loc, cleaned, n, i, parts) {
        low = tolower(raw)
        s = low
        gsub(/[^a-z0-9_-]+/, " ", s)
        out = ""
        n = split(s, parts, /[[:space:]]+/)
        for (i = 1; i <= n; i++) {
            tok = parts[i]
            if (tok ~ /^(user|se|pg|qa)(-reviewer)?$/) {
                sub(/-reviewer$/, "", tok)
                if (!(tok in seen_loc)) {
                    seen_loc[tok] = 1
                    out = (out == "" ? tok : out " " tok)
                }
            }
        }
        if (out == "") {
            cleaned = strip_ticks(raw)
            if (cleaned != "") {
                sub(/([[:space:]]|\(|\/|,|&|・|\+).*$/, "", cleaned)
                cleaned = tolower(cleaned)
                if (cleaned != "") out = cleaned
            }
        }
        return out
    }
    function add_hold_tags_from_str(str,    s, t, cnt) {
        s = str
        cnt = 0
        while (match(s, /\[HOLD-[0-9][0-9]+\]/)) {
            t = substr(s, RSTART, RLENGTH)
            all_tags[t] = 1
            cnt++
            s = substr(s, RSTART + RLENGTH)
        }
        return cnt
    }
    function flush_issue() {
        if (!in_issue) return
        if (issue_has_hold_policy) {
            if (add_hold_tags_from_str(issue_buf) == 0) {
                missing_hold_count++
            }
        }
        in_issue = 0
        issue_buf = ""
        issue_has_hold_policy = 0
    }
    function flush_free() {
        if (free_has_hold_policy) {
            if (add_hold_tags_from_str(free_buf) == 0) {
                missing_hold_count++
            }
        }
        free_buf = ""
        free_has_hold_policy = 0
    }
    function flush_block() {
        flush_issue()
        flush_free()
        if (blk_saw_phase || blk_saw_role || blk_saw_lgtm) {
            block_count++
            last_phase = blk_phase
            last_roles = blk_roles
            last_lgtm = blk_lgtm
        }
        blk_phase = ""; blk_roles = ""; blk_lgtm = ""
        blk_saw_phase = 0; blk_saw_role = 0; blk_saw_lgtm = 0; blk_has_text = 0
    }
    BEGIN {
        block_count = 0
        last_phase = ""; last_roles = ""; last_lgtm = ""
        last_overall_lgtm = ""; anon_latest_lgtm = ""
        role_count = 0
        missing_hold_count = 0
        blk_phase = ""; blk_roles = ""; blk_lgtm = ""
        blk_saw_phase = 0; blk_saw_role = 0; blk_saw_lgtm = 0; blk_has_text = 0
        in_issue = 0; issue_buf = ""; issue_has_hold_policy = 0
        free_buf = ""; free_has_hold_policy = 0
    }
    {
        line = $0
        low = tolower(line)

        if (line ~ /^#[[:space:]]+/) {
            if (blk_saw_phase || blk_saw_role || blk_saw_lgtm || blk_has_text) {
                flush_block()
            }
        } else if (line ~ /^-[[:space:]]*\*\*フェーズ\*\*:[[:space:]]*/) {
            if (blk_saw_phase || blk_saw_lgtm) {
                flush_block()
            }
            val = line
            sub(/^-[[:space:]]*\*\*フェーズ\*\*:[[:space:]]*/, "", val)
            blk_phase = tolower(strip_ticks(val))
            blk_saw_phase = 1
        } else if (line ~ /^-[[:space:]]*\*\*レビュアー\*\*:[[:space:]]*/) {
            if (blk_saw_role || blk_saw_lgtm) {
                flush_block()
            }
            val = line
            sub(/^-[[:space:]]*\*\*レビュアー\*\*:[[:space:]]*/, "", val)
            blk_roles = extract_roles(val)
            blk_saw_role = 1
            nr = split(blk_roles, rarr, /[[:space:]]+/)
            for (i = 1; i <= nr; i++) {
                r = rarr[i]
                if (r != "") {
                    if (!(r in role_seen)) {
                        role_seen[r] = 1
                        role_order[++role_count] = r
                    }
                    role_latest[r] = "missing"
                }
            }
        } else if (low ~ /^-[[:space:]]*\*\*lgtm\*\*:[[:space:]]*(true|false)([[:space:]]|\(|（|、|。|,|$)/) {
            val = low
            sub(/^-[[:space:]]*\*\*lgtm\*\*:[[:space:]]*/, "", val)
            sub(/[^a-z].*$/, "", val)
            blk_lgtm = val
            blk_saw_lgtm = 1
            last_overall_lgtm = val
            if (blk_roles != "") {
                nr = split(blk_roles, rarr, /[[:space:]]+/)
                for (i = 1; i <= nr; i++) {
                    if (rarr[i] != "") role_latest[rarr[i]] = val
                }
            } else {
                anon_latest_lgtm = val
            }
        }

        # 限定タグ収集（保留指摘欄 / 解消済み保留タグ欄）
        if (line ~ /^-[[:space:]]*\*\*保留指摘(（申し送り）)?\*\*:[[:space:]]*/) {
            add_hold_tags_from_str(line)
        }
        if (line ~ /^-[[:space:]]*\*\*解消済み保留タグ\*\*:[[:space:]]*/) {
            sr = line
            while (match(sr, /\[HOLD-[0-9][0-9]+\]/)) {
                tr = substr(sr, RSTART, RLENGTH)
                resolved_tags[tr] = 1
                sr = substr(sr, RSTART + RLENGTH)
            }
        }

        # 指摘セクション・見出しなし保留の単一パス検証
        is_hold_policy = (line ~ /^-[[:space:]]*\*\*対応方針\*\*:[[:space:]]*保留(とする|扱い|のまま|など)?([[:space:]]|\(|（|、|。|,|$)/)
        is_meta_boundary = (line ~ /^-[[:space:]]*\*\*(内容|対応方針|LGTM|条件付きLGTM|保留指摘(（申し送り）)?|解消済み保留タグ|次のアクション|フェーズ|レビュアー)\*\*:/)

        if (line ~ /^#{3,4}[[:space:]]+指摘/) {
            flush_issue()
            flush_free()
            add_hold_tags_from_str(line)
            in_issue = 1
            issue_buf = line
            issue_has_hold_policy = 0
        } else if (line ~ /^#{1,4}[[:space:]]+/ || line ~ /^---+[[:space:]]*$/) {
            flush_issue()
            flush_free()
        } else if (in_issue) {
            issue_buf = (issue_buf == "" ? line : issue_buf "\n" line)
            if (is_hold_policy) issue_has_hold_policy = 1
        } else {
            if (is_hold_policy) {
                if (free_has_hold_policy) flush_free()
                free_buf = (free_buf == "" ? line : free_buf "\n" line)
                free_has_hold_policy = 1
            } else if (is_meta_boundary) {
                if (free_has_hold_policy) {
                    flush_free()
                } else if (line ~ /^-[[:space:]]*\*\*内容\*\*:/) {
                    free_buf = ""
                }
                free_buf = (free_buf == "" ? line : free_buf "\n" line)
            } else {
                free_buf = (free_buf == "" ? line : free_buf "\n" line)
            }
        }

        if (trim(line) != "") {
            blk_has_text = 1
        }
    }
    END {
        flush_block()
        ng_roles = ""
        ok_roles = ""
        for (i = 1; i <= role_count; i++) {
            r = role_order[i]
            if (role_latest[r] != "true") {
                item = r " (" role_latest[r] ")"
                ng_roles = (ng_roles == "" ? item : ng_roles ", " item)
            }
            ok_roles = (ok_roles == "" ? r : ok_roles ", " r)
        }
        if (role_count > 0 && anon_latest_lgtm != "" && anon_latest_lgtm != "true") {
            item = "未指定ロール (" anon_latest_lgtm ")"
            ng_roles = (ng_roles == "" ? item : ng_roles ", " item)
        }

        n_act = 0
        for (t in all_tags) {
            if (!(t in resolved_tags)) {
                act[++n_act] = t
            }
        }
        for (i = 1; i <= n_act; i++) {
            for (j = i + 1; j <= n_act; j++) {
                if (act[i] > act[j]) {
                    tmp = act[i]; act[i] = act[j]; act[j] = tmp
                }
            }
        }
        act_str = ""
        for (i = 1; i <= n_act; i++) {
            act_str = (act_str == "" ? act[i] : act_str " " act[i])
        }

        print "BLOCK_COUNT=" block_count
        print "LAST_PHASE=" last_phase
        print "LAST_ROLES=" last_roles
        print "LAST_LGTM=" last_lgtm
        print "LAST_OVERALL_LGTM=" last_overall_lgtm
        print "ROLE_COUNT=" role_count
        print "NG_ROLES=" ng_roles
        print "OK_ROLES=" ok_roles
        print "MISSING_HOLD_COUNT=" missing_hold_count
        print "ACTIVE_HOLD_TAGS=" act_str
    }'
}

assert_reviews_valid() {
    local phase_label="$1"
    local reviews_path="$CHANGE_DIR/reviews.md"
    REV_PARSED_OK=0
    if [[ ! -f "$reviews_path" ]]; then
        fail "reviews.md が存在しません（${phase_label} レビューが未実施です）"
        return
    fi

    local clean_rev
    clean_rev="$(strip_comments_and_fences_file "$reviews_path")"

    if printf '%s\n' "$clean_rev" | grep -Fq "✅/❌/⚠️"; then
        fail "reviews.md に未判定のチェックリスト項目（'✅/❌/⚠️'）が残っています"
    elif printf '%s\n' "$clean_rev" | grep -E -q '(:[[:space:]]*|-[[:space:]]*)<(具体的な確認内容|ファイル名|テスト名|実行したコマンド|未記入|指摘内容|対応方針の理由)[^>]*>'; then
        fail "reviews.md に未記入のプレースホルダ（'<...>'）が残っています"
    else
        pass "reviews.md の全レビュー設問・確認項目が記入済み"
    fi

    local parsed
    parsed="$(printf '%s\n' "$clean_rev" | analyze_reviews_stream)"
    local role_count=0 ng_roles="" ok_roles="" last_overall_lgtm="" missing_hold_count=0
    while IFS='=' read -r k v; do
        case "$k" in
            BLOCK_COUNT)        REV_BLOCK_COUNT="$v" ;;
            LAST_PHASE)         REV_LAST_PHASE="$v" ;;
            LAST_ROLES)         REV_LAST_ROLES="$v" ;;
            LAST_LGTM)          REV_LAST_LGTM="$v" ;;
            LAST_OVERALL_LGTM)  last_overall_lgtm="$v" ;;
            ROLE_COUNT)         role_count="$v" ;;
            NG_ROLES)           ng_roles="$v" ;;
            OK_ROLES)           ok_roles="$v" ;;
            MISSING_HOLD_COUNT) missing_hold_count="$v" ;;
            ACTIVE_HOLD_TAGS)   REV_ACTIVE_HOLD_TAGS="$v" ;;
        esac
    done <<< "$parsed"
    REV_PARSED_OK=1

    if [[ "$role_count" -gt 0 ]]; then
        if [[ -n "$ng_roles" ]]; then
            fail "reviews.md の最新判定が LGTM: true ではありません（未解消ロール: ${ng_roles}。該当ロールの再レビューを実施してください）"
        else
            pass "reviews.md ロール別最新レビュー判定: すべて LGTM = true (${ok_roles})"
        fi
    elif [[ -z "$last_overall_lgtm" ]]; then
        fail "reviews.md に '- **LGTM**: true' の判定記録がありません"
    elif [[ "$last_overall_lgtm" != "true" ]]; then
        fail "reviews.md の最新判定が LGTM: true ではありません（現在: $last_overall_lgtm）"
    else
        pass "reviews.md 最新レビュー判定: LGTM = true"
    fi

    if [[ "$missing_hold_count" -gt 0 ]]; then
        fail "保留とした指摘に [HOLD-01] 形式のタグが付与されていません（reviews.md の該当指摘に [HOLD-01] 等を追記してください）"
    else
        pass "保留指摘タグの付与確認"
    fi
}

# --- Gate 1: Propose ゲート ---------------------------------------------------
if [[ "$GATE" == "propose" || "$GATE" == "archive" ]]; then
    if [[ ! -f "$PROPOSAL_PATH" ]]; then
        fail "proposal.md が存在しません"
    else
        pass "proposal.md 存在確認"
    fi

    DESIGN_PATH="$CHANGE_DIR/design.md"
    if [[ "$LEVEL" == "L2" || "$LEVEL" == "L3" || "$SKIP_SPECS" == "False" ]]; then
        if [[ ! -f "$DESIGN_PATH" ]]; then
            fail "design.md が存在しません（Level $LEVEL では必須）"
        else
            pass "design.md 存在確認"
        fi
    fi

    TEST_PLAN_PATH="$CHANGE_DIR/test_plan.md"
    if [[ "$LEVEL" == "L2" || "$LEVEL" == "L3" ]]; then
        if [[ ! -f "$TEST_PLAN_PATH" ]]; then
            fail "test_plan.md が存在しません（Level $LEVEL ではテストケース・境界値定義が必須です）"
        elif grep -Fq "<change-name>" "$TEST_PLAN_PATH"; then
            fail "test_plan.md に未記入のプレースホルダ '<change-name>' が残っています"
        else
            pass "test_plan.md 存在・記入確認"
        fi
    fi

    if [[ "$SKIP_SPECS" == "False" ]]; then
        SPEC_COUNT=0
        SPEC_FIND_FAILED=0
        if [[ -d "$CHANGE_DIR/specs" ]]; then
            if ! SPEC_LIST="$(find "$CHANGE_DIR/specs" -type f -name 'spec.md' 2>&1)"; then
                fail "specs/**/spec.md の探索（find）に失敗しました: ${SPEC_LIST}"
                SPEC_FIND_FAILED=1
            elif [[ -n "$SPEC_LIST" ]]; then
                SPEC_COUNT="$(printf '%s\n' "$SPEC_LIST" | wc -l | tr -d ' ')"
            fi
        fi
        if [[ "$SPEC_FIND_FAILED" -eq 0 ]]; then
            if [[ "$SPEC_COUNT" -eq 0 ]]; then
                fail "specs/**/spec.md が存在しません（仕様変更がない場合は .openspec.yaml に 'skip_specs: true' を設定してください）"
            else
                pass "デルタ仕様確認: ${SPEC_COUNT} ファイル"
            fi
        fi
    fi

    TASKS_PATH="$CHANGE_DIR/tasks.md"
    if [[ ! -f "$TASKS_PATH" ]]; then
        fail "tasks.md が存在しません"
    elif ! grep -Eq '^[[:space:]]*-[[:space:]]*\[[ xX]\][[:space:]]+.+' "$TASKS_PATH"; then
        fail "tasks.md にチェックボックス形式のタスク（- [ ] ...）が含まれていません"
    else
        pass "tasks.md 存在・タスク定義確認"
    fi

    if [[ "$GATE" == "propose" ]]; then
        assert_reviews_valid "Propose"
    fi
fi

# --- Gate 2: Apply ゲート -----------------------------------------------------
if [[ "$GATE" == "apply" || "$GATE" == "archive" ]]; then
    if [[ "$GATE" == "apply" ]]; then
        assert_reviews_valid "Apply"
    fi

    ensure_tmp_dir
    SKIPPED_FILES=()
    TEST_FIND_FAILED=0
    for td in "$ROOT/test" "$ROOT/tests"; do
        [[ -d "$td" ]] || continue
        TMP_TEST_LIST="$TMP_DIR/skip_scan.bin"
        TMP_TEST_ERR="$TMP_DIR/skip_scan.err"
        if ! find "$td" -type d \( -name 'node_modules' -o -name 'bin' -o -name 'obj' -o -name 'TestResults' -o -name '.git' \) -prune -o -type f \( -name '*.ts' -o -name '*.tsx' -o -name '*.js' -o -name '*.mjs' -o -name '*.cjs' -o -name '*.fs' -o -name '*.cs' -o -name '*.py' -o -name '*.ps1' -o -name '*.sh' \) -print0 >"$TMP_TEST_LIST" 2>"$TMP_TEST_ERR"; then
            tfind_err="$(tr '\r\n' '  ' < "$TMP_TEST_ERR")"
            fail "テストファイル探索（find）に失敗しました (${td}): ${tfind_err}"
            TEST_FIND_FAILED=1
            continue
        fi
        while IFS= read -r -d '' f; do
            if grep -Eq '\b(it|test|describe)\.skip[[:space:]]*\(|\b(xit|xdescribe|xtest)[[:space:]]*\(|\[(Fact|Theory)[[:space:]]*\([^]]*Skip[[:space:]]*=|^[[:space:]]*It[[:space:]]+["'\''].+["'\''][[:space:]]+-Skip\b' "$f"; then
                REL="${f#"$ROOT"/}"
                SKIPPED_FILES+=("$REL")
            fi
        done < "$TMP_TEST_LIST"
    done

    if [[ "$TEST_FIND_FAILED" -eq 0 ]]; then
        if [[ "${#SKIPPED_FILES[@]}" -gt 0 ]]; then
            JOINED="$(IFS=', '; echo "${SKIPPED_FILES[*]}")"
            fail "Skip / Ignore 状態のテストが放置されています: $JOINED"
        else
            pass "Skip / Ignore テスト放置なし"
        fi
    fi
fi

# --- Gate 3: Archive ゲート（Definition of Done） -----------------------------
MTP_RECOVERY_HINT="回復コマンド: pwsh ./test/TagBasedVideoManager.Tests/run_tests_with_coverage.ps1 / pwsh ./test/TagBasedVideoManager.Renamer.Tests/run_tests_with_coverage.ps1 / dotnet test --project <test.fsproj> -- --results-directory <TestResults/TestRun_ts> --report-xunit-trx"

get_run_root() {
    local rel="$1"
    rel="${rel#./}"
    rel="${rel#/}"
    if [[ "$rel" != */* ]]; then
        printf '.'
        return
    fi
    local dir_part="${rel%/*}"
    local IFS='/'
    local -a segs
    read -r -a segs <<< "$dir_part"
    local acc=""
    local seg
    for seg in "${segs[@]}"; do
        acc="${acc:+$acc/}$seg"
        if [[ "$seg" =~ ^TestRun_[^/]+$ ]]; then
            printf '%s' "$acc"
            return
        fi
    done
    printf '%s' "$dir_part"
}

inspect_test_xml() {
    local xml_file="$1"
    local is_trx_ext="$2"
    LC_ALL=C awk -v is_trx_ext="$is_trx_ext" '
    function scan_tag_end_chunk(str, start_pos,    i, n, ch, q) {
        n = length(str)
        q = ""
        for (i = start_pos; i <= n; i++) {
            ch = substr(str, i, 1)
            if (q != "") {
                if (ch == q) q = ""
            } else {
                if (ch == "\"" || ch == "'\''") {
                    q = ch
                } else if (ch == ">") {
                    return i
                }
            }
        }
        return 0
    }
    function parse_attrs(attr_str, kv,    pos, n, start, aname, aval, q) {
        delete kv
        n = length(attr_str)
        pos = 1
        while (pos <= n) {
            while (pos <= n && substr(attr_str, pos, 1) ~ /[ \t\r\n]/) pos++
            if (pos > n) break
            start = pos
            while (pos <= n && substr(attr_str, pos, 1) ~ /[A-Za-z0-9_.:-]/) pos++
            if (pos == start) { pos++; continue }
            aname = substr(attr_str, start, pos - start)
            while (pos <= n && substr(attr_str, pos, 1) ~ /[ \t\r\n]/) pos++
            if (pos > n || substr(attr_str, pos, 1) != "=") continue
            pos++
            while (pos <= n && substr(attr_str, pos, 1) ~ /[ \t\r\n]/) pos++
            if (pos > n) break
            q = substr(attr_str, pos, 1)
            if (q != "\"" && q != "'\''") {
                while (pos <= n && substr(attr_str, pos, 1) !~ /[ \t\r\n]/) pos++
                continue
            }
            pos++
            start = pos
            while (pos <= n && substr(attr_str, pos, 1) != q) pos++
            aval = substr(attr_str, start, pos - start)
            if (pos <= n) pos++
            kv[aname] = aval
        }
    }
    function check_nonneg_int(kv, key, tag_label,    raw) {
        if (!(key in kv)) return -1
        raw = kv[key]
        gsub(/^[ \t\r\n]+|[ \t\r\n]+$/, "", raw)
        if (raw ~ /^-/) {
            has_negative_attr = 1
            if (negative_attr_detail == "") {
                negative_attr_detail = tag_label "." key "=" raw
            }
            return -2
        }
        if (raw ~ /^[0-9]+$/) return (raw + 0)
        return -1
    }
    function join_lines(arr, count,    step, i, j) {
        if (count <= 0) return ""
        step = 1
        while (step < count) {
            for (i = 1; i <= count; i += step * 2) {
                j = i + step
                if (j <= count) {
                    arr[i] = arr[i] "\n" arr[j]
                    delete arr[j]
                }
            }
            step *= 2
        }
        return arr[1]
    }
    BEGIN {
        utf8_bom = sprintf("%c%c%c", 239, 187, 191)
        n_lines = 0
    }
    {
        if (NR == 1 && substr($0, 1, 3) == utf8_bom) {
            $0 = substr($0, 4)
        }
        gsub(/\r/, "", $0)
        lines[++n_lines] = $0
    }
    END {
        buf = join_lines(lines, n_lines)
        tmp = buf
        gsub(/[ \t\r\n]/, "", tmp)
        if (tmp == "") {
            print "STATUS=BROKEN"
            print "BROKEN_REASON=EMPTY"
            exit
        }

        n_chunks = split(buf, chunks, "<")
        broken = 0
        if (chunks[1] ~ /[^ \t\r\n]/) {
            broken = 1
        }

        depth = 0
        root_count = 0
        in_comment = 0
        in_cdata = 0

        has_test_tag = 0
        total_tests = 0
        fail_details = ""

        has_testrun = 0
        has_counters = 0
        has_negative_attr = 0
        negative_attr_detail = ""
        c_total = 0; c_executed = 0; c_passed = 0; c_failed = 0
        c_error = 0; c_timeout = 0; c_aborted = 0; c_inconclusive = 0; c_not_executed = 0
        any_has_executed = 0
        rs_outcome = ""
        rs_bad_outcome = ""
        failed_test_count = 0
        failed_tests = ""

        for (ci = 2; ci <= n_chunks && !broken; ci++) {
            c = chunks[ci]
            if (in_comment) {
                ed = index(c, "-->")
                if (ed > 0) {
                    in_comment = 0
                    if (depth == 0 && substr(c, ed + 3) ~ /[^ \t\r\n]/) {
                        broken = 1
                        break
                    }
                }
                continue
            }
            if (in_cdata) {
                ed = index(c, "]]>")
                if (ed > 0) in_cdata = 0
                continue
            }

            if (substr(c, 1, 3) == "!--") {
                rest = substr(c, 4)
                ed = index(rest, "-->")
                if (ed == 0) {
                    in_comment = 1
                } else if (depth == 0 && substr(rest, ed + 3) ~ /[^ \t\r\n]/) {
                    broken = 1
                    break
                }
                continue
            }
            if (substr(c, 1, 8) == "![CDATA[") {
                if (depth == 0) { broken = 1; break }
                rest = substr(c, 9)
                ed = index(rest, "]]>")
                if (ed == 0) in_cdata = 1
                continue
            }
            if (substr(c, 1, 1) == "?") {
                ed = index(c, "?>")
                if (ed == 0) { broken = 1; break }
                if (depth == 0 && substr(c, ed + 2) ~ /[^ \t\r\n]/) {
                    broken = 1
                    break
                }
                continue
            }
            if (substr(c, 1, 1) == "!") {
                ed = scan_tag_end_chunk(c, 2)
                if (ed == 0) { broken = 1; break }
                if (depth == 0 && substr(c, ed + 1) ~ /[^ \t\r\n]/) {
                    broken = 1
                    break
                }
                continue
            }

            gt = scan_tag_end_chunk(c, 1)
            if (gt == 0) { broken = 1; break }
            tag_body = substr(c, 1, gt - 1)

            if (substr(tag_body, 1, 1) == "/") {
                tname = substr(tag_body, 2)
                gsub(/^[ \t\r\n]+|[ \t\r\n]+$/, "", tname)
                if (depth <= 0 || stack[depth] != tname) {
                    broken = 1
                    break
                }
                depth--
                if (depth == 0 && substr(c, gt + 1) ~ /[^ \t\r\n]/) {
                    broken = 1
                    break
                }
                continue
            }

            is_self = (length(tag_body) >= 1 && substr(tag_body, length(tag_body), 1) == "/")
            inner = (is_self ? substr(tag_body, 1, length(tag_body) - 1) : tag_body)
            tname = inner
            sub(/[ \t\r\n].*$/, "", tname)
            if (tname == "" || tname !~ /^[A-Za-z_][A-Za-z0-9_.:-]*$/) {
                broken = 1
                break
            }

            if (depth == 0) root_count++
            if (!is_self) {
                depth++
                stack[depth] = tname
            } else if (depth == 0 && substr(c, gt + 1) ~ /[^ \t\r\n]/) {
                broken = 1
                break
            }

            local_name = tname
            sub(/^.*:/, "", local_name)
            lname = tolower(local_name)
            attr_part = substr(inner, length(tname) + 1)

            if (lname == "testrun") {
                has_testrun = 1
            } else if (lname == "resultsummary") {
                parse_attrs(attr_part, kv)
                if ("outcome" in kv) {
                    aval = kv["outcome"]
                    gsub(/^[ \t\r\n]+|[ \t\r\n]+$/, "", aval)
                    if (aval != "") {
                        rs_outcome = aval
                        if (tolower(aval) != "completed" && tolower(aval) != "passed") {
                            rs_bad_outcome = aval
                        }
                    }
                }
            } else if (lname == "counters") {
                has_counters = 1
                parse_attrs(attr_part, kv)
                val_tot = check_nonneg_int(kv, "total", local_name)
                val_exec = check_nonneg_int(kv, "executed", local_name)
                if (val_tot >= 0) c_total += val_tot
                else if (val_exec >= 0) c_total += val_exec
                if (val_exec >= 0) {
                    any_has_executed = 1
                    c_executed += val_exec
                }
                v = check_nonneg_int(kv, "passed", local_name); if (v >= 0) c_passed += v
                v = check_nonneg_int(kv, "failed", local_name); if (v >= 0) c_failed += v
                v = check_nonneg_int(kv, "error", local_name); if (v >= 0) c_error += v
                v = check_nonneg_int(kv, "timeout", local_name); if (v >= 0) c_timeout += v
                v = check_nonneg_int(kv, "aborted", local_name); if (v >= 0) c_aborted += v
                v = check_nonneg_int(kv, "inconclusive", local_name); if (v >= 0) c_inconclusive += v
                v = check_nonneg_int(kv, "notExecuted", local_name); if (v >= 0) c_not_executed += v
            } else if (lname == "unittestresult") {
                parse_attrs(attr_part, kv)
                u_out = ("outcome" in kv ? kv["outcome"] : "")
                gsub(/^[ \t\r\n]+|[ \t\r\n]+$/, "", u_out)
                u_name = ("testName" in kv ? kv["testName"] : "")
                gsub(/[\r\n]+/, " ", u_name)
                gsub(/^[ \t]+|[ \t]+$/, "", u_name)
                if (tolower(u_out) == "failed" && u_name != "" && failed_test_count < 5) {
                    failed_test_count++
                    failed_tests = (failed_tests == "" ? u_name : failed_tests ", " u_name)
                }
            } else if (lname ~ /^(testsuites?|test-run|test-results)$/) {
                has_test_tag = 1
                parse_attrs(attr_part, kv)
                v = check_nonneg_int(kv, "tests", local_name); if (v >= 0) total_tests += v
                v = check_nonneg_int(kv, "total", local_name); if (v >= 0) total_tests += v
                for (fi = 1; fi <= 3; fi++) {
                    fk = (fi == 1 ? "failures" : (fi == 2 ? "errors" : "failed"))
                    v = check_nonneg_int(kv, fk, local_name)
                    if (v > 0) {
                        fail_details = (fail_details == "" ? fk "=" v : fail_details ", " fk "=" v)
                    }
                }
            }
        }

        if (depth != 0 || in_comment || in_cdata || root_count != 1) broken = 1

        if (broken) {
            print "STATUS=BROKEN"
            print "BROKEN_REASON=SYNTAX"
        } else if (has_negative_attr) {
            print "STATUS=BROKEN"
            print "BROKEN_REASON=NEGATIVE_ATTR"
            print "BROKEN_DETAIL=" negative_attr_detail
        } else if (has_testrun) {
            if (!has_counters) {
                print "STATUS=BROKEN"
                print "BROKEN_REASON=MISSING_COUNTERS"
            } else {
                print "STATUS=TRX_OK"
                print "TOTAL=" c_total
                print "HAS_EXECUTED=" any_has_executed
                print "EXECUTED=" c_executed
                print "PASSED=" c_passed
                print "FAILED=" c_failed
                print "ERROR=" c_error
                print "TIMEOUT=" c_timeout
                print "ABORTED=" c_aborted
                print "INCONCLUSIVE=" c_inconclusive
                print "NOT_EXECUTED=" c_not_executed
                print "OUTCOME=" rs_outcome
                print "BAD_OUTCOME=" rs_bad_outcome
                print "FAILED_TESTS=" failed_tests
            }
        } else if (is_trx_ext == 1) {
            print "STATUS=BROKEN"
            print "BROKEN_REASON=MISSING_TESTRUN"
        } else if (has_test_tag) {
            print "STATUS=XML_OK"
            print "TOTAL=" total_tests
            print "FAILS=" fail_details
        } else {
            print "STATUS=SKIP"
        }
    }' "$xml_file"
}

if [[ "$GATE" == "archive" ]]; then
    TASKS_PATH="$CHANGE_DIR/tasks.md"
    if [[ -f "$TASKS_PATH" ]]; then
        UNCHECKED="$(grep -Ec '^[[:space:]]*-[[:space:]]*\[[[:space:]]\][[:space:]]+.+' "$TASKS_PATH" || true)"
        CHECKED="$(grep -Ec '^[[:space:]]*-[[:space:]]*\[[xX]\][[:space:]]+.+' "$TASKS_PATH" || true)"
        if [[ "$UNCHECKED" -gt 0 ]]; then
            fail "tasks.md に未完了タスク（- [ ]）が ${UNCHECKED} 件残っています"
        elif [[ "$CHECKED" -eq 0 ]]; then
            fail "tasks.md に完了済みタスク（- [x]）が 1 件もありません"
        else
            pass "tasks.md 全 ${CHECKED} タスク完了（未完了 0 件）"
        fi
    fi

    HANDOVER_PATH="$CHANGE_DIR/handover.md"
    CLEAN_HANDOVER=""
    if [[ ! -f "$HANDOVER_PATH" ]]; then
        fail "handover.md が存在しません（Archive 前に申し送り事項の作成が必須です）"
    else
        CLEAN_HANDOVER="$(strip_comments_and_fences_file "$HANDOVER_PATH")"
        if grep -Fq "<change-name>" "$HANDOVER_PATH" || grep -Fq "<YYYY-MM-DD>" "$HANDOVER_PATH"; then
            fail "handover.md に未記入のプレースホルダ（<change-name> / <YYYY-MM-DD>）が残っています"
        elif ! printf '%s\n' "$CLEAN_HANDOVER" | grep -Eq '^-[[:space:]]*\*\*UAT承認\*\*:[[:space:]]*承認済み([[:space:]]|\(|（|$)'; then
            fail "handover.md に '- **UAT承認**: 承認済み (<日付>)' が記録されていません（ユーザーによる UAT 実施後に handover.md へ記録してください）"
        else
            pass "handover.md 作成・UAT 承認記録確認"
        fi
    fi

    # reviews.md 共通検証 + 末尾 apply-verify (se) ブロック検証
    assert_reviews_valid "Archive"
    if [[ "$REV_PARSED_OK" -eq 1 ]]; then
        has_se_role=0
        for r in $REV_LAST_ROLES; do
            if [[ "$r" == "se" ]]; then
                has_se_role=1
                break
            fi
        done

        if [[ "$REV_BLOCK_COUNT" -eq 0 ]]; then
            fail "reviews.md にレビュー記録ブロックがありません（sdd-apply ステップ 2-6 の apply-verify を実施してください）"
        elif [[ "$REV_LAST_PHASE" != "apply-verify" || "$has_se_role" -ne 1 ]]; then
            fail "reviews.md の最新（末尾）レビューブロックが Apply 完了時 Verify（フェーズ: apply-verify / レビュアー: se / LGTM: true）ではありません（現在: phase=${REV_LAST_PHASE}, role=${REV_LAST_ROLES// //}）。sdd-apply ステップ 2-6（se-reviewer による Verify）を実施してください"
        elif [[ "$REV_LAST_LGTM" != "true" ]]; then
            fail "reviews.md の Apply 完了時 Verify（apply-verify / se）が LGTM: true ではありません（sdd-apply ステップ 2-6 を再実施してください）"
        else
            pass "Apply 完了時 Verify 末尾ブロック確認: apply-verify (se) / LGTM = true"
        fi

        # 保留指摘タグ [HOLD-01] 転記照合（コメント・コードブロック除外後の handover.md と照合）
        if [[ -n "$REV_ACTIVE_HOLD_TAGS" && -f "$HANDOVER_PATH" ]]; then
            MISSING_HOLD_TAGS=()
            for tag in $REV_ACTIVE_HOLD_TAGS; do
                if ! printf '%s\n' "$CLEAN_HANDOVER" | grep -Fq "$tag"; then
                    MISSING_HOLD_TAGS+=("$tag")
                fi
            done
            if [[ "${#MISSING_HOLD_TAGS[@]}" -gt 0 ]]; then
                JOINED_MISSING="$(IFS=', '; echo "${MISSING_HOLD_TAGS[*]}")"
                fail "reviews.md の有効な保留指摘タグが handover.md に転記されていません: ${JOINED_MISSING}（handover.md の保留指摘欄へ転記してください）"
            else
                pass "保留指摘タグ転記確認: ${REV_ACTIVE_HOLD_TAGS// /, }"
            fi
        elif [[ -z "$REV_ACTIVE_HOLD_TAGS" ]]; then
            pass "保留指摘タグ転記確認: 有効タグ 0 件"
        fi
    fi

    # テスト結果 XML / TRX 検証（ラン単位集約・複数 TestResults 自動解決・鮮度比較）
    resolve_evidence_dirs
    ROOT_SLASH="${ROOT%/}/"
    ensure_tmp_dir

    is_excluded_by_ev_roots() {
        local rel="$1"
        local low_rel
        low_rel="$(printf '%s' "$rel" | tr '[:upper:]' '[:lower:]')"
        local i er_low ep_low
        for (( i = 0; i < ${#EV_RELS[@]}; i++ )); do
            er_low="$(printf '%s' "${EV_EXCLUDE_RELS[$i]}" | tr '[:upper:]' '[:lower:]')"
            ep_low="$(printf '%s' "${EV_EXCLUDE_PREFIXES[$i]}" | tr '[:upper:]' '[:lower:]')"
            if [[ -n "$ep_low" && ( "$low_rel" == "$er_low" || "$low_rel" == "$ep_low"* ) ]]; then
                return 0
            fi
        done
        return 1
    }

    is_testresults_path() {
        local rel="$1"
        local low_rel
        low_rel="$(printf '%s' "$rel" | tr '[:upper:]' '[:lower:]')"
        if [[ "$low_rel" == "testresults" || "$low_rel" == testresults/* || "$low_rel" == */testresults || "$low_rel" == */testresults/* ]]; then
            return 0
        fi
        return 1
    }

    if [[ "$EV_IS_INVALID" -eq 1 ]]; then
        fail "$EV_ERROR_MSG"
    elif [[ "${#EV_RELS[@]}" -eq 0 ]]; then
        fail "テストエビデンスディレクトリが見つかりません（test-results, test/TestResults, test/*/TestResults のいずれも不在です）。テストを実行して結果を出力してください。${MTP_RECOVERY_HINT}"
    elif [[ "$EV_IS_EXPLICIT" -eq 1 && ! -d "${EV_FULLS[0]}" ]]; then
        fail "テストエビデンスディレクトリが存在しません: ${EV_RELS[0]}（テストを実行して XML / TRX レポートを出力してください。${MTP_RECOVERY_HINT}）"
    else
        ACTIVE_EV_RELS=()
        ACTIVE_EV_FULLS=()
        for (( i = 0; i < ${#EV_RELS[@]}; i++ )); do
            if [[ -d "${EV_FULLS[$i]}" ]]; then
                ACTIVE_EV_RELS+=("${EV_RELS[$i]}")
                ACTIVE_EV_FULLS+=("${EV_FULLS[$i]}")
            fi
        done

        ACTIVE_ROOT_LIST=""
        for (( i = 0; i < ${#ACTIVE_EV_RELS[@]}; i++ )); do
            ACTIVE_ROOT_LIST="${ACTIVE_ROOT_LIST:+${ACTIVE_ROOT_LIST}, }${ACTIVE_EV_RELS[$i]}"
        done
        echo "  [INFO] 対象エビデンスルート (${#ACTIVE_EV_RELS[@]} 件): ${ACTIVE_ROOT_LIST}"

        NEXT_CAND_ID=0
        NON_EMPTY_ROOT_INDICES=()
        R_CAND_COUNT=()
        R_SKIP_XML_COUNT=()
        R_PAST_RUNS_COUNT=()
        R_LATEST_RR=()
        R_LATEST_MAX=()
        R_LATEST_MIN=()
        R_LATEST_TRIGGER=()
        R_LATEST_OLDEST=()
        R_LATEST_CIDS=()

        EV_FIND_FAILED=0
        for (( ridx = 0; ridx < ${#ACTIVE_EV_RELS[@]}; ridx++ )); do
            ev_rel="${ACTIVE_EV_RELS[$ridx]}"
            ev_full="${ACTIVE_EV_FULLS[$ridx]}"
            ev_slash="${ev_full%/}/"

            TMP_EV_LIST="$TMP_DIR/ev_files_${ridx}.bin"
            TMP_EV_ERR="$TMP_DIR/ev_find_${ridx}.err"
            if ! find "$ev_full" -type f \( -iname '*.xml' -o -iname '*.trx' \) -print0 >"$TMP_EV_LIST" 2>"$TMP_EV_ERR"; then
                ev_find_err="$(tr '\r\n' '  ' < "$TMP_EV_ERR")"
                fail "テストエビデンスファイルの検索（find）に失敗しました (${ev_rel}): ${ev_find_err}。ディレクトリのアクセス権やパスを確認してください。${MTP_RECOVERY_HINT}"
                EV_FIND_FAILED=1
                R_CAND_COUNT[$ridx]=0
                R_SKIP_XML_COUNT[$ridx]=0
                R_PAST_RUNS_COUNT[$ridx]=0
                R_LATEST_RR[$ridx]=""
                R_LATEST_MAX[$ridx]=0
                R_LATEST_MIN[$ridx]=0
                R_LATEST_TRIGGER[$ridx]=""
                R_LATEST_OLDEST[$ridx]=""
                R_LATEST_CIDS[$ridx]=""
                continue
            fi

            TMP_CAND_TSV="$TMP_DIR/root_${ridx}.tsv"
            : > "$TMP_CAND_TSV"
            cand_cnt=0
            skip_non_test=0

            while IFS= read -r -d '' xf; do
                if [[ "$xf" == "$ROOT_SLASH"* ]]; then
                    rel_proj="${xf#"$ROOT_SLASH"}"
                else
                    rel_proj="$(basename "$xf")"
                fi
                if [[ "$xf" == "$ev_slash"* ]]; then
                    rel_ev="${xf#"$ev_slash"}"
                else
                    rel_ev="$(basename "$xf")"
                fi

                run_root="$(get_run_root "$rel_ev")"
                is_trx_ext=0
                case "${xf##*.}" in
                    [Tt][Rr][Xx]) is_trx_ext=1 ;;
                esac

                cand_status="VALID"
                cand_msg=""

                if ! f_mtime="$(get_mtime_epoch "$xf")" || [[ ! "$f_mtime" =~ ^[0-9]+$ ]]; then
                    f_mtime=0
                    cand_status="BROKEN"
                    cand_msg="テスト結果ファイルの更新時刻（mtime）の取得に失敗しました: ${rel_proj}（ファイルアクセス権または存在を確認し、テストを再実行してください。${MTP_RECOVERY_HINT}）"
                elif [[ ! -s "$xf" ]]; then
                    cand_status="BROKEN"
                    cand_msg="テスト結果ファイルが空（0 バイト）です: ${rel_proj}（空ファイルを削除し、テストを再実行してください。${MTP_RECOVERY_HINT}）"
                elif ! xml_res="$(inspect_test_xml "$xf" "$is_trx_ext" 2>&1)"; then
                    cand_status="BROKEN"
                    cand_msg="テスト結果 XML の解析中にエラーが発生しました: ${rel_proj}（${xml_res}）。破損ファイルを削除してテストを再実行してください。${MTP_RECOVERY_HINT}"
                else
                    x_status="" x_reason="" x_broken_detail="" x_total=0 x_has_exec=0 x_exec=0
                    x_passed=0 x_failed=0 x_error=0 x_timeout=0 x_aborted=0 x_inconc=0 x_not_exec=0
                    x_outcome="" x_bad_outcome="" x_failed_tests="" x_fails=""

                    while IFS='=' read -r k v; do
                        case "$k" in
                            STATUS)        x_status="$v" ;;
                            BROKEN_REASON) x_reason="$v" ;;
                            BROKEN_DETAIL) x_broken_detail="$v" ;;
                            TOTAL)         x_total="$v" ;;
                            HAS_EXECUTED)  x_has_exec="$v" ;;
                            EXECUTED)      x_exec="$v" ;;
                            PASSED)        x_passed="$v" ;;
                            FAILED)        x_failed="$v" ;;
                            ERROR)         x_error="$v" ;;
                            TIMEOUT)       x_timeout="$v" ;;
                            ABORTED)       x_aborted="$v" ;;
                            INCONCLUSIVE)  x_inconc="$v" ;;
                            NOT_EXECUTED)  x_not_exec="$v" ;;
                            OUTCOME)       x_outcome="$v" ;;
                            BAD_OUTCOME)   x_bad_outcome="$v" ;;
                            FAILED_TESTS)  x_failed_tests="$v" ;;
                            FAILS)         x_fails="$v" ;;
                        esac
                    done <<< "$xml_res"

                    if [[ "$x_status" == "SKIP" ]]; then
                        skip_non_test=$((skip_non_test + 1))
                        continue
                    elif [[ "$x_status" == "BROKEN" ]]; then
                        cand_status="BROKEN"
                        if [[ "$x_reason" == "MISSING_COUNTERS" ]]; then
                            cand_msg="テスト結果 TRX の構文が破損しています（<Counters> 要素が欠落しています）: ${rel_proj}。破損ファイルを削除してテストを再実行してください。${MTP_RECOVERY_HINT}"
                        elif [[ "$x_reason" == "MISSING_TESTRUN" ]]; then
                            cand_msg="テスト結果 TRX の構文が破損しています（<TestRun> 要素が欠落しています）: ${rel_proj}。破損ファイルを削除してテストを再実行してください。${MTP_RECOVERY_HINT}"
                        elif [[ "$x_reason" == "NEGATIVE_ATTR" ]]; then
                            cand_msg="テスト結果 XML/TRX に負数の属性が含まれています（不正属性: ${x_broken_detail}）: ${rel_proj}。破損ファイルを削除してテストを再実行してください。${MTP_RECOVERY_HINT}"
                        else
                            cand_msg="テスト結果 XML の構文が破損しています: ${rel_proj}。破損ファイルを削除してテストを再実行してください。${MTP_RECOVERY_HINT}"
                        fi
                    elif [[ "$x_status" == "TRX_OK" ]]; then
                        counters_summary="total=${x_total}, executed=${x_exec}, passed=${x_passed}, failed=${x_failed}, error=${x_error}, timeout=${x_timeout}, aborted=${x_aborted}, inconclusive=${x_inconc}, notExecuted=${x_not_exec}"
                        if [[ "$x_total" -le 0 ]]; then
                            cand_status="FAIL"
                            cand_msg="テスト結果 TRX の実行テスト総数が 0 件です: ${rel_proj} (${counters_summary})。有効なテストを実行して TRX を再出力してください。${MTP_RECOVERY_HINT}"
                        elif [[ "$x_has_exec" -eq 1 && "$x_exec" -le 0 ]]; then
                            cand_status="FAIL"
                            cand_msg="テスト結果 TRX で全件スキップされています（executed=0 / 実行 0 件）: ${rel_proj} (${counters_summary})。スキップを解消してテストを再実行してください。${MTP_RECOVERY_HINT}"
                        fi

                        fail_ind=""
                        [[ "$x_failed" -gt 0 ]] && fail_ind="${fail_ind:+${fail_ind}, }failed=${x_failed}"
                        [[ "$x_error" -gt 0 ]] && fail_ind="${fail_ind:+${fail_ind}, }error=${x_error}"
                        [[ "$x_timeout" -gt 0 ]] && fail_ind="${fail_ind:+${fail_ind}, }timeout=${x_timeout}"
                        [[ "$x_aborted" -gt 0 ]] && fail_ind="${fail_ind:+${fail_ind}, }aborted=${x_aborted}"
                        [[ "$x_inconc" -gt 0 ]] && fail_ind="${fail_ind:+${fail_ind}, }inconclusive=${x_inconc}"

                        if [[ -n "$fail_ind" || -n "$x_bad_outcome" ]]; then
                            cand_status="FAIL"
                            detail_parts=""
                            if [[ -n "$x_bad_outcome" ]]; then
                                detail_parts="outcome=${x_bad_outcome}"
                            elif [[ -n "$x_outcome" ]]; then
                                detail_parts="outcome=${x_outcome}"
                            fi
                            if [[ -n "$fail_ind" ]]; then
                                detail_parts="${detail_parts:+${detail_parts} / }${fail_ind}"
                            fi
                            detail_parts="${detail_parts:+${detail_parts} / }Counters: ${counters_summary}"
                            if [[ -n "$x_failed_tests" ]]; then
                                detail_parts="${detail_parts} / 失敗テスト(先頭最大5件): ${x_failed_tests}"
                            fi
                            fail_trx_msg="テスト結果 TRX に失敗/異常が記録されています: ${rel_proj} (${detail_parts})。問題を修正し、テストを再実行してください。${MTP_RECOVERY_HINT}"
                            cand_msg="${cand_msg:+${cand_msg}$'\n'}${fail_trx_msg}"
                        fi
                    elif [[ "$x_status" == "XML_OK" ]]; then
                        if [[ "$x_total" -le 0 ]]; then
                            cand_status="FAIL"
                            cand_msg="テスト結果 XML の実行テスト総数が 0 件です: ${rel_proj}（有効なテストを実行して XML を再出力してください。${MTP_RECOVERY_HINT}）"
                        elif [[ -n "$x_fails" ]]; then
                            cand_status="FAIL"
                            cand_msg="テスト結果 XML に失敗/エラーが記録されています: ${rel_proj} (${x_fails})。問題を修正し、テストを再実行してください。${MTP_RECOVERY_HINT}"
                        fi
                    else
                        cand_status="BROKEN"
                        cand_msg="テスト結果 XML の構文が破損しています（解析状態不明）: ${rel_proj}。破損ファイルを削除してテストを再実行してください。${MTP_RECOVERY_HINT}"
                    fi
                fi

                cid="$NEXT_CAND_ID"
                NEXT_CAND_ID=$((NEXT_CAND_ID + 1))
                if [[ -n "$cand_msg" ]]; then
                    printf '%s\n' "$cand_msg" > "$TMP_DIR/cand_${cid}.msg"
                else
                    : > "$TMP_DIR/cand_${cid}.msg"
                fi
                printf '%s\t%s\t%s\t%s\t%s\t%s\n' "$cid" "$run_root" "$f_mtime" "$rel_ev" "$rel_proj" "$cand_status" >> "$TMP_CAND_TSV"
                cand_cnt=$((cand_cnt + 1))
            done < "$TMP_EV_LIST"

            R_CAND_COUNT[$ridx]="$cand_cnt"
            R_SKIP_XML_COUNT[$ridx]="$skip_non_test"

            if [[ "$cand_cnt" -eq 0 ]]; then
                R_PAST_RUNS_COUNT[$ridx]=0
                R_LATEST_RR[$ridx]=""
                R_LATEST_MAX[$ridx]=0
                R_LATEST_MIN[$ridx]=0
                R_LATEST_TRIGGER[$ridx]=""
                R_LATEST_OLDEST[$ridx]=""
                R_LATEST_CIDS[$ridx]=""
                echo "  [INFO] エビデンス選定 [${ev_rel}]: 有効結果候補 0 件 (非テストXML除外=${skip_non_test} 件)"
            else
                agg_out="$(LC_ALL=C awk -F '\t' '
                {
                    cid = $1; rr = $2; mt = $3 + 0; rev = $4; rproj = $5
                    if (!(rr in seen_rr)) {
                        seen_rr[rr] = 1
                        rr_count++
                        run_max[rr] = mt
                        run_trig[rr] = rev
                        run_min[rr] = mt
                        run_old_ev[rr] = rev
                        run_old_proj[rr] = rproj
                        run_cids[rr] = cid
                    } else {
                        if (mt > run_max[rr] || (mt == run_max[rr] && rev > run_trig[rr])) {
                            run_max[rr] = mt
                            run_trig[rr] = rev
                        }
                        if (mt < run_min[rr] || (mt == run_min[rr] && rev < run_old_ev[rr])) {
                            run_min[rr] = mt
                            run_old_ev[rr] = rev
                            run_old_proj[rr] = rproj
                        }
                        run_cids[rr] = run_cids[rr] " " cid
                    }
                }
                END {
                    has_best = 0
                    best_rr = ""
                    best_max = 0
                    for (rr in seen_rr) {
                        if (!has_best || run_max[rr] > best_max || (run_max[rr] == best_max && rr > best_rr)) {
                            has_best = 1
                            best_rr = rr
                            best_max = run_max[rr]
                        }
                    }
                    print "RUN_COUNT=" rr_count
                    print "LATEST_RR=" best_rr
                    print "LATEST_MAX=" run_max[best_rr]
                    print "LATEST_MIN=" run_min[best_rr]
                    print "LATEST_TRIGGER=" run_trig[best_rr]
                    print "LATEST_OLDEST=" run_old_proj[best_rr]
                    print "LATEST_CIDS=" run_cids[best_rr]
                }' "$TMP_CAND_TSV")"

                run_cnt=0 l_rr="" l_max=0 l_min=0 l_trig="" l_old="" l_cids=""
                while IFS='=' read -r ak av; do
                    case "$ak" in
                        RUN_COUNT)      run_cnt="$av" ;;
                        LATEST_RR)      l_rr="$av" ;;
                        LATEST_MAX)     l_max="$av" ;;
                        LATEST_MIN)     l_min="$av" ;;
                        LATEST_TRIGGER) l_trig="$av" ;;
                        LATEST_OLDEST)  l_old="$av" ;;
                        LATEST_CIDS)    l_cids="$av" ;;
                    esac
                done <<< "$agg_out"

                R_PAST_RUNS_COUNT[$ridx]=$((run_cnt - 1))
                R_LATEST_RR[$ridx]="$l_rr"
                R_LATEST_MAX[$ridx]="$l_max"
                R_LATEST_MIN[$ridx]="$l_min"
                R_LATEST_TRIGGER[$ridx]="$l_trig"
                R_LATEST_OLDEST[$ridx]="$l_old"
                R_LATEST_CIDS[$ridx]="$l_cids"
                NON_EMPTY_ROOT_INDICES+=("$ridx")

                t_iso="$(format_epoch_utc "$l_max")"
                echo "  [INFO] エビデンス選定 [${ev_rel}]: latestRunRoot=${l_rr} (trigger=${l_trig}, mtime=${t_iso}, 過去ラン除外=$((run_cnt - 1)) 件, 非テストXML除外=${skip_non_test} 件)"
            fi
        done

        if [[ "${#NON_EMPTY_ROOT_INDICES[@]}" -eq 0 ]]; then
            if [[ "$EV_FIND_FAILED" -eq 0 ]]; then
                fail "有効なテスト結果（XML / TRX）が 0 件です: ${ACTIVE_ROOT_LIST}（テストを実行して結果ファイルを出力してください。${MTP_RECOVERY_HINT}）"
            fi
        else
            IS_GIT_REPO=0
            [[ -e "$ROOT/.git" ]] && IS_GIT_REPO=1
            ENUM_FAILED=0
            TMP_CANDIDATES="$TMP_DIR/git_ls.out"

            if [[ "$IS_GIT_REPO" -eq 1 ]]; then
                TMP_LS_ERR="$TMP_DIR/git_ls.err"
                if ! git -C "$ROOT" -c core.quotepath=false ls-files -z --cached --others --exclude-standard >"$TMP_CANDIDATES" 2>"$TMP_LS_ERR"; then
                    ls_err="$(tr '\r\n' '  ' < "$TMP_LS_ERR")"
                    fail "git ls-files の実行に失敗しました: ${ls_err}。git status 等でリポジトリ状態を確認してください"
                    ENUM_FAILED=1
                fi
            else
                TMP_FIND_ERR="$TMP_DIR/find_code.err"
                if ! find "$ROOT" -type d \( -name 'openspec' -o -name '.git' -o -name 'node_modules' -o -name 'bin' -o -name 'obj' -o -name '__pycache__' -o -name '.pytest_cache' -o -name '.venv' -o -name 'dist' -o -name 'coverage' -o -name 'TestResults' \) -prune -o -type f -print0 >"$TMP_CANDIDATES" 2>"$TMP_FIND_ERR"; then
                    find_err="$(tr '\r\n' '  ' < "$TMP_FIND_ERR")"
                    fail "監視対象コードファイルの探索（find）に失敗しました: ${find_err}。ディレクトリのアクセス権やパスを確認してください。${MTP_RECOVERY_HINT}"
                    ENUM_FAILED=1
                fi
            fi

            if [[ "$ENUM_FAILED" -eq 0 ]]; then
                CODE_COUNT=0
                MAX_CODE_MTIME=0
                NEWEST_CODE_REL=""

                while IFS= read -r -d '' entry; do
                    [[ -z "$entry" ]] && continue
                    rel="${entry//\\//}"
                    if [[ "$rel" == "$ROOT_SLASH"* ]]; then
                        rel="${rel#"$ROOT_SLASH"}"
                    fi
                    while [[ "$rel" == ./* ]]; do rel="${rel#./}"; done

                    case "$rel" in
                        openspec|openspec/*|*.[Mm][Dd]|.gitignore) continue ;;
                    esac
                    if is_testresults_path "$rel"; then
                        continue
                    fi
                    if is_excluded_by_ev_roots "$rel"; then
                        continue
                    fi

                    full="$ROOT/$rel"
                    if [[ -f "$full" ]]; then
                        CODE_COUNT=$((CODE_COUNT + 1))
                        if ! mt="$(get_mtime_epoch "$full")" || [[ ! "$mt" =~ ^[0-9]+$ ]]; then
                            fail "監視対象コードファイルの更新時刻（mtime）の取得に失敗しました: ${rel}（ファイルアクセス権または存在を確認し、再実行してください。${MTP_RECOVERY_HINT}）"
                            ENUM_FAILED=1
                            break
                        fi
                        if [[ "$mt" -gt "$MAX_CODE_MTIME" ]]; then
                            MAX_CODE_MTIME="$mt"
                            NEWEST_CODE_REL="$rel"
                        fi
                    fi
                done < "$TMP_CANDIDATES"
            fi

            if [[ "$ENUM_FAILED" -eq 0 ]]; then

                TARGET_ROOT_INDICES=()
                if [[ "${#ACTIVE_EV_RELS[@]}" -eq 1 ]]; then
                    TARGET_ROOT_INDICES+=("${NON_EMPTY_ROOT_INDICES[0]}")
                else
                    for (( ridx = 0; ridx < ${#ACTIVE_EV_RELS[@]}; ridx++ )); do
                        if [[ "${R_CAND_COUNT[$ridx]}" -eq 0 ]]; then
                            warn "テスト結果候補が 0 件のため検証対象から除外 [${ACTIVE_EV_RELS[$ridx]}]"
                            continue
                        fi
                        r_max="${R_LATEST_MAX[$ridx]}"
                        if [[ "$CODE_COUNT" -eq 0 ]] || (( r_max + 1 >= MAX_CODE_MTIME )); then
                            TARGET_ROOT_INDICES+=("$ridx")
                        else
                            r_iso="$(format_epoch_utc "$r_max")"
                            c_iso="$(format_epoch_utc "$MAX_CODE_MTIME")"
                            warn "鮮度外のため検証対象から除外 [${ACTIVE_EV_RELS[$ridx]}]: latestRunRoot=${R_LATEST_RR[$ridx]} (${r_iso} < 最新コード ${NEWEST_CODE_REL} [${c_iso}])"
                        fi
                    done
                fi

                if [[ "${#TARGET_ROOT_INDICES[@]}" -eq 0 ]]; then
                    freshest_idx="${NON_EMPTY_ROOT_INDICES[0]}"
                    for idx in "${NON_EMPTY_ROOT_INDICES[@]}"; do
                        if [[ "${R_LATEST_MAX[$idx]}" -gt "${R_LATEST_MAX[$freshest_idx]}" ]]; then
                            freshest_idx="$idx"
                        fi
                    done
                    stale_iso="$(format_epoch_utc "${R_LATEST_MAX[$freshest_idx]}")"
                    code_iso="$(format_epoch_utc "$MAX_CODE_MTIME")"
                    fail "すべてのエビデンスルートでテスト結果が最新のコード変更より古くなっています（最新ラン: ${ACTIVE_EV_RELS[$freshest_idx]}/${R_LATEST_RR[$freshest_idx]} [${R_LATEST_TRIGGER[$freshest_idx]}, ${stale_iso}] < 最新コード: ${NEWEST_CODE_REL} [${code_iso}]）。テストを再実行してください。${MTP_RECOVERY_HINT}"
                else
                    VERIFIED_COUNT=0
                    ALL_RUN_HEALTH_OK=1
                    OLDEST_TARGET_MTIME=""

                    for idx in "${TARGET_ROOT_INDICES[@]}"; do
                        for cid in ${R_LATEST_CIDS[$idx]}; do
                            msg_file="$TMP_DIR/cand_${cid}.msg"
                            if [[ -s "$msg_file" ]]; then
                                while IFS= read -r mline || [[ -n "$mline" ]]; do
                                    [[ -z "$mline" ]] && continue
                                    fail "$mline"
                                    ALL_RUN_HEALTH_OK=0
                                done < "$msg_file"
                            else
                                VERIFIED_COUNT=$((VERIFIED_COUNT + 1))
                            fi
                        done

                        r_min="${R_LATEST_MIN[$idx]}"
                        if [[ -z "$OLDEST_TARGET_MTIME" || "$r_min" -lt "$OLDEST_TARGET_MTIME" ]]; then
                            OLDEST_TARGET_MTIME="$r_min"
                        fi

                        if [[ "$CODE_COUNT" -gt 0 ]] && (( r_min + 1 < MAX_CODE_MTIME )); then
                            stale_iso="$(format_epoch_utc "$r_min")"
                            code_iso="$(format_epoch_utc "$MAX_CODE_MTIME")"
                            fail "対象ラン内のテスト結果が最新のコード変更より古くなっています（ラン: ${ACTIVE_EV_RELS[$idx]}/${R_LATEST_RR[$idx]}, 最古ファイル: ${R_LATEST_OLDEST[$idx]} [${stale_iso}] < 最新コード: ${NEWEST_CODE_REL} [${code_iso}]）。テストを再実行してください。${MTP_RECOVERY_HINT}"
                            ALL_RUN_HEALTH_OK=0
                        fi
                    done

                    if [[ "$ALL_RUN_HEALTH_OK" -eq 1 && "$VERIFIED_COUNT" -gt 0 ]]; then
                        pass "テスト結果 XML / TRX 検証確認: ${VERIFIED_COUNT} 件（対象ルート ${#TARGET_ROOT_INDICES[@]} 箇所）"
                        if [[ "$CODE_COUNT" -eq 0 ]]; then
                            pass "テストエビデンス鮮度確認: 監視対象コードファイル 0 件（鮮度 PASS）"
                        else
                            oldest_target_iso="$(format_epoch_utc "$OLDEST_TARGET_MTIME")"
                            newest_code_iso="$(format_epoch_utc "$MAX_CODE_MTIME")"
                            pass "テストエビデンス鮮度確認: 対象ラン最古結果 (${oldest_target_iso}) >= 最新コード (${newest_code_iso})"
                        fi
                    fi
                fi
            fi
        fi
    fi

    # 未コミット変更ゼロ検査（--skip-git-check なし かつ .git 存在時）
    if [[ "$SKIP_GIT_CHECK" -eq 0 && "$EV_IS_INVALID" -eq 0 && -e "$ROOT/.git" ]]; then
        STATUS_ARGS=(status --porcelain -- . ':(exclude)openspec' ':(exclude)*.md' ':(exclude)*.MD' ':(exclude).gitignore' ':(exclude)**/TestResults')
        for ex_rel in "${EV_EXCLUDE_RELS[@]}"; do
            if [[ -n "$ex_rel" ]]; then
                STATUS_ARGS+=(":(exclude)${ex_rel}")
            fi
        done

        TMP_ST_OUT="$TMP_DIR/git_status.out"
        TMP_ST_ERR="$TMP_DIR/git_status.err"
        if ! git -C "$ROOT" -c core.quotepath=false "${STATUS_ARGS[@]}" >"$TMP_ST_OUT" 2>"$TMP_ST_ERR"; then
            st_err="$(tr '\r\n' '  ' < "$TMP_ST_ERR")"
            fail "git status の実行に失敗しました: ${st_err}。git リポジトリの状態を確認してください"
        else
            DIRTY_ENTRIES=()
            while IFS= read -r st_line; do
                st_line="${st_line//$'\r'/}"
                [[ -z "${st_line// /}" ]] && continue
                path_part="$st_line"
                if [[ "${#st_line}" -gt 3 ]]; then
                    path_part="$(trim_ws "${st_line:3}")"
                fi
                case "$path_part" in
                    *.[Mm][Dd]) continue ;;
                esac
                if is_testresults_path "$path_part"; then
                    continue
                fi
                if is_excluded_by_ev_roots "$path_part"; then
                    continue
                fi
                DIRTY_ENTRIES+=("$path_part")
            done < "$TMP_ST_OUT"

            if [[ "${#DIRTY_ENTRIES[@]}" -gt 0 ]]; then
                JOINED_DIRTY="$(IFS=', '; echo "${DIRTY_ENTRIES[*]}")"
                fail "監視対象コード・テストに未コミットまたは未追跡の変更が残っています: ${JOINED_DIRTY}。変更をステージ・コミット（git add && git commit）してから Gate 3 を再実行してください"
            else
                pass "Git ワーキングツリー確認: 監視対象コード・テストの未コミット変更なし"
            fi
        fi
    fi
fi

# --- 結果サマリ ---------------------------------------------------------------
if [[ "$FAILURES" -gt 0 ]]; then
    echo "=== Gate [$GATE] FAILED (${FAILURES} 件の未達項目) ==="
    exit 1
fi

echo "=== Gate [$GATE] PASSED ==="
exit 0
