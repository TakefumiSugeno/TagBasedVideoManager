# テスト計画書 (Test Plan): player-back-navigation

- **変更名**: `player-back-navigation`
- **適用規模レベル**: `L2`
- **変更種別**: `feat`（機能追加/変更・不具合解消）

---

## 1. カバレッジ目標と完了基準

| 指標                        | 目標値（全体 / 新規・変更差分） | 適用対象・備考                                                                    |
| :-------------------------- | :------------------------------ | :-------------------------------------------------------------------------------- |
| **C0（命令網羅 / Line）**   | **80%以上** / **90%以上**       | .NET 全体（Coverlet）＋`app.js` 新規ロジック（Playwright V8 CDP 行カバレッジ）    |
| **C1（分岐網羅 / Branch）** | **80%以上** / **85%以上**       | .NET 全体（Coverlet）＋`app.js` は §3 `DT-01`〜`DT-15` 全分岐の 1:1 実行監査      |
| **C2（複合条件網羅）**      | **100%**（対象ロジック）        | 下記「3. 複合条件デシジョンテーブル」`DT-01`〜`DT-15` 全組み合わせ                |
| **Scenario 網羅率**         | **100%**                        | `specs/video-library/spec.md` の全 10 `#### Scenario:`（Happy / Zero / Negative） |

- **カバレッジ計測方針（フロントエンド C0/C1 の明確化）**:
  - `src/TagBasedVideoManager/wwwroot/app.js` は .NET Coverlet 対象外であるため、`PlayerBackNavigationE2ETests.fs` の各 E2E テストで既存 `E2ETests.ParseAndAddCoverage`（V8 CDP `Profiler.startPreciseCoverage`）を組み込み、**C0（Line）** を自動集計する。
  - 既存の `E2ETests.GenerateFrontendCoverageReport` は Line 単位集計のため、フロントエンド **C1（分岐網羅）** は「§3 の `DT-01`〜`DT-15` および全例外・ガード節の真偽双方に対応する E2E ケース（`E2E-01`〜`E2E-14`）が 100% Pass していること」を完了基準として監査する。
- **モック・障害注入境界方針**:
  - **実物を使用する範囲（原則）**: Kestrel Web サーバー、SQLite データベース、Playwright 実ブラウザ（Chromium）の `window.history` / `popstate` / `<video>` DOM・Alpine.js コンポーネント一式。遷移元ページは同一テストサーバー上の別ルート（例: `/api/version` またはテスト用静的 HTML）から `/` へ通常遷移して構築し、実ブラウザ履歴スタック（`history.length >= 2`）を生成する。
  - **許容する決定論的障害注入（Fault Injection）境界**:
    1. `E2E-06`（高速再タップ / 即再閉鎖）: `window.history.back` を 120ms 遅延後に**本物の `history.back` を実行する**ラッパーで一時的にラップし、`closing_back` 期間を非フレーキーに再現しつつ実 `popstate` を通して検証する。
    2. `E2E-09`（History API 例外）: `window.history.pushState` / `replaceState` / `back` の 3 API それぞれで `DOMException("SecurityError")` を送出するよう注入し、全 3 経路のフォールバックと構造化 `console.warn` を検証する。
    3. `E2E-10`（500ms タイマー回復＋遅延 Zombie `popstate`）: `window.history.back` を 700ms 遅延後に**本物の `history.back` を実行する**ラッパーでラップし、500ms タイマー満了 → 新動画オープン → 700ms 時点の本物の遅延 `popstate` 到着でも新動画が閉じず保護されることを検証する。
    4. `E2E-11`（`handleVideoError` 通信ハング競合）: Playwright `page.RouteAsync("**/api/videos/*/stream", ...)` で 404/遅延応答を注入し、待機中のブラウザバック→別動画再生で旧エラーオーバーレイ・トーストが割り込まないことを検証する。
  - **内部実装非結合の原則**: E2E テストは原則として DOM・URL・`window.history.state`・`<video>` 状態・コンソールログ等の外部観測可能な振る舞いを検証し、未実装の内部プライベート変数名に密結合させない。

---

## 2. シナリオ・トレーサビリティマトリクス

| Spec Capability / Requirement                               | Scenario 名                                                                                                | 対応機能グループ                        | Viewport / テストレベル                         | ケースID・検証観点の要約（1行）                                                                                                                                                                                                                 |
| :---------------------------------------------------------- | :--------------------------------------------------------------------------------------------------------- | :-------------------------------------- | :---------------------------------------------- | :---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `video-library` / ブラウザ履歴連動と戻る操作による閉鎖      | 動画プレイヤー表示中のブラウザバックでアプリ退出を防ぎ一覧にとどまる                                       | Group 1: 状態機械と基本履歴連動         | Mobile (`390x844`) & Desktop (`1280x800`) / E2E | `E2E-01`: 遷移元→一覧→再生（エラーオーバーレイ表示中含む）→`GoBackAsync()` 1回で URL 不変・動画停止・エラークリア・一覧維持を確認（`DT-04`, `DT-09`）                                                                                           |
| `video-library` / ブラウザ履歴連動と戻る操作による閉鎖      | 動画プレイヤー表示中のブラウザバックでアプリ退出を防ぎ一覧にとどまる（統計モーダル起点）                   | Group 1: 状態機械と基本履歴連動         | Desktop (`1280x800`) / E2E                      | `E2E-12`: 統計・おすすめモーダルから動画再生→`GoBackAsync()` 1回で統計モーダルへ復帰せず一覧にとどまることを確認（`DT-04`, `DT-09`）                                                                                                            |
| `video-library` / ブラウザ履歴連動と戻る操作による閉鎖      | 連続視聴や動画ダブルクリック後も 1 回の戻る操作で動画一覧へ戻る                                            | Group 1: 状態機械と基本履歴連動         | Mobile & Desktop / E2E                          | `E2E-02`: 動画1→次(2)→次(3)→前(2)の連続視聴、および動画カード高速ダブルクリック後に 1 回の `GoBackAsync()` で一覧へ戻ることを確認（`DT-10`, `DT-04`）                                                                                           |
| `video-library` / ブラウザ履歴連動と戻る操作による閉鎖      | 全 UI 閉鎖経路で閉じた後に一覧で戻る操作をすると空振りせず通常遷移する                                     | Group 1: 状態機械と基本履歴連動         | Mobile & Desktop / E2E                          | `E2E-03`: 閉じるボタン（`∨`/`×`）・背景クリック・404 エラー閉じるボタン・404「今すぐスキャン同期を実行」各経路で閉じた後（スキャン継続含む）、1 回の `GoBackAsync()` で遷移元ページへ戻ることを確認（`DT-13`, `DT-03`）                         |
| `video-library` / ブラウザ履歴連動と戻る操作による閉鎖      | 全 UI 閉鎖経路で閉じた後に一覧で戻る操作をすると空振りせず通常遷移する（直接起動 `history.length === 1`）  | Group 1: 状態機械と基本履歴連動         | Mobile (`390x844`) / E2E                        | `E2E-13`: 新規コンテキストで `/` を直接起動（遷移元なし）→動画再生→UI 閉鎖後にアプリ一覧にとどまりエラーや離脱が起きないことを確認（`DT-09`, `DT-13`, `DT-03`）                                                                                 |
| `video-library` / ブラウザ履歴連動と戻る操作による閉鎖      | 閉じる操作を連打しても過剰にブラウザバックしない                                                           | Group 1: 状態機械と基本履歴連動         | Desktop (`1280x800`) / E2E                      | `E2E-14`: 閉じるボタンを短時間に 3 回連打しても `history.back()` は 1 回のみで遷移元ページへ強制離脱せず一覧にとどまることを確認（`DT-12`, `DT-13`）                                                                                            |
| `video-library` / ブラウザ履歴連動と戻る操作による閉鎖      | プレイヤー非表示時のブラウザバックは通常遷移を妨げない                                                     | Group 1: 状態機械と基本履歴連動         | Desktop (`1280x800`) / E2E                      | `E2E-04`: 動画一覧（通常および 0 件 Zero-State）でプレイヤー未表示のまま `GoBackAsync()` すると遷移元ページへ戻ることを確認（`DT-06`）                                                                                                          |
| `video-library` / ブラウザ履歴連動と戻る操作による閉鎖      | プレイヤー以外のモーダルやシートは履歴制御の対象外とする                                                   | Group 1: 状態機械と基本履歴連動         | Mobile & Desktop / E2E                          | `E2E-05`: 表示設定シート・タグ階層ブラウザ・統計モーダル開閉前後で `history.length` が増えず `videoPlayerOpen` が付与されないことを確認（`DT-08` 境界含む）                                                                                     |
| `video-library` / エッジケースおよび競合保護                | 閉鎖直後の高速再タップおよび即再閉鎖でも状態が破綻しない                                                   | Group 2: エッジケース・障害耐性・SemVer | Mobile (`390x844`) / E2E                        | `E2E-06`: 120ms 遅延 `history.back` ラップ下で (a)閉鎖→即別動画タップ→遅延 `popstate` 到着でも閉じず次の `GoBackAsync()` で閉じる（`DT-11`, `DT-02`）、(b)閉鎖→即別動画タップ→`popstate` 前に即再閉鎖しても過剰バックしない（`DT-14`, `DT-03`） |
| `video-library` / エッジケースおよび競合保護                | プレイヤー表示中のページリロード後に履歴が二重積みされない                                                 | Group 2: エッジケース・障害耐性・SemVer | Desktop (`1280x800`) / E2E                      | `E2E-07`: プレイヤー表示中に `ReloadAsync()` 後、`history.state.videoPlayerOpen` がクリーンアップされ、再再生後の 1 回バックで閉じることを確認                                                                                                  |
| `video-library` / エッジケースおよび競合保護                | プレイヤー閉鎖後のブラウザ進む操作で動画が自動再再生されない                                               | Group 2: エッジケース・障害耐性・SemVer | Desktop (`1280x800`) / E2E                      | `E2E-08`: プレイヤー閉鎖後に `GoForwardAsync()` してもプレイヤーが自動再再生されず一覧維持＋`videoPlayerOpen` がクリーンアップされることを確認（`DT-05`）                                                                                       |
| `video-library` / エッジケースおよび競合保護                | History API 例外やイベント遅延・エラー調査通信ハング時でも再生と閉鎖が継続できる（API 例外）               | Group 2: エッジケース・障害耐性・SemVer | Desktop (`1280x800`) / E2E                      | `E2E-09`: `pushState` / `replaceState` / `back` 各 API で `SecurityError` を注入しても再生・UI 閉鎖が継続でき、構造化 `console.warn` が出力されることを確認（`DT-15`）                                                                          |
| `video-library` / エッジケースおよび競合保護                | History API 例外やイベント遅延・エラー調査通信ハング時でも再生と閉鎖が継続できる（遅延 Zombie `popstate`） | Group 2: エッジケース・障害耐性・SemVer | Desktop (`1280x800`) / E2E                      | `E2E-10`: 700ms 遅延 `history.back` で 500ms タイマー回復＋警告ログ出力→別動画オープン→700ms の遅延 `popstate` が破棄され新動画が閉じず次の本物バック 1 回で閉じることを確認（`DT-01`, `DT-07`）                                                |
| `video-library` / エッジケースおよび競合保護                | History API 例外やイベント遅延・エラー調査通信ハング時でも再生と閉鎖が継続できる（エラー調査通信ハング）   | Group 2: エッジケース・障害耐性・SemVer | Desktop (`1280x800`) / E2E                      | `E2E-11`: 動画1の `/stream` 404 応答を遅延させた最中にブラウザバックで閉じて正常動画2を再生しても、旧動画1のエラーオーバーレイ／トーストが割り込まないことを確認                                                                                |
| `application-versioning` / セマンティックバージョニング整合 | Web アプリ Minor バージョン `0.4.0` 返却・表示整合                                                         | Group 2: エッジケース・障害耐性・SemVer | Int / E2E                                       | `IT-VER-01` / `E2E-VER-01`: `VersionApiTests.fs` と `VersionE2ETests.fs` が `0.4.0` / `v0.4.0` で全 Pass し、`index.html` の `/app.js?v=6` が配信されることを確認                                                                               |

---

## 3. 複合条件デシジョンテーブル（C2 / MC/DC 網羅）

### 対象ロジック 1: `handlePopState(event)` 状態遷移判定

| ケースID | 条件1: `staleBackCount > 0` | 条件2: `playerHistoryState` | 条件3: `reopenPendingAfterBack` | 条件4: `event.state?.videoPlayerOpen === true` | 期待される判定結果・アクション（対応ケース）                                                                                                                           |
| :------- | :-------------------------: | :-------------------------: | :-----------------------------: | :--------------------------------------------: | :--------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `DT-01`  |             `T`             |           `open`            |                -                |                       -                        | `staleBackCount--`、警告ログ出力。プレイヤーは閉じず、`history.state?.videoPlayerToken !== activePlayerToken` なら `pushPlayerHistoryState()` で履歴再保護（`E2E-10`） |
| `DT-02`  |             `F`             |       `closing_back`        |               `T`               |                       -                        | `clearPendingBackTimer()`、`reopenPendingAfterBack = false`、プレイヤーを閉じずに `pushPlayerHistoryState()` で `open` へ遷移（`E2E-06`）                              |
| `DT-03`  |             `F`             |       `closing_back`        |               `F`               |                       -                        | `clearPendingBackTimer()`、`playerHistoryState = "idle"` へ遷移（`E2E-03`, `E2E-06`, `E2E-13`）                                                                        |
| `DT-04`  |             `F`             |           `open`            |                -                |                       -                        | `closeVideoInternal()` 実行、`playerHistoryState = "idle"`, `activePlayerToken = null` へ遷移（`E2E-01`, `E2E-02`, `E2E-12`）                                          |
| `DT-05`  |             `F`             |           `idle`            |                -                |                      `T`                       | 自動再再生せず一覧維持、`history.replaceState` でプレイヤー用キー除去＋デバッグログ（`E2E-08`）                                                                        |
| `DT-06`  |             `F`             |           `idle`            |                -                |                      `F`                       | 何もしない（通常のブラウザ履歴遷移を妨げない）（`E2E-04`）                                                                                                             |
| `DT-07`  |             `T`             |           `idle`            |                -                |                       -                        | `staleBackCount--`、警告ログ出力。プレイヤー非表示のまま何もしない（`E2E-10`）                                                                                         |

### 対象ロジック 2: `playVideo(video)` 履歴操作判定

| ケースID | 条件1: `video != null` | 条件2: `playerHistoryState` | 期待される判定結果・アクション（対応ケース）                                                                  |
| :------- | :--------------------: | :-------------------------: | :------------------------------------------------------------------------------------------------------------ |
| `DT-08`  |          `F`           |              -              | 何もしない（早期リターン）（`E2E-05` の非動画操作境界＋単体ガード確認）                                       |
| `DT-09`  |          `T`           |           `idle`            | 再生開始＋`pushPlayerHistoryState()` で 1 段積み `open` へ遷移（`E2E-01`, `E2E-12`, `E2E-13`）                |
| `DT-10`  |          `T`           |           `open`            | 再生動画のみ切替（`pushState` しない、`open` 維持）（`E2E-02`）                                               |
| `DT-11`  |          `T`           |       `closing_back`        | 再生開始＋`reopenPendingAfterBack = true`（`pushState` は `popstate` 到着またはタイマーまで保留）（`E2E-06`） |

### 対象ロジック 3: `closeVideo()` UI クローズ時履歴消化判定

| ケースID | 条件1: `selectedVideo !== null` | 条件2: `playerHistoryState` | 期待される判定結果・アクション（対応ケース）                                                                                                  |
| :------- | :-----------------------------: | :-------------------------: | :-------------------------------------------------------------------------------------------------------------------------------------------- |
| `DT-12`  |               `F`               |              -              | 何もしない（閉じる連打時の重複 `history.back()` を防止）（`E2E-14`）                                                                          |
| `DT-13`  |               `T`               |           `open`            | `closeVideoInternal()` 実行後、`closing_back` へ遷移＋500ms フォールバックタイマー開始＋`history.back()` 発行（`E2E-03`, `E2E-13`, `E2E-14`） |
| `DT-14`  |               `T`               |       `closing_back`        | `closeVideoInternal()` 実行＋`reopenPendingAfterBack = false`（重複 `history.back()` せず既存タイマーを維持）（`E2E-06`）                     |
| `DT-15`  |               `T`               |           `idle`            | `closeVideoInternal()` のみ実行（`history.back()` は発行しない）（`E2E-09`）                                                                  |
