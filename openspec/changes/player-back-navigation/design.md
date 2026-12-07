# Design: player-back-navigation

## Context

背景・動機および受け入れ基準は [proposal.md](proposal.md)、外部観測可能な振る舞いは [specs/video-library/spec.md](specs/video-library/spec.md) を参照。

現在のフロントエンド（`src/TagBasedVideoManager/wwwroot/app.js`）では、動画プレイヤーモーダルの表示状態を `selectedVideo` のみで管理しており、`window.history` および `popstate` イベントは一切使用していない。プレイヤーを開く全経路は `playVideo(video)` に、閉じる全経路は `closeVideo()`（およびそのラッパー `closePlayer()`）に集約されているため、これらを単一の状態管理ポイントとして History API 連携を組み込むことができる。

また、`src/TagBasedVideoManager/wwwroot/index.html` L52 では `/app.js?v=5` のキャッシュバスターを使用しており、モバイルブラウザのキャッシュ残留を防ぐため本変更に合わせて `?v=6` へ更新する。

## Goals / Non-Goals

**Goals:**

- モバイル・PC 共通で動画プレイヤー表示中のブラウザバック（`popstate`）によりプレイヤーを閉じ、アプリ退出を防止する。
- UI 閉鎖直後の高速再タップ、閉じる連打、動画ダブルクリック、および `popstate` 遅延／未発火（フォールバックタイマー後の遅延 Zombie `popstate` を含む）を世代トークン付き状態機械で決定的に処理する。
- ページリロード時の残存状態クリーンアップ、「進む」操作時の自動再再生抑止、および `handleVideoError` 通信ハング中のブラウザバック競合防止を保証する。
- 既存のプレイヤー機能（連続視聴・エラーオーバーレイ・お気に入り・再生回数カウント・404 スキャン同期）を一切劣化させない。

**Non-Goals:**

- 動画プレイヤー以外のモーダル／シートの履歴対応・復元。
- URL クエリ／ハッシュを用いたルーティングやディープリンク復元。
- バックエンド API・データベーススキーマの変更。
- HTML5 `<video>` ネイティブ全画面（Fullscreen API）中の戻る操作の独自ハンドリング。

## Decisions

### Decision 1: 世代トークン＋フォールバックタイマーを備えた 3 状態機械で管理する

`app.js` の Alpine コンポーネント内に以下の状態フィールドを導入し、History API の操作を専用ヘルパー群に集約する。

- `playerHistoryState`: `"idle" | "open" | "closing_back"`
- `playerTokenSeq`: `number`（単調増加シーケンス。初期値 `0`）
- `activePlayerToken`: `number | null`（現在表示中プレイヤーに対応する履歴トークン）
- `reopenPendingAfterBack`: `boolean`（`closing_back` 中に新規動画オープンが要求されたフラグ）
- `pendingBackTimerId`: `number | null`（`closing_back` 滞留防止用 500ms フォールバックタイマー ID）
- `staleBackCount`: `number`（フォールバックタイマー満了後に未着のまま残った `history.back()` 件数。遅延到着した Zombie `popstate` を識別・破棄するために使用）

```text
+-----------------------------------------------------------------------------+
|            PLAYER HISTORY STATE MACHINE (with Token & Timer)                |
+-----------------------------------------------------------------------------+

  [idle] (selectedVideo = null, activePlayerToken = null)
    |
    | playVideo(v) [初回オープン]
    |   -> pushPlayerHistoryState()  // token = ++playerTokenSeq
    |   -> state = "open", activePlayerToken = token
    v
  [open] (selectedVideo = v, activePlayerToken = T)
    |
    |-- playVideo(v2) [連続視聴 / 動画ダブルクリック]
    |     -> selectedVideo = v2 のみ (pushState しない) -------------> [open]
    |
    |-- popstate:
    |     (a) staleBackCount > 0 (遅延 Zombie popstate):
    |           -> staleBackCount--, warn ログ出力
    |           -> プレイヤーは閉じない。
    |              history.state?.videoPlayerToken !== activePlayerToken なら
    |              pushPlayerHistoryState() で履歴エントリを再保護 -> [open]
    |     (b) 通常ブラウザバック (staleBackCount === 0):
    |           -> closeVideoInternal() (動画停止・src解放・errorクリア)
    |           -> state = "idle", activePlayerToken = null ---------> [idle]
    |
    |-- closeVideo() / closePlayer() [全 UI 閉鎖経路]
          -> closeVideoInternal()
          -> state = "closing_back", activePlayerToken = null
          -> reopenPendingAfterBack = false
          -> startPendingBackTimer() (500ms)
          -> history.back()
          v
  [closing_back] (非同期 popstate 到着待ち / pendingBackTimerId 稼働中)
    |
    |-- popstate 到着 (reopenPendingAfterBack === false):
    |     -> clearPendingBackTimer()
    |     -> state = "idle" -----------------------------------------> [idle]
    |
    |-- popstate 到着前に playVideo(v2) [高速再タップ]:
    |     -> selectedVideo = v2 (UI は即座に開く)
    |     -> reopenPendingAfterBack = true (pushState は保留)
    |     -> 遅延 popstate 到着時:
    |          clearPendingBackTimer(), reopenPendingAfterBack = false
    |          closeVideoInternal() は呼ばず pushPlayerHistoryState()
    |          -> state = "open", activePlayerToken = 新token -------> [open]
    |
    |-- popstate 到着前に再び closeVideo() [連打 / 高速再タップ後の即再閉鎖]:
    |     -> selectedVideo !== null なら closeVideoInternal()
    |     -> reopenPendingAfterBack = false (重複 history.back() しない、
    |        既存 pendingBackTimerId は維持し到着予定の popstate に委ねる)
    |
    |-- 500ms フォールバックタイマー満了 (popstate 未着):
          -> pendingBackTimerId = null, staleBackCount++, warn ログ出力
          -> reopenPendingAfterBack === true:
               reopenPendingAfterBack = false
               pushPlayerHistoryState() -> state = "open" -----------> [open]
          -> reopenPendingAfterBack === false:
               state = "idle" ---------------------------------------> [idle]
```

- **選定理由**:
  - 単なる `boolean` フラグでは高速再タップ時にブラウザキュー順の競合が発生する。
  - さらに、500ms フォールバックタイマー満了後に元の `history.back()` 由来の遅延 `popstate`（Zombie `popstate`）が到着すると、回復後に開いた新動画が誤閉鎖される恐れがある。`staleBackCount` と `videoPlayerToken` の照合を導入することで、遅延 `popstate` を安全に破棄し、必要に応じて新動画の履歴エントリも再保護できる。
- **検討した代替案**:
  - _代替案 A: `boolean` フラグのみで制御_: 高速再タップ・遅延 `popstate` の競合を防げないため不採用。
  - _代替案 B: `closeVideo()` で UI を閉じず `history.back()` のみ呼び、`popstate` で閉じる_: `history.back()` 遅延や履歴制限環境で閉じるボタンが反応しないリスクがあるため不採用。

### Decision 2: `history.state` の安全な保持（プレーンオブジェクト判定）

- `getSafeHistoryState()` ヘルパーを設け、`window.history.state` が `null` でなく `typeof === "object"` かつ `!Array.isArray(...)` のプレーンオブジェクトである場合のみスプレッドコピーする。文字列・数値・配列等の非プレーンオブジェクトが格納されていた場合は `{}` をベースにする。
- プレイヤー用エントリ追加時は `{ ...getSafeHistoryState(), videoPlayerOpen: true, videoPlayerToken: token }` を `history.pushState(state, "")`（第 3 引数 URL 省略）で積む。
- クリーンアップ時は `videoPlayerOpen` / `videoPlayerToken` キーを除外したオブジェクトで `history.replaceState(cleanedState, "")` を呼び出す。

### Decision 3: リロード時および「進む」操作時は `history.replaceState` でクリーンアップする

- **リロード時（`init()`）**: `window.history.state?.videoPlayerOpen === true` の場合、`history.replaceState` でプレイヤー用キーを除去する。
  - _代替案_: `init()` で `history.back()` を呼ぶ案は、タブ複製や直接リロード時に意図せず前ページへ離脱するリスクがあるため不採用。安全側優先のためリロード前の同一ページ履歴 1 段自体は残存する制約を受け入れる。
- **「進む」操作時（`popstate` で `playerHistoryState === "idle"` かつ `staleBackCount === 0` かつ `event.state?.videoPlayerOpen === true`）**: 動画を自動再再生せず一覧表示を維持し、`history.replaceState` でプレイヤー用キーを除去してデバッグログを出力する。

### Decision 4: 責務分離・リソース解放・競合防止・可観測性

- **責務分離と安全なメディア解放**:
  - `closeVideoInternal()`: DOM の `<video id="mainPlayer">` に対して `player.pause(); player.removeAttribute("src"); player.load();` を実行し（`player.src = ""` は HTML 仕様上ドキュメント URL へ解決され不要リクエスト・`@error` を誘発するため回避）、`this.selectedVideo = null; this.playbackError = null;` を設定する。
  - `closeVideo()` / `closePlayer()`: UI 操作の単一エントリーポイント。`!this.selectedVideo` の場合は即座に no-op として多重 `history.back()` を防止する。
  - `handlePopState(event)`: `init()` で `window.addEventListener("popstate", ...)` を 1 回のみ登録（`_initialized` ガード済み）。
- **`handleVideoError()` ハング競合対策**:
  - `handleVideoError(event)` は先頭で `const targetVideoId = this.selectedVideo.id;` をキャプチャし、`AbortController` による 5 秒タイムアウト付き `fetch` を使用する。
  - 非同期応答後および `catch` 節の双方で `if (!this.selectedVideo || this.selectedVideo.id !== targetVideoId) return;` を検査し、通信ハング中にブラウザバックで閉じた・別動画へ切り替えた後に旧動画のエラーオーバーレイや幽霊トーストが割り込むバグを防止する。
- **History API 例外フォールバックと構造化診断ログ**:
  - `typeof window === "undefined" || !window.history` では History API 呼び出しをスキップし、通常モーダルとして動作させる。
  - `pushState` / `replaceState` / `back` が例外（`SecurityError` 等）を送出した場合は握りつぶさず、`console.warn("[playerHistory] History API failed", { action, state, reopenPending, videoId, historyLength, error })` を出力し、タイマーをクリアして `playerHistoryState = "idle"`, `activePlayerToken = null` へ安全フォールバックする。
  - 500ms フォールバックタイマー発火時は `console.warn("[playerHistory] Fallback timer fired before popstate", { reopenPending, staleBackCount, videoId })` を出力する。
  - 遅延 Zombie `popstate` 破棄時は `console.warn("[playerHistory] Ignored stale popstate", { state, activeToken, eventToken })` を出力する。
  - 「進む」自動再再生抑止時は `console.debug("[playerHistory] Suppressed forward auto-replay", { eventToken })` を出力する。

### Decision 5: キャッシュバスターおよび SemVer 2.0.0 更新

- `src/TagBasedVideoManager/wwwroot/index.html` L52 の `<script src="/app.js?v=5"></script>` を `/app.js?v=6` へ更新し、デプロイ後のモバイルブラウザ旧キャッシュ残存を防止する。
- L2（Minor 変更）規約に従い、`src/TagBasedVideoManager/TagBasedVideoManager.fsproj` の `<Version>` を `0.3.0` → `0.4.0` に更新する。
- 既存のバージョンテスト（`test/TagBasedVideoManager.Tests/Integration/VersionApiTests.fs` および `test/TagBasedVideoManager.Tests/E2E/VersionE2ETests.fs`）の期待値を `"0.4.0"` / `"v0.4.0"` に更新し整合を保つ。

## Risks / Trade-offs

- **[Risk] リロード後・進む抑止後の 1 段分の同一ページ履歴残存**: `replaceState` 方式ではフラグは消えるが同一ページ履歴 1 段自体は残る → **Mitigation**: 意図せぬ前ページ離脱より安全側を優先する仕様として `specs/video-library/spec.md` に明記し、再再生時の二重積み・誤閉鎖は確実に防止する。
- **[Risk] `popstate` 遅延・未発火とタイマー回復後の Zombie `popstate`**: 一部環境で `history.back()` 後の `popstate` が 500ms 超に遅延する場合がある → **Mitigation**: `staleBackCount` と `videoPlayerToken` の照合で遅延 `popstate` を破棄し、現在開いている新動画の履歴を保護しつつ警告ログで観測可能にする。
- **[Risk] `closePlayer(); triggerScan();` の同時実行**: 404 エラーオーバーレイの「今すぐスキャン同期を実行」ボタンは `closePlayer()` 直後に `triggerScan()` を呼ぶ → **Mitigation**: `history.back()` は同一ページ内の state 遷移（URL 不変・リロードなし）であるため `triggerScan()` の fetch は中断されず、E2E テストでも実検証する。
