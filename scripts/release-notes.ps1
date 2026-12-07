[CmdletBinding()]
param(
    [ValidateSet('suite', 'gui', 'cli', 'melomg')]
    [string]$Target = 'suite',

    [string]$ReleaseVersion,

    [string]$NotesFile,

    [string]$OutputPath,

    [switch]$Archive,

    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$RemainingArgs
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($RemainingArgs) {
    foreach ($arg in $RemainingArgs) {
        if ($arg -eq '--archive' -or $arg -ieq '-archive') {
            $Archive = $true
        } else {
            Write-Host "[error] Unknown argument: '$arg'" -ForegroundColor Red
            Write-Host "Usage: release-notes [-Target <suite|gui|cli|melomg>] [-ReleaseVersion <X.Y.Z>] [-NotesFile <path>] [-OutputPath <path>] [-Archive]" -ForegroundColor Cyan
            exit 1
        }
    }
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

function Read-XmlTagValue {
    param([string]$Path, [string]$TagName)
    $raw = Get-Content -Path $Path -Raw
    $match = [regex]::Match($raw, "<$TagName>([^<]+)</$TagName>")
    if (-not $match.Success) {
        throw "Could not find <$TagName> in '$Path'."
    }
    return $match.Groups[1].Value.Trim()
}

$coreVer   = Read-XmlTagValue -Path (Join-Path $repoRoot 'src\Directory.Build.props') -TagName 'Version'
$guiVer    = Read-XmlTagValue -Path (Join-Path $repoRoot 'src\apps\Meloberry.Gui\Meloberry.Gui.csproj') -TagName 'Version'
$cliVer    = Read-XmlTagValue -Path (Join-Path $repoRoot 'src\apps\Meloberry.Cli\Meloberry.Cli.csproj') -TagName 'Version'
$melomgVer = Read-XmlTagValue -Path (Join-Path $repoRoot 'modules\melomg\Directory.Build.props') -TagName 'VersionPrefix'

$targetNorm = $Target.Trim().ToLowerInvariant()

if ([string]::IsNullOrWhiteSpace($ReleaseVersion)) {
    $ReleaseVersion = switch ($targetNorm) {
        'suite'  { $guiVer }
        'gui'    { $guiVer }
        'cli'    { $cliVer }
        'melomg' { $melomgVer }
    }
} else {
    $ReleaseVersion = $ReleaseVersion.Trim().TrimStart('v', 'V')
}

if ($ReleaseVersion -notmatch '^\d+\.\d+\.\d+$') {
    Write-Host "[error] Invalid ReleaseVersion '$ReleaseVersion'. Expected MAJOR.MINOR.PATCH (e.g. 0.3.0)." -ForegroundColor Red
    exit 1
}

$tag = switch ($targetNorm) {
    'suite'  { "v$ReleaseVersion" }
    'gui'    { "gui-v$ReleaseVersion" }
    'cli'    { "cli-v$ReleaseVersion" }
    'melomg' { "v$ReleaseVersion" }
}

$heading = switch ($targetNorm) {
    'suite'  { "# v$ReleaseVersion Release" }
    'gui'    { "# v$ReleaseVersion Release (Standalone GUI)" }
    'cli'    { "# v$ReleaseVersion Release (Standalone CLI)" }
    'melomg' { "# v$ReleaseVersion Release (MELOMG)" }
}

if ([string]::IsNullOrWhiteSpace($NotesFile)) {
    $NotesFile = Join-Path $repoRoot 'release-notes\templates\UNRELEASED.md'
} elseif (-not [System.IO.Path]::IsPathRooted($NotesFile)) {
    $NotesFile = Join-Path $repoRoot $NotesFile
}

if (-not (Test-Path $NotesFile)) {
    Write-Host "[error] Notes file not found: '$NotesFile'" -ForegroundColor Red
    Write-Host "Create it or pass -NotesFile <path>." -ForegroundColor Yellow
    exit 1
}

$notesBody = (Get-Content -Path $NotesFile -Raw).Trim()
if ([string]::IsNullOrWhiteSpace($notesBody)) {
    Write-Host "[error] Notes file '$NotesFile' is empty." -ForegroundColor Red
    exit 1
}

$installersDir = Join-Path $repoRoot 'app\installers'
$releaseNotesDir = Join-Path $repoRoot ("release-notes\{0}\v{1}" -f $targetNorm, $ReleaseVersion)
$fileSlug = if ($targetNorm -eq 'melomg') { "melomg-v$ReleaseVersion" } else { $tag }
if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = Join-Path $releaseNotesDir "RELEASE_NOTES_$fileSlug.md"
} elseif (-not [System.IO.Path]::IsPathRooted($OutputPath)) {
    $OutputPath = Join-Path $repoRoot $OutputPath
}

$dateUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-dd')

$componentRows = switch ($targetNorm) {
    'suite' {
        @(
            "| **Meloberry Core** | ``v$coreVer`` | Domain, Application, Infrastructure |"
            "| **Meloberry GUI Studio** | ``v$guiVer`` | Windows Desktop Studio (``Meloberry.exe``) |"
            "| **Meloberry CLI** | ``v$cliVer`` | Cross-platform CLI (``mby``) |"
            "| **MELOMG** | ``v$melomgVer`` | Neural PDF Figure Extractor (``melomg``) |"
        )
    }
    'gui' {
        @(
            "| **Meloberry GUI Studio** | ``v$guiVer`` | Windows Desktop Studio (``Meloberry.exe``) |"
            "| **Meloberry Core** | ``v$coreVer`` | Bundled core libraries |"
        )
    }
    'cli' {
        @(
            "| **Meloberry CLI** | ``v$cliVer`` | Cross-platform CLI (``mby``) |"
            "| **Meloberry Core** | ``v$coreVer`` | Bundled core libraries |"
        )
    }
    'melomg' {
        @(
            "| **MELOMG** | ``v$melomgVer`` | Neural PDF Figure Extractor (``melomg``) |"
        )
    }
}

$requirements = switch ($targetNorm) {
    'suite'  { @('- Windows 10/11 (x64)', '- .NET 10 Desktop Runtime', '- Microsoft Edge WebView2 Runtime (for GUI Studio)') }
    'gui'    { @('- Windows 10/11 (x64)', '- .NET 10 Desktop Runtime', '- Microsoft Edge WebView2 Runtime') }
    'cli'    { @('- Windows 10/11 (x64)', '- .NET 10 Runtime') }
    'melomg' { @('- Windows 10/11 (x64)', '- .NET 10 Runtime') }
}

$installerPatterns = switch ($targetNorm) {
    'suite'  { @('*.exe') }
    'gui'    { @('meloberry-GUI-*-Setup.exe') }
    'cli'    { @('Meloberry-CLI-*-Setup.exe') }
    'melomg' { @('Meloberry-MELOMG-*-Setup.exe') }
}

$installerFiles = @()
if (Test-Path $installersDir) {
    $matched = New-Object System.Collections.Generic.List[System.IO.FileInfo]
    foreach ($pat in $installerPatterns) {
        foreach ($f in (Get-ChildItem -Path $installersDir -Filter $pat -File -ErrorAction SilentlyContinue)) {
            $matched.Add($f)
        }
    }
    $installerFiles = @($matched | Sort-Object Name -Unique)
}

$sb = New-Object System.Text.StringBuilder
[void]$sb.AppendLine($heading)
[void]$sb.AppendLine("")
[void]$sb.AppendLine("**Tag:** ``$tag`` · **Date:** $dateUtc")
[void]$sb.AppendLine("")
[void]$sb.AppendLine($notesBody)
[void]$sb.AppendLine("")
[void]$sb.AppendLine("## Component Versions")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("| Component | Version | Description |")
[void]$sb.AppendLine("| :--- | :--- | :--- |")
foreach ($row in $componentRows) {
    [void]$sb.AppendLine($row)
}
[void]$sb.AppendLine("")
[void]$sb.AppendLine("## System Requirements")
[void]$sb.AppendLine("")
foreach ($req in $requirements) {
    [void]$sb.AppendLine($req)
}
[void]$sb.AppendLine("")
[void]$sb.AppendLine("## Installers & SHA-256 Checksums")
[void]$sb.AppendLine("")
if ($installerFiles.Count -gt 0) {
    [void]$sb.AppendLine("| File | Size | SHA-256 |")
    [void]$sb.AppendLine("| :--- | ---: | :--- |")
    foreach ($file in $installerFiles) {
        $hash = (Get-FileHash -Path $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        $sizeMb = [Math]::Round($file.Length / 1MB, 2)
        [void]$sb.AppendLine("| ``$($file.Name)`` | $sizeMb MB | ``$hash`` |")
    }
} else {
    [void]$sb.AppendLine("_No built installers found in ``app/installers/``. Run ``scripts/build-installers.ps1`` and re-run ``release-notes`` to populate SHA-256 checksums._")
}

$outParent = Split-Path -Path $OutputPath -Parent
if (-not [string]::IsNullOrWhiteSpace($outParent)) {
    New-Item -ItemType Directory -Path $outParent -Force | Out-Null
}
Set-Content -Path $OutputPath -Value $sb.ToString() -NoNewline -Encoding UTF8
Write-Host "[ok] Generated release notes: $OutputPath" -ForegroundColor Green

if ($Archive) {
    Write-Host "[info] -Archive is enabled by default via release-notes/<component>/<version>/." -ForegroundColor Cyan
}
