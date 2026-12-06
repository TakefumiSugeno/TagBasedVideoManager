# Design: update-openspec-kit-token-efficiency

## Context

- 本変更の動機と背景は [proposal.md](proposal.md) を参照。
- 参照元 `AIUtils`（`main` @ `757a7d7`）の最新版 `verify-gate.ps1` / `verify-gate.sh` には Gate 3 のテスト結果 XML 合否・鮮度検査が追加されているが、そのまま適用すると本リポジトリの以下の実態と衝突する：
  1. `global.json` が `Microsoft.Testing.Platform`（MTP）を指定しており、テスト結果は `*.trx`（`<TestRun>` / `<ResultSummary><Counters>`）で出力される。
  2. `TagBasedVideoManager.slnx` 配下に 2 テストプロジェクトが存在し、`test/TagBasedVideoManager.Tests/TestResults/TestRun_<ts>/{Unit,Integration,E2E}/*.trx`、`test/TagBasedVideoManager.Renamer.Tests/TestResults/TestRun_<ts>/*.trx`、および統合 `test/TestResults/TestRun_<ts>/*.trx` のようにプロジェクト別・カテゴリネスト・タイムスタンプ蓄積構造となっている。
  3. 上流 `verify-gate.sh`（`inspect_test_xml`）は `!has_test_tag` を `broken` より先に評価するため開始タグ前途中切断ファイルが `STATUS=SKIP` で素通りし、さらに全結合文字列への `O(N^2)` `substr` ループとなる課題、および `verify-gate.ps1` の `Invoke-GitUtf8` にタイムアウト未設定の課題がある。
- あわせて Windows `wslc`/WSL3 境界越しでの安定接続のため、`scripts/common.ps1` L837（`0.0.0.0:${Port}:5620`）とポート範囲検証を同梱する。

## Goals / Non-Goals

- **Goals**:
  1. `AIUtils`（`757a7d7`）のトークン効率化版 `openspec-kit` を 4 エージェント・`openspec/`・`AGENTS.md`（管理区間外 L51 旧記述含む）へ正確に取り込み、廃止 5 ファイルを削除する。
  2. `openspec/config.yaml` のプロジェクト固有規約を保全したまま新フロー構成へマージする。
  3. `openspec/scripts/verify-gate.ps1` / `verify-gate.sh` に `.trx` 完全解析・複数 `TestResults/` 自動解決・`TestRun_<ts>` ラン単位集計（破損ラン選定＋同一秒タイブレーク）・診断ログ拡充・Git タイムアウト・`awk` `O(N)` 走査（PS1/SH パリティ）を実装し、`VerifyGateTests.fs` で退行を自動検知できるようにする。
  4. `scripts/common.ps1` の `0.0.0.0:${Port}:5620`＋`[ValidateRange(1, 65535)]` を採用し、`DeployScriptTests.fs` と `README.md` 運用注意を更新して全テスト Pass を達成する。
- **Non-Goals**:
  - `src/` 配下のアプリケーションコードおよび `<Version>` の変更。
  - `AIUtils` リポジトリ自体の改修、`.claude/` の新規作成、`.gemini/` への `sdd-*` 配置、`scripts/deploy.sh` の変更。

## Decisions

### Decision 1: 案 3（上流同期＋ローカル Gate 3 拡張＋常設テスト保護）の採用

- **採用理由**: 既存の 2 プロジェクト MTP `.trx`＋`TestRun_*` 蓄積運用を崩さず、別リポジトリ `AIUtils` の先行改修待ちなしで本リポジトリ内に閉じて安全に導入できる。
- **代替案**:
  - _案 1（`AIUtils` 先行改修）_: 別リポジトリ作業が先行ブロッカーとなるため、将来 `AIUtils` へ還流する改善候補として `handover.md` へ記録する。
  - _案 2（JUnit XML 運用へ変更）_: 既存 2 プロジェクトのテストスクリプト・カバレッジ運用への影響が大きい。
- **退行防止策**: `test/TagBasedVideoManager.Renamer.Tests/VerifyGateTests.fs` を常設し、将来の `install.ps1 -Force` 再同期でローカル拡張が誤って上書き消失しても `dotnet test` が即失敗（Red）して検知できるようにする。

### Decision 2: `verify-gate.{ps1,sh}` の複数 `TestResults/` 解決・`TestRun_<ts>` ラン単位・`.trx` 完全解析仕様

1. **エビデンスルート自動解決と除外パターン**:
   - `-EvidenceDir` 明示指定時: 指定された単一ディレクトリを対象ルートとする（従来完全互換、`..`・ルート外参照は拒否）。
   - `-EvidenceDir` 未指定（空または未置換 `{{EVIDENCE_DIR}}`）時:
     1. `<root>/test-results` が存在すれば `[test-results]` を対象とする（上流完全互換）。
     2. なければ存在するすべての `test/TestResults` および `test/*/TestResults`（例: `test/TagBasedVideoManager.Tests/TestResults`, `test/TagBasedVideoManager.Renamer.Tests/TestResults`）を収集する。
     3. いずれも存在しない場合は Zero-State FAIL とし、MTP 回復コマンドを案内する。
   - 監視対象コード（`maxCodeMtime`）および `git status` 未コミット検査の除外対象には、解決された全エビデンスルートおよび `(?i)(?:^|/)TestResults(?:/|$)` を含める。

2. **ファイル種別判定・構文・結果完全抽出（XML / `.trx`）**:
   - 各解決ルート配下から拡張子 `*.xml` および `*.trx`（大文字小文字非依存）を再帰収集する。
   - **0 バイト・XML 構文破損・開始タグ前途中切断**:
     - 0 バイトまたは構文エラー（`<?xml ...?><Te` のような開始タグ未完了の非空ファイルを含む）はファイル種別に関わらず **`BROKEN` 候補** として記録する（DTD 処理は無効化）。
     - `verify-gate.sh`（`awk`）では `if (broken)` を `if (!has_test_tag)` より**必ず先に評価**し、途中切断ファイルが `STATUS=SKIP` で素通りするバグを根絶する。また `substr(s, gt + 1)` による `O(N^2)` 再生成を廃止し、走査オフセット `pos` を進める線形 `O(N)` 実装とする。
   - **正常な非テスト XML の除外**:
     - `*.xml` で構文が正常かつテスト要素（`testsuite`, `testsuites`, `test-run`, `test-results`, `TestRun`）を持たないファイル（例: `coverage.cobertura.*.xml` の `<coverage>`）は `SKIP`（除外件数カウントのみ）とする。
     - `*.trx` は拡張子時点でテスト結果必須とし、`<TestRun>` または `<Counters>` が欠落している場合は `BROKEN`（FAIL）とする。
   - **.NET TRX（`<TestRun>`）完全検証**:
     - UTF-8 BOM および `xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"` 名前空間を正しく解釈する（`LocalName` ベース）。
     - 総数: `<Counters>` の `total` 属性（欠落時は `executed` フォールバック）が `<= 0` なら FAIL。
     - **全件スキップ防止**: `<Counters>` に `executed` 属性が存在し `executed <= 0` の場合（`total > 0` でも全件未実行/スキップ）は FAIL。
     - 失敗指標: `<Counters>` の `failed`, `error`（単数形）, `timeout`, `aborted`, `inconclusive` のいずれかが `> 0` なら FAIL。
     - `<ResultSummary outcome="...">`: 属性が存在し、`Completed` または `Passed`（大文字小文字非依存）以外の値（`Failed`, `Aborted`, `Error`, `Timeout`, `Inconclusive`, `NotExecuted` 等）は FAIL。
     - 失敗診断抽出: 失敗時は `outcome`、`Counters` 内訳（`total`/`executed`/`passed`/`failed`/`error`/`timeout`/`aborted`/`inconclusive`/`notExecuted`）、および `<UnitTestResult outcome="Failed" testName="...">` の先頭最大 5 件を出力する。
   - **JUnit/NUnit/Pester XML**: 従来仕様（`tests`/`total > 0`、`failures`/`errors`/`failed == 0`）を完全維持する。

3. **`TestRun_<ts>` ラン単位・破損ラン選定・同一秒タイブレーク・複数ルート判定**:
   - 各結果候補（`SKIP` 以外の全候補: 有効・失敗・0件・`executed=0`・0バイト・構文破損・必須要素欠落）のラン単位（`runRoot`）を次で決定する：
     - ルート基準相対パスに `TestRun_[^/]+` セグメントが含まれる場合 → その `TestRun_<ts>` ディレクトリ（よって `TestRun_<ts>/Unit/*.trx`, `Integration/*.trx`, `E2E/*.trx` は同一 `runRoot` へ集約される）。
     - 含まれない場合 → ファイルの直接親ディレクトリ（ルート直下なら `'.'` のフラット配置）。
   - 各エビデンスルートごとに、全候補（有効・破損問わず）から **`Mtime` 降順 → 同一秒時は `runRoot` 相対パス辞書順降順** で決定的に **`latestRunRoot`** を 1 つ選定する（PS1/SH 同一選定を保証し、直近ランが 0 バイト・破損・0 件のみのときに過去ランへフォールバックしない）。
   - **検証スコープの判定**:
     - **単一ルート時（`-EvidenceDir` 指定または存在ルート 1 箇所）**: その `latestRunRoot` 内の全候補が健全（0B/破損/0件/`executed=0`/失敗 0）かつ最古有効結果 `Mtime + 1 >= maxCodeMtime` であること。
     - **複数ルート時**: すべてのルートについてそれぞれの `latestRunRoot` の最新 `Mtime` を算出し、`Mtime + 1 >= maxCodeMtime`（鮮度内）の最新ランを持つルート群を対象集合とする。対象集合が 0 件なら「すべてのルートが鮮度切れ」で FAIL、1 件以上ある場合は**対象集合内の全ルートの `latestRunRoot`** を検証し、いずれか 1 件でも破損・0バイト・0件・`executed=0`・失敗指標あり・同ラン内最古ファイル鮮度不足があれば FAIL とする（古い放置 `test/TestResults/` による誤 FAIL を防ぎつつ、Web/Renamer 両実行時の片側失敗やネスト内片側失敗を 100% 捕捉する）。

4. **可観測性・回復案内・外部コマンドタイムアウト**:
   - 実行ログに「対象ルート一覧」「各ルートの選定 `latestRunRoot`・トリガーファイル名・`Mtime`」「スキップされた過去ラン数・非テスト XML 件数」を出力する。
   - FAIL 時は問題ファイル・比較時刻（ISO8601 UTC）・最新コードファイル・TRX 失敗内訳/テスト名、および本リポジトリの MTP 回復コマンド（`pwsh ./test/TagBasedVideoManager.Tests/run_tests_with_coverage.ps1` / `pwsh ./test/TagBasedVideoManager.Renamer.Tests/run_tests_with_coverage.ps1` / `dotnet test --project ... -- --results-directory ... --report-xunit-trx`）を出力する。
   - `verify-gate.ps1` の `Invoke-GitUtf8` に **30 秒タイムアウト**（`$proc.WaitForExit(30000)`、超過時は `$proc.Kill($true)` してタイムアウトエラーを返却）を追加し、Git ロックや fsmonitor ハング時の永久停止を防ぐ。

### Decision 3: `openspec/config.yaml` 手動マージと `AGENTS.md` 整合

- `install.ps1` は `-SkipConfig` 付きで実行し、既存 `config.yaml` を上書きしない。
- `openspec/config.yaml` の固有設定（F# / .NET 10 / Giraffe / SQLite / FFmpeg / Alpine / Tailwind / Avalonia.FuncUI / xUnit / Playwright / `test/TestResults/` / HTML モック / SemVer 2.0.0 / `chore` 許可）をすべて保持したまま以下を更新する：
  - `reviews.required_phases: [propose, apply]`
  - `reviews.roles[].phases`: `user-reviewer` → `[propose]`、`se-reviewer` → `[propose, apply]`、`pg-reviewer`/`qa-reviewer` → `[apply]`
  - `reviews.templates.verify_fallback: ".agents/skills/sdd-apply/references/verify-fallback.md"` を追加し、`reviews.templates.checklist.archive` を削除
  - `reviews.skills` が代表パス `.agents/skills/...`（他 3 エージェント環境では自ディレクトリの同スキルへ読み替え）である旨を明記
  - `context` / `rules` / `operations` を重複なく新フローへ整理
- `AGENTS.md` 管理区間外 L51 の `sdd-archive` 説明から旧記載 `4 ロール総括レビュー` を除去し、新仕様（`UAT承認後・handover.md・Gate 3・PR作成`）へ合わせる。また `24,000 B` 超過時は `install.ps1` の警告に加え `VerifyGateTests.fs` で自動テスト不合格として阻止する。

### Decision 4: `scripts/common.ps1` ポート公開仕様・境界保護・DoD MTP 実行手順

- `scripts/common.ps1`:
  - `New-RunArguments` の `[int]$Port` に `[ValidateRange(1, 65535)]` を付与し、範囲外ポート直接指定を早期拒否する（`Resolve-WebPort` の既定 `5620` フォールバック契約は維持）。
  - `-p` 引数を `"0.0.0.0:${Port}:5620"` とする（Windows `wslc`/WSL3 境界での到達性確保のため。Linux `scripts/deploy.sh` はランタイム既定で全公開のため `${PORT}:5620` 据え置き）。
  - `README.md`（および Archive 時 `handover.md`）に全インターフェース公開に伴う LAN 露出リスク・ファイアウォール注意を追記する。
- **DoD 一括実行（Task 4.1）の MTP 具体手順と依存分離**:
  - 両プロジェクトの全テスト（フィルタなし全件）を MTP で実行し、各プロジェクトの `TestResults/TestRun_<ts>/`（または統一 `test/TestResults/TestRun_<ts>/` に別名 `Web_net10.0.trx` / `Renamer_net10.0.trx`）へ TRX + Cobertura を出力する：
    ```powershell
    $ts = Get-Date -Format "yyyy-MM-dd_HH_mm_ss"
    dotnet test --project test/TagBasedVideoManager.Renamer.Tests/TagBasedVideoManager.Renamer.Tests.fsproj -- --results-directory "test/TagBasedVideoManager.Renamer.Tests/TestResults/TestRun_$ts" --report-xunit-trx --report-xunit-trx-filename "Renamer_${ts}_net10.0.trx" --coverlet --coverlet-output-format cobertura --coverlet-include "[TagBasedVideoManager.Renamer]*" --parallel none
    dotnet test --project test/TagBasedVideoManager.Tests/TagBasedVideoManager.Tests.fsproj -- --results-directory "test/TagBasedVideoManager.Tests/TestResults/TestRun_$ts" --report-xunit-trx --report-xunit-trx-filename "Web_${ts}_net10.0.trx" --coverlet --coverlet-output-format cobertura --coverlet-include "[TagBasedVideoManager]*" --parallel none
    ```
  - カバレッジ基準の検証範囲: `.NET` プロダクションコード変更がないため、Cobertura は既存テスト全件の回帰なしを確認し、新規・変更対象である PowerShell/Bash スクリプト（`verify-gate.{ps1,sh}`, `scripts/common.ps1`）については `test_plan.md` の境界値・C2 デシジョンテーブル（`DT-01`〜`DT-14`）・PS1/SH パリティの全テスト 100% Pass で網羅性を担保する。
  - **依存関係の分離**: Task 4.1 の `E2E-01` は `VerifyGateTests.fs` 内の「隔離された一時 Git リポジトリ＋実 `dotnet` 準拠 TRX」で実行し、本リポジトリのライブ `-Gate archive` 通過確認は Task 4.2（`apply-verify`）および Task 4.3（UAT 承認）完了後の `sdd-archive` フェーズで行う。

## Risks / Trade-offs (故障シミュレーション・異常系対策)

- **[Risk] `install.ps1 -Force` の再同期で `verify-gate.{ps1,sh}` のローカル拡張が上書き消失する**
  → _Mitigation_: `VerifyGateTests.fs` を常設テストに組み込み、上書き消失時は即テスト赤で検知＋`handover.md`・`AGENTS.md` に復元手順を明記。
- **[Risk] テスト実行途中クラッシュによる 0 バイト・開始タグ前途中切断ファイルや、`TestRun_<ts>/{Unit,Integration,E2E}` 片側失敗の見逃し**
  → _Mitigation_: `TestRun_<ts>` ラン単位集約、全結果候補からの最新選定、`verify-gate.sh` での `broken` 先行判定により 100% FAIL 側へ倒す。
- **[Risk] 外部 `git` プロセスハングや大容量 `.trx` での `awk` 遅延**
  → _Mitigation_: `Invoke-GitUtf8` 30 秒タイムアウト＋強制キル、および `awk` の線形 `O(N)` オフセット走査で防止。
- **[Risk] `git stash pop` による他スタッシュ取り違えや `data/` / `thumbnails/` 消失**
  → _Mitigation_: `git stash list` で退避メッセージ一致のインデックスを特定して `git stash apply stash@{n}`＋確認後 `drop` を用い、`git clean -fd`・`git stash -u` は厳禁とする。

## Migration Plan & Rollback

1. **適用順序**:
   - Group 1: `VerifyGateTests.fs`（キット同期・`IT-02`/`IT-04` 含む先行 Red）→ `install.ps1 -AgentTargets auto -Force -SkipConfig`・`config.yaml` 手動マージ・`AGENTS.md` 管理区間外 L51 同期＆対象限定 Prettier → レビュー & Gate 2。
   - Group 2: `VerifyGateTests.fs`（`.trx`/複数ルート/ネスト/タイブレーク/途中切断/PS1-SH 必須パリティ先行 Red）→ `verify-gate.{ps1,sh}` ローカル拡張実装（Green）→ `PSScriptAnalyzer`・`bash -n` → レビュー & Gate 2。
   - Group 3: `DeployScriptTests.fs`（`0.0.0.0:<port>:5620`＋範囲外ポート拒否 先行 Red）→ `scripts/common.ps1` スタッシュ特定復元＆`[ValidateRange(1, 65535)]` 追加・`README.md` 運用注意追記 → レビュー & Gate 2。
   - Group 4: MTP 2 プロジェクト DoD 一括実行＆隔離 `E2E-01` → `se-reviewer` Apply 完了時 Verify → UAT 提示 → UAT 承認後 `sdd-archive`（ライブ Gate 3）。
2. **Rollback**:
   - PR マージ前: `chore/update-openspec-kit-token-efficiency` ブランチの変更を破棄し `develop` へ復帰。
   - PR マージ後: Merge commit に対する `git revert -m 1 <merge-commit>` で安全にロールバック可能（DB・`src/` への破壊的変更なし）。
