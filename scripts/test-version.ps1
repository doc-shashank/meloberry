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
$melomgProps = Join-Path $repoRoot 'modules\melomg\Directory.Build.props'

$meloberryVersion = Read-XmlTagValue -Path $meloberryProps -TagName 'Version'
$meloberryVersionPrefix = Read-XmlTagValue -Path $meloberryProps -TagName 'VersionPrefix'
$melomgVersion = Read-XmlTagValue -Path $melomgProps -TagName 'VersionPrefix'

$versions = [ordered]@{
    meloberry = $meloberryVersion
    melomg    = $melomgVersion
}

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
if ([string]::IsNullOrWhiteSpace($melomgVersion) -or ($melomgVersion -notmatch '^\d+\.\d+\.\d+$')) {
    Add-Drift -Component 'melomg' -FileRelPath 'modules/melomg/Directory.Build.props (<VersionPrefix>)' -Expected 'MAJOR.MINOR.PATCH' -Actual $melomgVersion
}

$parentCommonInc = Join-Path $repoRoot 'scripts\common\installer-common.inc.iss'
$melomgCommonInc = Join-Path $repoRoot 'modules\melomg\scripts\common\installer-common.inc.iss'
if ((Test-Path $parentCommonInc -PathType Leaf) -and (Test-Path $melomgCommonInc -PathType Leaf)) {
    $parentHash = (Get-FileHash -Path $parentCommonInc -Algorithm SHA256).Hash.ToLowerInvariant()
    $melomgHash = (Get-FileHash -Path $melomgCommonInc -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($parentHash -ne $melomgHash) {
        Add-Drift -Component 'melomg' -FileRelPath 'modules/melomg/scripts/common/installer-common.inc.iss' -Expected "sha256:$parentHash" -Actual "sha256:$melomgHash"
    }
} elseif ((Test-Path $parentCommonInc -PathType Leaf) -or (Test-Path $melomgCommonInc -PathType Leaf)) {
    Add-Drift -Component 'melomg' -FileRelPath 'modules/melomg/scripts/common/installer-common.inc.iss' -Expected 'present & matching scripts/common/installer-common.inc.iss' -Actual '(missing)'
}

$isOk = ($drifts.Count -eq 0)

if ($Json) {
    $payload = [ordered]@{
        ok       = $isOk
        versions = [ordered]@{
            meloberry = "v$($versions.meloberry)"
            melomg    = "v$($versions.melomg)"
        }
        drifts   = $drifts
    }
    Write-Output ($payload | ConvertTo-Json -Depth 5)
    if (-not $isOk) { exit 1 }
    exit 0
}

Write-Host "Meloberry Component Versions:" -ForegroundColor Cyan
Write-Host ("  meloberry : v{0} (Core + GUI Studio + CLI)" -f $versions.meloberry)
Write-Host ("  melomg    : v{0}" -f $versions.melomg)

if ($isOk) {
    Write-Host ""
    Write-Host "[ok] Version sources and shared installer includes are synchronized." -ForegroundColor Green
    exit 0
} else {
    Write-Host ""
    Write-Host "[warn] Drift detected ($($drifts.Count) issue(s)):" -ForegroundColor Yellow
    foreach ($d in $drifts) {
        Write-Host ("  - [{0}] {1}: expected {2}, found {3}" -f $d.component, $d.file, $d.expected, $d.actual) -ForegroundColor Yellow
    }
    exit 1
}
