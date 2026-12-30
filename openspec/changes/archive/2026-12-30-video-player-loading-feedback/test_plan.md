# テスト計画書 (Test Plan): video-player-loading-feedback

- **変更名**: `video-player-loading-feedback`
- **適用規模レベル**: `L2`
- **変更種別**: `feat`（機能追加/変更）

---

## 1. カバレッジ目標と完了基準

| 指標                        | 目標値（全体 / 新規・変更差分） | 適用対象・備考                                                                                                                                            |
| :-------------------------- | :------------------------------ | :-------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **C0（命令網羅 / Line）**   | **80%以上** / **90%以上**       | .NET 全体（Coverlet）＋ `src/TagBasedVideoManager/wwwroot/app.js` 新規・変更行（V8 CDP 行収集）                                                           |
| **C1（分岐網羅 / Branch）** | **80%以上** / **85%以上**       | .NET 全体（Coverlet）＋ `app.js` は §3 `DT-01`〜`DT-29` 全分岐・例外・ガード節の 1:1 実行監査＋単体実行範囲確認                                           |
| **C2（複合条件網羅）**      | **100%**（対象ロジック）        | 下記「3. 複合条件デシジョンテーブル」記載の判定ロジック A〜D（`DT-01`〜`DT-29` 全組み合わせ）                                                             |
| **Scenario 網羅率**         | **100%**                        | `specs/video-library/spec.md` の全 14 `#### Scenario:`（Happy / Zero-State / Negative / Recovery。`通常のエラー発生時のトースト通知` は `E2E-13` に包含） |

- **カバレッジ収集・監査方針**:
  - **V8 CDP カバレッジ収集と新規差分算出**: `VideoPlayerLoadingFeedbackE2ETests.fs` 実行時は `E2ETests.ParseAndAddCoverage` により `app.js` の V8 CDP カバレッジを収集し、`test/TestResults/TestRun_.../CoverageReport_Frontend/` へ出力する。DoD 監査時は `git diff develop -- src/TagBasedVideoManager/wwwroot/app.js` の新規・変更行範囲と `CoverageReport_Frontend`（および本テストクラス単独実行結果）を突合し、新規・変更行の C0 90%以上および `DT-01`〜`DT-29` 各行の実行実績を 1:1 で確認する。
  - **カバレッジ除外対象**: 自動生成コード・宣言のみの型はなし（`index.html` の Alpine 式・Tailwind クラスは E2E の DOM / 属性 / CSS `transform` / 当たり判定アサーションで担保する）。
- **モック境界方針**:
  - **実物を使用する範囲（原則）**: Playwright による Kestrel 実サーバー（HTTP 206 Range Streaming 含む）、SQLite データベース、実ブラウザ（Chromium）描画、`<video>` 要素、および Alpine.js コンポーネントの状態機械ロジック（`playerLoadState`, `activePlaybackId`, `isSlowLoading`, `slowLoadTimerId`, `playbackError`, `resumeTimeSeconds`, `thumbnailLoadFailed`）自体は一切モックせず実物を使用する。
  - **許容する境界モック / 障害注入**:
    1. **ネットワーク遅延・エラー注入**: ストリーム応答遅延、HTTP 404/422/500、通信切断（`route.AbortAsync`）、調査 `fetch` タイムアウト／ボディ送信途中ハング／非 JSON 応答、および `POST /api/videos/{id}/access` の呼び出し回数検証は Playwright Route インターセプトを使用する。
    2. **ブラウザ自動再生ポリシー再現**: `NotAllowedError` / `AbortError` / その他 `play()` reject（`DT-10`）および手動再試行後の回復・再失敗はページ内 `HTMLMediaElement.prototype.play` フックを使用する（通常再生・連続視聴・シークテストでは実 `<video>` 再生を用いる）。
    3. **5 秒遅延閾値検証**: 既定値 `slowLoadThresholdMs === 5000` を単独検証した上で、遅延境界テストではコンポーネントの `slowLoadThresholdMs` を短縮設定して非フレーキーに検証する。

---

## 2. シナリオ・トレーサビリティマトリクス

> [!NOTE]
> 同値分割・境界値（`slowLoadThresholdMs` 既定 `5000` ms 確認と閾値前後、`readyState` 境界、サムネイルなし/404、`document.hidden` バックグラウンド）、Fault Injection（404/422/500/通信切断/調査タイムアウト/ボディ途中ハング/非JSON/`MEDIA_ERR_DECODE`/`NotAllowedError`/`AbortError`）・状態遷移・実メディア要素操作・リクエスト重複なし検証は、Apply の Red フェーズでケース ID 付きでテストコードへ直接実装する。

| Spec Capability / Requirement                                                      | Scenario 名                                                                                                  | 対応機能グループ                                                                  | テストレベル      | ケースID・検証観点の要約（1行）                                                                                                                                                                                                                                                             |
| :--------------------------------------------------------------------------------- | :----------------------------------------------------------------------------------------------------------- | :-------------------------------------------------------------------------------- | :---------------- | :------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| `video-library` / 動画再生開始・切替時の即時ローディング表示と押下リアクション     | 初回再生オープン時にサムネイル背景とローディングスピナーが即座に表示される                                   | `Group 1: 初回ロード・連続視聴切替・押下リアクション・5秒遅延リロード`            | E2E               | `E2E-01`: PCグリッド/PCリスト/モバイル2列/モバイルスリム/統計モーダル全5トリガーの `active:scale` 等押下クラス・反応、重複リクエストなし（`/stream` 1回）、サムネイル背景＋スピナー→再生解除（`DT-01`, `DT-16`, `DT-18`）                                                                   |
| `video-library` / 動画再生開始・切替時の即時ローディング表示と押下リアクション     | サムネイル未生成またはサムネイル画像取得失敗時も真っ黒無反応にならずフォールバック表示される                 | `Group 1: 初回ロード・連続視聴切替・押下リアクション・5秒遅延リロード`            | E2E (Zero-State)  | `E2E-02`: `thumbnailPath` が `null` の動画および `/thumbnails/{id}.jpg` が 404 失敗する動画の再生時に暗色グラデーション背景＋スピナーが表示され破損画像が出ないことを確認（`DT-01`, `DT-16`）                                                                                               |
| `video-library` / 動画再生開始・切替時の即時ローディング表示と押下リアクション     | 連続視聴で前の動画・次の動画へ切り替えた際に即座にローディング表示へ切り替わる                               | `Group 1: 初回ロード・連続視聴切替・押下リアクション・5秒遅延リロード`            | E2E               | `E2E-03`: 再生中/読込中に「次の動画」「前の動画」押下で `:src` 二重発行なく即座に新動画のローディングへ切替、旧フレーム非残留・完了後解除（`DT-01`, `DT-05`, `DT-16`）                                                                                                                      |
| `video-library` / 動画再生開始・切替時の即時ローディング表示と押下リアクション     | 5秒超過の長時間読み込み時に遅延案内と手動再読み込みボタンが表示されアクセス数は二重加算されない              | `Group 1: 初回ロード・連続視聴切替・押下リアクション・5秒遅延リロード`            | E2E               | `E2E-04`: 既定 `5000` ms 定義確認、閾値未満通常文言→超過時遅延案内＋「再読み込み」（タブ非表示中ガード・連打抑止・2回目遅延）、`POST /access` 非二重加算・視聴中再読込時の `currentTime` 保持再開（`DT-21a`〜`DT-26`）                                                                      |
| `video-library` / 動画再生開始・切替時の即時ローディング表示と押下リアクション     | 高速連打切替や閉鎖直後再オープン時でも旧動画の遅延イベントでローディング表示が壊れない                       | `Group 1: 初回ロード・連続視聴切替・押下リアクション・5秒遅延リロード`            | E2E               | `E2E-05`: 動画A遅延中に高速で動画Bへ切替（および `closeVideo()` 直後再オープン）しても旧動画Aの `canplay`/`playing`/`error`/タイマーが無視され動画Bの状態のみ維持（`DT-05`, `DT-27`）                                                                                                       |
| `video-library` / 再生中のバッファリング表示および自動再生ブロック時の回復導線     | 再生中のシークまたは通信待ちでバッファリング表示が出て再開時に解除される                                     | `Group 2: 再生中バッファリング・自動再生ブロック・一般エラーオーバーレイ・SemVer` | E2E               | `E2E-06`: 実動画シーク・通信待ちでモバイル `390px` 含む下部コントロール操作可能（ボタン重なりなし/`pointer-events-none`）の「バッファリング中...」点灯→`playing` 解除、無害 `stalled`・初期 `loading` 中非誤点灯（`DT-02`, `DT-03`, `DT-14`, `DT-15`）                                      |
| `video-library` / 再生中のバッファリング表示および自動再生ブロック時の回復導線     | 一時停止中にシークした場合もシーク完了時にバッファリング表示が解除される                                     | `Group 2: 再生中バッファリング・自動再生ブロック・一般エラーオーバーレイ・SemVer` | E2E               | `E2E-07`: 一時停止中の実シークおよび逆順イベント（`seeked` のみ / `paused: true` `canplay` のみ）で放置スピナーが残らず解除されることを確認（`DT-02`, `DT-13`, `DT-19`, `DT-20`）                                                                                                           |
| `video-library` / 再生中のバッファリング表示および自動再生ブロック時の回復導線     | ブラウザの自動再生ブロック時にスピナーを止め手動再生ボタンを表示する                                         | `Group 2: 再生中バッファリング・自動再生ブロック・一般エラーオーバーレイ・SemVer` | E2E               | `E2E-08`: `NotAllowedError` および非エラー系 reject（`DT-10`）でスピナー解除＋サムネイル背景付き中央「再生する」ボタン表示、クリック再開（実 `paused === false` 確認）および再失敗遷移（`DT-07`, `DT-10`, `DT-17`）                                                                         |
| `video-library` / 再生中のバッファリング表示および自動再生ブロック時の回復導線     | 高速切替やプレイヤー閉鎖による AbortError を自動再生ブロックと誤認しない                                     | `Group 2: 再生中バッファリング・自動再生ブロック・一般エラーオーバーレイ・SemVer` | E2E               | `E2E-09`: 高速切替・閉鎖に伴う `play()` の `AbortError` 発生時に「再生する」やエラー表示を出さず、新動画ロードまたはクリーンな閉鎖へ遷移（`DT-09`, `DT-12`）                                                                                                                                |
| `video-library` / 再生中のバッファリング表示および自動再生ブロック時の回復導線     | 読み込み中またはバッファリング中の閉鎖（UI/Esc/ブラウザバック）で状態とタイマーが完全リセットされる          | `Group 2: 再生中バッファリング・自動再生ブロック・一般エラーオーバーレイ・SemVer` | E2E               | `E2E-10`: 読込中・遅延案内・バッファリング・エラー確認中の UI 閉鎖／背景クリック／`Escape` キー／ブラウザバックでタイマー・調査通信中断＋`idle` 復帰＋解放イベント再点灯なし＋次動画正常開始（`DT-06`, `DT-27`）                                                                            |
| `video-library` / ストリーミングエラー時のフロントエンド詳細通知とオーバーレイ表示 | FILE_NAME_TOO_LONG発生時のトースト通知とプレイヤーオーバーレイ表示                                           | `Group 2: 再生中バッファリング・自動再生ブロック・一般エラーオーバーレイ・SemVer` | E2E (回帰)        | `E2E-11`: HTTP 422 (`FILE_NAME_TOO_LONG`) 時に確認中スピナー経由で即確定・赤色トースト＋「再生できません / ファイルパスをコピー」オーバーレイ表示（`DT-04`, `DT-08`, `DT-11`, `DT-28`）                                                                                                     |
| `video-library` / ストリーミングエラー時のフロントエンド詳細通知とオーバーレイ表示 | 物理ファイル不在（HTTP 404）発生時のエラートースト通知とオーバーレイ表示                                     | `Group 2: 再生中バッファリング・自動再生ブロック・一般エラーオーバーレイ・SemVer` | E2E (回帰)        | `E2E-12`: HTTP 404 (`FILE_NOT_FOUND`) 時に確認中スピナー経由で即確定・「動画ファイルが見つかりません」トースト＋登録パス＋スキャン同期導線オーバーレイ表示（`DT-04`, `DT-08`, `DT-11`, `DT-28`）                                                                                            |
| `video-library` / ストリーミングエラー時のフロントエンド詳細通知とオーバーレイ表示 | 一般ストリーミング・再生エラーおよび調査通信タイムアウト・デコード異常時のエラーオーバーレイ表示と再読み込み | `Group 2: 再生中バッファリング・自動再生ブロック・一般エラーオーバーレイ・SemVer` | E2E               | `E2E-13`: HTTP 500、通信切断、調査 fetch 5s タイムアウト/ボディ途中ハング/非JSON、`MEDIA_ERR_DECODE`/`SRC_NOT_SUPPORTED` 時に空白 0ms（「再生状態を確認中...」）→一般エラーオーバーレイ（平易文言・診断コード）表示→再読み込みアクセス非加算（`DT-04`, `DT-10`, `DT-11`, `DT-28`, `DT-29`） |
| `application-versioning` / セマンティックバージョニング整合                        | Web アプリ Minor バージョン `0.5.0` 返却・表示・キャッシュバスター整合                                       | `Group 2: 再生中バッファリング・自動再生ブロック・一般エラーオーバーレイ・SemVer` | Integration / E2E | `IT-VER-01` / `E2E-VER-01`: `VersionApiTests.fs` と `VersionE2ETests.fs` が `0.5.0` / `v0.5.0` で全 Pass し、`index.html` の `/app.js?v=7` が配信されることを確認                                                                                                                           |

---

## 3. 複合条件デシジョンテーブル（C2 / MC/DC 網羅）

### A: 世代・イベントガード（`<video>` メディアイベント共通ガード）

対象ロジック: `isActivePlayback(playbackId)` および `attachVideoElementListeners` 内各イベントハンドラ

| ケースID | 条件1: `selectedVideo !== null` | 条件2: `activePlaybackId === playbackId` | 条件3: `!playbackError` | 条件4: `playerLoadState`                                 | 期待される判定結果・アクション                                                                                                         |
| :------- | :-----------------------------: | :--------------------------------------: | :---------------------: | :------------------------------------------------------- | :------------------------------------------------------------------------------------------------------------------------------------- |
| `DT-01`  |               `T`               |                   `T`                    |           `T`           | `loading`                                                | 現役初期ロードとして処理（`playing`/`canplay` で `playing` 遷移＋タイマー解除、`waiting`/`seeking`/`stalled` は `loading` 維持＋ログ） |
| `DT-02`  |               `T`               |                   `T`                    |           `T`           | `playing` / `buffering`                                  | 現役視聴中として処理（`waiting`/`seeking`/実枯渇 `stalled` で `buffering` 遷移＋タイマー開始、`playing`/`seeked` で `playing` 復帰）   |
| `DT-03`  |               `T`               |                   `T`                    |           `T`           | `autoplay_blocked` / `checking_error` / `error` / `idle` | 自動イベントによる `loading`/`buffering` 上書きを抑止（明示操作 `resumeAutoplayBlocked` / `retryPlayback` のみ許可）                   |
| `DT-04`  |               `T`               |                   `T`                    |           `F`           | `-`                                                      | エラー確定済みのため後続ロード/バッファリング/再生イベントを無視し、エラーオーバーレイ表示を維持                                       |
| `DT-05`  |               `T`               |                   `F`                    |           `-`           | `-`                                                      | 世代不一致（高速切替後の旧動画遅延イベント）として即座に破棄し、現在選択中動画の状態を保護                                             |
| `DT-06`  |               `F`               |                   `-`                    |           `-`           | `-`                                                      | プレイヤー閉鎖済み（`emptied`/`abort` 等の解放イベント含む）として即座に破棄し、状態再点灯を防止                                       |

### B: `play()` Promise reject 分岐

対象ロジック: `mountPlayerAndStart(playbackId, options)` 内の `player.play().catch(err => ...)`

| ケースID | 条件1: `isActivePlayback(playbackId)` |        条件2: `err?.name`        | 条件3: `!playbackError && !player.error` | 期待される判定結果・アクション                                                                                                           |
| :------- | :-----------------------------------: | :------------------------------: | :--------------------------------------: | :--------------------------------------------------------------------------------------------------------------------------------------- |
| `DT-07`  |                  `T`                  |        `NotAllowedError`         |                   `T`                    | `clearSlowLoadTimer()`, `isSlowLoading = false`, `playerLoadState = "autoplay_blocked"` へ遷移し `[playerLoad]` 警告・手動再生ボタン表示 |
| `DT-08`  |                  `T`                  |        `NotAllowedError`         |                   `F`                    | エラー確定／メディア異常中のため `autoplay_blocked` へ上書きせずエラー処理を維持                                                         |
| `DT-09`  |                  `T`                  |           `AbortError`           |                   `-`                    | 中断（高速切替・閉鎖・シーク中断等）とみなし、`autoplay_blocked` / `error` へ遷移させず `logPlayerLoad("debug", ...)` のみ記録           |
| `DT-10`  |                  `T`                  |             `その他`             |                   `T`                    | 無限スピナー防止のため確定遷移：`NotSupportedError` は一般エラーオーバーレイへ、それ以外は `autoplay_blocked`（「再生する」）へ遷移      |
| `DT-11`  |                  `T`                  |             `その他`             |                   `F`                    | 既に `playbackError` または `player.error` 存在のため `@error`/エラーオーバーレイに委ねる                                                |
| `DT-12`  |                  `F`                  | `任意 (NotAllowed/Abort/その他)` |                   `-`                    | 閉鎖済みまたは別動画へ切替済みのため完全無視（旧動画の `AbortError`/`NotAllowedError` による状態汚染を防止）                             |

### C: `canplay` / `seeked` 時のバッファリング解除判定

対象ロジック: `handleVideoCanPlay` および `handleVideoSeeked`（`isActivePlayback && !playbackError` 通過後）

| ケースID | 条件1: イベント種別 | 条件2: `playerLoadState`                                             | 条件3: `video.paused` | 条件4: `video.readyState >= 3` | 期待される判定結果・アクション                                                                                          |
| :------- | :-----------------: | :------------------------------------------------------------------- | :-------------------: | :----------------------------: | :---------------------------------------------------------------------------------------------------------------------- |
| `DT-13`  |      `canplay`      | `buffering`                                                          |          `T`          |              `-`               | 一時停止中シーク完了とみなし `clearSlowLoadTimer()`, `isSlowLoading = false`, `playerLoadState = "playing"` へ復帰      |
| `DT-14`  |      `canplay`      | `buffering`                                                          |          `F`          |              `T`               | 再生再開可能とみなし `clearSlowLoadTimer()`, `isSlowLoading = false`, `playerLoadState = "playing"` へ復帰              |
| `DT-15`  |      `canplay`      | `buffering`                                                          |          `F`          |              `F`               | データ未充足（`readyState < 3`）のため `buffering` を維持し `playing` 到達を待機                                        |
| `DT-16`  |      `canplay`      | `loading`                                                            |          `F`          |              `T`               | 初回ロード完了・再生進行中として `clearSlowLoadTimer()`, `isSlowLoading = false`, `playerLoadState = "playing"`         |
| `DT-17`  |      `canplay`      | `loading`                                                            |          `T`          |              `-`               | `play()` 完了／拒否または 5s 補正待ちのため `loading` を維持（停止放置時は `DT-22` で `autoplay_blocked` 救済）         |
| `DT-18`  |      `canplay`      | `loading`                                                            |          `F`          |              `F`               | `readyState < 3` のため `loading` を維持                                                                                |
| `DT-19`  |      `seeked`       | `buffering`                                                          |          `-`          |              `-`               | シーク完了として（`paused` 真偽を問わず）`clearSlowLoadTimer()`, `isSlowLoading = false`, `playerLoadState = "playing"` |
| `DT-20`  | `canplay`/`seeked`  | `playing` / `autoplay_blocked` / `checking_error` / `error` / `idle` |          `-`          |              `-`               | 状態変更なし（誤上書きを防止）                                                                                          |

### D: 遅延監視タイマー発火・エラー調査ガード判定

対象ロジック: `startSlowLoadTimer(playbackId)` コールバック（条件3は `!playbackError && !document.hidden`）および `fetchStreamErrorDetail` 完了後ガード（`DT-28`/`DT-29` は `document.hidden` の有無にかかわらず `error` へ確定遷移し、`!playbackError` のみ判定）

| ケースID | 条件1: `isActivePlayback(playbackId)` | 条件2: `playerLoadState`                                             | 条件3: ガード条件（タイマー: `!playbackError && !document.hidden` / 調査完了: `!playbackError`） | 条件4: `readyState >= 3` / `paused` またはエラー種別 | 期待される判定結果・アクション                                                                                         |
| :------- | :-----------------------------------: | :------------------------------------------------------------------- | :----------------------------------------------------------------------------------------------: | :--------------------------------------------------- | :--------------------------------------------------------------------------------------------------------------------- |
| `DT-21a` |                  `T`                  | `loading` / `buffering`                                              |                                               `T`                                                | `readyState < 3`                                     | 実停滞発生：`isSlowLoading = true` に更新し「読み込みに時間がかかっています...」＋「再読み込み」表示・警告ログ出力     |
| `DT-21b` |                  `T`                  | `buffering`                                                          |                                               `T`                                                | `readyState >= 3` かつ `paused: T`                   | 一時停止中シーク停滞等：`isSlowLoading = true` に更新し遅延案内＋「再読み込み」表示・警告ログ出力                      |
| `DT-22`  |                  `T`                  | `loading`                                                            |                                               `T`                                                | `readyState >= 3` かつ `paused: T`                   | ロード済みなのに未再生停滞とみなし `playerLoadState = "autoplay_blocked"` へ補正して手動「▶ 再生する」ボタンを提示     |
| `DT-23`  |                  `T`                  | `loading` / `buffering`                                              |                                               `T`                                                | `readyState >= 3` かつ `paused: F`                   | 自己修復補正：`playing`/`canplay` 取りこぼしとみなし `clearSlowLoadTimer()`, `isSlowLoading = false`, `playing` へ遷移 |
| `DT-24`  |                  `T`                  | `loading` / `buffering`                                              |                                     `F` (`document.hidden`)                                      | `-`                                                  | バックグラウンドタブ誤検知防止のため即時 `isSlowLoading = true` にせず、フォアグラウンド復帰時に再判定する             |
| `DT-25`  |                  `T`                  | `loading` / `buffering`                                              |                                    `F` (`playbackError` あり)                                    | `-`                                                  | 既に `playbackError` 表示中のため何もしない                                                                            |
| `DT-26`  |                  `T`                  | `playing` / `autoplay_blocked` / `checking_error` / `error` / `idle` |                                               `-`                                                | `-`                                                  | 既に遷移済みのため何もしない                                                                                           |
| `DT-27`  |                  `F`                  | `-`                                                                  |                                               `-`                                                | `-`                                                  | 閉鎖済みまたは別動画へ切替済みの旧タイマー・旧調査結果として完全破棄                                                   |
| `DT-28`  |                  `T`                  | `checking_error`                                                     |                                               `T`                                                | HTTP 404 / 422 JSON                                  | `playerLoadState = "error"` へ確定し、既存 404 / 422 詳細オーバーレイを表示                                            |
| `DT-29`  |                  `T`                  | `checking_error`                                                     |                                               `T`                                                | HTTP 5xx / 切断 / Timeout / 非JSON / `MEDIA_ERR_*`   | `playerLoadState = "error"` へ確定し、原因別平易メッセージ＋診断コード付き一般エラーオーバーレイを表示                 |
