[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [switch]$IncludeMelomg,

    [switch]$SkipCli,

    [switch]$SkipGui,

    [switch]$CleanGuiOutput
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$appDir = Join-Path $repoRoot 'app'
$guiOutDir = Join-Path $appDir 'gui'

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

Push-Location $repoRoot
try {
    New-Item -ItemType Directory -Path $appDir -Force | Out-Null

    if (-not $SkipCli) {
        $cliProj = Join-Path $repoRoot 'src\apps\Meloberry.Cli\Meloberry.Cli.csproj'
        Invoke-DotnetPublish -Title "Publishing Meloberry.Cli ($Configuration) -> app\" -Arguments @(
            $cliProj,
            '-c', $Configuration,
            '-r', 'win-x64',
            '--nologo'
        )
    }

    if (-not $SkipGui) {
        if ($CleanGuiOutput -and (Test-Path $guiOutDir)) {
            Remove-Item -Path $guiOutDir -Recurse -Force
        }

        New-Item -ItemType Directory -Path $guiOutDir -Force | Out-Null
        $guiProj = Join-Path $repoRoot 'src\apps\Meloberry.Gui\Meloberry.Gui.csproj'
        Invoke-DotnetPublish -Title "Publishing Meloberry.Gui ($Configuration) -> app\gui\" -Arguments @(
            $guiProj,
            '-c', $Configuration,
            '-r', 'win-x64',
            '-o', $guiOutDir,
            '--nologo'
        )

        Get-ChildItem -Path $guiOutDir -Filter '*.pdb' -File -ErrorAction SilentlyContinue | Remove-Item -Force
    }

    if ($IncludeMelomg) {
        $melomgProj = Join-Path $repoRoot 'modules\melomg\src\Melomg.Cli\Melomg.Cli.csproj'
        Invoke-DotnetPublish -Title "Publishing modules/melomg ($Configuration) -> app\meloberry-melomg-*.exe" -Arguments @(
            $melomgProj,
            '-c', $Configuration,
            '-r', 'win-x64',
            '--nologo'
        )

        $melomgAppDir = Join-Path $repoRoot 'modules\melomg\app'
        $melomgBinaries = @(Get-ChildItem -Path $melomgAppDir -Filter 'meloberry-melomg-*.exe' -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTimeUtc -Descending)
        if ($melomgBinaries.Count -eq 0) {
            throw "Expected meloberry-melomg-*.exe in '$melomgAppDir' after publish, but none was found."
        }

        $latestMelomg = $melomgBinaries[0]
        $destPath = Join-Path $appDir $latestMelomg.Name
        Copy-Item -Path $latestMelomg.FullName -Destination $destPath -Force
        Write-Host "  Copied $($latestMelomg.Name) -> $destPath"
    }

    Write-Host ""
    Write-Host "Publish complete. Output directory: $appDir" -ForegroundColor Green
    Get-ChildItem -Path $appDir -Depth 1 | ForEach-Object {
        $rel = $_.FullName.Substring($repoRoot.Length + 1)
        if ($_.PSIsContainer) {
            Write-Host "  [dir]  $rel"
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
