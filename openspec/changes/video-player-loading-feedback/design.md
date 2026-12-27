# Design: video-player-loading-feedback

## Context

背景・動機および受け入れ基準は [proposal.md](proposal.md)、外部観測可能な振る舞いは [specs/video-library/spec.md](specs/video-library/spec.md) を参照。

現在のフロントエンド（`src/TagBasedVideoManager/wwwroot/app.js` / `index.html`）では、`playVideo(video)` が `this.selectedVideo = video` を設定してモーダルを開くのみで、`<video id="mainPlayer">` の読み込み開始から再生開始・シーク待ち・自動再生拒否・エラー確認・一般エラーまでの状態を追跡していない。また、既存 `index.html` の `<video id="mainPlayer">` には `:src` と `autoplay` 属性が直書きされており、`player-back-navigation` の `activePlaybackId`（世代 ID）、`playerHistoryState`、`closeVideoInternal()`、および `handleVideoError()` と統合して制御する必要がある。

本設計では、`:src` と `autoplay` の宣言的バインディングを撤去して単一の明示的ロード制御・世代束縛リスナー方式へ統一し、二重リクエストや DOM 再利用による遅延イベント誤爆を構造的に排除する。また、`index.html` のキャッシュバスター `/app.js?v=6` は `/app.js?v=7` へ更新する。

## Goals / Non-Goals

**Goals:**

- 再生操作（初回クリック、前後切替、手動再読み込み）の瞬間からユーザーへ即座にローディング表示を提供し、エラー確認中を含めて「真っ黒無反応・フリーズ誤認」を完全解消する。
- 7 状態の明示的な状態機械（`playerLoadState`）と `playbackId` クロージャ束縛リスナーにより、高速切替・閉鎖時・`play()` 競合・一時停止中シーク・`stalled` の破綻を防ぐ。
- 5 秒超過遅延時の案内＋手動再読み込み（アクセス回数二重加算なし・視聴途中は再生位置保持）、`NotAllowedError` 時の手動再生ボタン、および一般エラー（404/422 以外）時のプレイヤー内エラーオーバーレイを一貫した UX で提供する。
- 構造化診断ログ（`[playerLoad]`）と画面上の診断コード表示、および安定した `data-testid` 属性により、障害調査性と E2E テストの決定性を担保する。

**Non-Goals:**

- バックエンド API・SQLite スキーマ・FFmpeg 処理の変更。
- 自動リトライやプリフェッチによるネットワーク負荷増大。
- 動画再生以外のアクション（お気に入り・タグ編集・バッチ操作）や一覧 Zero-State の改修。

## Decisions

### Decision 1: `activePlaybackId` に連動する 7 状態ロード状態機械

`app.js` の `videoManager()` コンポーネントへ以下の状態プロパティを追加する。

- `playerLoadState`: `"idle" | "loading" | "playing" | "buffering" | "autoplay_blocked" | "checking_error" | "error"`（初期値: `"idle"`）
- `isSlowLoading`: `boolean`（初期値: `false`。5 秒超過時に `true`）
- `slowLoadTimerId`: `number | null`（初期値: `null`）
- `playerRetryCount`: `number`（初期値: `0`。同一再生内の手動再読み込み試行回数）
- `slowLoadThresholdMs`: `number`（既定値 `5000`。E2E テストから境界動作を検証可能にする設定プロパティ）
- `thumbnailLoadFailed`: `boolean`（初期値: `false`。背景サムネイル `<img>` 取得失敗時に `true`）
- `resumeTimeSeconds`: `number`（初期値: `0`。視聴途中リトライ時の復元対象再生位置）
- `hasStartedPlayback`: `boolean`（初期値: `false`。現在の動画で一度でも `playing` 到達済みか）
- `errorCheckAbortController`: `AbortController | null`（`handleVideoError` 調査通信の外部キャンセル用）
- `isRetryingPlayback`: `boolean`（連打抑止用ガード）
- `_videoElementCleanup`: `(() => void) | null`（`<video>` へ登録した前世代イベントリスナー解除関数）

```text
+---------------------------------------------------------------------------------+
|                      VIDEO PLAYER LOADING STATE MACHINE                         |
+---------------------------------------------------------------------------------+

  [idle]
    |
    | playVideo(video) / playPrevVideo() / playNextVideo()
    |   -> abortErrorCheck(), clearSlowLoadTimer(), cleanupVideoElementListeners()
    |   -> activePlaybackId = ++playbackSeq
    |   -> playbackError = null, isSlowLoading = false, playerRetryCount = 0
    |   -> thumbnailLoadFailed = false, resumeTimeSeconds = 0, hasStartedPlayback = false
    |   -> playerLoadState = "loading"
    |   -> startSlowLoadTimer(activePlaybackId)
    |   -> mountPlayerAndStart(activePlaybackId, { resumeAt: 0 })
    v
  [loading] <------------------------------------------------------------------+
    |  (5秒超過 & active & !hidden & readyState<3) -> isSlowLoading = true     |
    |  (5秒超過 & active & readyState>=3 & paused) -> [autoplay_blocked]       |
    |                                                                          |
    |-- playing / (canplay && !paused && readyState >= 3) -----------------+   |
    |     -> clearSlowLoadTimer(), isSlowLoading = false                   |   |
    |     -> hasStartedPlayback = true, playerLoadState = "playing"        v   |
    |                                                                  [playing]
    |-- play() reject (NotAllowedError or non-media-error reject)          |   |
    |     -> clearSlowLoadTimer(), isSlowLoading = false                   |   |
    |     -> playerLoadState = "autoplay_blocked"                          |   |
    |        |                                                             |   |
    |        +-- resumeAutoplayBlocked() ---> [loading] -------------------+   |
    |                                                                      |   |
    |-- waiting / seeking / (stalled && readyState < 3 && !paused)         |   |
    |     [ONLY from playing / buffering] ---------------------------------+   |
    v                                                                          |
  [buffering]                                                                  |
    |  (playing / seeked / (canplay && (paused || readyState >= 3))) ---------> [playing]
    |  (5秒超過 & active & !hidden) -> isSlowLoading = true                    |
    |                                                                          |
    +--- @error (任意の状態 loading/playing/buffering/autoplay_blocked から) ---+
           -> clearSlowLoadTimer(), isSlowLoading = false
           -> if (hasStartedPlayback && player.currentTime > 0) resumeTimeSeconds = player.currentTime
           -> playerLoadState = "checking_error" (空白 0ms: 「再生状態を確認中...」表示)
           -> fetchStreamErrorDetail(videoId, playbackId) [単一 5s timeout + external abort]
                |
                v (調査完了 / タイムアウト / 切断 / 非JSON)
             [error]  (playbackError = { isNotFound | isLongFilename | isGenericError })
                |
                +-- retryPlayback() [from slow-loading or error] --------------+
                      -> if (isRetryingPlayback) return (連打抑止)
                      -> 保存済み resumeTimeSeconds を保持して loading へ再開
                         (※ POST /api/videos/{id}/access は呼ばない)

  ※ 任意の状態から closeVideoInternal() 呼び出し時:
     -> abortErrorCheck(), clearSlowLoadTimer(), cleanupVideoElementListeners()
     -> playerLoadState = "idle", isSlowLoading = false, playerRetryCount = 0
     -> resumeTimeSeconds = 0, hasStartedPlayback = false, thumbnailLoadFailed = false
     -> selectedVideo = null, playbackError = null, activePlaybackId = null
     -> <video> 要素を pause() + removeAttribute("src") + load() で安全解放
```

- **選定理由**:
  - `loading`（全面サムネイル背景＋中央スピナー）、`buffering`（再生中シーク／通信待ち：下部コントロール非遮断の半透明バッジ）、`checking_error`（調査中スピナー維持による真っ黒空白 0ms 保証）を明示的に分離することで、状態間の競合・ちらつき・真っ黒停止を完全に防ぐ。
  - `loading` 中に `waiting` / `seeking` / `stalled` が発生しても `buffering` へは遷移させない（本文・遷移図の完全統一）。
- **検討した代替案**:
  - _代替案 A: `:src` リアクティブバインディング＋宣言的 `@event` 属性を維持_: 切替時に二重 Range リクエスト＋`AbortError` が必ず発生し、`<video>` DOM 再利用時に宣言的ハンドラが世代 `playbackId` を束縛できないため不採用。

### Decision 2: `:src` / `autoplay` 撤去・世代束縛イベントリスナー・`mainPlayer` 取得安全化

1. **属性撤去**: `src/TagBasedVideoManager/wwwroot/index.html` の `<video id="mainPlayer">` から `:src`、`autoplay`、および宣言的 `@error` 属性を撤去し、`controls` と `playsinline` のみ残す。
2. **明示的リスナー束縛と確実な解除 (`attachVideoElementListeners`)**:
   - `mountPlayerAndStart(playbackId, options)` は `$nextTick` で `document.getElementById("mainPlayer")` を取得する。もし `null` の場合は `requestAnimationFrame` で最大 3 回再取得を試み、それでも `null` なら `logPlayerLoad("warn", "VideoElementNotFound", { playbackId })` を出力して即座に一般エラーオーバーレイ（`playerLoadState = "error"`, `playbackError = { isGenericError: true, errorCode: "PLAYER_MOUNT_FAILED", ... }`）へフォールバックする。
   - 取得した `player` に対し、まず `cleanupVideoElementListeners()` で前世代のイベントリスナーをすべて `removeEventListener` する。その後、引数 `playbackId` をクロージャに束縛したリスナー群（`loadstart`, `loadedmetadata`, `playing`, `canplay`, `waiting`, `seeking`, `seeked`, `stalled`, `error`）を `addEventListener` で登録し、その解除関数を `this._videoElementCleanup` に保存する。
   - すべてのリスナー先頭で `if (!this.isActivePlayback(playbackId)) return;` を実行することで、DOM が再利用されても旧動画の遅延イベントや解放時 `emptied` / `abort` / `error` が新世代へ到達することを物理的に遮断する。
3. **`play()` Promise reject 分岐**:
   - `!isActivePlayback(playbackId)`: 無視（高速切替・閉鎖済み）。
   - `err?.name === "AbortError"`: 中断（高速切替・閉鎖・シーク中断）とみなし、`autoplay_blocked` / `error` へ遷移させず `logPlayerLoad("debug", "PlayAborted", ...)` のみ記録。
   - `err?.name === "NotAllowedError"`: `clearSlowLoadTimer()`, `isSlowLoading = false`, `playerLoadState = "autoplay_blocked"` へ遷移し、`logPlayerLoad("warn", "AutoplayBlocked", ...)` を出力。
   - その他 reject（`DT-10`）: 既に `playbackError` が設定済みなら現状維持。`player.error` が存在する場合は `@error` リスナーの調査フローへ委ねる。`!player.error` の場合（ブラウザ再生制約や未知 reject による無限スピナー化を防止するため）は `clearSlowLoadTimer()`, `isSlowLoading = false` のうえ、形式非対応系（`NotSupportedError`）であれば一般エラーオーバーレイへ、それ以外は `autoplay_blocked`（手動「▶ 再生する」ボタン）へ確定遷移させて回復導線を保証する。

### Decision 3: `waiting` / `seeking` / `stalled` / `seeked` / `canplay` および 5 秒タイマーの精密制御

- `loadstart`: `playerLoadState` が `"idle"` または未確定の場合のみ `"loading"` を維持し、すでに `"error"` / `"checking_error"` / `"autoplay_blocked"` の場合は上書きしない。
- `loadedmetadata`: `resumeTimeSeconds > 0` かつ `Number.isFinite(player.duration)` かつ `resumeTimeSeconds < player.duration` なら `player.currentTime = resumeTimeSeconds` を適用し、`resumeTimeSeconds = 0` を消費する（失敗時も握りつぶさず `logPlayerLoad("debug", ...)`）。
- `waiting` / `seeking` / `stalled`:
  - `playerLoadState === "playing"` または `"buffering"` の場合のみ処理する（`loading` 中はサムネイル背景維持のため上書きしない）。
  - `stalled` の場合はさらに `!player.paused && player.readyState < 3` を満たす場合（実際にバッファ枯渇して停止しているとき）のみ `"buffering"` へ遷移させ、バッファ十分な場合は `logPlayerLoad("debug", "IgnoredHarmlessStalled", ...)` のみ記録する。
  - `"buffering"` へ遷移した際、既存タイマーが未稼働であれば `startSlowLoadTimer(playbackId)` を開始する。
- `playing`: `!isActivePlayback(playbackId) || this.playbackError` なら無視。`clearSlowLoadTimer()`, `isSlowLoading = false`, `hasStartedPlayback = true`, `playerLoadState = "playing"`。
- `canplay`:
  - `playerLoadState === "buffering"` の場合: `player.paused === true`（一時停止中シーク完了）または `player.readyState >= 3` なら `clearSlowLoadTimer()`, `isSlowLoading = false`, `playerLoadState = "playing"`。
  - `playerLoadState === "loading"` の場合: `!player.paused && player.readyState >= 3` なら `clearSlowLoadTimer()`, `isSlowLoading = false`, `hasStartedPlayback = true`, `playerLoadState = "playing"`。
- `seeked`: `playerLoadState === "buffering"` の場合、`paused` を問わず `clearSlowLoadTimer()`, `isSlowLoading = false`, `playerLoadState = "playing"`。
- **5 秒遅延タイマー (`startSlowLoadTimer`)**:
  - 発火時、`!isActivePlayback(playbackId) || this.playbackError` なら無視。
  - `playerLoadState` が `"loading"` でも `"buffering"` でもないなら無視。
  - `typeof document !== "undefined" && document.hidden === true` の場合はバックグラウンド誤検知を防ぐため直ちに `isSlowLoading = true` にせず、`visibilitychange` 復元または次回監視でフォアグラウンド状態を確認して判定する。
  - 自己修復補正: `player.readyState >= 3 && !player.paused` であればイベント取りこぼしとみなし `playerLoadState = "playing"` へ補正。
  - `playerLoadState === "loading" && player.readyState >= 3 && player.paused`（読み込み完了後にブラウザが再生停止したまま進まない状態）であれば `playerLoadState = "autoplay_blocked"` へ遷移して手動「▶ 再生する」ボタンを提示する。
  - 上記以外（`readyState < 3` 等の実停滞）であれば `isSlowLoading = true` とし、`logPlayerLoad("warn", "SlowLoadingThresholdReached", ...)` を出力する。

### Decision 4: `@error` 確認中状態（`checking_error`）・単一タイムアウト・外部キャンセル・一般エラー統一

1. **空白ウィンドウ 0 ms 保証 (`checking_error`)**:
   - `handleVideoError(event, playbackId)` 突入直後（`isActivePlayback(playbackId)` かつ `!this.playbackError` 確認後）に、`clearSlowLoadTimer()`, `isSlowLoading = false`, `this.playerLoadState = "checking_error"` を設定する。UI は `checking_error` 中「再生状態を確認中...」スピナーを表示するため、調査 `fetch` 中に画面が真っ黒にならない。
   - 視聴開始後（`hasStartedPlayback === true`）のエラーかつ `player.currentTime > 0` であれば `this.resumeTimeSeconds = player.currentTime` を退避する。
2. **ボディ読み取り完了までの単一タイムアウト＋外部キャンセル (`errorCheckAbortController`)**:
   - 既存の `this.errorCheckAbortController?.abort()` を呼んだ上で新しい `const controller = new AbortController()` を保持する。
   - 5 秒のタイマー（`isTimeout` フラグ管理）が `fetch()` のヘッダー受信から `await res.text()` / `JSON.parse()` **完了後の `finally`** まで有効になる専用ヘルパー（または `fetchWithTimeout` 拡張／`fetchStreamDiagnostic`）を使用し、ヘッダー受信後のボディ送信途中ハングでも確実に 5 秒でタイムアウトさせる。
   - `closeVideoInternal()` / `playVideo()` / `retryPlayback()` 実行時には必ず `this.errorCheckAbortController?.abort()` を呼び、HTTP 接続プール（6 本上限）の枯渇を防止する。
3. **エラー分類と初心者向けメッセージ＋診断コード**:
   - HTTP 404 (`FILE_NOT_FOUND`): 既存の `playbackError = { isNotFound: true, ... }` を維持。
   - HTTP 422 (`FILE_NAME_TOO_LONG`): 既存の `playbackError = { isLongFilename: true, ... }` を維持。
   - その他（HTTP 5xx、ネットワーク切断、調査タイムアウト、`JSON.parse` 失敗、`stream` 自体は HTTP 200/206 だが `player.error.code` が `MEDIA_ERR_DECODE(3)` / `MEDIA_ERR_SRC_NOT_SUPPORTED(4)` 等）:
     - `mediaCode = player?.error?.code ?? 0` を判定し、`MEDIA_ERR_DECODE` / `MEDIA_ERR_SRC_NOT_SUPPORTED` の場合は `isUnrecoverableMedia: true` として「このブラウザで再生できない形式か、動画ファイルが破損している可能性があります。」と案内し、それ以外の通信・サーバー系は「サーバーまたは通信が不安定なため再生できませんでした。再読み込みするか、改善しない場合はしばらく時間をおいてお試しください。」を案内する。
     - 診断コード文字列（例: `HTTP 500` / `TIMEOUT` / `NETWORK_ERROR` / `MEDIA_ERR_DECODE` + `ID: ${targetVideoId}`）を `playbackError.diagnosticCode` に格納して一般エラーオーバーレイに表示する。
4. **`retryPlayback()` 連打ガードと再生位置保持**:
   - `if (!this.selectedVideo || this.isRetryingPlayback) return;` で連打多重実行を防止し、`this.isRetryingPlayback = true` とした上で `mountPlayerAndStart` 開始直後に解除する。
   - 初回ロード中（`!this.hasStartedPlayback`）のリトライ時は `resumeTimeSeconds = 0`、視聴開始後（`this.hasStartedPlayback`）のバッファリング／エラーリトライ時は退避または現在の `player.currentTime` を `resumeTimeSeconds` に保持し、**`POST /api/videos/{id}/access` は再送信しない**。
   - `mountPlayerAndStart` 内で `player.pause(); player.removeAttribute("src"); player.load();` の後に新 `src` を設定して `player.load(); player.play();` を実行する。

### Decision 5: UI 構造・Z-Index・アクセシビリティ・`data-testid`

1. **押下リアクション（一覧・統計モーダル）**:
   - PC グリッドカード、PC リストのサムネイル／タイトル、統計・おすすめモーダル行に対し、`active:scale-[0.98] transition-transform duration-150` 等の押下フィードバックを付与する。
2. **プレイヤーオーバーレイ群とキーボード操作**:
   - モーダル外枠（または `window` キーリスナー）で `selectedVideo !== null` 中の `@keydown.escape.window` により `closeVideo()` が動作するよう担保する。
   - `loading` / `checking_error` オーバーレイ（`data-testid="player-loading-overlay"`, `data-testid="player-loading-text"`, `data-testid="player-slow-reload-btn"`）:
     - `selectedVideo?.thumbnailPath && !thumbnailLoadFailed` のときのみサムネイル `<img>`（`@error="thumbnailLoadFailed = true"`）をぼかし背景表示し、それ以外は暗色グラデーション背景を表示する。
     - `checking_error` 中は「再生状態を確認中...」を表示する。
   - `buffering` インジケーター（`data-testid="player-buffering-indicator"`, `pointer-events-none`）:
     - 画面中央上部〜中央にコンパクトに配置し、モバイル `390px` 幅の `aspect-video` でも下部コントロールバー（下端約 44px）に重ならないよう上寄り・コンパクト（`mb-8` 等）に配置し、再読み込みボタンのみ `pointer-events-auto`。
   - `autoplay_blocked` オーバーレイ（`data-testid="player-autoplay-overlay"`, `data-testid="player-autoplay-btn"`）:
     - サムネイルぼかし背景（`@error` フォールバック付き）上に、「▶ 再生する」全体をクリック可能な単一 `<button aria-label="動画を再生する">` として配置。
   - 一般エラーオーバーレイ（`data-testid="player-generic-error-overlay"`, `data-testid="player-error-reload-btn"`, `data-testid="player-error-diagnostic"`）:
     - 平易な見出し「動画を再生できませんでした」、原因別対処案内、診断コード表示、「再読み込み」「プレイヤーを閉じる」ボタンを配置。

### Decision 6: 可観測性（構造化診断ログ `[playerLoad]`）

`logPlayerLoad(level, eventName, detail)` ヘルパーを用意し、既存 `handleVideoError` の `console.error` も含め `[playerLoad]` 形式へ統一する。出力フィールド：
`{ videoId, playbackId, fromState, toState, triggerEvent, elapsedMs, readyState, networkState, paused, currentTime, duration, bufferedEnd, mediaErrorCode, mediaErrorMessage, httpStatus, fetchErrorName, retryCount }`。

### Decision 7: SemVer 2.0.0 およびキャッシュバスター更新

- `src/TagBasedVideoManager/wwwroot/index.html` の `/app.js?v=6` を `/app.js?v=7` へ更新する。
- L2（Minor 変更）規約に従い、Apply 時に `src/TagBasedVideoManager/TagBasedVideoManager.fsproj` の `<Version>` を `0.4.0` → `0.5.0` に更新し、`VersionApiTests.fs` / `VersionE2ETests.fs` の期待値も合わせて更新する。

## Risks / Trade-offs

- **[Risk] ブラウザごとに `canplay` / `playing` / `waiting` / `seeked` の発火順や `readyState` が微妙に異なる**:
  - **Mitigation**: `playing` を主解除としつつ `canplay` / `seeked` およびタイマー発火時の `readyState >= 3 && !paused` 自己修復補正を実装する。
- **[Risk] モバイル実機や古いブラウザで `currentTime` 復元が `loadedmetadata` 時点で拒否される**:
  - **Mitigation**: `loadedmetadata` 内で `try { ... } catch` による安全適用と範囲チェック（`0 < resumeTimeSeconds < duration`）を行い、復元不能時は安全に先頭から再生を継続する。
- **[Risk] E2E テストでの 5 秒待機による不安定化**:
  - **Mitigation**: `slowLoadThresholdMs`（既定 `5000`）を定義し、既定値 `5000` の確認と短縮値による境界検証を分離して非フレーキーにする。
