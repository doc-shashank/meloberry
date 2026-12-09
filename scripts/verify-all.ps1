[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',

    [switch]$NoBuild,

    [switch]$SkipSubmoduleCheck,

    # Also publishes the mby CLI for linux-x64 and osx-arm64 to catch cross-platform
    # build/packaging breaks. The binaries are compiled, not executed (Windows cannot run them).
    [switch]$CrossPlatform,

    # Opt-in build-time esbuild minification of embedded WebApp/LayoutEditor assets (Release only; requires tools/frontend).
    [switch]$MinifyWebAssets
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

function Invoke-Step {
    param(
        [Parameter(Mandatory = $true)][string]$Title,
        [Parameter(Mandatory = $true)][scriptblock]$Action
    )

    Write-Host ""
    Write-Host "==> $Title" -ForegroundColor Cyan
    & $Action
    if ($LASTEXITCODE -ne 0) {
        throw "Step failed ($Title) with exit code $LASTEXITCODE."
    }
}

Push-Location $repoRoot
try {
    if (-not $SkipSubmoduleCheck) {
        Invoke-Step -Title 'Checking git submodule status (modules/melomg)' -Action {
            $subStatus = @(git submodule status modules/melomg)
            if ($LASTEXITCODE -ne 0) {
                return
            }

            if ($subStatus.Count -eq 0) {
                Write-Error 'git submodule status returned no entries for modules/melomg.'
                $global:LASTEXITCODE = 1
                return
            }

            foreach ($line in $subStatus) {
                Write-Host "  $line"
                if ($line -match '^[+\-U]') {
                    Write-Error "Submodule is not cleanly pinned: $line"
                    $global:LASTEXITCODE = 1
                    return
                }
            }

            $dirty = @(git -C modules/melomg status --porcelain)
            if ($LASTEXITCODE -ne 0) {
                return
            }

            if ($dirty.Count -gt 0) {
                Write-Host ($dirty -join [Environment]::NewLine) -ForegroundColor Red
                Write-Error 'modules/melomg has uncommitted changes or untracked files.'
                $global:LASTEXITCODE = 1
                return
            }

            $global:LASTEXITCODE = 0
        }
    }

    $testArgs = @('-c', $Configuration, '--nologo')
    if ($NoBuild) {
        $testArgs += '--no-build'
    }

    $meloberryTestArgs = @($testArgs)
    if ($MinifyWebAssets) {
        if ($Configuration -ine 'Release') {
            Write-Host "Note: -MinifyWebAssets only activates in Release configuration (current: $Configuration)." -ForegroundColor Yellow
        }
        $meloberryTestArgs += '-p:MinifyWebAssets=true'
    }

    Invoke-Step -Title "Running Meloberry.sln tests ($Configuration)" -Action {
        & dotnet test (Join-Path $repoRoot 'Meloberry.sln') @meloberryTestArgs
    }

    Invoke-Step -Title "Running modules/melomg/Melomg.sln tests ($Configuration)" -Action {
        & dotnet test (Join-Path $repoRoot 'modules\melomg\Melomg.sln') @testArgs
    }

    if ($CrossPlatform) {
        $cliProj = Join-Path $repoRoot 'src\apps\Meloberry.Cli\Meloberry.Cli.csproj'
        foreach ($rid in @('linux-x64', 'osx-arm64')) {
            $outDir = Join-Path $repoRoot "artifacts\cross-platform\verify\$rid"
            if (Test-Path $outDir) {
                Remove-Item -Path $outDir -Recurse -Force
            }

            Invoke-Step -Title "Publishing mby CLI for $rid ($Configuration, compile-only)" -Action {
                $crossArgs = @($cliProj, '-c', $Configuration, '-r', $rid, '--self-contained', 'false', '-o', $outDir, '--nologo')
                if ($MinifyWebAssets) { $crossArgs += '-p:MinifyWebAssets=true' }
                & dotnet publish @crossArgs
            }

            $bin = Join-Path $outDir 'mby'
            if (-not (Test-Path $bin)) {
                throw "Cross-platform publish for $rid did not produce '$bin'."
            }
            Write-Host "  OK: $bin ($([Math]::Round((Get-Item $bin).Length / 1MB, 2)) MB)"
        }
    }

    Write-Host ""
    Write-Host "ALL VERIFICATION CHECKS PASSED." -ForegroundColor Green
    exit 0
}
finally {
    Pop-Location
}
