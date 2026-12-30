# 申し送り事項 (Handover): player-back-navigation

- **変更名**: `player-back-navigation`
- **日付**: 2026-12-08
- **UAT承認**: 承認済み (2026-12-08)
- **ブランチ**: `feature/player-back-navigation`
- **関連 Issue / PR**: https://github.com/TakefumiSugeno/TagBasedVideoManager/issues/46 （後続テスト基盤改善 Issue: https://github.com/TakefumiSugeno/TagBasedVideoManager/issues/48）

---

## 1. 変更サマリ

モバイル・PC 共通で動画プレイヤーモーダル表示中にブラウザの「戻る」操作（戻るボタン／スワイプバック）を行った際、アプリから退出せず動画再生を停止・クリアしてプレイヤーを閉じ一覧画面にとどまるよう History API（`pushState` / `replaceState` / `back` / `popstate`）連携を導入した。あわせて Web アプリの SemVer を `0.3.0` → `0.4.0`（L2 Minor）、キャッシュバスターを `/app.js?v=6` へ更新した。

### 原因と対応

- **原因**: 動画プレイヤーの開閉をフロントエンド状態（`selectedVideo`）のみで管理しており、ブラウザ履歴スタックと連動していなかったため、再生中の戻る操作がそのまま前ページへのブラウザバック（アプリ退出）となっていた。
- **対応**:
  1. `src/TagBasedVideoManager/wwwroot/app.js` に世代トークン（`playerTokenSeq` / `activePlayerToken`）・500ms フォールバックタイマー（`pendingBackTimerId`）・遅延 Zombie `popstate` 破棄（`staleBackCount`）・構造化診断ログ（`[playerHistory]`）を備えた 3 状態機械（`idle` / `open` / `closing_back`）を実装した。
  2. 連続視聴や高速ダブルクリックでの重複 `pushState` 抑止、全 UI 閉鎖経路（404 スキャン同期ボタン含む）での履歴消化・連打耐性、高速再タップ／即再閉鎖ガード、リロード時・ブラウザ「進む」時の `replaceState` クリーンアップ、`handleVideoError` の 5 秒タイムアウト＋独立再生セッション ID（`activePlaybackId`）競合ガードを実装した。
  3. `src/TagBasedVideoManager/wwwroot/index.html` のスクリプト参照を `/app.js?v=6` へ、`src/TagBasedVideoManager/TagBasedVideoManager.fsproj` の `<Version>` を `0.4.0` へ更新した。

---

## 2. 品質・テストエビデンス

- **本変更関連テスト（E2E / Integration）**: `dotnet exec TagBasedVideoManager.Tests.dll --filter-class "*PlayerBackNavigationE2ETests*" --filter-class "*VersionE2ETests*" --filter-class "*VersionApiTests*"` → **23 件 Pass（失敗 0 / スキップ 0）**
- **全 Unit / Integration テスト**: `dotnet exec TagBasedVideoManager.Tests.dll --filter-not-class "*E2ETests*"` → **157 件 Pass（失敗 0 / スキップ 0、`ScannerTests` 34/34 含む）**
- **Adversarial QA（破壊テスト）**: Group 1（11/11 Pass）＋ Group 2（9/9 Pass）＝ **20/20 Pass（堅牢性確認）**
- **カバレッジ**:
  - .NET 全体（`TestRun_2026-12-08_00_27_00`, Unit + Integration 集計）: Cobertura XML **81.79%**（1752/2142 行）、HTML レポート **79.9%**（1518/1899 行）。※同一本番コードで E2E を含む直前ラン `TestRun_2026-12-08_00_04_00` では Cobertura XML **85.71%** / HTML **84.6%**（本変更で F# 本番ロジック変更なし）。
  - フロントエンド `app.js`（C0 / C1 / C2 / Scenario）: V8 CDP カバレッジ収集済み（`CoverageReport_Frontend/index.html` 出力）、`test_plan.md` の `DT-01`〜`DT-15` 全 15 行（C2 100%）および `specs/video-library/spec.md` 全 10 Scenario（100%）を `E2E-01`〜`E2E-14` で全件 Pass 確認済み。
- **エビデンス出力先**: `test/TestResults/TestRun_2026-12-08_00_27_00/`（`TestRun_2026-12-08_00_27_00_net10.0.trx`, `Unit_Integration_net10.0.trx`, `CoverageReport/index.html`, `CoverageReport_Frontend/index.html`）

---

## 3. 保留指摘・技術的負債

| 保留タグ    | 指摘元（フェーズ/タスク/役割） | 内容                                                                                                                                                                                                                                                                                                     | 保留理由                                                                                                                                           | 推奨対応時期                    |
| :---------- | :----------------------------- | :------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | :------------------------------------------------------------------------------------------------------------------------------------------------- | :------------------------------ |
| `[HOLD-03]` | apply-verify / Group 3 / se    | 既存スキャン系 E2E 4 件（`E2ETests.fs:593`, `MultiVideoDirsE2ETests` E2E-02〜04）が `appsettings.Development.json` L10 のローカル実ドライブ 4 フォルダを走査して 30 秒タイムアウトする外部環境制約（および最新ラン `00_27_00` では他既存 E2E を同一本番コード時点の直前ラン `00_04_00` Pass 結果で代替） | 本変更とは無関係な既存ローカル環境設定起因の制約であり、UAT にてユーザー承認済み                                                                   | 既存 E2E テストの環境分離改善時 |
| `[HOLD-04]` | apply-verify / Group 3 / se    | 既存 V8 CDP カバレッジ集計（`test/TagBasedVideoManager.Tests/E2E/E2ETests.fs:159`）が `executed.[i] <- isExecuted` で単純上書きしており複数テスト合算時に既実行行が `false` で塗りつぶされ HTML 上で過小表示される既知不具合（論理和集約へ修正が必要）                                                   | 本変更スコープ外の既存テスト基盤の負債のため、GitHub Issue #48（https://github.com/TakefumiSugeno/TagBasedVideoManager/issues/48）として起票・分離 | Issue #48 にて対応              |

※ Group 1 Cycle 1 の `[HOLD-01]`・`[HOLD-02]` は Group 1 修正時に反映・解消済みのため対象外。

---

## 4. 将来の改善・リファクタ候補

- GitHub Issue #48（https://github.com/TakefumiSugeno/TagBasedVideoManager/issues/48）: `E2ETests.GenerateFrontendCoverageReport()` の V8 CDP 範囲集約を論理和へ修正し、出力先ディレクトリ探索も最新 `test/TestResults/TestRun_*` へ統一する。
- 既存 E2E テスト（`E2ETests.fs`, `MultiVideoDirsE2ETests.fs`）が `appsettings.Development.json` のローカル実ドライブ `VIDEO_DIRS` を参照しないよう、テストサーバー構成での明示的オーバーライドを導入する。

---

## 5. 運用上の注意事項

- **ブラウザキャッシュ**: `index.html` のスクリプト参照を `/app.js?v=5` → `/app.js?v=6` へ更新済みのため、デプロイ後は通常リロードで新しいスクリプトが配信される。
- **ロールバック手順**: バックエンド API・SQLite スキーマ・永続データへの変更は一切ないため、万一問題が発生した場合は本 PR のマージコミットを `git revert` するだけでデータ破損なく安全に復旧可能（キャッシュが残る場合は `index.html` の `?v=` クエリ値をインクリメントする）。
- **監視・診断観点**: 本番ブラウザコンソールで `[playerHistory]` 接頭辞の警告ログ（History API 例外・500ms フォールバックタイマー回復・遅延 Zombie `popstate` 破棄）により異常発生時の原因追跡が可能。
