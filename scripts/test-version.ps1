[CmdletBinding()]
param(
    [switch]$Json,

    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$RemainingArgs
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($RemainingArgs) {
    foreach ($arg in $RemainingArgs) {
        if ($arg -eq '--json' -or $arg -ieq '-json') {
            $Json = $true
        } else {
            Write-Host "[error] Unknown argument: '$arg'" -ForegroundColor Red
            Write-Host "Usage: test-version [--json]" -ForegroundColor Cyan
            exit 1
        }
    }
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

function Read-XmlTagValue {
    param([string]$Path, [string]$TagName)
    [xml]$xml = Get-Content -Path $Path -Raw
    foreach ($pg in $xml.Project.PropertyGroup) {
        $node = $pg.SelectSingleNode($TagName)
        if ($null -ne $node -and -not [string]::IsNullOrWhiteSpace($node.InnerText)) {
            return $node.InnerText.Trim()
        }
    }
    return $null
}

$meloberryProps = Join-Path $repoRoot 'src\Directory.Build.props'
$meloberryVersion = Read-XmlTagValue -Path $meloberryProps -TagName 'Version'
$meloberryVersionPrefix = Read-XmlTagValue -Path $meloberryProps -TagName 'VersionPrefix'

$drifts = New-Object System.Collections.Generic.List[object]

function Add-Drift {
    param(
        [string]$Component,
        [string]$FileRelPath,
        [string]$Expected,
        [string]$Actual
    )
    $drifts.Add([ordered]@{
        component = $Component
        file      = $FileRelPath
        expected  = $Expected
        actual    = if ([string]::IsNullOrWhiteSpace($Actual)) { '(missing)' } else { $Actual }
    })
}

if ([string]::IsNullOrWhiteSpace($meloberryVersion) -or ($meloberryVersion -notmatch '^\d+\.\d+\.\d+$')) {
    Add-Drift -Component 'meloberry' -FileRelPath 'src/Directory.Build.props (<Version>)' -Expected 'MAJOR.MINOR.PATCH' -Actual $meloberryVersion
}
if ($meloberryVersionPrefix -ne $meloberryVersion) {
    Add-Drift -Component 'meloberry' -FileRelPath 'src/Directory.Build.props (<VersionPrefix>)' -Expected "v$meloberryVersion" -Actual $(if ($meloberryVersionPrefix) { "v$meloberryVersionPrefix" } else { '' })
}

$isOk = ($drifts.Count -eq 0)

if ($Json) {
    $payload = [ordered]@{
        ok      = $isOk
        version = "v$meloberryVersion"
        drifts  = $drifts
    }
    Write-Output ($payload | ConvertTo-Json -Depth 5)
    if (-not $isOk) { exit 1 }
    exit 0
}

Write-Host "Meloberry Version:" -ForegroundColor Cyan
Write-Host ("  meloberry : v{0} (Core + GUI Studio + CLI + Native PDF Engine)" -f $meloberryVersion)

if ($isOk) {
    Write-Host ""
    Write-Host "[ok] Version source is valid and synchronized." -ForegroundColor Green
    exit 0
} else {
    Write-Host ""
    Write-Host "[warn] Drift detected ($($drifts.Count) issue(s)):" -ForegroundColor Yellow
    foreach ($d in $drifts) {
        Write-Host ("  - [{0}] {1}: expected {2}, found {3}" -f $d.component, $d.file, $d.expected, $d.actual) -ForegroundColor Yellow
    }
    exit 1
}
