# 申し送り事項 (Handover): update-openspec-kit-token-efficiency

- **変更名**: `update-openspec-kit-token-efficiency`
- **日付**: 2026-12-06
- **UAT承認**: 承認済み (2026-12-06)
- **ブランチ**: `chore/update-openspec-kit-token-efficiency`
- **関連 Issue / PR**: なし（本変更の PR 作成後にリンク）

---

## 1. 変更サマリ

1. **最新 `openspec-kit`（`AIUtils` `main` @ `757a7d7`、`2026-12-03-optimize-sdd-token-efficiency` 反映済み）の取り込みとトークン効率化**:
   - 既存 4 エージェント（`.agents/`, `.github/`, `.opencode/`, `.hermes/`）の `sdd-{propose,apply,archive}` スキル・`openspec/agents/*`・`openspec/templates/*`・`AGENTS.md` 管理区間を同期し、廃止 5 ファイル（`run_archive_review.py`×4・`checklist_archive.md`）を削除した（`.claude/` 非生成、`CLAUDE.md`/`GEMINI.md` 無改変）。
   - `openspec/config.yaml` の固有設定を保持しつつ手動マージ（130 行→99 行）、`AGENTS.md`（19,365 B `< 24,000 B`）の運用記載を新ワークフロー（Apply 完了時 Verify＋UAT＋Archive 時 LLM 起動ゼロ）へ同期した。
2. **Gate 3（`verify-gate.ps1` / `verify-gate.sh`）の `.NET` `.trx`・複数 `TestResults/`・`TestRun_<ts>` ラン単位拡張と退行防止テスト常設化**:
   - 上流の `*.xml` に加え `.NET` `*.trx`（`<TestRun>`/`<Counters>`/`<ResultSummary>`、`error` 単数形、`executed<=0` 全件スキップ拒否、`outcome` ホワイトリスト、負数拒否）、複数 `TestResults/` 自動解決、`TestRun_<ts>` ラン単位集約・同一秒タイブレークを PS1/SH パリティで実装し、常設テスト `test/TagBasedVideoManager.Renamer.Tests/VerifyGateTests.fs`（56 テスト）で将来の再同期上書き退行を防ぐ仕組みを構築した。
3. **`scripts/common.ps1` の全インターフェースポート公開（`0.0.0.0:${Port}:5620`）とポート範囲検証の同梱**:
   - `New-RunArguments` に `-p 0.0.0.0:${Port}:5620` および `[ValidateRange(1, 65535)]` を追加し、`DeployScriptTests.fs`（39 テスト）と `README.md` 運用注意を更新した（`src/` および `scripts/deploy.sh` は無変更、Web / Renamer の `<Version>` 据え置き）。

---

## 2. 品質・テストエビデンス

- **変更対象テスト一式（本変更スコープ）**:
  - `dotnet test --project test/TagBasedVideoManager.Renamer.Tests/TagBasedVideoManager.Renamer.Tests.fsproj -- --filter-class "*VerifyGate*" --filter-class "*RunArgumentsScriptTests*" --filter-class "*PortHelperTests*"` → **95 / 95 件 Pass（失敗 0 / スキップ 0）**
    - `VerifyGateTests`: 56 / 56 Pass（キット整合・`.trx` 境界値・鮮度・C2 デシジョンテーブル `DT-01`〜`14`・PS1/SH パリティ・隔離実 Git E2E `E2E-01`〜`03`）
    - `RunArgumentsScriptTests` + `PortHelperTests`: 39 / 39 Pass（`0.0.0.0:${Port}:5620`・`[ValidateRange(1, 65535)]`・`README.md` 注意記載）
- **フォーマット・静的解析・Adversarial QA**:
  - Prettier（変更対象 Markdown 9 ファイル）: 0 エラー / PowerShell AST 構文解析（`verify-gate.ps1`, `common.ps1`）: 0 エラー / `bash -n verify-gate.sh`: exit 0
  - Adversarial QA（Group 2）: 破壊テスト 20/20 Guarded・ミューテーション 8/8 Killed / （Group 3）: ミューテーション 9/9 Killed
- **カバレッジ**: 変更対象はスクリプト・OpenSpec 成果物・テストコードのみ（`src/` プロダクションコード変更 0 件のため `.NET` 既存カバレッジ回帰なし。スクリプト側は C2 デシジョンテーブル `DT-01`〜`14` 100% 網羅）。
- **エビデンス出力先**: `test/TagBasedVideoManager.Renamer.Tests/TestResults/TestRun_2026-12-06_22_22_00/ChangeScope_2026-12-06_22_22_00_net10.0.trx`（Git 管理外）

---

## 3. 保留指摘・技術的負債

| 保留タグ    | 指摘元（フェーズ/タスク/役割） | 内容                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                        | 保留理由                                                                                                                                                                                   | 推奨対応時期                         |
| ----------- | ------------------------------ | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ | ------------------------------------ |
| `[HOLD-01]` | propose / Propose Review / se  | `verify-gate.sh` 側の `git` 呼び出しタイムアウト制御は環境依存（GNU `timeout` 非搭載の軽量シェル環境等での互換性制約）がある。（※複数 `TestResults/` 鮮度除外ルートの `[WARN]` 出力は Group 2 で実装済み）                                                                                                                                                                                                                                                                                                                                                                  | `verify-gate.ps1` 側は `Invoke-GitUtf8` 30 秒タイムアウト＋強制キルを実装済みだが、`verify-gate.sh` は POSIX 互換性を優先して固定依存を避けたため。                                        | 次回 `verify-gate.sh` 改修時         |
| `[HOLD-03]` | apply / Group 3 / qa           | `PRODUCTION_ENVIRONMENT.md` L70 に旧ポート表記（`-p 5620:5620`）が残存している。                                                                                                                                                                                                                                                                                                                                                                                                                                                                                            | 必須要件外の関連運用ドキュメントであり、`README.md` 側のポート公開仕様・注意記載は完了済みのため。                                                                                         | 次回ドキュメント整備時               |
| `[HOLD-04]` | apply-verify / Task 4.2 / se   | フィルタなし全件テスト実行における外部・ローカル環境依存の既存失敗（`Not verified`）：(1) `TagBasedVideoManager.Renamer.Tests` の未変更既存テスト `DeployScriptTests.fs` L1008-1160（`IT-10`, `IT-16`×2, `IT-17`×4）が Windows 上の `bash -c` 実行時に `mktemp -d` 空文字となる環境制約で 7 件失敗（他 597 件 Pass）。(2) `TagBasedVideoManager.Tests` の Playwright E2E / Scanner テストが、ローカル Git 管理外 `src/TagBasedVideoManager/appsettings.{Development,Production}.json` の実ドライブパス（`E:\e;...`）自動読込に干渉して 4〜9 件失敗（他 192〜197 件 Pass）。 | `src/` および `scripts/deploy.sh` は本変更で一切未変更、変更対象 95/95 テストは全 Pass。個人ローカル設定ファイルの無断改変やスコープ外既存テスト改変を避け、UAT 承認のもと申し送りとした。 | 別タスク（テスト環境隔離・CI整備時） |

---

## 4. 将来の改善・リファクタ候補

- `TagBasedVideoManager.Tests` の E2E テスト（`E2ETests.fs`, `MultiVideoDirsE2ETests.fs`）で `UseContentRoot` がローカル `appsettings.{Development,Production}.json` を自動読込しないよう、テスト専用環境名（例: `ASPNETCORE_ENVIRONMENT=Testing`）または隔離コンテンツルートへ分離する。
- `DeployScriptTests.fs` の既存 `IT-10`, `IT-16`, `IT-17` について、Windows 環境でも CRLF / `mktemp -d` に依存せず実行できるよう `runWslBash` 等へ統一する。
- `PRODUCTION_ENVIRONMENT.md` L70 の `-p 5620:5620` 表記を `README.md` と同期する（`[HOLD-03]`）。

---

## 5. 運用上の注意事項

### 5.1 将来 `AIUtils` から `install.ps1 -Force` で再同期した際の復旧手順

- 本リポジトリの `openspec/scripts/verify-gate.ps1` / `verify-gate.sh` には、上流 `AIUtils` にはない `.NET` `*.trx` 完全解析・複数 `TestResults/` 自動解決・`TestRun_<ts>` ラン単位集約のローカル拡張が含まれている。
- 将来 `install.ps1 -Force` で再同期すると `verify-gate.{ps1,sh}` が上流版へ上書きされ、常設テスト `VerifyGateTests.fs`（`UT-TRX-*`, `UT-FRESH-*`, `DT-01`〜`14` 等）が自動的に Red となり退行を検知する。
- **復旧手順**:
  1. 再同期直後に `git diff openspec/scripts/verify-gate.ps1 openspec/scripts/verify-gate.sh` で上書き差分を確認する。
  2. ローカル拡張を維持する場合は `git checkout HEAD -- openspec/scripts/verify-gate.ps1 openspec/scripts/verify-gate.sh` で復元するか、上流の差分と手動マージする。
  3. `dotnet test --project test/TagBasedVideoManager.Renamer.Tests/TagBasedVideoManager.Renamer.Tests.fsproj -- --filter-class "*VerifyGate*"` で全 56 件 Pass（PS1/SH パリティ含む）を確認する。

### 5.2 `scripts/common.ps1` の全インターフェースポート公開（`0.0.0.0:<Port>:5620`）に関する注意

- **変更理由**: Windows の `wslc`/WSL 境界越しおよびコンテナランタイム環境から Web コンテナへ安定接続できるよう、`scripts/common.ps1` の `New-RunArguments` で `-p 0.0.0.0:${Port}:5620` へ明示バインドし、`[ValidateRange(1, 65535)]` で範囲外ポートを早期拒否する仕様とした。
- **`scripts/deploy.sh` 据え置き理由**: Linux コンテナランタイム環境では既存の `${PORT}:5620` で期待どおり動作するため、影響範囲最小化のため据え置いた。
- **セキュリティ注意（無認証 LAN 露出）**: `0.0.0.0` バインドによりホストの全ネットワークインターフェースからポートが到達可能となる。本アプリは認証機能を持たないため、信頼できるローカルネットワーク／適切なファイアウォール設定下でのみ運用すること（`README.md` にも記載済み）。

### 5.3 ロールバック手順

- `src/` 配下のアプリケーション本体（Web / Renamer）、SQLite データベース（`metadata.db`）スキーマ、および `scripts/deploy.sh` への変更は 0 件。
- PR マージ前はブランチ破棄、マージ後は `git revert -m 1 <merge-commit>` によりデータ破損やマイグレーション不整合なく安全に原状復帰できる。
