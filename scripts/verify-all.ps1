[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',

    [switch]$NoBuild,

    [switch]$SkipSubmoduleCheck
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

    Invoke-Step -Title "Running Meloberry.sln tests ($Configuration)" -Action {
        & dotnet test (Join-Path $repoRoot 'Meloberry.sln') @testArgs
    }

    Invoke-Step -Title "Running modules/melomg/Melomg.sln tests ($Configuration)" -Action {
        & dotnet test (Join-Path $repoRoot 'modules\melomg\Melomg.sln') @testArgs
    }

    Write-Host ""
    Write-Host "ALL VERIFICATION CHECKS PASSED." -ForegroundColor Green
    exit 0
}
finally {
    Pop-Location
}
