# SDD 詳細リファレンス（sdd-apply）

本書は `sdd-apply` スキル内で参照する自己完結リファレンスです。全体共通規約は `AGENTS.md`（`AGENTS.openspec.md`）を正本とし、本書には Apply フェーズ固有の基準・ゲート詳細・コマンドを格納しています。

---

## 1. サブエージェント分業・モデルティア・レビュー規律

同一エージェントがテストと実装の両方を担当すると「実装に合わせた甘いテスト」や「テストの期待値改ざん」が起きるため、以下のロールを別コンテキストのサブエージェントとして起動する（Gemini 3.8 Flash は非推奨のため採用しない）。

| ロール             | 定義ファイル                        | `model_tier` / `thinking` / `write_tools` | Apply での担当箇所                                                                                                                |
| ------------------ | ----------------------------------- | ----------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------- |
| **QA Tester**      | `openspec/agents/qa-tester.md`      | `flash` / `high` / `true`                 | グループ対象ケース ID（`UT-xx` 等）の先行 Red テストおよび結合/E2E テスト実装。**プロダクションコード編集禁止**                   |
| **PG Implementer** | `openspec/agents/pg-implementer.md` | `flash` / `medium` / `true`               | Red テストを通すプロダクションコード実装（Green）と Refactor。**既存テスト改ざん・skip 化・TODO 放置禁止**                        |
| **PG Reviewer**    | `openspec/agents/pg-reviewer.md`    | `pro` / `high` / `false`                  | グループ実装の暗黙の仮定・例外握りつぶし告発・30% 削減リファクタ提案（`openspec/templates/checklist_apply_impl.md` §2〜§3）       |
| **QA Reviewer**    | `openspec/agents/qa-reviewer.md`    | `pro` / `high` / `true`                   | グループ実装の Adversarial QA（`checklist_apply_impl.md` §1）およびテストレビュー（`openspec/templates/checklist_apply_test.md`） |
| **SE Reviewer**    | `openspec/agents/se-reviewer.md`    | `pro` / `high` / `false`                  | L3/設計変更時のグループレビュー、および **2-6 Apply 完了時 Verify（`openspec-verify-change` または `verify-fallback.md`）**       |
| **User Reviewer**  | `openspec/agents/user-reviewer.md`  | `pro` / `high` / `false`                  | （Propose フェーズ担当。Apply 完了後に仕様変更の差し戻しが発生した場合のみ Propose 再レビューを実施）                             |

### レビュー・エスカレーション規律

1. **単一ライター・スコープ限定**: `reviews.md` と `tasks.md` への書き込みは親エージェント（司令塔）のみが行い、サブエージェントは `openspec/templates/review_record.md` 形式のテキストまたは作業サマリのみ返却する。入力は対象グループのケース ID・関連セクション・`git diff` に限定する。
2. **差分限定再レビュー（Cycle 2+）**: 直前サイクルで `LGTM: false` だったロール（および修正により担当成果物へ仕様変更が波及したロール）のみを起動し、修正差分と未解消指摘のみを検証する。
3. **最大 3 サイクルとエスカレーション**: グループレビューおよび Apply 完了時 Verify ともに、最大 3 サイクルで `LGTM: true` にならなければユーザーへエスカレーションする。
4. **保留指摘タグ**: `Minor` / `Suggestion` で保留とした指摘は `[HOLD-01]` 形式の 2 桁以上の連番タグを付与して `reviews.md` に記録し、Archive 時に `handover.md` へ全件転記する。

---

## 2. テスト網羅性基準（C0 / C1 / C2・結合・E2E）

`openspec/changes/<name>/test_plan.md` のトレーサビリティマトリクスおよび C2 デシジョンテーブルに基づき、以下の基準を達成する。

| テストレベル                 | 網羅指標                                                                                   | 目標基準（デフォルト）                                                                  | 必須設計技法・検証内容                                                                                                                                                                                                                       |
| :--------------------------- | :----------------------------------------------------------------------------------------- | :-------------------------------------------------------------------------------------- | :------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **単体テスト (Unit)**        | **C0（命令網羅 / Line）**<br>**C1（分岐網羅 / Branch）**<br>**C2（条件網羅 / Condition）** | 全体 **80%+** / 差分 **90%+**<br>全体 **80%+** / 差分 **85%+**<br>対象複合条件 **100%** | ・**同値分割・境界値分析**: 数値（`min-1`/`min`/`max`/`max+1`/`0`/負数）、文字列（空/空白/1文字/上限±1）、配列（`[]`/1件/上限±1）、日時境界<br>・**デシジョンテーブル**: 複合条件の全真偽組<br>・**外部 I/O 以外のモックとトートロジー禁止** |
| **結合テスト (Integration)** | **IF 契約網羅**<br>**状態遷移網羅（0/1-switch）**                                          | 全外部/DB 境界 **100%**<br>全状態遷移 **100%**                                          | ・正常往復＋シリアライズ境界＋トランザクションロールバック<br>・**異常系注入（Fault Injection）**: 4xx/5xx、Timeout、切断、DB 制約違反<br>・有効遷移（0-switch）＋無効遷移拒否（1-switch）・冪等性                                           |
| **E2E テスト (End-to-End)**  | **仕様 Scenario 網羅率**<br>**主要ジャーニー網羅**                                         | `specs/` 全 Scenario **100%**                                                           | ・① **Happy Path**、② **Zero-State / 初回起動 Path**、③ **Negative / Recovery Path**<br>・UI 変更時は実ブラウザ/実ウィンドウ描画＋PNG キャプチャ                                                                                             |

### 不具合修正（`fix/<change-name>`）時の専用 TDD プロトコル

1. **根本原因（Root Cause）の特定**: 現象の対症療法ではなく、原因を `proposal.md` と `design.md` に明記する。
2. **再現テスト（Red）の先行作成**: 修正前のコードで確実に失敗する回帰テストを `qa-tester` で最初に作成する。
3. **最小修正（Green）と横展開チェック**: `pg-implementer` で修正後、同種バグの横展開有無を確認する。

---

## 3. 完了基準（DoD）と機械的フェーズゲート

| ゲート     | 実行タイミング                         | 検証コマンド                                                                 | 通過条件                                                                                                                    |
| :--------- | :------------------------------------- | :--------------------------------------------------------------------------- | :-------------------------------------------------------------------------------------------------------------------------- |
| **Gate 1** | Apply 着手前（事前確認）               | `pwsh ./openspec/scripts/verify-gate.ps1 -Gate propose -ChangeName "<name>"` | 必須成果物完備、登場ロール別最新 `LGTM: true`、保留タグ整合                                                                 |
| **Gate 2** | Apply グループの `[x]` 更新・commit 前 | `pwsh ./openspec/scripts/verify-gate.ps1 -Gate apply -ChangeName "<name>"`   | フォーマット差分 0、静的解析エラー 0、全テスト Pass、C0/C1/C2 達成、`skip` 放置 0、`reviews.md` の最新ロール別 `LGTM: true` |
| **Gate 3** | UAT 承認後・`openspec archive` 実行前  | `pwsh ./openspec/scripts/verify-gate.ps1 -Gate archive -ChangeName "<name>"` | 未完了タスク 0、末尾レビューが `apply-verify`/`se`/`LGTM: true`、`handover.md` UAT 承認済み・`[HOLD-01]` 転記・XML 鮮度 OK  |

---

## 4. 自動フォーマットと Git コミット規律（Apply フェーズ）

1. **自動フォーマット**: ファイル更新時・テスト実行前・コミット前に `AGENTS.md` のフォーマッタおよびリンターを実行する。
2. **グループ完了時の Commit（Gate 2 通過後）**: `verify-gate.ps1 -Gate apply` が `PASSED` になってから `tasks.md` を `[x]` に更新し、Conventional Commits（`feat|fix|docs|refactor|test|chore|review|spec`）でコミットする。
3. **禁止事項**: `develop` / `main` 直作業、ゲート未通過での `[x]` 更新、既存テスト改ざん・`skip` 化、テストエビデンス（`test/TestResults/`）・秘密情報の commit。

---

## 5. OpenSpec CLI & ゲートコマンド リファレンス

```bash
# 実装指示・進捗確認
openspec instructions apply --change "<name>" --json
openspec status --change "<name>" --json
openspec validate "<name>"

# フェーズゲート検証（PowerShell 版 / Bash 版）
pwsh ./openspec/scripts/verify-gate.ps1 -Gate propose -ChangeName "<name>"
pwsh ./openspec/scripts/verify-gate.ps1 -Gate apply   -ChangeName "<name>"
./openspec/scripts/verify-gate.sh --gate propose --change-name "<name>"
./openspec/scripts/verify-gate.sh --gate apply   --change-name "<name>"
```
