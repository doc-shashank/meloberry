[CmdletBinding()]
param(
    [switch]$SkipTests,
    [switch]$Json,

    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$RemainingArgs
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Exit-WithError {
    param(
        [string]$Message,
        [string]$Usage
    )
    if ($Json) {
        $errPayload = [ordered]@{
            ok    = $false
            error = $Message
        }
        Write-Output ($errPayload | ConvertTo-Json -Depth 3)
    } else {
        Write-Host "[error] $Message" -ForegroundColor Red
        if (-not [string]::IsNullOrWhiteSpace($Usage)) {
            Write-Host $Usage -ForegroundColor Cyan
        }
    }
    exit 1
}

if ($RemainingArgs) {
    foreach ($arg in $RemainingArgs) {
        if ($arg -eq '--json' -or $arg -ieq '-json') {
            $Json = $true
        }
    }
    foreach ($arg in $RemainingArgs) {
        if ($arg -eq '--skip-tests' -or $arg -ieq '-skip-tests') {
            $SkipTests = $true
        } elseif ($arg -eq '--json' -or $arg -ieq '-json') {
            $Json = $true
        } else {
            Exit-WithError -Message "Unknown argument: '$arg'" -Usage "Usage: sync-submodule [--skip-tests] [--json]"
        }
    }
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$submoduleDir = Join-Path $repoRoot 'modules\melomg'

if (-not (Test-Path $submoduleDir)) {
    Exit-WithError -Message "Submodule directory not found: $submoduleDir"
}

if (-not (Test-Path (Join-Path $submoduleDir '.git'))) {
    Exit-WithError -Message "Submodule is not initialized: $submoduleDir (run 'git submodule update --init --recursive')"
}

function Invoke-Git {
    param(
        [string[]]$Arguments,
        [switch]$AllowFailure
    )
    $prevEap = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $out = & git @Arguments 2>&1
        $rc = $LASTEXITCODE
    } catch {
        if ($AllowFailure) {
            return $null
        }
        Exit-WithError -Message "Failed to execute git $($Arguments -join ' '): $($_.Exception.Message)"
    } finally {
        $ErrorActionPreference = $prevEap
    }
    if ($rc -ne 0) {
        if ($AllowFailure) {
            return $null
        }
        $msg = ($out | Out-String).Trim()
        Exit-WithError -Message "git $($Arguments -join ' ') failed (exit $rc): $msg"
    }
    return $out
}

$branch = (Invoke-Git -Arguments @('-C', $submoduleDir, 'rev-parse', '--abbrev-ref', 'HEAD') | Out-String).Trim()
$headFull = (Invoke-Git -Arguments @('-C', $submoduleDir, 'rev-parse', 'HEAD') | Out-String).Trim()
$headShort = (Invoke-Git -Arguments @('-C', $submoduleDir, 'rev-parse', '--short', 'HEAD') | Out-String).Trim()
$dirtyLines = @(Invoke-Git -Arguments @('-C', $submoduleDir, 'status', '--short') | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
$isClean = ($dirtyLines.Count -eq 0)

$upstreamRefName = $null
$unpushedCommits = $null
$behindCommits = $null
if ($branch -ne 'HEAD') {
    $upstreamRef = Invoke-Git -Arguments @('-C', $submoduleDir, 'rev-parse', '--abbrev-ref', '--symbolic-full-name', '@{u}') -AllowFailure
    $upstreamTrimmed = if ($null -ne $upstreamRef) { ($upstreamRef | Out-String).Trim() } else { '' }
    if (-not [string]::IsNullOrWhiteSpace($upstreamTrimmed)) {
        $upstreamRefName = $upstreamTrimmed
        $aheadRaw = (Invoke-Git -Arguments @('-C', $submoduleDir, 'rev-list', '--count', '@{u}..HEAD') -AllowFailure | Out-String).Trim()
        $parsedAhead = 0
        if ([int]::TryParse($aheadRaw, [ref]$parsedAhead)) {
            $unpushedCommits = $parsedAhead
        }
        $behindRaw = (Invoke-Git -Arguments @('-C', $submoduleDir, 'rev-list', '--count', 'HEAD..@{u}') -AllowFailure | Out-String).Trim()
        $parsedBehind = 0
        if ([int]::TryParse($behindRaw, [ref]$parsedBehind)) {
            $behindCommits = $parsedBehind
        }
    }
}
$hasUnpushed = ($null -ne $unpushedCommits -and $unpushedCommits -gt 0)
$isBehind = ($null -ne $behindCommits -and $behindCommits -gt 0)

$lsTreeLine = (Invoke-Git -Arguments @('-C', $repoRoot, 'ls-tree', 'HEAD', 'modules/melomg') | Out-String).Trim()
$pinnedFull = if ($lsTreeLine -match '\bcommit\s+([0-9a-f]{40})\b') { $Matches[1] } else { '' }
$pinnedShort = '(unknown)'
if (-not [string]::IsNullOrWhiteSpace($pinnedFull)) {
    $pinnedShortRaw = Invoke-Git -Arguments @('-C', $repoRoot, 'rev-parse', '--short', $pinnedFull) -AllowFailure
    $pinnedShortCandidate = if ($null -ne $pinnedShortRaw) { ($pinnedShortRaw | Out-String).Trim() } else { '' }
    if (-not [string]::IsNullOrWhiteSpace($pinnedShortCandidate)) {
        $pinnedShort = $pinnedShortCandidate
    } else {
        $pinnedShort = $pinnedFull.Substring(0, [Math]::Min($headShort.Length, $pinnedFull.Length))
    }
}
$gitlinkInSync = (-not [string]::IsNullOrWhiteSpace($pinnedFull)) -and ($pinnedFull -eq $headFull)
$gitlinkAheadOrDirty = (-not $isClean) -or (-not $gitlinkInSync)
$gitlinkRaw = if ($gitlinkInSync -and $isClean) {
    "in-sync ($pinnedShort)"
} elseif ([string]::IsNullOrWhiteSpace($pinnedFull)) {
    "parent has no gitlink entry for modules/melomg, submodule HEAD at $headShort"
} elseif ($pinnedFull -ne $headFull) {
    "parent pinned at $pinnedShort, submodule HEAD at $headShort"
} else {
    "parent pinned at $pinnedShort (submodule has uncommitted edits)"
}

# Check melomg version sync via test-version.ps1
$testVerPath = Join-Path $PSScriptRoot 'test-version.ps1'
$psHostExe = if ($PSVersionTable.PSEdition -eq 'Core') { 'pwsh' } else { 'powershell' }
$verJsonRaw = & $psHostExe -NoProfile -ExecutionPolicy Bypass -File $testVerPath --json
$verJsonText = ($verJsonRaw | Out-String).Trim()
if ([string]::IsNullOrWhiteSpace($verJsonText)) {
    Exit-WithError -Message "test-version.ps1 --json returned empty output."
}
try {
    $verData = $verJsonText | ConvertFrom-Json
} catch {
    Exit-WithError -Message "Failed to parse output from test-version.ps1 --json: $($_.Exception.Message)"
}
if ($null -eq $verData -or $null -eq $verData.versions -or [string]::IsNullOrWhiteSpace([string]$verData.versions.melomg)) {
    Exit-WithError -Message "Unexpected JSON structure returned by test-version.ps1 --json."
}
$melomgVersion = $verData.versions.melomg
$melomgDrifts = @($verData.drifts | Where-Object { $_.component -eq 'melomg' })
$versionOk = ($melomgDrifts.Count -eq 0)

$testsPassed = $null
$testOutput = $null
if (-not $SkipTests) {
    $melomgSln = Join-Path $submoduleDir 'Melomg.sln'
    $prevEap = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $testOutput = & dotnet test $melomgSln --nologo --verbosity minimal 2>&1
        $testsPassed = ($LASTEXITCODE -eq 0)
    } catch {
        Exit-WithError -Message "Failed to execute dotnet test: $($_.Exception.Message)"
    } finally {
        $ErrorActionPreference = $prevEap
    }
}

$overallOk = $isClean -and (-not $gitlinkAheadOrDirty) -and (-not $hasUnpushed) -and (-not $isBehind) -and $versionOk -and ($null -eq $testsPassed -or $testsPassed)

if ($Json) {
    $failureLines = if ($testsPassed -eq $false -and $null -ne $testOutput) {
        @($testOutput | ForEach-Object { [string]$_ })
    } else {
        $null
    }
    $payload = [ordered]@{
        ok                  = $overallOk
        submodule           = 'modules/melomg'
        branch              = $branch
        head                = $headShort
        upstream            = $upstreamRefName
        version             = $melomgVersion
        versionSynced       = $versionOk
        versionDrifts       = $melomgDrifts
        workingTreeClean    = $isClean
        dirtyFiles          = $dirtyLines
        unpushedCommits     = $unpushedCommits
        behindCommits       = $behindCommits
        gitlinkStatus       = $gitlinkRaw
        testsPassed         = $testsPassed
        testFailureOutput   = $failureLines
    }
    Write-Output ($payload | ConvertTo-Json -Depth 5)
    if (-not $overallOk) { exit 1 }
    exit 0
}

Write-Host "MELOMG Submodule Sync Report (modules/melomg)" -ForegroundColor Cyan
Write-Host ("  Branch  : {0} @ {1}" -f $branch, $headShort)
Write-Host ("  Version : {0} ({1})" -f $melomgVersion, $(if ($versionOk) { 'synced' } else { 'DRIFT DETECTED' }))
Write-Host ("  Tree    : {0}" -f $(if ($isClean) { 'clean' } else { "$($dirtyLines.Count) modified/untracked file(s)" }))
if ($branch -eq 'HEAD') {
    Write-Host "  Upstream: detached HEAD"
} elseif ($null -eq $upstreamRefName) {
    Write-Host "  Upstream: no upstream tracking branch"
} elseif ($unpushedCommits -eq 0 -and $behindCommits -eq 0) {
    Write-Host "  Upstream: up-to-date"
} else {
    $upParts = New-Object System.Collections.Generic.List[string]
    if ($hasUnpushed) { $upParts.Add("$unpushedCommits unpushed commit(s)") }
    if ($isBehind) { $upParts.Add("$behindCommits commit(s) behind upstream") }
    Write-Host ("  Upstream: {0}" -f ($upParts -join ', '))
}
Write-Host ("  Gitlink : {0}" -f $gitlinkRaw)
if ($null -ne $testsPassed) {
    Write-Host ("  Tests   : {0}" -f $(if ($testsPassed) { 'PASSED' } else { 'FAILED' }))
} else {
    Write-Host "  Tests   : skipped (-SkipTests)"
}

if (-not $versionOk) {
    Write-Host ""
    Write-Host "MELOMG version drift detected:" -ForegroundColor Yellow
    foreach ($d in $melomgDrifts) {
        Write-Host ("  - {0}: expected {1}, found {2}" -f $d.file, $d.expected, $d.actual) -ForegroundColor Yellow
    }
    $plainVer = $melomgVersion.TrimStart('v')
    Write-Host "  Run: change-version melomg $plainVer --force" -ForegroundColor Cyan
}

if ($testsPassed -eq $false -and $null -ne $testOutput) {
    Write-Host ""
    Write-Host "Test failure output:" -ForegroundColor Red
    foreach ($line in $testOutput) {
        Write-Host "  $line" -ForegroundColor Red
    }
}

$pushCmd = if ($branch -eq 'HEAD') {
    "git -C modules/melomg push origin HEAD:<branch>"
} elseif ($null -eq $upstreamRefName) {
    "git -C modules/melomg push -u origin $branch"
} else {
    "git -C modules/melomg push"
}

if (-not $isClean) {
    Write-Host ""
    Write-Host "Uncommitted files inside modules/melomg:" -ForegroundColor Yellow
    foreach ($line in $dirtyLines) {
        Write-Host "  $line" -ForegroundColor Yellow
    }
    Write-Host ""
    Write-Host "Next steps to sync cleanly:" -ForegroundColor Cyan
    $stepNum = 1
    if ($branch -eq 'HEAD') {
        Write-Host "  $stepNum. git -C modules/melomg checkout master  # or: git -C modules/melomg checkout -b <branch>"
        $stepNum++
    }
    Write-Host "  $stepNum. git -C modules/melomg add -A"
    Write-Host "     git -C modules/melomg commit -m `"Release melomg $melomgVersion`""
    $stepNum++
    if ($branch -eq 'HEAD') {
        Write-Host "  $stepNum. git -C modules/melomg push"
    } else {
        Write-Host "  $stepNum. $pushCmd"
    }
    $stepNum++
    Write-Host "  $stepNum. git add modules/melomg"
    Write-Host "     git commit -m `"Bump modules/melomg to $melomgVersion`""
} elseif ($hasUnpushed -or $isBehind -or (-not $gitlinkInSync)) {
    Write-Host ""
    Write-Host "Next steps to sync:" -ForegroundColor Cyan
    $stepNum = 1
    if ($isBehind) {
        Write-Host "  $stepNum. git -C modules/melomg pull --ff-only"
        $stepNum++
    }
    if ($hasUnpushed) {
        Write-Host "  $stepNum. $pushCmd"
        $stepNum++
    }
    if (-not $gitlinkInSync) {
        Write-Host "  $stepNum. git add modules/melomg"
        $stepNum++
        Write-Host "  $stepNum. git commit -m `"Bump modules/melomg to $melomgVersion`""
    }
}

if ($overallOk) {
    Write-Host ""
    Write-Host "[ok] Submodule is clean and synchronized." -ForegroundColor Green
    exit 0
} else {
    Write-Host ""
    Write-Host "[warn] Submodule is not fully synchronized." -ForegroundColor Yellow
    exit 1
}
