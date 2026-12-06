---
name: sdd-archive
description: "OpenSpec 変更の完了（Archive）フェーズを、UAT 承認済み確認・LLM サブエージェント起動ゼロでの handover.md 作成・Gate 3 機械検証・openspec archive 実行・PR 自動作成付きで実行する。UAT 承認後のアーカイブ、openspec archive、sdd-archive、変更の完了処理や PR 作成を依頼されたときに使う。"
---

# SDD Archive（UAT 承認後・Gate 3 機械検証・PR 自動作成）

Apply 完了時 Verify（`se-reviewer`）およびユーザーの **UAT 承認** を経て変更を完了させる、5 エージェント共通のスキルです。本フェーズでは **LLM サブエージェントを一切起動しない（起動ゼロ）** 構成とし、親エージェントが `handover.md` 作成 → Gate 3 機械検証 → `openspec archive` → Push & PR 自動作成を完遂します。

- 詳細リファレンス（Gate 3 機械検査条件・Git/PR ルール・CLI）: [references/sdd-reference.md](references/sdd-reference.md)
- Antigravity CLI での実行ガイド（LLM サブエージェント起動ゼロ運用）: [references/antigravity-orchestration.md](references/antigravity-orchestration.md)

## 開始条件と実行原則

- **開始条件（UAT 承認済み）**: `sdd-apply` の 2-5 DoD 一括実行・2-6 Apply 完了時 Verify（`reviews.md` 末尾が `- **フェーズ**: apply-verify`, `- **レビュアー**: se`, `- **LGTM**: true`）・ユーザーの **UAT 承認** がすべて完了していること（UAT 未承認または差し戻し時は `sdd-apply` に戻る）。
- **LLM サブエージェント起動ゼロ**: 品質・設計・SSoT 整合の検証は Apply 完了時 Verify で実施済みのため、Archive フェーズではサブエージェントを起動しない（0 回）。
- **親エージェント単一実行**: `handover.md` の作成・Gate 3 検証・`openspec archive`・コミット・PR 作成はすべて親エージェントが実行する。

## ステップ 1: 事前確認（DoD・UAT 承認・未コミット変更ゼロ）

1. `test/TestResults/`（既定: `test-results/`）に最新のテスト結果 XML が出力済みであり、監視対象コード・テストファイルに未コミット変更が残っていないこと（`git status --porcelain` で確認）を確かめる。
2. `README.md` や関連ドキュメントに変更内容の同期が必要であれば更新し、自動フォーマット後にコミットする。

## ステップ 2: `handover.md` の作成

`openspec/templates/handover.md` をもとに `openspec/changes/<change-name>/handover.md` を作成し、未記入プレースホルダを残さず以下を記録する。

- **UAT 承認記録**: メタデータ欄に `- **UAT承認**: 承認済み (<YYYY-MM-DD>)` を明記する（Gate 3 で機械検査される）。
- **変更サマリ**: What & Why（バグ修正時は根本原因と対応）。
- **テスト・カバレッジ実績**: 単体/結合/E2E 件数、C0/C1/C2 カバレッジ率、エビデンス出力先パス。
- **保留指摘の引き継ぎ（`[HOLD-01]` 等）**: `reviews.md` に記録された有効な保留指摘タグ（`[HOLD-01]` 等、解消済みタグを除く）を漏れなく転記する（該当なしの場合は「なし」）。
- **残課題・運用上の注意事項・ロールバック手順**: 将来の改善候補や運用注意点。

## ステップ 3: Gate 3 検証（機械的ゲート検証）

`handover.md` 作成後、**Gate 3 検証スクリプトを実行する**。

```powershell
pwsh ./openspec/scripts/verify-gate.ps1 -Gate archive -ChangeName "<change-name>"
```

※ Bash 環境の場合は `./openspec/scripts/verify-gate.sh --gate archive --change-name "<change-name>"` を実行する。`FAILED` の場合は出力された原因と回復コマンドに従って修正し、`PASSED` になってから次へ進む。

## ステップ 4: OpenSpec Archive 実行・コミット・PR 自動作成（自走完走）

Gate 3 通過後、以下のステップを自律的に完走させる。

1. アーカイブを実行する（デルタ仕様が `openspec/specs/` に同期され、`openspec/changes/archive/` へ移動される）:
   ```bash
   openspec archive "<change-name>"
   ```
2. 自動フォーマットを実行し、アーカイブ結果をコミットする:
   ```bash
   npx prettier --write "openspec/**/*.md"
   git add openspec/   # README.md 等を更新した場合は併せてステージング
   git commit -m "chore(<change-name>): archive change and sync specs"
   ```
3. トピックブランチをリモートへプッシュする:
   ```bash
   git push -u origin <current-branch>
   ```
4. `openspec/templates/pr_body.md` に従って PR 本文を作成し、GitHub CLI で `develop` 向け Pull Request を自動作成する:
   ```bash
   gh pr create --base develop --head <current-branch> --title "<type>(<change-name>): <subject>" --body-file <pr-body-file>
   ```
5. **PR の URL と変更・検証サマリを提示してセッションを完了する**:
   - ローカルブランチはトピックブランチ（`<current-branch>`）のままで終了する。
   - 人間による最終レビューと合意は GitHub PR 上で実施し、承認後に **Merge commit**（`--merge`）で統合する。**ユーザー承認なしで PR をマージしてはならない。**
     ```bash
     # 人間承認後のマージ例
     gh pr merge <PR番号> --merge --delete-branch
     ```
