[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [switch]$RebuildPublished,
    [switch]$KeepSubmoduleApp
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$appDir = Join-Path $repoRoot 'app'

function Get-DirectoryBytes {
    param([string]$Path)
    if (-not (Test-Path $Path)) { return 0L }
    $sum = (Get-ChildItem -Path $Path -Recurse -Force -File -ErrorAction SilentlyContinue | Measure-Object -Property Length -Sum).Sum
    if ($null -eq $sum) { return 0L }
    return [long]$sum
}

Push-Location $repoRoot
try {
    if ($RebuildPublished) {
        Write-Host "==> Rebuilding published executables and installers before closing..." -ForegroundColor Cyan
        & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'build-installers.ps1')
        if ($LASTEXITCODE -ne 0) {
            throw "build-installers.ps1 failed with exit code $LASTEXITCODE."
        }
    }

    $beforeBytes = Get-DirectoryBytes -Path $repoRoot

    # Collect intermediate build/test artifact directories (never touch app/ or tracked files)
    $targetsToRemove = [System.Collections.Generic.List[string]]::new()

    foreach ($rel in @(
        'artifacts',
        'TestResults',
        'modules\melomg\bin',
        'modules\melomg\TestResults'
    )) {
        $full = Join-Path $repoRoot $rel
        if (Test-Path $full) { $targetsToRemove.Add($full) }
    }

    foreach ($scanRoot in @(
        (Join-Path $repoRoot 'src'),
        (Join-Path $repoRoot 'tools'),
        (Join-Path $repoRoot 'tests'),
        (Join-Path $repoRoot 'modules\melomg\src'),
        (Join-Path $repoRoot 'modules\melomg\tests')
    )) {
        if (-not (Test-Path $scanRoot)) { continue }
        Get-ChildItem -Path $scanRoot -Recurse -Directory -ErrorAction SilentlyContinue |
            Where-Object {
                $_.Name -in @('bin', 'obj', 'TestResults') -and
                $_.FullName -notmatch '[\\/]node_modules([\\/]|$)'
            } |
            ForEach-Object { $targetsToRemove.Add($_.FullName) }
    }

    # Avoid duplicating melomg artifacts in modules/melomg/app once published into root app/melomg/
    $submoduleAppDir = Join-Path $repoRoot 'modules\melomg\app'
    $rootHasMelomgExe = (Test-Path (Join-Path $appDir 'melomg\melomg.exe')) -or
        (@(Get-ChildItem -Path $appDir -Filter 'meloberry-melomg-*.exe' -File -ErrorAction SilentlyContinue).Count -gt 0)
    if (-not $KeepSubmoduleApp -and $rootHasMelomgExe -and (Test-Path $submoduleAppDir)) {
        $targetsToRemove.Add($submoduleAppDir)
    }

    # Deduplicate and skip nested children whose parent is already scheduled for deletion
    $uniqueTargets = @($targetsToRemove | Select-Object -Unique | Sort-Object { $_.Length })

    $prunedTargets = [System.Collections.Generic.List[string]]::new()
    foreach ($candidate in $uniqueTargets) {
        $isChild = $false
        foreach ($parent in $prunedTargets) {
            if ($candidate.StartsWith($parent + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
                $isChild = $true
                break
            }
        }
        if (-not $isChild) { $prunedTargets.Add($candidate) }
    }

    Write-Host ""
    Write-Host "==> Closing workspace: cleaning intermediate build artifacts (preserving app/)" -ForegroundColor Cyan

    $removedCount = 0
    foreach ($dir in $prunedTargets) {
        if (-not (Test-Path $dir)) { continue }
        $rel = $dir.Substring($repoRoot.Length + 1)
        $dirMb = [Math]::Round((Get-DirectoryBytes -Path $dir) / 1MB, 2)
        if ($PSCmdlet.ShouldProcess($rel, "Remove build artifact directory ($dirMb MB)")) {
            Remove-Item -Path $dir -Recurse -Force
            Write-Host "  [removed] $rel ($dirMb MB)" -ForegroundColor DarkGray
            $removedCount++
        }
    }

    # Clean stray debug symbols or temp smoke outputs inside app/ without removing published binaries/installers
    if (Test-Path $appDir) {
        $strayFiles = Get-ChildItem -Path $appDir -Recurse -File -Include '*.pdb', 'gui-smoke.json' -ErrorAction SilentlyContinue
        foreach ($f in $strayFiles) {
            $rel = $f.FullName.Substring($repoRoot.Length + 1)
            if ($PSCmdlet.ShouldProcess($rel, 'Remove temporary/symbol file')) {
                Remove-Item -Path $f.FullName -Force
                Write-Host "  [removed] $rel" -ForegroundColor DarkGray
                $removedCount++
            }
        }
    }

    if ($removedCount -eq 0) {
        Write-Host "  Workspace already clean." -ForegroundColor Green
    }

    $afterBytes = Get-DirectoryBytes -Path $repoRoot
    $reclaimedMb = [Math]::Round(($beforeBytes - $afterBytes) / 1MB, 2)
    $afterMb = [Math]::Round($afterBytes / 1MB, 2)

    Write-Host ""
    Write-Host "==> Preserved Published Artifacts (app/)" -ForegroundColor Cyan
    if (Test-Path $appDir) {
        $keptFiles = [System.Collections.Generic.List[System.IO.FileInfo]]::new()
        foreach ($relExe in @(
            'meloberry\Meloberry.exe',
            'meloberry\mby.exe',
            'melomg\melomg.exe'
        )) {
            $exePath = Join-Path $appDir $relExe
            if (Test-Path $exePath) { $keptFiles.Add((Get-Item -Path $exePath)) }
        }
        $installersDir = Join-Path $appDir 'installers'
        if (Test-Path $installersDir) {
            Get-ChildItem -Path $installersDir -Filter '*.exe' -File -ErrorAction SilentlyContinue | ForEach-Object { $keptFiles.Add($_) }
        }
        foreach ($item in ($keptFiles | Sort-Object FullName)) {
            $rel = $item.FullName.Substring($repoRoot.Length + 1)
            $mb = [Math]::Round($item.Length / 1MB, 2)
            Write-Host "  [kept] $rel ($mb MB)" -ForegroundColor Green
        }
    }
    else {
        Write-Host "  (app/ does not exist yet - run scripts/build-installers.ps1 to publish)" -ForegroundColor Yellow
    }

    Write-Host ""
    Write-Host ("Closing complete. Reclaimed: {0} MB | Current Project/ size: {1} MB" -f $reclaimedMb, $afterMb) -ForegroundColor Green
    exit 0
}
finally {
    Pop-Location
}
