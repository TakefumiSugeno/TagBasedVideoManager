# Apply 完了時 Verify フォールバックチェックリスト（OpenSpec 1.15.0 `openspec-verify-change` 準拠）

本チェックリストは、導入先環境に公式 `openspec-verify-change/SKILL.md` が存在しない（または読み取りエラー時の）場合に、`se-reviewer` が Apply 完了時 Verify で使用するフォールバック手順です。

## 検証観点（3 観点 ＋ SSoT 整合・ロールバック安全性）

1. **Completeness（網羅性）**:
   - `tasks.md` の全タスクが完了し、チェックリスト外の抜け漏れがないか。
   - `specs/**/spec.md` の全要件（`ADDED` / `MODIFIED`）が実装されているか。
   - `REMOVED` / `RENAMED` 要件について、旧仕様・旧シンボルが残存していないかをメイン仕様・実装と照合する。
2. **Correctness（正確性）**:
   - 要件ごとの実装マッピングが仕様の意図と一致しているか。
   - 全 `Scenario` に対応するテストが存在し、DoD（全件 Pass・C0/C1/C2 基準）を満たしているか。
3. **Coherence（一貫性）**:
   - `design.md` のアーキテクチャ・責務分離・I/F・エラー方針に準拠しているか。
   - プロジェクト既存のコーディングパターン・命名規約と一貫しているか。
4. **メイン仕様 SSoT 整合とロールバック安全性**:
   - 変更後の差分仕様が `openspec/specs/`（メイン仕様 SSoT）全体と矛盾・競合していないか。
   - リリース後に問題が発覚した場合、`git revert` やロールバック手順でデータ破損なく安全に復旧できるか。

## 重要度分類

- **CRITICAL**: 未完了タスク、未実装要件、削除要件の残存、リネーム要件の欠落（**阻止: `LGTM: false`**）
- **WARNING**: Scenario に対応するテスト不在（`Scenario not covered`）、仕様・設計からの乖離、SSoT 矛盾、ロールバック不能（**阻止: `LGTM: false`**）
- **SUGGESTION**: 軽微なパターン改善・将来のリファクタ候補（**進行可: `LGTM: true`**、保留時は `[HOLD-01]` タグ付与）
- **Not verified**: `Not applicable` 以外の検証証跡不足は原則 **阻止（`LGTM: false`）** として証跡を補完する。外部環境制約で検証不能かつ他に阻止事項がない場合のみ、制約理由と範囲外箇所を `[HOLD-01]` 形式で明記した条件付き `LGTM: true` として UAT でユーザー判断を仰ぐ（不承認時は差し戻す）
- **Not applicable**: `skip_specs: true` 等により該当しない観点（進行可）
