[CmdletBinding()]
param(
    [switch]$Json,

    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$RemainingArgs
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($RemainingArgs) {
    foreach ($arg in $RemainingArgs) {
        if ($arg -eq '--json' -or $arg -ieq '-json') {
            $Json = $true
        } else {
            Write-Host "[error] Unknown argument: '$arg'" -ForegroundColor Red
            Write-Host "Usage: test-version [--json]" -ForegroundColor Cyan
            exit 1
        }
    }
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

function Read-XmlTagValue {
    param([string]$Path, [string]$TagName)
    $raw = Get-Content -Path $Path -Raw
    $match = [regex]::Match($raw, "<$TagName>([^<]+)</$TagName>")
    if (-not $match.Success) {
        throw "Could not find <$TagName> in '$Path'."
    }
    return $match.Groups[1].Value.Trim()
}

function Read-RegexGroup {
    param([string]$Path, [string]$Pattern)
    if (-not (Test-Path $Path)) { return $null }
    $raw = Get-Content -Path $Path -Raw
    $match = [regex]::Match($raw, $Pattern)
    if (-not $match.Success) { return $null }
    return $match.Groups[1].Value.Trim()
}

$versions = [ordered]@{
    meloberry = Read-XmlTagValue -Path (Join-Path $repoRoot 'src\Directory.Build.props') -TagName 'Version'
    melomg    = Read-XmlTagValue -Path (Join-Path $repoRoot 'modules\melomg\Directory.Build.props') -TagName 'VersionPrefix'
}

$drifts = New-Object System.Collections.Generic.List[object]

function Check-Sync {
    param(
        [string]$Component,
        [string]$FileRelPath,
        [string]$Expected,
        [string]$Actual
    )
    if ($Actual -ne $Expected) {
        $drifts.Add([ordered]@{
            component = $Component
            file      = $FileRelPath
            expected  = "v$Expected"
            actual    = if ([string]::IsNullOrWhiteSpace($Actual)) { '(missing)' } else { "v$Actual" }
        })
    }
}

function Check-ValueSync {
    param(
        [string]$Component,
        [string]$FileRelPath,
        [string]$Expected,
        [string]$Actual
    )
    if ($Actual -ne $Expected) {
        $drifts.Add([ordered]@{
            component = $Component
            file      = $FileRelPath
            expected  = $Expected
            actual    = if ([string]::IsNullOrWhiteSpace($Actual)) { '(missing)' } else { $Actual }
        })
    }
}

function Read-IssDefines {
    param([string]$Text)
    $map = @{}
    foreach ($m in [regex]::Matches($Text, '(?m)^\s*#define\s+([A-Za-z0-9_]+)\s+"([^"]*)"')) {
        $map[$m.Groups[1].Value] = $m.Groups[2].Value
    }
    return $map
}

$meloberryIss = Join-Path $repoRoot 'scripts\meloberry.iss'
Check-Sync -Component 'meloberry' -FileRelPath 'scripts/meloberry.iss (#define AppVersion)' -Expected $versions.meloberry -Actual (Read-RegexGroup -Path $meloberryIss -Pattern '#define AppVersion "([^"]+)"')

$indexHtml = Join-Path $repoRoot 'src\apps\Meloberry.Gui\WebAssets\index.html'
Check-Sync -Component 'meloberry' -FileRelPath 'src/apps/Meloberry.Gui/WebAssets/index.html (#host-version)' -Expected $versions.meloberry -Actual (Read-RegexGroup -Path $indexHtml -Pattern 'id="host-version"[^>]*>v(\d+\.\d+\.\d+)<')

$mainJs = Join-Path $repoRoot 'src\apps\Meloberry.Gui\WebAssets\js\main.js'
Check-Sync -Component 'meloberry' -FileRelPath 'src/apps/Meloberry.Gui/WebAssets/js/main.js (fallback)' -Expected $versions.meloberry -Actual (Read-RegexGroup -Path $mainJs -Pattern '"v(\d+\.\d+\.\d+)"')

$melomgIss = Join-Path $repoRoot 'modules\melomg\scripts\melomg.iss'
if (Test-Path $melomgIss) {
    Check-Sync -Component 'melomg' -FileRelPath 'modules/melomg/scripts/melomg.iss (#define AppVersion)' -Expected $versions.melomg -Actual (Read-RegexGroup -Path $melomgIss -Pattern '#define AppVersion "([^"]+)"')

    $prereqManifest = Join-Path $repoRoot 'scripts\prereq-manifest.iss'
    if (Test-Path $prereqManifest) {
        $manifestDefines = Read-IssDefines -Text (Get-Content -Path $prereqManifest -Raw)
        $melomgIssRaw = Get-Content -Path $melomgIss -Raw
        $fallbackMatch = [regex]::Match($melomgIssRaw, '(?s)#if\s+FileExists[^\r\n]*prereq-manifest\.iss[^\r\n]*\r?\n.*?#else\r?\n(.*?)#endif')
        $fallbackDefines = if ($fallbackMatch.Success) { Read-IssDefines -Text $fallbackMatch.Groups[1].Value } else { @{} }

        foreach ($key in @(
            'DotNet10RuntimeVersion',
            'DotNet10RuntimeUrl',
            'DotNet10RuntimeFile',
            'DotNet10RuntimeSha256',
            'DotNet10RuntimeArgs',
            'DotNet10ManualUrl'
        )) {
            if ($manifestDefines.ContainsKey($key)) {
                $actualFallback = if ($fallbackDefines.ContainsKey($key)) { $fallbackDefines[$key] } else { $null }
                Check-ValueSync -Component 'melomg' -FileRelPath "modules/melomg/scripts/melomg.iss (#else #define $key)" -Expected $manifestDefines[$key] -Actual $actualFallback
            }
        }
    }
}

$isOk = ($drifts.Count -eq 0)

if ($Json) {
    $payload = [ordered]@{
        ok       = $isOk
        versions = [ordered]@{
            meloberry = "v$($versions.meloberry)"
            melomg    = "v$($versions.melomg)"
        }
        drifts   = $drifts
    }
    Write-Output ($payload | ConvertTo-Json -Depth 5)
    if (-not $isOk) { exit 1 }
    exit 0
}

Write-Host "Meloberry Component Versions:" -ForegroundColor Cyan
Write-Host ("  meloberry : v{0} (Core + GUI Studio + CLI)" -f $versions.meloberry)
Write-Host ("  melomg    : v{0}" -f $versions.melomg)

if ($isOk) {
    Write-Host ""
    Write-Host "[ok] All installer and UI version references are synchronized." -ForegroundColor Green
    exit 0
} else {
    Write-Host ""
    Write-Host "[warn] Version drift detected ($($drifts.Count) mismatch(es)):" -ForegroundColor Yellow
    foreach ($d in $drifts) {
        Write-Host ("  - [{0}] {1}: expected {2}, found {3}" -f $d.component, $d.file, $d.expected, $d.actual) -ForegroundColor Yellow
    }
    Write-Host "Run 'change-version <meloberry|melomg> <version> --force' to re-sync." -ForegroundColor Yellow
    exit 1
}
