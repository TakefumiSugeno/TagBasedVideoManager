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

    /// 一時ディレクトリを作成し、テスト終了後に必ず削除する
    let private withTempDir (prefix: string) (action: string -> unit) =
        let dir = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}")
        Directory.CreateDirectory dir |> ignore

        try
            action dir
        finally
            try
                if Directory.Exists dir then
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
