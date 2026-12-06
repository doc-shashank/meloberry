[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [string]$Subproject,

    [Parameter(Position = 1)]
    [string]$NewVersion,

    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$RemainingArgs
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Show-Usage {
    Write-Host "Usage: change-version <core|gui|cli|melomg> <X.Y.Z> [--force]" -ForegroundColor Cyan
    Write-Host "  Example: change-version gui 0.3.1"
    Write-Host "  Example: change-version melomg 2.4.2"
    Write-Host "  Example: change-version cli 0.2.9 --force"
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

if ([string]::IsNullOrWhiteSpace($Subproject) -or [string]::IsNullOrWhiteSpace($NewVersion)) {
    Show-Usage
    exit 1
}

$target = $Subproject.Trim().ToLowerInvariant()
if ($target -notin @('core', 'gui', 'cli', 'melomg')) {
    Write-Host "[error] Unknown subproject '$Subproject'. Expected one of: core, gui, cli, melomg." -ForegroundColor Red
    Show-Usage
    exit 1
}

$cleanVersion = $NewVersion.Trim()
if ($cleanVersion -notmatch '^\d+\.\d+\.\d+$') {
    Write-Host "[error] Invalid SemVer '$NewVersion'. Provide MAJOR.MINOR.PATCH without a leading 'v' (e.g. 1.1.1)." -ForegroundColor Red
    exit 1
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

function Update-RegexInFile {
    param(
        [string]$Path,
        [string]$Pattern,
        [string]$Replacement
    )
    $raw = Get-Content -Path $Path -Raw
    $updated = [regex]::Replace($raw, $Pattern, $Replacement)
    if ($updated -ne $raw) {
        Set-Content -Path $Path -Value $updated -NoNewline
        return $true
    }
    return $false
}

function Update-MsBuildVersionTags {
    param([string]$Path, [string]$Version)
    $raw = Get-Content -Path $Path -Raw
    $updated = $raw
    $updated = [regex]::Replace($updated, '<Version>[^<]+</Version>', "<Version>$Version</Version>")
    $updated = [regex]::Replace($updated, '<VersionPrefix>[^<]+</VersionPrefix>', "<VersionPrefix>$Version</VersionPrefix>")
    $updated = [regex]::Replace($updated, '<AssemblyVersion>[^<]+</AssemblyVersion>', "<AssemblyVersion>$Version.0</AssemblyVersion>")
    $updated = [regex]::Replace($updated, '<FileVersion>[^<]+</FileVersion>', "<FileVersion>$Version.0</FileVersion>")
    $updated = [regex]::Replace($updated, '<InformationalVersion>[^<]+</InformationalVersion>', "<InformationalVersion>$Version</InformationalVersion>")
    if ($updated -ne $raw) {
        Set-Content -Path $Path -Value $updated -NoNewline
        return $true
    }
    return $false
}

$sourceFile = switch ($target) {
    'core'   { Join-Path $repoRoot 'src\Directory.Build.props' }
    'gui'    { Join-Path $repoRoot 'src\apps\Meloberry.Gui\Meloberry.Gui.csproj' }
    'cli'    { Join-Path $repoRoot 'src\apps\Meloberry.Cli\Meloberry.Cli.csproj' }
    'melomg' { Join-Path $repoRoot 'modules\melomg\Directory.Build.props' }
}

$sourceTag = if ($target -eq 'melomg') { 'VersionPrefix' } else { 'Version' }
$currentVersionStr = Read-XmlTagValue -Path $sourceFile -TagName $sourceTag

$curVer = [System.Version]::Parse($currentVersionStr)
$newVer = [System.Version]::Parse($cleanVersion)

if ($newVer -lt $curVer -and -not $force) {
    Write-Host "[warn] Requested version v$cleanVersion is lower than current $target version v$currentVersionStr." -ForegroundColor Yellow
    Write-Host "       Halting execution. Re-run with --force to downgrade." -ForegroundColor Yellow
    exit 1
}

if ($newVer -eq $curVer -and -not $force) {
    Write-Host "[info] $target is already at v$currentVersionStr. Nothing to change (use --force to rewrite)." -ForegroundColor Cyan
    exit 0
}

$changedFiles = New-Object System.Collections.Generic.List[string]
$meloberryIss = Join-Path $repoRoot 'scripts\meloberry.iss'

switch ($target) {
    'core' {
        if (Update-MsBuildVersionTags -Path $sourceFile -Version $cleanVersion) {
            $changedFiles.Add('src/Directory.Build.props')
        }
    }
    'gui' {
        if (Update-MsBuildVersionTags -Path $sourceFile -Version $cleanVersion) {
            $changedFiles.Add('src/apps/Meloberry.Gui/Meloberry.Gui.csproj')
        }
        if (Update-RegexInFile -Path $meloberryIss -Pattern '#define GuiVersion "[^"]+"' -Replacement "#define GuiVersion `"$cleanVersion`"") {
            $changedFiles.Add('scripts/meloberry.iss')
        }
        $indexHtml = Join-Path $repoRoot 'src\apps\Meloberry.Gui\WebAssets\index.html'
        if (Update-RegexInFile -Path $indexHtml -Pattern '(id="host-version"[^>]*>)v\d+\.\d+\.\d+(<)' -Replacement "`${1}v$cleanVersion`${2}") {
            $changedFiles.Add('src/apps/Meloberry.Gui/WebAssets/index.html')
        }
        $mainJs = Join-Path $repoRoot 'src\apps\Meloberry.Gui\WebAssets\js\main.js'
        if (Update-RegexInFile -Path $mainJs -Pattern '"v\d+\.\d+\.\d+"' -Replacement "`"v$cleanVersion`"") {
            $changedFiles.Add('src/apps/Meloberry.Gui/WebAssets/js/main.js')
        }
    }
    'cli' {
        if (Update-MsBuildVersionTags -Path $sourceFile -Version $cleanVersion) {
            $changedFiles.Add('src/apps/Meloberry.Cli/Meloberry.Cli.csproj')
        }
        if (Update-RegexInFile -Path $meloberryIss -Pattern '#define CliVersion "[^"]+"' -Replacement "#define CliVersion `"$cleanVersion`"") {
            $changedFiles.Add('scripts/meloberry.iss')
        }
    }
    'melomg' {
        if (Update-RegexInFile -Path $sourceFile -Pattern '<VersionPrefix>[^<]+</VersionPrefix>' -Replacement "<VersionPrefix>$cleanVersion</VersionPrefix>") {
            $changedFiles.Add('modules/melomg/Directory.Build.props')
        }
        $melomgIss = Join-Path $repoRoot 'modules\melomg\scripts\melomg.iss'
        if ((Test-Path $melomgIss) -and (Update-RegexInFile -Path $melomgIss -Pattern '#define AppVersion "[^"]+"' -Replacement "#define AppVersion `"$cleanVersion`"")) {
            $changedFiles.Add('modules/melomg/scripts/melomg.iss')
        }
        if (Update-RegexInFile -Path $meloberryIss -Pattern '#define MelomgVersion "[^"]+"' -Replacement "#define MelomgVersion `"$cleanVersion`"") {
            $changedFiles.Add('scripts/meloberry.iss')
        }
    }
}

Write-Host "[ok] Updated $target version: v$currentVersionStr -> v$cleanVersion" -ForegroundColor Green
foreach ($f in $changedFiles) {
    Write-Host "  - $f"
}
if ($target -eq 'melomg') {
    Write-Host "[note] Remember to commit changes inside modules/melomg independently before updating the parent gitlink." -ForegroundColor Yellow
}
