# レビュー記録: update-openspec-kit-token-efficiency / propose / Cycle 1 (user-reviewer)

- **日時**: 2026-12-06
- **フェーズ**: propose
- **タスク**: なし（Propose Cycle 1）
- **レビュアー**: user (user-reviewer)
- **使用プロトコル**: openspec/templates/checklist_propose.md (§1, §4)
- **対象成果物**: `proposal.md`, `specs/review-framework/spec.md`, `specs/container-deployment-scripts/spec.md`

---

## 1. 挑戦的設問への回答（担当セクションのみ）

### 設問1（§1-1）: 仕様書のブラインド比較レビュー — 異常系・境界条件の先出し突合

- **確認内容・回答**:
  `specs/` を開く前に `proposal.md` の背景・目的・変更内容・受け入れ基準のみから異常系・誤操作・境界条件を 5 点予測し、その後に `specs/**/spec.md`・既存 `openspec/specs/`・リポジトリ実ファイルと突合した。
  1. **テスト出力先の不一致と 2 プロジェクト分割・ネスト構造における最新ラン選定破綻**: `TagBasedVideoManager.slnx` 配下に 2 テストプロジェクトがあり、`README.md` L444-457 および両 `run_tests_with_coverage.ps1` は `test/TagBasedVideoManager.Tests/TestResults/TestRun_<ts>/{Unit,Integration,E2E}/*.trx` と `test/TagBasedVideoManager.Renamer.Tests/TestResults/TestRun_<ts>/*.trx` に出力する。`-EvidenceDir test/TestResults/` 単一前提と単一リーフ `latestRunDir` では標準実行と噛み合わず、他プロジェクトやサブカテゴリの失敗を見逃す。さらに「有効結果」基準では直近ランが 0 バイト・破損・0 件時に過去ランへフォールバックする矛盾がある。
  2. **`.trx` 特殊状態・境界条件**: `<Counters>` の単数形 `error` 欠落、全件スキップ（`total > 0` かつ `executed == 0`）、`<ResultSummary outcome="...">` の `Failed` 以外（`Aborted`/`Error`/`Timeout`/`Inconclusive`/`NotExecuted`）、`xmlns`/BOM/`total` 欠落時フォールバック・複数 `.trx` 集計が仕様書で未定義。
  3. **Zero-State / Error-State 回復導線・退行防止要件**: `.NET` 用回復コマンド案内、`apply-verify` / `UAT承認` 書式ミス案内、`VerifyGateTests.fs` による `install.ps1 -Force` 上書き退行防止が `specs/review-framework/spec.md` に未定義。
  4. **PS1/SH パリティと除外パターン**: `-EvidenceDir` 1 箇所のみの除外では 2 テストプロジェクト配下の `TestResults/` との位置関係が曖昧。
  5. **`0.0.0.0:<Port>:5620` の境界外ポート・Why・セキュリティ**: `0`, 負数, `65536` 以上の仕様が未定義（現行 `Resolve-WebPort` はサイレントフォールバック）。全インターフェース公開の Why、`deploy.sh` 非対称性理由、無認証 LAN 公開リスクの注意喚起が欠落。
- **確認根拠**: `proposal.md` L12-63、`specs/review-framework/spec.md` L38-105、`specs/container-deployment-scripts/spec.md` L5-17、`TagBasedVideoManager.slnx` L6-9、`README.md` L444-457、両 `run_tests_with_coverage.ps1`、`scripts/common.ps1` L567-582, L811-838

### 設問2（§1-2）: 都合の良い前提（暗黙の仮定）の告発

- **確認内容・回答**:
  単一 `test/TestResults/` 出力・単一リーフ成功ラン前提、`.trx` 破損ランに有効ファイルが含まれる前提、`error`（単数形）や `executed="0"` が起きない前提、上流 `Invoke-Pester` 案内で `.NET` 利用者が回復できる前提、常に有効ポートのみ入力され無認証公開リスクを自明視する前提、`AGENTS.md` 超過時の阻止主体曖昧さ、の 6 点を告発。
- **確認根拠**: `specs/review-framework/spec.md` L41, L84、`specs/container-deployment-scripts/spec.md` L7-17、`scripts/common.ps1` L567-582, L837

### 設問3（§4）: UIモック（`mockup.html`）の初心者ペルソナ検証

- **確認内容・回答**: 対象外（UI/UX・`src/` プロダクションコード変更なしのため `mockup.html` 不要）。
- **確認根拠**: `proposal.md` L7, L43、`test_plan.md` L128

---

## 2. Adversarial QA（破壊テスト実行結果）※Apply実装レビュー時のみ

対象外（Propose フェーズの仕様レビューのため）

---

## 3. 指摘事項

### 指摘1: 実リポジトリのテスト出力運用（2プロジェクト分離・カテゴリ別サブフォルダ）と `-EvidenceDir test/TestResults/`・単一 `latestRunDir` 仕様の破綻

- **内容**: 2 テストプロジェクト（`TagBasedVideoManager.Tests` / `TagBasedVideoManager.Renamer.Tests`）および `TestRun_<ts>/{Unit,Integration,E2E}` 階層と単一 `test/TestResults/`・単一リーフ `latestRunDir` 仕様が衝突し、通常実行で 0 件 FAIL または他サブフォルダ失敗の見逃しが起きる。
- **重要度**: Critical
- **対応方針**: 採用
- **理由**: 通常のテスト実行手順と Gate 3 が根本的に噛み合っておらず、複数テスト結果の失敗すり抜けリスクがあるため（Cycle 2 向けに `specs/`・`design.md`・`proposal.md`・`test_plan.md`・`tasks.md` で修正する）。
- **対応コミット**: Cycle 2 改訂にて対応予定

### 指摘2: 「最も新しい有効結果が属するディレクトリ」定義による破損・空・0件テストランのすり抜け

- **内容**: `specs/review-framework/spec.md` L41 の「有効結果」基準では直近ランが 0 バイト・構文破損・0 件のみのときに過去ランが選ばれてしまい、`design.md` L43 とも矛盾する。
- **重要度**: Critical
- **対応方針**: 採用
- **理由**: 壊れた最新テスト実行を無視して Gate 3 が誤通過する重大バグを防ぐため（Cycle 2 向けに `specs/review-framework/spec.md` を修正する）。
- **対応コミット**: Cycle 2 改訂にて対応予定

### 指摘3: `.trx` 解析の異常系・境界条件（`error` 属性・全件スキップ・`outcome` 各種・複数 `.trx`/名前空間）の仕様漏れ

- **内容**: `<Counters>` 単数形 `error`、全件スキップ（`executed == 0`）、`outcome` の `Completed`/`Passed` 以外（`Aborted`/`Error`/`Timeout`/`Inconclusive`/`NotExecuted`）、`xmlns`/UTF-8 BOM/`total` 欠落フォールバック・同一ラン内複数 `.trx` 検査を仕様へ明記すること。
- **重要度**: Major
- **対応方針**: 採用
- **理由**: TRX 固有属性や全件スキップによる偽陽性通過を封じるため（Cycle 2 向けに `specs/review-framework/spec.md` と `design.md` を修正する）。
- **対応コミット**: Cycle 2 改訂にて対応予定

### 指摘4: Zero-State / Error-State 回復導線と `install.ps1 -Force` 上書き退行防止要件の仕様漏れ

- **内容**: `.NET` テスト再実行コマンドの回復案内、`apply-verify` / `UAT承認` 書式ミス時の修正案内、`VerifyGateTests.fs` による上書き退行検知・復旧要件を `specs/review-framework/spec.md` へ明記すること。
- **重要度**: Major
- **対応方針**: 採用
- **理由**: 初心者ユーザーの復旧導線と将来の再同期時の退行防止を SSoT に固定するため（Cycle 2 向けに `specs/review-framework/spec.md` を修正する）。
- **対応コミット**: Cycle 2 改訂にて対応予定

### 指摘5: `container-deployment-scripts` の境界外ポート入力仕様と `0.0.0.0` 全公開の Why・セキュリティ注意の欠落

- **内容**: 範囲外ポート（`0`, 負数, `65536` 以上）入力時の契約（`Resolve-WebPort` の既定 `5620` フォールバック維持と `New-RunArguments` 直接呼び出し時の `[ValidateRange(1, 65535)]` 拒否）、`0.0.0.0` 明示バインドの Why、`deploy.sh` との非対称性理由、LAN 全公開の注意喚起を明記すること。
- **重要度**: Major
- **対応方針**: 採用
- **理由**: 不正ポート入力の早期拒否と無認証 LAN 公開の運用事故防止のため（Cycle 2 向けに `specs/container-deployment-scripts/spec.md`・`design.md`・`test_plan.md`・`tasks.md` を修正する）。
- **対応コミット**: Cycle 2 改訂にて対応予定

### 指摘6: `AGENTS.md` 24,000B 超過時の停止/回復主体および 4 エージェント代表パス案内の明確化

- **内容**: `AGENTS.md` 超過時は `install.ps1` の警告に加え自動検証テスト（`VerifyGateTests.fs`）で不合格阻止する責務境界と、`config.yaml` の `.agents/skills/...` 代表パスと他 3 エージェントとの読み替えを明記すること。
- **重要度**: Minor
- **対応方針**: 採用
- **理由**: 停止主体とマルチエージェント利用時の迷いをなくすため（Cycle 2 向けに `specs/review-framework/spec.md` と `design.md` へ反映する）。
- **対応コミット**: Cycle 2 改訂にて対応予定

---

## 4. 判定

- **LGTM**: false
- **条件付きLGTM**: なし（Critical 2 件・Major 3 件解消後に再レビュー）
- **保留指摘（申し送り）**: なし
- **解消済み保留タグ**: なし
- **次のアクション**: 対応後再レビュー

---

# レビュー記録: update-openspec-kit-token-efficiency / propose / Cycle 1 (se-reviewer)

- **日時**: 2026-12-06
- **フェーズ**: propose
- **タスク**: なし（Propose Cycle 1）
- **レビュアー**: se (se-reviewer)
- **使用プロトコル**: openspec/templates/checklist_propose.md (§2, §3, §5)
- **対象成果物**: `proposal.md`, `specs/**/spec.md`, `design.md`, `test_plan.md`, `tasks.md`

---

## 1. 挑戦的設問への回答（担当セクションのみ）

### 設問1（§2-1）: 外部依存ハング・切断時の連鎖崩壊検証

- **確認内容・回答**:
  1. ネストした `TestRun_*`（`Unit`/`Integration`/`E2E`）や 2 テストプロジェクト分割出力、同一秒 `Mtime` 衝突時のタイブレーク未定義により、片側の 0 バイト・失敗 TRX が検証対象から脱落する偽陽性 PASS リスクを特定。
  2. `verify-gate.sh`（`inspect_test_xml`）の `!has_test_tag` 先行評価による途中切断非空ファイルの `STATUS=SKIP` 素通り・`O(N^2)` `substr` 遅延・`outcome` 異常/`executed="0"` 素通りを特定。
  3. `Invoke-GitUtf8` の無期限 `WaitForExit()` によるハングリスクと `verify-gate.sh` のファイル単位サブシェル `stat` 起動コストを特定。
- **確認根拠**: `design.md` L35-49、`TagBasedVideoManager.slnx` L6-9、`test/TagBasedVideoManager.Tests/run_tests_with_coverage.ps1` L43-64、`AIUtils/openspec-kit/scripts/verify-gate.sh` L730-876, L1061、`AIUtils/openspec-kit/scripts/verify-gate.ps1` L109

### 設問2（§2-2）: 可観測性（調査可能性）の検証

- **確認内容・回答**:
  `latestRunDir` の選定根拠ファイル/`Mtime`/スキップ数、TRX の `outcome`・`Counters` 内訳・失敗テスト名要約、および `global.json`（MTP）環境で実際に動作する再実行コマンド案内の欠落を特定。
- **確認根拠**: `design.md` L47、`global.json` L1-5、`test/TagBasedVideoManager.Renamer.Tests/run_tests_with_coverage.ps1` L18, L27

### 設問3（§3-1）: 100%パスしても抜けるバグ（最大の死角トップ2）

- **確認内容・回答**:
  死角 1: 複層 `TestRun_*` の片側失敗・同一秒 `Mtime` 衝突・`outcome` 異常/`executed=0` および §4.1 デシジョンテーブルの C2 列漏れ（`.trx` `<TestRun>` 欠落、`*.xml` 0B/破損/0件/失敗）。死角 2: 開始タグ前途中切断非空ファイルに対する `verify-gate.sh` の `STATUS=SKIP` バグ、実 `.NET MTP` 準拠 TRX 未検証、`tasks.md` 2.1 の `verify-gate.sh` 任意化によるパリティ検証抜け。
- **確認根拠**: `test_plan.md` L48-100, L111、`tasks.md` L11

### 設問4（§3-2）: モックの嘘（偽の安心感）の検証

- **確認内容・回答**:
  最小手書き TRX フィクスチャのみでは実 `dotnet` TRX（`xmlns`, UTF-8 BOM, 大容量 `<StdOut>`）と乖離する点、および `-SkipGitCheck` 多用により `git ls-files` / `git status` 本番挙動が抜ける点、`IT-02` / `IT-04` の `tasks.md` 1.1 欠落を指摘。
- **確認根拠**: `test_plan.md` L19-21, L50-55, L110-112, L132-134、`tasks.md` L5

### 設問5（§5-1）: 最も詰まるリスクが高いタスクの特定

- **確認内容・回答**:
  Task 4.1 の MTP 出力コマンド不在・2 プロジェクト出力衝突・`apply-verify` / UAT 前のライブ `E2E-01` 依存逆転、および Task 3.2 の無指定 `git stash pop` 競合リスクを特定。
- **確認根拠**: `tasks.md` L18, L23-25、`test_plan.md` L132、`global.json` L1-5、両 `run_tests_with_coverage.ps1`

### 設問6（§5-2）: 完了基準の検証可能性

- **確認内容・回答**:
  Task 4.1 のスクリプト/テストコードに対する C0/C1/C2 計測範囲の曖昧さ、Task 2.1/2.2 の `bash` 必須性と `PSScriptAnalyzer` 基準、Task 1.1/1.2 の先行 Red 対象と `AGENTS.md` 管理区間外旧記述（`4 ロール総括レビュー`）残存を指摘。
- **確認根拠**: `tasks.md` L5-6, L11-12, L23、`test_plan.md` L13-18、`AGENTS.md` L51、`DeployScriptTests.fs` L1209-1215

---

## 2. Adversarial QA（破壊テスト実行結果）※Apply実装レビュー時のみ

対象外（Propose フェーズの設計・計画レビューのため）

---

## 3. 指摘事項

### 指摘1: ネストした `TestRun_*` / 2テストプロジェクト分割と同一秒 `Mtime` 衝突における `latestRunDir` の偽陽性 PASS リスク

- **内容**: 直接の親ディレクトリ基準では `TestRun_*/Unit`, `Integration`, `E2E` や 2 プロジェクト分割出力で同一ラン内の失敗・破損を見逃す。また同一秒 `Mtime` 衝突時のタイブレーク規則が未定義。
- **重要度**: Major
- **対応方針**: 採用
- **理由**: ランルート単位（`TestRun_<ts>`）集計＋複数プロジェクト解決＋決定的タイブレーク（`Mtime` 降順 → ランルート辞書順降順）を `design.md` と `specs/` に定義し解消する。
- **対応コミット**: Cycle 2 改訂にて対応予定

### 指摘2: `.trx` 異常終了・`executed="0"` 素通り、および `verify-gate.sh`（`awk`）の途中切断ファイル `STATUS=SKIP` 誤認・性能劣化・診断情報不足リスク

- **内容**: `executed == 0` や `outcome` 非正常値（`Aborted`/`Error`/`Timeout`/`Inconclusive`/`NotExecuted`）の通過リスク、`verify-gate.sh` の `!has_test_tag` 先行判定による途中切断破損の `STATUS=SKIP` 誤認・`O(N^2)` ループ、`latestRunDir` 選定根拠・TRX 内訳・MTP 準拠回復コマンドの不足。
- **重要度**: Major
- **対応方針**: 採用
- **理由**: すべて安全側 FAIL 化、`awk` の `broken` 優先＋インデックス加算 `O(N)` 走査、診断ログ拡充、タイムアウト保護を `design.md` へ反映し解消する。
- **対応コミット**: Cycle 2 改訂にて対応予定

### 指摘3: `tasks.md` 4.1 の MTP 出力コマンド不整合・C0/C1 計測対象曖昧さ・`E2E-01` 依存関係逆転

- **内容**: MTP 環境での 2 プロジェクト TRX/Cobertura 出力コマンド明記、スクリプト/テスト側の C0/C1/C2 代替検証範囲明記、`E2E-01`（隔離テスト）とライブ Gate 3（Archive 時）の分離が必要。
- **重要度**: Major
- **対応方針**: 採用
- **理由**: Task 4.1 の手戻り・ブロックを完全に防ぐため `proposal.md`・`design.md`・`tasks.md`・`test_plan.md` を修正する。
- **対応コミット**: Cycle 2 改訂にて対応予定

### 指摘4: `test_plan.md` の C2 デシジョンテーブル欠落、`verify-gate.sh` 任意化による死角、及び `tasks.md` 1.1 の `IT-02` / `IT-04` 漏れ

- **内容**: §4.1 デシジョンテーブルの欠落組み合わせ補完、ネスト構造・同一秒衝突・`outcome`/`executed=0`・途中切断・実 MTP 準拠 TRX・実 `git` E2E ケース追加、`bash` 検証必須化（`wsl.exe` / `bash`）、`tasks.md` 1.1 への `IT-02` / `IT-04` 明記が必要。
- **重要度**: Major
- **対応方針**: 採用
- **理由**: C2 100% と PS1/SH パリティ・全シナリオ網羅を確実にするため `test_plan.md` と `tasks.md` を更新する。
- **対応コミット**: Cycle 2 改訂にて対応予定

### 指摘5: `tasks.md` 3.2 `git stash pop` の状態汚染リスク、`AGENTS.md` 管理区間外記述不整合、及び `Invoke-GitUtf8` タイムアウト未設定

- **内容**: スタッシュ特定復元（または差分適用）、`AGENTS.md` L51 管理区間外の旧記述（`4 ロール総括レビュー`）同期、`Invoke-GitUtf8` のタイムアウト（30 秒）設定を追加すること。
- **重要度**: Minor
- **対応方針**: 採用
- **理由**: 実装安全性を高めるため `design.md` と `tasks.md` へ反映する。
- **対応コミット**: Cycle 2 改訂にて対応予定

---

## 4. 判定

- **LGTM**: false
- **条件付きLGTM**: なし（Major 指摘 4 件解消後に再レビュー）
- **保留指摘（申し送り）**: なし
- **解消済み保留タグ**: なし
- **次のアクション**: 対応後再レビュー

---

# レビュー記録: update-openspec-kit-token-efficiency / propose / Cycle 2 (user-reviewer)

- **日時**: 2026-12-06
- **フェーズ**: propose
- **タスク**: なし（Propose Cycle 2 再レビュー）
- **レビュアー**: user (user-reviewer)
- **使用プロトコル**: openspec/templates/checklist_propose.md (§1, §4)
- **対象成果物**: `proposal.md`, `specs/review-framework/spec.md`, `specs/container-deployment-scripts/spec.md`, `reviews.md`

---

## 1. 挑戦的設問への回答（担当セクションのみ）

### 設問1（§1-1）: 仕様書のブラインド比較レビュー — Cycle 1 指摘（異常系・境界条件）の解消検証

- **確認内容・回答**:
  Cycle 1 の全 6 件（Critical 2 / Major 3 / Minor 1）が改訂後の `proposal.md`・`specs/review-framework/spec.md`・`specs/container-deployment-scripts/spec.md` に漏れなく反映され、関連成果物（`design.md`・`test_plan.md`・`tasks.md`）および実リポジトリ構造と整合していることを確認した。
  1. [Critical 1 解消] `-EvidenceDir` 未指定時の複数 `TestResults/` 自動収集、`TestRun_<ts>` ラン単位集約（`Unit`/`Integration`/`E2E` 同一ラン扱い）、鮮度内全ルート検証が明確化された。
  2. [Critical 2 解消] 非テスト XML を除く全テスト結果候補（0B・破損・途中切断・0件含む）から `Mtime` 降順・同一秒時辞書順降順で選定する仕様へ統一され、破損ランの過去フォールバック矛盾が解消された。
  3. [Major 3 解消] `.trx` の単数形 `error`、`executed > 0`（全件スキップ拒否）、`<ResultSummary outcome>` の `Completed`/`Passed` 以外 FAIL、UTF-8 BOM / `xmlns` / `total` 欠落時フォールバック・複数 `.trx` 検証が網羅された。
  4. [Major 4 解消] Zero-State / Error-State の MTP 回復コマンド案内、`apply-verify`/`UAT承認` 書式案内、および `VerifyGateTests.fs` による上書き退行自動検知・復旧 Scenario が追加された。
  5. [Major 5 解消] `Resolve-WebPort` 既定 `5620` フォールバック契約維持＋`New-RunArguments` `[ValidateRange(1, 65535)]` 早期拒否、`0.0.0.0` 明示理由、`deploy.sh` 非対称性理由、LAN 無認証露出注意が追記された。
  6. [Minor 6 解消] `AGENTS.md` `24,000 B` 以上時の `install.ps1` 警告＋自動検証テスト不合格阻止境界、および `config.yaml` `.agents/skills/...` 代表パスと他 3 エージェント読み替えが明記された。
- **確認根拠**: `proposal.md` L12-63、`specs/review-framework/spec.md` L35-103、`specs/container-deployment-scripts/spec.md` L5-27、`design.md` L35-99、`test_plan.md` L25-149、`tasks.md` L5-25

### 設問2（§1-2）: 都合の良い前提（暗黙の仮定）の再検証とメイン仕様 SSoT 整合確認

- **確認内容・回答**: Cycle 1 で告発した 6 つの暗黙の仮定がすべて解消され、メイン仕様 `openspec/specs/review-framework/spec.md` との SSoT 整合も確保されていることを確認した。
- **確認根拠**: `openspec/specs/review-framework/spec.md` L33-125、`specs/review-framework/spec.md` L5-133

### 設問3（§4）: UIモック（`mockup.html`）の初心者ペルソナ検証

- **確認内容・回答**: 対象外（UI/UX・`src/` プロダクションコード変更なしのため）。
- **確認根拠**: `proposal.md` L7, L43、`design.md` L20

---

## 2. Adversarial QA（破壊テスト実行結果）※Apply実装レビュー時のみ

対象外（Propose フェーズの仕様レビューのため）

---

## 3. 指摘事項

なし（理由: Cycle 1 の全 6 件がすべて解消され、メイン仕様 SSoT および関連計画成果物との矛盾がないことを確認したため）

---

## 4. 判定

- **LGTM**: true
- **条件付きLGTM**: なし
- **保留指摘（申し送り）**: なし
- **解消済み保留タグ**: なし
- **次のアクション**: 次フェーズへ

---

# レビュー記録: update-openspec-kit-token-efficiency / propose / Cycle 2 (se-reviewer)

- **日時**: 2026-12-06
- **フェーズ**: propose
- **タスク**: なし（Propose Cycle 2 再レビュー）
- **レビュアー**: se (se-reviewer)
- **使用プロトコル**: openspec/templates/checklist_propose.md (§2, §3, §5)
- **対象成果物**: `proposal.md`, `specs/**/spec.md`, `design.md`, `test_plan.md`, `tasks.md`, `reviews.md`

---

## 1. 挑戦的設問への回答（担当セクションのみ）

### 設問1（§2-1）: 設計書（`design.md`）の故障シミュレーション — 外部依存ハング・切断時の連鎖崩壊検証

- **確認内容・回答**:
  Cycle 1 の Major 1・2・Minor 5 がすべて解消されたことを確認した（2 プロジェクト `TestResults/` 自動解決、`TestRun_<ts>` ラン単位集約、破損候補含む決定的選定・同一秒タイブレーク、`executed <= 0`・`outcome` ホワイトリスト、`verify-gate.sh` の `if (broken)` 先行判定・線形 `O(N)` 走査、`Invoke-GitUtf8` 30 秒タイムアウト＋強制終了、`git stash list` 特定ピンポイント復元）。
- **確認根拠**: `design.md` L35-72, L110、`specs/review-framework/spec.md` L40-45

### 設問2（§2-2）: 設計書（`design.md`）の可観測性（調査可能性）の検証

- **確認内容・回答**:
  対象ルート一覧、選定 `latestRunRoot`・トリガーファイル・`Mtime`、スキップ件数、TRX `outcome`/`Counters` 全内訳、失敗テスト名最大 5 件、MTP 回復コマンドが設計されており、障害時 1 分で原因特定・回復可能な可観測性を満たす。
- **確認根拠**: `design.md` L67, L69-72、`specs/review-framework/spec.md` L41, L47-50

### 設問3（§3-1）: テスト計画書（`test_plan.md`）の死角告発

- **確認内容・回答**:
  §4.1（`DT-01`〜`DT-10`）・§4.2（`DT-11`〜`DT-14`）による C2 100% 網羅、`UT-TRX-01`〜`11` / `UT-FRESH-01`〜`08`、`tasks.md` 2.1 の `wsl.exe`/`bash` 必須化により Cycle 1 の主要死角は解消された。残る軽微な留意点（XML 宣言直後切断の `root_count != 1` 判定、DevContainer 環境での外部パス非依存設計）は実装時に配慮する。
- **確認根拠**: `test_plan.md` L18-21, L53-149、`tasks.md` L5, L11

### 設問4（§3-2）: テスト計画書（`test_plan.md`）のモックの嘘（偽の安心感）の検証

- **確認内容・回答**:
  実 `pwsh`・実 `wsl.exe`/`bash`・実 `git`（`-SkipGitCheck` なし `E2E-01`）・実 MTP 準拠 `.trx` の利用が明記され、`tasks.md` 1.1 に `IT-02`/`IT-04` が補完された。`IT-02` の YAML 破損テストは一時ディレクトリ上で実施する配慮を実装時に守る。
- **確認根拠**: `test_plan.md` L19-21, L53, L125-127, L147、`tasks.md` L5

### 設問5（§5-1）: タスクリスト（`tasks.md`）の手戻りリスク検証

- **確認内容・回答**:
  Task 4.1 の MTP 具体コマンド・依存分離、Task 3.2 のスタッシュ特定復元、Task 1.1 の確実 Red 対象分離が解消済み。Task 2.1 の WSL `bash` パス変換は既存 `DeployScriptTests.fs` パターンを踏襲すれば手戻りなく実装可能。
- **確認根拠**: `tasks.md` L5-25、`design.md` L91-99、`DeployScriptTests.fs` L212-241, L698-700, L756, L1209-1215

### 設問6（§5-2）: タスクリスト（`tasks.md`）の完了基準の検証可能性

- **確認内容・回答**:
  Group 1〜4 のすべてで完了基準（`AGENTS.md` L51 同期、`bash -n`/`PSScriptAnalyzer` 基準、`[ValidateRange(1, 65535)]`・`README.md` 追記、MTP 2 プロジェクト実行とスクリプト側 C0/C1/C2 代替基準、隔離 `E2E-01` と Archive 時ライブ Gate 3 の分離）が明確で検証可能。
- **確認根拠**: `tasks.md` L5-25、`design.md` L91-99、`AGENTS.md` L51

---

## 2. Adversarial QA（破壊テスト実行結果）※Apply実装レビュー時のみ

対象外（Propose フェーズの設計・計画再レビューのため）

---

## 3. 指摘事項

### 指摘1: `verify-gate.sh`（`awk`）のルート要素 0 個 XML 破損検知と `VerifyGateTests.fs`（`IT-02`/`IT-04`）の環境隔離配慮

- **内容**: `verify-gate.sh` の `awk` パーサで `<?xml version="1.0"?>` のみ（ルート要素 0 個）等の途中切断を `broken = 1` として PS1 と挙動統一すること、および `VerifyGateTests.fs` の `IT-02`（YAML 破損）は一時ディレクトリ実行、`IT-04` は DevContainer 等の外部パス不在環境で破綻しない構成とすること。
- **重要度**: Minor
- **対応方針**: 採用
- **理由**: 計画全体の設計変更は不要であり、Group 1 (Task 1.1) および Group 2 (Task 2.1 / 2.2) 実装時に反映することで PS1/SH パリティとテスト可搬性を確実に担保できるため。
- **対応コミット**: Group 1 (Task 1.1) および Group 2 (Task 2.1 / 2.2) 実装時に反映予定

### 指摘2: [HOLD-01] 複数 `TestResults/` 鮮度除外ルートの警告出力および `verify-gate.sh` 側 `git` タイムアウトの環境依存制約

- **内容**: 複数 `TestResults/` 検出時に鮮度外で除外されたルートを `[WARN]` ログで可視化する点、および `verify-gate.sh` 側 `git` 呼び出しでの GNU `timeout` コマンド不在環境との互換性制約を運用注意へ申し送ること。
- **重要度**: Minor
- **対応方針**: 保留
- **理由**: `[HOLD-01]` 古い `test/TestResults/` 誤 FAIL 回避および Bash ポータビリティとの設計上のトレードオフであり、Propose を差し戻す重大欠陥ではないため、実装時の配慮または Archive 時 `handover.md` へ引き継ぐ。
- **対応コミット**: Archive 時に `handover.md` へ転記（`[HOLD-01]`）

---

## 4. 判定

- **LGTM**: true
- **条件付きLGTM**: なし
- **保留指摘（申し送り）**: [HOLD-01]
- **解消済み保留タグ**: なし
- **次のアクション**: Gate 1 検証・ユーザー合意後に Apply フェーズへ
