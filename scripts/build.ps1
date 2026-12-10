[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',

    [ValidateSet('all', 'meloberry', 'melomg')]
    [string]$Target = 'all',

    [switch]$NoRestore,

    [switch]$MinifyWebAssets
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$config = if ($Configuration -ieq 'Release') { 'Release' } else { 'Debug' }
$targetNorm = $Target.Trim().ToLowerInvariant()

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
    $commonArgs = @('-c', $config, '-m:1', '--nologo')
    if ($NoRestore) {
        $commonArgs += '--no-restore'
    }

    if ($targetNorm -in @('all', 'meloberry')) {
        $meloberryArgs = @($commonArgs)
        if ($MinifyWebAssets) {
            if ($config -ine 'Release') {
                Write-Host "Note: -MinifyWebAssets only activates in Release configuration (current: $config)." -ForegroundColor Yellow
            }
            $meloberryArgs += '-p:MinifyWebAssets=true'
        }

        Invoke-BuildStep -Title "Building Meloberry.sln ($config)" -Action {
            & dotnet build (Join-Path $repoRoot 'Meloberry.sln') @meloberryArgs
        }
    }

    if ($targetNorm -in @('all', 'melomg')) {
        Invoke-BuildStep -Title "Building modules/melomg/Melomg.sln ($config)" -Action {
            & dotnet build (Join-Path $repoRoot 'modules\melomg\Melomg.sln') @commonArgs
        }
    }

    Write-Host ""
    Write-Host "BUILD SUCCEEDED ($targetNorm / $config)." -ForegroundColor Green
    exit 0
}
finally {
    Pop-Location
}
