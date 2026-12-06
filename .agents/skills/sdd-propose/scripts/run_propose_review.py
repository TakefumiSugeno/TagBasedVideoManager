#!/usr/bin/env python3
"""Antigravity CLI run_workflow 用 Propose レビュー並列実行スクリプト。"""

from contextlib import nullcontext
import re
import sys

_agent = globals().get("agent")
_parallel = globals().get("parallel")
if not callable(_agent) or not callable(_parallel):
    sys.stderr.write(
        "[sdd-propose] このスクリプトは Antigravity CLI の run_workflow ツール専用です。\n"
        "代替手順: .agents/skills/sdd-propose/SKILL.md または .agents/skills/sdd-propose/references/antigravity-orchestration.md に従い、\n"
        "invoke_subagent (Model: 'pro') で user-reviewer / se-reviewer を実行してください。\n"
    )
    sys.exit(2)

ROLE_SECTIONS = {
    "user-reviewer": (
        "## 1. 仕様書（`specs/**/spec.md`）のブラインド比較レビュー",
        "## 4. UIモック（`mockup.html`）の初心者ペルソナ検証（UI変更時のみ）",
    ),
    "se-reviewer": (
        "## 2. 設計書（`design.md`）の故障シミュレーション",
        "## 3. テスト計画書（`test_plan.md`）の死角告発",
        "## 5. タスクリスト（`tasks.md`）の手戻りリスク検証",
    ),
}
ROLES = tuple(ROLE_SECTIONS)
CHECKLIST = "openspec/templates/checklist_propose.md"
RECORD_TEMPLATE = "openspec/templates/review_record.md"
SCHEMA = {"type": "string", "description": f"{RECORD_TEMPLATE} 形式のレビュー結果テキスト"}
_CHANGE_NAME_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]*$")


def _get_args() -> dict:
    raw_args = globals().get("args")
    if not isinstance(raw_args, dict):
        raise ValueError("args dictionary with 'change_name' is required (例: args={'change_name': '<change-name>'})")
    return raw_args


def _resolve_change_name() -> str:
    raw_args = _get_args()
    raw_name = raw_args.get("change_name") if "change_name" in raw_args else raw_args.get("change")
    if not isinstance(raw_name, str):
        raise ValueError("change_name must be a non-empty string (例: args={'change_name': '<change-name>'})")
    name = raw_name.strip()
    if not _CHANGE_NAME_RE.fullmatch(name):
        raise ValueError(f"Invalid change_name: {raw_name!r} (英数字・'.'・'_'・'-' のみ指定可、先頭は英数字)")
    return name


def _resolve_roles() -> tuple[str, ...]:
    raw_roles = _get_args().get("roles")
    if raw_roles is None:
        return ROLES
    if isinstance(raw_roles, str):
        candidates = [part.strip() for part in raw_roles.split(",")]
    elif isinstance(raw_roles, (list, tuple)):
        if not all(isinstance(item, str) for item in raw_roles):
            raise ValueError("roles entries must be strings")
        candidates = [item.strip() for item in raw_roles]
    else:
        raise ValueError(f"roles must be a list/tuple or comma-separated string, got {type(raw_roles).__name__}")

    if not candidates or any(role not in ROLES for role in candidates):
        raise ValueError(f"roles must be a non-empty subset of {ROLES}: {candidates!r}")
    return tuple(dict.fromkeys(candidates))


def _build_prompt(role: str, change_name: str) -> str:
    if not isinstance(role, str) or role not in ROLE_SECTIONS:
        raise ValueError(f"Invalid role: {role!r} (allowed: {ROLES})")
    if not isinstance(change_name, str) or not _CHANGE_NAME_RE.fullmatch(change_name):
        raise ValueError(f"Invalid change_name: {change_name!r}")
    sections_text = "\n".join(f"  - {sec}" for sec in ROLE_SECTIONS[role])
    return (
        f"ロール定義 `openspec/agents/{role}.md` に従い、変更 `{change_name}` "
        f"（`openspec/changes/{change_name}/` 配下）の Propose レビューを実施してください。\n"
        f"- 担当チェックリスト: `{CHECKLIST}` のうち以下の担当セクションおよび総合判定のみを検証すること（他ロール担当セクションは対象外）:\n"
        f"{sections_text}\n"
        f"- 単一ライター原則: `reviews.md` 等を直接編集せず、`{RECORD_TEMPLATE}` 形式のテキストのみを返却すること。"
    )


def main():
    change_name = _resolve_change_name()
    roles = _resolve_roles()
    phase_fn = globals().get("phase")
    log_fn = globals().get("log")
    if callable(log_fn):
        log_fn(f"[sdd-propose] Propose Review: {change_name} roles={list(roles)}")
    ctx = phase_fn("Propose Review") if callable(phase_fn) else nullcontext()
    with ctx:
        return _parallel(
            roles,
            lambda r: _agent(prompt=_build_prompt(r, change_name), schema=SCHEMA, role=r, model="pro"),
        )


main()
