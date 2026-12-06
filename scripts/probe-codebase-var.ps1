[CmdletBinding(PositionalBinding = $false)]
param(
    [string]$Target = 'all',

    [ValidateSet('all', 'types', 'methods', 'props', 'fields', 'consts')]
    [string]$Kind = 'all',

    [ValidateSet('all', 'public')]
    [string]$Visibility = 'all',

    [string]$Filter,

    [switch]$Json,

    [string]$OutputPath,

    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$RemainingArgs
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($RemainingArgs) {
    $positionalTargetAssigned = $PSBoundParameters.ContainsKey('Target')
    foreach ($arg in $RemainingArgs) {
        if ($arg -eq '--json' -or $arg -ieq '-json') {
            $Json = $true
        } elseif (-not $arg.StartsWith('-') -and -not $positionalTargetAssigned) {
            $Target = $arg
            $positionalTargetAssigned = $true
        } else {
            Write-Host "[error] Unknown argument: '$arg'" -ForegroundColor Red
            Write-Host "Usage: probe-codebase-var [-Target <all|domain|application|infrastructure|cli|gui|melomg|path>] [-Kind <all|types|methods|props|fields|consts>] [-Visibility <all|public>] [-Filter <text>] [--json] [-OutputPath <path>]" -ForegroundColor Cyan
            exit 1
        }
    }
}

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
$cliArgs.Add('vars')
$cliArgs.Add('--repo-root'); $cliArgs.Add($repoRoot)
$cliArgs.Add('--target'); $cliArgs.Add($Target)
$cliArgs.Add('--kind'); $cliArgs.Add($Kind)
$cliArgs.Add('--visibility'); $cliArgs.Add($Visibility)
if (-not [string]::IsNullOrWhiteSpace($Filter)) { $cliArgs.Add('--filter'); $cliArgs.Add($Filter) }
if ($Json) { $cliArgs.Add('--json') }
if (-not [string]::IsNullOrWhiteSpace($OutputPath)) { $cliArgs.Add('--output'); $cliArgs.Add($OutputPath) }

& dotnet $probeDll @cliArgs
exit $LASTEXITCODE
