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
    <TargetPath>/test-results → <TargetPath>/test/TestResults の順で自動解決（不在時は test-results）。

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

function Resolve-EvidenceDirectory([string]$ProjectRoot, [string]$Requested) {
    $placeholder = '{{' + 'EVIDENCE_DIR}}'
    $trimmed = if ($null -eq $Requested) { '' } else { $Requested.Trim() }
    if ([string]::IsNullOrWhiteSpace($trimmed) -or $trimmed -eq $placeholder) {
        foreach ($candidate in @('test-results', 'test/TestResults')) {
            $full = Join-Path $ProjectRoot $candidate
            if (Test-Path -LiteralPath $full -PathType Container) {
                $fullNorm = [System.IO.Path]::GetFullPath($full)
                return [pscustomobject]@{
                    IsInvalid     = $false
                    ErrorMessage  = ''
                    RelPath       = $candidate
                    FullPath      = $fullNorm
                    IsInside      = $true
                    ExcludeRel    = $candidate
                    ExcludePrefix = "$candidate/"
                }
            }
        }
        $defaultFull = [System.IO.Path]::GetFullPath((Join-Path $ProjectRoot 'test-results'))
        return [pscustomobject]@{
            IsInvalid     = $false
            ErrorMessage  = ''
            RelPath       = 'test-results'
            FullPath      = $defaultFull
            IsInside      = $true
            ExcludeRel    = 'test-results'
            ExcludePrefix = 'test-results/'
        }
    }

    if ($trimmed -match '(^|[\\/])\.\.([\\/]|$)') {
        return [pscustomobject]@{
            IsInvalid     = $true
            ErrorMessage  = "不正な -EvidenceDir 指定です（'..' を含むパス参照は許可されていません）: $trimmed"
            RelPath       = $trimmed
            FullPath      = ''
            IsInside      = $false
            ExcludeRel    = ''
            ExcludePrefix = ''
        }
    }

    $rootFull = [System.IO.Path]::GetFullPath($ProjectRoot).TrimEnd('\', '/')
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
            IsInvalid     = $false
            ErrorMessage  = ''
            RelPath       = $rel
            FullPath      = $candidatePath
            IsInside      = $true
            ExcludeRel    = $rel
            ExcludePrefix = if ($rel) { "$rel/" } else { '' }
        }
    }
    if ($candidatePath -eq $rootFull) {
        return [pscustomobject]@{
            IsInvalid     = $false
            ErrorMessage  = ''
            RelPath       = '.'
            FullPath      = $candidatePath
            IsInside      = $true
            ExcludeRel    = ''
            ExcludePrefix = ''
        }
    }
    return [pscustomobject]@{
        IsInvalid     = $true
        ErrorMessage  = "不正な -EvidenceDir 指定です（プロジェクトルート外への参照は許可されていません）: $trimmed"
        RelPath       = $trimmed.Replace('\', '/').TrimEnd('/')
        FullPath      = $candidatePath
        IsInside      = $false
        ExcludeRel    = ''
        ExcludePrefix = ''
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
        $branch = if ($branchRes.ExitCode -eq 0) { $branchRes.Stdout.Trim() } else { '' }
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
    if ($openspecYaml -match '(?m)^\s*level:\s*(L[123])\b') {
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

    # テスト結果 XML 検証（DOM 一本化）& 鮮度比較
    $evInfo = Resolve-EvidenceDirectory -ProjectRoot $root -Requested $EvidenceDir
    $validXmls = New-Object System.Collections.Generic.List[object]

    if ($evInfo.IsInvalid) {
        Fail $evInfo.ErrorMessage
    }
    elseif (-not (Test-Path -LiteralPath $evInfo.FullPath -PathType Container)) {
        Fail "テストエビデンスディレクトリが存在しません: $($evInfo.RelPath)（テストを実行して XML レポートを出力してください。例: pwsh -NoProfile -Command 'Invoke-Pester ...' / npm test / pytest --junitxml=...）"
    }
    else {
        $xmlFiles = @(Get-ChildItem -LiteralPath $evInfo.FullPath -Recurse -Filter '*.xml' -File -ErrorAction SilentlyContinue)
        $hasEmptyOrBrokenXml = $false
        $rootNorm = [System.IO.Path]::GetFullPath($root).TrimEnd('\', '/')

        foreach ($xf in $xmlFiles) {
            $relXml = if ($xf.FullName.StartsWith($rootNorm + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)) {
                $xf.FullName.Substring($rootNorm.Length + 1).Replace('\', '/')
            }
            else {
                $xf.Name
            }

            if ($xf.Length -eq 0) {
                Fail "テスト結果 XML が空（0 バイト）です: $relXml（空ファイルを削除し、テストを再実行してください: pwsh -NoProfile -Command 'Invoke-Pester ...'）"
                $hasEmptyOrBrokenXml = $true
                continue
            }

            $xmlDoc = [System.Xml.XmlDocument]::new()
            $xmlDoc.XmlResolver = $null
            $readerSettings = [System.Xml.XmlReaderSettings]::new()
            $readerSettings.DtdProcessing = [System.Xml.DtdProcessing]::Ignore
            $readerSettings.XmlResolver = $null
            try {
                $xmlReader = [System.Xml.XmlReader]::Create($xf.FullName, $readerSettings)
                try {
                    $xmlDoc.Load($xmlReader)
                }
                finally {
                    $xmlReader.Dispose()
                }
            }
            catch {
                Fail "テスト結果 XML の構文が破損しています: $relXml（$($_.Exception.Message)）。破損ファイルを削除してテストを再実行してください"
                $hasEmptyOrBrokenXml = $true
                continue
            }

            $testElements = @($xmlDoc.SelectNodes('//*') | Where-Object {
                $_.NodeType -eq [System.Xml.XmlNodeType]::Element -and
                $_.LocalName -in @('testsuite', 'testsuites', 'test-run', 'test-results')
            })
            if ($testElements.Count -eq 0) {
                continue
            }

            [long]$totalTests = 0
            $failDetails = New-Object System.Collections.Generic.List[string]
            foreach ($el in $testElements) {
                foreach ($cntAttr in @('tests', 'total')) {
                    if ($el.HasAttribute($cntAttr)) {
                        [long]$cntVal = 0
                        if ([long]::TryParse($el.GetAttribute($cntAttr), [ref]$cntVal)) {
                            $totalTests += $cntVal
                        }
                    }
                }
                foreach ($failAttr in @('failures', 'errors', 'failed')) {
                    if ($el.HasAttribute($failAttr)) {
                        [long]$failVal = 0
                        if ([long]::TryParse($el.GetAttribute($failAttr), [ref]$failVal) -and $failVal -gt 0) {
                            $failDetails.Add("$failAttr=$failVal")
                        }
                    }
                }
            }

            if ($totalTests -le 0) {
                Fail "テスト結果 XML の実行テスト総数が 0 件です: $relXml（有効なテストを実行して XML を再出力してください: pwsh -NoProfile -Command 'Invoke-Pester ...'）"
                $hasEmptyOrBrokenXml = $true
                continue
            }

            if ($failDetails.Count -gt 0) {
                Fail "テスト結果 XML に失敗/エラーが記録されています: $relXml ($($failDetails -join ', '))。問題を修正し、テストを再実行してください（例: pwsh -NoProfile -Command 'Invoke-Pester ...'）"
            }

            $validXmls.Add([pscustomobject]@{
                RelPath = $relXml
                Mtime   = (ConvertTo-UnixSecond $xf.LastWriteTimeUtc)
            })
        }

        if ($validXmls.Count -eq 0) {
            if (-not $hasEmptyOrBrokenXml) {
                Fail "有効なテスト結果 XML が 0 件です: $($evInfo.RelPath)（テストを実行して結果 XML を出力してください。例: pwsh -NoProfile -Command 'Invoke-Pester ...'）"
            }
        }
        else {
            Pass "テスト結果 XML 検証確認: $($validXmls.Count) 件"

            $oldestXml = $validXmls | Sort-Object Mtime | Select-Object -First 1
            $gitDir = Join-Path $root '.git'
            $isGitRepo = Test-Path -LiteralPath $gitDir
            $enumFailed = $false
            $candidateRelPaths = New-Object System.Collections.Generic.List[string]

            if ($isGitRepo) {
                $lsRes = Invoke-GitUtf8 -RepoRoot $root -GitArgs @('ls-files', '-z', '--cached', '--others', '--exclude-standard')
                if ($lsRes.ExitCode -ne 0) {
                    Fail "git ls-files の実行に失敗しました（終了コード: $($lsRes.ExitCode)）: $($lsRes.Stderr.Trim())。git status 等でリポジトリ状態を確認してください"
                    $enumFailed = $true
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
                $allFiles = Get-ChildItem -LiteralPath $root -Recurse -File -ErrorAction SilentlyContinue
                foreach ($f in $allFiles) {
                    $candidateRelPaths.Add($f.FullName.Substring($rootNorm.Length + 1).Replace('\', '/'))
                }
            }

            if (-not $enumFailed) {
                $nonGitExcludePattern = '(?i)(?:^openspec(?:/|$)|(?:^|/)(?:\.git|node_modules|bin|obj|__pycache__|\.pytest_cache|\.venv|dist|coverage|TestResults)(?:/|$))'
                $codeCount = 0
                [long]$maxCodeMtime = 0
                $newestCodeRel = ''

                foreach ($rel in $candidateRelPaths) {
                    if ($rel -match '(?i)^openspec(?:/|$)' -or $rel -match '(?i)\.md$' -or $rel -eq '.gitignore') { continue }
                    if (-not $isGitRepo -and ($rel -match $nonGitExcludePattern)) { continue }
                    if ($evInfo.ExcludePrefix -and ($rel.StartsWith($evInfo.ExcludePrefix, [System.StringComparison]::OrdinalIgnoreCase) -or $rel.Equals($evInfo.ExcludeRel, [System.StringComparison]::OrdinalIgnoreCase))) { continue }

                    $full = Join-Path $root $rel
                    if (Test-Path -LiteralPath $full -PathType Leaf) {
                        $codeCount++
                        $mt = ConvertTo-UnixSecond ([System.IO.FileInfo]::new($full).LastWriteTimeUtc)
                        if ($mt -gt $maxCodeMtime) {
                            $maxCodeMtime = $mt
                            $newestCodeRel = $rel
                        }
                    }
                }

                if ($codeCount -eq 0) {
                    Pass "テストエビデンス鮮度確認: 監視対象コードファイル 0 件（鮮度 PASS）"
                }
                else {
                    $oldestIso = Format-UnixSecondsIso $oldestXml.Mtime
                    $newestIso = Format-UnixSecondsIso $maxCodeMtime
                    if (($oldestXml.Mtime + 1) -lt $maxCodeMtime) {
                        Fail "テスト結果 XML が最新のコード変更より古くなっています（最古 XML: $($oldestXml.RelPath) [$oldestIso] < 最新コード: $newestCodeRel [$newestIso]）。古い XML を削除してテストを再実行してください（例: Remove-Item '$($evInfo.RelPath)/*.xml' -Force && pwsh -NoProfile -Command 'Invoke-Pester ...'）"
                    }
                    else {
                        Pass "テストエビデンス鮮度確認: 最古 XML ($oldestIso) >= 最新コード ($newestIso)"
                    }
                }
            }
        }
    }

    # 未コミット変更ゼロ検査（-SkipGitCheck なし かつ .git 存在時）
    $gitDirArchive = Join-Path $root '.git'
    if (-not $SkipGitCheck -and -not $evInfo.IsInvalid -and (Test-Path -LiteralPath $gitDirArchive)) {
        $statusArgs = @('status', '--porcelain', '--', '.', ':(exclude)openspec', ':(exclude)*.md', ':(exclude)*.MD', ':(exclude).gitignore')
        if ($evInfo.ExcludeRel) {
            $statusArgs += ":(exclude)$($evInfo.ExcludeRel)"
        }
        $stRes = Invoke-GitUtf8 -RepoRoot $root -GitArgs $statusArgs
        if ($stRes.ExitCode -ne 0) {
            Fail "git status の実行に失敗しました（終了コード: $($stRes.ExitCode)）: $($stRes.Stderr.Trim())。git リポジトリの状態を確認してください"
        }
        else {
            $dirtyEntries = New-Object System.Collections.Generic.List[string]
            foreach ($line in ($stRes.Stdout.Replace("`r`n", "`n") -split "`n")) {
                if ([string]::IsNullOrWhiteSpace($line)) { continue }
                $pathPart = if ($line.Length -gt 3) { $line.Substring(3).Trim() } else { $line.Trim() }
                if ($pathPart -match '(?i)\.md$') { continue }
                if ($evInfo.ExcludeRel -and ($pathPart.StartsWith($evInfo.ExcludePrefix, [System.StringComparison]::OrdinalIgnoreCase) -or $pathPart -eq $evInfo.ExcludeRel)) { continue }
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
