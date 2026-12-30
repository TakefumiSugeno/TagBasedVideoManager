# Proposal: update-openspec-kit-token-efficiency

## Meta

- **Level**: L2（通常変更: SDD ワークフロー/テンプレート/スキル同期、フェーズゲート拡張、デプロイスクリプト設定更新）
- **Type**: chore
- **Application Versioning (SemVer 2.0.0)**: Web アプリ（`TagBasedVideoManager`）およびデスクトップアプリ（`TagBasedVideoManager.Renamer`）の `src/` プロダクションコードに変更がないため、両プロジェクトの `<Version>` は据え置き（変更なし）とする。

## Why

1. **SDD ワークフローのトークン効率化と責務整理**: 現行の `openspec-kit` は Propose/Apply で全項目レビューを行い、さらに Archive 時に 4 ロール総括レビュー・重複規約読み込みを行うためトークン消費が大きい。参照元 `D:\programming\repos\MyGitHubRepos\AIs\AIUtils`（`main` ブランチ @ `757a7d7`、`2026-12-03-optimize-sdd-token-efficiency` 反映済み）の最新 `openspec-kit` を取り込み、TDD 3 権分立・C0/C1/C2 基準・Adversarial QA のガードレールを維持したままワークフローをスリム化する。
2. **本リポジトリ固有の `.trx`・2 プロジェクト分割 `TestResults/` 運用との整合（案 3）**: 上流の強化版 Gate 3（`verify-gate.ps1` / `verify-gate.sh`）は `*.xml`（JUnit/NUnit/Pester）および単一エビデンス配下の最古 XML 更新時刻のみを検査する仕様である。一方、本リポジトリは `Microsoft.Testing.Platform`（`global.json`）で `*.trx` を出力し、Web テスト（`test/TagBasedVideoManager.Tests/TestResults/TestRun_<ts>/{Unit,Integration,E2E}/*.trx`）・Renamer テスト（`test/TagBasedVideoManager.Renamer.Tests/TestResults/TestRun_<ts>/*.trx`）・統合 `test/TestResults/TestRun_<ts>/*.trx` がランごとに蓄積する。そのため本リポジトリ側 `verify-gate.{ps1,sh}` に `.trx` 完全解析・複数 `TestResults/` 自動解決・`TestRun_<ts>` ラン単位集計と破損ラン防止（PS1/SH パリティ）をローカル拡張し、常設テスト `VerifyGateTests.fs` で再同期時の上書き退行を防ぐ。
3. **ポート公開設定の反映同梱**: Windows の `wslc`/WSL3 境界越しで Web コンテナへ安定接続できるよう `scripts/common.ps1` の `New-RunArguments` で `-p 0.0.0.0:${Port}:5620` へ明示バインドする変更を同梱し、境界外ポート検証と既存テスト期待値および運用上の注意（LAN 露出に関する注意喚起）を整備する。

## What Changes

- **最新 `openspec-kit`（`AIUtils` `main` @ `757a7d7`）の取り込みとクリーンアップ**:
  - `install.ps1 -TargetPath . -BaseBranch develop -EvidenceDir test/TestResults/ -AgentTargets auto -Force -SkipConfig` により、既存 4 エージェント（`.agents/`, `.github/`, `.opencode/`, `.hermes/`）の `sdd-*` スキル・`openspec/agents/*`・`openspec/templates/*`・`AGENTS.md` 管理区間を最新化する（`sdd-apply/references/verify-fallback.md` 新設、`run_propose_review.py` の担当セクション限定・`roles` 引数対応を含む）。
  - 廃止された `sdd-archive/scripts/run_archive_review.py`（4 エージェント配下）および `openspec/templates/checklist_archive.md` を削除する。
  - `AGENTS.md` 管理区間外の旧記載（`sdd-archive` 説明の `4 ロール総括レビュー`）を新仕様に合わせて同期し、`openspec/config.yaml` の固有設定を保全しつつ `required_phases: [propose, apply]`・`verify_fallback`・新ワークフロー規約へ手動マージする（`checklist.archive` 参照を除去）。
- **Gate 3（`openspec/scripts/verify-gate.ps1` / `verify-gate.sh`）の拡張と退行防止テスト追加**:
  - 既存の JUnit/NUnit/Pester `*.xml` に加え、`.NET` `*.trx`（`<TestRun>`・`<Counters>`・`<ResultSummary>`、`error` 単数形、`executed=0` 全件スキップ、`outcome` 非正常値、失敗テスト名抽出）を PS1/SH パリティで解析する。
  - エビデンスルート自動解決（`test-results`、または `test/TestResults` と `test/*/TestResults` の全存在ルート）と `TestRun_<ts>` ラン単位判定（ネスト `Unit`/`Integration`/`E2E` を同一ランに集約、全テスト結果候補からの最新選定による破損ランすり抜け防止、同一秒タイブレーク、`Invoke-GitUtf8` タイムアウト）を実装する。
  - `test/TagBasedVideoManager.Renamer.Tests/VerifyGateTests.fs` を追加し、`.trx`・鮮度・PS1/SH パリティ・キット整合・`install.ps1 -Force` 上書き退行を自動検証する。
- **メイン仕様 SSoT へのデルタ同期とデプロイスクリプト変更の同梱**:
  - `openspec/specs/review-framework/spec.md` および `openspec/specs/container-deployment-scripts/spec.md` を更新する。
  - `scripts/common.ps1` の `New-RunArguments` で `-p 0.0.0.0:${Port}:5620` および `[ValidateRange(1, 65535)]` を採用し、`test/TagBasedVideoManager.Renamer.Tests/DeployScriptTests.fs` と `README.md` 運用注意を更新する。

## Capabilities

### New Capabilities

<!-- なし（既存の 2 Capability の拡張・変更で管理する） -->

### Modified Capabilities

- `review-framework`: 担当限定レビュー・Cycle 2+ NG ロール×差分再レビュー・Apply 完了時 Verify（`se-reviewer` 1 体・ハイブリッド）・UAT・Archive LLM 起動ゼロ・Gate 3 強化（`.trx` 完全解析・複数 `TestResults/` 解決・`TestRun_<ts>` ラン単位判定・Zero/Error 回復案内・上書き退行防止自動テスト）を規定する。
- `container-deployment-scripts`: `scripts/common.ps1` の `New-RunArguments` が `-p 0.0.0.0:<Port>:5620` を生成し、範囲外ポートを早期拒否する要件および公開理由・セキュリティ前提を追加する。

## Non-goals

- `.claude/` ディレクトリの新規作成および `.gemini/` 配下への `sdd-*` スキル展開（`-AgentTargets auto` により既存 4 エージェントのみ対象）。
- `src/TagBasedVideoManager/` および `src/TagBasedVideoManager.Renamer/` のプロダクションコード変更・`<Version>` 変更。
- `scripts/deploy.sh` のポート公開形式変更（Linux コンテナランタイム既定の `${PORT}:5620` のまま据え置き）。
- 参照元 `AIUtils` リポジトリ自体のファイル編集。
- C0/C1/C2 カバレッジ基準、Scenario 網羅率 100%、Adversarial QA 等の品質ガードレール緩和。

## Acceptance Criteria

### Given / When / Then

1. **Given**: 現在のリポジトリ（`.agents/`, `.gemini/`, `.github/`, `.opencode/`, `.hermes/`, `CLAUDE.md`, `GEMINI.md` が存在し、`.claude/` が不在）
   **When**: `install.ps1 -AgentTargets auto -Force -SkipConfig` および `config.yaml` 手動マージを適用する
   **Then**: 4 エージェントの `sdd-*` スキルが同一内容で更新され、廃止対象 5 ファイル（4 箇所の `run_archive_review.py` と `checklist_archive.md`）が削除され、`.claude/` は作られず、`CLAUDE.md` / `GEMINI.md` は無改変であること。
2. **Given**: 更新および対象限定 Prettier 整形後の `AGENTS.md`（UTF-8 BOM なし）と `openspec/config.yaml`
   **When**: ファイルサイズ、固有規約、管理区間外スキル記載、および `openspec instructions apply --change "update-openspec-kit-token-efficiency" --json` 出力を検証する
   **Then**: `AGENTS.md` が `24,000` バイト未満で固有規約・SemVer 表を保持し、`openspec/config.yaml` が固有設定を保持したまま stderr 警告 0 件・`context` 非空で読み込まれること。
3. **Given**: JUnit/NUnit/Pester `*.xml` および `.NET` `*.trx`、2 プロジェクト分割・ネスト `TestRun_*`（`Unit`/`Integration`/`E2E`）・破損/0件/途中切断/全件スキップ/異常 `outcome`・同一秒 `Mtime` 衝突を含む検証環境
   **When**: `openspec/scripts/verify-gate.ps1` と `openspec/scripts/verify-gate.sh` の `-Gate archive` を実行する
   **Then**: すべての正常・異常境界ケースに対して PS1 と SH が同一の PASS/FAIL 判定を行い、MTP 環境向けの具体的回復コマンドおよび診断情報を出力すること。
4. **Given**: `scripts/common.ps1` 復元（`0.0.0.0:${Port}:5620` ＋ `[ValidateRange(1, 65535)]`）および `DeployScriptTests.fs` / `VerifyGateTests.fs` 実装後のリポジトリ
   **When**: 両テストプロジェクト（`TagBasedVideoManager.Tests` および `TagBasedVideoManager.Renamer.Tests`）の MTP テスト一式を TRX + Cobertura 出力付きで実行する
   **Then**: 全テストが 100% Pass（Skip 0 件）し、`TestResults/TestRun_*/` に新しい `.trx` とカバレッジが出力され、隔離された一時リポジトリ上の Gate 3 自動 E2E も PASS すること。
5. **Given**: 本変更の Apply 完了・UAT 承認・Archive 作業後の状態
   **When**: 新ワークフローに従って `se-reviewer` による Apply 完了時 Verify・UAT 承認・`handover.md` 作成・Gate 3（`verify-gate.ps1 -Gate archive`）を実行する
   **Then**: 本変更自身がライブ環境で新 Gate 3 を PASSED で通過できること。

## Impact

- `.agents/skills/sdd-*`, `.github/skills/sdd-*`, `.opencode/skills/sdd-*`, `.hermes/skills/sdd-*`
- `openspec/agents/*`, `openspec/templates/*`, `openspec/scripts/verify-gate.{ps1,sh}`, `openspec/config.yaml`
- `openspec/specs/review-framework/spec.md`, `openspec/specs/container-deployment-scripts/spec.md`
- `AGENTS.md`, `README.md`
- `scripts/common.ps1`
- `test/TagBasedVideoManager.Renamer.Tests/DeployScriptTests.fs`, `test/TagBasedVideoManager.Renamer.Tests/VerifyGateTests.fs`, `test/TagBasedVideoManager.Renamer.Tests/TagBasedVideoManager.Renamer.Tests.fsproj`
