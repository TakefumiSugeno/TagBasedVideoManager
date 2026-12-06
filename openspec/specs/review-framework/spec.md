# review-framework Specification

## Purpose

AI駆動開発において、エージェントによる同語反復（トートロジー）や形式的チェックリスト埋めによるレビューの形骸化を排除し、成果物に応じた挑戦的アプローチ（破壊テスト実行・悪魔の代弁者・ブラインド突合・特化ペルソナ）および6ロール分業（TDD 3権分立）によって潜在バグと技術的負債を確実に検出・検証するレビューフレームワークを提供する。

## Requirements

### Requirement: サブエージェント6ロール分業（TDD 3権分立）

システムは、テスト作成（Red）、実装（Green/Refactor）、および批判的レビューの役割を独立したサブエージェント（`qa-tester`, `pg-implementer`, `user-reviewer`, `se-reviewer`, `pg-reviewer`, `qa-reviewer`）に分離して実行させなければならない（SHALL）。さらに `openspec/agents/*.md` の各ロール定義は、YAML frontmatter として `model_tier`（`pro` | `flash`）・`thinking`（`high` | `medium`）・`write_tools`（`true` | `false`）を宣言し、レビュー・タスク記録への単一ライター原則および外部ツール環境でのフォールバック実行方針を規定しなければならない（SHALL）。

#### Scenario: テスト作成者と実装者のコンテキスト分離

- **WHEN** 新機能またはバグ修正のテストを実装する
- **THEN** `qa-tester` サブエージェントが `specs/` と `test_plan.md` のみに基づいて先行失敗テストを実装し、プロダクションコードには触れてはならない。

#### Scenario: 既存テストの無断改ざん防止

- **WHEN** `pg-implementer` サブエージェントがテストをパスさせるための実装を行う
- **THEN** `pg-implementer` は既存のテストコードの期待値変更、削除、またはスキップ化を行ってはならない。

#### Scenario: モデルティアと書き込み権限の分離契約

- **WHEN** `openspec/agents/*.md` の各ロール定義を読み込む
- **THEN** `user-reviewer` / `se-reviewer` / `pg-reviewer` は `model_tier: pro`・`thinking: high`・`write_tools: false`、`qa-reviewer` は `model_tier: pro`・`thinking: high`・`write_tools: true`、`qa-tester` は `model_tier: flash`・`thinking: high`・`write_tools: true`、`pg-implementer` は `model_tier: flash`・`thinking: medium`・`write_tools: true` として定義され、非推奨の Gemini 3.8 Flash が指定されていてはならない。

#### Scenario: 単一ライター原則および規約違反時の差し戻し

- **WHEN** サブエージェントがレビューまたは作業を完了する（または CLI 制約により運用規約メタデータが自動強制されない環境で権限外編集・誤モデル実行の逸脱が発生した）
- **THEN** サブエージェントは `reviews.md` や `tasks.md` を直接編集せず結果テキストを親エージェントへ返却し、親エージェントのみが単一ライターとしてファイルを更新しなければならない。万一権限外ファイルの改変を検知した場合、親エージェントは変更を破棄し独立コンテキストで再実行しなければならない。

### Requirement: 成果物別挑戦的レビュープロトコル

システムは、レビュー対象成果物の種別ごとにトートロジーを排除した挑戦的設問およびレビュープロトコルを提供し、各レビュアーには当該ロールの担当セクションのみを割り当て、Cycle 2 以降の再レビューでは直前サイクルで `LGTM: false` となったロール（または修正により担当成果物へ仕様変更が波及したロール）および修正差分・未解消指摘箇所のみを対象としなければならない（SHALL）。

#### Scenario: 仕様書のブラインド比較レビュー

- **WHEN** レビュアーが仕様書（`specs/`）のレビューを実施する
- **THEN** レビュアーは背景（`proposal.md`）から独自推論した異常系・境界条件を先に出力し、実際の仕様書との差分から抜け漏れを指摘しなければならない。

#### Scenario: UIモックの初心者ペルソナレビュー

- **WHEN** レビュアーが UI モック（`mockup.html`）のレビューを実施する
- **THEN** レビュアーはデータ 0 件の初期状態（Zero-State）およびエラー発生時の回復導線（Error-State）の不備を指摘しなければならない。

#### Scenario: ロール担当セクションへの限定とNGロール差分再レビュー

- **WHEN** Propose または Apply フェーズで複数ロールによるレビューおよび Cycle 2 以降の再レビューを実施する
- **THEN** 初回レビューでは各レビュアーにチェックリストの当該ロール担当セクションのみを検証させ（Propose は `user-reviewer` に §1/§4、`se-reviewer` に §2/§3/§5）、Cycle 2 以降の再レビューでは直前サイクルで `LGTM: false` となったロール（および修正により担当成果物へ変更が波及したロール）のみを起動し、修正差分と前回指摘箇所のみを検証させなければならない（変更波及のない `LGTM: true` 済みロールを再起動してはならない）。

### Requirement: 実装コードの破壊的テスト検証（Adversarial QA）

システムは、Applyフェーズにおける実装コードレビューにおいて、実装コードを例外終了または不正戻り値に倒す破壊テストケースを作成・実行して堅牢性を判定しなければならない（SHALL）。

#### Scenario: 実装コードの欠陥検出

- **WHEN** レビュアーが作成した破壊テストコードが実行時に例外またはアサーション失敗（Red）を引き起こす
- **THEN** レビュアーは LGTM: false と判定し、失敗ログと共に対象コードの問題点を指摘しなければならない。

#### Scenario: 実装コードの堅牢性確認

- **WHEN** レビュアーが破壊テストを作成しても例外や不正出力を発生させられずテストがパスする
- **THEN** レビュアーは実装の堅牢性が確認されたとして LGTM: true を判定しなければならない。

### Requirement: テストコードのトートロジー・甘いアサーション検出

システムは、実装されたテストコードに対して、実装ロジックのコピペによるトートロジーアサーションや、事実上何も検証していない甘いアサーションを検出しなければならない（SHALL）。

#### Scenario: トートロジーアサーションの検出

- **WHEN** テストコードの期待値計算にプロダクションコードと同一の計算式が使用されている
- **THEN** レビュアーは固定リテラル値による検証への修正を指摘しなければならない。

### Requirement: レビュープロトコルの機械的フェーズゲート検証

フェーズゲート検証スクリプト（`verify-gate.ps1` / `verify-gate.sh`）は、必須設問への回答、ロール別最新 `LGTM` 判定、保留指摘への `[HOLD-01]` 形式タグ付与、ならびに Gate 3（`archive`）における Apply 完了時 Verify・UAT 承認記録、テスト結果（`*.xml` および `.NET` `*.trx`）の構文・合否・最新ラン基準鮮度、未コミット変更ゼロ、有効保留タグの `handover.md` 転記、および復旧案内を PS1/SH 同等に検査しなければならない（SHALL）。

#### Scenario: レビュープロトコル検証の正常通過

- **WHEN** `reviews.md` に各必須設問への具体的な回答と対象全ロールの最新 `LGTM: true` が記録されている
- **THEN** ゲート検証スクリプトは `PASS` を出力し、終了コード 0 で正常終了しなければならない。

#### Scenario: レビュー指摘未解決時のゲート停止

- **WHEN** `reviews.md` においていずれかのロールの最新判定が `LGTM: false` であるか、未回答の必須設問が存在するか、「対応方針: 保留」の指摘セクションに `[HOLD-01]` 形式タグが付与されていないか、または `apply-verify` / `UAT承認` 記録の形式が欠落・不一致である
- **THEN** ゲート検証スクリプトは原因箇所と具体的な修正手順（`reviews.md` 追記形式・`handover.md` の `- **UAT承認**: 承認済み (<YYYY-MM-DD>)` 書式等）を伴う `FAIL` を出力し、終了コード 1 で処理を停止しなければならない。

#### Scenario: Gate 3におけるテストエビデンス（XML / .trx）の構文・合否・最新ラン基準鮮度検証

- **WHEN** `verify-gate.ps1 -Gate archive` または `verify-gate.sh --gate archive` を実行する
- **THEN** スクリプトは以下のすべてを PS1/SH 同等に検証し、未達時は選定根拠・問題ファイル・比較時刻・失敗詳細・本リポジトリの MTP テスト実行コマンドを含む回復案内を出力して終了コード 1 で停止しなければならない：
  1. **エビデンスルート解決**: `-EvidenceDir` 明示時は当該単一ルート、未指定時は `test-results` が存在すればそれを使用し、不在時は存在する全 `test/TestResults` および `test/*/TestResults` を自動収集すること。
  2. **ラン単位と破損ラン・同一秒タイブレーク**: 正常な非テスト XML（`<coverage>` 等）を除く**全テスト結果候補（有効・失敗・0件・0バイト・構文破損・開始タグ前途中切断・必須要素欠落をすべて含む）**を対象に、`TestRun_<ts>` セグメントをランルート（ネストした `Unit`/`Integration`/`E2E` を同一ランに集約。無ければ親ディレクトリ）とし、各ルートで最新 `Mtime` 降順・同一秒時はランルート辞書順降順で決定的に最新ランを選定すること（これにより直近ランが 0 バイト・破損・0 件のみのときに過去ランへフォールバックしない）。複数ルート時は鮮度内（`maxCodeMtime - 1` 以降）の最新ランを持つ全ルートを検証し、0 件なら鮮度切れ FAIL、いずれか 1 つでも異常・失敗があれば FAIL とすること。
  3. **XML / `.trx` 構文・結果完全検証**: UTF-8 BOM・`xmlns` 名前空間・同一ラン内複数ファイルを許容しつつ、`*.xml`（`<testsuite>`/`<testsuites>`/`<test-run>`/`<test-results>`）と `*.trx`（`<TestRun>` かつ `<Counters>` 必須）について、`total`（未設定時 `executed`）`> 0`、かつ `<Counters>` に `executed` があれば `executed > 0`（全件スキップ拒否）、かつ失敗指標（`failures`/`errors`/`failed`/`error`/`timeout`/`aborted`/`inconclusive`）がすべて 0、かつ `<ResultSummary outcome="...">` が存在する場合は `Completed` / `Passed`（大文字小文字非依存）のみ許可（`Failed`/`Aborted`/`Error`/`Timeout`/`Inconclusive`/`NotExecuted` 等は失敗詳細・失敗テスト名要約付きで FAIL）とすること。
  4. **鮮度・未コミット・外部コマンド安全性**: 対象ラン内の最古有効結果 `Mtime + 1 >= maxCodeMtime`（全 `TestResults` ルート・`openspec/`・`*.md`・`.gitignore` 除外）であり、`-SkipGitCheck` なし時は未コミット変更が 0 件であり、外部 Git コマンドにはタイムアウト保護を備えること。

#### Scenario: Gate 3における Zero-State 不在・有効結果 0 件時の回復導線

- **WHEN** エビデンスディレクトリが存在しない、またはテスト結果ファイルが 0 件（非テスト XML のみ含む）の状態で Gate 3 を実行する
- **THEN** スクリプトはクラッシュせず、Zero-State の原因（不在パスまたは有効結果 0 件）とともに本リポジトリで `.trx` を出力できる具体的な MTP 実行コマンド（`run_tests_with_coverage.ps1` / `dotnet test -- --results-directory ... --report-xunit-trx`）を案内し、終了コード 1 で終了しなければならない。

#### Scenario: Gate 3における保留指摘タグの転記漏れ検出

- **WHEN** Gate 3 検証を実行する
- **THEN** スクリプトは `reviews.md`（HTML コメント・コードフェンス除外）から 2 桁以上の数字連番を持つ `[HOLD-01]` 形式の保留タグ（後続サイクルで解消済みと宣言されたタグを除く）を抽出し、`handover.md` にすべての有効タグが記載されている場合は通過させ、1 件でも欠落している場合は欠落タグ名と転記案内を出力して終了コード 1 で停止しなければならない。

### Requirement: 既存エージェント向け SDD スキル配布・旧ワークフロー撤去と非衝突共存

システムは、`sdd-propose` / `sdd-apply`（`references/verify-fallback.md` 同梱） / `sdd-archive` スキルおよび `run_propose_review.py`（`roles` フィルタ・担当限定対応）を本リポジトリの既存 4 エージェント（`.agents/`, `.github/`, `.opencode/`, `.hermes/`）へ展開し、廃止対象（`run_archive_review.py`・`checklist_archive.md`・旧ワークフロー）を除去しつつ `.claude/` 非生成・`.gemini/`・OpenSpec CLI 生成物と非衝突共存し、ローカル拡張の上書き退行を自動テストで検知できなければならない（SHALL）。

#### Scenario: 既存 4 エージェントのみへのスキル展開と未存在・エントリー境界の維持

- **WHEN** `-AgentTargets auto -Force -SkipConfig` で `openspec-kit` を適用する（`.agents/`, `.gemini/`, `.github/`, `.opencode/`, `.hermes/`, `CLAUDE.md`, `GEMINI.md` が存在し、`.claude/` が不在）
- **THEN** 4 エージェントの `skills/sdd-*` に同一内容（`sdd-apply/references/verify-fallback.md` 含む）が配置され、4 箇所の旧 `sdd-archive/scripts/run_archive_review.py` および `openspec/templates/checklist_archive.md` は削除され、`.claude/` は作成されず、`.gemini/` には `sdd-*` を配置せず、既存の `CLAUDE.md` / `GEMINI.md` は無改変で保持されなければならない。

#### Scenario: 旧 SDD ワークフローの完全撤去と opsx / CLI 1.15.0 生成物の共存

- **WHEN** 同期および再実行による冪等性確認を完了する
- **THEN** `.agents/workflows/sdd-*.md` および `.bak*` は残存せず、`opsx-*` コマンドおよび各エージェントの `openspec-*` スキルが OpenSpec CLI `1.15.0` 相当のまま `sdd-*` と衝突なく共存しなければならない。

#### Scenario: run_workflow 並列レビュー用スクリプトの実行ガードとエラー境界

- **WHEN** `sdd-propose/scripts/run_propose_review.py` を通常の `python` CLI から直接実行する、または `run_workflow` 実行時に不正 `change_name` や `roles` フィルタ（正常サブセット／未知ロール）を指定する
- **THEN** 通常 `python` 実行時は終了コード `2` で代替手順を標準エラー出力して安全停止し、`run_workflow` で `roles` に有効な部分集合（例: `["se-reviewer"]`）を指定した場合は対象ロールのみ担当セクション限定プロンプトで起動し、不正な `change_name` または未知ロール時は `ValueError` で拒否しなければならない。

#### Scenario: 外部前提不在または手動設定ミス時の検知と安全停止

- **WHEN** 参照元 `AIUtils` パスまたは必須 CLI（`openspec`, `pwsh`, `python`）が不在である、または `openspec/config.yaml` の YAML 構文不備や `config.kit.yaml` / `config.yaml.bak-*` 残留が発生する
- **THEN** 適用前または検証時にエラーとして検知・停止し、`config.yaml` の修復および `openspec instructions` による設定読み込み検証（stderr 警告 0 件・`context` 非空）を経て復旧できなければならない。

#### Scenario: 上流再同期時の Gate 3 ローカル拡張上書き退行の自動検知と復旧

- **WHEN** 将来の `install.ps1 -Force` 等の上流再同期により `openspec/scripts/verify-gate.{ps1,sh}` のローカル拡張（`.trx` 解析・複数 `TestResults/` 解決・`TestRun_<ts>` ラン単位判定）が上書き消失した状態でテストスイートを実行する
- **THEN** リポジトリ常設の自動テスト（`VerifyGateTests.fs`）が即座に失敗（Red）して退行を検知し、ローカル拡張パッチの復旧および運用注意ドキュメント記載の手順で回復できなければならない。

### Requirement: ルールファイル（AGENTS.md）のサイズ上限遵守と固有ルール保全

システムは、ルールファイル `AGENTS.md`（UTF-8 BOM なし、Prettier 整形後）の総バイト数を Antigravity CLI 上限である `24,000` バイト未満に維持し、管理区間内外のプロジェクト固有規約・スキル説明および `openspec/config.yaml` の固有設定を欠落なく保全しなければならない（SHALL）。

#### Scenario: 更新・整形後 AGENTS.md の 24,000 バイト未満維持と固有規約・SemVer 連動表保全

- **WHEN** スリム化された `AGENTS.openspec.md` で `AGENTS.md` の管理区間を置換し、管理区間外の `sdd-archive` スキル説明を新仕様へ同期し、対象限定 Prettier 整形後に `AGENTS.md`（UTF-8 BOM なし）を検査する
- **THEN** 総バイト数が `24,000` バイト未満であり、管理区間外のプロジェクト概要・構成・利用可能な Skills・自動フォーマット・実装ガイドライン・セマンティックバージョニング（L3/L2/L1 連動表）・参考情報が矛盾なく保持されていなければならない。

#### Scenario: AGENTS.md サイズ超過およびマーカー破損時の異常系ハンドリング

- **WHEN** `AGENTS.md` が `24,000` バイト以上へ超過する、または `<!-- openspec-kit:begin` / `<!-- openspec-kit:end -->` マーカーの片側欠損・多重・順序逆転が発生した状態で同期または自動テスト検証を行う
- **THEN** マーカー破損時は `install.ps1` が二重追記せずエラー終了して修復手順を案内し、`24,000` バイト以上へ超過した場合は `install.ps1` が警告を出力した上でリポジトリの自動検証テスト（`VerifyGateTests.fs`）が不合格（FAIL）として阻止し、管理区間外の分割により `24,000` バイト未満へ回復させなければならない。

#### Scenario: openspec/config.yaml の固有設定保持と skills 参照切替

- **WHEN** `openspec/config.yaml` の更新内容および `openspec instructions apply --change "<name>" --json` 出力を検査する
- **THEN** `reviews.skills` が代表パス `.agents/skills/sdd-{propose,apply,archive}/SKILL.md`（他 3 エージェント環境では自ディレクトリの同スキルへ読み替え）を参照し、`reviews.required_phases` が `[propose, apply]`、`reviews.templates.verify_fallback` が定義され、廃止された `checklist.archive` 参照が存在せず、かつ F# / Avalonia / Alpine 技術スタック・SemVer 2.0.0・`test/TestResults/`・HTML モック要件・`chore` 許可などの固有設定が失われず CLI から正常に読み込まれなければならない。

### Requirement: Apply完了時VerifyとUATを経たフェーズ責務分離

システムは、Apply フェーズの全機能グループ完了後に①全テスト・カバレッジの一括実行（DoD エビデンス出力）と② `se-reviewer` 1 体による Apply 完了時 Verify を実施・記録し、その通過後に UAT 承認記録を経て、Archive フェーズでは LLM サブエージェントを起動せず `handover.md` 作成と Gate 3 機械検証のみで完了させなければならない（SHALL）。

#### Scenario: 公式Verifyスキル優先と内蔵フォールバックのハイブリッド実行

- **WHEN** Apply 全機能グループの Gate 2 完了後に Apply 完了時 Verify を実行する
- **THEN** 導入済みエージェントのスキルディレクトリを横断検索して公式 `openspec-verify-change` が存在する場合はそれを使用し、不在または読み取りエラー時は同梱の `sdd-apply/references/verify-fallback.md` を使用して `se-reviewer`（`pro`）1 体のみで Completeness・Correctness・Coherence・メイン仕様 SSoT 整合・ロールバック安全性を検証し、使用プロトコルと共に `reviews.md`（フェーズ `apply-verify`）へ記録し、`CRITICAL`・Scenario 未カバー・仕様/設計乖離がある場合は UAT への進行を阻止して再 Verify（最大 3 サイクル）を実施しなければならない。

#### Scenario: UAT差し戻しとArchiveにおけるLLMレビューゼロ化

- **WHEN** Apply 完了時 Verify 通過後に UAT を実施し、その後 `sdd-archive` および Gate 3 を実行する
- **THEN** UAT では受け入れ基準達成状況・DoD エビデンス・Verify 結果・動作確認手順をユーザーへ提示し、差し戻し時は仕様変更を伴うなら `specs/`・`design.md` 更新後に Apply 修正→DoD 再実行→再 Verify へ戻し、UAT 承認時は `handover.md` に `- **UAT承認**: 承認済み` を記録して Gate 3 で末尾 `apply-verify`（`se`・`LGTM: true`）と UAT 承認記録を機械検証し、`sdd-archive` フェーズでは LLM サブエージェントを一切起動せずにアーカイブ・PR 作成へ進まなければならない。

### Requirement: 計画・記録成果物と規約のトークン効率化

システムは、`test_plan.md`・`review_record.md`・`handover.md` の各テンプレートおよび `AGENTS.openspec.md`・`config.yaml`・各スキル `sdd-reference.md` において、必須ガードレールを維持しつつ重複記述を排除した軽量構造を提供しなければならない（SHALL）。

#### Scenario: テスト計画テンプレートの軽量化と二重記述排除

- **WHEN** `openspec/templates/test_plan.md` を検査する
- **THEN** テンプレートはカバレッジ目標とモック境界、Scenario とテストケース ID（および対応機能グループ）のトレーサビリティマトリクス、および C2 デシジョンテーブル対象ロジックの特定のみで構成され、個別テストケースの入力値・期待値表を二重記述するセクションを持たない構成でなければならない。

#### Scenario: レビュー記録・引き継ぎ書の要約化と三重規約の単一ソース化

- **WHEN** `openspec/templates/review_record.md`・`openspec/templates/handover.md`・`openspec/config.yaml`・`AGENTS.md`・各スキル `sdd-reference.md` を検査する
- **THEN** `review_record.md` は担当設問回答・破壊テスト結果要約・指摘事項（保留時 `[HOLD-01]` タグ・解消済み保留タグ欄含む）・判定のみに圧縮され、`handover.md` は UAT 承認・変更サマリ・品質エビデンス・`[HOLD-01]` 転記・運用注意に絞られ、`config.yaml` および `AGENTS.md` 管理区間は必須規約キーワード（C0/C1/C2 基準・単一ライター原則・ゲートコマンド）を保持しつつ重複長文を削減した構成でなければならない。
