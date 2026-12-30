# Antigravity CLI 実行ガイド（sdd-archive）

本書は **Antigravity CLI で `sdd-archive` を実行する際** のオーケストレーション方針を定義する軽量ガイドです。

## 1. LLM サブエージェント起動ゼロの方針

- **Archive フェーズでは LLM サブエージェントを起動しない（起動ゼロ / 0 回）**。
- `se-reviewer` による全体整合・SSoT 整合・ロールバック安全性の確認（`apply-verify`）は、UAT 前の **Apply 完了時 Verify（`sdd-apply` ステップ 2-6）で実施済み** です。
- したがって本フェーズでは `define_subagent` / `run_workflow` / サブエージェント呼び出しを一切使用せず、親エージェント（メインセッション）のみが以下を順次実行します。

## 2. 親エージェントによる実行手順

1. **UAT 承認・事前条件の確認**: ユーザーの UAT 承認が得られており、最新のテスト結果 XML が `test/TestResults/` に出力済みで、監視対象コード・テストに未コミット変更がないことを確認する。
2. **`handover.md` の作成**: 親エージェントが単一ライターとして `openspec/templates/handover.md` から `openspec/changes/<change-name>/handover.md` を作成し、`- **UAT承認**: 承認済み (<YYYY-MM-DD>)`・テスト実績・`[HOLD-01]` 保留指摘を記載する。
3. **Gate 3 機械検証の実行**: `pwsh ./openspec/scripts/verify-gate.ps1 -Gate archive -ChangeName "<change-name>"`（または `./openspec/scripts/verify-gate.sh --gate archive --change-name "<change-name>"`）を実行し、`PASSED` を確認する。
4. **Archive・Push・PR 自動作成**: `openspec archive "<change-name>"` → 自動フォーマット・コミット → `git push` → `gh pr create` を実行し、PR URL とサマリをユーザーへ報告する。
