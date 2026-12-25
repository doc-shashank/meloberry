[CmdletBinding()]
param(
    [string]$ReleaseVersion,

    [string]$NotesFile,

    [string]$OutputPath,

    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$RemainingArgs
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($RemainingArgs) {
    foreach ($arg in $RemainingArgs) {
        Write-Host "[error] Unknown argument: '$arg'" -ForegroundColor Red
        Write-Host "Usage: release-notes [-ReleaseVersion <X.Y.Z>] [-NotesFile <path>] [-OutputPath <path>]" -ForegroundColor Cyan
        exit 1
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

$meloberryVer = Read-XmlTagValue -Path (Join-Path $repoRoot 'src\Directory.Build.props') -TagName 'Version'

if ([string]::IsNullOrWhiteSpace($ReleaseVersion)) {
    $ReleaseVersion = $meloberryVer
} else {
    $ReleaseVersion = $ReleaseVersion.Trim().TrimStart('v', 'V')
}

if ($ReleaseVersion -notmatch '^\d+\.\d+\.\d+$') {
    Write-Host "[error] Invalid ReleaseVersion '$ReleaseVersion'. Expected MAJOR.MINOR.PATCH (e.g. 0.5.0)." -ForegroundColor Red
    exit 1
}

$tag = "v$ReleaseVersion"
$heading = "# v$ReleaseVersion Release"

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
$releaseNotesDir = Join-Path $repoRoot ("release-notes\meloberry\v{0}" -f $ReleaseVersion)
if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = Join-Path $releaseNotesDir "RELEASE_NOTES_$tag.md"
} elseif (-not [System.IO.Path]::IsPathRooted($OutputPath)) {
    $OutputPath = Join-Path $repoRoot $OutputPath
}

$dateUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-dd')
$expectedInstallerName = "Meloberry-$ReleaseVersion-Setup.exe"
$installerFiles = @()
if (Test-Path $installersDir) {
    $expectedInstallerPath = Join-Path $installersDir $expectedInstallerName
    if (Test-Path $expectedInstallerPath -PathType Leaf) {
        $installerFiles = @(Get-Item -Path $expectedInstallerPath)
    }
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
[void]$sb.AppendLine("| **Meloberry** | ``v$meloberryVer`` | Unified Windows Desktop Studio (``Meloberry.exe``), CLI (``mby.exe``), and Core + Native PDF Engine |")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("## System Requirements")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("- Windows 10/11 (x64)")
[void]$sb.AppendLine("- .NET 10 Runtime (x64)")
[void]$sb.AppendLine("- Microsoft Edge WebView2 Runtime")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("## Installer & SHA-256 Checksum")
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
    [void]$sb.AppendLine("_Installer ``$expectedInstallerName`` was not found in ``app/installers/``. Run ``scripts/build-installers.ps1`` and re-run ``release-notes`` to populate SHA-256 checksums._")
}

$outParent = Split-Path -Path $OutputPath -Parent
if (-not [string]::IsNullOrWhiteSpace($outParent)) {
    New-Item -ItemType Directory -Path $outParent -Force | Out-Null
}
Set-Content -Path $OutputPath -Value $sb.ToString() -NoNewline -Encoding UTF8
Write-Host "[ok] Generated release notes: $OutputPath" -ForegroundColor Green
