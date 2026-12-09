[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',

    [switch]$NoRestore,

    # Also builds the cross-platform mby CLI for linux-x64 and osx-arm64.
    [switch]$CrossPlatform
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$config = if ($Configuration -ieq 'Release') { 'Release' } else { 'Debug' }

function Invoke-BuildStep {
    param(
        [Parameter(Mandatory = $true)][string]$Title,
        [Parameter(Mandatory = $true)][scriptblock]$Action
    )

    Write-Host ""
    Write-Host "==> $Title" -ForegroundColor Cyan
    & $Action
    if ($LASTEXITCODE -ne 0) {
        throw "Build step failed ($Title) with exit code $LASTEXITCODE."
    }
}

Push-Location $repoRoot
try {
    $buildArgs = @('-c', $config, '--nologo')
    if ($NoRestore) {
        $buildArgs += '--no-restore'
    }

    Invoke-BuildStep -Title "Building Meloberry.sln ($config)" -Action {
        & dotnet build (Join-Path $repoRoot 'Meloberry.sln') @buildArgs
    }

    Invoke-BuildStep -Title "Building modules/melomg/Melomg.sln ($config)" -Action {
        & dotnet build (Join-Path $repoRoot 'modules\melomg\Melomg.sln') @buildArgs
    }

    if ($CrossPlatform) {
        $cliProj = Join-Path $repoRoot 'src\apps\Meloberry.Cli\Meloberry.Cli.csproj'
        foreach ($rid in @('linux-x64', 'osx-arm64')) {
            Invoke-BuildStep -Title "Building mby CLI for $rid ($config)" -Action {
                & dotnet build $cliProj -r $rid @buildArgs
            }
        }
    }

    Write-Host ""
    Write-Host "ALL PROJECTS BUILT SUCCESSFULLY ($config)." -ForegroundColor Green
    exit 0
}
finally {
    Pop-Location
}
