# テスト計画・テストケース定義書 (Test Plan): update-openspec-kit-token-efficiency

- **変更名**: `update-openspec-kit-token-efficiency`
- **適用規模レベル**: `L2`
- **変更種別**: `chore`（`openspec-kit` 最新化・Gate 3 拡張・デプロイポート公開変更同梱）

---

## 1. カバレッジ目標と完了基準

| 指標                          | 定義                                                                  | 目標値（全体 / 新規・変更差分） | 適用対象・備考                                                  |
| :---------------------------- | :-------------------------------------------------------------------- | :------------------------------ | :-------------------------------------------------------------- |
| **C0 (命令網羅 / Line)**      | 実行可能な全ステートメントの網羅率                                    | **80%以上** / **90%以上**       | 既存 .NET (`src/`) の Cobertura 回帰確認（変更なし）            |
| **C1 (分岐網羅 / Branch)**    | `if/else`, `switch/match`, ガード節, 例外経路の真偽両方の網羅率       | **80%以上** / **85%以上**       | 既存 .NET (`src/`) 確認 ＋ スクリプト全分岐を境界値/C2 で網羅   |
| **C2 (条件網羅 / Condition)** | 複合条件式（`A && B \|\| C`）の各基本条件の真偽組み合わせ網羅         | **100%**（対象ロジック）        | 下記「4. デシジョンテーブル」`DT-01`〜`DT-14` の全組み合わせ    |
| **Scenario 網羅率**           | `specs/**/spec.md` の全 `#### Scenario:` に対する結合/E2Eテスト対応率 | **100%**                        | 下記「2. トレーサビリティマトリクス」で全 Scenario を 100% 対応 |

- **カバレッジ除外対象とスクリプト網羅性の代替検証基準**: Markdown/YAML 定義・上流同期スキル資産、および `coverlet.MTP` の計装対象外である PowerShell/Bash スクリプト（`verify-gate.ps1`, `verify-gate.sh`, `scripts/common.ps1`）と F# テストコード（`VerifyGateTests.fs`）。スクリプト側の C0/C1/C2 網羅性は、下記単体境界値・C2 デシジョンテーブル（`DT-01`〜`DT-14`）・PS1/SH 必須パリティ（`wsl.exe` / `bash` 実実行）の 100% Pass によって担保する。
- **モック境界方針**:
  - **モック化する外部境界**: テスト用一時ディレクトリ上の隔離 Git リポジトリ（`git init` / `git commit` 実実行）、ダミーおよび実 `.NET MTP` 準拠（`xmlns`・UTF-8 BOM・大容量 `<StdOut>` 付き）の `.trx`/`.xml` ファイル、`LastWriteTimeUtc` 設定。
  - **実物を使用する範囲**: `pwsh ./openspec/scripts/verify-gate.ps1`、`wsl.exe` / `bash` 経由の `./openspec/scripts/verify-gate.sh`、`scripts/common.ps1`（`New-RunArguments` / `Resolve-WebPort`）、`openspec` CLI、`git` CLI、および MTP `dotnet test` を実物実行し、対象ロジックのモック化やトートロジーアサーションを行わない。

---

## 2. シナリオ・トレーサビリティマトリクス

| Spec Capability / Requirement                                                    | Scenario 名                                                    | Unit                                   | Integration            | E2E            | 対応テストケースID                                               |
| :------------------------------------------------------------------------------- | :------------------------------------------------------------- | :------------------------------------- | :--------------------- | :------------- | :--------------------------------------------------------------- |
| `review-framework` / 成果物別挑戦的レビュープロトコル                            | 仕様書のブラインド比較 / UIモック / 担当限定・NG差分再レビュー | `UT-KIT-01`, `UT-KIT-02`               | `IT-01`                | `E2E-01`       | `UT-KIT-01`, `UT-KIT-02`, `IT-01`, `E2E-01`                      |
| `review-framework` / レビュープロトコルの機械的フェーズゲート検証                | 正常通過 / レビュー指摘未解決時のゲート停止                    | `UT-GATE-01`〜`UT-GATE-04`             | `ST-01`〜`ST-04`       | `E2E-03`       | `UT-GATE-01`〜`04`, `ST-01`〜`04`, `E2E-03`                      |
| `review-framework` / レビュープロトコルの機械的フェーズゲート検証                | Gate 3 テストエビデンス（XML / .trx）構文・合否・最新ラン鮮度  | `UT-TRX-01`〜`11`, `UT-FRESH-01`〜`08` | `DT-01`〜`14`, `IT-03` | `E2E-01`〜`03` | `UT-TRX-*`, `UT-FRESH-*`, `DT-01`〜`14`, `IT-03`, `E2E-01`〜`03` |
| `review-framework` / レビュープロトコルの機械的フェーズゲート検証                | Gate 3 Zero-State 不在・有効結果 0 件時の回復導線              | `UT-TRX-05`, `UT-TRX-08`               | `IT-03`                | `E2E-02`       | `UT-TRX-05`, `UT-TRX-08`, `IT-03`, `E2E-02`                      |
| `review-framework` / レビュープロトコルの機械的フェーズゲート検証                | Gate 3 保留指摘タグの転記漏れ検出                              | `UT-GATE-04`                           | `ST-03`                | `E2E-03`       | `UT-GATE-04`, `ST-03`, `E2E-03`                                  |
| `review-framework` / 既存エージェント向け SDD スキル配布・旧ワークフロー撤去等   | 4 エージェント展開・廃止削除 / opsx 共存                       | `UT-KIT-01`                            | `IT-01`                | `E2E-01`       | `UT-KIT-01`, `IT-01`                                             |
| `review-framework` / 既存エージェント向け SDD スキル配布・旧ワークフロー撤去等   | `run_workflow` 並列レビュースクリプトのガード・`roles`・境界   | `UT-KIT-02`                            | `IT-02`                | -              | `UT-KIT-02`, `IT-02`                                             |
| `review-framework` / 既存エージェント向け SDD スキル配布・旧ワークフロー撤去等   | 外部前提不在または手動設定ミス時の検知と安全停止               | `UT-KIT-04`                            | `IT-02`, `IT-04`       | `E2E-02`       | `UT-KIT-04`, `IT-02`, `IT-04`, `E2E-02`                          |
| `review-framework` / 既存エージェント向け SDD スキル配布・旧ワークフロー撤去等   | 上流再同期時の Gate 3 ローカル拡張上書き退行の自動検知と復旧   | `UT-TRX-01`, `UT-FRESH-06`             | `IT-03`                | `E2E-01`       | `UT-TRX-01`, `UT-FRESH-06`, `IT-03`, `E2E-01`                    |
| `review-framework` / ルールファイル（AGENTS.md）のサイズ上限遵守と固有ルール保全 | `AGENTS.md` 24,000B 未満・固有保全 / 超過・破損ハンドリング    | `UT-KIT-03`                            | `IT-04`                | -              | `UT-KIT-03`, `IT-04`                                             |
| `review-framework` / ルールファイル（AGENTS.md）のサイズ上限遵守と固有ルール保全 | `openspec/config.yaml` の固有設定保持と skills 参照切替        | `UT-KIT-04`                            | `IT-02`                | -              | `UT-KIT-04`, `IT-02`                                             |
| `review-framework` / Apply完了時VerifyとUATを経たフェーズ責務分離                | ハイブリッド Verify / UAT 差し戻しと Archive LLM ゼロ化        | `UT-GATE-03`                           | `IT-01`, `ST-01`〜`04` | `E2E-01`       | `UT-GATE-03`, `IT-01`, `ST-01`〜`04`, `E2E-01`                   |
| `review-framework` / 計画・記録成果物と規約のトークン効率化                      | テンプレート軽量化・三重規約スリム化                           | `UT-KIT-03`, `UT-KIT-04`               | `IT-01`                | -              | `UT-KIT-03`, `UT-KIT-04`, `IT-01`                                |
| `container-deployment-scripts` / 明示的全インターフェースポート公開              | 有効ポート `0.0.0.0:<Port>:5620` / 複数マウント結合            | `UT-PORT-01`                           | `IT-13`                | -              | `UT-PORT-01`, `IT-13`                                            |
| `container-deployment-scripts` / 明示的全インターフェースポート公開              | 境界外ポート入力時のフォールバック契約と早期拒否 / 運用注意    | `UT-PORT-02`, `UT-PORT-03`             | `IT-13`                | -              | `UT-PORT-02`, `UT-PORT-03`, `IT-13`                              |

---

## 3. 単体テスト：同値分割・境界値テストケース定義

### 3.1 同値クラス・境界値一覧

| ケースID      | 対象関数 / スクリプト                                  | 検証観点（区分）                                                    | 入力値・前提状態                                                                                                                                                                               | 期待される出力・状態変化                                                                                    |
| :------------ | :----------------------------------------------------- | :------------------------------------------------------------------ | :--------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | :---------------------------------------------------------------------------------------------------------- |
| `UT-TRX-01`   | `verify-gate.{ps1,sh}` (`-Gate archive`)               | TRX 正常系（実 MTP 準拠）                                           | UTF-8 BOM + `xmlns` + `<Output><StdOut>`（複数 KB）+ `<Counters total="10" executed="10" passed="10" failed="0" error="0" timeout="0" aborted="0" inconclusive="0" />` + `outcome="Completed"` | `PASSED`（終了コード `0`）、`verify-gate.sh` も遅延なく完了                                                 |
| `UT-TRX-02`   | `verify-gate.{ps1,sh}`                                 | TRX 失敗属性（`failed`/`error`/`timeout`/`aborted`/`inconclusive`） | `<Counters>` で `failed="1"`, `error="1"`, `timeout="1"`, `aborted="1"`, `inconclusive="1"` の各パターン＋`<UnitTestResult outcome="Failed" testName="T1" />`                                  | `FAIL`（該当属性・内訳・失敗テスト名 `T1` 出力、終了コード `1`）                                            |
| `UT-TRX-03`   | `verify-gate.{ps1,sh}`                                 | TRX `outcome` 非正常値群                                            | `failed="0"` だが `<ResultSummary outcome="Failed">` / `"Aborted"` / `"Error"` / `"Timeout"` / `"Inconclusive"` / `"NotExecuted"`                                                              | `FAIL`（`outcome=<値>` 出力、終了コード `1`）                                                               |
| `UT-TRX-04`   | `verify-gate.{ps1,sh}`                                 | TRX 総数 0 件 & 全件スキップ                                        | ① `<Counters total="0" executed="0" />`、② `<Counters total="10" executed="0" notExecuted="10" failed="0" />`                                                                                  | いずれも `FAIL`（実行テスト 0 件 / 全件スキップ検知、終了コード `1`）                                       |
| `UT-TRX-05`   | `verify-gate.{ps1,sh}`                                 | TRX 0 バイト境界                                                    | 0 バイトの `TestRun_*.trx`                                                                                                                                                                     | `FAIL`（0 バイトエラー＋MTP 回復コマンド出力、終了コード `1`）                                              |
| `UT-TRX-06`   | `verify-gate.{ps1,sh}`                                 | TRX 構文破損・途中切断・要素欠落                                    | ① 閉じタグ欠損 TRX、② `<?xml version="1.0"?><Te`（開始タグ前途中切断）、③ `<TestRun>` のみで `<Counters>` なし                                                                                 | PS1・SH 双方とも `FAIL`（`STATUS=SKIP` 素通り禁止、終了コード `1`）                                         |
| `UT-TRX-07`   | `verify-gate.{ps1,sh}`                                 | JUnit/Pester XML 後方互換 & 異常                                    | ① 正常 `<testsuites><testsuite tests="3" failures="0" errors="0" /></testsuites>`、② `tests="0"`、③ `failures="1"`、④ 0B / 途中切断 XML                                                        | ① `PASSED`、②〜④ `FAIL`（PS1/SH 一致）                                                                      |
| `UT-TRX-08`   | `verify-gate.{ps1,sh}`                                 | 非テスト XML 除外（`<coverage>`）                                   | ① 正常 `.trx` と `<coverage>` XML 共存、② `<coverage>` XML のみ（有効結果 0 件）                                                                                                               | ① `PASSED`（除外件数表示）、② Zero-State `FAIL`＋MTP 回復コマンド案内                                       |
| `UT-TRX-09`   | `verify-gate.{ps1,sh}`                                 | TRX `total` 欠落時 `executed` フォールバック                        | `<Counters executed="5" passed="5" failed="0" />`（`total` 属性なし）                                                                                                                          | `PASSED`（`executed=5` を総数として正常判定）                                                               |
| `UT-TRX-10`   | `verify-gate.{ps1,sh}`                                 | 同一ラン内複数 `.trx` 集計                                          | 同一 `TestRun_*` 内に `Web.trx`（Pass）と `Renamer.trx`（Fail）を配置                                                                                                                          | `FAIL`（失敗ファイルとテスト名を特定して停止）                                                              |
| `UT-TRX-11`   | `verify-gate.ps1` (`Invoke-GitUtf8`)                   | 外部プロセス異常・タイムアウト保護                                  | `Invoke-GitUtf8` 実装にタイムアウト引数（`WaitForExit(30000)`＋`Kill`）が存在                                                                                                                  | ハング時永久停止せず終了・診断できる構造を確認                                                              |
| `UT-FRESH-01` | `verify-gate.{ps1,sh}`                                 | `TestRun_*` 多世代蓄積（正常系）                                    | 旧 `TestRun_old/`（過去・`failed=1`）＋新 `TestRun_new/`（`>= maxCode`・`failed=0`）                                                                                                           | 最新ラン選定により `PASSED`（スキップ過去ラン数をログ出力）                                                 |
| `UT-FRESH-02` | `verify-gate.{ps1,sh}`                                 | 鮮度切れ境界（`maxCode - 2s`）                                      | 最新 `TestRun_new/*.trx` の `mtime = maxCodeMtime - 2s`                                                                                                                                        | `FAIL`（`latestRunRoot`・比較時刻・最新コード・MTP 回復案内を出力）                                         |
| `UT-FRESH-03` | `verify-gate.{ps1,sh}`                                 | 1 秒丸め許容境界（`maxCode - 1s`）                                  | 最新 `TestRun_new/*.trx` の `mtime = maxCodeMtime - 1s`                                                                                                                                        | `PASSED`（1 秒丸め誤差許容仕様に準拠）                                                                      |
| `UT-FRESH-04` | `verify-gate.{ps1,sh}`                                 | 破損最新ランのフォールバック拒否                                    | 旧 `TestRun_old/`（正常・鮮度内）＋新 `TestRun_new/`（0 バイト破損のみ）                                                                                                                       | 過去ランへフォールバックせず `FAIL`                                                                         |
| `UT-FRESH-05` | `verify-gate.{ps1,sh}`                                 | フラット配置後方互換（ルート直下）                                  | サブディレクトリなしのルート直下 `*.xml` / `*.trx`（古・新混在）                                                                                                                               | 従来どおりルート直下全件対象で鮮度不足なら `FAIL`                                                           |
| `UT-FRESH-06` | `verify-gate.{ps1,sh}`                                 | ネスト `TestRun_<ts>/{Unit,Integration,E2E}` 片側失敗               | `TestRun_new/Unit/Unit.trx`（`failed=1` または 0B）＋1 秒後の `TestRun_new/E2E/E2E.trx`（Pass）                                                                                                | 同一 `TestRun_new` ランとして一括検査され `FAIL`（見逃し 0）                                                |
| `UT-FRESH-07` | `verify-gate.{ps1,sh}`                                 | 2 テストプロジェクト複数 `TestResults/` 解決                        | `test/TagBasedVideoManager.Tests/TestResults/TestRun_new`（Fail）＋`test/TagBasedVideoManager.Renamer.Tests/TestResults/TestRun_new`（Pass）＋旧 `test/TestResults/TestRun_old`（古）          | 両鮮度内ルートを検証して Web 側 Fail を検知し `FAIL`（両方 Pass なら旧 `test/TestResults` 無視で `PASSED`） |
| `UT-FRESH-08` | `verify-gate.{ps1,sh}`                                 | 同一秒 `Mtime` 衝突タイブレーク                                     | 同一 Unix 秒の `TestRun_2026-12-06_04_00_00`（Pass）と `TestRun_2026-12-06_04_00_01`（Fail）                                                                                                   | PS1・SH とも辞書順降順で `04_00_01` を選定し一致して `FAIL`                                                 |
| `UT-GATE-01`  | `verify-gate.{ps1,sh}`                                 | ロール別最新 `LGTM: true` 正常系                                    | `reviews.md` の全ロール最新判定が `LGTM: true`                                                                                                                                                 | `PASSED`                                                                                                    |
| `UT-GATE-02`  | `verify-gate.{ps1,sh}`                                 | 未解消 `LGTM: false` ロール残存                                     | `user` が `true`、`se` が `false` のまま後続記録なし                                                                                                                                           | `FAIL`（未解消ロール名を明示）                                                                              |
| `UT-GATE-03`  | `verify-gate.{ps1,sh}`                                 | `apply-verify` / UAT 承認欠落                                       | 末尾が `apply-verify (se)` でない、または `handover.md` に UAT 承認なし                                                                                                                        | `FAIL`（書式修正案内付き）                                                                                  |
| `UT-GATE-04`  | `verify-gate.{ps1,sh}`                                 | `[HOLD-01]` タグ付け忘れ・転記漏れ                                  | 「対応方針: 保留」にタグなし、または `handover.md` へ未転記                                                                                                                                    | `FAIL`（欠落タグ名と転記案内を明示）                                                                        |
| `UT-KIT-01`   | 6 ロール定義 / 4 エージェント同期物                    | メタデータ契約 & 廃止削除 & 非推奨不在                              | `openspec/agents/*.md`, 4 箇所 `sdd-*`, 廃止 5 ファイル, `.claude/` 不在                                                                                                                       | 契約一致、Gemini 3.8 不在、廃止 5 ファイル削除済み、`.claude/` 不在                                         |
| `UT-KIT-02`   | `run_propose_review.py`                                | CLI 直接実行ガード & `roles` 境界                                   | 通常 `python` 直接起動、および `roles` 正常サブセット / 未知ロール / 不正型                                                                                                                    | 直接起動 `exit 2`、正常サブセット許可、不正入力 `ValueError`                                                |
| `UT-KIT-03`   | `AGENTS.md`                                            | エンコーディング・サイズ・保全境界                                  | UTF-8 BOM なし、実バイト長 `< 24,000`、管理区間外 L51 旧記載なし・SemVer 表                                                                                                                    | BOM なし、`< 24,000 B`、必須固有規約全保持、旧 `4 ロール総括レビュー` 不在                                  |
| `UT-KIT-04`   | `openspec/config.yaml`                                 | スリム化マージ・廃止参照除去                                        | `required_phases: [propose, apply]`, `verify_fallback`, 固有スタック, `checklist_archive.md` 参照有無                                                                                          | 固有設定保持、`verify_fallback` 有、`checklist_archive.md` 不在                                             |
| `UT-PORT-01`  | `scripts/common.ps1` (`New-RunArguments`)              | ポート番号有効境界 (`1,5620,5621,65535`)                            | `-Port` に `1`, `5620`, `5621`, `65535` を指定                                                                                                                                                 | `"-p"` と `"0.0.0.0:<port>:5620"` ペア生成、`PORT=5620` 維持                                                |
| `UT-PORT-02`  | `scripts/common.ps1` (`New-RunArguments`)              | ポート番号範囲外境界 (`0, -1, 65536`)                               | `-Port` に `0`, `-1`, `65536` を直接指定                                                                                                                                                       | `[ValidateRange(1, 65535)]` により例外送出で早期拒否                                                        |
| `UT-PORT-03`  | `scripts/common.ps1` (`Resolve-WebPort`) / `README.md` | フォールバック契約 & LAN 公開注意                                   | `Resolve-WebPort` に `0, -1, 65536, "abc", ""` 指定、`README.md` 運用注意検査                                                                                                                  | 既定 `5620` 返却維持、`README.md` に `0.0.0.0` 公開・LAN 注意記載あり                                       |

---

## 4. 単体テスト：複合条件デシジョンテーブル（C2 / MC/DC 網羅）

### 4.1 テスト結果ファイル種別・構文・合否判定（`verify-gate.{ps1,sh}`）

対象ロジック: 単一ファイル判定（`拡張子` × `0B超&構文正常` × `テスト要素あり` × `総数>0 & executed>0` × `失敗属性0 & outcome正常`）

| ケースID | 拡張子 | 0B超 & 構文正常 |      テスト要素あり      | 総数>0 & executed>0 | 失敗指標0 & outcome正常 | 期待される判定結果・アクション                    |
| :------- | :----- | :-------------: | :----------------------: | :-----------------: | :---------------------: | :------------------------------------------------ |
| `DT-01`  | `.trx` |        T        | T (`TestRun`+`Counters`) |          T          |            T            | 有効テスト結果（Pass）としてラン内へ登録          |
| `DT-02`  | `.trx` |        T        |            T             |          T          |            F            | **FAIL**（失敗属性/`outcome`/失敗テスト名出力）   |
| `DT-03`  | `.trx` |        T        |            T             |          F          |            -            | **FAIL**（総数 0 件または `executed=0` スキップ） |
| `DT-04`  | `.trx` |        T        |            F             |          -          |            -            | **FAIL**（`<TestRun>`/`<Counters>` 欠落破損）     |
| `DT-05`  | `.trx` |        F        |            -             |          -          |            -            | **FAIL**（0 バイト・構文破損・開始タグ前切断）    |
| `DT-06`  | `.xml` |        T        |     F (`<coverage>`)     |          -          |            -            | 非テスト XML としてスキップ（除外件数カウント）   |
| `DT-07`  | `.xml` |        T        |            T             |          T          |            T            | 有効テスト結果（Pass）としてラン内へ登録          |
| `DT-08`  | `.xml` |        T        |            T             |          T          |            F            | **FAIL**（`failures`/`errors`/`failed` 出力）     |
| `DT-09`  | `.xml` |        T        |            T             |          F          |            -            | **FAIL**（実行テスト総数 0 件）                   |
| `DT-10`  | `.xml` |        F        |            -             |          -          |            -            | **FAIL**（0 バイト・途中切断 XML 破損）           |

### 4.2 最新ラン選定・複数ルート鮮度・未コミット判定（`verify-gate.{ps1,sh}` Gate 3）

対象ロジック: ラン単位集計と鮮度・Git 状態（`構成` × `鮮度内最新ラン内全件健全` × `過去ラン古/失敗有無` × `未コミットコード0`）

| ケースID | 配置構成                              | 鮮度内最新ランあり & 全件健全 | 過去ランに古/失敗あり | 未コミットコード 0 | 期待される判定結果                         |
| :------- | :------------------------------------ | :---------------------------: | :-------------------: | :----------------: | :----------------------------------------- |
| `DT-11`  | ネスト `TestRun_<ts>/{Unit,E2E}`      |               T               |           T           |         T          | **PASS**（過去無視・ネスト全件 OK）        |
| `DT-12`  | 複数プロジェクト `test/*/TestResults` |      F（片側 Fail/破損）      |           -           |         T          | **FAIL**（鮮度内ルートの異常を確実に検知） |
| `DT-13`  | 単一/複数ルート（全最新ラン古い）     |         F（鮮度切れ）         |           -           |         T          | **FAIL**（比較時刻・MTP 回復案内を出力）   |
| `DT-14`  | フラット (ルート直下)                 |               T               |           -           |         F          | **FAIL**（未コミットコード残存で拒否）     |

---

## 5. 結合テスト（Integration Test）ケース定義

### 5.1 インターフェース契約・異常系注入（Fault Injection）

| ケースID | 連携対象                               | シナリオ・注入する異常                                      | 期待される振る舞い                                                           |
| :------- | :------------------------------------- | :---------------------------------------------------------- | :--------------------------------------------------------------------------- |
| `IT-01`  | 4 エージェント同期・スキル群           | `install.ps1` 実行後の 4 箇所 SHA256 一致・廃止削除確認     | `.agents/.github/.opencode/.hermes` の `sdd-*` SHA256 一致、廃止 5 件削除    |
| `IT-02`  | `openspec` CLI (`1.15.0`)              | `openspec instructions apply --json` / YAML 構文破損注入    | 正常時 stderr 警告 0 件・`context` 非空、YAML 不備時は警告/空 `context` 検知 |
| `IT-03`  | PS1 / SH 必須パリティ                  | `verify-gate.ps1` と `wsl.exe`/`bash` 経由 `verify-gate.sh` | `UT-TRX-*`, `UT-FRESH-*`, `DT-01`〜`14` で両スクリプトの終了コード一致       |
| `IT-04`  | `install.ps1` / `verify-gate` 異常境界 | `AGENTS.md` マーカー破損、`-EvidenceDir ..`・ルート外参照   | 非 0 終了で安全停止（二重追記なし、パス外参照拒否）                          |
| `IT-13`  | `scripts/common.ps1`                   | 複数動画マウント + `DATA_DIR` + ポート `5620`               | `-p 0.0.0.0:5620:5620` と全 `-v` / 環境変数が欠落なく結合生成される          |

### 5.2 状態遷移網羅（0-switch: 有効遷移 / 1-switch: 無効遷移の拒否）

| ケースID | 現在の状態                          | イベント / 操作                   | 遷移後の状態（または拒否エラー）         | 区分                    |
| :------- | :---------------------------------- | :-------------------------------- | :--------------------------------------- | :---------------------- |
| `ST-01`  | Gate 1 通過 (`propose`)             | Apply + `apply-verify` + UAT 承認 | Gate 3 (`archive`) PASS                  | 正常遷移（0-switch）    |
| `ST-02`  | `reviews.md` 末尾が通常 `apply`     | `verify-gate -Gate archive` 実行  | `FAIL`（`apply-verify (se)` 欠落で拒否） | 異常遷移拒否 (1-switch) |
| `ST-03`  | `[HOLD-01]` が `handover.md` 未転記 | `verify-gate -Gate archive` 実行  | `FAIL`（未転記タグ名出力で拒否）         | 異常遷移拒否 (1-switch) |
| `ST-04`  | `handover.md` に UAT 承認なし       | `verify-gate -Gate archive` 実行  | `FAIL`（UAT 承認記録欠落で拒否）         | 異常遷移拒否 (1-switch) |

---

## 6. E2Eテスト・画面検証ケース定義

（本変更に UI/GUI 変更はないため、`RenderTargetBitmap` / Playwright 画面キャプチャは対象外とし、実 `git` 状態・実 MTP テスト出力を含む End-to-End 検証を実施する）

| ケースID | ジャーニー種別                   | 操作手順（Given → When）                                                                                                                                                                                                      | 期待される結果・出力エビデンス（Then）                                                                                             |
| :------- | :------------------------------- | :---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | :--------------------------------------------------------------------------------------------------------------------------------- |
| `E2E-01` | **Happy Path（隔離実 Git E2E）** | 隔離一時 Git リポジトリ（`git init` / `git commit` 実実行、日本語パス・`.gitignore` 含む）に実 MTP 準拠 `.trx` と `reviews.md` / `handover.md` を配置し、`-SkipGitCheck` **なし**で `verify-gate.{ps1,sh} -Gate archive` 実行 | PS1・SH 双方とも `git ls-files` / `git status` を含めて `PASSED`（ライブ環境での最終 Gate 3 は UAT 承認後の `sdd-archive` で実施） |
| `E2E-02` | **Zero-State**                   | エビデンスディレクトリ不在または `<coverage>` のみで有効結果 0 件の状態で `verify-gate.{ps1,sh} -Gate archive` 実行                                                                                                           | クラッシュせず「エビデンス不在 / 有効結果 0 件」と本リポジトリ向け MTP 回復コマンドを出力して `FAIL`                               |
| `E2E-03` | **Negative / Recovery Path**     | 失敗 TRX・破損最新ラン・鮮度切れ・未コミット変更・`[HOLD-01]` 漏れで `FAIL` 確認 → 修正＆再テスト・コミット → `verify-gate.{ps1,sh}` 再実行                                                                                   | `FAIL` 時の回復案内どおりの操作で即座に `PASSED` へ回復できること                                                                  |
