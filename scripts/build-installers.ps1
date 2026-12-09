[CmdletBinding()]
param(
    [switch]$SkipPublish,
    [switch]$SkipCli,
    [switch]$SkipGui,
    [switch]$SkipSuite,
    [switch]$SkipMelomg,
    [string]$IsccPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$installersDir = Join-Path $repoRoot 'app\installers'
$buildSuite = -not $SkipSuite
$buildGui = -not $SkipGui
$buildCli = -not $SkipCli
$buildMelomg = -not $SkipMelomg

function Resolve-Iscc {
    param([string]$ExplicitPath)
    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        if (-not (Test-Path $ExplicitPath)) {
            throw "Specified ISCC.exe not found at '$ExplicitPath'."
        }
        return (Resolve-Path $ExplicitPath).Path
    }

    $cmd = Get-Command iscc -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }

    foreach ($candidate in @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe'
    )) {
        if (-not [string]::IsNullOrWhiteSpace($candidate) -and (Test-Path $candidate)) { return $candidate }
    }

    throw 'Inno Setup 6 compiler (ISCC.exe) not found. Install Inno Setup 6 or pass -IsccPath <path>.'
}

function Read-XmlVersion {
    param([string]$PropsPath, [string]$TagName)
    [xml]$xml = Get-Content -Path $PropsPath -Raw
    foreach ($pg in $xml.Project.PropertyGroup) {
        if ($pg.$TagName) {
            return [string]$pg.$TagName
        }
    }
    throw "Could not find <$TagName> in '$PropsPath'."
}

$iscc = Resolve-Iscc -ExplicitPath $IsccPath
$guiVersion = Read-XmlVersion -PropsPath (Join-Path $repoRoot 'src\apps\Meloberry.Gui\Meloberry.Gui.csproj') -TagName 'Version'
$cliVersion = Read-XmlVersion -PropsPath (Join-Path $repoRoot 'src\apps\Meloberry.Cli\Meloberry.Cli.csproj') -TagName 'Version'
$melomgVersion = Read-XmlVersion -PropsPath (Join-Path $repoRoot 'modules\melomg\Directory.Build.props') -TagName 'VersionPrefix'

if (-not $SkipPublish) {
    $publishArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot 'publish-all.ps1'), '-CleanGuiOutput', '-PruneOldCli')
    if (-not $buildSuite) {
        if (-not $buildCli) { $publishArgs += '-SkipCli' }
        if (-not $buildGui) { $publishArgs += '-SkipGui' }
        if (-not $buildMelomg) { $publishArgs += '-SkipMelomg' }
    }

    Write-Host "==> Running publish-all.ps1" -ForegroundColor Cyan
    & powershell @publishArgs
    if ($LASTEXITCODE -ne 0) {
        throw "publish-all.ps1 failed with exit code $LASTEXITCODE."
    }
}

New-Item -ItemType Directory -Path $installersDir -Force | Out-Null
# Clean up legacy lowercase-prefixed installer filenames if present
Get-ChildItem -Path $installersDir -Filter 'meloberry-*.exe' -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -cmatch '^meloberry-' } |
    Remove-Item -Force
$meloberryIss = Join-Path $PSScriptRoot 'meloberry.iss'

if ($buildSuite) {
    Write-Host ""
    Write-Host "==> Building Meloberry Complete Installer (GUI v$guiVersion, CLI v$cliVersion, MELOMG v$melomgVersion)" -ForegroundColor Cyan
    & $iscc "/DVariant=suite" "/DGuiVersion=$guiVersion" "/DCliVersion=$cliVersion" "/DMelomgVersion=$melomgVersion" "/DOutputDir=$installersDir" $meloberryIss
    if ($LASTEXITCODE -ne 0) { throw "Meloberry Complete installer build failed with exit code $LASTEXITCODE." }
}

if ($buildGui) {
    Write-Host ""
    Write-Host "==> Building Meloberry Standalone GUI Installer (v$guiVersion)" -ForegroundColor Cyan
    & $iscc "/DVariant=gui" "/DGuiVersion=$guiVersion" "/DAppVersion=$guiVersion" "/DOutputDir=$installersDir" $meloberryIss
    if ($LASTEXITCODE -ne 0) { throw "GUI installer build failed with exit code $LASTEXITCODE." }
}

if ($buildCli) {
    Write-Host ""
    Write-Host "==> Building Meloberry Standalone CLI Installer (v$cliVersion)" -ForegroundColor Cyan
    & $iscc "/DVariant=cli" "/DCliVersion=$cliVersion" "/DAppVersion=$cliVersion" "/DOutputDir=$installersDir" $meloberryIss
    if ($LASTEXITCODE -ne 0) { throw "CLI installer build failed with exit code $LASTEXITCODE." }
}

if ($buildMelomg) {
    $melomgIss = Join-Path $repoRoot 'modules\melomg\scripts\melomg.iss'
    $melomgPublishDir = Join-Path $repoRoot 'app\melomg'
    Write-Host ""
    Write-Host "==> Building Meloberry Standalone MELOMG Installer (v$melomgVersion)" -ForegroundColor Cyan
    & $iscc "/DAppVersion=$melomgVersion" "/DMelomgPublishDir=$melomgPublishDir" "/DOutputDir=$installersDir" $melomgIss
    if ($LASTEXITCODE -ne 0) { throw "MELOMG installer build failed with exit code $LASTEXITCODE." }
}

Write-Host ""
Write-Host "Installers generated successfully in: $installersDir" -ForegroundColor Green
Get-ChildItem -Path $installersDir -Filter '*.exe' -File -ErrorAction SilentlyContinue | Sort-Object Name | ForEach-Object {
    $sizeMb = [Math]::Round($_.Length / 1MB, 2)
    Write-Host "  [setup] $($_.Name) ($sizeMb MB)"
}
