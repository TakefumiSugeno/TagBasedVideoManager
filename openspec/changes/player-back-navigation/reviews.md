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
