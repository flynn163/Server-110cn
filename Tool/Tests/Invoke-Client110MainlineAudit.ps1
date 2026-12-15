[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PvfPath,
    [Parameter(Mandatory)][string]$ProfilePath,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ushort[]]$QuestId,
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
$repository = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).ProviderPath
$pvf = (Resolve-Path -LiteralPath $PvfPath).ProviderPath
$profile = (Resolve-Path -LiteralPath $ProfilePath).ProviderPath
$output = [IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory))
[void][IO.Directory]::CreateDirectory($output)
$inputs = @{
    DNF110_PVF_PATH = $pvf
    DNF110_PROFILE_PATH = $profile
    DNF110_MAINLINE_AUDIT = $output
}
if ($QuestId.Count -gt 0) {
    $inputs.DNF110_MAINLINE_AUDIT_IDS = $QuestId -join ','
}
$previous = @{}
foreach ($name in $inputs.Keys) {
    $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
    [Environment]::SetEnvironmentVariable($name, $inputs[$name], 'Process')
}

Push-Location -LiteralPath $repository
try {
    if (-not $NoBuild) {
        dotnet build Server/tests/Serve100.Tests -m:2 --nologo 2>&1 | Tee-Object -FilePath (Join-Path $output 'build.log')
        if ($LASTEXITCODE -ne 0) { throw "Audit build failed ($LASTEXITCODE)." }
    }
    dotnet Server/artifacts/bin/Serve100.Tests/debug/Serve100.Tests.dll --root Server --group Client110MainlineAuditTests 2>&1 |
        Tee-Object -FilePath (Join-Path $output 'audit.log')
    if ($LASTEXITCODE -ne 0) { throw "Mainline audit failed ($LASTEXITCODE)." }
    Copy-Item -LiteralPath Server/artifacts/test-results/latest.json -Destination (Join-Path $output 'test-report.json')
}
finally {
    Pop-Location
    foreach ($name in $inputs.Keys) {
        [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process')
    }
}
