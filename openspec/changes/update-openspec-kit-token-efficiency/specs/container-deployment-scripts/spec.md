# Spec Delta: container-deployment-scripts

## ADDED Requirements

### Requirement: PowerShell コンテナ起動時の明示的全インターフェースポート公開

PowerShell デプロイ共通モジュール（`scripts/common.ps1` の `New-RunArguments`）は、Windows の `wslc`/WSL3 コンテナ境界越しでの安定到達を確保するため、ポート公開引数として `-p 0.0.0.0:<Port>:5620` を生成し、範囲外ポートの直接指定を早期拒否しなければならない（SHALL）。なお Linux ネイティブの `scripts/deploy.sh` はコンテナランタイム既定で全インターフェース公開となるため `-p ${PORT}:5620` を維持し、全インターフェース公開に伴う運用注意をドキュメントへ明記しなければならない（SHALL）。

#### Scenario: 任意有効ポートにおける 0.0.0.0:<Port>:5620 形式の公開引数生成

- **WHEN** `New-RunArguments` に有効なポート番号（`1`, `5620`, `5621`, `65535`）を渡してコンテナ起動引数を生成したとき
- **THEN** 引数配列に `"-p"` と `"0.0.0.0:<Port>:5620"` のペアが含まれ、コンテナ内部の `PORT=5620` 環境変数設定は維持されること

#### Scenario: 複数ボリュームマウントと組み合わせた起動引数生成

- **WHEN** 複数の動画フォルダマウント引数（`-v`）と `DATA_DIR` マウント引数を伴って `New-RunArguments` をポート `5620` で呼び出したとき
- **THEN** 引数配列は `run -d --name <Name> -p 0.0.0.0:5620:5620` を含み、各 `-v` マウントおよび環境変数 `VIDEO_DIRS`・`THUMBNAIL_DIR`・`DATABASE_PATH` と共存すること

#### Scenario: 境界外ポート入力時のフォールバック契約と早期拒否

- **WHEN** 設定解決関数 `Resolve-WebPort` に範囲外または不正値（`0`, `-1`, `65536`, 非数値, 空文字）が渡されたとき、および `New-RunArguments` に範囲外ポート（`0`, `-1`, `65536`）が直接渡されたとき
- **THEN** `Resolve-WebPort` は既存契約どおり既定ポート `5620` へフォールバックし、`New-RunArguments` 直接呼び出し時は `[ValidateRange(1, 65535)]` により不正な `-p` 引数を生成せず早期エラー（例外送出）で拒否すること

#### Scenario: 全インターフェース公開の背景・非対称性・セキュリティ注意の明示

- **WHEN** 変更後の `README.md` および `handover.md` のデプロイ運用記述を確認する
- **THEN** Windows 側で `0.0.0.0:<Port>:5620` を明示する理由（`wslc`/WSL3 境界での到達性確保）、Linux 側 `scripts/deploy.sh` が `${PORT}:5620` 据え置きである理由、および本 Web アプリが無認証のまま同一 LAN 等へ露出するリスク（信頼ネットワーク内利用・Windows ファイアウォール設定の注意）が明記されていること
