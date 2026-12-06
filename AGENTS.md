# AGENTS

## プロジェクト概要

TagBasedVideoManager は、タグベースの動画管理システムです。バックエンドに F# (.NET 10) + Giraffe、フロントエンドに Alpine.js + Tailwind CSS、デスクトップアプリに Avalonia.FuncUI を採用しています。

## 構成

- `src/`
  - ソースコードのルートディレクトリ（F# + Giraffe プロジェクト）
- `src/wwwroot/`
  - フロントエンド静的ファイル（`index.html`, `app.js`, `app.css` 等）の配置ディレクトリ
- `test/`
  - テストコードのルートディレクトリ（xUnit + FsUnit, Playwright E2E プロジェクト）
- `test/TestResults/`
  - テスト実行エビデンスおよびカバレッジレポートの出力ディレクトリ（※Git管理対象外）
  - TRX テストレポートファイル (`TestRun_yyyy-MM-dd_HH_mm_ss_net10.0.trx`)
  - HTML カバレッジレポート (`CoverageReport/index.html`)
  - E2E テスト失敗時の画面キャプチャ画像 (`.png`)
- `assets/`
  - 静的アセット（README等で参照されるスクリーンショット画像等）の配置ディレクトリ
- `openspec/`
  - OpenSpecフレームワークのルートディレクトリ
- `openspec/config.yaml`
  - OpenSpec設定（スキーマ: `spec-driven`、運用ルール・レビュー定義）
- `openspec/specs/`
  - メイン仕様書・デルタ仕様書の配置ディレクトリ（システムの恒久的な仕様書）
- `openspec/changes/`
  - 変更管理（提案・タスク・設計・レビュー記録）の配置ディレクトリ
- `openspec/changes/archive/`
  - 完了した変更のアーカイブ
- `openspec/templates/`
  - OpenSpecレビュー・チェックリスト用テンプレート
- `openspec/agents/`
  - サブエージェント6ロールのシステムプロンプト定義
- `openspec/scripts/`
  - フェーズゲート検証スクリプト（`verify-gate.ps1`, `verify-gate.sh`）

## 利用可能なMCPサーバ

## 利用可能なSkills

- `openspec-propose` - 新しい変更の提案・計画アーティファクト生成
- `openspec-apply-change` - 変更の実装・タスク実行
- `openspec-archive-change` - 完了した変更のアーカイブ
- `openspec-sync-specs` - デルタ仕様からメイン仕様への同期
- `openspec-update-change` - 既存変更の計画見直し
- `openspec-explore` - アイデア探索・要件明確化
- `sdd-propose` - Gate 0〜1・規模レベル判定・`test_plan.md`・User/SE レビュー付き変更提案
- `sdd-apply` - 6 ロール TDD 3 権分立・C0/C1/C2 検証・Gate 2 付きタスク実装・DoD 一括実行・`se-reviewer` Apply 完了時 Verify・UAT 提示
- `sdd-archive` - UAT 承認後・LLM 起動ゼロで `handover.md` 作成・Gate 3 機械検証・PR 作成付きアーカイブ

---

## プロジェクト固有ルール

### 自動フォーマット

| ファイル種別                   | 対象拡張子                       | 使用ツール        | 実行コマンド                                            |
| ------------------------------ | -------------------------------- | ----------------- | ------------------------------------------------------- |
| **Markdown ドキュメント**      | `.md`                            | Prettier          | `npx prettier --write "**/*.md"`                        |
| **JSON 設定ファイル**          | `.json`                          | Prettier          | `npx prettier --write "**/*.json"`                      |
| **OpenSpec アーティファクト**  | `openspec/**/*.md`               | Prettier          | `npx prettier --write "openspec/**/*.md"`               |
| **Web 静的ファイル**           | `src/wwwroot/**/*.{html,js,css}` | Prettier          | `npx prettier --write "src/wwwroot/**/*.{html,js,css}"` |
| **F# / .NET ソースコード**     | `src/**/*.fs`, `test/**/*.fs`    | dotnet format     | `dotnet format whitespace` / `dotnet format`            |
| **F# ソースコード (Fantomas)** | `src/**/*.fs`, `test/**/*.fs`    | Fantomas (導入時) | `dotnet fantomas "src/**/*.fs" "test/**/*.fs"`          |

### 実装ガイドライン（本プロジェクト固有規約）

- **F# Idioms & Architecture**:
  - `Result` 型（鉄道指向プログラミング / Railway Oriented Programming）によるエラーハンドリングを徹底し、イミュータブルな設計を優先する。
  - バックエンドは F# (.NET 10) + Giraffe を採用し、非同期処理には `task { ... }` コンピュテーション式を使用する。
- **データアクセス (SQLite)**:
  - `Microsoft.Data.Sqlite` および `Dapper` を使用してSQLiteデータベースへアクセスする。
- **動画ストリーミング**:
  - `PhysicalFileResult` を利用し、`EnableRangeProcessing = true` を設定して HTTP 206 Partial Content (Range Requests) に対応させる。
- **メディア処理 (FFmpeg)**:
  - 外部プロセスとして FFmpeg を呼び出し、メタデータの取得およびサムネイル生成を行う。
- **フロントエンド (Web)**:
  - HTML5 + Alpine.js (CDN) + Tailwind CSS (CDN) による構成とし、Node.js環境やビルドツールを一切排除する。
  - 状態管理やインタラクション、インクリメンタルサーチは Alpine.js の機能で完結させる。
- **デスクトップアプリケーション (Avalonia)**:
  - F# (.NET 10) + Avalonia.FuncUI (Elmish MVU) を採用する。
  - **UI変更時のHTMLモック作成義務**:
    画面レイアウト、インタラクション、配色、コンポーネント構成等の UI/UX に変更が入る場合は、**必ず Propose フェーズまたは設計段階で HTML モックアップ（`openspec/changes/<name>/mockup.html`）を作成・更新しなければならない**。HTML モックは Tailwind CSS (CDN) + Alpine.js (CDN) を用いて、ブラウザで即座にプレビューおよび状態変化・アニメーション等のインタラクション確認が可能な単一ファイルとして作成し、ユーザーとの合意形成および実装の Single Source of Design とする。
  - **UI・モックデザイン忠実再現の原則**: 仕様書や `openspec/` 配下に UI モック（`mockup.html` 等）やデザイン詳細が定義されている場合、実装者はデザイン、テーマ（ダーク/ライトモード）、配色、レイアウト、フォント、各カードやボタンのスタイルを勝手に簡略化・改変してはならない。モックアップのデザイン・情報階層を忠実に再現すること。
  - FluentTheme のダークモードを基本とし、視認性の高いコントラストと適切な余白・コントロール高さを担保する。
- **DSL Utilization**:
  - 検索機能には DSL を活用し、宣言的な記述を行う。
- **TDD（テスト駆動開発）**:
  - **テストコードは実装コードより先行して作成する（Test First）**。フロントエンドなどテスト困難な領域については並行作成も許容するが、必ず実装完了前にテストを用意する。
  - テストフレームワーク: `xUnit` + `FsUnit`（バックエンド）、Playwright（E2E）。
  - テスト結果を TRX 形式でファイル出力する (git管理不要)。
    - 出力先：`test/TestResults/TestRun_yyyy-MM-dd_HH_mm_ss` (実行の都度作成されるタイムスタンプフォルダ)
    - ファイル名：`TestRun_yyyy-MM-dd_HH_mm_ss_net10.0.trx` (および同フォルダ内に `CoverageReport` ディレクトリとしてHTMLカバレッジレポートを出力)
    - E2Eテスト時、NGケースは画面キャプチャも取得する。
- **Environment Variables**:
  - 機密情報および環境依存の設定は `.env` で管理し、絶対にソースコードに含めない。
  - 必須環境変数:
    - 本体 (Web / Docker): `PORT`, `VIDEO_DIRS`（複数フォルダを `;` 区切りで指定）, `THUMBNAIL_DIR`, `DATABASE_PATH`
    - AI File Renamer (デスクトップアプリ): `VIDEO_DIR`（単一フォルダ指定）
- **コメント**:
  - ソースコード内のコメントは日本語で記載し、XMLドキュメントコメント形式（`///`）とする。
- **プロジェクト・依存関係管理**:
  - `.fsproj` などの設定ファイルはAIが手動で構築するのではなく、`dotnet` CLI（SDK）を活用して作成・更新する。
- **セマンティックバージョニング (SemVer 2.0.0)**:
  - Web アプリケーション（`src/TagBasedVideoManager/TagBasedVideoManager.fsproj`）とデスクトップアプリケーション（`src/TagBasedVideoManager.Renamer/TagBasedVideoManager.Renamer.fsproj`）は独立した `<Version>X.Y.Z</Version>` でバージョンを管理する。初期値は双方 `0.1.0`。
  - Web アプリは画面ヘッダー（バッジ）および `<title>` に `vX.Y.Z` を表示し、`GET /api/version`（キャッシュ抑止ヘッダー付き）経由で提供する。
  - デスクトップアプリはウィンドウタイトルバー（`base.Title`）および起動ログに `TagBasedVideoManager - AI File Renamer vX.Y.Z` を表示・出力する。
  - OpenSpec の変更規模レベルまたはユーザー指示に基づき、各プロジェクトの `.fsproj`（`<Version>`）を以下の規則に従ってインクリメントする：

| バージョン桁  | 連動トリガー                            | 対象変更内容の例                                                    | リセット規則                           |
| :------------ | :-------------------------------------- | :------------------------------------------------------------------ | :------------------------------------- |
| **X (Major)** | **L3 規模** または **ユーザー明示指示** | アーキテクチャ変更、破壊的API変更、互換性のないDB変更、ユーザー指示 | `Y`, `Z` を `0` にリセット (`X+1.0.0`) |
| **Y (Minor)** | **L2 規模**                             | 後方互換性のある新機能追加、仕様変更、UI/UX変更、通常機能改善       | `Z` を `0` にリセット (`X.Y+1.0`)      |
| **Z (Patch)** | **L1 規模**                             | 後方互換性のある不具合修正、設定微修正、typo修正、局所的リファクタ  | なし (`X.Y.Z+1`)                       |

## 参考情報

- [.NET を使用して最小限の MCP クライアントを作成する](https://learn.microsoft.com/ja-jp/dotnet/ai/quickstarts/build-mcp-client)
- [.NET Agent Skills](https://github.com/dotnet/skills)
- [Giraffe Documentation](https://giraffe.wiki/)
- [Dapper - Tutorial](https://github.com/DapperLib/Dapper)
- [Railway Oriented Programming (F# for Fun and Profit)](https://fsharpforfunandprofit.com/rop/)

---

<!-- openspec-kit:begin (install.ps1 により管理。手動編集は再同期で上書きされます) -->

## OpenSpec 運用ルール（openspec-kit）

本プロジェクトは **OpenSpec** による仕様駆動開発 (SDD) × テスト駆動開発 (TDD) を採用しています。

- **Single Source of Truth**: 仕様の正本は `openspec/specs/`。OpenSpec 管理外に仕様書・タスクを二重作成しない。
- **フェーズゲート駆動**: **Explore → [Gate 0] → Propose (`sdd-propose`) → [Gate 1] → Apply (`sdd-apply` → DoD & Verify) → [Gate 2] → UAT → Archive (`sdd-archive` / [Gate 3])** の順に進める。
- **詳細手順**: 各フェーズの詳細は `.agents/skills/sdd-{propose,apply,archive}/SKILL.md`（または `.claude/skills/`・`.github/skills/`・`.opencode/skills/`・`.hermes/skills/` 配下の同スキル、および `references/sdd-reference.md`・`references/antigravity-orchestration.md`）を参照すること。

### 主要パス構成

| パス                               | 用途                                                                                         |
| ---------------------------------- | -------------------------------------------------------------------------------------------- |
| `openspec/config.yaml`             | OpenSpec 設定（規模レベル・6ロール定義・TDD/カバレッジ基準・運用ルール）                     |
| `openspec/specs/`                  | メイン仕様（恒久仕様の SSoT）                                                                |
| `openspec/changes/<name>/`         | 変更単位成果物（`proposal`, `specs`, `design`, `test_plan`, `tasks`, `reviews`, `handover`） |
| `openspec/agents/`                 | サブエージェント6ロール定義（`qa-tester`, `pg-implementer`, `user/se/pg/qa-reviewer`）       |
| `openspec/templates/`              | `test_plan.md`, `review_record.md`, `checklist_*.md`, `handover.md`, `pr_body.md`            |
| `openspec/scripts/verify-gate.ps1` | フェーズゲート機械検証（Bash 版: `verify-gate.sh`）                                          |
| `.agents/skills/sdd-*/SKILL.md`    | SDD 実行スキル（`sdd-propose`, `sdd-apply`, `sdd-archive`）                                  |
| `test/TestResults/`                | テストエビデンス・カバレッジ出力先（Git 管理外）                                             |

### 適用規模レベル（L1 / L2 / L3）

変更開始時に `.openspec.yaml`（`level: L2` 等）と `proposal.md` へ明記する。

| レベル | 対象・規模                 | 必須成果物                                                                  | Propose / Apply 分業                                                                 |
| ------ | -------------------------- | --------------------------------------------------------------------------- | ------------------------------------------------------------------------------------ |
| **L1** | typo・設定・局所修正       | `proposal`, `tasks`（`skip_specs: true` 可）                                | Propose は `se-reviewer` のみ可 / Apply はメイン兼任可＋PG/QA・Verify                |
| **L2** | 機能追加・仕様変更・バグ   | `proposal`, `specs`, `design`, `test_plan`, `tasks`（UI時は `mockup.html`） | Propose: `user` + `se` / Apply: `qa-tester` → `pg-implementer` → PG/QA → `se` Verify |
| **L3** | アーキテクチャ・破壊的・DB | L2 全成果物 ＋ 移行計画・ロールバック手順                                   | L2 ＋ 設計変更時は `se-reviewer` 必須                                                |

### サブエージェント6ロール分業（TDD 3権分立・単一ライター原則）

| ロール             | `model_tier` / `thinking` / `write_tools` | 担当・ガードレール                                                         |
| ------------------ | ----------------------------------------- | -------------------------------------------------------------------------- |
| **qa-tester**      | `flash` / `high` / `true`                 | `specs/` と `test_plan.md` から先行 Red テスト実装（本実装編集禁止）       |
| **pg-implementer** | `flash` / `medium` / `true`               | Red テスト非改ざんで Green 実装＆Refactor（skip化・TODO残し・空catch禁止） |
| **user-reviewer**  | `pro` / `high` / `false`                  | ブラインド仕様比較・Zero-State/Error-State・UI検証（Read-only）            |
| **se-reviewer**    | `pro` / `high` / `false`                  | 故障シミュレーション・状態不整合・Apply 完了時 Verify（Read-only）         |
| **pg-reviewer**    | `pro` / `high` / `false`                  | 暗黙の仮定・例外握りつぶし告発・30%コード削減提案（Read-only）             |
| **qa-reviewer**    | `pro` / `high` / `true`                   | 破壊テスト実行（Adversarial QA）・トートロジーと甘いアサーション告発       |

- **単一ライター原則**: `reviews.md` と `tasks.md` への書き込みは親エージェント（司令塔）のみが行い、サブエージェントは `review_record.md` 形式テキストまたは作業サマリを親へ返却する。
- **差分再レビューと最大3サイクル**: Cycle 2+ は直前 `LGTM: false` ロール（および仕様変更波及ロール）のみ再実行する。3 サイクルで未解消ならユーザーへエスカレーションする。保留指摘は `[HOLD-01]` タグを付与し Archive 時に `handover.md` へ転記する。

### テスト網羅性基準（C0 / C1 / C2・結合・E2E）

- **単体**: **C0（命令）** 全体 80%+ / 差分 90%+、**C1（分岐）** 全体 80%+ / 差分 85%+、**C2（複合条件デシジョンテーブル）** 100%。境界値（`min-1`/`min`/`max`/`max+1`, 空/0件/1件, 日時）必須。外部 I/O 以外のモックとトートロジー禁止。
- **結合 / E2E**: 外部/DB 境界・Fault Injection（4xx/5xx/Timeout/切断/制約違反）・状態遷移（0-switch/1-switch）100%。`specs/` 全 Scenario 100%（Happy / Zero-State / Negative・Recovery）。`fix/*` は Root Cause 特定 → Red 再現テスト先行 → 最小修正。

### 機械的フェーズゲート（`verify-gate.ps1` / `verify-gate.sh`）

| ゲート     | 実行タイミング              | コマンド（`-Gate`）                             | 主な通過条件                                                                           |
| ---------- | --------------------------- | ----------------------------------------------- | -------------------------------------------------------------------------------------- |
| **Gate 0** | `openspec new change` 直前  | `verify-gate.ps1 -Gate pre-propose`             | 未コミット変更退避済み、最新 `develop` から切ったトピックブランチ上                    |
| **Gate 1** | Propose 合意・commit 前     | `verify-gate.ps1 -Gate propose -ChangeName <n>` | 必須成果物完備、ロール別最新 `LGTM: true`、保留タグ `[HOLD-01]` 整合                   |
| **Gate 2** | Apply グループ `[x]` 更新前 | `verify-gate.ps1 -Gate apply -ChangeName <n>`   | フォーマット/解析エラー 0、全テスト Pass、C0/C1/C2 達成、skip 0、最新 `LGTM: true`     |
| **Gate 3** | `openspec archive` 実行前   | `verify-gate.ps1 -Gate archive -ChangeName <n>` | 全タスク `[x]`、`apply-verify` `LGTM: true`、`handover.md` UAT 承認・保留転記、鮮度 OK |

### Git 操作ルールと禁止事項

- **Gate 0**: 変更退避後、`git checkout develop && git pull origin develop && git fetch --prune` で最新化し、`feature/<name>`（または `fix/`・`refactor/`・`chore/`）を作成する。
- **Commit / PR**: Gate 1・Gate 2（グループ単位）・Gate 3（Archive 後）通過後に Conventional Commits で commit。Archive 後は `git push` と `gh pr create --base develop` を実行し、人間承認後に `gh pr merge --merge --delete-branch` で統合する。
- **禁止事項**: `develop` / `main` 直作業、ゲート未通過のフェーズ移行・Archive、既存テスト改ざん・skip 化、**ユーザー承認なしの PR マージ**、`test/TestResults/` や秘密情報の commit。

<!-- openspec-kit:end -->
