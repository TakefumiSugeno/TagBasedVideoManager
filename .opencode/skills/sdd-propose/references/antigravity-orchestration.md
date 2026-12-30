# Antigravity CLI オーケストレーション手順（sdd-propose）

本書は **Antigravity CLI で `sdd-propose` を実行する場合のみ** 参照する専用手順です。Claude Code・GitHub Copilot CLI・OpenCode CLI・Hermes Agent では `SKILL.md` 本体のフォールバック手順（各エージェント標準のサブエージェント機構、または独立コンテキストでの直列実行）に従い、本書は不要です。

## 1. ロール別モデル・権限マッピング

ロール定義（`openspec/agents/<role>.md`）の frontmatter（`model_tier` / `thinking` / `write_tools`）から、サブエージェント定義時・呼び出し時の設定を決定する。

| ロール定義                         | `model_tier` | invoke_subagent の Model | Antigravity 上の位置付け | `write_tools` | define_subagent の EnableWriteTools |
| :--------------------------------- | :----------- | :----------------------- | :----------------------- | :------------ | :---------------------------------- |
| `openspec/agents/user-reviewer.md` | `pro`        | `"pro"`                  | Gemini 4 Neon 級         | `false`       | `false`（読み取り専用）             |
| `openspec/agents/se-reviewer.md`   | `pro`        | `"pro"`                  | Gemini 4 Neon 級         | `false`       | `false`（読み取り専用）             |
| `openspec/agents/qa-tester.md`     | `flash`      | `"flash"`                | Gemini 4 Hydrogen 級     | `true`        | `true`                              |

- Propose フェーズで使うロールは `user-reviewer` / `se-reviewer`（レビュー）と、`test_plan.md` 作成を委譲する場合の `qa-tester` の 3 つ。
- `model_tier` と `write_tools` は必ずロール定義ファイルの値を正とし、本書の表と食い違う場合はロール定義を優先する（`model_tier` / `thinking` / `write_tools` は CLI 自動構文ではなく、親エージェントが参照する運用規約メタデータ。`thinking` は推論深度の運用指針としてプロンプト指示等に反映する）。
- Gemini 3.8 Flash は非推奨のため使用しない。

## 2. define_subagent（物理的な書き込み分離）

作業開始時に、使用するロールごとに `define_subagent` でサブエージェントを定義する。

1. `openspec/agents/<role>.md` を読み、frontmatter の `write_tools` を確認する。
2. `define_subagent` のシステム指示にロール定義の本文を設定し、`EnableWriteTools` に `write_tools` の値（`true` / `false`）をそのまま設定する。
3. `write_tools: false` のロール（`user-reviewer`, `se-reviewer`）は、`EnableWriteTools=false` により編集ツールを物理的に持たない状態で定義する。

※ ツールのパラメータ名・指定形式は使用中の Antigravity CLI のバージョンに従う。

## 3. invoke_subagent（Model の明示指定）

定義済みサブエージェントを `invoke_subagent` で呼び出す際は、`model_tier` に対応する Model を**必ず明示**する。省略して既定モデルに任せない。

- `model_tier: pro` のロール（`user-reviewer`, `se-reviewer`）: `invoke_subagent(Model: "pro", ...)`
- `model_tier: flash` のロール（`qa-tester`）: `invoke_subagent(Model: "flash", ...)`
- プロンプトには変更名・対象成果物のパス（`openspec/changes/<name>/` 配下）・チェックリスト `openspec/templates/checklist_propose.md` の担当セクション（`user-reviewer`: §1/§4、`se-reviewer`: §2/§3/§5）・返却形式（`openspec/templates/review_record.md` 形式のテキスト）を含め、作成者の思考過程は渡さない。

## 4. 単一ライター原則

`reviews.md` と `tasks.md` への書き込みは親エージェント（司令塔）のみが行い、サブエージェントはファイルへ書き込まず `review_record.md` 形式のレビュー結果テキストまたは作業サマリを親エージェントへ返却する。

## 5. run_workflow による Propose レビューの並列実行（担当セクション限定・`roles` 引数）

`scripts/run_propose_review.py` は `run_workflow` ツール専用スクリプトで、`user-reviewer`（§1・§4 のみ担当）と `se-reviewer`（§2・§3・§5 のみ担当）を `Model: "pro"` で並列起動する。

1. `run_workflow` ツールに `.agents/skills/sdd-propose/scripts/run_propose_review.py`（リポジトリルート基準）を指定し、`args` に `{"change_name": "<change-name>"}` を渡す。
   - **Cycle 2 以降の NG ロール限定再レビュー**: 片方のロールのみ `LGTM: false` だった場合（かつ修正が他ロールの担当成果物へ波及しない場合）は、`args` に `"roles"` 引数（例: `{"change_name": "<change-name>", "roles": ["se-reviewer"]}` またはカンマ区切り文字列）を指定して起動対象ロールをフィルタリングできる。なお、`roles` 引数は起動ロールの絞り込み専用であるため、修正差分と未解消指摘のみに限定して再検証させたい場合は §3 の `invoke_subagent(Model: "pro", ...)` による個別呼び出しで該当差分と未解消指摘のみを渡すこと。
2. スクリプトは `phase("Propose Review")` のもとで `parallel` により指定ロールを起動し、ロール別のレビュー結果テキスト（`review_record.md` 形式）を返す。
3. 親エージェントが各結果を `openspec/changes/<change-name>/reviews.md` へ追記し、`Critical` / `Major` の有無を判定する（最大 3 サイクル）。

通常の `python` / `python3` で直接実行すると、`run_workflow` 専用スクリプトである旨と代替手順（本書 §3 の `invoke_subagent` による手動実行）を標準エラーへ出力して終了コード 2 で停止する。直接実行しても処理は行われない。

## 6. parallel 部分失敗時の回復手順

`run_workflow` の `parallel` は 1 ロールが失敗またはタイムアウトすると全体がキャンセルされる場合があるため、その場合は親エージェントが未完了ロールのみを `invoke_subagent(Model: "pro")` で単体再実行する（成功済みロールのレビューは再実行しない）。

1. 失敗した `run_workflow` の出力・ログから、結果が返却済みのロールと未完了のロールを特定する。
2. 返却済みロールの結果テキストは保持し、`reviews.md` への追記対象に含める。
3. 未完了ロールのみ、§3 の手順で `invoke_subagent(Model: "pro")` により個別に呼び出し、結果テキストを取得する。
4. 同じロールが 2 回連続で失敗する場合は、`SKILL.md` のフォールバック（独立コンテキストでの直列実行）へ切り替えるか、ユーザーへ報告する。
