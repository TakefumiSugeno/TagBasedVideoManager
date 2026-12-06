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
trim_ws() {
    local s="$1"
    s="${s#"${s%%[![:space:]]*}"}"
    s="${s%"${s##*[![:space:]]}"}"
    printf '%s' "$s"
}

get_mtime_epoch() {
    local f="$1"
    if stat -c '%Y' "$f" >/dev/null 2>&1; then
        stat -c '%Y' "$f"
    else
        stat -f '%m' "$f"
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
EV_REL=""
EV_FULL=""
EV_IS_INSIDE=1
EV_EXCLUDE_REL=""
EV_EXCLUDE_PREFIX=""

resolve_evidence_dir() {
    local requested
    requested="$(trim_ws "$EVIDENCE_DIR")"
    local ev_placeholder="{{"'EVIDENCE_DIR}}'
    EV_IS_INVALID=0
    EV_ERROR_MSG=""

    if [[ -z "$requested" || "$requested" == "$ev_placeholder" ]]; then
        if [[ -d "$ROOT/test-results" ]]; then
            EV_REL="test-results"
        elif [[ -d "$ROOT/test/TestResults" ]]; then
            EV_REL="test/TestResults"
        else
            EV_REL="test-results"
        fi
        EV_FULL="$ROOT/$EV_REL"
        EV_IS_INSIDE=1
        EV_EXCLUDE_REL="$EV_REL"
        EV_EXCLUDE_PREFIX="$EV_REL/"
        return
    fi

    if [[ "$requested" =~ (^|[/\\])\.\.([/\\]|$) ]]; then
        EV_IS_INVALID=1
        EV_ERROR_MSG="不正な --evidence-dir 指定です（'..' を含むパス参照は許可されていません）: $requested"
        EV_REL="$requested"
        EV_FULL=""
        EV_IS_INSIDE=0
        EV_EXCLUDE_REL=""
        EV_EXCLUDE_PREFIX=""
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
        if [[ -d "$norm" ]]; then
            EV_FULL="$(cd "$norm" && pwd)"
        else
            EV_FULL="$norm"
        fi
        local root_slash="${ROOT%/}/"
        if [[ "$EV_FULL" == "$ROOT" ]]; then
            EV_REL="."
            EV_IS_INSIDE=1
            EV_EXCLUDE_REL=""
            EV_EXCLUDE_PREFIX=""
        elif [[ "$EV_FULL" == "$root_slash"* ]]; then
            EV_REL="${EV_FULL#"$root_slash"}"
            EV_IS_INSIDE=1
            EV_EXCLUDE_REL="$EV_REL"
            EV_EXCLUDE_PREFIX="$EV_REL/"
        else
            EV_IS_INVALID=1
            EV_ERROR_MSG="不正な --evidence-dir 指定です（プロジェクトルート外への参照は許可されていません）: $requested"
            EV_REL="$norm"
            EV_IS_INSIDE=0
            EV_EXCLUDE_REL=""
            EV_EXCLUDE_PREFIX=""
        fi
    else
        EV_REL="$norm"
        EV_FULL="$ROOT/$norm"
        EV_IS_INSIDE=1
        if [[ "$norm" == "." ]]; then
            EV_EXCLUDE_REL=""
            EV_EXCLUDE_PREFIX=""
        else
            EV_EXCLUDE_REL="$norm"
            EV_EXCLUDE_PREFIX="$norm/"
        fi
    fi
}

# --- Gate 0: Git ブランチ安全チェック -----------------------------------------
if [[ "$SKIP_GIT_CHECK" -eq 0 && -e "$ROOT/.git" ]]; then
    BRANCH="$(git -C "$ROOT" branch --show-current 2>/dev/null | tr -d '\r' || true)"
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
SKIP_SPECS="False"
if [[ -f "$OPENSPEC_YAML" ]] && grep -Eq '^[[:space:]]*skip_specs:[[:space:]]*true([[:space:]]|$)' "$OPENSPEC_YAML"; then
    SKIP_SPECS="True"
fi

PROPOSAL_PATH="$CHANGE_DIR/proposal.md"
if [[ -z "$LEVEL" ]]; then
    if [[ -f "$OPENSPEC_YAML" ]]; then
        DETECTED="$(sed -nE 's/^[[:space:]]*level:[[:space:]]*(L[123]).*/\1/p' "$OPENSPEC_YAML" | tr -d '\r' | head -n 1)"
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
        if [[ -d "$CHANGE_DIR/specs" ]]; then
            SPEC_COUNT="$(find "$CHANGE_DIR/specs" -type f -name 'spec.md' | wc -l | tr -d ' ')"
        fi
        if [[ "$SPEC_COUNT" -eq 0 ]]; then
            fail "specs/**/spec.md が存在しません（仕様変更がない場合は .openspec.yaml に 'skip_specs: true' を設定してください）"
        else
            pass "デルタ仕様確認: ${SPEC_COUNT} ファイル"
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

    SKIPPED_FILES=()
    for td in "$ROOT/test" "$ROOT/tests"; do
        [[ -d "$td" ]] || continue
        while IFS= read -r -d '' f; do
            if grep -Eq '\b(it|test|describe)\.skip[[:space:]]*\(|\b(xit|xdescribe|xtest)[[:space:]]*\(|\[(Fact|Theory)[[:space:]]*\([^]]*Skip[[:space:]]*=|^[[:space:]]*It[[:space:]]+["'\''].+["'\''][[:space:]]+-Skip\b' "$f"; then
                REL="${f#"$ROOT"/}"
                SKIPPED_FILES+=("$REL")
            fi
        done < <(find "$td" -type d \( -name 'node_modules' -o -name 'bin' -o -name 'obj' -o -name 'TestResults' -o -name '.git' \) -prune -o -type f \( -name '*.ts' -o -name '*.tsx' -o -name '*.js' -o -name '*.mjs' -o -name '*.cjs' -o -name '*.fs' -o -name '*.cs' -o -name '*.py' -o -name '*.ps1' -o -name '*.sh' \) -print0)
    done

    if [[ "${#SKIPPED_FILES[@]}" -gt 0 ]]; then
        JOINED="$(IFS=', '; echo "${SKIPPED_FILES[*]}")"
        fail "Skip / Ignore 状態のテストが放置されています: $JOINED"
    else
        pass "Skip / Ignore テスト放置なし"
    fi
fi

# --- Gate 3: Archive ゲート（Definition of Done） -----------------------------
inspect_test_xml() {
    local xml_file="$1"
    LC_ALL=C awk '
    function scan_tag_end(str, start_pos,    i, n, ch, q) {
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
    function parse_test_attrs(attr_str,    pos, n, start, aname, aval, q) {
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

            if (aname == "tests" || aname == "total") {
                if (aval ~ /^[0-9]+$/) total_tests += (aval + 0)
            } else if (aname == "failures" || aname == "errors" || aname == "failed") {
                if (aval ~ /^[1-9][0-9]*$/) {
                    fail_details = (fail_details == "" ? aname "=" aval : fail_details ", " aname "=" aval)
                }
            }
        }
    }
    BEGIN {
        utf8_bom = sprintf("%c%c%c", 239, 187, 191)
        buf = ""
    }
    {
        if (NR == 1 && substr($0, 1, 3) == utf8_bom) {
            $0 = substr($0, 4)
        }
        gsub(/\r/, "", $0)
        buf = (buf == "" ? $0 : buf " " $0)
    }
    END {
        s = buf
        depth = 0
        broken = 0
        has_test_tag = 0
        total_tests = 0
        fail_details = ""

        while (length(s) > 0) {
            lt = index(s, "<")
            if (lt == 0) break
            s = substr(s, lt)

            if (substr(s, 1, 4) == "<!--") {
                ed = index(s, "-->")
                if (ed == 0) { broken = 1; break }
                s = substr(s, ed + 3)
                continue
            }
            if (substr(s, 1, 9) == "<![CDATA[") {
                ed = index(s, "]]>")
                if (ed == 0) { broken = 1; break }
                s = substr(s, ed + 3)
                continue
            }
            if (substr(s, 1, 2) == "<?") {
                ed = index(s, "?>")
                if (ed == 0) { broken = 1; break }
                s = substr(s, ed + 2)
                continue
            }
            if (substr(s, 1, 2) == "<!") {
                ed = scan_tag_end(s, 3)
                if (ed == 0) { broken = 1; break }
                s = substr(s, ed + 1)
                continue
            }

            gt = scan_tag_end(s, 2)
            if (gt == 0) { broken = 1; break }
            tag = substr(s, 1, gt)
            s = substr(s, gt + 1)

            if (substr(tag, 1, 2) == "</") {
                tname = substr(tag, 3, length(tag) - 3)
                gsub(/^[ \t\r\n]+|[ \t\r\n]+$/, "", tname)
                if (depth <= 0 || stack[depth] != tname) {
                    broken = 1
                    break
                }
                depth--
                continue
            }

            is_self = (substr(tag, length(tag) - 1, 2) == "/>")
            inner = substr(tag, 2, length(tag) - (is_self ? 3 : 2))
            tname = inner
            sub(/[ \t\r\n].*$/, "", tname)
            if (tname == "") { broken = 1; break }

            if (!is_self) {
                depth++
                stack[depth] = tname
            }

            if (tname ~ /^(testsuites?|test-run|test-results)$/) {
                has_test_tag = 1
                attr_part = substr(inner, length(tname) + 1)
                parse_test_attrs(attr_part)
            }
        }

        if (depth != 0) broken = 1
        if (!has_test_tag) {
            print "STATUS=SKIP"
        } else if (broken) {
            print "STATUS=BROKEN"
        } else {
            print "STATUS=OK"
            print "TOTAL=" total_tests
            print "FAILS=" fail_details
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

    # テスト結果 XML 検証 & 鮮度比較
    resolve_evidence_dir
    VALID_XML_COUNT=0
    OLDEST_XML_MTIME=""
    OLDEST_XML_REL=""

    if [[ "$EV_IS_INVALID" -eq 1 ]]; then
        fail "$EV_ERROR_MSG"
    elif [[ ! -d "$EV_FULL" ]]; then
        fail "テストエビデンスディレクトリが存在しません: ${EV_REL}（テストを実行して XML レポートを出力してください。例: pwsh -NoProfile -Command 'Invoke-Pester ...' / npm test / pytest --junitxml=...）"
    else
        HAS_EMPTY_OR_BROKEN_XML=0
        ROOT_SLASH="${ROOT%/}/"
        ensure_tmp_dir
        TMP_XML_LIST="$TMP_DIR/xml_list.bin"
        find "$EV_FULL" -type f -name '*.xml' -print0 > "$TMP_XML_LIST"

        while IFS= read -r -d '' xf; do
            if [[ "$xf" == "$ROOT_SLASH"* ]]; then
                rel_xml="${xf#"$ROOT_SLASH"}"
            else
                rel_xml="$(basename "$xf")"
            fi

            if [[ ! -s "$xf" ]]; then
                fail "テスト結果 XML が空（0 バイト）です: ${rel_xml}（空ファイルを削除し、テストを再実行してください: pwsh -NoProfile -Command 'Invoke-Pester ...'）"
                HAS_EMPTY_OR_BROKEN_XML=1
                continue
            fi

            xml_res="$(inspect_test_xml "$xf")"
            xml_status="" xml_total=0 xml_fails=""
            while IFS='=' read -r k v; do
                case "$k" in
                    STATUS) xml_status="$v" ;;
                    TOTAL)  xml_total="$v" ;;
                    FAILS)  xml_fails="$v" ;;
                esac
            done <<< "$xml_res"

            if [[ "$xml_status" == "SKIP" ]]; then
                continue
            elif [[ "$xml_status" == "BROKEN" ]]; then
                fail "テスト結果 XML の構文が破損しています: ${rel_xml}（破損ファイルを削除してテストを再実行してください）"
                HAS_EMPTY_OR_BROKEN_XML=1
                continue
            fi

            if [[ "$xml_total" -le 0 ]]; then
                fail "テスト結果 XML の実行テスト総数が 0 件です: ${rel_xml}（有効なテストを実行して XML を再出力してください: pwsh -NoProfile -Command 'Invoke-Pester ...'）"
                HAS_EMPTY_OR_BROKEN_XML=1
                continue
            fi

            if [[ -n "$xml_fails" ]]; then
                fail "テスト結果 XML に失敗/エラーが記録されています: ${rel_xml} (${xml_fails})。問題を修正し、テストを再実行してください（例: pwsh -NoProfile -Command 'Invoke-Pester ...'）"
            fi

            xml_mtime="$(get_mtime_epoch "$xf")"
            VALID_XML_COUNT=$((VALID_XML_COUNT + 1))
            if [[ -z "$OLDEST_XML_MTIME" || "$xml_mtime" -lt "$OLDEST_XML_MTIME" ]]; then
                OLDEST_XML_MTIME="$xml_mtime"
                OLDEST_XML_REL="$rel_xml"
            fi
        done < "$TMP_XML_LIST"

        if [[ "$VALID_XML_COUNT" -eq 0 ]]; then
            if [[ "$HAS_EMPTY_OR_BROKEN_XML" -eq 0 ]]; then
                fail "有効なテスト結果 XML が 0 件です: ${EV_REL}（テストを実行して結果 XML を出力してください。例: pwsh -NoProfile -Command 'Invoke-Pester ...'）"
            fi
        else
            pass "テスト結果 XML 検証確認: ${VALID_XML_COUNT} 件"

            IS_GIT_REPO=0
            [[ -e "$ROOT/.git" ]] && IS_GIT_REPO=1
            ENUM_FAILED=0
            ensure_tmp_dir
            TMP_CANDIDATES="$TMP_DIR/git_ls.out"

            if [[ "$IS_GIT_REPO" -eq 1 ]]; then
                TMP_LS_ERR="$TMP_DIR/git_ls.err"
                if ! git -C "$ROOT" -c core.quotepath=false ls-files -z --cached --others --exclude-standard >"$TMP_CANDIDATES" 2>"$TMP_LS_ERR"; then
                    ls_err="$(tr '\r\n' '  ' < "$TMP_LS_ERR")"
                    fail "git ls-files の実行に失敗しました: ${ls_err}。git status 等でリポジトリ状態を確認してください"
                    ENUM_FAILED=1
                fi
            else
                find "$ROOT" -type d \( -name 'openspec' -o -name '.git' -o -name 'node_modules' -o -name 'bin' -o -name 'obj' -o -name '__pycache__' -o -name '.pytest_cache' -o -name '.venv' -o -name 'dist' -o -name 'coverage' -o -name 'TestResults' \) -prune -o -type f -print0 > "$TMP_CANDIDATES"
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
                    if [[ -n "$EV_EXCLUDE_PREFIX" && ( "$rel" == "$EV_EXCLUDE_REL" || "$rel" == "$EV_EXCLUDE_PREFIX"* ) ]]; then
                        continue
                    fi

                    full="$ROOT/$rel"
                    if [[ -f "$full" ]]; then
                        CODE_COUNT=$((CODE_COUNT + 1))
                        mt="$(get_mtime_epoch "$full")"
                        if [[ "$mt" -gt "$MAX_CODE_MTIME" ]]; then
                            MAX_CODE_MTIME="$mt"
                            NEWEST_CODE_REL="$rel"
                        fi
                    fi
                done < "$TMP_CANDIDATES"

                if [[ "$CODE_COUNT" -eq 0 ]]; then
                    pass "テストエビデンス鮮度確認: 監視対象コードファイル 0 件（鮮度 PASS）"
                else
                    OLDEST_ISO="$(format_epoch_utc "$OLDEST_XML_MTIME")"
                    NEWEST_ISO="$(format_epoch_utc "$MAX_CODE_MTIME")"
                    if (( OLDEST_XML_MTIME + 1 < MAX_CODE_MTIME )); then
                        fail "テスト結果 XML が最新のコード変更より古くなっています（最古 XML: ${OLDEST_XML_REL} [${OLDEST_ISO}] < 最新コード: ${NEWEST_CODE_REL} [${NEWEST_ISO}]）。古い XML を削除してテストを再実行してください（例: rm -f '${EV_REL}'/*.xml && pwsh -NoProfile -Command 'Invoke-Pester ...'）"
                    else
                        pass "テストエビデンス鮮度確認: 最古 XML (${OLDEST_ISO}) >= 最新コード (${NEWEST_ISO})"
                    fi
                fi
            fi
        fi
    fi

    # 未コミット変更ゼロ検査（--skip-git-check なし かつ .git 存在時）
    if [[ "$SKIP_GIT_CHECK" -eq 0 && "$EV_IS_INVALID" -eq 0 && -e "$ROOT/.git" ]]; then
        STATUS_ARGS=(status --porcelain -- . ':(exclude)openspec' ':(exclude)*.md' ':(exclude)*.MD' ':(exclude).gitignore')
        if [[ -n "$EV_EXCLUDE_REL" ]]; then
            STATUS_ARGS+=(":(exclude)${EV_EXCLUDE_REL}")
        fi

        ensure_tmp_dir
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
                if [[ -n "$EV_EXCLUDE_REL" && ( "$path_part" == "$EV_EXCLUDE_REL" || "$path_part" == "$EV_EXCLUDE_PREFIX"* ) ]]; then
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
