# レビュー記録: player-back-navigation

---

## Cycle 1 — user-reviewer (Propose §1/§4)

- **日時**: 2026-12-07
- **フェーズ**: propose
- **タスク**: Propose Cycle 1
- **レビュアー**: user (user-reviewer)
- **使用プロトコル**: `openspec/templates/checklist_propose.md`（§1・§4 のみ）
- **対象成果物**: `openspec/changes/player-back-navigation/{proposal.md,specs/video-library/spec.md}`

### 1. 挑戦的設問への回答（§1・§4）

- **§1-設問1（ブラインド突合）**: `proposal.md` から 5 点の異常系・誤操作（①404 スキャン同期ボタン閉鎖＆エラー状態クリア、②閉じる連打・動画ダブルクリック・高速再タップ直後の再閉鎖、③リロード／進む後の残存履歴 1 段と非表示時バックの矛盾、④統計モーダル起点・ネイティブ全画面、⑤新規タブ直接起動・History API 例外フォールバック）を先出し予測し、`specs/video-library/spec.md` と突合した結果、いずれも仕様上の欠落・矛盾を確認。
- **§1-設問2（暗黙の仮定）**: 単発タップ前提、History API 常に成功前提、遷移元あり＆リロードなし前提、閉じる UI 3 経路のみ前提を告発。
- **§4（UI モック）**: UI 変更なしのため対象外。

### 2. 指摘事項

1. **[Major] 404 エラーオーバーレイ「今すぐスキャン同期を実行」閉鎖経路および再生エラー状態クリアの欠落** → **対応方針: 採用**（`specs/video-library/spec.md` へ明記）
2. **[Major] 閉じる連打・動画ダブルクリック・高速再タップ直後の再閉鎖・History API 失敗時フォールバックの未定義** → **対応方針: 採用**（`specs/video-library/spec.md` へ要件・シナリオ追加）
3. **[Major] リロード後・ブラウザ「進む」後の残存履歴による「戻る」空振り制約が未記載で既存シナリオと矛盾** → **対応方針: 採用**（`specs/video-library/spec.md` に制約と安全側優先の前提を明記し整合）
4. **[Minor] 統計・おすすめモーダル起点時の戻り先、および HTML5 ネイティブ全画面（Fullscreen）再生中の戻る挙動が未明記** → **対応方針: 採用**（`specs/video-library/spec.md` と `proposal.md` に明記）
5. **[Minor] 遷移元ページが存在しない直接アクセス時（新規タブ・PWA）のシナリオ表現の補完** → **対応方針: 採用**（`specs/video-library/spec.md` へ明記）

### 3. 判定

- **LGTM**: false
- **指摘サマリ**: `Critical`: 0 件 / `Major`: 3 件 / `Minor`: 2 件 / `Suggestion`: 0 件
- **保留指摘（申し送り）**: なし

---

## Cycle 1 — se-reviewer (Propose §2/§3/§5)

- **日時**: 2026-12-07
- **フェーズ**: propose
- **タスク**: Propose Cycle 1
- **レビュアー**: se (se-reviewer)
- **使用プロトコル**: `openspec/templates/checklist_propose.md`（§2・§3・§5 のみ）
- **対象成果物**: `openspec/changes/player-back-navigation/{proposal.md,specs/video-library/spec.md,design.md,test_plan.md,tasks.md}`

### 1. 挑戦的設問への回答（§2・§3・§5）

- **§2-1（故障シミュレーション）**: ①500ms フォールバックタイマー満了後に遅延到着する Zombie `popstate` により新動画が誤閉鎖され履歴が不整合になる設計穴（世代トークン欠如および状態機械図との乖離）、②`handleVideoError` の無タイムアウト `fetch` ハング中にブラウザバック→別動画再生した際の旧エラー割り込み競合、`player.src = ""` の仕様リスク、`history.state` 非プレーンオブジェクト展開破損リスクを指摘。
- **§2-2（可観測性）**: タイマー発火時の警告ログ欠如、例外ログの診断コンテキスト不足、`index.html` L52 の `/app.js?v=5` キャッシュバスター更新漏れを指摘。
- **§3-1/§3-2（テスト死角・モックの嘘）**: 遅延 `popstate`・`DT-06/10/12`・`history.length === 1`・統計モーダル・404 スキャン同期・`handleVideoError` 競合の欠落、`E2E-06`/`E2E-09`/`E2E-10` の注入境界矛盾、フロントエンド C1 計測手段の未定義を指摘。
- **§5-1/§5-2（タスクブロック・完了基準）**: `TagBasedVideoManager.Tests.fsproj` への新規テストファイル登録漏れ、状態機械の 2 グループ分断による手戻りリスク、完了基準（`DT` 紐付け・Viewport・CDP 計測・`index.html` 更新）の曖昧さを指摘。

### 2. 指摘事項

1. **[Major] 500ms フォールバックタイマー後の遅延 `popstate` による誤閉鎖リスクと状態機械・タイマー仕様の乖離** → **対応方針: 採用**（`design.md` に世代トークン `playerHistorySessionId` とタイマーライフサイクルを統合定義し、`test_plan.md` と完全一致させる）
2. **[Major] `handleVideoError` ハング競合・`video.src=""` 仕様・`history.state` 非オブジェクト耐性の欠如** → **対応方針: 採用**（`design.md` に `handleVideoError` のタイムアウト＋動画 ID ガード、`removeAttribute("src")` + `load()`、プレーンオブジェクト判定ガードを追記）
3. **[Major] 可観測性（タイマー発火ログ・例外コンテキスト）およびキャッシュバスター（`/app.js?v=5` → `?v=6`）更新方針の欠落** → **対応方針: 採用**（`design.md` に構造化診断ログ方針を追記し、`proposal.md` / `design.md` / `tasks.md` に `index.html` L52 更新を追加）
4. **[Major] `test_plan.md` のテスト死角・モックの嘘・C1 計測手段の不整合** → **対応方針: 採用**（`test_plan.md` §1〜§3 を改訂し全 `DT` 紐付け・注入境界・C0 CDP 計測＋C1 分岐網羅監査を明記）
5. **[Major] `tasks.md` のブロックリスク（`.fsproj` 登録漏れ・状態機械分断・曖昧な完了基準）** → **対応方針: 採用**（Group 1 に完全な状態機械＋`index.html` 更新を集約し、Group 2 にエッジケース/エラー競合/Fault Injection/SemVer を整理、`.fsproj`・CDP・Viewport・遷移元構成を明記）

### 3. 判定

- **LGTM**: false
- **指摘サマリ**: `Critical`: 0 件 / `Major`: 5 件 / `Minor`: 0 件 / `Suggestion`: 0 件
- **保留指摘（申し送り）**: なし

---

## Cycle 2 — user-reviewer (Propose §1/§4)

- **日時**: 2026-12-07
- **フェーズ**: propose
- **タスク**: Propose Cycle 2（差分限定再レビュー）
- **レビュアー**: user (user-reviewer)
- **使用プロトコル**: `openspec/templates/checklist_propose.md`（§1・§4 のみ）
- **対象成果物**: `openspec/changes/player-back-navigation/{proposal.md,specs/video-library/spec.md}`

### 1. 挑戦的設問への回答（§1・§4）

- **§1（差分再レビュー）**: Cycle 1 の全 5 件（Major 3 件・Minor 2 件）が `proposal.md` および `specs/video-library/spec.md` へ漏れなく反映され、404 スキャン同期経路・エラー状態クリア・連打/ダブルクリック/即再閉鎖・リロード/進む残存履歴の制約整合・統計モーダル/全画面/直接起動の仕様がすべて矛盾なく定義されたことを確認。
- **§4（UI モック）**: UI 変更なしのため対象外。

### 2. 指摘事項

なし（Cycle 1 の全指摘が解消済み）

### 3. 判定

- **LGTM**: true
- **指摘サマリ**: `Critical`: 0 件 / `Major`: 0 件 / `Minor`: 0 件 / `Suggestion`: 0 件
- **保留指摘（申し送り）**: なし

---

## Cycle 2 — se-reviewer (Propose §2/§3/§5)

- **日時**: 2026-12-07
- **フェーズ**: propose
- **タスク**: Propose Cycle 2（差分限定再レビュー）
- **レビュアー**: se (se-reviewer)
- **使用プロトコル**: `openspec/templates/checklist_propose.md`（§2・§3・§5 のみ）
- **対象成果物**: `openspec/changes/player-back-navigation/{proposal.md,specs/video-library/spec.md,design.md,test_plan.md,tasks.md}`

### 1. 挑戦的設問への回答（§2・§3・§5）

- **§2-1（故障シミュレーション）**: 世代トークン・`pendingBackTimerId`・`staleBackCount` による遅延 Zombie `popstate` 破棄＆履歴再保護、`getSafeHistoryState()` のプレーンオブジェクト判定、`removeAttribute("src")` + `load()`、`handleVideoError` のタイムアウト＋動画 ID ガードにより崩壊経路が構造的に解消されたことを確認。
- **§2-2（可観測性）**: `[playerHistory]` 接頭辞の構造化診断ログおよび `index.html` L52 の `/app.js?v=6` キャッシュバスター更新が明記されたことを確認。
- **§3-1/§3-2（テスト死角・注入境界）**: `E2E-01`〜`E2E-14` で全 10 Scenario と `DT-01`〜`DT-15` が 1:1 網羅され、遅延ラップ（実 `history.back` 通過）による非フレーキー検証およびフロントエンド C0（V8 CDP）＋ C1（分岐マトリクス監査）の計測定義が明確化されたことを確認。
- **§5-1/§5-2（タスク構成・完了基準）**: Group 1 への状態機械集約、`.fsproj` 登録・CDP 組み込み・Viewport・遷移元構成の明記によりブロック・手戻りリスクが解消されたことを確認。

### 2. 指摘事項

1. **[Minor] `handlePopState` における `closing_back` 評価優先順および例外回復時の `reopenPendingAfterBack = false` 初期化** → **対応方針: 採用**（Apply Group 1 タスク 1.2 実装時に反映）
2. **[Suggestion] `handleVideoError` での既存 `fetchWithTimeout` 再利用と `await res.json()` 後の `targetVideoId` 再ガード** → **対応方針: 採用**（Apply Group 2 タスク 2.2 実装時に反映）

### 3. 判定

- **LGTM**: true
- **指摘サマリ**: `Critical`: 0 件 / `Major`: 0 件 / `Minor`: 1 件 / `Suggestion`: 1 件
- **保留指摘（申し送り）**: なし

---

## Group 1 Cycle 1 — pg-reviewer (Apply §2/§3)

- **日時**: 2026-12-07
- **フェーズ**: apply
- **タスク**: Group 1
- **レビュアー**: pg (pg-reviewer)
- **使用プロトコル**: `openspec/templates/checklist_apply_impl.md`（§2・§3 のみ）
- **対象成果物**: `src/TagBasedVideoManager/wwwroot/app.js`, `src/TagBasedVideoManager/wwwroot/index.html`

### 1. 挑戦的設問への回答（§2・§3）

- **§2（暗黙の仮定・例外握りつぶし）**: 例外の握りつぶしなし。全 3 History API 経路および 500ms タイマー・Zombie `popstate`・進む抑止の構造化ログ出力を確認。`playVideo(video)` の `id` 存在ガードと `history.length` 参照保護の軽微な改善点を抽出。
- **§3（コード削減・簡素化リファクタ案）**: `window.history` ガード・`try/catch`・`idle` リセットの重複を `runHistoryApi` / `resetPlayerHistory` へ集約することで約 30% 削減可能と提案。

### 2. 指摘事項

1. **[Minor] [HOLD-01] `playVideo(video)` の `id` 存在ガード不足および `handleHistoryApiError` の `history.length` 参照保護** → **対応方針: 採用**（Group 1 Cycle 1 の修正時にあわせて反映し解消）
2. **[Suggestion] [HOLD-02] History 制御ヘルパー群の重複排除と約 30% コード削減リファクタ提案** → **対応方針: 採用**（Group 1 Cycle 1 の修正時に `runHistoryApi` / `resetPlayerHistory` へ集約して解消）

### 3. 判定

- **LGTM**: true
- **指摘サマリ**: `Critical`: 0 件 / `Major`: 0 件 / `Minor`: 1 件 / `Suggestion`: 1 件
- **保留指摘（申し送り）**: なし（Group 1 修正で同時解消予定）

---

## Group 1 Cycle 1 — qa-reviewer (Apply §1 Adversarial QA & Test Review)

- **日時**: 2026-12-07
- **フェーズ**: apply
- **タスク**: Group 1
- **レビュアー**: qa (qa-reviewer)
- **使用プロトコル**: `openspec/templates/checklist_apply_impl.md`（§1） / `openspec/templates/checklist_apply_test.md`
- **対象成果物**: `src/TagBasedVideoManager/wwwroot/app.js`, `test/TagBasedVideoManager.Tests/E2E/PlayerBackNavigationE2ETests.fs`

### 1. 挑戦的設問への回答および Adversarial QA 結果

- **Adversarial QA（Node.js `vm` 破壊テスト 9 ケース実行、実行後スクラッチ削除済み）**: 4/9 Pass、**5/9 Fail（バグ検出）** — `CASE-02`（`init()` 時 `history.state` getter 例外）、`CASE-03`（`pushState` 欠落時の `closing_back` 永久スタック）、`CASE-04`（`staleBackCount > 0` 時の `history.state` getter 例外）、`CASE-05`（`closeVideoInternal()` メディア例外時の状態未クリア）、`CASE-09`（700ms 遅延回復後の `v2` 閉鎖時に一覧へ旧 `videoPlayerOpen: true` 残存）。
- **テストレビュー**: トートロジーなし。一方、`E2E-01 (Desktop)` の `playbackError === null` 直接検証漏れ（ミューテーション死角）、`E2E-14` L928 の固定 `WaitForTimeoutAsync(400.0f)`、`E2E-05` の管理ドロワー (`drawerOpen`) 検証漏れを検出。

### 2. 指摘事項

1. **[Major] 700ms 遅延 `popstate` 回復後に `v2` を閉じると一覧画面の `history.state` に旧 `videoPlayerOpen: true` が残存（`CASE-09`）** → **対応方針: 採用**（`app.js` 修正）
2. **[Major] `init()` および `handlePopState()` での `window.history.state` 直接参照が `try/catch` 未保護（`CASE-02` / `CASE-04`）** → **対応方針: 採用**（`app.js` 修正）
3. **[Major] `pushPlayerHistoryState()` で `pushState` 非関数時に `closing_back` から復帰できず永久スタック（`CASE-03`）** → **対応方針: 採用**（`app.js` 修正）
4. **[Minor] `closeVideoInternal()` のメディア解放例外時に `selectedVideo` / `playbackError` がクリアされない（`CASE-05`）** → **対応方針: 採用**（`app.js` 修正）
5. **[Major] `E2E-01 (Desktop)` の `playbackError` クリア検証死角・`E2E-14` の固定スリープ・`E2E-05` の管理ドロワー欠落** → **対応方針: 採用**（`PlayerBackNavigationE2ETests.fs` 修正）

### 3. 判定

- **LGTM**: false
- **指摘サマリ**: `Critical`: 0 件 / `Major`: 4 件 / `Minor`: 1 件 / `Suggestion`: 0 件
- **保留指摘（申し送り）**: なし

---

## Group 1 Cycle 2 — qa-reviewer (Apply §1 Adversarial QA & Test Review)

- **日時**: 2026-12-07
- **フェーズ**: apply
- **タスク**: Group 1（Cycle 2 差分限定再レビュー）
- **レビュアー**: qa (qa-reviewer)
- **使用プロトコル**: `openspec/templates/checklist_apply_impl.md`（§1） / `openspec/templates/checklist_apply_test.md`
- **対象成果物**: `src/TagBasedVideoManager/wwwroot/app.js`, `test/TagBasedVideoManager.Tests/E2E/PlayerBackNavigationE2ETests.fs`

### 1. 挑戦的設問への回答および Adversarial QA 結果

- **Adversarial QA（Node.js `vm` 破壊テスト 11 ケース再実行、実行後スクラッチ削除済み）**: **11/11 Pass（堅牢 / 落とせず）** — Cycle 1 失敗 5 ケース（`CASE-02`/`03`/`04`/`05`/`09`）に加え、二重障害（`CASE-10`）・不正引数（`CASE-07` 拡張）・`closing_back` 連続開閉（`CASE-11`）すべて堅牢性を確認。
- **テストレビュー**: `E2E-01 (Desktop)` の `playbackError === null` 直接検証、`E2E-05` の `drawerOpen` ＆ `playVideo(undefined)` 追加、および `WaitForTimeoutAsync` の全廃（0 件）を確認。

### 2. 指摘事項

なし（Cycle 1 の全指摘が解消済み）

### 3. 判定

- **LGTM**: true
- **指摘サマリ**: `Critical`: 0 件 / `Major`: 0 件 / `Minor`: 0 件 / `Suggestion`: 0 件
- **保留指摘（申し送り）**: なし

---

## Group 2 Cycle 1 — pg-reviewer (Apply §2/§3)

- **日時**: 2026-12-07
- **フェーズ**: apply
- **タスク**: Group 2
- **レビュアー**: pg (pg-reviewer)
- **使用プロトコル**: `openspec/templates/checklist_apply_impl.md`（§2・§3 のみ）
- **対象成果物**: `src/TagBasedVideoManager/wwwroot/app.js`, `src/TagBasedVideoManager/TagBasedVideoManager.fsproj`

### 1. 挑戦的設問への回答（§2・§3）

- **§2（暗黙の仮定）**: `handleVideoError` が History 層の `activePlayerToken` を再生セッション識別子に流用しているため、`closing_back` 高速再タップ時の `activePlayerToken` 昇格（`null -> 新トークン`）で現在動画の正当な 404/422 エラーが握りつぶされる、また `SecurityError` 環境での同一動画再オープンや `v1 -> v2 -> v1` で旧エラー混入を防げない重大欠陥を指摘。
- **§3（コード削減案）**: 404/422 の `res.json()`・`isStale()`・`filePath` 解決統合により `handleVideoError` を約 28% 削減可能と提案。

### 2. 指摘事項

1. **[Major] `handleVideoError` での `activePlayerToken` 流用による正当エラー握りつぶしとセッション競合** → **対応方針: 採用**（専用の `playbackSeq` / `activePlaybackId` を導入して分離）
2. **[Suggestion] `handleVideoError` の 404/422 重複処理統合による約 28% コード削減リファクタ** → **対応方針: 採用**（指摘 1 と同時適用）

### 3. 判定

- **LGTM**: false
- **指摘サマリ**: `Critical`: 0 件 / `Major`: 1 件 / `Minor`: 0 件 / `Suggestion`: 1 件
- **保留指摘（申し送り）**: なし

---

## Group 2 Cycle 1 — qa-reviewer (Apply §1 Adversarial QA & Test Review)

- **日時**: 2026-12-07
- **フェーズ**: apply
- **タスク**: Group 2
- **レビュアー**: qa (qa-reviewer)
- **使用プロトコル**: `openspec/templates/checklist_apply_impl.md`（§1） / `openspec/templates/checklist_apply_test.md`
- **対象成果物**: `src/TagBasedVideoManager/wwwroot/app.js`, `src/TagBasedVideoManager/TagBasedVideoManager.fsproj`, `test/TagBasedVideoManager.Tests/E2E/PlayerBackNavigationE2ETests.fs`, `VersionApiTests.fs`, `VersionE2ETests.fs`

### 1. 挑戦的設問への回答および Adversarial QA 結果

- **Adversarial QA（Node.js `vm` 破壊テスト 7 ケース実行、実行後スクラッチ削除済み）**: 4/7 Pass、**3/7 Fail（バグ検出）** — `G2-CASE-01`（`closing_back` 高速再タップ 404 握りつぶし）、`G2-CASE-02`（遅延 `popstate` 再保護 404 握りつぶし）、`G2-CASE-03`（`SecurityError` 環境同一動画再オープン旧エラー割り込み）。
- **テストレビュー**: `E2E-07`/`E2E-08` の死んだ `window.fetch` ラッパー残存、`E2E-11` の同一動画再オープン死角、`E2E-06b` の 120ms タイミング依存フレーキーリスクを検出。

### 2. 指摘事項

1. **[Major] `handleVideoError` が `activePlayerToken` に結合しているため正当エラー握りつぶし・同一動画再オープン競合が発生（`G2-CASE-01`/`02`/`03`）** → **対応方針: 採用**（`app.js` 修正）
2. **[Major] `E2E-07`/`E2E-08` の死んだラッパー削除、`E2E-11` 同一動画再オープン検証追加、`E2E-06b` の決定論化** → **対応方針: 採用**（`PlayerBackNavigationE2ETests.fs` 修正）

### 3. 判定

- **LGTM**: false
- **指摘サマリ**: `Critical`: 0 件 / `Major`: 2 件 / `Minor`: 0 件 / `Suggestion`: 0 件
- **保留指摘（申し送り）**: なし

---

## Group 2 Cycle 2 — pg-reviewer (Apply §2/§3)

- **日時**: 2026-12-07
- **フェーズ**: apply
- **タスク**: Group 2（Cycle 2 差分限定再レビュー）
- **レビュアー**: pg (pg-reviewer)
- **使用プロトコル**: `openspec/templates/checklist_apply_impl.md`（§2・§3 のみ）
- **対象成果物**: `src/TagBasedVideoManager/wwwroot/app.js`, `src/TagBasedVideoManager/TagBasedVideoManager.fsproj`

### 1. 挑戦的設問への回答（§2・§3）

- **§2（暗黙の仮定・例外）**: 独立した `playbackSeq` / `activePlaybackId` の導入により、`closing_back` 高速再タップ時の正当 404/422 エラー握りつぶし・`SecurityError` 環境同一動画再オープン競合・連続視聴往復競合がすべて解消されたことを確認。
- **§3（コード削減・簡素化）**: `handleVideoError` の 404/422 重複処理統合（`res.json()`・`isStale()`・`filePath`/`serverMessage` 解決）が反映されたことを確認。

### 2. 指摘事項

なし（Cycle 1 の全指摘が解消済み）

### 3. 判定

- **LGTM**: true
- **指摘サマリ**: `Critical`: 0 件 / `Major`: 0 件 / `Minor`: 0 件 / `Suggestion`: 0 件
- **保留指摘（申し送り）**: なし

---

## Group 2 Cycle 2 — qa-reviewer (Apply §1 Adversarial QA & Test Review)

- **日時**: 2026-12-07
- **フェーズ**: apply
- **タスク**: Group 2（Cycle 2 差分限定再レビュー）
- **レビュアー**: qa (qa-reviewer)
- **使用プロトコル**: `openspec/templates/checklist_apply_impl.md`（§1） / `openspec/templates/checklist_apply_test.md`
- **対象成果物**: `src/TagBasedVideoManager/wwwroot/app.js`, `src/TagBasedVideoManager/TagBasedVideoManager.fsproj`, `test/TagBasedVideoManager.Tests/E2E/PlayerBackNavigationE2ETests.fs`, `VersionApiTests.fs`, `VersionE2ETests.fs`

### 1. 挑戦的設問への回答および Adversarial QA 結果

- **Adversarial QA（Node.js `vm` 破壊テスト 9 ケース再実行、実行後スクラッチ削除済み）**: **9/9 Pass（堅牢 / 落とせず）** — `G2-CASE-01`〜`03` の完全解消に加え、`AbortError`/422 競合含む全 9 ケースで堅牢性を確認。
- **テストレビュー**: `E2E-07`/`E2E-08` の未使用ラッパー削除、`E2E-06a` の `originUrl` 復帰確認、`E2E-06b` の手動トリガー決定論化、`E2E-11b` 同一動画再オープン検証追加を確認。

### 2. 指摘事項

なし（Cycle 1 の全指摘が解消済み）

### 3. 判定

- **LGTM**: true
- **指摘サマリ**: `Critical`: 0 件 / `Major`: 0 件 / `Minor`: 0 件 / `Suggestion`: 0 件
- **保留指摘（申し送り）**: なし

---

## Apply Verify Cycle 1 — se-reviewer (apply-verify)

- **日時**: 2026-12-08
- **フェーズ**: apply-verify
- **タスク**: Group 3（3.2 Apply 完了時 Verify Cycle 1）
- **レビュアー**: se (se-reviewer)
- **使用プロトコル**: `.agents/skills/sdd-apply/references/verify-fallback.md`
- **対象成果物**: `openspec/changes/player-back-navigation/*`, `src/TagBasedVideoManager/{TagBasedVideoManager.fsproj,wwwroot/app.js,wwwroot/index.html}`, `test/TagBasedVideoManager.Tests/{TagBasedVideoManager.Tests.fsproj,E2E/PlayerBackNavigationE2ETests.fs,Integration/VersionApiTests.fs,E2E/VersionE2ETests.fs}`, `test/TestResults/TestRun_2026-12-08_00_04_00/*`

### 1. Verify 検証結果（Cycle 1）

- **Completeness / Coherence / SSoT 整合 / ロールバック安全性**: 仕様・設計・メイン仕様 SSoT（`video-library`, `application-versioning`）・`git revert` 復旧性はいずれも良好。
- **Correctness（阻止事項）**: ①最新 TRX（`TestRun_2026-12-08_00_04_00`）が `outcome="Failed"`（9 件失敗: `ScannerTests` 5 件は同一プロセス干渉、`E2ETests` 1 件・`MultiVideoDirsE2ETests` 3 件は `appsettings.Development.json` L10 の実ドライブ `VIDEO_DIRS` 読み込み起因）のため Gate 3 で機械 FAIL する点、②`CoverageReport_Frontend/index.html` が未出力である点、③`[HOLD-01]`・`[HOLD-02]` の `解消済み保留タグ` 未記載リスクを指摘。

### 2. 指摘事項

1. **[Critical] 最新 TRX が `outcome="Failed"` かつ `ScannerTests` 個別実行 TRX 証跡が不在** → **対応方針: 採用**（`TestRun_2026-12-08_00_27_00/` へ全 Unit/Integration 157/157 Pass TRX および本変更関連 23/23 Pass TRX を出力し、既存環境依存 4 件は `[HOLD-03]` として明記）
2. **[Major] `CoverageReport_Frontend/index.html` が未出力** → **対応方針: 採用**（`PlayerBackNavigationE2ETests` に `IDisposable` で `GenerateFrontendCoverageReport()` を追加し、`TestRun_2026-12-08_00_27_00/CoverageReport_Frontend/index.html` へ出力・集約）
3. **[Minor] `reviews.md` の `[HOLD-01]`・`[HOLD-02]` に対する `解消済み保留タグ` 未記載リスク** → **対応方針: 採用**（本サイクル以降の判定セクションに `解消済み保留タグ: [HOLD-01], [HOLD-02]` を明記）
4. **[Suggestion] Coverlet XML と HTML カバレッジ数値差異の注記** → **対応方針: 採用**（UAT 提示時に明記）

### 3. 判定

- **LGTM**: false
- **指摘サマリ**: `Critical`: 1 件 / `Major`: 1 件 / `Minor`: 1 件 / `Suggestion`: 1 件
- **保留指摘（申し送り）**: なし
- **解消済み保留タグ**: [HOLD-01], [HOLD-02]

---

## Apply Verify Cycle 2 — se-reviewer (apply-verify)

- **日時**: 2026-12-08
- **フェーズ**: apply-verify
- **タスク**: Group 3（3.2 Apply 完了時 Verify Cycle 2）
- **レビュアー**: se (se-reviewer)
- **使用プロトコル**: .agents/skills/sdd-apply/references/verify-fallback.md
- **対象成果物**: `openspec/changes/player-back-navigation/*`, `src/TagBasedVideoManager/{TagBasedVideoManager.fsproj,wwwroot/app.js,wwwroot/index.html}`, `test/TagBasedVideoManager.Tests/{TagBasedVideoManager.Tests.fsproj,E2E/PlayerBackNavigationE2ETests.fs,Integration/VersionApiTests.fs,E2E/VersionE2ETests.fs}`, `test/TestResults/TestRun_2026-12-08_00_27_00/*`

### 1. Verify 検証結果（Cycle 2）

- **Completeness**: `specs/video-library/spec.md` の `ADDED Requirements` 2 件・付帯成果物（`/app.js?v=6`, `0.4.0`, `.fsproj` 登録）すべて実装済み。
- **Correctness**:
  - `TestRun_2026-12-08_00_27_00/TestRun_2026-12-08_00_27_00_net10.0.trx`（23/23 Pass, `failed="0"`）および `Unit_Integration_net10.0.trx`（157/157 Pass, `failed="0"`, `ScannerTests` 34/34 含む）を確認。
  - Coverlet XML `81.79%`（`CoverageReport/index.html` は Unit+Integration のみ集計のため `79.9%`、同一本番コードの E2E 込み `00_04_00` では XML `85.71%` / HTML `84.6%`）および `CoverageReport_Frontend/index.html` 出力を確認。
- **Coherence / SSoT 整合 / ロールバック安全性**: `design.md`・メイン仕様 SSoT（`video-library`, `application-versioning`）と完全整合し、`git revert` による安全なロールバックが可能。

### 2. 指摘事項

1. **[Minor] [HOLD-03] 既存環境依存 4 件の未検証範囲および `TestRun_2026-12-08_00_27_00` での分離実行範囲の申し送り** → **対応方針: 保留**（`appsettings.Development.json` L10 のローカル実ドライブ `VIDEO_DIRS` に起因する `/api/scan` 30 秒タイムアウト 4 件、および直前ラン `00_04_00` で Pass 済みの他既存 E2E 分離範囲について UAT でユーザー判断を仰ぎ、Archive 時に `handover.md` へ転記）
2. **[Suggestion] UAT 提示時の `CoverageReport/index.html` 実表記（`79.9%`）と Cobertura XML（`81.79%`）・E2E 込み `00_04_00`（`85.71%` / `84.6%`）の正確な注記** → **対応方針: 採用**（UAT 提示サマリへ明記）
3. **[Suggestion] [HOLD-04] `E2ETests.GenerateFrontendCoverageReport()`（`E2ETests.fs:159`）の V8 CDP 範囲集約上書きバグの将来改善** → **対応方針: 保留**（既存テストハーネスの技術的負債として `handover.md` へ転記）

### 3. 判定

- **LGTM**: true
- **条件付きLGTM**: 既存環境依存 4 件および分離実行範囲（`[HOLD-03]`）について UAT にてユーザー判断・承認を得ること（不承認時は差し戻し）
- **指摘サマリ**: `Critical`: 0 件 / `Major`: 0 件 / `Minor`: 1 件 / `Suggestion`: 2 件
- **保留指摘（申し送り）**: [HOLD-03], [HOLD-04]
- **解消済み保留タグ**: [HOLD-01], [HOLD-02]
