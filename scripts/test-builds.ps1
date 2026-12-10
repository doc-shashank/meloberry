[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',

    [ValidateSet('all', 'meloberry', 'melomg', 'unit', 'cli', 'gui', 'arch')]
    [string]$Target = 'all',

    [switch]$NoBuild,

    [switch]$MinifyWebAssets,

    [string]$Filter,

    [switch]$SmokeTest
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$config = if ($Configuration -ieq 'Release') { 'Release' } else { 'Debug' }
$targetNorm = $Target.Trim().ToLowerInvariant()
$psHostExe = if ($PSVersionTable.PSEdition -eq 'Core') { 'pwsh' } else { 'powershell' }

function Invoke-TestStep {
    param(
        [Parameter(Mandatory = $true)][string]$Title,
        [Parameter(Mandatory = $true)][scriptblock]$Action
    )

    Write-Host ""
    Write-Host "==> $Title" -ForegroundColor Cyan
    & $Action
    if ($LASTEXITCODE -ne 0) {
        throw "Test step failed ($Title) with exit code $LASTEXITCODE."
    }
}

Push-Location $repoRoot
try {
    $runMeloberry = $targetNorm -in @('all', 'meloberry', 'unit', 'cli', 'gui', 'arch')
    $runMelomg = $targetNorm -in @('all', 'melomg')

    if (-not $NoBuild) {
        $buildTarget = if ($runMeloberry -and $runMelomg) { 'all' } elseif ($runMeloberry) { 'meloberry' } else { 'melomg' }
        $buildScriptArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot 'build.ps1'), $config, '-Target', $buildTarget)
        if ($MinifyWebAssets) {
            $buildScriptArgs += '-MinifyWebAssets'
        }

        & $psHostExe @buildScriptArgs
        if ($LASTEXITCODE -ne 0) {
            throw "build.ps1 failed with exit code $LASTEXITCODE."
        }
    }

    $baseTestArgs = @('-c', $config, '--no-build', '--nologo')
    if (-not [string]::IsNullOrWhiteSpace($Filter)) {
        $baseTestArgs += @('--filter', $Filter)
    }

    if ($runMeloberry) {
        $meloberryProjects = switch ($targetNorm) {
            'unit' { @('tests\Meloberry.UnitTests\Meloberry.UnitTests.csproj') }
            'cli'  { @('tests\Meloberry.CliTests\Meloberry.CliTests.csproj') }
            'gui'  { @('tests\Meloberry.GuiTests\Meloberry.GuiTests.csproj') }
            'arch' { @('tests\Meloberry.ArchitectureTests\Meloberry.ArchitectureTests.csproj') }
            default {
                @(
                    'tests\Meloberry.UnitTests\Meloberry.UnitTests.csproj',
                    'tests\Meloberry.CliTests\Meloberry.CliTests.csproj',
                    'tests\Meloberry.GuiTests\Meloberry.GuiTests.csproj',
                    'tests\Meloberry.ArchitectureTests\Meloberry.ArchitectureTests.csproj'
                )
            }
        }

        foreach ($projRel in $meloberryProjects) {
            $projName = [System.IO.Path]::GetFileNameWithoutExtension($projRel)
            $projFull = Join-Path $repoRoot $projRel
            Invoke-TestStep -Title "Testing $projName ($config)" -Action {
                & dotnet test $projFull @baseTestArgs
            }
        }
    }

    if ($runMelomg) {
        $melomgProjects = @(
            'modules\melomg\tests\Melomg.UnitTests\Melomg.UnitTests.csproj',
            'modules\melomg\tests\Melomg.CliTests\Melomg.CliTests.csproj',
            'modules\melomg\tests\Melomg.ArchitectureTests\Melomg.ArchitectureTests.csproj'
        )

        foreach ($projRel in $melomgProjects) {
            $projName = [System.IO.Path]::GetFileNameWithoutExtension($projRel)
            $projFull = Join-Path $repoRoot $projRel
            Invoke-TestStep -Title "Testing $projName ($config)" -Action {
                & dotnet test $projFull @baseTestArgs
            }
        }
    }

    if ($SmokeTest) {
        $smokeReport = Join-Path $repoRoot 'artifacts\smoke-report.json'
        $smokeAppData = Join-Path $repoRoot 'artifacts\smoke-appdata'
        $guiProj = Join-Path $repoRoot 'src\apps\Meloberry.Gui\Meloberry.Gui.csproj'
        Invoke-TestStep -Title "Running GUI headless smoke test ($config)" -Action {
            & dotnet run --project $guiProj -c $config --no-build -- --smoke-report $smokeReport --app-data $smokeAppData
        }
    }

    Write-Host ""
    Write-Host "ALL TEST SUITES PASSED ($targetNorm / $config)." -ForegroundColor Green
    exit 0
}
finally {
    Pop-Location
}
