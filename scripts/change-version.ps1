[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [string]$NewVersion,

    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$RemainingArgs
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Show-Usage {
    Write-Host "Usage: change-version <X.Y.Z> [--force]" -ForegroundColor Cyan
    Write-Host "  Example: change-version 0.5.0"
    Write-Host "  Example: change-version 0.4.1 --force"
}

$force = $false
if ($RemainingArgs) {
    foreach ($arg in $RemainingArgs) {
        if ($arg -eq '--force' -or $arg -ieq '-force' -or $arg -eq '-f') {
            $force = $true
        } else {
            Write-Host "[error] Unknown argument: '$arg'" -ForegroundColor Red
            Show-Usage
            exit 1
        }
    }
}

if ([string]::IsNullOrWhiteSpace($NewVersion)) {
    Show-Usage
    exit 1
}

$cleanVersion = $NewVersion.Trim().TrimStart('v', 'V')
if ($cleanVersion -notmatch '^\d+\.\d+\.\d+$') {
    Write-Host "[error] Invalid SemVer '$NewVersion'. Provide MAJOR.MINOR.PATCH without a leading 'v' (e.g. 0.5.0)." -ForegroundColor Red
    exit 1
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$sourceFile = Join-Path $repoRoot 'src\Directory.Build.props'

function Read-XmlTagValue {
    param([string]$Path, [string]$TagName)
    [xml]$xml = Get-Content -Path $Path -Raw
    foreach ($pg in $xml.Project.PropertyGroup) {
        $node = $pg.SelectSingleNode($TagName)
        if ($null -ne $node -and -not [string]::IsNullOrWhiteSpace($node.InnerText)) {
            return $node.InnerText.Trim()
        }
    }
    throw "Could not find <$TagName> in '$Path'."
}

function Update-MsBuildVersionTags {
    param([string]$Path, [string]$Version, [string[]]$TagNames)
    $raw = Get-Content -Path $Path -Raw
    $updated = $raw
    foreach ($tag in $TagNames) {
        $updated = [regex]::Replace($updated, "<$tag>[^<]+</$tag>", "<$tag>$Version</$tag>")
    }
    if ($updated -ne $raw) {
        Set-Content -Path $Path -Value $updated -NoNewline
        return $true
    }
    return $false
}

$currentVersionStr = Read-XmlTagValue -Path $sourceFile -TagName 'Version'
$curVer = [System.Version]::Parse($currentVersionStr)
$newVer = [System.Version]::Parse($cleanVersion)

if ($newVer -lt $curVer -and -not $force) {
    Write-Host "[warn] Requested version v$cleanVersion is lower than current Meloberry version v$currentVersionStr." -ForegroundColor Yellow
    Write-Host "       Halting execution. Re-run with --force to downgrade." -ForegroundColor Yellow
    exit 1
}

if ($newVer -eq $curVer -and -not $force) {
    Write-Host "[info] Meloberry is already at v$currentVersionStr. Nothing to change (use --force to rewrite)." -ForegroundColor Cyan
    exit 0
}

$changed = Update-MsBuildVersionTags -Path $sourceFile -Version $cleanVersion -TagNames @('Version', 'VersionPrefix')

Write-Host "[ok] Updated Meloberry version: v$currentVersionStr -> v$cleanVersion" -ForegroundColor Green
if ($changed) {
    Write-Host "  - src/Directory.Build.props"
}
