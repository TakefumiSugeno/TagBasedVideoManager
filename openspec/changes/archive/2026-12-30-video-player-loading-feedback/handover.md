# 申し送り事項 (Handover): video-player-loading-feedback

- **変更名**: `video-player-loading-feedback`
- **日付**: 2026-12-30
- **UAT承認**: 承認済み (2026-12-30)
- **ブランチ**: `feature/video-player-loading-feedback`
- **関連 Issue / PR**: https://github.com/TakefumiSugeno/TagBasedVideoManager/issues/51

---

## 1. 変更サマリ

動画再生操作（一覧・統計モーダル 5 導線および連続視聴「前の動画」「次の動画」切替）から映像再生開始までの間に視覚的な反応がなく、NAS/HDD スピンアップやバッファ待ち時に画面が真っ黒または旧動画静止画のままフリーズしたように見える UX 課題を解消した（Web SemVer: `0.4.0` → `0.5.0`、キャッシュバスター `/app.js?v=7`）。

- **7 状態ロード状態機械と世代保護 (`src/TagBasedVideoManager/wwwroot/app.js`)**: `idle` / `loading` / `playing` / `buffering` / `autoplay_blocked` / `checking_error` / `error` と `playbackSeq` / `activePlaybackId` による世代束縛リスナー管理を導入し、`:src` / `autoplay` 宣言的バインディングを撤去して二重リクエストや旧動画イベント汚染を構造的に防止した。
- **UI/UX フィードバック (`src/TagBasedVideoManager/wwwroot/index.html`)**: 押下フィードバック（`active:scale-[0.98]`）、即時サムネイルぼかし＋スピナー（サムネ不在/404 時は暗色グラデーションフォールバック）、5 秒超過遅延案内＋アクセス数二重加算なしの再読み込み（途中位置保持）、下部非遮断バッファリング表示、自動再生ブロック手動再生回復、エラー調査中スピナー（単一 5 秒タイムアウト＋外部キャンセル）および一般エラーオーバーレイを実装した。
- **モバイル `390x844` 表示改善（コミット `57ee6c7`）**: トースト配置を `fixed inset-x-4 bottom-[calc(5.5rem+env(safe-area-inset-bottom,0px))] md:left-auto md:bottom-auto md:top-5 md:right-5 z-[60]` へ修正してプレイヤー閉じるボタン・下部連続視聴バーとの干渉を解消するとともに、`<html>` (`overflow-x-hidden`)・`<body>` (`relative`)・動画コンテナ (`md:aspect-video`)・オーバーレイカード (`w-full`) を整備してモバイル横幅見切れを解消した。

### 原因と対応（DoD 時発覚のモバイル UI 回帰）

- **原因**: モバイル `390x844` 向けトースト上端全幅配置（`top-4 left-4 right-4 z-[60]`）がプレイヤーヘッダー「閉じる」ボタンを遮蔽していたこと、および `<body>` に `relative` がなく背景光彩要素（`w-96`）が初期包含ブロック幅を拡張して `fixed inset-0` モーダルを右端見切れさせていたこと。
- **対応**:
  1. トーストを `bottom-[calc(5.5rem+env(safe-area-inset-bottom,0px))]`・`md:` ブレイクポイント統一・高さ上限（`max-h-24 overflow-y-auto`）付きへ変更。
  2. `<html>` へ `overflow-x-hidden`、`<body>` へ `relative`、プレイヤーコンテナへ `flex-1 w-full min-w-0 min-h-0 md:flex-initial md:aspect-video`、エラーカードへ `w-full` を付与し `mobile_04_immersive_player.png` にて解消を確認。

---

## 2. 品質・テストエビデンス

- **単体/結合/E2Eテスト**: `$env:ASPNETCORE_ENVIRONMENT='Testing'; dotnet test --project test/TagBasedVideoManager.Tests/TagBasedVideoManager.Tests.fsproj --no-build --results-directory "test/TestResults/TestRun_2026-12-30_01_44_04" --report-xunit-trx --report-xunit-trx-filename "TestRun_2026-12-30_01_44_04_net10.0.trx" --coverlet --coverlet-output-format cobertura --coverlet-include "[TagBasedVideoManager]*"` → **234 件 Pass（失敗 0 / スキップ 0）**（内訳: `VideoPlayerLoadingFeedbackE2ETests` 16/16 Pass、`PlayerBackNavigationE2ETests` 17/17 Pass、`MobileE2ETests` 7/7 Pass、`MultiVideoDirsE2ETests` 4/4 Pass、`VersionApiTests` 3/3 Pass、`VersionE2ETests` 3/3 Pass、`ScannerTests` 34/34 Pass 他）
- **カバレッジ・網羅性**:
  - Coverlet (`TagBasedVideoManager`): 行カバレッジ **85.66% (`1835/2142`)** / 分岐 **38.82% (`1072/2761`)**（F# `.fs` 変更 0 行）
  - フロントエンド V8 CDP: `test/TagBasedVideoManager.Tests/TestResults/TestRun_2026-11-13_01_25_16/CoverageReport_Frontend/index.html`（※既存 `E2ETests.fs` 集計バグ `[HOLD-05]` により機械集計値は `34.8%` / 差分 `51.75%` と過小出力）
  - デシジョンテーブル / シナリオ: `test_plan.md` 全 30 ID（`DT-01`〜`DT-29`, `DT-21a`, `DT-21b`）および `specs/video-library/spec.md` 全 14 Scenario 100% カバー、破壊テスト 27/27 GREEN（Group 1: 19, Group 2: 8）
- **エビデンス出力先**: `test/TestResults/TestRun_2026-12-30_01_44_04/`（`TestRun_2026-12-30_01_44_04_net10.0.trx`, `CoverageReport/index.html`, `coverage.cobertura.291226165057451.xml`）

---

## 3. 保留指摘・技術的負債

| 保留タグ    | 指摘元（フェーズ/タスク/役割）    | 内容                                                                                                                                    | 保留理由                                                                                               | 推奨対応時期     |
| ----------- | --------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------ | ---------------- |
| `[HOLD-01]` | propose / Cycle 1 / user-reviewer | 動画一覧 Zero-State における「初回起動 0 件」と「検索・タグ絞り込み 0 件」のメッセージおよび回復導線（検索クリアボタン等）の分離        | 本変更（動画再生ローディング改善）の Non-goal であり一覧検索 Zero-State 仕様までスコープを広げないため | 別 Issue / 次回  |
| `[HOLD-02]` | propose / Cycle 1 / se-reviewer   | 既存 `playVideo()` の `video.accessCount` 楽観加算が HTTP 404/422/500 エラー時にも UI 上残留する挙動                                    | 本変更の Non-goal（手動再読み込み時の二重加算抑止・バックエンド非変更）外であるため                    | 別 Issue / 次回  |
| `[HOLD-03]` | propose / Cycle 1 / se-reviewer   | モバイル実機等で揮発するクライアント側 `[playerLoad]` 構造化ログのサーバー側エラーログ API 集約連携                                     | バックエンド API 非変更方針に基づく将来改善案であるため                                                | 将来拡張時       |
| `[HOLD-04]` | apply / Group 1 / pg-reviewer     | 既存 `playVideo()` 内 `fetch(/api/videos/${video.id}/access)` の `res.ok` / HTTP 4xx・5xx 応答未検証                                    | Group 1 変更スコープ外（既存アクセス API 呼び出しの仕様）であるため                                    | 別 Issue / 次回  |
| `[HOLD-05]` | apply-verify / SE / se-reviewer   | 既存 `E2ETests.fs`（L132-L158）の V8 CDP 複数プロファイル集計における `Count=0` 上書きバグおよび `CoverageReport_Frontend` 出力先不整合 | 既存テストハーネス由来のスコープ外欠陥（機能品質は全 234 テスト・破壊テスト 27/27 GREEN で担保済み）   | 次回テスト保守時 |
| `[HOLD-06]` | apply-verify / SE / se-reviewer   | 一般エラーオーバーレイ動的挿入時の「再読み込み」ボタン内 `<i data-lucide="rotate-cw">` アイコン未変換（`refreshIcons()` 未呼び出し）    | 機能・操作への影響がない軽微な表示改善（Suggestion）であるため                                         | UI 小改修時      |

---

## 4. 将来の改善・リファクタ候補

- `test/TagBasedVideoManager.Tests/E2E/E2ETests.fs`（L148-L158）の `GenerateFrontendCoverageReport()` における V8 CDP カバレッジ結合を論理和（`executed.[i] <- executed.[i] || isExecuted`）かつプロファイル単位ネスト適用へ修正し、出力先を最新ランフォルダと統一する（`[HOLD-05]`）。
- `app.js` `setGenericPlaybackError()` 内で `this.$nextTick(() => this.refreshIcons())` を呼び出すかインライン SVG 化し、動的エラーオーバーレイの「再読み込み」アイコンを即時描画させる（`[HOLD-06]`）。
- 動画一覧 Zero-State（初回 0 件 / 検索 0 件）の導線分離（`[HOLD-01]`）、および再生失敗時の `accessCount` 楽観加算ロールバック／`POST /access` 応答チェック（`[HOLD-02]`, `[HOLD-04]`）。

---

## 5. 運用上の注意事項

- **ロールバック手順**: バックエンド API（`GET /api/videos/{id}/stream` 等）および SQLite データベーススキーマへの変更は 0 件（静的ファイル `app.js`, `index.html` と `.fsproj` `<Version>` のみ）のため、問題発生時はマージコミットの `git revert` のみでデータ整合性への影響なく即時復旧可能。
- **ブラウザキャッシュ**: `index.html` のキャッシュバスターを `/app.js?v=7` へ更新済み。旧ブラウザキャッシュが残る環境ではスーパーリロードを案内すること。
- **開発環境ローカルテスト実行時の環境分離**: ローカルに `VIDEO_DIRS` を記載した `appsettings.Development.json` 等を配置している場合、テスト実行時に `WebHost.CreateDefaultBuilder` が参照して `/api/scan` が実ドライブを走査するため、テスト実行時は `$env:ASPNETCORE_ENVIRONMENT='Testing'` を指定すること。
