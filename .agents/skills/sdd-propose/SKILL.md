---
name: sdd-propose
description: "OpenSpec の変更提案（Propose）フェーズを、ブランチ安全シーケンス（Gate 0）・適用規模レベル（L1/L2/L3）判定・テスト計画（test_plan.md）作成・User/SE サブエージェントの担当限定レビュー・機械的ゲート検証（Gate 1）付きで実行する。新しい変更の提案、openspec new change の実行前後、propose / sdd-propose / 変更提案の作成を依頼されたときに使う。"
---

# SDD Propose（Gate 0 → Gate 1）

OpenSpec の標準提案手順に、**ブランチ安全シーケンス（Gate 0）・適用規模レベル（L1/L2/L3）判定・軽量テスト計画（`test_plan.md`）・ロール別担当限定サブエージェントレビュー・機械的ゲート検証（Gate 1）** を統合した、5 エージェント共通のスキルです。

- 詳細リファレンス（規模レベル表・6 ロール表・カバレッジ基準・ゲート表・Git 操作・CLI）: [references/sdd-reference.md](references/sdd-reference.md)
- Antigravity CLI 実行時の専用手順（モデル指定・権限分離・並列実行・障害回復）: [references/antigravity-orchestration.md](references/antigravity-orchestration.md)

## 実行環境とサブエージェント分業（フォールバック）

本スキルの手順は特定 CLI 専用ツールを必須前提としません。レビュー・テスト計画作成は「作成者とは別の独立コンテキスト」で行い、実行環境に応じて次のとおり分業方式を選びます。

| 実行環境               | 分業方式                                                                                                                                                |
| :--------------------- | :------------------------------------------------------------------------------------------------------------------------------------------------------ |
| Antigravity CLI        | [references/antigravity-orchestration.md](references/antigravity-orchestration.md) に従い、ロール別モデル・権限を指定したサブエージェントで実行する     |
| Claude Code            | `.claude/agents/` に展開された 6 ロール（`openspec/agents/*.md` と同一内容）を標準サブエージェントとして起動する                                        |
| GitHub Copilot CLI     | 標準のカスタムエージェント／サブエージェント機構があれば `openspec/agents/<role>.md` を指示として起動する                                               |
| OpenCode CLI / Hermes  | 各エージェント標準のサブエージェント（subagent）機構があれば `openspec/agents/<role>.md` を指示として起動する                                           |
| 上記機構が使えない環境 | **フォールバック**: 新規セッション（独立コンテキスト）を開き、ロール定義の本文を指示として読ませ、対象成果物のみを渡して**直列**に 1 ロールずつ実行する |

どの方式でも次の原則を守ります。

- **独立コンテキスト**: レビュアーに作成者の思考過程を渡さず、対象成果物・`git diff`・チェックリストのパスのみを渡す。
- **単一ライター**: `reviews.md` と `tasks.md` を編集するのは本スキルを実行している親（メイン）エージェントのみ。サブエージェントは `review_record.md` 形式のテキストまたは作業サマリを返却し、ファイルへは書き込まない。

## ステップ 1: Gate 0（ブランチ安全シーケンスと事前検証）

`openspec new change "<change-name>"` を実行する**前**に、必ず以下を実行する。

1. 未コミット変更の確認と退避:
   ```bash
   git status --porcelain
   # 変更がある場合は破棄せず退避
   git stash push -u -m "wip: backup before switch to <change-name>"
   ```
2. ベースブランチの最新化とマージ済みブランチ削除・新トピックブランチ作成:
   ```powershell
   # PowerShell 環境
   git checkout develop
   git pull origin develop
   git fetch --prune
   git branch --merged develop | Where-Object { $_.Trim() -notmatch '^(develop|main|master|\*)' } | ForEach-Object { git branch -d $_.Trim() }
   git checkout -b feature/<change-name>   # バグ修正は fix/<change-name>、リファクタは refactor/<change-name>
   ```
   ```bash
   # Bash 環境
   git checkout develop
   git pull origin develop
   git fetch --prune
   git branch --merged develop | grep -vE "^(\*|develop|main|master)$" | xargs -r git branch -d
   git checkout -b feature/<change-name>
   ```
3. **Gate 0 検証スクリプトの実行**:
   ```powershell
   pwsh ./openspec/scripts/verify-gate.ps1 -Gate pre-propose
   ```
   ※ `FAILED` となった場合は後続ステップへ進んではならない（Bash 環境: `./openspec/scripts/verify-gate.sh --gate pre-propose`）。

## ステップ 2: 適用規模レベル（L1 / L2 / L3）と変更種別の決定

変更内容に応じて規模レベルを決定し、`.openspec.yaml`（`level: L1 | L2 | L3`。`openspec` CLI が未知キー警告を出す場合は `x-level: L1 | L2 | L3` とし `proposal.md` 先頭にも規模レベルを明記）および `proposal.md` に明記する。

| レベル          | 対象例                                                                 | 必須成果物                                                                                  | Propose レビュー担当            | Apply 時のサブエージェント分業                                                                      |
| :-------------- | :--------------------------------------------------------------------- | :------------------------------------------------------------------------------------------ | :------------------------------ | :-------------------------------------------------------------------------------------------------- |
| **L1 (軽微)**   | typo修正、設定微調整、1ファイル内の軽微バグ修正                        | `proposal.md`, `tasks.md`（仕様不変なら `skip_specs: true`）                                | `se-reviewer` のみ可            | メインエージェントが Red/Green 実装可 → PG/QA レビュー → `se-reviewer` Verify                       |
| **L2 (通常)**   | 新機能追加、仕様変更、UI変更、通常のバグ修正                           | `proposal.md`, `specs/`, `design.md`, `test_plan.md`, `tasks.md`, （UI変更時）`mockup.html` | `user-reviewer` + `se-reviewer` | **`qa-tester`（Red） → `pg-implementer`（Green/Refactor） → PG/QA レビュー → `se-reviewer` Verify** |
| **L3 (大規模)** | アーキテクチャ変更、破壊的変更、DBスキーマ変更、複数コンポーネント横断 | L2 の全成果物 ＋ 移行計画・ロールバック計画                                                 | `user-reviewer` + `se-reviewer` | L2 分業 ＋ 設計変更時の `se-reviewer` レビュー ＋ 完了時 Verify                                     |

## ステップ 3: 計画成果物と軽量テスト計画（`test_plan.md`）の作成

1. `openspec new change "<change-name>"` を実行し、標準手順（`openspec instructions <artifact> --change "<change-name>" --json`）で `proposal.md` → `specs/**/spec.md` → `design.md` を作成する。
2. **UI/UX変更を伴う場合**: 単一ファイル HTML モック（`openspec/changes/<name>/mockup.html`）を作成し、主要状態（初期・空状態・正常・エラー）をブラウザで確認可能にする。
3. **軽量テスト計画（`openspec/changes/<name>/test_plan.md`）の作成（L2/L3 必須）**:
   - `openspec/templates/test_plan.md` をコピーし、個別テストの入力値/期待値表を二重記述せず以下の 3 セクションに絞って定義する（`qa-tester` への委譲を推奨）:
     1. **カバレッジ目標と完了基準・モック境界**: C0（80%+/差分90%+）・C1（80%+/差分85%+）・C2（100%）・Scenario（100%）と外部 I/O モック境界
     2. **シナリオ・トレーサビリティマトリクス**: `spec.md` の全 `Scenario` ↔ 対応機能グループ ↔ テストケース ID（`UT-xx` / `IT-xx` / `E2E-xx`）と検証観点の 1 行要約
     3. **複合条件デシジョンテーブル（C2）**: C2 対象となる複合条件ロジックの特定と条件網羅表
4. **`tasks.md` の作成**:
   - 機能グループ単位（`## 1. ...` 見出し）に分け、各グループに「① `qa-tester` による対象ケース ID の先行 Red テスト作成」→「② `pg-implementer` による Green 実装・Refactor」→「③ グループレビュー & Gate 2」を配置する。最終グループに「DoD 一括実行・`se-reviewer` Apply 完了時 Verify」を配置する。
   - **不具合修正（`fix`）の場合**: タスク 1.1 は必ず「根本原因（Root Cause）の特定と、不具合を再現する失敗テスト（Red）の作成」とする。

## ステップ 4: ロール別担当限定レビューと差分再レビュー（最大 3 サイクル）

1. 独立コンテキストのサブエージェント（またはフォールバックの直列実行）で、`openspec/templates/checklist_propose.md` の**各ロール担当セクションのみ**を判定させる（**L1 は `se-reviewer` のみ可、L2 / L3 は `user-reviewer` + `se-reviewer` の両方必須**）。
   - **`user-reviewer`**（`openspec/agents/user-reviewer.md`）: 担当セクション **§1（仕様書のブラインド比較レビュー）** および **§4（UI モックの初心者ペルソナ検証 ※UI 変更時のみ）**
   - **`se-reviewer`**（`openspec/agents/se-reviewer.md`）: 担当セクション **§2（設計書の故障シミュレーション）**、**§3（テスト計画書の死角告発）**、および **§5（タスクリストの手戻りリスク検証）**
   - 各レビュアーには変更名・対象成果物・チェックリストパス・担当セクションのみを渡し、`openspec/templates/review_record.md` 形式のテキストで返却させる（レビュアー自身は `reviews.md` を編集しない）。
   - Antigravity CLI では `scripts/run_propose_review.py` を `run_workflow` で実行すると担当セクション指定付きで 2 ロールを並列起動できる（手順: [references/antigravity-orchestration.md](references/antigravity-orchestration.md)）。
2. 親エージェントが返却テキストを `openspec/changes/<name>/reviews.md` に追記する（単一ライター）。
3. **Cycle 2 以降の差分限定再レビュー（NG ロール × 波及限定）**:
   - `Critical` / `Major`（`LGTM: false`）がある場合は成果物を修正し、Cycle 2 以降は **直前サイクルで `LGTM: false` だったロール（および修正により担当成果物 `specs/` 等へ仕様変更が波及したロール）のみ** を起動して、修正差分と未解消指摘のみを再検証させる。
   - `run_propose_review.py` の `roles` 引数（例: `{"change_name": "<change-name>", "roles": ["se-reviewer"]}`）は起動ロールをフィルタリングするためのオプションであり、修正差分・未解消指摘のみに範囲を絞る差分限定再レビューは、`invoke_subagent` や他環境の個別起動プロンプトで変更差分と未解消指摘を明示して実施する。
   - **最大 3 サイクル**回しても解消しない場合は、AI の独断で妥協せずユーザーへエスカレーションする。
4. `Minor` / `Suggestion` で保留とした指摘は `[HOLD-01]` 形式の連番タグを付与して `reviews.md` に記録し、Archive 時に `handover.md` へ転記する。

## ステップ 5: Gate 1（Propose 完了ゲート検証）とユーザー合意・コミット

1. OpenSpec 検証とフェーズゲート検証を実行する:
   ```powershell
   openspec validate "<change-name>"
   pwsh ./openspec/scripts/verify-gate.ps1 -Gate propose -ChangeName "<change-name>"
   ```
2. 両方が PASS したことを確認し、計画内容・`test_plan.md`・`mockup.html`・レビュー結果をユーザーへ提示して **実装着手の合意** を得る。
3. 自動フォーマットを実行し、`openspec/changes/<name>/` 一式をコミットする:
   ```bash
   git add "openspec/changes/<change-name>"
   git commit -m "spec(<change-name>): Propose成果物・テスト計画・レビュー記録の作成"
   ```

次フェーズ: Apply は `sdd-apply` スキルを使用する。
