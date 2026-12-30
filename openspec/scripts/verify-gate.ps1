<#
.SYNOPSIS
    OpenSpec SDD/TDD ワークフローのフェーズゲート（完了基準 / Definition of Done）を機械的に検証する。

.DESCRIPTION
    ドキュメント上のルール（ソフトガードレール）だけでは防げない「レビュー飛ばし」「未記入テンプレ放置」
    「テストの skip 化」「未完了タスクのまま Archive」「エビデンス鮮度切れ・失敗 XML」「保留タグ転記漏れ」等を
    機械的に検査し、未達項目があれば終了コード 1 で停止する。

    Gate 種別:
      - pre-propose (Gate 0): トピックブランチ（feature/*, fix/* 等）上にいるか、ベースブランチ直作業でないか
      - propose     (Gate 1): 必須計画成果物（proposal/specs/design/test_plan/tasks）とロール別最新 LGTM の確認
      - apply       (Gate 2): Apply レビュー記録（ロール別最新 LGTM・保留タグ・未記入プレースホルダなし）とテスト skip 放置がないことの確認
      - archive     (Gate 3): 全タスク [x] 完了、apply-verify (se) LGTM、handover.md UAT承認・保留タグ転記、
                              テスト結果 XML 構文・合否・コード mtime 鮮度、未コミット変更ゼロの確認

.PARAMETER Gate
    検証するゲート名（pre-propose | propose | apply | archive）。

.PARAMETER ChangeName
    対象の OpenSpec change 名（pre-propose 以外では必須）。

.PARAMETER Level
    適用規模レベル（L1 | L2 | L3）。省略時は .openspec.yaml または proposal.md から自動判定（既定: L2）。

.PARAMETER TargetPath
    プロジェクトルートパス。既定: カレントディレクトリ。

.PARAMETER BaseBranch
    ベースブランチ名。既定: develop

.PARAMETER EvidenceDir
    テストエビデンス出力先ディレクトリ（任意指定）。未指定・空・未置換プレースホルダ時は
    <TargetPath>/test-results が存在すればそれを、不在時は存在するすべての
    <TargetPath>/test/TestResults および <TargetPath>/test/*/TestResults を自動収集する。

.PARAMETER SkipGitCheck
    Git ブランチおよび未コミット変更の検証をスキップする（テスト環境用）。

.EXAMPLE
    pwsh ./openspec/scripts/verify-gate.ps1 -Gate pre-propose
    pwsh ./openspec/scripts/verify-gate.ps1 -Gate propose -ChangeName add-user-auth -Level L2
    pwsh ./openspec/scripts/verify-gate.ps1 -Gate apply   -ChangeName add-user-auth
    pwsh ./openspec/scripts/verify-gate.ps1 -Gate archive -ChangeName add-user-auth
#>
[System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidUsingWriteHost', '', Justification = 'CLI UI の色付きゲート判定出力用であり、パイプライン戻り値を汚染させないための意図的利用（PowerShell 7 前提）')]
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('pre-propose', 'propose', 'apply', 'archive')]
    [string]$Gate,

    [string]$ChangeName,

    [ValidateSet('', 'L1', 'L2', 'L3')]
    [string]$Level = '',

    [string]$TargetPath = '.',

    [string]$BaseBranch = 'develop',

    [string]$EvidenceDir = '',

    [switch]$SkipGitCheck
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:Failures = New-Object System.Collections.Generic.List[string]
$script:Warnings = New-Object System.Collections.Generic.List[string]

function Pass([string]$Message) {
    Write-Host "  [PASS] $Message" -ForegroundColor Green
}

function Fail([string]$Message) {
    $script:Failures.Add($Message)
    Write-Host "  [FAIL] $Message" -ForegroundColor Red
}

function Warn([string]$Message) {
    $script:Warnings.Add($Message)
    Write-Host "  [WARN] $Message" -ForegroundColor Yellow
}

function Read-Utf8([string]$Path) {
    return [System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8)
}

function Invoke-GitUtf8([string]$RepoRoot, [string[]]$GitArgs) {
    $psi = [System.Diagnostics.ProcessStartInfo]::new('git')
    $psi.ArgumentList.Add('-C')
    $psi.ArgumentList.Add($RepoRoot)
    $psi.ArgumentList.Add('-c')
    $psi.ArgumentList.Add('core.quotepath=false')
    foreach ($a in $GitArgs) {
        $psi.ArgumentList.Add($a)
    }
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $psi.StandardErrorEncoding = [System.Text.Encoding]::UTF8

    $proc = [System.Diagnostics.Process]::Start($psi)
    try {
        $stdoutTask = $proc.StandardOutput.ReadToEndAsync()
        $stderrTask = $proc.StandardError.ReadToEndAsync()
        if (-not $proc.WaitForExit(30000)) {
            try {
                $proc.Kill($true)
            }
            catch {
                # 既に終了している場合は無視
            }
            return [pscustomobject]@{
                ExitCode = -1
                Stdout   = ''
                Stderr   = "git コマンドが 30 秒以内に完了しませんでした（タイムアウトにより強制終了）: git $($GitArgs -join ' ')"
            }
        }
        $proc.WaitForExit()
        return [pscustomobject]@{
            ExitCode = $proc.ExitCode
            Stdout   = $stdoutTask.GetAwaiter().GetResult()
            Stderr   = $stderrTask.GetAwaiter().GetResult()
        }
    }
    finally {
        $proc.Dispose()
    }
}

function ConvertTo-UnixSecond([datetime]$UtcTime) {
    return [DateTimeOffset]::new($UtcTime.ToUniversalTime()).ToUnixTimeSeconds()
}

function Format-UnixSecondsIso([long]$Epoch) {
    return [DateTimeOffset]::FromUnixTimeSeconds($Epoch).UtcDateTime.ToString('yyyy-MM-ddTHH:mm:ssZ')
}

function ConvertTo-CommentFreeMarkdown([string]$RawText) {
    $lines = $RawText.Replace("`r`n", "`n").Replace("`r", "`n") -split "`n"
    $out = New-Object System.Collections.Generic.List[string]
    $inFence = $false
    $fenceChar = ''
    $fenceLen = 0

    foreach ($line in $lines) {
        if (-not $inFence) {
            if ($line -match '^\s*(`{3,}|~{3,})(.*)$') {
                $marker = $Matches[1]
                $rest = $Matches[2]
                $fc = $marker.Substring(0, 1)
                if ($fc -eq '~' -or -not $rest.Contains('`')) {
                    $inFence = $true
                    $fenceChar = $fc
                    $fenceLen = $marker.Length
                    continue
                }
            }
            $out.Add($line)
        }
        else {
            if ($line -match '^\s*(`{3,}|~{3,})\s*$') {
                $closeMarker = $Matches[1]
                if ($closeMarker.Substring(0, 1) -eq $fenceChar -and $closeMarker.Length -ge $fenceLen) {
                    $inFence = $false
                    $fenceChar = ''
                    $fenceLen = 0
                }
            }
        }
    }

    $noFences = $out -join "`n"
    return [regex]::Replace($noFences, '<!--[\s\S]*?-->', '')
}

function New-EvidenceRootInfo([string]$RelPath, [string]$FullPath) {
    $normRel = $RelPath.Replace('\', '/').TrimEnd('/')
    if ([string]::IsNullOrWhiteSpace($normRel)) {
        $normRel = '.'
    }
    $exRel = if ($normRel -eq '.') { '' } else { $normRel }
    $exPrefix = if ($exRel) { "$exRel/" } else { '' }
    return [pscustomobject]@{
        RelPath       = $normRel
        FullPath      = [System.IO.Path]::GetFullPath($FullPath)
        ExcludeRel    = $exRel
        ExcludePrefix = $exPrefix
        Exists        = (Test-Path -LiteralPath $FullPath -PathType Container)
    }
}

function Resolve-EvidenceDirectories([string]$ProjectRoot, [string]$Requested) {
    $placeholder = '{{' + 'EVIDENCE_DIR}}'
    $trimmed = if ($null -eq $Requested) { '' } else { $Requested.Trim() }
    $rootFull = [System.IO.Path]::GetFullPath($ProjectRoot).TrimEnd('\', '/')

    if ([string]::IsNullOrWhiteSpace($trimmed) -or $trimmed -eq $placeholder) {
        $legacyDir = Join-Path $rootFull 'test-results'
        if (Test-Path -LiteralPath $legacyDir -PathType Container) {
            return [pscustomobject]@{
                IsInvalid    = $false
                ErrorMessage = ''
                IsExplicit   = $false
                Roots        = @(New-EvidenceRootInfo -RelPath 'test-results' -FullPath $legacyDir)
            }
        }

        $found = New-Object System.Collections.Generic.List[object]
        $seenRel = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)

        $directTestResults = Join-Path $rootFull 'test/TestResults'
        if (Test-Path -LiteralPath $directTestResults -PathType Container) {
            if ($seenRel.Add('test/TestResults')) {
                $found.Add((New-EvidenceRootInfo -RelPath 'test/TestResults' -FullPath $directTestResults))
            }
        }

        $testBase = Join-Path $rootFull 'test'
        if (Test-Path -LiteralPath $testBase -PathType Container) {
            foreach ($subDir in (Get-ChildItem -LiteralPath $testBase -Directory -ErrorAction SilentlyContinue)) {
                $subTr = Join-Path $subDir.FullName 'TestResults'
                if (Test-Path -LiteralPath $subTr -PathType Container) {
                    $rel = "test/$($subDir.Name)/TestResults"
                    if ($seenRel.Add($rel)) {
                        $found.Add((New-EvidenceRootInfo -RelPath $rel -FullPath $subTr))
                    }
                }
            }
        }

        $sortedRoots = @($found | Sort-Object { $_.RelPath } -CaseSensitive)
        return [pscustomobject]@{
            IsInvalid    = $false
            ErrorMessage = ''
            IsExplicit   = $false
            Roots        = $sortedRoots
        }
    }

    if ($trimmed -match '(^|[\\/])\.\.([\\/]|$)') {
        return [pscustomobject]@{
            IsInvalid    = $true
            ErrorMessage = "不正な -EvidenceDir 指定です（'..' を含むパス参照は許可されていません）: $trimmed"
            IsExplicit   = $true
            Roots        = @()
        }
    }

    $rootPrefix = $rootFull + [System.IO.Path]::DirectorySeparatorChar
    $candidatePath = if ([System.IO.Path]::IsPathRooted($trimmed)) {
        [System.IO.Path]::GetFullPath($trimmed)
    }
    else {
        [System.IO.Path]::GetFullPath((Join-Path $rootFull $trimmed))
    }

    if ($candidatePath.StartsWith($rootPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        $rel = $candidatePath.Substring($rootPrefix.Length).Replace('\', '/').TrimEnd('/')
        return [pscustomobject]@{
            IsInvalid    = $false
            ErrorMessage = ''
            IsExplicit   = $true
            Roots        = @(New-EvidenceRootInfo -RelPath $rel -FullPath $candidatePath)
        }
    }
    if ($candidatePath -eq $rootFull) {
        return [pscustomobject]@{
            IsInvalid    = $false
            ErrorMessage = ''
            IsExplicit   = $true
            Roots        = @(New-EvidenceRootInfo -RelPath '.' -FullPath $candidatePath)
        }
    }
    return [pscustomobject]@{
        IsInvalid    = $true
        ErrorMessage = "不正な -EvidenceDir 指定です（プロジェクトルート外への参照は許可されていません）: $trimmed"
        IsExplicit   = $true
        Roots        = @()
    }
}

function Get-MtpRecoveryHint {
    return "回復コマンド: pwsh ./test/TagBasedVideoManager.Tests/run_tests_with_coverage.ps1 / pwsh ./test/TagBasedVideoManager.Renamer.Tests/run_tests_with_coverage.ps1 / dotnet test --project <test.fsproj> -- --results-directory <TestResults/TestRun_ts> --report-xunit-trx"
}

function Get-RunRoot([string]$RelFromEvRoot) {
    $norm = $RelFromEvRoot.Replace('\', '/').TrimStart('/')
    $parts = $norm -split '/'
    if ($parts.Length -le 1) {
        return '.'
    }
    for ($i = 0; $i -lt ($parts.Length - 1); $i++) {
        if ($parts[$i] -match '^TestRun_[^/]+$') {
            return ($parts[0..$i] -join '/')
        }
    }
    return ($parts[0..($parts.Length - 2)] -join '/')
}

function New-EvidenceResult(
    [string]$Status,
    [string]$RelPath,
    [string]$RelFromEvRoot,
    [string]$RunRoot,
    [long]$Mtime,
    [bool]$HasFailures,
    [string[]]$FailMessages
) {
    return [pscustomobject]@{
        Status        = $Status
        RelPath       = $RelPath
        RelFromEvRoot = $RelFromEvRoot
        RunRoot       = $RunRoot
        Mtime         = $Mtime
        HasFailures   = $HasFailures
        FailMessages  = $FailMessages
    }
}

function Test-PathExcludedByEvidenceRoots([string]$RelPath, [object[]]$EvRoots) {
    foreach ($er in $EvRoots) {
        if ($er.ExcludePrefix -and (
                $RelPath.StartsWith($er.ExcludePrefix, [System.StringComparison]::OrdinalIgnoreCase) -or
                $RelPath.Equals($er.ExcludeRel, [System.StringComparison]::OrdinalIgnoreCase))) {
            return $true
        }
    }
    return $false
}

function Test-EvidenceFile([System.IO.FileInfo]$File, [string]$RelFromProject, [string]$RelFromEvRoot) {
    $hint = Get-MtpRecoveryHint
    $runRoot = Get-RunRoot $RelFromEvRoot
    $mtime = ConvertTo-UnixSecond $File.LastWriteTimeUtc
    $failMsgs = New-Object System.Collections.Generic.List[string]
    $intStyle = [System.Globalization.NumberStyles]::Integer
    $invCulture = [System.Globalization.CultureInfo]::InvariantCulture

    if ($File.Length -eq 0) {
        $failMsgs.Add("テスト結果ファイルが空（0 バイト）です: $RelFromProject（空ファイルを削除し、テストを再実行してください。$hint）")
        return (New-EvidenceResult 'BROKEN' $RelFromProject $RelFromEvRoot $runRoot $mtime $true $failMsgs.ToArray())
    }

    $xmlDoc = [System.Xml.XmlDocument]::new()
    $xmlDoc.XmlResolver = $null
    $readerSettings = [System.Xml.XmlReaderSettings]::new()
    $readerSettings.DtdProcessing = [System.Xml.DtdProcessing]::Ignore
    $readerSettings.XmlResolver = $null
    try {
        $xmlReader = [System.Xml.XmlReader]::Create($File.FullName, $readerSettings)
        try {
            $xmlDoc.Load($xmlReader)
        }
        finally {
            $xmlReader.Dispose()
        }
    }
    catch {
        $failMsgs.Add("テスト結果 XML の構文が破損しています: $RelFromProject（$($_.Exception.Message)）。破損ファイルを削除してテストを再実行してください。$hint")
        return (New-EvidenceResult 'BROKEN' $RelFromProject $RelFromEvRoot $runRoot $mtime $true $failMsgs.ToArray())
    }

    if ($null -eq $xmlDoc.DocumentElement) {
        $failMsgs.Add("テスト結果 XML の構文が破損しています（ルート要素がありません）: $RelFromProject。破損ファイルを削除してテストを再実行してください。$hint")
        return (New-EvidenceResult 'BROKEN' $RelFromProject $RelFromEvRoot $runRoot $mtime $true $failMsgs.ToArray())
    }

    $isTrxExt = $File.Extension.Equals('.trx', [System.StringComparison]::OrdinalIgnoreCase)
    $allElements = @($xmlDoc.SelectNodes('//*') | Where-Object { $_.NodeType -eq [System.Xml.XmlNodeType]::Element })
    $testRunNodes = @($allElements | Where-Object { $_.LocalName -eq 'TestRun' })

    if ($testRunNodes.Count -gt 0) {
        $countersNodes = @($allElements | Where-Object { $_.LocalName -eq 'Counters' })
        if ($countersNodes.Count -eq 0) {
            $failMsgs.Add("テスト結果 TRX の構文が破損しています（<Counters> 要素が欠落しています）: $RelFromProject。破損ファイルを削除してテストを再実行してください。$hint")
            return (New-EvidenceResult 'BROKEN' $RelFromProject $RelFromEvRoot $runRoot $mtime $true $failMsgs.ToArray())
        }

        $counterNames = @('total', 'executed', 'passed', 'failed', 'error', 'timeout', 'aborted', 'inconclusive', 'notExecuted')
        $sums = @{}
        foreach ($cname in $counterNames) { $sums[$cname] = [long]0 }
        $anyHasExecuted = $false
        $negativeAttrs = New-Object System.Collections.Generic.List[string]

        foreach ($cn in $countersNodes) {
            $parsed = @{}
            foreach ($cname in $counterNames) {
                if ($cn.HasAttribute($cname)) {
                    $rawAttr = $cn.GetAttribute($cname).Trim()
                    [long]$numVal = 0
                    $isInt = [long]::TryParse($rawAttr, $intStyle, $invCulture, [ref]$numVal)
                    if ($rawAttr -match '^-' -or ($isInt -and $numVal -lt 0)) {
                        $negativeAttrs.Add("Counters.$cname=$rawAttr")
                    }
                    elseif ($isInt) {
                        $parsed[$cname] = $numVal
                    }
                }
            }

            if ($parsed.ContainsKey('total')) {
                $sums['total'] += $parsed['total']
            }
            elseif ($parsed.ContainsKey('executed')) {
                $sums['total'] += $parsed['executed']
            }

            if ($parsed.ContainsKey('executed')) {
                $anyHasExecuted = $true
                $sums['executed'] += $parsed['executed']
            }

            foreach ($cname in @('passed', 'failed', 'error', 'timeout', 'aborted', 'inconclusive', 'notExecuted')) {
                if ($parsed.ContainsKey($cname)) {
                    $sums[$cname] += $parsed[$cname]
                }
            }
        }

        if ($negativeAttrs.Count -gt 0) {
            $failMsgs.Add("テスト結果 TRX に負数の属性が含まれています（不正属性）: $RelFromProject ($($negativeAttrs -join ', '))。破損ファイルを削除してテストを再実行してください。$hint")
            return (New-EvidenceResult 'BROKEN' $RelFromProject $RelFromEvRoot $runRoot $mtime $true $failMsgs.ToArray())
        }

        $countersSummary = ($counterNames | ForEach-Object { "$_=$($sums[$_])" }) -join ', '

        $outcomeVal = ''
        $badOutcome = ''
        foreach ($rs in ($allElements | Where-Object { $_.LocalName -eq 'ResultSummary' })) {
            if ($rs.HasAttribute('outcome')) {
                $ov = $rs.GetAttribute('outcome').Trim()
                if (-not [string]::IsNullOrEmpty($ov)) {
                    $outcomeVal = $ov
                    if ($ov -notmatch '^(?i)(Completed|Passed)$') {
                        $badOutcome = $ov
                    }
                }
            }
        }

        $failedTests = New-Object System.Collections.Generic.List[string]
        foreach ($utr in ($allElements | Where-Object { $_.LocalName -eq 'UnitTestResult' })) {
            if ($utr.HasAttribute('outcome') -and $utr.GetAttribute('outcome').Trim() -match '^(?i)Failed$') {
                if ($utr.HasAttribute('testName')) {
                    $tn = $utr.GetAttribute('testName').Trim()
                    if (-not [string]::IsNullOrEmpty($tn)) {
                        $failedTests.Add($tn)
                        if ($failedTests.Count -ge 5) { break }
                    }
                }
            }
        }

        if ($sums['total'] -le 0) {
            $failMsgs.Add("テスト結果 TRX の実行テスト総数が 0 件です: $RelFromProject ($countersSummary)。有効なテストを実行して TRX を再出力してください。$hint")
        }
        elseif ($anyHasExecuted -and $sums['executed'] -le 0) {
            $failMsgs.Add("テスト結果 TRX で全件スキップされています（executed=0 / 実行 0 件）: $RelFromProject ($countersSummary)。スキップを解消してテストを再実行してください。$hint")
        }

        $failIndicators = New-Object System.Collections.Generic.List[string]
        foreach ($fk in @('failed', 'error', 'timeout', 'aborted', 'inconclusive')) {
            if ($sums[$fk] -gt 0) { $failIndicators.Add("$fk=$($sums[$fk])") }
        }

        if ($failIndicators.Count -gt 0 -or -not [string]::IsNullOrEmpty($badOutcome)) {
            $detailParts = New-Object System.Collections.Generic.List[string]
            if (-not [string]::IsNullOrEmpty($badOutcome)) {
                $detailParts.Add("outcome=$badOutcome")
            }
            elseif (-not [string]::IsNullOrEmpty($outcomeVal)) {
                $detailParts.Add("outcome=$outcomeVal")
            }
            if ($failIndicators.Count -gt 0) {
                $detailParts.Add(($failIndicators -join ', '))
            }
            $detailParts.Add("Counters: $countersSummary")
            if ($failedTests.Count -gt 0) {
                $detailParts.Add("失敗テスト(先頭最大5件): $($failedTests -join ', ')")
            }
            $failMsgs.Add("テスト結果 TRX に失敗/異常が記録されています: $RelFromProject ($($detailParts -join ' / '))。問題を修正し、テストを再実行してください。$hint")
        }

        return (New-EvidenceResult 'VALID' $RelFromProject $RelFromEvRoot $runRoot $mtime ($failMsgs.Count -gt 0) $failMsgs.ToArray())
    }

    if ($isTrxExt) {
        $failMsgs.Add("テスト結果 TRX の構文が破損しています（<TestRun> 要素が欠落しています）: $RelFromProject。破損ファイルを削除してテストを再実行してください。$hint")
        return (New-EvidenceResult 'BROKEN' $RelFromProject $RelFromEvRoot $runRoot $mtime $true $failMsgs.ToArray())
    }

    $testElements = @($allElements | Where-Object { $_.LocalName -in @('testsuite', 'testsuites', 'test-run', 'test-results') })
    if ($testElements.Count -eq 0) {
        return (New-EvidenceResult 'SKIP' $RelFromProject $RelFromEvRoot $runRoot $mtime $false @())
    }

    [long]$totalTests = 0
    $failDetails = New-Object System.Collections.Generic.List[string]
    $negativeJunitAttrs = New-Object System.Collections.Generic.List[string]
    foreach ($el in $testElements) {
        foreach ($cntAttr in @('tests', 'total')) {
            if ($el.HasAttribute($cntAttr)) {
                $rawAttr = $el.GetAttribute($cntAttr).Trim()
                [long]$cntVal = 0
                $isInt = [long]::TryParse($rawAttr, $intStyle, $invCulture, [ref]$cntVal)
                if ($rawAttr -match '^-' -or ($isInt -and $cntVal -lt 0)) {
                    $negativeJunitAttrs.Add("$($el.LocalName).$cntAttr=$rawAttr")
                }
                elseif ($isInt) {
                    $totalTests += $cntVal
                }
            }
        }
        foreach ($failAttr in @('failures', 'errors', 'failed')) {
            if ($el.HasAttribute($failAttr)) {
                $rawAttr = $el.GetAttribute($failAttr).Trim()
                [long]$failVal = 0
                $isInt = [long]::TryParse($rawAttr, $intStyle, $invCulture, [ref]$failVal)
                if ($rawAttr -match '^-' -or ($isInt -and $failVal -lt 0)) {
                    $negativeJunitAttrs.Add("$($el.LocalName).$failAttr=$rawAttr")
                }
                elseif ($isInt -and $failVal -gt 0) {
                    $failDetails.Add("$failAttr=$failVal")
                }
            }
        }
    }

    if ($negativeJunitAttrs.Count -gt 0) {
        $failMsgs.Add("テスト結果 XML に負数の属性が含まれています（不正属性）: $RelFromProject ($($negativeJunitAttrs -join ', '))。破損ファイルを削除してテストを再実行してください。$hint")
        return (New-EvidenceResult 'BROKEN' $RelFromProject $RelFromEvRoot $runRoot $mtime $true $failMsgs.ToArray())
    }

    if ($totalTests -le 0) {
        $failMsgs.Add("テスト結果 XML の実行テスト総数が 0 件です: $RelFromProject（有効なテストを実行して XML を再出力してください。$hint）")
    }
    elseif ($failDetails.Count -gt 0) {
        $failMsgs.Add("テスト結果 XML に失敗/エラーが記録されています: $RelFromProject ($($failDetails -join ', '))。問題を修正し、テストを再実行してください。$hint")
    }

    return (New-EvidenceResult 'VALID' $RelFromProject $RelFromEvRoot $runRoot $mtime ($failMsgs.Count -gt 0) $failMsgs.ToArray())
}

function Select-LatestRunForRoot([object]$EvRoot, [string]$RootNorm) {
    $evNorm = $EvRoot.FullPath.TrimEnd('\', '/')
    $files = @(
        Get-ChildItem -LiteralPath $EvRoot.FullPath -Recurse -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Extension -match '^(?i)\.(xml|trx)$' } |
            Sort-Object { $_.FullName } -CaseSensitive
    )

    $candidates = New-Object System.Collections.Generic.List[object]
    $skippedNonTestXml = 0

    foreach ($f in $files) {
        $relProj = if ($f.FullName.StartsWith($RootNorm + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)) {
            $f.FullName.Substring($RootNorm.Length + 1).Replace('\', '/')
        }
        else {
            $f.Name
        }
        $relEv = if ($f.FullName.StartsWith($evNorm + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)) {
            $f.FullName.Substring($evNorm.Length + 1).Replace('\', '/')
        }
        else {
            $f.Name
        }

        $res = Test-EvidenceFile -File $f -RelFromProject $relProj -RelFromEvRoot $relEv
        if ($res.Status -eq 'SKIP') {
            $skippedNonTestXml++
        }
        else {
            $candidates.Add($res)
        }
    }

    if ($candidates.Count -eq 0) {
        return [pscustomobject]@{
            EvRoot            = $EvRoot
            CandidateCount    = 0
            SkippedNonTestXml = $skippedNonTestXml
            SkippedPastRuns   = 0
            SelectedRun       = $null
        }
    }

    $groups = @{}
    foreach ($c in $candidates) {
        if (-not $groups.ContainsKey($c.RunRoot)) {
            $groups[$c.RunRoot] = New-Object System.Collections.Generic.List[object]
        }
        $groups[$c.RunRoot].Add($c)
    }

    $bestRun = $null
    foreach ($rr in $groups.Keys) {
        $items = $groups[$rr].ToArray()
        [long]$maxMt = [long]::MinValue
        [long]$minMt = [long]::MaxValue
        $triggerFile = ''
        $oldestFile = ''
        $oldestEvRel = ''

        foreach ($it in $items) {
            if ($it.Mtime -gt $maxMt -or ($it.Mtime -eq $maxMt -and [string]::CompareOrdinal($it.RelFromEvRoot, $triggerFile) -gt 0)) {
                $maxMt = $it.Mtime
                $triggerFile = $it.RelFromEvRoot
            }
            if ($it.Mtime -lt $minMt -or ($it.Mtime -eq $minMt -and [string]::CompareOrdinal($it.RelFromEvRoot, $oldestEvRel) -lt 0)) {
                $minMt = $it.Mtime
                $oldestEvRel = $it.RelFromEvRoot
                $oldestFile = $it.RelPath
            }
        }

        $runObj = [pscustomobject]@{
            RunRoot     = $rr
            MaxMtime    = $maxMt
            MinMtime    = $minMt
            TriggerFile = $triggerFile
            OldestFile  = $oldestFile
            Items       = $items
        }

        if ($null -eq $bestRun -or
            $runObj.MaxMtime -gt $bestRun.MaxMtime -or
            ($runObj.MaxMtime -eq $bestRun.MaxMtime -and [string]::CompareOrdinal($runObj.RunRoot, $bestRun.RunRoot) -gt 0)) {
            $bestRun = $runObj
        }
    }

    return [pscustomobject]@{
        EvRoot            = $EvRoot
        CandidateCount    = $candidates.Count
        SkippedNonTestXml = $skippedNonTestXml
        SkippedPastRuns   = ($groups.Count - 1)
        SelectedRun       = $bestRun
    }
}

function Get-CodeMaxMtime([string]$ProjectRoot, [string]$RootNorm, [object[]]$EvRoots) {
    $gitDir = Join-Path $ProjectRoot '.git'
    $isGitRepo = Test-Path -LiteralPath $gitDir
    $candidateRelPaths = New-Object System.Collections.Generic.List[string]

    if ($isGitRepo) {
        $lsRes = Invoke-GitUtf8 -RepoRoot $ProjectRoot -GitArgs @('ls-files', '-z', '--cached', '--others', '--exclude-standard')
        if ($lsRes.ExitCode -ne 0) {
            return [pscustomobject]@{
                EnumFailed    = $true
                ErrorMessage  = "git ls-files の実行に失敗しました（終了コード: $($lsRes.ExitCode)）: $($lsRes.Stderr.Trim())。git status 等でリポジトリ状態を確認してください"
                CodeCount     = 0
                MaxCodeMtime  = [long]0
                NewestCodeRel = ''
            }
        }
        elseif (-not [string]::IsNullOrEmpty($lsRes.Stdout)) {
            foreach ($entry in ($lsRes.Stdout -split "`0")) {
                if (-not [string]::IsNullOrEmpty($entry)) {
                    $candidateRelPaths.Add(($entry.Replace('\', '/') -replace '^(?:\./)+', ''))
                }
            }
        }
    }
    else {
        $allFiles = Get-ChildItem -LiteralPath $ProjectRoot -Recurse -File -ErrorAction SilentlyContinue
        foreach ($f in $allFiles) {
            $candidateRelPaths.Add($f.FullName.Substring($RootNorm.Length + 1).Replace('\', '/'))
        }
    }

    $nonGitExcludePattern = '(?i)(?:^openspec(?:/|$)|(?:^|/)(?:\.git|node_modules|bin|obj|__pycache__|\.pytest_cache|\.venv|dist|coverage|TestResults)(?:/|$))'
    $codeCount = 0
    [long]$maxCodeMtime = 0
    $newestCodeRel = ''

    foreach ($rel in $candidateRelPaths) {
        if ($rel -match '(?i)^openspec(?:/|$)' -or $rel -match '(?i)\.md$' -or $rel -eq '.gitignore') { continue }
        if ($rel -match '(?i)(?:^|/)TestResults(?:/|$)') { continue }
        if (-not $isGitRepo -and ($rel -match $nonGitExcludePattern)) { continue }

        if (Test-PathExcludedByEvidenceRoots -RelPath $rel -EvRoots $EvRoots) { continue }

        $full = Join-Path $ProjectRoot $rel
        if (Test-Path -LiteralPath $full -PathType Leaf) {
            $codeCount++
            $mt = ConvertTo-UnixSecond ([System.IO.FileInfo]::new($full).LastWriteTimeUtc)
            if ($mt -gt $maxCodeMtime) {
                $maxCodeMtime = $mt
                $newestCodeRel = $rel
            }
        }
    }

    return [pscustomobject]@{
        EnumFailed    = $false
        ErrorMessage  = ''
        CodeCount     = $codeCount
        MaxCodeMtime  = $maxCodeMtime
        NewestCodeRel = $newestCodeRel
    }
}

function Get-NormalizedRole([string]$RawRoleText) {
    $roles = New-Object System.Collections.Generic.List[string]
    $seen = New-Object 'System.Collections.Generic.HashSet[string]'
    foreach ($m in [regex]::Matches($RawRoleText, '(?i)(?<![a-z0-9_])(user|se|pg|qa)(?:-reviewer)?(?![a-z0-9_])')) {
        $r = $m.Groups[1].Value.ToLowerInvariant()
        if ($seen.Add($r)) {
            $roles.Add($r)
        }
    }
    if ($roles.Count -eq 0) {
        $cleaned = $RawRoleText.Trim().Trim('`')
        if ($cleaned) {
            $tok = (($cleaned -split '[\s(/,&・+]+')[0]).ToLowerInvariant()
            if ($tok) {
                $roles.Add($tok)
            }
        }
    }
    return @($roles)
}

function ConvertFrom-ReviewsMarkdown([string]$RawText) {
    $clean = ConvertTo-CommentFreeMarkdown $RawText
    $lines = $clean -split "`n"

    $reviewBlocks = New-Object System.Collections.Generic.List[object]
    $allBlocks = New-Object System.Collections.Generic.List[object]
    $roleLatestLgtm = [ordered]@{}
    $anonLatestLgtm = ''
    $lastOverallLgtm = ''

    $newBlock = {
        return [pscustomobject]@{
            Phase    = ''
            Roles    = @()
            Lgtm     = ''
            SawPhase = $false
            SawRole  = $false
            SawLgtm  = $false
            HasText  = $false
            Lines    = (New-Object System.Collections.Generic.List[string])
        }
    }
    $current = & $newBlock

    $flushBlock = {
        param($blk)
        if ($blk.SawPhase -or $blk.SawRole -or $blk.SawLgtm -or $blk.HasText) {
            $allBlocks.Add($blk)
        }
        if ($blk.SawPhase -or $blk.SawRole -or $blk.SawLgtm) {
            $reviewBlocks.Add($blk)
        }
    }

    foreach ($line in $lines) {
        if ($line -match '^#\s+') {
            if ($current.SawPhase -or $current.SawRole -or $current.SawLgtm -or $current.HasText) {
                & $flushBlock $current
                $current = & $newBlock
            }
        }
        elseif ($line -match '^(?i)-\s*\*\*フェーズ\*\*:\s*(.+)$') {
            if ($current.SawPhase -or $current.SawLgtm) {
                & $flushBlock $current
                $current = & $newBlock
            }
            $current.Phase = $Matches[1].Trim().Trim('`').Trim().ToLowerInvariant()
            $current.SawPhase = $true
        }
        elseif ($line -match '^(?i)-\s*\*\*レビュアー\*\*:\s*(.+)$') {
            if ($current.SawRole -or $current.SawLgtm) {
                & $flushBlock $current
                $current = & $newBlock
            }
            $parsedRoles = @(Get-NormalizedRole $Matches[1])
            $current.Roles = $parsedRoles
            $current.SawRole = $true
            foreach ($r in $parsedRoles) {
                $roleLatestLgtm[$r] = 'missing'
            }
        }
        elseif ($line -match '(?i)^-\s*\*\*LGTM\*\*:\s*(true|false)(?:\b|[\s(（、。,]|$)') {
            $lgtmVal = $Matches[1].ToLowerInvariant()
            $current.Lgtm = $lgtmVal
            $current.SawLgtm = $true
            $lastOverallLgtm = $lgtmVal
            if ($current.Roles.Count -gt 0) {
                foreach ($r in $current.Roles) {
                    $roleLatestLgtm[$r] = $lgtmVal
                }
            }
            else {
                $anonLatestLgtm = $lgtmVal
            }
        }

        if (-not [string]::IsNullOrWhiteSpace($line)) {
            $current.HasText = $true
        }
        $current.Lines.Add($line)
    }

    & $flushBlock $current

    # 指摘セクション単位の「保留」+ [HOLD-01] 付け忘れ検査・限定タグ抽出（単一パス）
    $holdPolicyRegex = '^-\s*\*\*対応方針\*\*:\s*保留(?:とする|扱い|のまま|など)?(?:\b|[\s(（、。,]|$)'
    $holdTagRegex = '\[HOLD-([0-9]{2,})\]'
    $issueHeadingRegex = '^#{3,4}\s+指摘'
    $sectionEndRegex = '^(?:#{1,4}\s+|---+\s*$)'
    $metaBoundaryRegex = '^-\s*\*\*(?:内容|対応方針|LGTM|条件付きLGTM|保留指摘(?:（申し送り）)?|解消済み保留タグ|次のアクション|フェーズ|レビュアー)\*\*:'

    $missingHoldTagSections = New-Object System.Collections.Generic.List[string]
    $allHoldTags = New-Object 'System.Collections.Generic.HashSet[string]'
    $resolvedHoldTags = New-Object 'System.Collections.Generic.HashSet[string]'

    $addTagsFromLines = {
        param([System.Collections.Generic.IEnumerable[string]]$TargetLines)
        $foundCount = 0
        foreach ($tl in $TargetLines) {
            foreach ($tm in [regex]::Matches($tl, $holdTagRegex)) {
                [void]$allHoldTags.Add("[HOLD-$($tm.Groups[1].Value)]")
                $foundCount++
            }
        }
        return $foundCount
    }

    foreach ($blk in $allBlocks) {
        $inIssueHeading = $false
        $issueTitle = ''
        $issueLines = New-Object System.Collections.Generic.List[string]

        $freeLines = New-Object System.Collections.Generic.List[string]
        $freeHasHoldPolicy = $false

        $flushIssue = {
            if (-not $inIssueHeading) { return }
            $hasPolicy = $false
            foreach ($il in $issueLines) {
                if ($il -match $holdPolicyRegex) {
                    $hasPolicy = $true
                    break
                }
            }
            if ($hasPolicy) {
                $tagCount = & $addTagsFromLines $issueLines
                if ($tagCount -eq 0) {
                    $missingHoldTagSections.Add($issueTitle)
                }
            }
        }

        $flushFree = {
            if ($freeHasHoldPolicy) {
                $tagCount = & $addTagsFromLines $freeLines
                if ($tagCount -eq 0) {
                    $missingHoldTagSections.Add('(見出しなし保留指摘)')
                }
            }
            $freeLines.Clear()
            $freeHasHoldPolicy = $false
        }

        foreach ($l in $blk.Lines) {
            if ($l -match '^-\s*\*\*保留指摘(?:（申し送り）)?\*\*:\s*(.+)$') {
                foreach ($tm in [regex]::Matches($Matches[1], $holdTagRegex)) {
                    [void]$allHoldTags.Add("[HOLD-$($tm.Groups[1].Value)]")
                }
            }
            if ($l -match '^-\s*\*\*解消済み保留タグ\*\*:\s*(.+)$') {
                foreach ($tm in [regex]::Matches($Matches[1], $holdTagRegex)) {
                    [void]$resolvedHoldTags.Add("[HOLD-$($tm.Groups[1].Value)]")
                }
            }

            if ($l -match $issueHeadingRegex) {
                if ($inIssueHeading) {
                    & $flushIssue
                }
                else {
                    & $flushFree
                }
                foreach ($tm in [regex]::Matches($l, $holdTagRegex)) {
                    [void]$allHoldTags.Add("[HOLD-$($tm.Groups[1].Value)]")
                }
                $inIssueHeading = $true
                $issueTitle = $l.Trim()
                $issueLines = New-Object System.Collections.Generic.List[string]
                $issueLines.Add($l)
            }
            elseif ($l -match $sectionEndRegex) {
                if ($inIssueHeading) {
                    & $flushIssue
                    $inIssueHeading = $false
                }
                else {
                    & $flushFree
                }
            }
            elseif ($inIssueHeading) {
                $issueLines.Add($l)
            }
            else {
                if ($l -match $holdPolicyRegex) {
                    if ($freeHasHoldPolicy) {
                        & $flushFree
                    }
                    $freeLines.Add($l)
                    $freeHasHoldPolicy = $true
                }
                elseif ($l -match $metaBoundaryRegex) {
                    if ($freeHasHoldPolicy) {
                        & $flushFree
                    }
                    elseif ($l -match '^-\s*\*\*内容\*\*:') {
                        $freeLines.Clear()
                    }
                    $freeLines.Add($l)
                }
                else {
                    $freeLines.Add($l)
                }
            }
        }

        if ($inIssueHeading) {
            & $flushIssue
        }
        else {
            & $flushFree
        }
    }

    $activeHoldTags = @($allHoldTags | Where-Object { -not $resolvedHoldTags.Contains($_) } | Sort-Object)

    return [pscustomobject]@{
        CleanText              = $clean
        Blocks                 = $reviewBlocks
        RoleLatestLgtm         = $roleLatestLgtm
        AnonLatestLgtm         = $anonLatestLgtm
        LastOverallLgtm        = $lastOverallLgtm
        MissingHoldTagSections = $missingHoldTagSections
        ActiveHoldTags         = $activeHoldTags
    }
}

$root = (Resolve-Path -LiteralPath $TargetPath).Path
Write-Host "=== OpenSpec Phase Gate Verification: [$Gate] ===" -ForegroundColor Cyan

# --- Gate 0: Git ブランチ安全チェック -----------------------------------------
if (-not $SkipGitCheck) {
    $gitDir = Join-Path $root '.git'
    if (Test-Path -LiteralPath $gitDir) {
        $branchRes = Invoke-GitUtf8 -RepoRoot $root -GitArgs @('branch', '--show-current')
        if ($branchRes.ExitCode -ne 0) {
            Fail "git branch --show-current の実行に失敗しました（終了コード: $($branchRes.ExitCode)）: $($branchRes.Stderr.Trim())"
        }
        else {
            $branch = $branchRes.Stdout.Trim()
            $forbidden = @('main', 'master', 'develop', $BaseBranch) | Select-Object -Unique
            if (-not $branch) {
                Fail "Git ブランチを特定できません（Detached HEAD の可能性があります）"
            }
            elseif ($forbidden -contains $branch) {
                Fail "ベースブランチ '$branch' 上で直接作業しています。feature/<name> または fix/<name> ブランチへ切り替えてください"
            }
            elseif ($branch -notmatch '^(feature|fix|refactor|chore)/.+') {
                Warn "ブランチ名 '$branch' が標準規約（feature/*, fix/*, refactor/*, chore/*）に従っていません"
            }
            else {
                Pass "トピックブランチ確認: $branch"
            }
        }
    }
}

if ($Gate -eq 'pre-propose') {
    if ($script:Failures.Count -gt 0) {
        Write-Host "Gate [pre-propose] NG: $($script:Failures.Count) 件の違反があります。" -ForegroundColor Red
        exit 1
    }
    Write-Host "Gate [pre-propose] OK" -ForegroundColor Green
    exit 0
}

# --- ChangeName 必須確認 ------------------------------------------------------
if ([string]::IsNullOrWhiteSpace($ChangeName)) {
    throw "-Gate $Gate には -ChangeName <name> の指定が必須です。"
}

$changeDir = Join-Path $root "openspec/changes/$ChangeName"
if (-not (Test-Path -LiteralPath $changeDir -PathType Container)) {
    Fail "変更ディレクトリが存在しません: $changeDir"
    exit 1
}

# --- 適用規模レベル（L1/L2/L3）の解決 -----------------------------------------
$openspecYamlPath = Join-Path $changeDir '.openspec.yaml'
$openspecYaml = if (Test-Path -LiteralPath $openspecYamlPath) { Read-Utf8 $openspecYamlPath } else { '' }
$skipSpecs = $openspecYaml -match '(?m)^\s*skip_specs:\s*true\b'

$proposalPath = Join-Path $changeDir 'proposal.md'
$proposalText = if (Test-Path -LiteralPath $proposalPath) { Read-Utf8 $proposalPath } else { '' }

if (-not $Level) {
    if ($openspecYaml -match '(?m)^\s*(?:x-)?level:\s*[''"]?(L[123])[''"]?(?:\s|#|$)') {
        $Level = $Matches[1]
    }
    elseif ($proposalText -match '\b(L[123])\b') {
        $Level = $Matches[1]
    }
    else {
        $Level = 'L2'
    }
}
Write-Host "  Change: $ChangeName / Level: $Level / skip_specs: $skipSpecs" -ForegroundColor Gray

# --- 共通関数: reviews.md の検証 ----------------------------------------------
$script:ReviewsAnalysis = $null

function Test-ReviewsValid([string]$PhaseLabel) {
    $reviewsPath = Join-Path $changeDir 'reviews.md'
    if (-not (Test-Path -LiteralPath $reviewsPath -PathType Leaf)) {
        Fail "reviews.md が存在しません（$PhaseLabel レビューが未実施です）"
        return
    }
    $rev = Read-Utf8 $reviewsPath
    $analysis = ConvertFrom-ReviewsMarkdown $rev
    $script:ReviewsAnalysis = $analysis
    $cleanRev = $analysis.CleanText

    if ($cleanRev.Contains('✅/❌/⚠️')) {
        Fail "reviews.md に未判定のチェックリスト項目（'✅/❌/⚠️'）が残っています"
    }
    elseif ($cleanRev -match '(?m)(:\s*|-\s*)<(具体的な確認内容|ファイル名|テスト名|実行したコマンド|未記入|指摘内容|対応方針の理由)[^>]*>') {
        Fail "reviews.md に未記入のプレースホルダ（'<...>'）が残っています"
    }
    else {
        Pass "reviews.md の全レビュー設問・確認項目が記入済み"
    }

    if ($analysis.RoleLatestLgtm.Count -gt 0) {
        $ngRoles = New-Object System.Collections.Generic.List[string]
        foreach ($roleKey in $analysis.RoleLatestLgtm.Keys) {
            if ($analysis.RoleLatestLgtm[$roleKey] -ne 'true') {
                $ngRoles.Add("$roleKey ($($analysis.RoleLatestLgtm[$roleKey]))")
            }
        }
        if ($analysis.AnonLatestLgtm -and $analysis.AnonLatestLgtm -ne 'true') {
            $ngRoles.Add("未指定ロール ($($analysis.AnonLatestLgtm))")
        }
        if ($ngRoles.Count -gt 0) {
            Fail "reviews.md の最新判定が LGTM: true ではありません（未解消ロール: $($ngRoles -join ', ')。該当ロールの再レビューを実施してください）"
        }
        else {
            Pass "reviews.md ロール別最新レビュー判定: すべて LGTM = true ($($analysis.RoleLatestLgtm.Keys -join ', '))"
        }
    }
    elseif ([string]::IsNullOrEmpty($analysis.LastOverallLgtm)) {
        Fail "reviews.md に '- **LGTM**: true' の判定記録がありません"
    }
    elseif ($analysis.LastOverallLgtm -ne 'true') {
        Fail "reviews.md の最新判定が LGTM: true ではありません（現在: $($analysis.LastOverallLgtm)）"
    }
    else {
        Pass "reviews.md 最新レビュー判定: LGTM = true"
    }

    if ($analysis.MissingHoldTagSections.Count -gt 0) {
        Fail "保留とした指摘に [HOLD-01] 形式のタグが付与されていません（reviews.md の該当指摘に [HOLD-01] 等を追記してください: $($analysis.MissingHoldTagSections -join ', ')）"
    }
    else {
        Pass "保留指摘タグの付与確認"
    }
}

# --- Gate 1: Propose ゲート ---------------------------------------------------
if ($Gate -in @('propose', 'archive')) {
    if (-not (Test-Path -LiteralPath $proposalPath -PathType Leaf)) {
        Fail "proposal.md が存在しません"
    }
    else {
        Pass "proposal.md 存在確認"
    }

    $designPath = Join-Path $changeDir 'design.md'
    if ($Level -in @('L2', 'L3') -or -not $skipSpecs) {
        if (-not (Test-Path -LiteralPath $designPath -PathType Leaf)) {
            Fail "design.md が存在しません（Level $Level では必須）"
        }
        else {
            Pass "design.md 存在確認"
        }
    }

    $testPlanPath = Join-Path $changeDir 'test_plan.md'
    if ($Level -in @('L2', 'L3')) {
        if (-not (Test-Path -LiteralPath $testPlanPath -PathType Leaf)) {
            Fail "test_plan.md が存在しません（Level $Level ではテストケース・境界値定義が必須です）"
        }
        else {
            $tp = Read-Utf8 $testPlanPath
            if ($tp.Contains('<change-name>')) {
                Fail "test_plan.md に未記入のプレースホルダ '<change-name>' が残っています"
            }
            else {
                Pass "test_plan.md 存在・記入確認"
            }
        }
    }

    if (-not $skipSpecs) {
        $specsDir = Join-Path $changeDir 'specs'
        $specFiles = @(if (Test-Path -LiteralPath $specsDir) { Get-ChildItem -LiteralPath $specsDir -Recurse -Filter 'spec.md' -File })
        if ($specFiles.Count -eq 0) {
            Fail "specs/**/spec.md が存在しません（仕様変更がない場合は .openspec.yaml に 'skip_specs: true' を設定してください）"
        }
        else {
            Pass "デルタ仕様確認: $($specFiles.Count) ファイル"
        }
    }

    $tasksPath = Join-Path $changeDir 'tasks.md'
    if (-not (Test-Path -LiteralPath $tasksPath -PathType Leaf)) {
        Fail "tasks.md が存在しません"
    }
    else {
        $tasksText = Read-Utf8 $tasksPath
        if ($tasksText -notmatch '(?m)^\s*-\s*\[[ xX]\]\s+.+') {
            Fail "tasks.md にチェックボックス形式のタスク（- [ ] ...）が含まれていません"
        }
        else {
            Pass "tasks.md 存在・タスク定義確認"
        }
    }

    if ($Gate -eq 'propose') {
        Test-ReviewsValid 'Propose'
    }
}

# --- Gate 2: Apply ゲート -----------------------------------------------------
if ($Gate -in @('apply', 'archive')) {
    if ($Gate -eq 'apply') {
        Test-ReviewsValid 'Apply'
    }

    $testDirs = @('test', 'tests') | ForEach-Object { Join-Path $root $_ } | Where-Object { Test-Path -LiteralPath $_ }
    $skippedFound = New-Object System.Collections.Generic.List[string]
    foreach ($td in $testDirs) {
        $files = Get-ChildItem -LiteralPath $td -Recurse -File -Include '*.ts', '*.tsx', '*.js', '*.mjs', '*.cjs', '*.fs', '*.cs', '*.py', '*.ps1', '*.sh' -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notmatch '[\\/](node_modules|bin|obj|TestResults|\.git)[\\/]' }
        foreach ($f in $files) {
            $content = Read-Utf8 $f.FullName
            if ($content -match '\b(it|test|describe)\.skip\s*\(' -or
                $content -match '\b(xit|xdescribe|xtest)\s*\(' -or
                $content -match '\[(Fact|Theory)\s*\([^\]]*Skip\s*=' -or
                $content -match '(?m)^\s*It\s+["''].+["'']\s+-Skip\b') {
                $skippedFound.Add($f.FullName.Substring($root.Length).TrimStart('\', '/'))
            }
        }
    }
    if ($skippedFound.Count -gt 0) {
        Fail "Skip / Ignore 状態のテストが放置されています: $($skippedFound -join ', ')"
    }
    else {
        Pass "Skip / Ignore テスト放置なし"
    }
}

# --- Gate 3: Archive ゲート（Definition of Done） -----------------------------
if ($Gate -eq 'archive') {
    $tasksPath = Join-Path $changeDir 'tasks.md'
    if (Test-Path -LiteralPath $tasksPath -PathType Leaf) {
        $tasksText = Read-Utf8 $tasksPath
        $unchecked = [regex]::Matches($tasksText, '(?m)^\s*-\s*\[\s\]\s+.+').Count
        $checked = [regex]::Matches($tasksText, '(?m)^\s*-\s*\[[xX]\]\s+.+').Count
        if ($unchecked -gt 0) {
            Fail "tasks.md に未完了タスク（- [ ]）が $unchecked 件残っています"
        }
        elseif ($checked -eq 0) {
            Fail "tasks.md に完了済みタスク（- [x]）が 1 件もありません"
        }
        else {
            Pass "tasks.md 全 $checked タスク完了（未完了 0 件）"
        }
    }

    $handoverPath = Join-Path $changeDir 'handover.md'
    $cleanHandover = ''
    if (-not (Test-Path -LiteralPath $handoverPath -PathType Leaf)) {
        Fail "handover.md が存在しません（Archive 前に申し送り事項の作成が必須です）"
    }
    else {
        $handoverText = Read-Utf8 $handoverPath
        $cleanHandover = ConvertTo-CommentFreeMarkdown $handoverText
        if ($handoverText.Contains('<change-name>') -or $handoverText.Contains('<YYYY-MM-DD>')) {
            Fail "handover.md に未記入のプレースホルダ（<change-name> / <YYYY-MM-DD>）が残っています"
        }
        elseif ($cleanHandover -notmatch '(?m)^-\s*\*\*UAT承認\*\*:\s*承認済み(?:\b|[\s(（]|$)') {
            Fail "handover.md に '- **UAT承認**: 承認済み (<日付>)' が記録されていません（ユーザーによる UAT 実施後に handover.md へ記録してください）"
        }
        else {
            Pass "handover.md 作成・UAT 承認記録確認"
        }
    }

    # reviews.md 共通検証 + 末尾 apply-verify (se) ブロック検証
    Test-ReviewsValid 'Archive'
    if ($null -ne $script:ReviewsAnalysis) {
        $blocks = $script:ReviewsAnalysis.Blocks
        if ($blocks.Count -eq 0) {
            Fail "reviews.md にレビュー記録ブロックがありません（sdd-apply ステップ 2-6 の apply-verify を実施してください）"
        }
        else {
            $lastBlock = $blocks[$blocks.Count - 1]
            $hasSeRole = ($lastBlock.Roles -contains 'se')
            if ($lastBlock.Phase -ne 'apply-verify' -or -not $hasSeRole) {
                Fail "reviews.md の最新（末尾）レビューブロックが Apply 完了時 Verify（フェーズ: apply-verify / レビュアー: se / LGTM: true）ではありません（現在: phase=$($lastBlock.Phase), role=$($lastBlock.Roles -join '/')）。sdd-apply ステップ 2-6（se-reviewer による Verify）を実施してください"
            }
            elseif ($lastBlock.Lgtm -ne 'true') {
                Fail "reviews.md の Apply 完了時 Verify（apply-verify / se）が LGTM: true ではありません（sdd-apply ステップ 2-6 を再実施してください）"
            }
            else {
                Pass "Apply 完了時 Verify 末尾ブロック確認: apply-verify (se) / LGTM = true"
            }
        }

        # 保留指摘タグ [HOLD-01] 転記照合（コメント・コードブロック除外後の handover.md と照合）
        $activeHoldTags = $script:ReviewsAnalysis.ActiveHoldTags
        if ($activeHoldTags.Count -gt 0 -and (Test-Path -LiteralPath $handoverPath -PathType Leaf)) {
            $missingHoldTags = @($activeHoldTags | Where-Object { -not $cleanHandover.Contains($_) })
            if ($missingHoldTags.Count -gt 0) {
                Fail "reviews.md の有効な保留指摘タグが handover.md に転記されていません: $($missingHoldTags -join ', ')（handover.md の保留指摘欄へ転記してください）"
            }
            else {
                Pass "保留指摘タグ転記確認: $($activeHoldTags -join ', ')"
            }
        }
        elseif ($activeHoldTags.Count -eq 0) {
            Pass "保留指摘タグ転記確認: 有効タグ 0 件"
        }
    }

    # テスト結果 XML / TRX 検証（ラン単位集約・複数 TestResults 自動解決・鮮度比較）
    $evInfo = Resolve-EvidenceDirectories -ProjectRoot $root -Requested $EvidenceDir
    $rootNorm = [System.IO.Path]::GetFullPath($root).TrimEnd('\', '/')
    $mtpHint = Get-MtpRecoveryHint

    if ($evInfo.IsInvalid) {
        Fail $evInfo.ErrorMessage
    }
    elseif ($evInfo.Roots.Count -eq 0) {
        Fail "テストエビデンスディレクトリが見つかりません（test-results, test/TestResults, test/*/TestResults のいずれも不在です）。テストを実行して結果を出力してください。$mtpHint"
    }
    elseif ($evInfo.IsExplicit -and -not $evInfo.Roots[0].Exists) {
        Fail "テストエビデンスディレクトリが存在しません: $($evInfo.Roots[0].RelPath)（テストを実行して XML / TRX レポートを出力してください。$mtpHint）"
    }
    else {
        $activeRoots = @($evInfo.Roots | Where-Object { $_.Exists })
        Write-Host "  [INFO] 対象エビデンスルート ($($activeRoots.Count) 件): $(($activeRoots | ForEach-Object { $_.RelPath }) -join ', ')" -ForegroundColor Gray

        $rootSelections = New-Object System.Collections.Generic.List[object]
        foreach ($er in $activeRoots) {
            $sel = Select-LatestRunForRoot -EvRoot $er -RootNorm $rootNorm
            $rootSelections.Add($sel)
            if ($null -ne $sel.SelectedRun) {
                $tIso = Format-UnixSecondsIso $sel.SelectedRun.MaxMtime
                Write-Host "  [INFO] エビデンス選定 [$($er.RelPath)]: latestRunRoot=$($sel.SelectedRun.RunRoot) (trigger=$($sel.SelectedRun.TriggerFile), mtime=$tIso, 過去ラン除外=$($sel.SkippedPastRuns) 件, 非テストXML除外=$($sel.SkippedNonTestXml) 件)" -ForegroundColor Gray
            }
            else {
                Write-Host "  [INFO] エビデンス選定 [$($er.RelPath)]: 有効結果候補 0 件 (非テストXML除外=$($sel.SkippedNonTestXml) 件)" -ForegroundColor Gray
            }
        }

        $nonEmptySelections = @($rootSelections | Where-Object { $null -ne $_.SelectedRun })
        if ($nonEmptySelections.Count -eq 0) {
            $rootNames = ($activeRoots | ForEach-Object { $_.RelPath }) -join ', '
            Fail "有効なテスト結果（XML / TRX）が 0 件です: $rootNames（テストを実行して結果ファイルを出力してください。$mtpHint）"
        }
        else {
            $codeInfo = Get-CodeMaxMtime -ProjectRoot $root -RootNorm $rootNorm -EvRoots $activeRoots
            if ($codeInfo.EnumFailed) {
                Fail $codeInfo.ErrorMessage
            }
            else {
                $targetSelections = New-Object System.Collections.Generic.List[object]
                if ($activeRoots.Count -eq 1) {
                    $targetSelections.Add($nonEmptySelections[0])
                }
                else {
                    foreach ($sel in $rootSelections) {
                        if ($null -eq $sel.SelectedRun) {
                            Warn "テスト結果候補が 0 件のため検証対象から除外 [$($sel.EvRoot.RelPath)]"
                            continue
                        }
                        if ($codeInfo.CodeCount -eq 0 -or ($sel.SelectedRun.MaxMtime + 1) -ge $codeInfo.MaxCodeMtime) {
                            $targetSelections.Add($sel)
                        }
                        else {
                            $rIso = Format-UnixSecondsIso $sel.SelectedRun.MaxMtime
                            $cIso = Format-UnixSecondsIso $codeInfo.MaxCodeMtime
                            Warn "鮮度外のため検証対象から除外 [$($sel.EvRoot.RelPath)]: latestRunRoot=$($sel.SelectedRun.RunRoot) ($rIso < 最新コード $($codeInfo.NewestCodeRel) [$cIso])"
                        }
                    }
                }

                if ($targetSelections.Count -eq 0) {
                    $freshest = $nonEmptySelections | Sort-Object { $_.SelectedRun.MaxMtime } -Descending | Select-Object -First 1
                    $staleIso = Format-UnixSecondsIso $freshest.SelectedRun.MaxMtime
                    $codeIso = Format-UnixSecondsIso $codeInfo.MaxCodeMtime
                    Fail "すべてのエビデンスルートでテスト結果が最新のコード変更より古くなっています（最新ラン: $($freshest.EvRoot.RelPath)/$($freshest.SelectedRun.RunRoot) [$($freshest.SelectedRun.TriggerFile), $staleIso] < 最新コード: $($codeInfo.NewestCodeRel) [$codeIso]）。テストを再実行してください。$mtpHint"
                }
                else {
                    $verifiedCount = 0
                    $allRunHealthOk = $true

                    foreach ($sel in $targetSelections) {
                        $run = $sel.SelectedRun
                        foreach ($item in $run.Items) {
                            foreach ($fm in $item.FailMessages) {
                                Fail $fm
                                $allRunHealthOk = $false
                            }
                            if ($item.Status -eq 'VALID' -and -not $item.HasFailures) {
                                $verifiedCount++
                            }
                        }

                        if ($codeInfo.CodeCount -gt 0 -and ($run.MinMtime + 1) -lt $codeInfo.MaxCodeMtime) {
                            $staleIso = Format-UnixSecondsIso $run.MinMtime
                            $codeIso = Format-UnixSecondsIso $codeInfo.MaxCodeMtime
                            Fail "対象ラン内のテスト結果が最新のコード変更より古くなっています（ラン: $($sel.EvRoot.RelPath)/$($run.RunRoot), 最古ファイル: $($run.OldestFile) [$staleIso] < 最新コード: $($codeInfo.NewestCodeRel) [$codeIso]）。テストを再実行してください。$mtpHint"
                            $allRunHealthOk = $false
                        }
                    }

                    if ($allRunHealthOk -and $verifiedCount -gt 0) {
                        Pass "テスト結果 XML / TRX 検証確認: $verifiedCount 件（対象ルート $($targetSelections.Count) 箇所）"
                        if ($codeInfo.CodeCount -eq 0) {
                            Pass "テストエビデンス鮮度確認: 監視対象コードファイル 0 件（鮮度 PASS）"
                        }
                        else {
                            $newestCodeIso = Format-UnixSecondsIso $codeInfo.MaxCodeMtime
                            $oldestTargetMtime = ($targetSelections | ForEach-Object { $_.SelectedRun.MinMtime } | Measure-Object -Minimum).Minimum
                            $oldestTargetIso = Format-UnixSecondsIso ([long]$oldestTargetMtime)
                            Pass "テストエビデンス鮮度確認: 対象ラン最古結果 ($oldestTargetIso) >= 最新コード ($newestCodeIso)"
                        }
                    }
                }
            }
        }
    }

    # 未コミット変更ゼロ検査（-SkipGitCheck なし かつ .git 存在時）
    $gitDirArchive = Join-Path $root '.git'
    if (-not $SkipGitCheck -and -not $evInfo.IsInvalid -and (Test-Path -LiteralPath $gitDirArchive)) {
        $statusArgs = New-Object System.Collections.Generic.List[string]
        foreach ($arg in @('status', '--porcelain', '--', '.', ':(exclude)openspec', ':(exclude)*.md', ':(exclude)*.MD', ':(exclude).gitignore', ':(exclude)**/TestResults')) {
            $statusArgs.Add($arg)
        }
        foreach ($er in $evInfo.Roots) {
            if ($er.ExcludeRel) {
                $statusArgs.Add(":(exclude)$($er.ExcludeRel)")
            }
        }
        $stRes = Invoke-GitUtf8 -RepoRoot $root -GitArgs ($statusArgs.ToArray())
        if ($stRes.ExitCode -ne 0) {
            Fail "git status の実行に失敗しました（終了コード: $($stRes.ExitCode)）: $($stRes.Stderr.Trim())。git リポジトリの状態を確認してください"
        }
        else {
            $dirtyEntries = New-Object System.Collections.Generic.List[string]
            foreach ($line in ($stRes.Stdout.Replace("`r`n", "`n") -split "`n")) {
                if ([string]::IsNullOrWhiteSpace($line)) { continue }
                $pathPart = if ($line.Length -gt 3) { $line.Substring(3).Trim() } else { $line.Trim() }
                if ($pathPart -match '(?i)\.md$') { continue }
                if ($pathPart -match '(?i)(?:^|/)TestResults(?:/|$)') { continue }
                if (Test-PathExcludedByEvidenceRoots -RelPath $pathPart -EvRoots $evInfo.Roots) { continue }
                $dirtyEntries.Add($pathPart)
            }
            if ($dirtyEntries.Count -gt 0) {
                Fail "監視対象コード・テストに未コミットまたは未追跡の変更が残っています: $($dirtyEntries -join ', ')。変更をステージ・コミット（git add && git commit）してから Gate 3 を再実行してください"
            }
            else {
                Pass "Git ワーキングツリー確認: 監視対象コード・テストの未コミット変更なし"
            }
        }
    }
}

# --- 結果サマリ ---------------------------------------------------------------
if ($script:Failures.Count -gt 0) {
    Write-Host "=== Gate [$Gate] FAILED ($($script:Failures.Count) 件の未達項目) ===" -ForegroundColor Red
    exit 1
}

Write-Host "=== Gate [$Gate] PASSED ===" -ForegroundColor Green
exit 0
