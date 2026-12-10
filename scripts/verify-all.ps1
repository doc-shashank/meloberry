[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',

    [switch]$NoBuild,

    [switch]$SkipSubmoduleCheck,

    [switch]$SkipVersionCheck,

    # Opt-in build-time esbuild minification of embedded WebApp/LayoutEditor assets (Release only; requires tools/frontend).
    [switch]$MinifyWebAssets,

    [switch]$SmokeTest
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$psHostExe = if ($PSVersionTable.PSEdition -eq 'Core') { 'pwsh' } else { 'powershell' }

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
    if (-not $SkipVersionCheck) {
        Invoke-Step -Title 'Verifying version synchronization (test-version.ps1)' -Action {
            & $psHostExe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'test-version.ps1')
        }
    }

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

    $testBuildArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot 'test-builds.ps1'), $Configuration, '-Target', 'all')
    if ($NoBuild) { $testBuildArgs += '-NoBuild' }
    if ($MinifyWebAssets) { $testBuildArgs += '-MinifyWebAssets' }
    if ($SmokeTest) { $testBuildArgs += '-SmokeTest' }

    & $psHostExe @testBuildArgs
    if ($LASTEXITCODE -ne 0) {
        throw "test-builds.ps1 failed with exit code $LASTEXITCODE."
    }

    Write-Host ""
    Write-Host "ALL VERIFICATION CHECKS PASSED." -ForegroundColor Green
    exit 0
}
finally {
    Pop-Location
}
