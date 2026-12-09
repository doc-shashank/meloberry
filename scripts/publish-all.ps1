[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [switch]$IncludeMelomg,

    [switch]$SkipMelomg,

    [switch]$SkipCli,

    [switch]$SkipGui,

    [switch]$CleanGuiOutput,

    [switch]$PruneOldCli,

    # Also publishes mby CLI and melomg for linux-x64 and osx-arm64 as framework-dependent
    # single-file binaries under app\ (ignored when the corresponding -Skip* switch is set).
    [switch]$CrossPlatform
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$appDir = Join-Path $repoRoot 'app'
$cliOutDir = Join-Path $appDir 'cli'
$guiOutDir = Join-Path $appDir 'gui'
$melomgOutDir = Join-Path $appDir 'melomg'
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

    if (-not $SkipCli) {
        if ($PruneOldCli) {
            Get-ChildItem -Path $appDir -Filter 'mby-cli-*.exe' -File -ErrorAction SilentlyContinue | Remove-Item -Force
        }
        if (Test-Path $cliOutDir) {
            Remove-Item -Path $cliOutDir -Recurse -Force
        }
        New-Item -ItemType Directory -Path $cliOutDir -Force | Out-Null

        $cliProj = Join-Path $repoRoot 'src\apps\Meloberry.Cli\Meloberry.Cli.csproj'
        $webAssetArgs = if ($Configuration -ieq 'Release') { @('-p:MinifyWebAssets=true') } else { @() }
        Invoke-DotnetPublish -Title "Publishing Meloberry.Cli ($Configuration) -> app\cli\" -Arguments (@(
            $cliProj,
            '-c', $Configuration,
            '-r', 'win-x64',
            '--self-contained', 'false',
            '-o', $cliOutDir,
            '--nologo'
        ) + $webAssetArgs)

        Strip-PublishSymbols -Directory $cliOutDir

        if ($CrossPlatform) {
            $cliCsprojRaw = Get-Content -Path $cliProj -Raw
            $cliVersionMatch = [regex]::Match($cliCsprojRaw, '<Version>([^<]+)</Version>')
            if (-not $cliVersionMatch.Success) {
                throw "Could not find <Version> in '$cliProj'."
            }
            $cliVersion = $cliVersionMatch.Groups[1].Value.Trim()

            foreach ($rid in @('linux-x64', 'osx-arm64')) {
                if ($PruneOldCli) {
                    Get-ChildItem -Path $appDir -Filter "mby-cli-*-$rid" -File -ErrorAction SilentlyContinue | Remove-Item -Force
                }

                $ridOutDir = Join-Path $repoRoot "artifacts\cross-platform\publish\cli\$rid"
                if (Test-Path $ridOutDir) {
                    Remove-Item -Path $ridOutDir -Recurse -Force
                }

                Invoke-DotnetPublish -Title "Publishing Meloberry.Cli for $rid ($Configuration) -> app\mby-cli-$cliVersion-$rid" -Arguments (@(
                    $cliProj,
                    '-c', $Configuration,
                    '-r', $rid,
                    '--self-contained', 'false',
                    '-p:PublishSingleFile=true',
                    '-p:EnableCompressionInSingleFile=false',
                    '-o', $ridOutDir,
                    '--nologo'
                ) + $webAssetArgs)

                $ridBin = Join-Path $ridOutDir 'mby'
                if (-not (Test-Path $ridBin)) {
                    throw "Expected '$ridBin' after publishing for $rid, but it was not found."
                }

                $ridDest = Join-Path $appDir "mby-cli-$cliVersion-$rid"
                Copy-Item -Path $ridBin -Destination $ridDest -Force
                Write-Host "  Copied mby ($rid) -> $ridDest"
            }
        }
    }

    if (-not $SkipGui) {
        if ($CleanGuiOutput -and (Test-Path $guiOutDir)) {
            Remove-Item -Path $guiOutDir -Recurse -Force
        }

        New-Item -ItemType Directory -Path $guiOutDir -Force | Out-Null
        $guiProj = Join-Path $repoRoot 'src\apps\Meloberry.Gui\Meloberry.Gui.csproj'
        $guiWebAssetArgs = if ($Configuration -ieq 'Release') { @('-p:MinifyWebAssets=true') } else { @() }
        Invoke-DotnetPublish -Title "Publishing Meloberry.Gui ($Configuration) -> app\gui\" -Arguments (@(
            $guiProj,
            '-c', $Configuration,
            '-r', 'win-x64',
            '--self-contained', 'false',
            '-o', $guiOutDir,
            '--nologo'
        ) + $guiWebAssetArgs)

        # Strip debug symbols, XML docs, and duplicate native loader already copied to app\gui\
        Strip-PublishSymbols -Directory $guiOutDir
        $dupWebViewLoader = Join-Path $guiOutDir 'runtimes\win-x64\native\WebView2Loader.dll'
        if ((Test-Path (Join-Path $guiOutDir 'WebView2Loader.dll')) -and (Test-Path $dupWebViewLoader)) {
            Remove-Item -Path $dupWebViewLoader -Force
            $runtimesDir = Join-Path $guiOutDir 'runtimes'
            if ((Test-Path $runtimesDir) -and @(Get-ChildItem -Path $runtimesDir -File -Recurse).Count -eq 0) {
                Remove-Item -Path $runtimesDir -Recurse -Force
            }
        }
    }

    if ($publishMelomg) {
        $melomgPropsPath = Join-Path $repoRoot 'modules\melomg\Directory.Build.props'
        $melomgPropsRaw = Get-Content -Path $melomgPropsPath -Raw
        $melomgVerMatch = [regex]::Match($melomgPropsRaw, '<VersionPrefix>([^<]+)</VersionPrefix>')
        if (-not $melomgVerMatch.Success) {
            throw "Could not find <VersionPrefix> in '$melomgPropsPath'."
        }
        $melomgVersion = $melomgVerMatch.Groups[1].Value.Trim()
        $melomgAppDir = Join-Path $repoRoot 'modules\melomg\app'

        if ($PruneOldCli) {
            Get-ChildItem -Path $appDir -Filter 'meloberry-melomg-*.exe' -File -ErrorAction SilentlyContinue | Remove-Item -Force
            if (Test-Path $melomgAppDir) {
                Get-ChildItem -Path $melomgAppDir -Filter 'meloberry-melomg-*.exe' -File -ErrorAction SilentlyContinue | Remove-Item -Force
            }
        }
        if (Test-Path $melomgOutDir) {
            Remove-Item -Path $melomgOutDir -Recurse -Force
        }
        New-Item -ItemType Directory -Path $melomgOutDir -Force | Out-Null

        $melomgProj = Join-Path $repoRoot 'modules\melomg\src\Melomg.Cli\Melomg.Cli.csproj'
        Invoke-DotnetPublish -Title "Publishing modules/melomg v$melomgVersion ($Configuration) -> app\melomg\" -Arguments @(
            $melomgProj,
            '-c', $Configuration,
            '-r', 'win-x64',
            '--self-contained', 'false',
            '-o', $melomgOutDir,
            '--nologo'
        )

        Strip-PublishSymbols -Directory $melomgOutDir

        $expectedMelomgExe = Join-Path $melomgOutDir 'melomg.exe'
        if (-not (Test-Path $expectedMelomgExe)) {
            throw "Expected '$expectedMelomgExe' after publishing modules/melomg (VersionPrefix=$melomgVersion), but it was not found."
        }

        if ($CrossPlatform) {
            foreach ($rid in @('linux-x64', 'osx-arm64')) {
                if ($PruneOldCli) {
                    Get-ChildItem -Path $appDir -Filter "meloberry-melomg-*-$rid" -File -ErrorAction SilentlyContinue | Remove-Item -Force
                }

                $ridOutDir = Join-Path $repoRoot "artifacts\cross-platform\publish\melomg\$rid"
                if (Test-Path $ridOutDir) {
                    Remove-Item -Path $ridOutDir -Recurse -Force
                }

                Invoke-DotnetPublish -Title "Publishing modules/melomg for $rid ($Configuration) -> app\meloberry-melomg-$melomgVersion-$rid" -Arguments @(
                    $melomgProj,
                    '-c', $Configuration,
                    '-r', $rid,
                    '--self-contained', 'false',
                    '-p:PublishSingleFile=true',
                    '-p:EnableCompressionInSingleFile=false',
                    '-o', $ridOutDir,
                    '--nologo'
                )

                $ridBin = Join-Path $ridOutDir 'melomg'
                if (-not (Test-Path $ridBin)) {
                    throw "Expected '$ridBin' after publishing melomg for $rid, but it was not found."
                }

                $ridDest = Join-Path $appDir "meloberry-melomg-$melomgVersion-$rid"
                Copy-Item -Path $ridBin -Destination $ridDest -Force
                Write-Host "  Copied melomg ($rid) -> $ridDest"
            }
        }
    }

    Write-Host ""
    Write-Host "Publish complete. Output directory: $appDir" -ForegroundColor Green
    Get-ChildItem -Path $appDir -Depth 1 | ForEach-Object {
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
