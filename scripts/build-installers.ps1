[CmdletBinding()]
param(
    [switch]$SkipPublish,
    [switch]$SkipVersionCheck,
    [string]$IsccPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$installersDir = Join-Path $repoRoot 'app\installers'
$psHostExe = if ($PSVersionTable.PSEdition -eq 'Core') { 'pwsh' } else { 'powershell' }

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

function Assert-ReleaseRuntimeConfig {
    param(
        [Parameter(Mandatory = $true)][string]$RuntimeConfigPath,
        [Parameter(Mandatory = $true)][string]$PayloadLabel
    )
    if (-not (Test-Path $RuntimeConfigPath -PathType Leaf)) {
        throw "Missing '$RuntimeConfigPath' for $PayloadLabel. Run publish-all.ps1 -Configuration Release (or omit -SkipPublish) before building installers."
    }
    $cfg = Get-Content -Path $RuntimeConfigPath -Raw | ConvertFrom-Json
    $props = if ($null -ne $cfg.runtimeOptions) { $cfg.runtimeOptions.configProperties } else { $null }
    $isRelease = ($null -ne $props) -and ($props.PSObject.Properties.Name -contains 'System.Reflection.Metadata.MetadataUpdater.IsSupported') -and ($props.'System.Reflection.Metadata.MetadataUpdater.IsSupported' -eq $false)
    if (-not $isRelease) {
        throw "Staged payload for $PayloadLabel appears to be a Debug build ('$RuntimeConfigPath' lacks MetadataUpdater.IsSupported=false). Re-run without -SkipPublish or run publish-all.ps1 -Configuration Release first."
    }
}

function Read-XmlVersion {
    param([string]$PropsPath, [string]$TagName)
    [xml]$xml = Get-Content -Path $PropsPath -Raw
    foreach ($pg in $xml.Project.PropertyGroup) {
        $node = $pg.SelectSingleNode($TagName)
        if ($null -ne $node -and -not [string]::IsNullOrWhiteSpace($node.InnerText)) {
            return $node.InnerText.Trim()
        }
    }
    throw "Could not find <$TagName> in '$PropsPath'."
}

if (-not $SkipVersionCheck) {
    Write-Host "==> Checking version source (test-version.ps1)" -ForegroundColor Cyan
    & $psHostExe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'test-version.ps1')
    if ($LASTEXITCODE -ne 0) {
        throw "Version check failed (exit code $LASTEXITCODE). Fix version drift before building installers."
    }
}

$iscc = Resolve-Iscc -ExplicitPath $IsccPath
$meloberryVersion = Read-XmlVersion -PropsPath (Join-Path $repoRoot 'src\Directory.Build.props') -TagName 'Version'

if (-not $SkipPublish) {
    Write-Host ""
    Write-Host "==> Running publish-all.ps1" -ForegroundColor Cyan
    & $psHostExe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'publish-all.ps1')
    if ($LASTEXITCODE -ne 0) {
        throw "publish-all.ps1 failed with exit code $LASTEXITCODE."
    }
}

New-Item -ItemType Directory -Path $installersDir -Force | Out-Null

$meloberryStageDir = Join-Path $repoRoot 'app\meloberry'
$meloberryGuiExe = Join-Path $meloberryStageDir 'Meloberry.exe'
$meloberryCliExe = Join-Path $meloberryStageDir 'mby.exe'
if (-not (Test-Path $meloberryGuiExe -PathType Leaf)) {
    throw "Missing '$meloberryGuiExe'. Run publish-all.ps1 -Configuration Release (or omit -SkipPublish) before building the Meloberry installer."
}
if (-not (Test-Path $meloberryCliExe -PathType Leaf)) {
    throw "Missing '$meloberryCliExe'. Run publish-all.ps1 -Configuration Release (or omit -SkipPublish) before building the Meloberry installer."
}
Assert-ReleaseRuntimeConfig -RuntimeConfigPath (Join-Path $meloberryStageDir 'Meloberry.runtimeconfig.json') -PayloadLabel 'Meloberry GUI'
Assert-ReleaseRuntimeConfig -RuntimeConfigPath (Join-Path $meloberryStageDir 'mby.runtimeconfig.json') -PayloadLabel 'Meloberry CLI'

$meloberryIss = Join-Path $PSScriptRoot 'meloberry.iss'
Write-Host ""
Write-Host "==> Building Meloberry Installer (GUI + CLI + PDF Engine v$meloberryVersion)" -ForegroundColor Cyan
& $iscc "/DAppVersion=$meloberryVersion" "/DOutputDir=$installersDir" $meloberryIss
if ($LASTEXITCODE -ne 0) { throw "Meloberry installer build failed with exit code $LASTEXITCODE." }

Write-Host ""
Write-Host "Installer generated successfully in: $installersDir" -ForegroundColor Green
Get-ChildItem -Path $installersDir -Filter '*.exe' -File -ErrorAction SilentlyContinue | Sort-Object Name | ForEach-Object {
    $sizeMb = [Math]::Round($_.Length / 1MB, 2)
    $sha256 = (Get-FileHash -Path $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host "  [setup] $($_.Name) ($sizeMb MB)  sha256:$sha256"
}
