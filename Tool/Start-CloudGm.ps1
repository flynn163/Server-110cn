[CmdletBinding()]
param([switch]$NoBrowser)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

function ConvertTo-WindowsArgument {
    param([AllowEmptyString()][string]$Value)
    # Start-Process joins ArgumentList into one Windows command line. Quote each
    # value using the native argv rules, including trailing backslashes.
    $builder = New-Object Text.StringBuilder
    [void]$builder.Append('"')
    $slashes = 0
    foreach ($character in $Value.ToCharArray()) {
        if ($character -eq '\') { $slashes++; continue }
        if ($character -eq '"') {
            [void]$builder.Append('\', (2 * $slashes + 1))
        } elseif ($slashes -gt 0) {
            [void]$builder.Append('\', $slashes)
        }
        [void]$builder.Append($character)
        $slashes = 0
    }
    if ($slashes -gt 0) { [void]$builder.Append('\', (2 * $slashes)) }
    [void]$builder.Append('"')
    $builder.ToString()
}

function Get-ConfiguredPort {
    param($Value)
    $parsed = 0
    if (![int]::TryParse([string]$Value, [ref]$parsed) -or $parsed -lt 1 -or $parsed -gt 65535) {
        throw 'settings.json contains an invalid TCP port.'
    }
    $parsed
}

function Read-GmStatus {
    param([string]$BaseUrl, [int]$TimeoutSeconds = 2)
    try {
        Invoke-RestMethod -Uri ($BaseUrl + '/api/s9a1/status') -TimeoutSec $TimeoutSeconds -ErrorAction Stop
    } catch {
        # Never print the status response: it can contain the GM write token.
        $null
    }
}

function Assert-GmIdentity {
    param($Status, [Guid]$ExpectedDatabaseId)
    $databaseId = [Guid]::Empty
    $databaseProperty = $Status.PSObject.Properties['databaseId']
    $operatorProperty = $Status.PSObject.Properties['operatorEnabled']
    if (!$databaseProperty -or ![Guid]::TryParse([string]$databaseProperty.Value, [ref]$databaseId) -or $databaseId -ne $ExpectedDatabaseId) {
        throw 'This port serves a different or unidentified GM database. No browser was opened.'
    }
    if (!$operatorProperty -or $operatorProperty.Value -isnot [bool] -or !$operatorProperty.Value) {
        throw 'The GM operator is disabled on this endpoint. No browser was opened.'
    }
}

$settingsPath = Join-Path $PSScriptRoot 'settings.json'
if (!(Test-Path -LiteralPath $settingsPath -PathType Leaf)) { throw 'settings.json was not found beside Start-CloudGm.ps1. Run Install-CloudGm.ps1 first.' }
$settings = Get-Content -LiteralPath $settingsPath -Raw -Encoding UTF8 | ConvertFrom-Json
foreach ($name in @('HostName','UserName','IdentityFile','ExpectedDatabaseId','Port','RemotePort','SshPath')) {
    if (!$settings.PSObject.Properties[$name]) { throw ('settings.json is missing the required setting: ' + $name) }
}
$hostName = [string]$settings.HostName
$userName = [string]$settings.UserName
if ([Uri]::CheckHostName($hostName) -eq [UriHostNameType]::Unknown) { throw 'settings.json contains an invalid SSH host name.' }
if ($userName -notmatch '^[A-Za-z0-9_][A-Za-z0-9_.-]*[$]?$') { throw 'settings.json contains an invalid SSH user name.' }
$expectedId = [Guid]::Empty
if (![Guid]::TryParse([string]$settings.ExpectedDatabaseId, [ref]$expectedId) -or $expectedId -eq [Guid]::Empty) {
    throw 'settings.json must contain the expected nonempty database GUID.'
}
$port = Get-ConfiguredPort $settings.Port
$remotePort = Get-ConfiguredPort $settings.RemotePort
if ($port -ne $remotePort) { throw 'Port and RemotePort must be equal: SSH preserves the GM Host/Origin port, which must match the remote GM listener.' }
foreach ($name in @('IdentityFile','SshPath')) {
    if (![IO.Path]::IsPathRooted([string]$settings.$name) -or !(Test-Path -LiteralPath ([string]$settings.$name) -PathType Leaf)) {
        throw ('The configured ' + $name + ' must be an existing absolute file path.')
    }
}
$baseUrl = 'http://127.0.0.1:' + $port
$status = Read-GmStatus -BaseUrl $baseUrl
if ($null -ne $status) {
    Assert-GmIdentity -Status $status -ExpectedDatabaseId $expectedId
} else {
    $logs = Join-Path $PSScriptRoot 'Logs'
    [IO.Directory]::CreateDirectory($logs) | Out-Null
    $stamp = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff') + '-' + [Guid]::NewGuid().ToString('N')
    $stdout = Join-Path $logs ($stamp + '.stdout.log')
    $stderr = Join-Path $logs ($stamp + '.stderr.log')
    $sshArguments = @(
        '-o','StrictHostKeyChecking=yes',
        '-o','BatchMode=yes',
        '-o','IdentitiesOnly=yes',
        '-o','ExitOnForwardFailure=yes',
        '-o','ServerAliveInterval=30',
        '-o','ServerAliveCountMax=3',
        '-o','ConnectTimeout=10',
        '-N','-L',('127.0.0.1:{0}:127.0.0.1:{1}' -f $port,$remotePort),
        '-i',([string]$settings.IdentityFile),($userName + '@' + $hostName)
    )
    $argumentLine = ($sshArguments | ForEach-Object { ConvertTo-WindowsArgument ([string]$_) }) -join ' '
    $tunnel = $null
    try {
        $tunnel = Start-Process -FilePath ([string]$settings.SshPath) -ArgumentList $argumentLine -WorkingDirectory $PSScriptRoot -WindowStyle Hidden -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $status = $null
        while ($clock.Elapsed.TotalSeconds -lt 45) {
            $tunnel.Refresh()
            if ($tunnel.HasExited) { throw 'SSH exited before the GM endpoint became healthy (check authentication, host key and occupied local port).' }
            $remaining = [int][Math]::Floor(45 - $clock.Elapsed.TotalSeconds)
            if ($remaining -lt 1) { break }
            $status = Read-GmStatus -BaseUrl $baseUrl -TimeoutSeconds ([Math]::Min(2,$remaining))
            if ($null -ne $status) {
                Assert-GmIdentity -Status $status -ExpectedDatabaseId $expectedId
                # An occupied local port must not be mistaken for our tunnel.
                $tunnel.Refresh()
                if ($tunnel.HasExited) { throw 'SSH failed to establish its local forward.' }
                break
            }
            if ($clock.Elapsed.TotalSeconds -lt 44.75) { Start-Sleep -Milliseconds 250 }
        }
        if ($null -eq $status) { throw 'The GM endpoint did not become healthy within 45 seconds.' }
    } catch {
        if ($null -ne $tunnel) {
            $tunnel.Refresh()
            if (!$tunnel.HasExited) { $tunnel.Kill(); $tunnel.WaitForExit() }
        }
        throw ($_.Exception.Message + "`nSSH logs: " + $stderr + "`n" + $stdout)
    }
}
if ($settings.PSObject.Properties['Client110Only'] -and $settings.Client110Only -eq $true) {
    if ($status.clientVersion -ne '110' -or !$status.serverRunning) {
        throw '110CN game service not ready. No browser was opened.'
    }
    $baseUrl += '/gm110/'
}
if (!$NoBrowser) { Start-Process -FilePath $baseUrl | Out-Null }
Write-Output $baseUrl
