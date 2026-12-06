# Tasks: update-openspec-kit-token-efficiency

## 1. AIUtils 最新 openspec-kit 取り込み・config.yaml 手動マージ・AGENTS.md 同期

- [ ] 1.1 (`qa-tester`) 先行 Red テスト作成: `test/TagBasedVideoManager.Renamer.Tests/VerifyGateTests.fs` を新規作成し、`TagBasedVideoManager.Renamer.Tests.fsproj` へ登録して以下を実装し、適用前状態で確実に Red になる新規要件（`verify-fallback.md` 存在・廃止 5 ファイル削除・`run_propose_review.py` `roles` 対応・`config.yaml` `required_phases: [propose, apply]` & `checklist_archive.md` 参照不在・`AGENTS.md` L51 旧記載除去）の失敗と、不変条件（`< 24,000 B`・SemVer 表・`.claude/` 不在・`CLAUDE.md`/`GEMINI.md` 無改変）および `IT-02`（`openspec instructions apply` 正常＆YAML 破損異常）・`IT-04`（マーカー破損・`-EvidenceDir ..` 拒否）の検証ケースを確認する
- [ ] 1.2 (`pg-implementer`) Green 実装: 前提検証後、`D:\programming\repos\MyGitHubRepos\AIs\AIUtils\openspec-kit\install.ps1 -TargetPath . -BaseBranch develop -EvidenceDir test/TestResults/ -AgentTargets auto -Force -SkipConfig` を実行し、`openspec/config.yaml` の固有設定を保持した手動マージ、`AGENTS.md` 管理区間外 L51 旧記載（`4 ロール総括レビュー`）の新仕様同期および対象限定 Prettier 整形、4 エージェント SHA256 一致、先行テスト全 Pass を確認する
- [ ] 1.3 (`pg-reviewer` / `qa-reviewer`) Group 1 批判的レビュー（`reviews.md` 記録）および `verify-gate.ps1 -Gate apply` 通過確認・コミット

## 2. verify-gate.ps1 / verify-gate.sh の .trx 対応と複数 TestResults / TestRun_* 拡張（PS1/SH パリティ）

- [ ] 2.1 (`qa-tester`) 先行 Red テスト作成: `test_plan.md` の `UT-TRX-01`〜`11`, `UT-FRESH-01`〜`08`, `UT-GATE-01`〜`04`, `DT-01`〜`14`, `IT-03`, `ST-01`〜`04`, `E2E-01`〜`03`（隔離実 Git リポジトリ・実 MTP 準拠 TRX・ネスト `TestRun_<ts>/{Unit,Integration,E2E}`・2 プロジェクト `TestResults/`・同一秒タイブレーク・開始タグ前途中切断・`error`/`executed=0`/`outcome` 異常）を `VerifyGateTests.fs` に先行実装し、`verify-gate.ps1` および **`wsl.exe` / `bash` 経由の `verify-gate.sh`（必須実行）** の双方で Red（失敗）を確認する
- [ ] 2.2 (`pg-implementer`) Green & Refactor 実装: `openspec/scripts/verify-gate.ps1`（`Invoke-GitUtf8` 30 秒タイムアウト付き）と `openspec/scripts/verify-gate.sh`（`broken` 先行判定・線形 `O(N)` `awk` 走査）に `.trx` 完全解析・複数 `TestResults/` 自動解決・`TestRun_<ts>` ラン単位集計・診断ログ拡充・MTP 回復コマンド案内を PS1/SH パリティで実装し、`bash -n` exit 0、`PSScriptAnalyzer`（導入済みなら `PSAvoidUsingWriteHost` 抑止属性付きで 0 件、未導入時は構文解析 AST エラー 0 件で代替記録）および Group 2 テスト全 Pass を確認する
- [ ] 2.3 (`pg-reviewer` / `qa-reviewer`) Group 2 批判的レビュー（Adversarial QA・PS1/SH パリティ・30% 簡潔性検査）および `verify-gate.ps1 -Gate apply` 通過確認・コミット

## 3. scripts/common.ps1（0.0.0.0 ポート公開・範囲検証）復元と DeployScriptTests.fs / README.md 更新

- [ ] 3.1 (`qa-tester`) 先行 Red テスト作成: `test/TagBasedVideoManager.Renamer.Tests/DeployScriptTests.fs` の `UT-RUN-ARGS`（L698-700）と `IT-13`（L756）の期待値を `0.0.0.0:${port}:5620` / `0.0.0.0:5620:5620` へ更新し、あわせて `UT-PORT-02`（`New-RunArguments` の範囲外ポート `0`, `-1`, `65536` 拒否）と `UT-PORT-03`（`Resolve-WebPort` 既定 `5620` フォールバック維持・`README.md` LAN 公開注意記載確認）を追加して復元前状態で Red を確認する
- [ ] 3.2 (`pg-implementer`) Green 実装: `git stash list` で退避メッセージ `wip: scripts/common.ps1 0.0.0.0 port binding for update-openspec-kit-token-efficiency` のインデックスを特定して `git stash apply stash@{n}` でピンポイント復元（確認後 `drop`）し、`New-RunArguments` の `[int]$Port` へ `[ValidateRange(1, 65535)]` を追加、`README.md` に全インターフェース公開の背景・`deploy.sh` 据え置き理由・LAN 露出注意を追記して `DeployScriptTests` 全 Pass とフォーマットを確認する
- [ ] 3.3 (`pg-reviewer` / `qa-reviewer`) Group 3 批判的レビューおよび `verify-gate.ps1 -Gate apply` 通過確認・コミット

## 4. 全テスト・カバレッジ（DoD 一括実行）と Apply 完了時 Verify（se-reviewer）・UAT 準備

- [ ] 4.1 (`pg-implementer` / 親) DoD 一括実行: 対象限定 Prettier・`dotnet format` の後、MTP コマンドで `TagBasedVideoManager.Tests` および `TagBasedVideoManager.Renamer.Tests` の全テストをフィルタなし実行し、各プロジェクトの `TestResults/TestRun_<ts>/` へ `.trx` と Cobertura カバレッジを出力する。全テスト 100% Pass（Skip 0 件）、既存 `.NET` カバレッジ回帰なし、スクリプト側の境界値・C2（`DT-01`〜`14`）・PS1/SH パリティ・隔離実 Git E2E（`E2E-01`）の全 Pass を確認する（ライブ `-Gate archive` 通過は UAT 承認後の `sdd-archive` で実施）
- [ ] 4.2 (`se-reviewer`) Apply 完了時 Verify: 公式 `openspec-verify-change`（不在時は `.agents/skills/sdd-apply/references/verify-fallback.md`）により Completeness / Correctness / Coherence / メイン仕様 SSoT 整合 / ロールバック安全性を検証し、`reviews.md` 末尾に `apply-verify` (`LGTM: true`) を記録・コミットする
- [ ] 4.3 (親) 受け入れ基準達成状況・DoD エビデンス（出力先パス含む）・Apply Verify 結果・動作確認手順の 4 項目をユーザーへ提示し、UAT 承認を依頼する
