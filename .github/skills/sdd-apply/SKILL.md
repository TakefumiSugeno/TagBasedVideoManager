---
name: sdd-apply
description: "OpenSpec 変更のタスク実装（Apply）フェーズを、qa-tester による先行 Red テスト作成・pg-implementer による Green/Refactor 実装・pg-reviewer/qa-reviewer の批判的レビュー・DoD 一括実行・se-reviewer による Apply 完了時 Verify・UAT 提示付きで実行する。tasks.md のタスク実装、openspec apply、sdd-apply、実装着手・継続を依頼されたときに使う。"
---

# SDD Apply（機能グループ単位 TDD 3 権分立 & 完了時 Verify / UAT）

同一エージェントがテストと実装の両方を書くことによる「甘いテスト」「テスト改ざん」を防ぐため、**Tester（Red 作成） → Implementer（Green/Refactor 実装） → Reviewer（批判的レビュー）** のサブエージェント分業を **機能グループ単位** で回し、全グループ完了後に **DoD 一括実行 → `se-reviewer` による Apply 完了時 Verify → UAT 提示** を遂行する、5 エージェント共通のスキルです。

- 詳細リファレンス（6 ロール表・カバレッジ基準・ゲート表・Git 操作・CLI）: [references/sdd-reference.md](references/sdd-reference.md)
- Antigravity CLI 実行時の専用手順（モデル指定・権限分離・障害回復・L3 swarm）: [references/antigravity-orchestration.md](references/antigravity-orchestration.md)
- Apply 完了時 Verify フォールバックチェックリスト（OpenSpec 1.15.0 準拠）: [references/verify-fallback.md](references/verify-fallback.md)

## 実行環境とサブエージェント分業（フォールバック）

本スキルの手順は特定 CLI 専用ツールを必須前提としません。テスト作成・実装・レビューは、それぞれ別の独立コンテキストで実行します。

| 実行環境               | 分業方式                                                                                                                                                                        |
| :--------------------- | :------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| Antigravity CLI        | [references/antigravity-orchestration.md](references/antigravity-orchestration.md) に従い、ロール別モデル・権限を指定したサブエージェントで実行する                             |
| Claude Code            | `.claude/agents/` に展開された 6 ロール（`openspec/agents/*.md` と同一内容）を標準サブエージェントとして起動する                                                                |
| GitHub Copilot CLI     | 標準のカスタムエージェント／サブエージェント機構があれば `openspec/agents/<role>.md` を指示として起動する                                                                       |
| OpenCode CLI / Hermes  | 各エージェント標準のサブエージェント（subagent）機構があれば `openspec/agents/<role>.md` を指示として起動する                                                                   |
| 上記機構が使えない環境 | **フォールバック**: 新規セッション（独立コンテキスト）を開き、ロール定義の本文を指示として読ませ、対象成果物のみを渡して Tester → Implementer → Reviewer の順に**直列**実行する |

どの方式でも次の原則を守ります。

- **独立コンテキスト**: Tester・Implementer・Reviewer は互いの思考過程を共有せず、対象グループの仕様・テスト・差分のみを受け渡す。
- **単一ライター**: `reviews.md` と `tasks.md` を編集するのは本スキルを実行している親（メイン）エージェントのみ。サブエージェントは `review_record.md` 形式のテキストまたは要約のみ返却する。
- **スコープ限定入力・要約返却**: サブエージェント起動時は当該グループの対象ケース ID（`UT-xx` / `IT-xx` / `E2E-xx`）と該当セクションのみに限定して渡し、返却も変更ファイル・合否・ケース ID・指摘要約のみに限定する。
- **テスト保護**: Implementer は既存テストの期待値・アサーション・入力データを書き換えない。テスト側の仕様誤認は書き換えずに親へ差し戻す。

## 1. 事前確認

1. Propose ゲート（Gate 1）が通過済みであることを確認する:
   ```powershell
   pwsh ./openspec/scripts/verify-gate.ps1 -Gate propose -ChangeName "<change-name>"
   ```
2. `openspec instructions apply --change "<change-name>" --json` でコンテキストと未完了タスクを確認する。

---

## 2. 機能グループ単位の実行サイクル

サイクル単位は `tasks.md` の **機能グループ**（`## 1. ...` 等の見出し単位）とする。グループ見出しがない L1 等の `tasks.md` はファイル全体を **単一グループ** として扱う。

- **親セッション区切り**: 1 グループが完了し Gate 2 コミットを終えたら、次グループへ進む前に親セッションを区切る（`/compact` 等でコンテキストをリセットする）ことを推奨する。

### 2-1. TDD Red（先行テスト作成 — `qa-tester`）

1. **`qa-tester` の起動**（`openspec/agents/qa-tester.md` 参照）:
   - 入力: 当該機能グループの対象ケース ID（`UT-xx` / `IT-xx` / `E2E-xx`）と `specs/**/spec.md` / `design.md` / `test_plan.md` の該当セクションのみに限定して渡す。
   - 指示: 対象ケース ID に対応する境界値（`min-1`/`min`/`max`/`max+1`・空/0件/1件）・C2 デシジョンテーブル・結合異常系・E2E シナリオをテストコードとして先行実装する。プロダクションコードの本実装は行わない。
2. **Red（失敗）の実確認**: テストを実行し、意図通り失敗すること（Red）を確認して失敗ログの要点を控える。

### 2-2. TDD Green & Refactor（実装 — `pg-implementer`）

1. **`pg-implementer` の起動**（`openspec/agents/pg-implementer.md` 参照）:
   - 入力: フェーズ 2-1 で作成された Red テスト、`specs/**/spec.md` / `design.md` / `mockup.html` の該当セクションのみに限定して渡す。
   - 指示: **既存のテストコードを一切改ざん・削除・skip 化せずに**、対象テストをすべて Pass（Green）させるプロダクションコードを実装し、続けて重複排除・命名改善・定数化（Refactor）を行う。
   - テストコード側に仕様誤認がある場合は書き換えず親エージェントへ差し戻し、返却も変更ファイル・合否・指摘要約のみに限定する。
2. **自動フォーマット・静的解析・グループテスト実行**:
   - `AGENTS.md` 記載のフォーマッタ・リンターを実行する（エラー・新規警告 0 件）。
   - グループ単位のテストがすべて Pass することを確認する。

### 2-3. グループ批判的レビュー（最大 3 サイクル・差分限定再レビュー）

1. 作成者とは別コンテキストのレビュアーを起動する（担当設問のみ判定させ、`openspec/templates/review_record.md` 形式で要約を返却させる）:
   - **テストコード**: **`qa-reviewer`**（`openspec/agents/qa-reviewer.md` + `openspec/templates/checklist_apply_test.md`）
   - **プロダクションコード**: **`pg-reviewer`**（`openspec/agents/pg-reviewer.md` + `openspec/templates/checklist_apply_impl.md` §2〜§3）＋ **`qa-reviewer`**（`openspec/templates/checklist_apply_impl.md` §1 Adversarial QA）
   - **L3 または設計変更を伴う場合**: **`se-reviewer`**（`openspec/agents/se-reviewer.md` + `openspec/templates/checklist_apply_impl.md`）も併せて実施
2. 親エージェントが返却テキストを `openspec/changes/<change-name>/reviews.md` に追記し、各指摘への対応方針を明記する（単一ライター）。
3. **Cycle 2 以降の再レビュー（NG ロール × 差分限定）**:
   - Cycle 2 以降は、直前サイクルで **`LGTM: false` だったロール**（および NG 指摘の修正によって担当成果物へ仕様変更が波及したロール）のみを起動する。
   - 再レビュー入力は **修正差分と未解消指摘のみ** に限定する。
   - **最大 3 サイクル**で `Critical` / `Major` が 0 件（`LGTM: true`）にならなければ、作業を停止してユーザーへエスカレーションする。
   - `Minor` / `Suggestion` で「保留」とした指摘は、`[HOLD-01]` 形式の連番タグを付与して `reviews.md` に記録する。

### 2-4. Gate 2 検証・進捗更新・コミット

1. **Gate 2 検証スクリプトの実行**:
   ```powershell
   pwsh ./openspec/scripts/verify-gate.ps1 -Gate apply -ChangeName "<change-name>"
   ```
   ※ `FAILED` の場合は `[x]` に更新してはならない（Bash 環境: `./openspec/scripts/verify-gate.sh --gate apply --change-name "<change-name>"`）。
2. 親エージェントが `openspec/changes/<change-name>/tasks.md` の当該グループタスクを `- [ ]` → `- [x]` に更新する。
3. グループ単位でコミットする（`test/TestResults/` はステージングしない）:
   ```bash
   git commit -m "feat(<change-name>): <グループ要約> (Group N)"
   ```

---

## 全グループ完了後の仕上げ（2-5 DoD → 2-6 Verify → 3. UAT）

### 2-5. DoD 一括実行（全テスト・カバレッジ出力）

全グループのタスク完了後、変更全体に対するテストとカバレッジを一括実行し、最新のテスト結果 XML・カバレッジレポートを `test/TestResults/`（既定: `test-results/`）へ出力する。

- 全テスト **100% Pass**（`skip` / `ignore` 放置 **0 件**）
- **C0（命令網羅）**: 全体 **80%以上** / 新規・変更差分 **90%以上**
- **C1（分岐網羅）**: 全体 **80%以上** / 新規・変更差分 **85%以上**
- **C2（条件網羅）**: `test_plan.md` の複合条件デシジョンテーブル **100%**
- **Scenario 網羅率**: `specs/**/spec.md` の全 Scenario **100%**

### 2-6. Apply 完了時 Verify（`se-reviewer` 1 体のみ）

2-5 DoD 実行後、**`se-reviewer`（`Model: "pro"`、`openspec/agents/se-reviewer.md`）1 体のみ**を起動し、実装と仕様・設計の全体整合を検証する。

1. **検証プロトコルの検出とフォールバック**:
   - 以下の 5 エージェントスキルディレクトリを順に横断検索し、公式の `openspec-verify-change/SKILL.md` が存在すれば使用する（加えて「メイン仕様 SSoT 全体の無矛盾性とロールバック安全性」を検証項目に補完する）:
     1. `.agents/skills/openspec-verify-change/SKILL.md`
     2. `.claude/skills/openspec-verify-change/SKILL.md`
     3. `.github/skills/openspec-verify-change/SKILL.md`
     4. `.opencode/skills/openspec-verify-change/SKILL.md`
     5. `.hermes/skills/openspec-verify-change/SKILL.md`
   - 上記いずれにも**不在**の場合、またはファイルの**読み取りエラー**が発生した場合は、対象エージェント配下の [references/verify-fallback.md](references/verify-fallback.md)（`skills/sdd-apply/references/verify-fallback.md`）を使用する。
   - 親エージェントは解決した公式 `openspec-verify-change/SKILL.md` または対象エージェント配下の `skills/sdd-apply/references/verify-fallback.md` のパスを `se-reviewer` へ明示して渡す。
2. **重要度読み替え表（阻止条件）と最大 3 サイクル**:

   | Verify の検出結果                                                             | キットでの扱い                                                                                                                                                                                                                                         |
   | :---------------------------------------------------------------------------- | :----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
   | `CRITICAL`（未完了タスク・未実装要件・削除要件の残存・リネーム要件の欠落）    | **阻止（`LGTM: false`）** — 実装を修正し 2-5 DoD 再実行からやり直す                                                                                                                                                                                    |
   | `WARNING: Scenario not covered`（`specs/` の Scenario に対応するテスト不在）  | **阻止（`LGTM: false`）** — DoD（Scenario 網羅 100%）違反のためテスト追加必須                                                                                                                                                                          |
   | `WARNING: 仕様・設計からの乖離 / SSoT 矛盾 / ロールバック不能`                | **阻止（`LGTM: false`）** — 実装修正または `design.md` / `specs/` を更新して解消                                                                                                                                                                       |
   | `SUGGESTION`（軽微なパターン改善・将来リファクタ候補）                        | **進行可（`LGTM: true`）** — 保留する場合は `[HOLD-01]` 形式の連番タグを付与して記録                                                                                                                                                                   |
   | `Not verified`（`skip_specs: true` 等による `Not applicable` 以外の証跡不足） | **原則阻止（`LGTM: false`）** — 証跡を補完して再 Verify する。ただし外部環境制約で検証不能かつ他に阻止事項がない場合のみ、制約理由と範囲外箇所を `[HOLD-01]` 形式で明記した条件付き `LGTM: true` として UAT でユーザー判断を仰ぐ（不承認時は差し戻す） |
   - `LGTM: false` の場合は「修正 → 2-5 DoD 再実行 → 2-6 再 Verify」を **最大 3 サイクル** 実施し、解消しなければユーザーへエスカレーションする。

3. **`reviews.md` 記録契約**:
   - 親エージェントが `openspec/changes/<change-name>/reviews.md` の末尾に `openspec/templates/review_record.md` 形式で追記し、ヘッダに以下を必ず明記する:
     - `- **フェーズ**: apply-verify`
     - `- **レビュアー**: se (se-reviewer)`
     - `- **使用プロトコル**: <解決した openspec-verify-change/SKILL.md のパス または 対象エージェント配下の skills/sdd-apply/references/verify-fallback.md>`

4. **Verify 完了後の最終コミット**:
   - `reviews.md`（`apply-verify`）の記録後（および Verify 指摘による修正が発生した場合は 2-5 DoD 再実行 → 2-6 再 Verify → Gate 2 再確認後）に、`reviews.md` と修正差分を最終コミット（例: `git commit -m "review(<change-name>): Apply完了時Verify記録"`）してから次節の UAT へ進む。

### 3. UAT（ユーザー受け入れ判断）

2-6 Verify（`LGTM: true`）および最終コミット完了後、親エージェントは以下の 4 項目をユーザーへ提示して UAT（動作確認・受け入れ判断）を依頼する。

1. `proposal.md` の Acceptance Criteria（受け入れ基準）の達成状況一覧
2. 2-5 DoD テスト・カバレッジ実行結果サマリとエビデンス出力先パス（`test/TestResults/` / `test-results/`）
3. 2-6 Apply 完了時 Verify の結果サマリ（保留指摘 `[HOLD-01]` 等や `Not verified` 理由がある場合はその内容）
4. ユーザーがローカルで動作確認するための実行コマンド・確認手順

- **差し戻しルート**:
  - 実装バグのみの差し戻しは `2. 機能グループ単位の実行サイクル` の修正へ戻し、2-5 DoD 再実行 → 2-6 再 Verify を行う。
  - 仕様・設計の変更を伴う差し戻しは、先に `specs/` / `design.md` を更新してから Apply 修正 → 2-5 DoD 再実行 → 2-6 再 Verify を行って再度 UAT へ提示する。

次フェーズ: ユーザーの UAT 承認後は `sdd-archive` スキルを使用する。
