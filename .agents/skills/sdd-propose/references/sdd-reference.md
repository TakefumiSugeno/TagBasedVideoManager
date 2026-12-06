# SDD 詳細リファレンス（sdd-propose）

本書は `sdd-propose` スキル内で参照する自己完結リファレンスです。全体共通規約は `AGENTS.md`（`AGENTS.openspec.md`）を正本とし、本書には Propose フェーズ固有の基準・ゲート条件・Git/CLI 手順を格納しています。

---

## 1. ディレクトリ構成と適用規模レベル（L1 / L2 / L3）

変更開始時に規模レベル（`L1` / `L2` / `L3`）を決定し、`.openspec.yaml`（`level: L2` 等）と `proposal.md` に明記する。

| 成果物 / 運用                      | L1（軽微: typo・設定・局所修正）     | L2（通常: 機能追加・仕様変更・通常バグ）                 | L3（大規模: アーキテクチャ・破壊的変更・DB変更） |
| ---------------------------------- | ------------------------------------ | -------------------------------------------------------- | ------------------------------------------------ |
| `proposal.md` / `tasks.md`         | 必須                                 | 必須                                                     | 必須（移行計画・ロールバック手順含む）           |
| `specs/**/spec.md` / `design.md`   | 仕様不変なら `skip_specs: true` 可   | 必須                                                     | 必須                                             |
| `test_plan.md`（軽量テスト計画）   | 任意（`tasks.md` 内に記載可）        | **必須**（目標・トレーサビリティ・C2 表の 3 セクション） | **必須**                                         |
| `mockup.html`（単一ファイル HTML） | 不要                                 | UI/UX 変更時は**必須**                                   | UI/UX 変更時は**必須**                           |
| Propose レビュー（担当限定）       | `se-reviewer` のみ可                 | `user-reviewer`（§1/§4）+ `se-reviewer`（§2/§3/§5）      | `user-reviewer` + `se-reviewer`                  |
| Apply 分業 & 完了時 Verify         | メイン兼任可 ＋ PG/QA ＋ `se` Verify | `qa-tester` → `pg-implementer` → PG/QA ＋ `se` Verify    | L2 ＋ 設計変更時 `se` ＋ 完了時 `se` Verify      |
| UAT & Archive（LLM 起動ゼロ）      | `handover.md` UAT 承認・Gate 3       | `handover.md` UAT 承認・Gate 3                           | `handover.md` UAT 承認・Gate 3                   |

---

## 2. サブエージェント 6 ロールと Propose レビュー規律

| ロール             | 定義ファイル                        | `model_tier` / `thinking` / `write_tools` | Propose での担当範囲・責務                                                                                |
| ------------------ | ----------------------------------- | ----------------------------------------- | --------------------------------------------------------------------------------------------------------- |
| **User Reviewer**  | `openspec/agents/user-reviewer.md`  | `pro` / `high` / `false`                  | `checklist_propose.md` **§1**（ブラインド仕様比較）および **§4**（UI モック初心者検証 ※UI 変更時のみ）    |
| **SE Reviewer**    | `openspec/agents/se-reviewer.md`    | `pro` / `high` / `false`                  | `checklist_propose.md` **§2**（故障シミュレーション）、**§3**（テスト計画の死角）、**§5**（タスク手戻り） |
| **QA Tester**      | `openspec/agents/qa-tester.md`      | `flash` / `high` / `true`                 | 軽量 `test_plan.md` 策定の支援（Apply 時は先行 Red テスト作成担当）                                       |
| **PG Implementer** | `openspec/agents/pg-implementer.md` | `flash` / `medium` / `true`               | （Apply 時の Green 実装 & Refactor 担当）                                                                 |
| **PG Reviewer**    | `openspec/agents/pg-reviewer.md`    | `pro` / `high` / `false`                  | （Apply 時のコード品質・30% 削減リファクタレビュー担当）                                                  |
| **QA Reviewer**    | `openspec/agents/qa-reviewer.md`    | `pro` / `high` / `true`                   | （Apply 時の Adversarial QA・テストレビュー担当）                                                         |

- **単一ライター・Cycle 2+ 差分限定**: `reviews.md` と `tasks.md` への書き込みは親エージェントのみが行い、Cycle 2+ は直前 `LGTM: false` ロール（および仕様変更波及ロール）のみに修正差分を再レビューさせる（最大 3 サイクル、Gemini 3.8 Flash は非推奨のため採用しない）。
- **保留指摘タグ**: 保留とした `Minor` / `Suggestion` には `[HOLD-01]` 形式の連番タグを付与して `reviews.md` に記録する。

---

## 3. テスト網羅性基準（`test_plan.md` 策定基準）

L2 / L3 の変更では、`openspec/templates/test_plan.md` から `openspec/changes/<name>/test_plan.md` を作成し、以下の基準に対するトレーサビリティと C2 デシジョンテーブルを定義する（個別ケースの入出力表の事前二重記述は行わない）。

| テストレベル                 | 網羅指標                                             | 目標基準（デフォルト）                                                               |
| :--------------------------- | :--------------------------------------------------- | :----------------------------------------------------------------------------------- |
| **単体テスト (Unit)**        | **C0（命令）** / **C1（分岐）** / **C2（複合条件）** | C0 全体 **80%+** / 差分 **90%+**、C1 全体 **80%+** / 差分 **85%+**、C2 対象 **100%** |
| **結合テスト (Integration)** | **IF 契約網羅** / **状態遷移（0/1-switch）**         | 全外部/DB 境界・異常系注入（4xx/5xx/Timeout/切断/制約違反）・状態遷移 **100%**       |
| **E2E テスト (End-to-End)**  | **仕様 Scenario 網羅率**                             | `specs/` 全 Scenario **100%**（Happy / Zero-State / Negative・Recovery Path）        |

- **不具合修正（`fix/<change-name>`）プロトコル**: ① Root Cause を `proposal.md` と `design.md` に明記、② `tasks.md` 先頭に再現テスト（Red）先行作成を配置、③ 最小修正と横展開確認。

---

## 4. フェーズゲート条件（Gate 0〜3）と Git 操作ルール

| ゲート     | 実行タイミング                    | 検証コマンド                                                                 | 主な通過条件                                                                                             |
| :--------- | :-------------------------------- | :--------------------------------------------------------------------------- | :------------------------------------------------------------------------------------------------------- |
| **Gate 0** | `openspec new change` 直前        | `pwsh ./openspec/scripts/verify-gate.ps1 -Gate pre-propose`                  | 未コミット変更退避済み、最新 `develop` から切ったトピックブランチ上                              |
| **Gate 1** | Propose 合意・commit 前           | `pwsh ./openspec/scripts/verify-gate.ps1 -Gate propose -ChangeName "<name>"` | 必須成果物完備、登場ロール別最新 `LGTM: true`、保留タグ `[HOLD-01]` 整合                                 |
| **Gate 2** | Apply グループ `[x]` 更新前       | `pwsh ./openspec/scripts/verify-gate.ps1 -Gate apply -ChangeName "<name>"`   | フォーマット/解析エラー 0、全テスト Pass、C0/C1/C2 達成、`skip` 0、最新ロール別 `LGTM: true`             |
| **Gate 3** | UAT 承認後・`openspec archive` 前 | `pwsh ./openspec/scripts/verify-gate.ps1 -Gate archive -ChangeName "<name>"` | 未完了タスク 0、末尾 `apply-verify`/`se`/`LGTM: true`、`handover.md` UAT 承認・`[HOLD-01]` 転記・鮮度 OK |

### Git 操作ルール（Propose フェーズ）

1. **Gate 0 ブランチ作成シーケンス**:
   - `git status --porcelain` で未コミット変更があれば `git stash push -u -m "wip: backup before switch to <change-name>"` で退避する。
   - `git checkout develop && git pull origin develop && git fetch --prune` を実行し、マージ済みローカルブランチを削除した上で `git checkout -b feature/<change-name>`（または `fix/<change-name>` 等）を作成する。
2. **Gate 1 通過後の Commit**: `openspec/changes/<name>/` 配下の計画成果物一式を `spec(<change-name>): <subject>` でコミットする。
3. **禁止事項**: `develop` / `main` 直作業、ゲート未通過での移行、`test/TestResults/` や秘密情報の commit。

---

## 5. OpenSpec CLI & ゲートコマンド リファレンス

```bash
# 変更の作成・一覧・進捗・検証
openspec new change "<name>"
openspec list --json
openspec list --specs
openspec status --change "<name>" --json
openspec instructions <artifact> --change "<name>" --json
openspec validate "<name>"

# フェーズゲート検証（PowerShell 版 / Bash 版）
pwsh ./openspec/scripts/verify-gate.ps1 -Gate pre-propose
pwsh ./openspec/scripts/verify-gate.ps1 -Gate propose -ChangeName "<name>"
./openspec/scripts/verify-gate.sh --gate pre-propose
./openspec/scripts/verify-gate.sh --gate propose --change-name "<name>"
```
