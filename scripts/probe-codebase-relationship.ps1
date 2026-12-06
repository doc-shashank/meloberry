[CmdletBinding()]
param(
    [string]$Target = 'all',

    [ValidateSet('flowchart', 'classDiagram')]
    [string]$Format = 'flowchart',

    [string]$Focus,

    [ValidateRange(0, [int]::MaxValue)]
    [int]$MaxEdges = 120,

    [string]$OutputPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$probeDir = Join-Path $repoRoot 'tools\Meloberry.CodeProbe'
$probeProj = Join-Path $probeDir 'Meloberry.CodeProbe.csproj'
$probeDll = Join-Path $repoRoot 'artifacts\bin\Meloberry.CodeProbe\release\Meloberry.CodeProbe.dll'

$needsBuild = -not (Test-Path $probeDll)
if (-not $needsBuild) {
    $dllTime = (Get-Item $probeDll).LastWriteTimeUtc
    $newerSrc = Get-ChildItem -Path $probeDir -File | Where-Object {
        ($_.Extension -in @('.cs', '.csproj')) -and ($_.LastWriteTimeUtc -gt $dllTime)
    } | Select-Object -First 1
    if ($null -ne $newerSrc) { $needsBuild = $true }
}

if ($needsBuild) {
    & dotnet build $probeProj -c Release --nologo --verbosity quiet
    if ($LASTEXITCODE -ne 0) {
        Write-Host "[error] Failed to build Meloberry.CodeProbe (exit $LASTEXITCODE)." -ForegroundColor Red
        exit $LASTEXITCODE
    }
}

$cliArgs = [System.Collections.Generic.List[string]]::new()
$cliArgs.Add('rel')
$cliArgs.Add('--repo-root'); $cliArgs.Add($repoRoot)
$cliArgs.Add('--target'); $cliArgs.Add($Target)
$cliArgs.Add('--format'); $cliArgs.Add($Format)
$cliArgs.Add('--max-edges'); $cliArgs.Add([string]$MaxEdges)
if (-not [string]::IsNullOrWhiteSpace($Focus)) { $cliArgs.Add('--focus'); $cliArgs.Add($Focus) }
if (-not [string]::IsNullOrWhiteSpace($OutputPath)) { $cliArgs.Add('--output'); $cliArgs.Add($OutputPath) }

& dotnet $probeDll @cliArgs
exit $LASTEXITCODE
