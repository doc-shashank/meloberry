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
    core   = Read-XmlTagValue -Path (Join-Path $repoRoot 'src\Directory.Build.props') -TagName 'Version'
    gui    = Read-XmlTagValue -Path (Join-Path $repoRoot 'src\apps\Meloberry.Gui\Meloberry.Gui.csproj') -TagName 'Version'
    cli    = Read-XmlTagValue -Path (Join-Path $repoRoot 'src\apps\Meloberry.Cli\Meloberry.Cli.csproj') -TagName 'Version'
    melomg = Read-XmlTagValue -Path (Join-Path $repoRoot 'modules\melomg\Directory.Build.props') -TagName 'VersionPrefix'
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

$meloberryIss = Join-Path $repoRoot 'scripts\meloberry.iss'
Check-Sync -Component 'gui'    -FileRelPath 'scripts/meloberry.iss (#define GuiVersion)'    -Expected $versions.gui    -Actual (Read-RegexGroup -Path $meloberryIss -Pattern '#define GuiVersion "([^"]+)"')
Check-Sync -Component 'cli'    -FileRelPath 'scripts/meloberry.iss (#define CliVersion)'    -Expected $versions.cli    -Actual (Read-RegexGroup -Path $meloberryIss -Pattern '#define CliVersion "([^"]+)"')
Check-Sync -Component 'melomg' -FileRelPath 'scripts/meloberry.iss (#define MelomgVersion)' -Expected $versions.melomg -Actual (Read-RegexGroup -Path $meloberryIss -Pattern '#define MelomgVersion "([^"]+)"')

$melomgIss = Join-Path $repoRoot 'modules\melomg\scripts\melomg.iss'
if (Test-Path $melomgIss) {
    Check-Sync -Component 'melomg' -FileRelPath 'modules/melomg/scripts/melomg.iss (#define AppVersion)' -Expected $versions.melomg -Actual (Read-RegexGroup -Path $melomgIss -Pattern '#define AppVersion "([^"]+)"')
}

$indexHtml = Join-Path $repoRoot 'src\apps\Meloberry.Gui\WebAssets\index.html'
Check-Sync -Component 'gui' -FileRelPath 'src/apps/Meloberry.Gui/WebAssets/index.html (#host-version)' -Expected $versions.gui -Actual (Read-RegexGroup -Path $indexHtml -Pattern 'id="host-version"[^>]*>v(\d+\.\d+\.\d+)<')

$mainJs = Join-Path $repoRoot 'src\apps\Meloberry.Gui\WebAssets\js\main.js'
Check-Sync -Component 'gui' -FileRelPath 'src/apps/Meloberry.Gui/WebAssets/js/main.js (fallback)' -Expected $versions.gui -Actual (Read-RegexGroup -Path $mainJs -Pattern '"v(\d+\.\d+\.\d+)"')

$isOk = ($drifts.Count -eq 0)

if ($Json) {
    $payload = [ordered]@{
        ok       = $isOk
        versions = [ordered]@{
            core   = "v$($versions.core)"
            gui    = "v$($versions.gui)"
            cli    = "v$($versions.cli)"
            melomg = "v$($versions.melomg)"
        }
        drifts   = $drifts
    }
    Write-Output ($payload | ConvertTo-Json -Depth 5)
    if (-not $isOk) { exit 1 }
    exit 0
}

Write-Host "Meloberry Component Versions:" -ForegroundColor Cyan
Write-Host ("  core   : v{0}" -f $versions.core)
Write-Host ("  gui    : v{0}" -f $versions.gui)
Write-Host ("  cli    : v{0}" -f $versions.cli)
Write-Host ("  melomg : v{0}" -f $versions.melomg)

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
    Write-Host "Run 'change-version <subproject> <version> --force' to re-sync." -ForegroundColor Yellow
    exit 1
}
