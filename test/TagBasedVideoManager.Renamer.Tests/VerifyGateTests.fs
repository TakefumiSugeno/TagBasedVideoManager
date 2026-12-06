namespace TagBasedVideoManager.Renamer.Tests

open System
open System.Diagnostics
open System.IO
open System.Security.Cryptography
open System.Text
open System.Text.Json
open System.Text.RegularExpressions
open Xunit
open FsUnit
open ScriptProcess

/// openspec-kit 同期・エージェント定義・設定・ゲート異常境界の検証 (UT-KIT-01〜04, IT-01, IT-02, IT-04)
module VerifyGateTests =

    /// 一時ディレクトリを作成し、テスト終了後に必ず削除する（Git pack/object 等の ReadOnly 属性を解除して削除）
    let private withTempDir (prefix: string) (action: string -> unit) =
        let dir = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}")
        Directory.CreateDirectory dir |> ignore

        try
            action dir
        finally
            try
                if Directory.Exists dir then
                    for file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories) do
                        try
                            let attrs = File.GetAttributes file
                            if attrs.HasFlag FileAttributes.ReadOnly then
                                File.SetAttributes(file, attrs &&& ~~~FileAttributes.ReadOnly)
                        with _ ->
                            ()

                    Directory.Delete(dir, true)
            with ex ->
                eprintfn "[WARN] 一時ディレクトリ削除失敗: %s (%s)" dir ex.Message

    /// UTF-8 出力エンコーディングを強制した上で pwsh スクリプトを実行する
    let private runPwshScript
        (scriptPath: string)
        (psArgs: (string * string option) list)
        (workDir: string)
        (timeoutMs: int)
        : ProcessResult =
        let renderedArgs =
            psArgs
            |> List.map (fun (flag, valueOpt) ->
                match valueOpt with
                | Some v -> $"{flag} {psq v}"
                | None -> flag)
            |> String.concat " "

        let cmd =
            $"[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false); & {psq scriptPath} {renderedArgs}; exit $LASTEXITCODE"

        run "pwsh" [ "-NoProfile"; "-NonInteractive"; "-Command"; cmd ] workDir timeoutMs

    /// PYTHONUTF8=1 / PYTHONIOENCODING=utf-8 を明示設定して Python プロセスを起動する
    let private runPython (args: string list) (workDir: string) (timeoutMs: int) : ProcessResult =
        let psi = ProcessStartInfo("python")
        args |> List.iter psi.ArgumentList.Add
        psi.WorkingDirectory <- workDir
        psi.Environment.["PYTHONUTF8"] <- "1"
        psi.Environment.["PYTHONIOENCODING"] <- "utf-8"
        psi.RedirectStandardInput <- true
        psi.RedirectStandardOutput <- true
        psi.RedirectStandardError <- true
        psi.StandardOutputEncoding <- (UTF8Encoding(false) :> Encoding)
        psi.StandardErrorEncoding <- (UTF8Encoding(false) :> Encoding)
        psi.UseShellExecute <- false
        psi.CreateNoWindow <- true

        try
            use proc = new Process()
            proc.StartInfo <- psi
            proc.Start() |> ignore
            proc.StandardInput.Close()
            let stdoutTask = proc.StandardOutput.ReadToEndAsync()
            let stderrTask = proc.StandardError.ReadToEndAsync()

            if proc.WaitForExit timeoutMs then
                { ExitCode = proc.ExitCode
                  StdOut = stdoutTask.Result
                  StdErr = stderrTask.Result }
            else
                proc.Kill true
                { ExitCode = -2
                  StdOut = ""
                  StdErr = $"python が {timeoutMs}ms 以内に終了しませんでした（強制終了）" }
        with ex ->
            { ExitCode = -1
              StdOut = ""
              StdErr = $"python を起動できません: {ex.Message}" }

    /// 指定ディレクトリの全ファイルを「相対パス(/区切り) -> SHA256(HEX)」へ変換する
    let private collectSha256Map (baseDir: string) (subDirs: string list) : Map<string, string> =
        let entries = ResizeArray<string * string>()

        for sub in subDirs do
            let target = Path.Combine(baseDir, sub)
            Assert.True(Directory.Exists target, $"必須スキルディレクトリが存在しません: {target}")

            let files =
                Directory.GetFiles(target, "*", SearchOption.AllDirectories)
                |> Array.sortBy (fun p -> p)

            for file in files do
                let rel = Path.GetRelativePath(baseDir, file).Replace('\\', '/')
                let hash = file |> File.ReadAllBytes |> SHA256.HashData |> Convert.ToHexString
                entries.Add(rel, hash)

        Map.ofSeq entries

    /// Markdown 先頭の YAML frontmatter を簡易パースし、キーと値（両端引用符除去）の Map を返す
    let private parseFrontmatter (text: string) : Map<string, string> =
        let normalized = text.Replace("\r\n", "\n")
        let m = Regex.Match(normalized, @"\A---\n([\s\S]*?)\n---(?:\n|\z)")
        Assert.True(m.Success, "YAML frontmatter (--- ... ---) が見つかりません")

        m.Groups.[1].Value.Split('\n', StringSplitOptions.RemoveEmptyEntries)
        |> Array.choose (fun line ->
            let idx = line.IndexOf(':')

            if idx > 0 then
                let k = line.Substring(0, idx).Trim()
                let v = line.Substring(idx + 1).Trim().Trim('"', '\'')
                Some(k, v)
            else
                None)
        |> Map.ofArray

    /// 指定された部分文字列の出現回数を数える
    let private countOccurrences (haystack: string) (needle: string) : int =
        let rec loop (startIndex: int) (acc: int) =
            let idx = haystack.IndexOf(needle, startIndex, StringComparison.Ordinal)
            if idx < 0 then acc else loop (idx + needle.Length) (acc + 1)

        loop 0 0

    /// AGENTS.md の openspec-kit 管理マーカー整合性を検証する純粋関数
    let private validateAgentsMarkers (text: string) : Result<int * int, string> =
        let beginMarker = "<!-- openspec-kit:begin"
        let endMarker = "<!-- openspec-kit:end -->"
        let bCount = countOccurrences text beginMarker
        let eCount = countOccurrences text endMarker

        if bCount = 0 && eCount > 0 then
            Error "begin マーカーが欠損しています"
        elif bCount > 0 && eCount = 0 then
            Error "end マーカーが欠損しています"
        elif bCount > 1 || eCount > 1 then
            Error $"マーカーが多重出現しています (begin={bCount}, end={eCount})"
        elif bCount = 0 && eCount = 0 then
            Error "マーカーが存在しません"
        else
            let beginIdx = text.IndexOf(beginMarker, StringComparison.Ordinal)
            let endIdx = text.IndexOf(endMarker, StringComparison.Ordinal)

            if beginIdx < endIdx then
                Ok(beginIdx, endIdx)
            else
                Error $"マーカーの順序が逆転しています (begin={beginIdx}, end={endIdx})"

    /// openspec CLI を OS に応じて起動する
    let private runOpenSpec (args: string list) (workDir: string) : ProcessResult =
        if OperatingSystem.IsWindows() then
            run "cmd" ("/c" :: "openspec" :: args) workDir 60000
        else
            run "openspec" args workDir 60000

    [<Fact>]
    let ``UT-KIT-01: openspec/agents 配下の全 6 ロール定義が YAML frontmatter 契約を満たし Gemini 3.8 を含まない`` () =
        let expectedRoles =
            [ "user-reviewer", ("pro", "high", "false")
              "se-reviewer", ("pro", "high", "false")
              "pg-reviewer", ("pro", "high", "false")
              "qa-reviewer", ("pro", "high", "true")
              "qa-tester", ("flash", "high", "true")
              "pg-implementer", ("flash", "medium", "true") ]

        for roleName, (expectedTier, expectedThinking, expectedWriteTools) in expectedRoles do
            let relPath = $"openspec/agents/{roleName}.md"
            let content = RepoLayout.readTextOrFail relPath
            let fm = parseFrontmatter content

            fm |> Map.tryFind "name" |> should equal (Some roleName)
            fm |> Map.tryFind "model_tier" |> should equal (Some expectedTier)
            fm |> Map.tryFind "thinking" |> should equal (Some expectedThinking)
            fm |> Map.tryFind "write_tools" |> should equal (Some expectedWriteTools)

            Regex.IsMatch(content, @"gemini\s*3\.8", RegexOptions.IgnoreCase)
            |> should equal false

    [<Fact>]
    let ``IT-01: 4 エージェントの sdd-* スキルに verify-fallback.md が展開され全ファイル集合と SHA256・主要規定が一致する`` () =
        let sddDirs = [ "sdd-propose"; "sdd-apply"; "sdd-archive" ]
        let agents = [ ".agents"; ".github"; ".opencode"; ".hermes" ]

        let baselineSkillsDir = RepoLayout.pathOf ".agents/skills"
        let baselineMap = collectSha256Map baselineSkillsDir sddDirs

        let fallbackKey = "sdd-apply/references/verify-fallback.md"
        Assert.True(baselineMap.ContainsKey fallbackKey, $"必須ファイルが不足しています: .agents/skills/{fallbackKey}")
        let fallbackPath = RepoLayout.pathOf $".agents/skills/{fallbackKey}"
        Assert.True((FileInfo(fallbackPath).Length > 0L), $"verify-fallback.md が空です: {fallbackPath}")

        let fallbackText = File.ReadAllText(fallbackPath, Encoding.UTF8)

        for kw in [ "Completeness"; "Correctness"; "Coherence"; "CRITICAL" ] do
            fallbackText |> should contain kw

        let archiveSkillText = RepoLayout.readTextOrFail ".agents/skills/sdd-archive/SKILL.md"
        archiveSkillText |> should contain "LLM サブエージェント"
        archiveSkillText |> should contain "起動ゼロ"
        archiveSkillText |> should not' (contain "run_archive_review.py")

        let applySkillText = RepoLayout.readTextOrFail ".agents/skills/sdd-apply/SKILL.md"

        for kw in [ "verify-fallback.md"; "apply-verify"; "UAT" ] do
            applySkillText |> should contain kw

        for agent in agents do
            let skillsDir = RepoLayout.pathOf $"{agent}/skills"
            let actualMap = collectSha256Map skillsDir sddDirs

            let missing =
                baselineMap
                |> Map.keys
                |> Seq.filter (fun k -> not (actualMap.ContainsKey k))
                |> Seq.toList

            let extra =
                actualMap
                |> Map.keys
                |> Seq.filter (fun k -> not (baselineMap.ContainsKey k))
                |> Seq.toList

            Assert.True(missing.IsEmpty, $"{agent}/skills に不足ファイルがあります: {missing}")
            Assert.True(extra.IsEmpty, $"{agent}/skills に余剰ファイルがあります: {extra}")

            for KeyValue(rel, expectedHash) in baselineMap do
                let actualHash = actualMap.[rel]
                Assert.True((actualHash = expectedHash), $"{agent}/skills/{rel} の SHA256 が .agents/skills/{rel} と一致しません")

    [<Fact>]
    let ``UT-KIT-01: 廃止 5 ファイルが削除されている`` () =
        let obsoleteFiles =
            [ ".agents/skills/sdd-archive/scripts/run_archive_review.py"
              ".github/skills/sdd-archive/scripts/run_archive_review.py"
              ".opencode/skills/sdd-archive/scripts/run_archive_review.py"
              ".hermes/skills/sdd-archive/scripts/run_archive_review.py"
              "openspec/templates/checklist_archive.md" ]

        for rel in obsoleteFiles do
            let full = RepoLayout.pathOf rel
            Assert.False(File.Exists full, $"廃止対象ファイルが残存しています: {rel}")

    [<Fact>]
    let ``UT-KIT-01: .claude 不在・.gemini 非汚染・入口ファイル無改変・opsx 共存が不変条件として維持される`` () =
        Assert.False(Directory.Exists(RepoLayout.pathOf ".claude"), ".claude ディレクトリは生成されてはなりません")

        for sddDir in [ "sdd-propose"; "sdd-apply"; "sdd-archive" ] do
            let geminiSdd = RepoLayout.pathOf $".gemini/skills/{sddDir}"
            Assert.False(Directory.Exists geminiSdd, $".gemini/skills 配下に {sddDir} を配置してはなりません")

        (RepoLayout.readTextOrFail "CLAUDE.md").Trim() |> should equal "@AGENTS.md"
        (RepoLayout.readTextOrFail "GEMINI.md").Trim() |> should equal "@AGENTS.md"

        let wfDir = RepoLayout.pathOf ".agents/workflows"
        Assert.True(Directory.Exists wfDir, ".agents/workflows が存在しません")

        let wfFiles =
            Directory.GetFiles(wfDir, "*", SearchOption.TopDirectoryOnly)
            |> Array.map Path.GetFileName

        wfFiles |> Array.exists (fun f -> f.StartsWith("sdd-", StringComparison.OrdinalIgnoreCase)) |> should equal false
        wfFiles |> Array.exists (fun f -> f.Contains(".bak", StringComparison.OrdinalIgnoreCase)) |> should equal false
        wfFiles |> Array.contains "opsx-propose.md" |> should equal true
        wfFiles |> Array.contains "opsx-apply.md" |> should equal true

    [<Fact>]
    let ``UT-KIT-02: run_propose_review.py を通常 python で直接起動すると終了コード 2 で安全停止する`` () =
        let scriptPath = RepoLayout.pathOf ".agents/skills/sdd-propose/scripts/run_propose_review.py"
        Assert.True(File.Exists scriptPath, $"必須スクリプトが存在しません: {scriptPath}")

        let res = runPython [ scriptPath ] (RepoLayout.repoRoot ()) 30000
        Assert.True((res.ExitCode = 2), $"終了コードは 2 であるべきです (actual={res.ExitCode})\nSTDOUT: {res.StdOut}\nSTDERR: {res.StdErr}")
        res.StdErr |> should contain "run_workflow"
        res.StdErr |> should contain "invoke_subagent"

    /// run_propose_review.py へモック globals を注入して実行する Python ハーネス
    let private runProposeReviewHarness (argsExpr: string) : ProcessResult =
        let scriptPath = RepoLayout.pathOf ".agents/skills/sdd-propose/scripts/run_propose_review.py"
        Assert.True(File.Exists scriptPath, $"必須スクリプトが存在しません: {scriptPath}")

        let escapedPath = scriptPath.Replace("\\", "\\\\").Replace("'", "\\'")

        let harness =
            $"""
import json
import sys

calls = []
def mock_agent(prompt, schema, role, model):
    calls.append({{"prompt": prompt, "role": role, "model": model}})
    return f"ok:{{role}}"

def mock_parallel(roles, fn):
    return [fn(r) for r in roles]

ns = {{
    "__name__": "__main__",
    "agent": mock_agent,
    "parallel": mock_parallel,
    "args": {argsExpr},
}}

with open('{escapedPath}', 'r', encoding='utf-8') as f:
    code = f.read()

try:
    exec(compile(code, '{escapedPath}', 'exec'), ns)
    print(json.dumps({{"status": "ok", "calls": calls}}, ensure_ascii=False))
except ValueError as e:
    print(json.dumps({{"status": "value_error", "error": str(e)}}, ensure_ascii=False))
"""

        runPython [ "-c"; harness ] (RepoLayout.repoRoot ()) 30000

    /// run_propose_review.py のモックエージェント呼び出し 1 件を検証する共通ヘルパー
    let private assertProposeRoleCall
        (call: JsonElement)
        (expectedRole: string)
        (expectedSections: string list)
        (forbiddenSections: string list)
        =
        call.GetProperty("role").GetString() |> should equal expectedRole
        call.GetProperty("model").GetString() |> should equal "pro"

        let prompt = call.GetProperty("prompt").GetString()
        prompt |> should contain $"openspec/agents/{expectedRole}.md"
        prompt |> should contain "sample-change"
        prompt |> should contain "checklist_propose.md"
        prompt |> should contain "review_record.md"

        for sec in expectedSections do
            prompt |> should contain sec

        for sec in forbiddenSections do
            prompt |> should not' (contain sec)

    [<Fact>]
    let ``UT-KIT-02: run_propose_review.py は単一ロール指定時に該当ロールのみ担当セクション限定で起動する`` () =
        let cases =
            [ "se-reviewer", [ "## 2."; "## 3."; "## 5." ], [ "## 1."; "## 4." ]
              "user-reviewer", [ "## 1."; "## 4." ], [ "## 2."; "## 3."; "## 5." ] ]

        for roleName, expectedSections, forbiddenSections in cases do
            let res = runProposeReviewHarness $"{{'change_name': 'sample-change', 'roles': ['{roleName}']}}"
            Assert.True((res.ExitCode = 0), $"ハーネス実行に失敗しました (exit={res.ExitCode}):\nSTDERR: {res.StdErr}\nSTDOUT: {res.StdOut}")

            use doc = JsonDocument.Parse(res.StdOut.Trim())
            doc.RootElement.GetProperty("status").GetString() |> should equal "ok"
            let calls = doc.RootElement.GetProperty("calls")
            calls.GetArrayLength() |> should equal 1
            assertProposeRoleCall calls.[0] roleName expectedSections forbiddenSections

    [<Fact>]
    let ``UT-KIT-02: run_propose_review.py は roles 省略時に既定 2 ロールを、カンマ区切り文字列指定時に指定順 2 ロールを起動する`` () =
        let cases =
            [ "{'change_name': 'sample-change'}", [ "user-reviewer"; "se-reviewer" ]
              "{'change_name': 'sample-change', 'roles': 'se-reviewer, user-reviewer'}", [ "se-reviewer"; "user-reviewer" ] ]

        for argsExpr, expectedOrder in cases do
            let res = runProposeReviewHarness argsExpr
            Assert.True((res.ExitCode = 0), $"ハーネス実行に失敗しました (exit={res.ExitCode}):\nSTDERR: {res.StdErr}\nSTDOUT: {res.StdOut}")

            use doc = JsonDocument.Parse(res.StdOut.Trim())
            doc.RootElement.GetProperty("status").GetString() |> should equal "ok"
            let calls = doc.RootElement.GetProperty("calls")
            calls.GetArrayLength() |> should equal 2

            expectedOrder
            |> List.iteri (fun idx roleName ->
                let expectedSecs, forbiddenSecs =
                    if roleName = "user-reviewer" then
                        [ "## 1."; "## 4." ], [ "## 2."; "## 3."; "## 5." ]
                    else
                        [ "## 2."; "## 3."; "## 5." ], [ "## 1."; "## 4." ]

                assertProposeRoleCall calls.[idx] roleName expectedSecs forbiddenSecs)

    [<Theory>]
    [<InlineData("{'change_name': 'sample-change', 'roles': ['unknown-reviewer']}", "roles")>]
    [<InlineData("{'change_name': 'sample-change', 'roles': []}", "roles")>]
    [<InlineData("{'change_name': 'sample-change', 'roles': 123}", "roles")>]
    [<InlineData("{'change_name': 'sample-change', 'roles': [123]}", "roles")>]
    [<InlineData("{'change_name': '../evil'}", "change_name")>]
    [<InlineData("{'change_name': ''}", "change_name")>]
    [<InlineData("{'change_name': 'bad name'}", "change_name")>]
    let ``UT-KIT-02: run_propose_review.py は未知ロール・空 roles・不正型・不正 change_name を原因語付き ValueError で拒否する``
        (argsExpr: string, expectedCause: string)
        =
        let res = runProposeReviewHarness argsExpr
        Assert.True((res.ExitCode = 0), $"ハーネス実行に失敗しました (exit={res.ExitCode}):\nSTDERR: {res.StdErr}\nSTDOUT: {res.StdOut}")

        use doc = JsonDocument.Parse(res.StdOut.Trim())
        doc.RootElement.GetProperty("status").GetString() |> should equal "value_error"
        let errMsg = doc.RootElement.GetProperty("error").GetString()
        errMsg |> should contain expectedCause

    [<Fact>]
    let ``UT-KIT-03: AGENTS.md とテンプレート 3 種が UTF-8 BOM なし・24,000B 未満・マーカー整合・新フロー規約保持を満たす`` () =
        let full = RepoLayout.pathOf "AGENTS.md"
        Assert.True(File.Exists full, "AGENTS.md が存在しません")

        let bytes = File.ReadAllBytes full
        let hasBom = bytes.Length >= 3 && bytes.[0] = 0xEFuy && bytes.[1] = 0xBBuy && bytes.[2] = 0xBFuy
        hasBom |> should equal false
        Assert.True((bytes.Length < 24000), $"AGENTS.md が 24,000 バイト以上です: {bytes.Length} bytes")

        let text = Encoding.UTF8.GetString bytes
        text |> should not' (contain "4 ロール総括レビュー")

        let beginIdx, endIdx =
            match validateAgentsMarkers text with
            | Ok pair -> pair
            | Error err -> failwith $"AGENTS.md の管理マーカーが不正です: {err}"

        let endMarker = "<!-- openspec-kit:end -->"
        let outside = text.Substring(0, beginIdx)

        for required in
            [ "TagBasedVideoManager"
              "F# (.NET 10)"
              "Avalonia.FuncUI"
              "dotnet format"
              "test/TestResults/"
              "セマンティックバージョニング"
              "L3 規模"
              "L2 規模"
              "L1 規模"
              "sdd-archive"
              "LLM"
              "handover.md"
              "Gate 3" ] do
            outside |> should contain required

        outside |> should not' (contain "4 ロール総括レビュー")

        let inside = text.Substring(beginIdx, endIdx + endMarker.Length - beginIdx)

        for required in [ "C0"; "C1"; "C2"; "単一ライター"; "verify-gate.ps1"; "apply-verify" ] do
            inside |> should contain required

        let afterEnd = text.Substring(endIdx + endMarker.Length)
        Assert.True(String.IsNullOrWhiteSpace afterEnd, $"AGENTS.md の end マーカー後方に余計な本文があります: {afterEnd}")

        // テンプレート 3 種検証
        let testPlanText = RepoLayout.readTextOrFail "openspec/templates/test_plan.md"

        let tpHeadings =
            Regex.Matches(testPlanText.Replace("\r\n", "\n"), @"(?m)^##\s+.+$")
            |> Seq.cast<Match>
            |> Seq.map (fun m -> m.Value.Trim())
            |> Seq.toList

        tpHeadings.Length |> should equal 3
        Assert.False(Regex.IsMatch(testPlanText, @"(?m)^#{2,4}\s+.*(個別入力|入力データ|期待結果|テストケース一覧)"), "test_plan.md に個別入力/期待値表セクションが存在します")
        Assert.False(Regex.IsMatch(testPlanText, @"(?m)^\|\s*(入力|期待値|期待結果)\s*\|"), "test_plan.md に個別入力/期待値表テーブルが存在します")

        let reviewRecordText = RepoLayout.readTextOrFail "openspec/templates/review_record.md"
        reviewRecordText |> should contain "解消済み保留タグ"
        reviewRecordText |> should contain "[HOLD-01]"

        let handoverText = RepoLayout.readTextOrFail "openspec/templates/handover.md"
        handoverText |> should contain "UAT承認"
        handoverText |> should contain "[HOLD-01]"

    [<Fact>]
    let ``UT-KIT-04: openspec/config.yaml が新フロー設定と固有設定を両立し廃止参照を持たない`` () =
        let text = RepoLayout.readTextOrFail "openspec/config.yaml"
        let normalized = text.Replace("\r\n", "\n")

        Assert.True(
            Regex.IsMatch(normalized, @"(?m)^\s*required_phases:\s*\[\s*propose\s*,\s*apply\s*\]\s*$"),
            "openspec/config.yaml の required_phases が [propose, apply] ではありません"
        )

        Assert.True(
            Regex.IsMatch(
                normalized,
                @"(?m)^\s*verify_fallback:\s*""\.agents/skills/sdd-apply/references/verify-fallback\.md""\s*$"
            ),
            "openspec/config.yaml の verify_fallback が完全一致しません"
        )

        let checklistMatch =
            Regex.Match(normalized, @"(?ms)^    checklist:\n((?:      [^\n]+\n?)+)")

        Assert.True(checklistMatch.Success, "openspec/config.yaml に checklist セクションが見つかりません")
        let checklistBlock = checklistMatch.Groups.[1].Value
        Assert.False(Regex.IsMatch(checklistBlock, @"(?m)^\s*archive\s*:"), "checklist 配下に archive キーが残存しています")
        Assert.False(File.Exists(RepoLayout.pathOf "openspec/templates/checklist_archive.md"), "checklist_archive.md が残存しています")

        let expectedRolePhases =
            [ "user-reviewer", "propose"
              "se-reviewer", "propose, apply"
              "pg-reviewer", "apply"
              "qa-reviewer", "apply" ]

        for roleName, expectedPhases in expectedRolePhases do
            let pattern =
                $"(?ms)- name:\\s*{Regex.Escape roleName}\\s*\\n(?:(?!\\s*- name:).)*?^\\s*phases:\\s*\\[\\s*{Regex.Escape expectedPhases}\\s*\\]"

            Assert.True(
                Regex.IsMatch(normalized, pattern),
                $"openspec/config.yaml の {roleName} の phases が [{expectedPhases}] ではありません"
            )

        normalized |> should not' (contain "checklist_archive.md")
        normalized |> should not' (contain "{{BASE_BRANCH}}")
        normalized |> should not' (contain "技術スタック: TODO")

        for required in [ "F#"; "Avalonia.FuncUI"; "SemVer"; "test/TestResults/"; "mockup.html"; "chore" ] do
            normalized |> should contain required

    [<Fact>]
    let ``IT-02: openspec instructions apply --json が正常読込でき、壊れた YAML 注入時は警告または非 0 終了で検知される`` () =
        let normal =
            runOpenSpec
                [ "instructions"; "apply"; "--change"; "update-openspec-kit-token-efficiency"; "--json" ]
                (RepoLayout.repoRoot ())

        Assert.True((normal.ExitCode = 0), $"openspec instructions apply が失敗しました (exit={normal.ExitCode}): {normal.StdErr}")
        normal.StdErr.Trim() |> should equal ""

        use normalDoc = JsonDocument.Parse(normal.StdOut)
        let mutable ctxEl = Unchecked.defaultof<JsonElement>
        Assert.True(normalDoc.RootElement.TryGetProperty("context", &ctxEl), "正常系 JSON に context プロパティがありません")
        let ctxText = ctxEl.GetString()
        Assert.False(String.IsNullOrWhiteSpace ctxText, "正常系の context が空です")
        ctxText |> should contain "F#"

        withTempDir "tbvm-openspec-bad-yaml" (fun tmp ->
            let changeDir = Path.Combine(tmp, "openspec", "changes", "dummy")
            Directory.CreateDirectory changeDir |> ignore
            File.WriteAllText(Path.Combine(tmp, "openspec", "config.yaml"), "schema: spec-driven\ncontext: [\n  broken: 'unterminated\n")
            File.WriteAllText(Path.Combine(changeDir, ".openspec.yaml"), "schema: spec-driven\ncreated: 2026-12-06\n")
            File.WriteAllText(Path.Combine(changeDir, "tasks.md"), "- [ ] 1.1 test\n")

            let broken = runOpenSpec [ "instructions"; "apply"; "--change"; "dummy"; "--json" ] tmp

            if broken.ExitCode = 0 then
                Assert.True(
                    broken.StdErr.Contains("could not parse", StringComparison.OrdinalIgnoreCase)
                    || broken.StdErr.Contains("Warning", StringComparison.OrdinalIgnoreCase),
                    $"壊れた YAML に対する警告が stderr に出力されませんでした: {broken.StdErr}"
                )

                use brokenDoc = JsonDocument.Parse(broken.StdOut)
                let mutable brokenCtx = Unchecked.defaultof<JsonElement>

                let hasNonEmptyCtx =
                    brokenDoc.RootElement.TryGetProperty("context", &brokenCtx)
                    && brokenCtx.ValueKind = JsonValueKind.String
                    && not (String.IsNullOrWhiteSpace(brokenCtx.GetString()))

                hasNonEmptyCtx |> should equal false
            else
                Assert.True((broken.ExitCode > 0), $"異常終了時は正の終了コードであるべきです (actual={broken.ExitCode}, stderr={broken.StdErr})")
                let combined = broken.StdErr + broken.StdOut
                Assert.False(String.IsNullOrWhiteSpace combined, "異常終了時はエラー出力が必要です"))

    [<Fact>]
    let ``IT-04: verify-gate.ps1 は正常 -EvidenceDir で通過し、ルート外・.. 指定を終了コード 1 で拒否する`` () =
        let verifyScript = RepoLayout.pathOf "openspec/scripts/verify-gate.ps1"
        Assert.True(File.Exists verifyScript, $"必須スクリプトが存在しません: {verifyScript}")

        withTempDir "tbvm-gate-evdir" (fun tmp ->
            let changeDir = Path.Combine(tmp, "openspec", "changes", "dummy")
            let specDir = Path.Combine(changeDir, "specs", "demo")
            let evDir = Path.Combine(tmp, "test-results")
            Directory.CreateDirectory specDir |> ignore
            Directory.CreateDirectory evDir |> ignore

            let utf8NoBom = UTF8Encoding(false)
            File.WriteAllText(Path.Combine(changeDir, ".openspec.yaml"), "schema: spec-driven\nlevel: L2\n", utf8NoBom)
            File.WriteAllText(Path.Combine(changeDir, "proposal.md"), "# Dummy\n", utf8NoBom)

            File.WriteAllText(
                Path.Combine(specDir, "spec.md"),
                "## ADDED Requirements\n\n### Requirement: Demo\nDemo requirement.\n\n#### Scenario: Happy\n- **GIVEN** ready\n- **WHEN** run\n- **THEN** ok\n",
                utf8NoBom
            )

            File.WriteAllText(Path.Combine(changeDir, "design.md"), "# Design\n", utf8NoBom)
            File.WriteAllText(Path.Combine(changeDir, "test_plan.md"), "# テスト計画書: dummy\n", utf8NoBom)
            File.WriteAllText(Path.Combine(changeDir, "tasks.md"), "- [x] 1.1 done\n", utf8NoBom)

            File.WriteAllText(
                Path.Combine(changeDir, "reviews.md"),
                "# レビュー記録\n\n- **日時**: 2026-12-06\n- **フェーズ**: apply-verify\n- **レビュアー**: se (se-reviewer)\n- **使用プロトコル**: .agents/skills/sdd-apply/references/verify-fallback.md\n- **対象成果物**: openspec/\n\n- **LGTM**: true\n",
                utf8NoBom
            )

            File.WriteAllText(
                Path.Combine(changeDir, "handover.md"),
                "# 申し送り事項: dummy\n\n- **変更名**: `dummy`\n- **日付**: 2026-12-06\n- **UAT承認**: 承認済み (2026-12-06)\n",
                utf8NoBom
            )

            File.WriteAllText(
                Path.Combine(evDir, "res.xml"),
                "<?xml version=\"1.0\" encoding=\"utf-8\"?><testsuite name=\"demo\" tests=\"1\" failures=\"0\" errors=\"0\" />",
                utf8NoBom
            )

            let runGate (evidenceArg: string) =
                runPwshScript
                    verifyScript
                    [ "-Gate", Some "archive"
                      "-ChangeName", Some "dummy"
                      "-TargetPath", Some tmp
                      "-EvidenceDir", Some evidenceArg
                      "-SkipGitCheck", None ]
                    (RepoLayout.repoRoot ())
                    30000

            let okRes = runGate "test-results"
            Assert.True((okRes.ExitCode = 0), $"正常な -EvidenceDir \"test-results\" で PASSED すべきです (exit={okRes.ExitCode})\nSTDOUT:\n{okRes.StdOut}\nSTDERR:\n{okRes.StdErr}")
            okRes.StdOut |> should contain "PASSED"

            let outsideAbs = Path.GetFullPath(Path.Combine(tmp, "..", $"tbvm-outside-{Guid.NewGuid():N}"))

            for badArg in [ ".."; "sub/../../outside"; outsideAbs ] do
                let badRes = runGate badArg
                Assert.True((badRes.ExitCode = 1), $"不正な -EvidenceDir '{badArg}' は終了コード 1 で拒否されるべきです (actual={badRes.ExitCode})\nSTDOUT:\n{badRes.StdOut}\nSTDERR:\n{badRes.StdErr}")
                let combined = badRes.StdOut + "\n" + badRes.StdErr
                combined |> should contain "不正な -EvidenceDir 指定")

    /// 外部 install.ps1 パスを環境変数または既定パスから解決する
    let private resolveExternalInstallerPath () : string =
        let fromEnv = Environment.GetEnvironmentVariable("OPENSPEC_KIT_INSTALLER")

        if String.IsNullOrWhiteSpace fromEnv then
            @"D:\programming\repos\MyGitHubRepos\AIs\AIUtils\openspec-kit\install.ps1"
        else
            fromEnv.Trim()

    /// 外部 install.ps1 が存在し、かつ現プロセスから読み取り可能か判定する（サンドボックス・DevContainer 両対応）
    let private canReadExternalInstaller (path: string) : bool =
        if not (File.Exists path) then
            false
        else
            try
                use _ = File.OpenRead path
                true
            with
            | :? UnauthorizedAccessException
            | :? IOException -> false

    [<Fact>]
    let ``IT-04: AGENTS.md マーカー破損 4 パターンを検知し、install.ps1 実行可能環境では非 0 終了・修復案内・二重追記なしを実検証する`` () =
        let validSample = "# AGENTS\n\n<!-- openspec-kit:begin (ok) -->\nbody\n<!-- openspec-kit:end -->\n"

        match validateAgentsMarkers validSample with
        | Ok _ -> ()
        | Error err -> failwith $"正常 1 ペアのマーカー検証が失敗しました: {err}"

        let brokenCases =
            [ "begin のみ欠損", "# AGENTS\n\n# Custom\n<!-- openspec-kit:end -->\n"
              "end のみ欠損", "# AGENTS\n\n<!-- openspec-kit:begin (broken) -->\n# Custom\n"
              "多重出現",
              "# AGENTS\n\n<!-- openspec-kit:begin (1) -->\nA\n<!-- openspec-kit:end -->\n<!-- openspec-kit:begin (2) -->\nB\n<!-- openspec-kit:end -->\n"
              "順序逆転", "# AGENTS\n\n<!-- openspec-kit:end -->\n# Custom\n<!-- openspec-kit:begin (reversed) -->\n" ]

        for label, brokenContent in brokenCases do
            match validateAgentsMarkers brokenContent with
            | Ok _ -> failwith $"破損パターン「{label}」をエラー検知できませんでした"
            | Error _ -> ()

        let installer = resolveExternalInstallerPath ()

        if canReadExternalInstaller installer then
            for label, brokenAgentsContent in brokenCases do
                withTempDir "tbvm-broken-marker" (fun tmp ->
                    Directory.CreateDirectory(Path.Combine(tmp, "openspec")) |> ignore
                    Directory.CreateDirectory(Path.Combine(tmp, ".agents", "skills")) |> ignore
                    File.WriteAllText(Path.Combine(tmp, "openspec", "config.yaml"), "schema: spec-driven\n")

                    let agentsPath = Path.Combine(tmp, "AGENTS.md")
                    File.WriteAllText(agentsPath, brokenAgentsContent, UTF8Encoding(false))

                    let res =
                        runPwshScript
                            installer
                            [ "-TargetPath", Some tmp
                              "-AgentTargets", Some "antigravity"
                              "-Force", None
                              "-SkipConfig", None ]
                            (RepoLayout.repoRoot ())
                            60000

                    Assert.True((res.ExitCode <> 0), $"破損パターン「{label}」では非 0 終了すべきです (exit={res.ExitCode})")
                    let combined = res.StdErr + "\n" + res.StdOut
                    combined |> should contain "マーカー"
                    combined |> should contain "修復"
                    File.ReadAllText(agentsPath, UTF8Encoding(false)) |> should equal brokenAgentsContent)
        else
            eprintfn "[INFO] 外部 install.ps1 が読み取り不可のため実プロセス検証を省略し、純粋マーカー検証のみ実施しました: %s" installer

    // =========================================================================
    // Group 2: verify-gate.{ps1,sh} Gate 3 拡張 (.trx / 複数 TestResults / TestRun_* / PS1-SH パリティ)
    // =========================================================================

    /// verify-gate.sh を実行する Bash ランナー種別
    type private BashRunner =
        | GitBash of exePath: string
        | WslBash of exePath: string

    /// Windows 環境における Bash 実行バイナリを「C:\Program Files\Git\bin\bash.exe -> git --exec-path 基準 -> wsl.exe」の優先順で解決する
    let private resolveBashRunner () : BashRunner =
        if not (OperatingSystem.IsWindows()) then
            GitBash "bash"
        else
            let preferredGitBash = @"C:\Program Files\Git\bin\bash.exe"

            if File.Exists preferredGitBash then
                GitBash preferredGitBash
            else
                let execPathRes = run "git" [ "--exec-path" ] (RepoLayout.repoRoot ()) 10000

                let gitBashFromExecPath =
                    if execPathRes.ExitCode = 0 then
                        let execDir = execPathRes.StdOut.Trim()

                        let candidates =
                            [ Path.GetFullPath(Path.Combine(execDir, "..", "..", "..", "bin", "bash.exe"))
                              Path.GetFullPath(Path.Combine(execDir, "..", "..", "bin", "bash.exe"))
                              Path.GetFullPath(Path.Combine(execDir, "..", "..", "..", "usr", "bin", "bash.exe")) ]

                        candidates |> List.tryFind File.Exists
                    else
                        None

                match gitBashFromExecPath with
                | Some p -> GitBash p
                | None ->
                    let wslSys = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "wsl.exe")

                    if File.Exists wslSys then
                        WslBash wslSys
                    else
                        WslBash "wsl.exe"

    let private cachedBashRunner = lazy (resolveBashRunner ())

    /// Windows パスを実行対象の Bash ランナー向けパスへ変換する（Git Bash はスラッシュ変換、WSL は wslpath 変換）
    let private toBashPath (runner: BashRunner) (winPath: string) : string =
        match runner with
        | GitBash _ -> winPath.Replace('\\', '/')
        | WslBash wslExe ->
            if OperatingSystem.IsWindows() && Path.IsPathRooted winPath then
                let res = run wslExe [ "-e"; "wslpath"; "-a"; "-u"; winPath ] (RepoLayout.repoRoot ()) 10000
                Assert.True((res.ExitCode = 0), $"wslpath 変換に失敗しました ({winPath}): {res.StdErr}")
                res.StdOut.Trim()
            else
                winPath.Replace('\\', '/')

    /// verify-gate.ps1 を実実行する共通ヘルパー
    let private runPsGate
        (targetDir: string)
        (gate: string)
        (changeNameOpt: string option)
        (evidenceDirOpt: string option)
        (skipGitCheck: bool)
        (extraArgs: (string * string option) list)
        : ProcessResult =
        let verifyPs1 = RepoLayout.pathOf "openspec/scripts/verify-gate.ps1"
        Assert.True(File.Exists verifyPs1, $"必須スクリプトが存在しません: {verifyPs1}")

        let args =
            [ yield ("-Gate", Some gate)
              match changeNameOpt with
              | Some c -> yield ("-ChangeName", Some c)
              | None -> ()
              yield ("-TargetPath", Some targetDir)
              match evidenceDirOpt with
              | Some e -> yield ("-EvidenceDir", Some e)
              | None -> ()
              if skipGitCheck then
                  yield ("-SkipGitCheck", None)
              yield! extraArgs ]

        runPwshScript verifyPs1 args (RepoLayout.repoRoot ()) 60000

    /// verify-gate.sh を実実行する共通ヘルパー（Git Bash または WSL 経由）
    let private runShGate
        (targetDir: string)
        (gate: string)
        (changeNameOpt: string option)
        (evidenceDirOpt: string option)
        (skipGitCheck: bool)
        (extraArgs: (string * string option) list)
        : ProcessResult =
        let verifySh = RepoLayout.pathOf "openspec/scripts/verify-gate.sh"
        Assert.True(File.Exists verifySh, $"必須スクリプトが存在しません: {verifySh}")

        let runner = cachedBashRunner.Value
        let shUnix = toBashPath runner verifySh
        let targetUnix = toBashPath runner targetDir

        let evUnixOpt =
            evidenceDirOpt
            |> Option.map (fun ev ->
                if Path.IsPathRooted ev then
                    toBashPath runner ev
                else
                    ev.Replace('\\', '/'))

        let cliArgs =
            [ yield shUnix
              yield "--gate"
              yield gate
              match changeNameOpt with
              | Some c ->
                  yield "--change-name"
                  yield c
              | None -> ()
              yield "--target-path"
              yield targetUnix
              match evUnixOpt with
              | Some ev ->
                  yield "--evidence-dir"
                  yield ev
              | None -> ()
              if skipGitCheck then
                  yield "--skip-git-check"
              for k, vOpt in extraArgs do
                  yield k
                  match vOpt with
                  | Some v -> yield v
                  | None -> () ]

        match runner with
        | GitBash exePath -> run exePath cliArgs (RepoLayout.repoRoot ()) 60000
        | WslBash wslExe -> run wslExe ("-e" :: "bash" :: cliArgs) (RepoLayout.repoRoot ()) 60000

    /// PS1 と SH の双方を実行し、終了コード・結合出力（StdOut + StdErr）を返す
    let private runBothGates
        (targetDir: string)
        (gate: string)
        (changeNameOpt: string option)
        (evidenceDirOpt: string option)
        (skipGitCheck: bool)
        : (ProcessResult * ProcessResult) =
        let psRes = runPsGate targetDir gate changeNameOpt evidenceDirOpt skipGitCheck []
        let shRes = runShGate targetDir gate changeNameOpt evidenceDirOpt skipGitCheck []
        psRes, shRes

    /// 両スクリプトの出力を結合して返す
    let private combinedOutput (r: ProcessResult) : string = r.StdOut + "\n" + r.StdErr

    /// PS1 / SH 双方の終了コードおよび期待文字列を検証する
    let private assertGateParity
        (caseLabel: string)
        (expectedExitCode: int)
        (requiredTokens: string list)
        (psRes: ProcessResult, shRes: ProcessResult)
        =
        let psOut = combinedOutput psRes
        let shOut = combinedOutput shRes

        Assert.True(
            (psRes.ExitCode = expectedExitCode),
            $"[{caseLabel}] verify-gate.ps1 の終了コードが不一致です (expected={expectedExitCode}, actual={psRes.ExitCode})\n{psOut}"
        )

        Assert.True(
            (shRes.ExitCode = expectedExitCode),
            $"[{caseLabel}] verify-gate.sh の終了コードが不一致です (expected={expectedExitCode}, actual={shRes.ExitCode})\n{shOut}"
        )

        for tok in requiredTokens do
            Assert.True(
                psOut.Contains(tok, StringComparison.OrdinalIgnoreCase),
                $"[{caseLabel}] verify-gate.ps1 出力に必須語 '{tok}' が含まれません:\n{psOut}"
            )

            Assert.True(
                shOut.Contains(tok, StringComparison.OrdinalIgnoreCase),
                $"[{caseLabel}] verify-gate.sh 出力に必須語 '{tok}' が含まれません:\n{shOut}"
            )

    /// 出力がいずれかの候補文字列を含むことを PS1 / SH 双方で確認する
    let private assertContainsAnyParity (caseLabel: string) (candidateTokens: string list) (psRes: ProcessResult, shRes: ProcessResult) =
        let psOut = combinedOutput psRes
        let shOut = combinedOutput shRes

        let psHit = candidateTokens |> List.exists (fun t -> psOut.Contains(t, StringComparison.OrdinalIgnoreCase))
        let shHit = candidateTokens |> List.exists (fun t -> shOut.Contains(t, StringComparison.OrdinalIgnoreCase))

        Assert.True(psHit, $"[{caseLabel}] verify-gate.ps1 出力に候補語 {candidateTokens} のいずれも含まれません:\n{psOut}")
        Assert.True(shHit, $"[{caseLabel}] verify-gate.sh 出力に候補語 {candidateTokens} のいずれも含まれません:\n{shOut}")

    let private utf8NoBom = UTF8Encoding(false)
    let private utf8WithBom = UTF8Encoding(true)

    /// 基準固定時刻（UTC 秒精度）
    let private anchorUtc = DateTime(2026, 12, 6, 4, 0, 0, DateTimeKind.Utc)

    /// ファイルへ UTF-8（BOM あり/なし指定）で書き込み、必要なら LastWriteTimeUtc を設定する
    let private writeFileWithMtime (path: string) (content: string) (withBom: bool) (mtimeUtcOpt: DateTime option) =
        let dir = Path.GetDirectoryName path
        if not (String.IsNullOrEmpty dir) then
            Directory.CreateDirectory dir |> ignore

        let enc = if withBom then utf8WithBom else utf8NoBom
        File.WriteAllText(path, content, enc)

        match mtimeUtcOpt with
        | Some dt -> File.SetLastWriteTimeUtc(path, dt)
        | None -> ()

    /// MTP 準拠の .trx XML 文字列を生成する
    let private buildTrxXml
        (totalOpt: int option)
        (executed: int)
        (passed: int)
        (failed: int)
        (error: int)
        (timeout: int)
        (aborted: int)
        (inconclusive: int)
        (notExecuted: int)
        (outcome: string)
        (failedTestNames: string list)
        (stdOutKb: int)
        : string =
        let totalAttr =
            match totalOpt with
            | Some t -> $"total=\"{t}\" "
            | None -> ""

        let unitResults =
            if failedTestNames.IsEmpty then
                $"""    <UnitTestResult executionId="00000000-0000-0000-0000-000000000001" testId="00000000-0000-0000-0000-000000000002" testName="PassingSampleTest" computerName="TESTHOST" duration="00:00:00.0100000" startTime="2026-12-06T04:00:00.0000000+00:00" endTime="2026-12-06T04:00:00.0100000+00:00" testType="13cdc9d9-ddb5-4fa4-a97d-d965ccfc6d4b" outcome="Passed" testListId="8c84fa94-04c1-424b-9868-57a2d4851a1d">
      <Output>
        <StdOut>{if stdOutKb > 0 then String('A', stdOutKb * 1024) else "ok"}</StdOut>
      </Output>
    </UnitTestResult>"""
            else
                failedTestNames
                |> List.mapi (fun i name ->
                    let idxStr = (i + 1).ToString("D12")
                    $"""    <UnitTestResult executionId="00000000-0000-0000-0000-{idxStr}" testId="10000000-0000-0000-0000-{idxStr}" testName="{name}" computerName="TESTHOST" duration="00:00:00.0500000" outcome="Failed" testListId="8c84fa94-04c1-424b-9868-57a2d4851a1d">
      <Output>
        <ErrorInfo><Message>Assertion failed in {name}</Message></ErrorInfo>
      </Output>
    </UnitTestResult>""")
                |> String.concat "\n"

        $"""<?xml version="1.0" encoding="utf-8"?>
<TestRun id="11111111-1111-1111-1111-111111111111" name="TestRun" runUser="runner" xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <Times creation="2026-12-06T04:00:00.0000000+00:00" queuing="2026-12-06T04:00:00.0000000+00:00" start="2026-12-06T04:00:00.0000000+00:00" finish="2026-12-06T04:00:01.0000000+00:00" />
  <Results>
{unitResults}
  </Results>
  <ResultSummary outcome="{outcome}">
    <Counters {totalAttr}executed="{executed}" passed="{passed}" failed="{failed}" error="{error}" timeout="{timeout}" aborted="{aborted}" inconclusive="{inconclusive}" passedButRunAborted="0" notRunnable="0" notExecuted="{notExecuted}" disconnected="0" warning="0" completed="0" inProgress="0" pending="0" />
  </ResultSummary>
</TestRun>"""

    /// Gate 3 検証用の最小有効 L2 変更フィクスチャをワークスペースへ構築する
    let private setupGate3Workspace
        (root: string)
        (changeName: string)
        (reviewsContentOpt: string option)
        (handoverContentOpt: string option)
        (codeMtimeUtcOpt: DateTime option)
        =
        let changeDir = Path.Combine(root, "openspec", "changes", changeName)
        let specDir = Path.Combine(changeDir, "specs", "demo")
        Directory.CreateDirectory specDir |> ignore

        writeFileWithMtime (Path.Combine(changeDir, ".openspec.yaml")) "schema: spec-driven\nlevel: L2\n" false None
        writeFileWithMtime (Path.Combine(changeDir, "proposal.md")) $"# Proposal: {changeName}\n\n- **規模レベル**: L2\n" false None

        writeFileWithMtime
            (Path.Combine(specDir, "spec.md"))
            "## ADDED Requirements\n\n### Requirement: Demo\nDemo requirement.\n\n#### Scenario: Happy\n- **GIVEN** ready\n- **WHEN** run\n- **THEN** ok\n"
            false
            None

        writeFileWithMtime (Path.Combine(changeDir, "design.md")) "# Design\n" false None
        writeFileWithMtime (Path.Combine(changeDir, "test_plan.md")) $"# テスト計画書: {changeName}\n" false None
        writeFileWithMtime (Path.Combine(changeDir, "tasks.md")) "- [x] 1.1 done\n" false None

        let defaultReviews =
            "# レビュー記録\n\n- **日時**: 2026-12-06\n- **フェーズ**: apply-verify\n- **レビュアー**: se (se-reviewer)\n- **使用プロトコル**: .agents/skills/sdd-apply/references/verify-fallback.md\n- **対象成果物**: openspec/\n\n- **LGTM**: true\n"

        let defaultHandover =
            $"# 申し送り事項: {changeName}\n\n- **変更名**: `{changeName}`\n- **日付**: 2026-12-06\n- **UAT承認**: 承認済み (2026-12-06)\n"

        writeFileWithMtime (Path.Combine(changeDir, "reviews.md")) (defaultArg reviewsContentOpt defaultReviews) false None
        writeFileWithMtime (Path.Combine(changeDir, "handover.md")) (defaultArg handoverContentOpt defaultHandover) false None

        match codeMtimeUtcOpt with
        | Some dt -> writeFileWithMtime (Path.Combine(root, "src", "App.fs")) "module App\nlet version = 1\n" false (Some dt)
        | None -> ()

    /// 隔離 Git リポジトリを初期化してコミットを作成する
    let private initAndCommitGitRepo (root: string) (branchName: string) =
        let runGit (args: string list) =
            let r = run "git" ("-C" :: root :: args) root 30000
            Assert.True((r.ExitCode = 0), $"git {String.Join(' ', args)} 失敗 (exit={r.ExitCode}):\nSTDOUT: {r.StdOut}\nSTDERR: {r.StdErr}")

        runGit [ "init"; "-b"; branchName ]
        runGit [ "config"; "user.name"; "Test Runner" ]
        runGit [ "config"; "user.email"; "runner@example.com" ]
        runGit [ "config"; "core.quotepath"; "false" ]
        runGit [ "add"; "-A" ]
        runGit [ "commit"; "-m"; "chore: init fixture" ]

    [<Fact>]
    let ``UT-TRX-01 / DT-01: 実 MTP 準拠 TRX (UTF-8 BOM + xmlns + 複数 KB StdOut + outcome Completed) で PS1/SH 双方 PASSED`` () =
        withTempDir "tbvm-ut-trx-01" (fun tmp ->
            setupGate3Workspace tmp "demo" None None (Some anchorUtc)
            let trxPath = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00", "Sample.trx")
            let xml = buildTrxXml (Some 10) 10 10 0 0 0 0 0 0 "Completed" [] 8
            writeFileWithMtime trxPath xml true (Some anchorUtc)

            runBothGates tmp "archive" (Some "demo") None true
            |> assertGateParity "UT-TRX-01" 0 [ "PASSED" ])

    [<Theory>]
    [<InlineData("failed", 1, 0, 0, 0, 0)>]
    [<InlineData("error", 0, 1, 0, 0, 0)>]
    [<InlineData("timeout", 0, 0, 1, 0, 0)>]
    [<InlineData("aborted", 0, 0, 0, 1, 0)>]
    [<InlineData("inconclusive", 0, 0, 0, 0, 1)>]
    let ``UT-TRX-02 / DT-02: TRX 失敗属性 (failed/error/timeout/aborted/inconclusive) と失敗テスト名 BrokenSampleTest を PS1/SH 双方で検知し FAIL``
        (attrName: string, failed: int, error: int, timeout: int, aborted: int, inconclusive: int)
        =
        withTempDir $"tbvm-ut-trx-02-{attrName}" (fun tmp ->
            setupGate3Workspace tmp "demo" None None (Some anchorUtc)
            let trxPath = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00", "Fail.trx")

            let xml =
                buildTrxXml
                    (Some 10)
                    10
                    9
                    failed
                    error
                    timeout
                    aborted
                    inconclusive
                    0
                    "Completed"
                    [ "BrokenSampleTest" ]
                    0

            writeFileWithMtime trxPath xml true (Some anchorUtc)

            let res = runBothGates tmp "archive" (Some "demo") None true
            assertGateParity $"UT-TRX-02-{attrName}" 1 [ "FAILED"; $"{attrName}=1"; "BrokenSampleTest" ] res)

    [<Fact>]
    let ``UT-TRX-02 / 負数 Counters 拒否: 相殺パターン (failed=1 + failed=-1) および単体 failed=-1 で PS1/SH 双方 FAIL`` () =
        let offsetXml =
            """<?xml version="1.0" encoding="utf-8"?>
<TestRun id="11111111-1111-1111-1111-111111111111" name="TestRun" runUser="runner" xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <ResultSummary outcome="Completed">
    <Counters total="10" executed="10" passed="10" failed="1" />
    <Counters failed="-1" />
  </ResultSummary>
</TestRun>"""

        let singleNegXml = buildTrxXml (Some 10) 10 10 -1 0 0 0 0 0 "Completed" [] 0

        for label, xml in [ "offset-negative", offsetXml; "single-negative", singleNegXml ] do
            withTempDir $"tbvm-ut-trx-02-neg-{label}" (fun tmp ->
                setupGate3Workspace tmp "demo" None None (Some anchorUtc)
                let trxPath = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00", $"{label}.trx")
                writeFileWithMtime trxPath xml false (Some anchorUtc)

                runBothGates tmp "archive" (Some "demo") None true
                |> assertGateParity $"UT-TRX-02-neg-{label}" 1 [ "FAILED" ])

    [<Theory>]
    [<InlineData("Failed")>]
    [<InlineData("Aborted")>]
    [<InlineData("Error")>]
    [<InlineData("Timeout")>]
    [<InlineData("Inconclusive")>]
    [<InlineData("NotExecuted")>]
    let ``UT-TRX-03 / DT-02: failed=0 でも ResultSummary outcome が非正常値なら PS1/SH 双方 FAIL`` (outcomeVal: string) =
        withTempDir $"tbvm-ut-trx-03-{outcomeVal}" (fun tmp ->
            setupGate3Workspace tmp "demo" None None (Some anchorUtc)
            let trxPath = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00", "OutcomeNg.trx")
            let xml = buildTrxXml (Some 5) 5 5 0 0 0 0 0 0 outcomeVal [] 0
            writeFileWithMtime trxPath xml false (Some anchorUtc)

            let res = runBothGates tmp "archive" (Some "demo") None true
            assertGateParity $"UT-TRX-03-{outcomeVal}" 1 [ "FAILED"; $"outcome={outcomeVal}" ] res)

    [<Fact>]
    let ``UT-TRX-04 / DT-03: TRX total=0 および全件スキップ (total=10, executed=0, notExecuted=10) で PS1/SH 双方 FAIL`` () =
        let cases =
            [ "zero-total", buildTrxXml (Some 0) 0 0 0 0 0 0 0 0 "Completed" [] 0, [ "0 件" ]
              "all-skipped", buildTrxXml (Some 10) 0 0 0 0 0 0 0 10 "Completed" [] 0, [ "executed=0"; "スキップ" ] ]

        for label, xml, expectedDetailTokens in cases do
            withTempDir $"tbvm-ut-trx-04-{label}" (fun tmp ->
                setupGate3Workspace tmp "demo" None None (Some anchorUtc)
                let trxPath = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00", $"{label}.trx")
                writeFileWithMtime trxPath xml false (Some anchorUtc)

                let res = runBothGates tmp "archive" (Some "demo") None true
                assertGateParity $"UT-TRX-04-{label}" 1 [ "FAILED" ] res
                assertContainsAnyParity $"UT-TRX-04-{label}-detail" expectedDetailTokens res)

    [<Fact>]
    let ``UT-TRX-05 / DT-05: 0 バイト .trx で PS1/SH 双方 FAIL かつ MTP 回復コマンド案内を出力`` () =
        withTempDir "tbvm-ut-trx-05" (fun tmp ->
            setupGate3Workspace tmp "demo" None None (Some anchorUtc)
            let trxPath = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00", "Empty.trx")
            writeFileWithMtime trxPath "" false (Some anchorUtc)

            let res = runBothGates tmp "archive" (Some "demo") None true
            assertGateParity "UT-TRX-05" 1 [ "FAILED"; "0 バイト" ] res
            assertContainsAnyParity "UT-TRX-05-mtp" [ "run_tests_with_coverage.ps1"; "dotnet test" ] res)

    [<Fact>]
    let ``UT-TRX-06 / DT-04 / DT-05: 閉じタグ欠損・開始タグ前途中切断・XML宣言直後切断・Counters欠落の4パターンで PS1/SH 双方 FAIL`` () =
        let brokenPayloads =
            [ "missing-close-tag",
              """<?xml version="1.0" encoding="utf-8"?><TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><ResultSummary outcome="Completed"><Counters total="1" executed="1" passed="1" failed="0" /></ResultSummary>"""
              "truncated-before-open", """<?xml version="1.0"?><Te"""
              "xml-decl-only", """<?xml version="1.0"?>"""
              "missing-counters",
              """<?xml version="1.0" encoding="utf-8"?><TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><ResultSummary outcome="Completed" /></TestRun>""" ]

        for label, payload in brokenPayloads do
            // 単体異常および正常 TRX 共存時でも素通り (SKIP) させず FAIL すること
            for coexistWithValid in [ false; true ] do
                withTempDir $"tbvm-ut-trx-06-{label}-{coexistWithValid}" (fun tmp ->
                    setupGate3Workspace tmp "demo" None None (Some anchorUtc)
                    let runDir = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00")
                    writeFileWithMtime (Path.Combine(runDir, "Broken.trx")) payload false (Some anchorUtc)

                    if coexistWithValid then
                        let okXml = buildTrxXml (Some 3) 3 3 0 0 0 0 0 0 "Completed" [] 0
                        writeFileWithMtime (Path.Combine(runDir, "Valid.trx")) okXml false (Some anchorUtc)

                    let res = runBothGates tmp "archive" (Some "demo") None true
                    assertGateParity $"UT-TRX-06-{label}-coexist={coexistWithValid}" 1 [ "FAILED"; "Broken.trx" ] res
                    assertContainsAnyParity $"UT-TRX-06-{label}-reason-coexist={coexistWithValid}" [ "破損"; "Counters"; "TestRun" ] res)

    [<Fact>]
    let ``UT-TRX-07 / DT-07 / DT-08 / DT-09 / DT-10: JUnit/NUnit/Pester XML 正常 PASS および tests=0・failures=1・ゼロ埋め・errors=1・大文字小文字・破損 FAIL`` () =
        let passCases =
            [ "junit-pass", """<?xml version="1.0" encoding="utf-8"?><testsuites><testsuite name="demo" tests="3" failures="0" errors="0" /></testsuites>"""
              "nunit-pass", """<?xml version="1.0" encoding="utf-8"?><test-run total="3" failed="0" />""" ]

        for label, xml in passCases do
            withTempDir $"tbvm-ut-trx-07-{label}" (fun tmp ->
                setupGate3Workspace tmp "demo" None None (Some anchorUtc)
                let p = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00", $"{label}.xml")
                writeFileWithMtime p xml false (Some anchorUtc)

                runBothGates tmp "archive" (Some "demo") None true
                |> assertGateParity $"UT-TRX-07-{label}" 0 [ "PASSED" ])

        let failCases =
            [ "tests-zero", """<?xml version="1.0" encoding="utf-8"?><testsuites><testsuite name="demo" tests="0" failures="0" errors="0" /></testsuites>""", [ "0 件" ], []
              "failures-one", """<?xml version="1.0" encoding="utf-8"?><testsuites><testsuite name="demo" tests="3" failures="1" errors="0" /></testsuites>""", [ "failures=1" ], []
              "failures-zero-padded", """<?xml version="1.0" encoding="utf-8"?><testsuites><testsuite name="demo" tests="3" failures="001" errors="0" /></testsuites>""", [], [ "failures=1"; "failures=001" ]
              "errors-one", """<?xml version="1.0" encoding="utf-8"?><testsuites><testsuite name="demo" tests="3" failures="0" errors="1" /></testsuites>""", [ "errors=1" ], []
              "uppercase-testsuite", """<?xml version="1.0" encoding="utf-8"?><TestSuite tests="1" failures="1" />""", [ "failures=1" ], []
              "zero-byte", "", [ "0 バイト" ], []
              "truncated", """<?xml version="1.0"?><testsuite""", [ "破損" ], []
              "decl-only", """<?xml version="1.0"?>""", [ "破損" ], [] ]

        for label, xml, requiredTokens, anyOfTokens in failCases do
            withTempDir $"tbvm-ut-trx-07-{label}" (fun tmp ->
                setupGate3Workspace tmp "demo" None None (Some anchorUtc)
                let p = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00", "junit.xml")
                writeFileWithMtime p xml false (Some anchorUtc)

                let res = runBothGates tmp "archive" (Some "demo") None true
                assertGateParity $"UT-TRX-07-{label}" 1 ("FAILED" :: requiredTokens) res

                if not anyOfTokens.IsEmpty then
                    assertContainsAnyParity $"UT-TRX-07-{label}-any" anyOfTokens res)

    [<Fact>]
    let ``UT-TRX-08 / DT-06: coverage XML と正常 TRX 共存時は PASS、coverage XML のみ時は Zero-State FAIL と MTP 案内を出力`` () =
        let coverageXml =
            """<?xml version="1.0" encoding="utf-8"?><coverage line-rate="0.95" branch-rate="0.90" version="1.9"><packages /></coverage>"""

        withTempDir "tbvm-ut-trx-08-coexist" (fun tmp ->
            setupGate3Workspace tmp "demo" None None (Some anchorUtc)
            let runDir = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00")
            writeFileWithMtime (Path.Combine(runDir, "coverage.cobertura.xml")) coverageXml false (Some anchorUtc)
            writeFileWithMtime (Path.Combine(runDir, "Pass.trx")) (buildTrxXml (Some 4) 4 4 0 0 0 0 0 0 "Completed" [] 0) false (Some anchorUtc)

            runBothGates tmp "archive" (Some "demo") None true
            |> assertGateParity "UT-TRX-08-coexist" 0 [ "PASSED" ])

        withTempDir "tbvm-ut-trx-08-only-cov" (fun tmp ->
            setupGate3Workspace tmp "demo" None None (Some anchorUtc)
            let runDir = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00")
            writeFileWithMtime (Path.Combine(runDir, "coverage.cobertura.xml")) coverageXml false (Some anchorUtc)

            let res = runBothGates tmp "archive" (Some "demo") None true
            assertGateParity "UT-TRX-08-only-cov" 1 [ "FAILED"; "0 件" ] res
            assertContainsAnyParity "UT-TRX-08-mtp" [ "run_tests_with_coverage.ps1"; "dotnet test" ] res)

    [<Fact>]
    let ``UT-TRX-09: TRX Counters に total 属性が欠落していても executed=5 を総数フォールバックとして PS1/SH 双方 PASSED`` () =
        withTempDir "tbvm-ut-trx-09" (fun tmp ->
            setupGate3Workspace tmp "demo" None None (Some anchorUtc)
            let p = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00", "NoTotal.trx")
            let xml = buildTrxXml None 5 5 0 0 0 0 0 0 "Completed" [] 0
            writeFileWithMtime p xml false (Some anchorUtc)

            runBothGates tmp "archive" (Some "demo") None true
            |> assertGateParity "UT-TRX-09" 0 [ "PASSED" ])

    [<Fact>]
    let ``UT-TRX-10: 同一 TestRun 内に Web.trx (Pass) と Renamer.trx (Fail) が混在すると PS1/SH 双方 FAIL し失敗ファイル・テスト名を特定`` () =
        withTempDir "tbvm-ut-trx-10" (fun tmp ->
            setupGate3Workspace tmp "demo" None None (Some anchorUtc)
            let runDir = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00")
            writeFileWithMtime (Path.Combine(runDir, "Web.trx")) (buildTrxXml (Some 5) 5 5 0 0 0 0 0 0 "Completed" [] 0) false (Some anchorUtc)
            writeFileWithMtime (Path.Combine(runDir, "Renamer.trx")) (buildTrxXml (Some 5) 5 4 1 0 0 0 0 0 "Failed" [ "BrokenRenamerTest" ] 0) false (Some anchorUtc)

            let res = runBothGates tmp "archive" (Some "demo") None true
            assertGateParity "UT-TRX-10" 1 [ "FAILED"; "Renamer.trx"; "BrokenRenamerTest" ] res)

    [<Fact>]
    let ``UT-TRX-11: verify-gate.ps1 の Invoke-GitUtf8 に WaitForExit(30000) 保護があり、PS1/SH 双方で .openspec.yaml の x-level L1/L3（引用符付き含む）を直接読取できる`` () =
        let ps1Text = RepoLayout.readTextOrFail "openspec/scripts/verify-gate.ps1"
        let normalizedPs1 = ps1Text.Replace("\r\n", "\n")

        let fnMatch = Regex.Match(normalizedPs1, @"(?ms)^function Invoke-GitUtf8\b.*?^\}")
        Assert.True(fnMatch.Success, "verify-gate.ps1 に function Invoke-GitUtf8 ブロックが見つかりません")

        let invokeGitBlock = fnMatch.Value
        invokeGitBlock |> should contain "WaitForExit(30000)"
        invokeGitBlock |> should contain "Kill"

        // [HOLD-02] 解消検証: .openspec.yaml の x-level: L1 (skip_specs: true、design.md/test_plan.md なしで propose PASS)
        withTempDir "tbvm-ut-trx-11-l1" (fun tmp ->
            let changeDir = Path.Combine(tmp, "openspec", "changes", "xlevel-l1")
            Directory.CreateDirectory changeDir |> ignore
            writeFileWithMtime (Path.Combine(changeDir, ".openspec.yaml")) "schema: spec-driven\nx-level: L1\nskip_specs: true\n" false None
            writeFileWithMtime (Path.Combine(changeDir, "proposal.md")) "# Minor fix\n" false None
            writeFileWithMtime (Path.Combine(changeDir, "tasks.md")) "- [ ] 1.1 fix\n" false None
            writeFileWithMtime
                (Path.Combine(changeDir, "reviews.md"))
                "# Review\n\n- **フェーズ**: propose\n- **レビュアー**: se\n- **LGTM**: true\n"
                false
                None

            runBothGates tmp "propose" (Some "xlevel-l1") None true
            |> assertGateParity "UT-TRX-11-xlevel-L1" 0 [ "PASSED"; "Level: L1" ])

        // [HOLD-02] 解消検証: .openspec.yaml の x-level: L3 が proposal.md の L2 表記より優先されること
        withTempDir "tbvm-ut-trx-11-l3" (fun tmp ->
            let changeDir = Path.Combine(tmp, "openspec", "changes", "xlevel-l3")
            Directory.CreateDirectory changeDir |> ignore
            writeFileWithMtime (Path.Combine(changeDir, ".openspec.yaml")) "schema: spec-driven\nx-level: L3\nskip_specs: true\n" false None
            writeFileWithMtime (Path.Combine(changeDir, "proposal.md")) "# Arch change (L2 fallback trap)\n" false None
            writeFileWithMtime (Path.Combine(changeDir, "tasks.md")) "- [ ] 1.1 arch\n" false None
            writeFileWithMtime
                (Path.Combine(changeDir, "reviews.md"))
                "# Review\n\n- **フェーズ**: propose\n- **レビュアー**: se\n- **LGTM**: true\n"
                false
                None

            // design.md 欠落で L3 必須エラーになること
            let ngRes = runBothGates tmp "propose" (Some "xlevel-l3") None true
            assertGateParity "UT-TRX-11-xlevel-L3-ng" 1 [ "FAILED"; "Level: L3" ] ngRes

            // design.md / test_plan.md を揃えると Level: L3 で PASSED すること
            writeFileWithMtime (Path.Combine(changeDir, "design.md")) "# Design\n" false None
            writeFileWithMtime (Path.Combine(changeDir, "test_plan.md")) "# テスト計画: xlevel-l3\n" false None
            runBothGates tmp "propose" (Some "xlevel-l3") None true
            |> assertGateParity "UT-TRX-11-xlevel-L3-ok" 0 [ "PASSED"; "Level: L3" ])

        // 引用符付き x-level: "L3" が proposal.md の L1 表記より優先され、design.md 欠落で Level: L3 FAIL すること
        withTempDir "tbvm-ut-trx-11-quoted-l3" (fun tmp ->
            let changeDir = Path.Combine(tmp, "openspec", "changes", "xlevel-quoted-l3")
            Directory.CreateDirectory changeDir |> ignore
            writeFileWithMtime (Path.Combine(changeDir, ".openspec.yaml")) "schema: spec-driven\nx-level: \"L3\"\nskip_specs: true\n" false None
            writeFileWithMtime (Path.Combine(changeDir, "proposal.md")) "# Arch change\n\n- **規模レベル**: L1\n" false None
            writeFileWithMtime (Path.Combine(changeDir, "tasks.md")) "- [ ] 1.1 arch\n" false None
            writeFileWithMtime
                (Path.Combine(changeDir, "reviews.md"))
                "# Review\n\n- **フェーズ**: propose\n- **レビュアー**: se\n- **LGTM**: true\n"
                false
                None

            let ngRes = runBothGates tmp "propose" (Some "xlevel-quoted-l3") None true
            assertGateParity "UT-TRX-11-quoted-l3-ng" 1 [ "FAILED"; "Level: L3" ] ngRes)

    [<Fact>]
    let ``UT-FRESH-01: TestRun_old (過去・failed=1) と TestRun_new (最新・Pass) 共存時に PS1/SH 双方 PASSED`` () =
        withTempDir "tbvm-ut-fresh-01" (fun tmp ->
            setupGate3Workspace tmp "demo" None None (Some anchorUtc)
            let oldPath = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_03_00_00", "Old.trx")
            let newPath = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00", "New.trx")

            writeFileWithMtime oldPath (buildTrxXml (Some 5) 5 4 1 0 0 0 0 0 "Failed" [ "OldBroken" ] 0) false (Some(anchorUtc.AddHours(-1.0)))
            writeFileWithMtime newPath (buildTrxXml (Some 5) 5 5 0 0 0 0 0 0 "Completed" [] 0) false (Some anchorUtc)

            runBothGates tmp "archive" (Some "demo") None true
            |> assertGateParity "UT-FRESH-01" 0 [ "PASSED"; "TestRun_2026-12-06_04_00_00" ])

    [<Fact>]
    let ``UT-FRESH-02 / DT-13: 最新ラン mtime = maxCodeMtime - 2s のとき PS1/SH 双方 FAIL し比較時刻・最新コード・MTP 案内を出力`` () =
        withTempDir "tbvm-ut-fresh-02" (fun tmp ->
            setupGate3Workspace tmp "demo" None None (Some anchorUtc)
            let newPath = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00", "Stale.trx")
            writeFileWithMtime newPath (buildTrxXml (Some 5) 5 5 0 0 0 0 0 0 "Completed" [] 0) false (Some(anchorUtc.AddSeconds(-2.0)))

            let staleIso = anchorUtc.AddSeconds(-2.0).ToString("yyyy-MM-ddTHH:mm:ssZ")
            let codeIso = anchorUtc.ToString("yyyy-MM-ddTHH:mm:ssZ")

            let res = runBothGates tmp "archive" (Some "demo") None true
            assertGateParity "UT-FRESH-02" 1 [ "FAILED"; "TestRun_2026-12-06_04_00_00"; staleIso; codeIso; "src/App.fs" ] res
            assertContainsAnyParity "UT-FRESH-02-mtp" [ "run_tests_with_coverage.ps1"; "dotnet test" ] res)

    [<Fact>]
    let ``UT-FRESH-03: 最新ラン mtime = maxCodeMtime - 1s は 1 秒丸め許容境界として PS1/SH 双方 PASSED`` () =
        withTempDir "tbvm-ut-fresh-03" (fun tmp ->
            setupGate3Workspace tmp "demo" None None (Some anchorUtc)
            let newPath = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00", "Boundary.trx")
            writeFileWithMtime newPath (buildTrxXml (Some 5) 5 5 0 0 0 0 0 0 "Completed" [] 0) false (Some(anchorUtc.AddSeconds(-1.0)))

            runBothGates tmp "archive" (Some "demo") None true
            |> assertGateParity "UT-FRESH-03" 0 [ "PASSED" ])

    [<Fact>]
    let ``UT-FRESH-04: 直近ランが 0 バイト破損のみのとき正常な過去ランへフォールバックせず PS1/SH 双方 FAIL`` () =
        withTempDir "tbvm-ut-fresh-04" (fun tmp ->
            // コードは -30s、旧ランは -10s で鮮度内 Pass、しかし最新ラン (0s) が 0 バイト破損
            setupGate3Workspace tmp "demo" None None (Some(anchorUtc.AddSeconds(-30.0)))
            let oldPath = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_03_59_50", "OldValid.trx")
            let newPath = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00", "NewBroken.trx")

            writeFileWithMtime oldPath (buildTrxXml (Some 5) 5 5 0 0 0 0 0 0 "Completed" [] 0) false (Some(anchorUtc.AddSeconds(-10.0)))
            writeFileWithMtime newPath "" false (Some anchorUtc)

            runBothGates tmp "archive" (Some "demo") None true
            |> assertGateParity "UT-FRESH-04" 1 [ "FAILED"; "NewBroken.trx" ])

    [<Fact>]
    let ``UT-FRESH-05: フラット配置 (ルート直下に古い・新しい結果混在) では同一ラン扱いで鮮度不足となり PS1/SH 双方 FAIL`` () =
        withTempDir "tbvm-ut-fresh-05" (fun tmp ->
            setupGate3Workspace tmp "demo" None None (Some anchorUtc)
            let oldFlat = Path.Combine(tmp, "test-results", "old.trx")
            let newFlat = Path.Combine(tmp, "test-results", "new.trx")

            writeFileWithMtime oldFlat (buildTrxXml (Some 2) 2 2 0 0 0 0 0 0 "Completed" [] 0) false (Some(anchorUtc.AddSeconds(-10.0)))
            writeFileWithMtime newFlat (buildTrxXml (Some 2) 2 2 0 0 0 0 0 0 "Completed" [] 0) false (Some anchorUtc)

            runBothGates tmp "archive" (Some "demo") None true
            |> assertGateParity "UT-FRESH-05" 1 [ "FAILED"; "old.trx" ])

    [<Fact>]
    let ``UT-FRESH-06 / DT-11: ネスト TestRun_<ts>/{Unit,E2E} の片側失敗・0B を一括検知して FAIL、全件 Pass なら過去ラン無視で PASS`` () =
        // Unit が failed=1 または 0B で E2E が 1 秒後 Pass -> 同一ラン集約で FAIL
        for unitKind in [ "failed"; "zero-byte" ] do
            withTempDir $"tbvm-ut-fresh-06-{unitKind}" (fun tmp ->
                setupGate3Workspace tmp "demo" None None (Some anchorUtc)
                let runDir = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00")
                let unitPath = Path.Combine(runDir, "Unit", "Unit.trx")
                let e2ePath = Path.Combine(runDir, "E2E", "E2E.trx")

                let unitContent =
                    if unitKind = "failed" then
                        buildTrxXml (Some 5) 5 4 1 0 0 0 0 0 "Failed" [ "NestedUnitFail" ] 0
                    else
                        ""

                writeFileWithMtime unitPath unitContent false (Some anchorUtc)
                writeFileWithMtime e2ePath (buildTrxXml (Some 3) 3 3 0 0 0 0 0 0 "Completed" [] 0) false (Some(anchorUtc.AddSeconds(1.0)))

                runBothGates tmp "archive" (Some "demo") None true
                |> assertGateParity $"UT-FRESH-06-{unitKind}" 1 [ "FAILED"; "Unit.trx" ])

        // DT-11: 過去ラン失敗あり ＋ 最新ネスト {Unit,E2E} 双方 Pass -> PASSED
        withTempDir "tbvm-dt-11-nested-pass" (fun tmp ->
            setupGate3Workspace tmp "demo" None None (Some anchorUtc)
            let oldPath = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_03_00_00", "Unit", "Old.trx")
            let newRunDir = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00")

            writeFileWithMtime oldPath (buildTrxXml (Some 2) 2 1 1 0 0 0 0 0 "Failed" [ "OldFail" ] 0) false (Some(anchorUtc.AddHours(-1.0)))
            writeFileWithMtime (Path.Combine(newRunDir, "Unit", "Unit.trx")) (buildTrxXml (Some 5) 5 5 0 0 0 0 0 0 "Completed" [] 0) false (Some anchorUtc)
            writeFileWithMtime (Path.Combine(newRunDir, "E2E", "E2E.trx")) (buildTrxXml (Some 3) 3 3 0 0 0 0 0 0 "Completed" [] 0) false (Some(anchorUtc.AddSeconds(1.0)))

            runBothGates tmp "archive" (Some "demo") None true
            |> assertGateParity "DT-11-nested-pass" 0 [ "PASSED" ])

    [<Fact>]
    let ``UT-FRESH-07 / DT-12: -EvidenceDir 未指定時の複数 TestResults 自動解決 (片側 Fail 検知と古い test/TestResults 無視)`` () =
        // ケース1: Web(Fail) + Renamer(Pass) + 旧 test/TestResults(古) -> Web 失敗を検知して FAIL
        withTempDir "tbvm-ut-fresh-07-fail" (fun tmp ->
            setupGate3Workspace tmp "demo" None None (Some anchorUtc)
            let webTrx = Path.Combine(tmp, "test", "TagBasedVideoManager.Tests", "TestResults", "TestRun_2026-12-06_04_00_00", "Web.trx")
            let renamerTrx = Path.Combine(tmp, "test", "TagBasedVideoManager.Renamer.Tests", "TestResults", "TestRun_2026-12-06_04_00_00", "Renamer.trx")
            let legacyTrx = Path.Combine(tmp, "test", "TestResults", "TestRun_2026-12-05_00_00_00", "Legacy.trx")

            writeFileWithMtime webTrx (buildTrxXml (Some 4) 4 3 1 0 0 0 0 0 "Failed" [ "WebBrokenTest" ] 0) false (Some anchorUtc)
            writeFileWithMtime renamerTrx (buildTrxXml (Some 4) 4 4 0 0 0 0 0 0 "Completed" [] 0) false (Some anchorUtc)
            writeFileWithMtime legacyTrx (buildTrxXml (Some 4) 4 3 1 0 0 0 0 0 "Failed" [ "LegacyIgnored" ] 0) false (Some(anchorUtc.AddDays(-1.0)))

            runBothGates tmp "archive" (Some "demo") None true
            |> assertGateParity "UT-FRESH-07-fail" 1 [ "FAILED"; "Web.trx"; "WebBrokenTest" ])

        // ケース2: Web(Pass) + Renamer(Pass) + 旧 test/TestResults(古・Fail) -> 旧ルート無視で PASSED
        withTempDir "tbvm-ut-fresh-07-pass" (fun tmp ->
            setupGate3Workspace tmp "demo" None None (Some anchorUtc)
            let webTrx = Path.Combine(tmp, "test", "TagBasedVideoManager.Tests", "TestResults", "TestRun_2026-12-06_04_00_00", "Web.trx")
            let renamerTrx = Path.Combine(tmp, "test", "TagBasedVideoManager.Renamer.Tests", "TestResults", "TestRun_2026-12-06_04_00_00", "Renamer.trx")
            let legacyTrx = Path.Combine(tmp, "test", "TestResults", "TestRun_2026-12-05_00_00_00", "Legacy.trx")

            writeFileWithMtime webTrx (buildTrxXml (Some 4) 4 4 0 0 0 0 0 0 "Completed" [] 0) false (Some anchorUtc)
            writeFileWithMtime renamerTrx (buildTrxXml (Some 4) 4 4 0 0 0 0 0 0 "Completed" [] 0) false (Some anchorUtc)
            writeFileWithMtime legacyTrx (buildTrxXml (Some 4) 4 3 1 0 0 0 0 0 "Failed" [ "LegacyIgnored" ] 0) false (Some(anchorUtc.AddDays(-1.0)))

            runBothGates tmp "archive" (Some "demo") None true
            |> assertGateParity "UT-FRESH-07-pass" 0 [ "PASSED" ])

    [<Fact>]
    let ``UT-FRESH-08: 同一 Unix 秒 Mtime 衝突時はランルート辞書順降順で決定的に最新ランを選定する (PS1/SH 一致)`` () =
        // 04_00_00(Pass) vs 04_00_01(Fail) -> 辞書順降順で 04_00_01 が選ばれ FAIL
        withTempDir "tbvm-ut-fresh-08-fail" (fun tmp ->
            setupGate3Workspace tmp "demo" None None (Some anchorUtc)
            let p0 = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00", "A.trx")
            let p1 = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_01", "B.trx")

            writeFileWithMtime p0 (buildTrxXml (Some 3) 3 3 0 0 0 0 0 0 "Completed" [] 0) false (Some anchorUtc)
            writeFileWithMtime p1 (buildTrxXml (Some 3) 3 2 1 0 0 0 0 0 "Failed" [ "TieBreakFailTest" ] 0) false (Some anchorUtc)

            runBothGates tmp "archive" (Some "demo") None true
            |> assertGateParity "UT-FRESH-08-fail" 1 [ "FAILED"; "TestRun_2026-12-06_04_00_01"; "TieBreakFailTest" ])

        // 逆パターン: 04_00_00(Fail) vs 04_00_01(Pass) -> 辞書順降順で 04_00_01 が選ばれ PASSED
        withTempDir "tbvm-ut-fresh-08-pass" (fun tmp ->
            setupGate3Workspace tmp "demo" None None (Some anchorUtc)
            let p0 = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00", "A.trx")
            let p1 = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_01", "B.trx")

            writeFileWithMtime p0 (buildTrxXml (Some 3) 3 2 1 0 0 0 0 0 "Failed" [ "OldTieBreakFail" ] 0) false (Some anchorUtc)
            writeFileWithMtime p1 (buildTrxXml (Some 3) 3 3 0 0 0 0 0 0 "Completed" [] 0) false (Some anchorUtc)

            runBothGates tmp "archive" (Some "demo") None true
            |> assertGateParity "UT-FRESH-08-pass" 0 [ "PASSED"; "TestRun_2026-12-06_04_00_01" ])

    [<Fact>]
    let ``UT-GATE-01 / ST-01: ロール別最新 LGTM true (過去 NG 回復含む) + apply-verify (se) + UAT 承認で Gate 3 PASSED`` () =
        withTempDir "tbvm-ut-gate-01" (fun tmp ->
            let reviews =
                """# レビュー記録

- **フェーズ**: propose
- **レビュアー**: user (user-reviewer)
- **LGTM**: false

- **フェーズ**: propose
- **レビュアー**: user (user-reviewer)
- **LGTM**: true

- **フェーズ**: propose
- **レビュアー**: se (se-reviewer)
- **LGTM**: true

- **フェーズ**: apply
- **レビュアー**: pg (pg-reviewer)
- **LGTM**: true

- **フェーズ**: apply
- **レビュアー**: qa (qa-reviewer)
- **LGTM**: true

- **フェーズ**: apply-verify
- **レビュアー**: se (se-reviewer)
- **使用プロトコル**: .agents/skills/sdd-apply/references/verify-fallback.md
- **LGTM**: true
"""

            setupGate3Workspace tmp "demo" (Some reviews) None (Some anchorUtc)
            let p = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00", "Pass.trx")
            writeFileWithMtime p (buildTrxXml (Some 2) 2 2 0 0 0 0 0 0 "Completed" [] 0) false (Some anchorUtc)

            runBothGates tmp "archive" (Some "demo") None true
            |> assertGateParity "UT-GATE-01" 0 [ "PASSED" ])

    [<Fact>]
    let ``UT-GATE-02: 未解消 LGTM false ロール (se) が残存すると PS1/SH 双方 FAIL`` () =
        withTempDir "tbvm-ut-gate-02" (fun tmp ->
            let reviews =
                """# レビュー記録

- **フェーズ**: propose
- **レビュアー**: user (user-reviewer)
- **LGTM**: true

- **フェーズ**: propose
- **レビュアー**: se (se-reviewer)
- **LGTM**: false
"""

            setupGate3Workspace tmp "demo" (Some reviews) None (Some anchorUtc)

            runBothGates tmp "propose" (Some "demo") None true
            |> assertGateParity "UT-GATE-02" 1 [ "FAILED"; "se (false)" ])

    [<Fact>]
    let ``UT-GATE-03 / ST-02 / ST-04: apply-verify (se) 欠落または UAT 承認欠落で Gate 3 FAIL (PS1/SH 双方)`` () =
        // ST-02: 末尾が通常 apply (apply-verify でない)
        withTempDir "tbvm-st-02" (fun tmp ->
            let reviews =
                """# レビュー記録

- **フェーズ**: apply
- **レビュアー**: qa (qa-reviewer)
- **LGTM**: true
"""

            setupGate3Workspace tmp "demo" (Some reviews) None (Some anchorUtc)
            let p = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00", "Pass.trx")
            writeFileWithMtime p (buildTrxXml (Some 2) 2 2 0 0 0 0 0 0 "Completed" [] 0) false (Some anchorUtc)

            runBothGates tmp "archive" (Some "demo") None true
            |> assertGateParity "ST-02" 1 [ "FAILED"; "apply-verify" ])

        // ST-04: handover.md に UAT 承認記録なし
        withTempDir "tbvm-st-04" (fun tmp ->
            let handoverNoUat = "# 申し送り事項: demo\n\n- **変更名**: `demo`\n- **日付**: 2026-12-06\n"
            setupGate3Workspace tmp "demo" None (Some handoverNoUat) (Some anchorUtc)
            let p = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00", "Pass.trx")
            writeFileWithMtime p (buildTrxXml (Some 2) 2 2 0 0 0 0 0 0 "Completed" [] 0) false (Some anchorUtc)

            runBothGates tmp "archive" (Some "demo") None true
            |> assertGateParity "ST-04" 1 [ "FAILED"; "UAT承認" ])

    [<Fact>]
    let ``UT-GATE-04 / ST-03: [HOLD-01] 付け忘れ・handover 未転記で FAIL、解消済み宣言時は PASS (PS1/SH 双方)`` () =
        // ① 保留に [HOLD-01] タグ付け忘れ
        withTempDir "tbvm-ut-gate-04-missing-tag" (fun tmp ->
            let reviews =
                """# レビュー記録

- **フェーズ**: apply-verify
- **レビュアー**: se (se-reviewer)
- **LGTM**: true

### 指摘 1
- **内容**: 将来改善項目
- **対応方針**: 保留
"""

            setupGate3Workspace tmp "demo" (Some reviews) None (Some anchorUtc)
            let p = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00", "Pass.trx")
            writeFileWithMtime p (buildTrxXml (Some 2) 2 2 0 0 0 0 0 0 "Completed" [] 0) false (Some anchorUtc)

            runBothGates tmp "archive" (Some "demo") None true
            |> assertGateParity "UT-GATE-04-missing-tag" 1 [ "FAILED"; "[HOLD-01]" ])

        // ② ST-03: [HOLD-01] が handover.md に未転記
        withTempDir "tbvm-st-03-untranscribed" (fun tmp ->
            let reviews =
                """# レビュー記録

- **フェーズ**: apply-verify
- **レビュアー**: se (se-reviewer)
- **LGTM**: true

### 指摘 1 [HOLD-01]
- **内容**: 将来改善項目
- **対応方針**: 保留
"""

            setupGate3Workspace tmp "demo" (Some reviews) None (Some anchorUtc)
            let p = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00", "Pass.trx")
            writeFileWithMtime p (buildTrxXml (Some 2) 2 2 0 0 0 0 0 0 "Completed" [] 0) false (Some anchorUtc)

            runBothGates tmp "archive" (Some "demo") None true
            |> assertGateParity "ST-03-untranscribed" 1 [ "FAILED"; "[HOLD-01]" ])

        // ③ 後続で解消済み保留タグ: [HOLD-01] が宣言されれば転記不要で PASS
        withTempDir "tbvm-ut-gate-04-resolved" (fun tmp ->
            let reviews =
                """# レビュー記録

- **フェーズ**: apply
- **レビュアー**: pg (pg-reviewer)
- **LGTM**: true

### 指摘 1 [HOLD-01]
- **内容**: 一時保留項目
- **対応方針**: 保留

- **フェーズ**: apply-verify
- **レビュアー**: se (se-reviewer)
- **解消済み保留タグ**: [HOLD-01]
- **LGTM**: true
"""

            setupGate3Workspace tmp "demo" (Some reviews) None (Some anchorUtc)
            let p = Path.Combine(tmp, "test-results", "TestRun_2026-12-06_04_00_00", "Pass.trx")
            writeFileWithMtime p (buildTrxXml (Some 2) 2 2 0 0 0 0 0 0 "Completed" [] 0) false (Some anchorUtc)

            runBothGates tmp "archive" (Some "demo") None true
            |> assertGateParity "UT-GATE-04-resolved" 0 [ "PASSED" ])

    [<Fact>]
    let ``DT-14 / IT-03: 隔離 Git でフラット配置テスト Pass でも未コミットコード残存なら PS1/SH 双方 FAIL、かつ PS1/SH 終了コード一致`` () =
        withTempDir "tbvm-dt-14" (fun tmp ->
            setupGate3Workspace tmp "demo" None None (Some anchorUtc)
            writeFileWithMtime (Path.Combine(tmp, ".gitignore")) "test-results/\n" false None
            initAndCommitGitRepo tmp "feature/dt-14"

            // フラット配置で鮮度・結果 OK の .trx を配置
            let flatTrx = Path.Combine(tmp, "test-results", "flat.trx")
            writeFileWithMtime flatTrx (buildTrxXml (Some 2) 2 2 0 0 0 0 0 0 "Completed" [] 0) false (Some(anchorUtc.AddSeconds(5.0)))

            // 未コミットコードを追加
            writeFileWithMtime (Path.Combine(tmp, "src", "Dirty.fs")) "module Dirty\n" false (Some anchorUtc)

            let psRes, shRes = runBothGates tmp "archive" (Some "demo") None false
            psRes.ExitCode |> should equal shRes.ExitCode
            assertGateParity "DT-14" 1 [ "FAILED"; "src/Dirty.fs" ] (psRes, shRes))

    [<Fact>]
    let ``E2E-01: 隔離実 Git リポジトリ (日本語パス・.gitignore・複数 TestResults・MTP TRX) で -SkipGitCheck なし Gate 3 PASSED (PS1/SH 双方)`` () =
        withTempDir "tbvm-e2e-01" (fun tmp ->
            setupGate3Workspace tmp "e2e-demo" None None None
            writeFileWithMtime (Path.Combine(tmp, ".gitignore")) "test/*/TestResults/\n**/TestResults/\n" false None
            writeFileWithMtime (Path.Combine(tmp, "src", "動画管理.fs")) "module VideoManager\nlet run () = 0\n" false None
            initAndCommitGitRepo tmp "feature/e2e-happy"

            let commitMtime = File.GetLastWriteTimeUtc(Path.Combine(tmp, "src", "動画管理.fs"))
            let trxMtime = commitMtime.AddSeconds(2.0)

            let webTrx =
                Path.Combine(
                    tmp,
                    "test",
                    "TagBasedVideoManager.Tests",
                    "TestResults",
                    "TestRun_2026-12-06_04_00_00",
                    "Unit",
                    "Web.trx"
                )

            let renamerTrx =
                Path.Combine(
                    tmp,
                    "test",
                    "TagBasedVideoManager.Renamer.Tests",
                    "TestResults",
                    "TestRun_2026-12-06_04_00_00",
                    "Renamer.trx"
                )

            writeFileWithMtime webTrx (buildTrxXml (Some 10) 10 10 0 0 0 0 0 0 "Completed" [] 4) true (Some trxMtime)
            writeFileWithMtime renamerTrx (buildTrxXml (Some 5) 5 5 0 0 0 0 0 0 "Completed" [] 2) true (Some trxMtime)

            runBothGates tmp "archive" (Some "e2e-demo") None false
            |> assertGateParity "E2E-01" 0 [ "PASSED" ])

    [<Fact>]
    let ``E2E-02: Zero-State (エビデンス不在・coverage のみ 0 件) でクラッシュせず MTP 回復案内付き FAIL (PS1/SH 双方)`` () =
        withTempDir "tbvm-e2e-02-missing" (fun tmp ->
            setupGate3Workspace tmp "e2e-zero" None None (Some anchorUtc)
            let res = runBothGates tmp "archive" (Some "e2e-zero") None true
            assertGateParity "E2E-02-missing" 1 [ "FAILED" ] res
            assertContainsAnyParity "E2E-02-missing-mtp" [ "run_tests_with_coverage.ps1"; "dotnet test" ] res)

        withTempDir "tbvm-e2e-02-cov-only" (fun tmp ->
            setupGate3Workspace tmp "e2e-zero" None None (Some anchorUtc)
            let covPath = Path.Combine(tmp, "test", "TagBasedVideoManager.Renamer.Tests", "TestResults", "TestRun_2026-12-06_04_00_00", "coverage.cobertura.xml")
            writeFileWithMtime covPath """<?xml version="1.0" encoding="utf-8"?><coverage line-rate="1.0" />""" false (Some anchorUtc)

            let res = runBothGates tmp "archive" (Some "e2e-zero") None true
            assertGateParity "E2E-02-cov-only" 1 [ "FAILED"; "0 件" ] res
            assertContainsAnyParity "E2E-02-cov-only-mtp" [ "run_tests_with_coverage.ps1"; "dotnet test" ] res)

    [<Fact>]
    let ``E2E-03: Negative / Recovery Path (未コミット・失敗 TRX・[HOLD-01] 漏れで FAIL 後、修正・再テスト・再コミットで PASSED へ回復)`` () =
        withTempDir "tbvm-e2e-03" (fun tmp ->
            let reviewsWithHold =
                """# レビュー記録

- **フェーズ**: apply-verify
- **レビュアー**: se (se-reviewer)
- **使用プロトコル**: .agents/skills/sdd-apply/references/verify-fallback.md
- **LGTM**: true

### 指摘 1 [HOLD-01]
- **内容**: ログフォーマット改善
- **対応方針**: 保留
"""

            let handoverBefore =
                "# 申し送り事項: e2e-rec\n\n- **変更名**: `e2e-rec`\n- **日付**: 2026-12-06\n- **UAT承認**: 承認済み (2026-12-06)\n"

            setupGate3Workspace tmp "e2e-rec" (Some reviewsWithHold) (Some handoverBefore) None
            writeFileWithMtime (Path.Combine(tmp, ".gitignore")) "test/*/TestResults/\n" false None
            writeFileWithMtime (Path.Combine(tmp, "src", "App.fs")) "module App\nlet v = 1\n" false None
            initAndCommitGitRepo tmp "feature/e2e-recovery"

            // NG 状態: 失敗 TRX + 未コミットファイル + [HOLD-01] 未転記
            let run1Trx = Path.Combine(tmp, "test", "TagBasedVideoManager.Renamer.Tests", "TestResults", "TestRun_2026-12-06_04_00_00", "Renamer.trx")
            writeFileWithMtime run1Trx (buildTrxXml (Some 3) 3 2 1 0 0 0 0 0 "Failed" [ "RecoveryTargetTest" ] 0) true None
            writeFileWithMtime (Path.Combine(tmp, "src", "Fix.fs")) "module Fix\n" false None

            let ngRes = runBothGates tmp "archive" (Some "e2e-rec") None false
            assertGateParity "E2E-03-ng" 1 [ "FAILED"; "RecoveryTargetTest"; "[HOLD-01]"; "src/Fix.fs" ] ngRes

            // 回復手順: handover 転記、コード変更コミット、新しい成功 TRX 出力
            let handoverAfter =
                "# 申し送り事項: e2e-rec\n\n- **変更名**: `e2e-rec`\n- **日付**: 2026-12-06\n- **UAT承認**: 承認済み (2026-12-06)\n\n## 保留指摘\n- [HOLD-01] ログフォーマット改善\n"

            writeFileWithMtime (Path.Combine(tmp, "openspec", "changes", "e2e-rec", "handover.md")) handoverAfter false None

            let runGit (args: string list) =
                let r = run "git" ("-C" :: tmp :: args) tmp 30000
                Assert.True((r.ExitCode = 0), $"git 失敗: {r.StdErr}")

            runGit [ "add"; "src/Fix.fs" ]
            runGit [ "commit"; "-m"; "fix: commit pending code" ]

            let commitMtime = File.GetLastWriteTimeUtc(Path.Combine(tmp, "src", "Fix.fs"))
            let run2Trx = Path.Combine(tmp, "test", "TagBasedVideoManager.Renamer.Tests", "TestResults", "TestRun_2026-12-06_04_00_05", "Renamer.trx")
            writeFileWithMtime run2Trx (buildTrxXml (Some 3) 3 3 0 0 0 0 0 0 "Completed" [] 0) true (Some(commitMtime.AddSeconds(2.0)))

            runBothGates tmp "archive" (Some "e2e-rec") None false
            |> assertGateParity "E2E-03-recovered" 0 [ "PASSED" ])
