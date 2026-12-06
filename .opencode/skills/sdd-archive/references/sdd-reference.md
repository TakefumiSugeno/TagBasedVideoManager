# SDD 詳細リファレンス（sdd-archive）

本書は `sdd-archive` スキル内で参照する自己完結リファレンスです。全体共通規約は `AGENTS.md`（`AGENTS.openspec.md`）を正本とし、本書には Archive フェーズ固有の Gate 3 機械検査条件・Git/PR ルール・CLI コマンドを格納しています。

---

## 1. Archive フェーズの責務（LLM サブエージェント起動ゼロ）

- 実装・仕様・設計・SSoT 整合・ロールバック安全性の検証は、UAT 前の `sdd-apply`（**2-5 DoD 一括実行** ＋ **2-6 Apply 完了時 Verify（`se-reviewer` 1 体）**）で完了済みとする。
- したがって Archive フェーズでは **LLM サブエージェントを一切起動しない（起動ゼロ）**。親エージェントが `handover.md` の整備と Gate 3 機械検証、および `openspec archive`・Push・PR 作成のみを実行する。

---

## 2. 完了基準（DoD）と機械的フェーズゲート（Gate 3）

| ゲート     | 実行タイミング                    | 検証コマンド                                                                 | 機械検査される通過条件                                                                                                                                                                                                                                                                                                                                                                                                                                                  |
| :--------- | :-------------------------------- | :--------------------------------------------------------------------------- | :---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Gate 3** | UAT 承認後、`openspec archive` 前 | `pwsh ./openspec/scripts/verify-gate.ps1 -Gate archive -ChangeName "<name>"` | ・`tasks.md` の未完了タスク（`- [ ]`）が 0 件<br>・`reviews.md` 末尾ブロックが `- **フェーズ**: apply-verify`・`- **レビュアー**: se`・`- **LGTM**: true`<br>・`handover.md` が記入済み（未記入プレースホルダ 0、`- **UAT承認**: 承認済み` あり、有効 `[HOLD-01]` タグを全件転記）<br>・`test/TestResults/` 配下に有効・整形式かつ最新コード `mtime` より新しいテスト結果 XML が存在し、failures/errors/failed が 0 件、監視対象コード・テストに未コミット変更がないこと |

---

## 3. Git / Push / Pull Request / Merge ルール（Archive フェーズ）

1. **Archive 完了後の Commit（Gate 3 通過後）**:
   - `openspec archive "<change-name>"` を実行し、更新されたメイン仕様（`openspec/specs/`）、アーカイブされた変更（`openspec/changes/archive/`）、関連ドキュメントを自動フォーマット後に `chore(<change-name>): archive change and sync specs` でコミットする。
2. **Push & PR 自動作成**:
   - **Push**: トピックブランチへの push（`git push -u origin <branch>`）を自動実行する。
   - **PR 作成**: `openspec/templates/pr_body.md` に従い `gh pr create --base develop --head <branch> --title "<type>(<scope>): <subject>" --body-file <PR本文ファイル>` を実行する（ローカルブランチはトピックブランチのまま終了）。
   - **マージ**: 人間によるレビュー承認後、**Merge commit**（`gh pr merge <PR番号> --merge --delete-branch`）で統合する（Squash / Rebase merge は禁止）。
3. **禁止事項（ハードガードレール）**:
   - `develop` および `main` への直接コミット・直接 push
   - `verify-gate.ps1 -Gate archive` を通過せずに行う `openspec archive` 実行
   - **ユーザー承認なしでの PR マージ**
   - テストエビデンス（`test/TestResults/`）・カバレッジレポート・秘密情報（`.env` 等）の commit

---

## 4. OpenSpec CLI & ゲートコマンド リファレンス

```bash
# 進捗・検証
openspec status --change "<name>" --json
openspec validate "<name>"

# Gate 3 検証（PowerShell 版 / Bash 版）
pwsh ./openspec/scripts/verify-gate.ps1 -Gate archive -ChangeName "<name>"
./openspec/scripts/verify-gate.sh --gate archive --change-name "<name>"

# アーカイブ実行（Gate 3 通過後）
openspec archive "<name>"
```
