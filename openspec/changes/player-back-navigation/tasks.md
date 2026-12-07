# Tasks: player-back-navigation

## 1. 動画プレイヤーの History API 状態機械と基本ブラウザバック制御

- [x] 1.1 `qa-tester`: `test/TagBasedVideoManager.Tests/E2E/PlayerBackNavigationE2ETests.fs` を新規作成して `test/TagBasedVideoManager.Tests/TagBasedVideoManager.Tests.fsproj` の `<Compile Include="E2E\PlayerBackNavigationE2ETests.fs" />` へ登録し、Group 1 の全ケース（`E2E-01`〜`E2E-05`, `E2E-12`〜`E2E-14`：モバイル `390x844` / デスクトップ `1280x800`、同一サーバー遷移元ルートおよび直接起動 `history.length === 1`、V8 CDP カバレッジ収集組み込み）の先行 Red E2E テストを実装し、`dotnet test --filter FullyQualifiedName~PlayerBackNavigationE2ETests` で意図通り失敗（Red）することを確認する
- [x] 1.2 `pg-implementer`: `src/TagBasedVideoManager/wwwroot/app.js` に世代トークン・フォールバックタイマー・プレーンオブジェクト判定・構造化診断ログを備えた History API 状態機械一式（`getSafeHistoryState`, `pushPlayerHistoryState`, `clearPlayerHistoryFlag`, `closeVideoInternal` [`removeAttribute("src")` + `load()`], `closeVideo`, `handlePopState`, `playVideo` 連携、`init()` クリーンアップ＆`popstate` 登録）を実装し、`src/TagBasedVideoManager/wwwroot/index.html` の `/app.js?v=5` を `/app.js?v=6` へ更新する。Prettier（`app.js`, `index.html`）実行後、Group 1 の E2E テストがすべて Pass（Green）することを確認する
- [x] 1.3 Group 1 の批判的レビュー（`qa-reviewer` / `pg-reviewer`）を実施し、`reviews.md` 記録後に `pwsh ./openspec/scripts/verify-gate.ps1 -Gate apply -ChangeName "player-back-navigation"` の PASSED を確認する

## 2. エッジケース・障害耐性（`handleVideoError` 競合・遅延 `popstate`・API 例外）および SemVer 更新

- [x] 2.1 `qa-tester`: `test_plan.md` の Group 2 全ケース（`E2E-06`: 120ms 遅延ラップによる高速再タップ＆即再閉鎖、`E2E-07`: リロード時クリーンアップ、`E2E-08`: 進む操作の自動再再生抑止、`E2E-09`: `pushState`/`replaceState`/`back` 各 `SecurityError` 注入、`E2E-10`: 700ms 遅延ラップによる 500ms タイマー回復＋遅延 Zombie `popstate` 破棄、`E2E-11`: `handleVideoError` 遅延中のブラウザバック→別動画再生競合、`DT-01`〜`DT-15` 網羅）を `PlayerBackNavigationE2ETests.fs` へ追加し、`VersionApiTests.fs` / `VersionE2ETests.fs` の期待バージョンを `0.4.0` / `v0.4.0` に更新して失敗（Red）を確認する
- [x] 2.2 `pg-implementer`: `src/TagBasedVideoManager/wwwroot/app.js` の `handleVideoError` に `AbortController`（5 秒タイムアウト）および対象 `video.id` 一致ガードを追加し、Group 2 のエッジケース要件を満たす調整・リファクタリングを行った上で、`src/TagBasedVideoManager/TagBasedVideoManager.fsproj` の `<Version>` を `0.4.0` に更新する。Prettier（`app.js`, `index.html`）および `dotnet format` 実行後、Group 2 を含む全関連テスト（`PlayerBackNavigationE2ETests`, `VersionApiTests`, `VersionE2ETests`）の Pass（Green）を確認する
- [x] 2.3 Group 2 の批判的レビュー（`qa-reviewer` / `pg-reviewer`）を実施し、`reviews.md` 記録後に `pwsh ./openspec/scripts/verify-gate.ps1 -Gate apply -ChangeName "player-back-navigation"` の PASSED を確認する

## 3. DoD 一括実行・Apply 完了時 Verify・UAT 提示

- [ ] 3.1 DoD 一括実行（Prettier / `dotnet format`・ビルド・全 Unit/Integration/E2E テスト 100% Pass・skip 0 件・`test/TestResults/` への TRX/Coverlet カバレッジおよびフロントエンド V8 CDP 行カバレッジ出力・`DT-01`〜`DT-15` 全分岐 1:1 網羅監査・`specs/` 全 10 Scenario 100% 確認）を完了する
- [ ] 3.2 `se-reviewer` による Apply 完了時 Verify を実施し、`openspec/changes/player-back-navigation/reviews.md`（`apply-verify`）へ記録して最終コミットを行う
- [ ] 3.3 ユーザーへ UAT（受け入れ基準達成状況・DoD サマリ・Verify サマリ・ローカル確認手順）を提示する

## Workflow follow-up

- UAT 承認後、`/sdd-archive` により `handover.md` 作成・Gate 3 検証・`openspec archive`・PR 作成を実施する。
