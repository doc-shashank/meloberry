[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [switch]$SkipMeloberry,

    [switch]$SkipMelomg,

    [switch]$PruneLegacyArtifacts
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$appDir = Join-Path $repoRoot 'app'
$stagingRoot = Join-Path $repoRoot 'artifacts\publish'
$cliStageDir = Join-Path $stagingRoot 'cli'
$guiStageDir = Join-Path $stagingRoot 'gui'
$meloberryOutDir = Join-Path $appDir 'meloberry'
$melomgOutDir = Join-Path $appDir 'melomg'
$publishMeloberry = -not $SkipMeloberry
$publishMelomg = -not $SkipMelomg

function Invoke-DotnetPublish {
    param(
        [Parameter(Mandatory = $true)][string]$Title,
        [Parameter(Mandatory = $true)][string[]]$Arguments
    )

    Write-Host ""
    Write-Host "==> $Title" -ForegroundColor Cyan
    & dotnet publish @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Publish failed ($Title) with exit code $LASTEXITCODE."
    }
}

function Strip-PublishSymbols {
    param([Parameter(Mandatory = $true)][string]$Directory)
    Get-ChildItem -Path $Directory -Include '*.pdb', '*.xml' -File -Recurse -ErrorAction SilentlyContinue | Remove-Item -Force
}

Push-Location $repoRoot
try {
    New-Item -ItemType Directory -Path $appDir -Force | Out-Null

    if ($PruneLegacyArtifacts) {
        Get-ChildItem -Path $appDir -Filter 'mby-cli-*' -File -ErrorAction SilentlyContinue | Remove-Item -Force
        Get-ChildItem -Path $appDir -Filter 'meloberry-melomg-*' -File -ErrorAction SilentlyContinue | Remove-Item -Force
        foreach ($legacyDir in @('cli', 'gui')) {
            $legacyPath = Join-Path $appDir $legacyDir
            if (Test-Path $legacyPath) {
                Remove-Item -Path $legacyPath -Recurse -Force
            }
        }
        $melomgSubAppDir = Join-Path $repoRoot 'modules\melomg\app'
        if (Test-Path $melomgSubAppDir) {
            Get-ChildItem -Path $melomgSubAppDir -Filter 'meloberry-melomg-*' -File -ErrorAction SilentlyContinue | Remove-Item -Force
        }
    }

    if ($publishMeloberry) {
        foreach ($dir in @($cliStageDir, $guiStageDir, $meloberryOutDir)) {
            if (Test-Path $dir) { Remove-Item -Path $dir -Recurse -Force }
            New-Item -ItemType Directory -Path $dir -Force | Out-Null
        }

        # Clean legacy app\cli and app\gui folders if still present from prior layout
        foreach ($legacyDir in @('cli', 'gui')) {
            $legacyPath = Join-Path $appDir $legacyDir
            if (Test-Path $legacyPath) {
                Remove-Item -Path $legacyPath -Recurse -Force
            }
        }

        $webAssetArgs = if ($Configuration -ieq 'Release') { @('-p:MinifyWebAssets=true') } else { @() }

        $cliProj = Join-Path $repoRoot 'src\apps\Meloberry.Cli\Meloberry.Cli.csproj'
        Invoke-DotnetPublish -Title "Publishing Meloberry.Cli ($Configuration, win-x64) -> artifacts\publish\cli\" -Arguments (@(
            $cliProj,
            '-c', $Configuration,
            '-r', 'win-x64',
            '-m:1',
            '--self-contained', 'false',
            '-o', $cliStageDir,
            '--nologo'
        ) + $webAssetArgs)
        Strip-PublishSymbols -Directory $cliStageDir

        $guiProj = Join-Path $repoRoot 'src\apps\Meloberry.Gui\Meloberry.Gui.csproj'
        Invoke-DotnetPublish -Title "Publishing Meloberry.Gui ($Configuration, win-x64) -> artifacts\publish\gui\" -Arguments (@(
            $guiProj,
            '-c', $Configuration,
            '-r', 'win-x64',
            '-m:1',
            '--self-contained', 'false',
            '-o', $guiStageDir,
            '--nologo'
        ) + $webAssetArgs)
        Strip-PublishSymbols -Directory $guiStageDir

        # Remove duplicate native loader already copied to root of gui stage
        $dupWebViewLoader = Join-Path $guiStageDir 'runtimes\win-x64\native\WebView2Loader.dll'
        if ((Test-Path (Join-Path $guiStageDir 'WebView2Loader.dll')) -and (Test-Path $dupWebViewLoader)) {
            Remove-Item -Path $dupWebViewLoader -Force
            $runtimesDir = Join-Path $guiStageDir 'runtimes'
            if ((Test-Path $runtimesDir) -and @(Get-ChildItem -Path $runtimesDir -File -Recurse).Count -eq 0) {
                Remove-Item -Path $runtimesDir -Recurse -Force
            }
        }

        Write-Host ""
        Write-Host "==> Staging unified Meloberry payload (GUI + CLI) -> app\meloberry\" -ForegroundColor Cyan

        Copy-Item -Path (Join-Path $guiStageDir '*') -Destination $meloberryOutDir -Recurse -Force

        $verifiedOverlaps = 0
        $cliFiles = @(Get-ChildItem -Path $cliStageDir -File -Recurse)
        foreach ($cliFile in $cliFiles) {
            $relPath = $cliFile.FullName.Substring($cliStageDir.Length + 1)
            $destPath = Join-Path $meloberryOutDir $relPath
            if (Test-Path $destPath) {
                $guiHash = (Get-FileHash -Path $destPath -Algorithm SHA256).Hash
                $cliHash = (Get-FileHash -Path $cliFile.FullName -Algorithm SHA256).Hash
                if ($guiHash -ne $cliHash) {
                    throw "Shared binary mismatch for '$relPath' between Meloberry.Gui ($guiHash) and Meloberry.Cli ($cliHash). Ensure TFM, NuGet package versions, and build flags match."
                }
                $verifiedOverlaps++
            }
            else {
                $destParent = Split-Path -Path $destPath -Parent
                if (-not (Test-Path $destParent)) {
                    New-Item -ItemType Directory -Path $destParent -Force | Out-Null
                }
                Copy-Item -Path $cliFile.FullName -Destination $destPath -Force
            }
        }

        $expectedGuiExe = if ($Configuration -ieq 'Release') { Join-Path $meloberryOutDir 'Meloberry.exe' } else { Join-Path $meloberryOutDir 'Meloberry.Gui.exe' }
        $expectedCliExe = Join-Path $meloberryOutDir 'mby.exe'
        if (-not (Test-Path $expectedGuiExe)) {
            throw "Expected '$expectedGuiExe' in unified staging directory, but it was not found."
        }
        if (-not (Test-Path $expectedCliExe)) {
            throw "Expected '$expectedCliExe' in unified staging directory, but it was not found."
        }

        Write-Host "  Verified $verifiedOverlaps shared file(s) byte-identical across GUI and CLI." -ForegroundColor Green
    }

    if ($publishMelomg) {
        $melomgPropsPath = Join-Path $repoRoot 'modules\melomg\Directory.Build.props'
        $melomgPropsRaw = Get-Content -Path $melomgPropsPath -Raw
        $melomgVerMatch = [regex]::Match($melomgPropsRaw, '<VersionPrefix>([^<]+)</VersionPrefix>')
        if (-not $melomgVerMatch.Success) {
            throw "Could not find <VersionPrefix> in '$melomgPropsPath'."
        }
        $melomgVersion = $melomgVerMatch.Groups[1].Value.Trim()

        if (Test-Path $melomgOutDir) {
            Remove-Item -Path $melomgOutDir -Recurse -Force
        }
        New-Item -ItemType Directory -Path $melomgOutDir -Force | Out-Null

        $melomgProj = Join-Path $repoRoot 'modules\melomg\src\Melomg.Cli\Melomg.Cli.csproj'
        Invoke-DotnetPublish -Title "Publishing modules/melomg v$melomgVersion ($Configuration, win-x64) -> app\melomg\" -Arguments @(
            $melomgProj,
            '-c', $Configuration,
            '-r', 'win-x64',
            '-m:1',
            '--self-contained', 'false',
            '-o', $melomgOutDir,
            '--nologo'
        )
        Strip-PublishSymbols -Directory $melomgOutDir

        $expectedMelomgExe = Join-Path $melomgOutDir 'melomg.exe'
        if (-not (Test-Path $expectedMelomgExe)) {
            throw "Expected '$expectedMelomgExe' after publishing modules/melomg (VersionPrefix=$melomgVersion), but it was not found."
        }
    }

    Write-Host ""
    Write-Host "Publish complete. Output directory: $appDir" -ForegroundColor Green
    Get-ChildItem -Path $appDir -Depth 1 | Sort-Object Name | ForEach-Object {
        $rel = $_.FullName.Substring($repoRoot.Length + 1)
        if ($_.PSIsContainer) {
            $dirFiles = @(Get-ChildItem -Path $_.FullName -Recurse -File -ErrorAction SilentlyContinue)
            $dirBytes = if ($dirFiles.Count -gt 0) { ($dirFiles | Measure-Object -Property Length -Sum).Sum } else { 0 }
            $dirMb = [Math]::Round($dirBytes / 1MB, 2)
            Write-Host "  [dir]  $rel ($dirMb MB)"
        }
        else {
            $sizeMb = [Math]::Round($_.Length / 1MB, 2)
            Write-Host "  [file] $rel ($sizeMb MB)"
        }
    }

    exit 0
}
finally {
    Pop-Location
}
