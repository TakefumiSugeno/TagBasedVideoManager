# レビュー履歴: video-player-loading-feedback

---

# Cycle 1: User Reviewer（propose / §1, §4）

- **日時**: 2026-12-26
- **フェーズ**: propose
- **タスク**: 対象外（Propose フェーズ）
- **レビュアー**: user
- **使用プロトコル**: openspec/templates/checklist_propose.md（§1. 仕様書のブラインド比較レビュー、§4. UIモックの初心者ペルソナ検証）
- **対象成果物**: `openspec/changes/video-player-loading-feedback/proposal.md`, `openspec/changes/video-player-loading-feedback/specs/video-library/spec.md`, `openspec/changes/video-player-loading-feedback/mockup.html`

---

## 1. 挑戦的設問への回答（担当セクションのみ）

### 設問1（§1-1）: 異常系・境界条件の先出し突合（ブラインド比較レビュー）

- **確認内容・回答**:
  `specs/video-library/spec.md` を開く前に `proposal.md` のみから以下の5点をゼロベース予測し、その後に `spec.md` と突合した。

  1. **高速連打・連続切替・閉鎖競合と、再読み込み連打・再生位置保持の境界**: 視聴途中・シーク中のバッファリングで5秒超過して「再読み込み」した際に再生位置（`currentTime`）が `0:00` に戻ってしまう問題、再読み込み連打・2回目以降の5秒超過、通過動画のアクセス扱い。
  2. **サムネイル破損・プレイリスト境界・フルスクリーン時の不可視リスク**: `thumbnailPath` 非 null だが画像取得 404/破損時のフォールバック、`<video>` 単体フルスクリーン時にオーバーレイが隠れる制約・方針。
  3. **初期ロードと `waiting` / `seeking` / `stalled` の衝突、`stalled` 放置、バックグラウンドタブの誤検知**: 再生継続中の `stalled` による永続スピナー、初期 `loading` 中に `buffering` へ上書きされる競合、タブ非表示時のタイマー扱い。
  4. **一般エラー原因別の対処差、エラー解析 fetch の失敗・ハング・真っ黒待機**: 解析リクエスト実行中の無反応（真っ黒待機）防止、同リクエスト失敗・タイムアウト・非 JSON 応答のフォールバック、旧動画解析応答の世代ガード、コーデック非対応/破損等リトライ不能エラー時の案内。
  5. **自動再生ブロックからの再失敗、背景視認性、キーボード操作**: 「再生する」押下後の再失敗遷移、待機画面のサムネイル背景、キーボード操作（`Esc` 等）。

- **確認根拠**: `openspec/changes/video-player-loading-feedback/proposal.md`、`openspec/changes/video-player-loading-feedback/specs/video-library/spec.md`

### 設問2（§1-2）: 都合の良い前提（暗黙の仮定）の告発

- **確認内容・回答**:
  1. サムネイルパスが DB にあれば画像も必ず取得できる前提（404/破損フォールバック欠落）。
  2. `stalled` 後に必ず `playing`/`seeked`/`canplay` が届く前提。
  3. `@error` 後の解析リクエストが必ず即座に成功し JSON を返す前提。
  4. エラーは「再読み込み」を押せば直る前提（非対応コーデック・破損の案内欠落）。
  5. 5 秒閾値や自動リトライ禁止等の設計意図（Why）が `spec.md` に不足。

- **確認根拠**: `openspec/changes/video-player-loading-feedback/specs/video-library/spec.md`

### 設問3（§4-1）: UIモックの Zero-State（初期状態）の手抜き告発

- **確認内容・回答**:
  `mockup.html` に Zero-State 切替はあるが、初回0件と検索・絞り込み0件の回復導線が分離されていない点、および対象導線（統計・おすすめモーダル、リスト表示）の押下リアクションがモック未収録である点を確認。
- **確認根拠**: `openspec/changes/video-player-loading-feedback/mockup.html`、`openspec/changes/video-player-loading-feedback/proposal.md`

### 設問4（§4-2）: UIモックの Error-State（エラー時）の回復導線と操作性検証

- **確認内容・回答**:
  1. 既存 404 オーバーレイに対象ファイルパス表示が欠落。
  2. HTTP 422 オーバーレイと赤色トースト通知がモック未収録。
  3. 一般エラー文言が技術寄りかつリトライ不能エラーの逃げ道不足。
  4. `autoplay_blocked` でサムネイル背景欠落と「再生する」テキストのタップ領域外配置。
  5. モバイル (390px) プレビューで Tailwind `md:` が誤作動し縦画面検証不能。
  6. サムネイル背景 `<img>` に `@error` フォールバック欠落。

- **確認根拠**: `openspec/changes/video-player-loading-feedback/mockup.html`、`openspec/changes/video-player-loading-feedback/specs/video-library/spec.md`

---

## 2. Adversarial QA（破壊テスト実行結果）

対象外（Propose フェーズ）

---

## 3. 指摘事項

### 指摘1: バッファリング中の「再読み込み」先頭リセット仕様および `stalled`/状態遷移ガードの未定義

- **内容**: 視聴途中・シーク中の再読み込みでの再生位置保持（または理由説明）、`stalled` の再生継続中ガードとタブ非表示時の扱い、および初期 `loading` 中の `buffering` 上書き防止ガードを仕様化すべき。
- **重要度**: Major
- **対応方針**: 採用
- **理由**: 視聴途中の強制先頭巻き戻しと永続スピナーを防ぐため。
- **対応コミット**: Cycle 2 修正（`proposal.md`, `specs/video-library/spec.md`, `design.md`）

### 指摘2: 一般エラー解析 fetch 失敗・待機状態、エラー原因別案内、自動再生ブロック再失敗、および仕様の Why 欠落

- **内容**: `@error` 後の解析リクエスト中の待機表示・失敗/タイムアウト/非JSONフォールバック・世代ガード、リトライ不能エラー案内、`autoplay_blocked` 再失敗時遷移と背景、および仕様 Why 補足を明記すべき。
- **重要度**: Major
- **対応方針**: 採用
- **理由**: 解析中の無反応や二重障害・回復不能ループを防ぐため。
- **対応コミット**: Cycle 2 修正（`specs/video-library/spec.md`, `design.md`）

### 指摘3: サムネイル読込失敗フォールバックおよびフルスクリーン再生中オーバーレイ不可視リスクの未定義

- **内容**: `thumbnailPath` 非 null かつ画像 404/破損時の暗色グラデーション退避要件・モック実装、および `<video>` ネイティブ全画面時のオーバーレイ制約方針を仕様化すべき。
- **重要度**: Major
- **対応方針**: 採用
- **理由**: 破損画像拡大表示と全画面時の仕様曖昧性を解消するため。
- **対応コミット**: Cycle 2 修正（`specs/video-library/spec.md`, `design.md`, `mockup.html`）

### 指摘4: `mockup.html` の 404 ファイルパス欠落、422/トースト/統計モーダル未収録、タップ領域不備、およびモバイル切替の `md:` 誤作動

- **内容**: 404 パス表示追加、422・トースト・統計モーダル・リスト表示収録、`autoplay_blocked` のボタン領域修正とサムネイル背景追加、および `viewport === 'mobile'` バインディングへの切り替えを反映すべき。
- **重要度**: Major
- **対応方針**: 採用
- **理由**: `mockup.html` を仕様と一致した実装 SSoT にするため。
- **対応コミット**: Cycle 2 修正（`mockup.html`）

### 指摘5: [HOLD-01] Zero-State における初回0件と検索・絞り込み0件の回復導線分離

- **内容**: 動画一覧 Zero-State において「初回起動で0件」と「検索・タグ絞り込みで0件」のメッセージ・回復ボタン（検索クリア導線）をモック上でも分離する改善提案。本変更の動画再生ローディング改善スコープ外のため保留。
- **重要度**: Minor
- **対応方針**: 保留
- **理由**: 動画再生ローディング改修の範囲を超えて一覧検索 Zero-State 制御まで広げないため、`[HOLD-01]` として申し送り記録する。
- **対応コミット**: 保留（Archive 時に `handover.md` へ転記）

### 指摘6: 一般エラーの初心者向け文言、再読み込み連打・繰り返し遅延時の挙動、およびキーボード操作の明確化

- **内容**: 一般エラー主文の平易化、再読み込み連打抑止、およびプレイヤー表示中のキーボード操作（`Esc` 閉鎖等）を明確化すべき。
- **重要度**: Minor
- **対応方針**: 採用
- **理由**: 初心者ユーザーの操作迷いと連打リクエストを抑えるため。
- **対応コミット**: Cycle 2 修正（`specs/video-library/spec.md`, `design.md`, `mockup.html`）

---

## 4. 判定

- **LGTM**: false
- **条件付きLGTM**: なし
- **保留指摘（申し送り）**: [HOLD-01]
- **解消済み保留タグ**: なし
- **次のアクション**: Cycle 2 対応後再レビュー

---

# Cycle 1: SE Reviewer（propose / §2, §3, §5）

- **日時**: 2026-12-26
- **フェーズ**: propose
- **タスク**: 対象外（Propose フェーズ）
- **レビュアー**: se
- **使用プロトコル**: openspec/templates/checklist_propose.md（§2. 設計書の故障シミュレーション、§3. テスト計画書の死角告発、§5. タスクリストの手戻りリスク検証）
- **対象成果物**: `openspec/changes/video-player-loading-feedback/{proposal.md,specs/video-library/spec.md,design.md,test_plan.md,tasks.md}`

---

## 1. 挑戦的設問への回答（担当セクションのみ）

### §2 設問1: 外部依存ハング・切断時の連鎖崩壊検証

- **確認内容・回答**:
  1. **【Critical】`@error` 後の調査 fetch 5 秒ハングおよびボディ送信途中ハングによる真っ黒無反応の再発**: 調査前に `playerLoadState = 'error'` へ遷移すると `playbackError` 設定前まで真っ黒空白が生じ、さらに既存 `fetchWithTimeout` はヘッダー受信でタイマーを切るためボディ途中ハングで無期限停止する。
  2. **【Critical】`index.html` の `:src` / `autoplay` 残存による二重ロード＆`AbortError` 嵐、および宣言的 `@event` ハンドラによる世代ガード形骸化**: `<video>` 再利用時にクロージャ `playbackId` 束縛が成立しないリスク、および `$nextTick` 後の `mainPlayer === null` フォールバック未定義。
  3. **【Major】`play()` 例外・`canplay` 待機（`DT-10` / `DT-17` / `DT-21b`）による無限スピナー固着と設計図・本文の矛盾**。
  4. **【Major】調査 fetch の外部キャンセル `AbortController` 欠落による HTTP 接続プール枯渇、`retryPlayback()` 連打ガード欠落、サムネイル 404 未考慮**。
- **確認根拠**: `design.md`, `src/TagBasedVideoManager/wwwroot/app.js`, `src/TagBasedVideoManager/wwwroot/index.html`

### §2 設問2: 可観測性（調査可能性）の検証

- **確認内容・回答**:
  `[playerLoad]` ログに `mediaErrorCode`/`mediaErrorMessage`、`elapsedMs`、`currentTime`/`duration`/`bufferedEnd`、`paused`、`fromState -> toState`、`httpStatus`/`fetchErrorName` が欠落し、一般エラーオーバーレイにも診断コード表示がない。
- **確認根拠**: `design.md` Decision 4, 5, 6、`src/TagBasedVideoManager/wwwroot/app.js`

### §3 設問1: 100% パスしても抜けるバグ（最大の死角トップ2）

- **確認内容・回答**:
  1. **死角トップ1**: `@error` 調査 fetch の 5 秒タイムアウト／ボディ切断、`MEDIA_ERR_DECODE`/`SRC_NOT_SUPPORTED`、および `/api/videos/{id}/stream` リクエスト重複なし検証の欠落。
  2. **死角トップ2**: `DT-10` 期待状態未定義、`slowLoadThresholdMs` 既定値 `5000` ms の検証漏れ、モバイル `390px` での再読み込みボタンによるコントロールバー操作遮断未検証、`E2E-01` トリガー分割とサムネ 404 未検証。
- **確認根拠**: `test_plan.md` §1, §2, §3、`design.md` Decision 5

### §3 設問2: モックの嘘（偽の安心感）の検証

- **確認内容・回答**:
  `HTMLMediaElement.prototype.play` フックのみでの再開保証、`waiting`/`seeking`/`stalled`/`seeked` の疑似 `dispatchEvent` 依存危険、および V8 CDP カバレッジの差分算出・監査方法の曖昧さ。
- **確認根拠**: `test_plan.md` §1, §2、`test/TagBasedVideoManager.Tests/E2E/E2ETests.fs`

### §5 設問1: 最も詰まるリスクが高いタスクの特定

- **確認内容・回答**:
  タスク 1.2（`:src`/`autoplay` 撤去とリスナー登録・解除、`PlayerBackNavigationE2ETests` 回帰の先送り、Group 1 `DT-12` と Group 2 `AbortError` のタスク交錯、`mainPlayer === null` レース）。
- **確認根拠**: `tasks.md` タスク 1.1, 1.2, 2.1, 2.2、`design.md` Decision 1, 2

### §5 設問2: 完了基準の検証可能性

- **確認内容・回答**:
  タスク 1.1（押下リアクション判定、閉鎖直後再オープン、`5000` ms 既定値）、1.2（`:src`/`autoplay` 処置、`PlayerBackNavigationE2ETests`）、2.1（通信切断・デコードエラー・`DT-10`）、3.1（V8 CDP 差分算出と `DT-01`〜`DT-25` 監査手順）の完了基準が曖昧。
- **確認根拠**: `tasks.md`、`test_plan.md`

---

## 2. Adversarial QA（破壊テスト実行結果）

対象外（Propose フェーズ）

---

## 3. 指摘事項

### 指摘1: `handleVideoError` 実行中の空白ウィンドウ（真っ黒無反応再発）とボディ送信途中ハングの未タイムアウト

- **内容**: 調査 fetch 完了まで「確認中」表示を維持して空白ウィンドウを無くし、`res.json()` 読み取り完了まで単一 `AbortController` タイムアウトで保護すること。
- **重要度**: Critical
- **対応方針**: 採用
- **理由**: 真っ黒無反応再発と無期限停止を防ぐため。
- **対応コミット**: Cycle 2 修正（`design.md`, `specs/video-library/spec.md`, `test_plan.md`）

### 指摘2: `<video>` の `:src` / `autoplay` 撤去漏れによる二重ロードと、世代ガード（`playbackId` クロージャ束縛）の破綻リスク

- **内容**: `<video id="mainPlayer">` の `:src` と `autoplay` 撤去、`addEventListener`/`removeEventListener` による世代束縛とリスナー解放、`$nextTick` 後の `mainPlayer === null` 安全制御を明記すること。
- **重要度**: Critical
- **対応方針**: 採用
- **理由**: 二重 Range リクエストと DOM 再利用時の世代漏れを防ぐため。
- **対応コミット**: Cycle 2 修正（`design.md`, `tasks.md`）

### 指摘3: `play()` の非 `NotAllowedError`/`AbortError` reject（`DT-10`）および `canplay` 待機（`DT-17`）による無限スピナー固着と設計図・本文の矛盾

- **内容**: `DT-10` および `DT-17`/`DT-21b` の確定遷移先を定義して無限スピナーを防ぎ、Decision 1 遷移図と Decision 3 本文の `buffering` 遷移条件の矛盾を解消すること。
- **重要度**: Major
- **対応方針**: 採用
- **理由**: 無限スピナー固着と設計矛盾による実装ミスを防ぐため。
- **対応コミット**: Cycle 2 修正（`design.md`, `test_plan.md`）

### 指摘4: 調査 fetch の外部キャンセル欠落による接続プール枯渇、`retryPlayback()` 連打ガードおよびサムネイル 404 フォールバック欠落

- **内容**: `errorCheckAbortController` の保持・外部中断、`retryPlayback()` の連打抑止、およびサムネイル 404 時 `@error` フォールバックを明記すること。
- **重要度**: Major
- **対応方針**: 採用
- **理由**: 連続切替時の HTTP 接続プール枯渇と画像崩れを防ぐため。
- **対応コミット**: Cycle 2 修正（`design.md`, `specs/video-library/spec.md`）

### 指摘5: `test_plan.md` の重要異常系・実ブラウザ回帰検証の死角およびモック境界の明確化

- **内容**: 調査 fetch タイムアウト/ボディ切断/非JSON、デコード/非対応エラー、`/stream` リクエスト重複なし、`5000` ms 既定値検証、モバイル `390px` コントロールバー非遮断、実メディア挙動・逆順発火、5 トリガー個別検証を `test_plan.md` に追加すること。
- **重要度**: Major
- **対応方針**: 採用
- **理由**: 本番での重大不具合すり抜けを防ぐため。
- **対応コミット**: Cycle 2 修正（`test_plan.md`）

### 指摘6: 可観測性（`[playerLoad]` 診断ログ・一般エラーオーバーレイ）の診断情報不足

- **内容**: `[playerLoad]` ログ項目拡充（`mediaErrorCode`, `elapsedMs`, `currentTime`/`bufferedEnd`, `fromState->toState`, `httpStatus`/`fetchErrorName`）と一般エラーオーバーレイへの診断コード表示を追加すること。
- **重要度**: Major
- **対応方針**: 採用
- **理由**: 本番・モバイルでの障害切り分け MTTR を短縮するため。
- **対応コミット**: Cycle 2 修正（`design.md`, `specs/video-library/spec.md`）

### 指摘7: `tasks.md` の手戻りリスク（タスク境界交錯・回帰テスト先送り）と完了基準の曖昧さ

- **内容**: タスク 1.1/1.2/2.1/2.2/3.1 の責務境界（`:src`/`autoplay` 撤去、Group 1 回帰、`DT-12`/例外分類帰属）と検証可能な完了基準を明確化すること。
- **重要度**: Major
- **対応方針**: 採用
- **理由**: Apply 時の手戻り・フレーキーテスト・判定迷いをなくすため。
- **対応コミット**: Cycle 2 修正（`tasks.md`）

### 指摘8: [HOLD-02] `playVideo()` での `accessCount` 楽観加算が再生エラー時にも残留する既存挙動

- **内容**: 既存 `app.js` の `playVideo()` は API 成否や再生成功を待たず `video.accessCount` を楽観加算するため、HTTP 404/422/500 時にも一覧表示上の回数が増加する。本変更スコープ（手動再読み込み時の二重加算抑止・バックエンド非変更）外のため保留。
- **重要度**: Minor
- **対応方針**: 保留
- **理由**: 再生回数カウント仕様の抜本変更は本変更のスコープ外のため、`[HOLD-02]` として申し送り記録する。
- **対応コミット**: 保留（Archive 時に `handover.md` へ転記）

### 指摘9: [HOLD-03] クライアント側 `[playerLoad]` 診断ログのサーバー側集約（例外エラーログタブ連携）

- **内容**: モバイル実機等で揮発するクライアント側 `[playerLoad]` 診断ログを将来的にサーバー側エラーログ API へ送信・集約する改善案。バックエンド API 非変更方針のため保留。
- **重要度**: Suggestion
- **対応方針**: 保留
- **理由**: Non-goal（バックエンド API 非変更）に従い将来課題 `[HOLD-03]` として申し送り記録する。
- **対応コミット**: 保留（Archive 時に `handover.md` へ転記）

---

## 4. 判定

- **LGTM**: false
- **条件付きLGTM**: なし
- **保留指摘（申し送り）**: [HOLD-02], [HOLD-03]
- **解消済み保留タグ**: なし
- **次のアクション**: Cycle 2 対応後再レビュー

---

# Cycle 2: SE Reviewer（propose / §2, §3, §5 差分再レビュー）

- **日時**: 2026-12-26
- **フェーズ**: propose
- **タスク**: 対象外（Propose フェーズ / Cycle 2 差分再レビュー）
- **レビュアー**: se
- **使用プロトコル**: openspec/templates/checklist_propose.md（§2, §3, §5 のみ・Cycle 1 指摘1〜指摘7の解消確認）
- **対象成果物**: `openspec/changes/video-player-loading-feedback/{proposal.md,specs/video-library/spec.md,design.md,test_plan.md,tasks.md}`

---

## 1. 挑戦的設問への回答（担当セクションのみ）

### §2 設問1: 外部依存ハング・切断時の連鎖崩壊検証（Cycle 1 指摘1〜4の解消確認）

- **確認内容・回答**:
  1. 指摘1（Critical）解消確認: `checking_error` 状態導入により調査中の真っ黒空白ウィンドウ（0ms）を解消し、単一 5 秒 `AbortController` タイムアウトがボディ読み取り完了後の `finally` まで有効化されていることを確認。
  2. 指摘2（Critical）解消確認: `<video id="mainPlayer">` の `:src`/`autoplay`/`@error` 撤去、`attachVideoElementListeners`/`cleanupVideoElementListeners` による世代束縛＋旧リスナー解除、`mainPlayer === null` 時の `rAF` 3回リトライ＋`PLAYER_MOUNT_FAILED` フォールバックを確認。
  3. 指摘3（Major）解消確認: `DT-10`/`DT-22` による無限スピナー解消、および遷移図 `[ONLY from playing / buffering]` と本文の完全整合を確認。
  4. 指摘4（Major）解消確認: `errorCheckAbortController` による外部キャンセル、`isRetryingPlayback` 連打抑止、サムネイル 404 `@error` フォールバック（`thumbnailLoadFailed`）を確認。
- **確認根拠**: `design.md`（Decision 1〜5）、`specs/video-library/spec.md`、`proposal.md`

### §2 設問2: 可観測性（調査可能性）の検証（Cycle 1 指摘6の解消確認）

- **確認内容・回答**:
  `logPlayerLoad` 構造化ログ拡充および一般エラーオーバーレイへの診断コード（`data-testid="player-error-diagnostic"`）追加を確認。
- **確認根拠**: `design.md`（Decision 4, 5, 6）、`specs/video-library/spec.md`

### §3 設問1・設問2: テスト計画書の死角告発とモックの嘘（Cycle 1 指摘5の解消確認）

- **確認内容・回答**:
  調査 `fetch` タイムアウト/ボディ切断/非JSON、`MEDIA_ERR_DECODE`/`SRC_NOT_SUPPORTED`、`/stream` 重複なし 1 回確認、`5000` ms 既定値、モバイル `390px` 下部コントロールバー操作到達確認、実動画シーク＋逆順発火、全 5 トリガー個別検証、および `git diff` 突合による V8 CDP 差分カバレッジ算出手順の記載を確認。
- **確認根拠**: `test_plan.md`（§1, §2, §3）

### §5 設問1・設問2: タスクリストの手戻りリスク・完了基準検証（Cycle 1 指摘7の解消確認）

- **確認内容・回答**:
  タスク 1.1〜3.1 の責務境界整理と検証可能な完了基準を確認（`run_tests_with_coverage.ps1` 実在も確認済み）。
- **確認根拠**: `tasks.md`、`test/TagBasedVideoManager.Tests/run_tests_with_coverage.ps1`

---

## 2. Adversarial QA（破壊テスト実行結果）

対象外（Propose フェーズ）

---

## 3. 指摘事項

### 指摘1: Apply 実装時の非同期コールバック保護（`rAF` / `visibilitychange` / `isRetryingPlayback`）

- **内容**: 実装時に (1) `rAF` 再取得コールバック先頭での `isActivePlayback(playbackId)` 再照合、(2) `visibilitychange` リスナーの閉鎖・切替時確実解除、(3) `isRetryingPlayback` の `try / finally` 確実解除を組み込むこと。
- **重要度**: Minor
- **対応方針**: 採用
- **理由**: Apply 実装時のエッジケース混入を予防するため。
- **対応コミット**: Apply タスク 1.2 / 2.2 実装時に反映

### 指摘2: `test_plan.md` §3 D `DT-28`/`DT-29` における `document.hidden` 条件表記の明確化

- **内容**: `test_plan.md` §3 D の列見出し `!playbackError && !document.hidden` はタイマー判定（`DT-21a`〜`DT-24`）向けであり、`DT-28`/`DT-29`（`checking_error` 確定）はバックグラウンドタブ中でもエラー確定遷移させること。
- **重要度**: Minor
- **対応方針**: 採用
- **理由**: バックグラウンドタブでエラー発生時に確定処理がスキップされないようにするため。
- **対応コミット**: 軽微注記を `test_plan.md` に反映し、Apply タスク 2.1/2.2 で確認

---

## 4. 判定

- **LGTM**: true
- **条件付きLGTM**: なし
- **保留指摘（申し送り）**: [HOLD-02], [HOLD-03]
- **解消済み保留タグ**: なし
- **次のアクション**: Gate 1 通過後、Apply フェーズへ進行

---

# Cycle 2: User Reviewer（propose / §1, §4 差分再レビュー）

- **日時**: 2026-12-26
- **フェーズ**: propose
- **タスク**: 対象外（Propose フェーズ / Cycle 2 差分再レビュー）
- **レビュアー**: user
- **使用プロトコル**: openspec/templates/checklist_propose.md（§1. 仕様書のブラインド比較レビュー、§4. UIモックの初心者ペルソナ検証）
- **対象成果物**: `openspec/changes/video-player-loading-feedback/{proposal.md,specs/video-library/spec.md,mockup.html,reviews.md}`

---

## 1. 挑戦的設問への回答（担当セクションのみ）

### 設問1（§1-1）: Cycle 1 指摘（異常系・境界条件）の解消検証

- **確認内容・回答**:
  指摘1（再生位置保持・`stalled` ガード・初期 `loading` 保護・バックグラウンド誤検知防止）、指摘2（`checking_error`・調査 `fetch` 保護・原因別案内・`autoplay_blocked` 再失敗＆背景・Why 補足）、指摘3（サムネ 404/破損フォールバック・ネイティブ全画面制約）、指摘6（平易文言・連打抑止・`Escape` 閉鎖）のすべてが仕様に反映・整合していることを確認した。
- **確認根拠**: `proposal.md`、`specs/video-library/spec.md`（1-88行）

### 設問2（§1-2）: 都合の良い前提（暗黙の仮定）の残存確認

- **確認内容・回答**:
  Cycle 1 で指摘した 5 つの暗黙の仮定はいずれも仕様上で明示的に対処・フォールバック定義され、致命的な都合の良い前提は残っていない。
- **確認根拠**: `specs/video-library/spec.md`

### 設問3（§4-1）: UIモックの Zero-State（初期状態）検証

- **確認内容・回答**:
  `mockup.html` の Zero-State 表現、リスト・統計モーダルの押下リアクション確認追加、および `[HOLD-01]` 保留管理との整合を確認。
- **確認根拠**: `mockup.html`、`reviews.md`、`proposal.md`

### 設問4（§4-2）: UIモックの Error-State（エラー時）および操作性検証

- **確認内容・回答**:
  404 登録パス表示追加、422・赤色トースト・`checking_error`・`buffering_slow` 追加、一般エラー平易化＆診断コード枠追加、`autoplay_blocked` のサムネ背景＋全体タップ可能ボタン化、`viewport === 'mobile'` バインディング切替、および `<img>` `@error` フォールバック実装を確認。
- **確認根拠**: `mockup.html`

---

## 2. Adversarial QA（破壊テスト実行結果）

対象外（Propose フェーズ）

---

## 3. 指摘事項

### 指摘1: [HOLD-01] Zero-State における初回0件と検索・絞り込み0件の回復導線分離（Cycle 1 から継続保留）

- **内容**: 動画一覧 Zero-State における初回 0 件と検索絞り込み 0 件の導線分離。本変更スコープ外のため引き続き保留。
- **重要度**: Minor
- **対応方針**: 保留
- **理由**: `proposal.md` Non-goals と整合するため（Archive 時に `handover.md` へ転記）。
- **対応コミット**: 保留（Archive 時に `handover.md` へ転記）

### 指摘2: モバイル 390px 幅でのエラートーストと連続視聴コントロールバーの重なり配慮

- **内容**: モバイル 390px 幅でエラー発生時に既存トーストと下部連続視聴バーが重ならない配置配慮（`bottom-16` 相当等）を Apply 実装・モバイル E2E 検証時に確認すること。
- **重要度**: Suggestion
- **対応方針**: 採用
- **理由**: Apply 実装・モバイル E2E 検証時に確認すれば十分な軽微調整のため。
- **対応コミット**: Apply タスク 2.2 実装時に確認

### 指摘3: モック補足要素（統計モーダル内サムネイル `@error` およびリトライ不能エラー例）の注記

- **内容**: 実装時は `spec.md` を正本とし、リトライ不能エラー（`MEDIA_ERR_DECODE` / `SRC_NOT_SUPPORTED`）用の対処文言および統計モーダル含む対象全サムネイルの `@error` 退避を漏らさず実装すること。
- **重要度**: Suggestion
- **対応方針**: 採用
- **理由**: 仕様との実装漏れを防ぐための申し送り。
- **対応コミット**: Apply タスク 1.2 / 2.2 実装時に確認

---

## 4. 判定

- **LGTM**: true
- **条件付きLGTM**: なし
- **保留指摘（申し送り）**: [HOLD-01]
- **解消済み保留タグ**: なし
- **次のアクション**: Gate 1 検証・Propose 合意へ進行可能
