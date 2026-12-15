[CmdletBinding()]
param(
    [string]$Root='',
    [ValidateSet('Start','BuildRun','Stop','Status')][string]$Mode='Start',
    [string]$ServerRoot='',
    [switch]$ServerOnly,
    [switch]$NoCapture,
    [switch]$NonInteractive,
    [switch]$PreferExistingServer,
    [switch]$SyncOrigin,
    [string]$OriginPlan='',
    [string]$ProgressFile='',
    [string]$ClientDirectory='',
    [ValidateRange(5,900)][int]$ReadyTimeoutSeconds=600,
    [string]$StoppedDataBackup=''
)
$ErrorActionPreference='Stop'
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
. (Join-Path $PSScriptRoot 'Read-MiniDump.ps1') -Library
. (Join-Path $PSScriptRoot 'Launcher-UI.ps1')
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
$Root=[IO.Path]::GetFullPath($Root).TrimEnd('\','/')
$isolated=![string]::IsNullOrWhiteSpace($ServerRoot)
if($SyncOrigin -and ($isolated -or $ServerOnly -or !$NonInteractive -or $Mode -ne 'BuildRun')){throw 'SyncOrigin requires default-root BuildRun -NonInteractive.'}
if($PSBoundParameters.ContainsKey('StoppedDataBackup') -and [string]::IsNullOrWhiteSpace($StoppedDataBackup)){throw 'StoppedDataBackup must name a backup directory.'}
if($StoppedDataBackup -and ($isolated -or $Mode -notin @('Start','BuildRun'))){throw 'StoppedDataBackup requires a normal default-root Start or BuildRun.'}
$next=if($isolated){[IO.Path]::GetFullPath($ServerRoot).TrimEnd('\','/')}else{Join-Path $Root 'Server'}
if($isolated -and (!$ServerOnly -or !$next.StartsWith((Join-Path $Root 'Work')+'\',[StringComparison]::OrdinalIgnoreCase))){throw 'An overridden ServerRoot must be inside Repository/Work and requires -ServerOnly.'}
$hostFile=Join-Path $next 'artifacts/bin/Serve100.Host/release/Serve100.Host.dll'
$runtime=Join-Path $next 'runtime'
$receiptFile=Join-Path $runtime 'local-run.json'
$readyFile=Join-Path $runtime 'next-ready.json'
$bridge=Join-Path $runtime 'client-launch'
$shell=Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
$dotnet=(Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$lifecycleLock=$null
$server=$null
$attemptStarted=$false
$diagnosticStartupDrainIncomplete=$false
$diagnosticDrainTimeoutMilliseconds=45000
$reusingServer=$false
$originSyncReceipt=''
$progressReady=$false
$progressPercent=0
$progressStage='准备启动'
$buildTimer=$null;$serverStartTimer=$null;$buildSeconds=$null;$startupSeconds=$null;$buildReused=$false
if($PreferExistingServer -and (!$NonInteractive -or $ServerOnly -or $SyncOrigin -or $Mode -notin @('Start','BuildRun'))){throw 'PreferExistingServer requires a normal noninteractive game handoff.'}
$operationStartedUtc=[DateTime]::UtcNow.ToString('o')
$preparationTimer=[Diagnostics.Stopwatch]::StartNew();$buildCheckSeconds=$null;$preparationSeconds=$null
function Set-LocalRunProgress([int]$Percent,[string]$Stage,[string]$Detail='',[string]$State='Running'){
    if($Percent -eq 45 -and $State -eq 'Running'){$script:buildTimer=[Diagnostics.Stopwatch]::StartNew()}
    if($Percent -eq 80 -and $State -eq 'Running'){$script:serverStartTimer=[Diagnostics.Stopwatch]::StartNew()}
    if($buildTimer -and ($Percent -ge 70 -or $State -in @('Failed','Cancelled'))){$buildTimer.Stop();$script:buildSeconds=[Math]::Round($buildTimer.Elapsed.TotalSeconds,2)}
    if($serverStartTimer -and ($Percent -ge 95 -or $State -in @('Failed','Cancelled'))){$serverStartTimer.Stop();$script:startupSeconds=[Math]::Round($serverStartTimer.Elapsed.TotalSeconds,2)}
    if($Percent -eq 70 -and $State -eq 'Running'){$script:preparationSeconds=[Math]::Round($preparationTimer.Elapsed.TotalSeconds,2)}
    $report=@{ServerReused=$reusingServer;BuildCheckSeconds=$buildCheckSeconds;PreparationSeconds=$preparationSeconds;Schema=1;Percent=$Percent;Stage=$Stage;Detail=$Detail;State=$State;BuildSeconds=$buildSeconds;StartupSeconds=$startupSeconds;BuildReused=$buildReused;StartedUtc=$operationStartedUtc;UpdatedUtc=[DateTime]::UtcNow.ToString('o')}
    if($lifecycleLock -and !$isolated -and $Mode -ne 'Status'){
        try{Write-LauncherUIJson (Join-Path $runtime 'local-start-timing.json') $report}catch{Write-Warning ('Startup timing unavailable: '+$_.Exception.Message)}
    }
    $script:progressPercent=$Percent;$script:progressStage=$Stage
    if(!$progressReady){return}
    # Display transport must never turn a successful lifecycle operation into a failure.
    try{Write-LauncherUIJson $ProgressFile $report}
    catch{Write-Warning ('Startup progress unavailable: '+$_.Exception.Message)}
}
. (Join-Path $PSScriptRoot 'Bounded-Logs.ps1')
. (Join-Path $PSScriptRoot 'Capture-Source.ps1')
$diagnosticSession=$null
$diagnosticSessionFile=''
function Log-FileIdentity([string]$Path){
    if(![IO.File]::Exists($Path)){return ''}
    $source=Open-CaptureReadFile $Path
    try{return $source.Identity}finally{$source.Stream.Dispose()}
}
function File-Length([string]$Path){if(Test-Path -LiteralPath $Path -PathType Leaf){return [long](Get-Item -LiteralPath $Path).Length};return 0L}
function Save-DiagnosticSession{if($diagnosticSessionFile -and $diagnosticSession){Save-Json $diagnosticSessionFile $diagnosticSession}}
function Start-DiagnosticMonitor($Receipt){
    $script=Join-Path $Root 'Tool/Client-Diagnostics.ps1'
    if(!(Test-Path -LiteralPath $script -PathType Leaf)){throw 'Missing lifetime diagnostic monitor.'}
    $arguments=@('-NoProfile','-ExecutionPolicy','Bypass','-File',$script,'-Root',$Root,'-ServerRoot',$next,'-RunId',$Receipt.RunId,'-SessionFile',$Receipt.DiagnosticSessionFile)
    $line=($arguments|ForEach-Object{ConvertTo-LocalCandidateArgument ([string]$_)}) -join ' '
    $sessionDirectory=Split-Path -Parent $Receipt.DiagnosticSessionFile
    $statusPath=Join-Path $sessionDirectory 'status.json'
    $logPath=Join-Path $sessionDirectory 'monitor.jsonl'
    # Start in the caller's session and retain the launch handle. The hidden
    # shell launch uses its own console and does not redirect entry-console pipes.
    $process=Start-Process -FilePath $shell -ArgumentList $line -WorkingDirectory $Root -WindowStyle Hidden -PassThru
    $timer=[Diagnostics.Stopwatch]::StartNew()
    $identity=$null
    try{
        [void]$process.Handle
        $monitorId=$process.Id
        $startedUtcTicks=$process.StartTime.ToUniversalTime().Ticks
        # The launch handle owns cleanup while CIM still owes an observed identity.
        $Receipt.DiagnosticMonitorStartup=[pscustomobject]@{ProcessId=$monitorId;ExecutablePath=$shell;StartedUtcTicks=$startedUtcTicks;CommandLine=((ConvertTo-LocalCandidateArgument $shell)+' '+$line)}
        Save-Json $receiptFile $Receipt
        do{
            # A live handle ties the later CIM snapshot to the same PID across retries.
            if(!$identity -and !$process.HasExited){
                $row=$null;$waitReason='CIM has not reported the process path and command line'
                try{$row=Get-CimInstance Win32_Process -Filter ('ProcessId='+$monitorId) -OperationTimeoutSec 2 -ErrorAction Stop}
                catch{$waitReason=$_.Exception.Message}
                if(!$process.HasExited){
                    if($row.ExecutablePath -and !(Same-Path $row.ExecutablePath $shell)){throw "Diagnostic monitor executable path mismatch for PID $monitorId."}
                    if($row.ExecutablePath -and $row.CommandLine){
                        $observed=@(Split-ClientServerCommandLine $row.CommandLine)
                        if($observed.Count -ne ($arguments.Count+1) -or !(Same-Path $observed[0] $shell)){throw "Diagnostic monitor command line mismatch for PID $monitorId."}
                        for($index=0;$index -lt $arguments.Count;$index++){
                            if($observed[$index+1] -cne $arguments[$index]){throw "Diagnostic monitor command line mismatch for PID $monitorId."}
                        }
                        $identity=[pscustomobject]@{ProcessId=$monitorId;ExecutablePath=[string]$row.ExecutablePath;StartedUtcTicks=$startedUtcTicks;CommandLine=[string]$row.CommandLine;ParentProcessId=[int]$row.ParentProcessId}
                    }
                }
            }
            $status=$null
            if($identity){
                $waitReason='verified process has not reported readiness'
                $status=Read-Json $statusPath
            }
            if($process.HasExited){throw "Diagnostic monitor PID $monitorId exited with code $($process.ExitCode) before readiness. See $logPath"}
            if($status){
                if($status.RunId -cne $Receipt.RunId -or $status.ProcessId -ne $monitorId -or $status.StartedUtcTicks -ne $identity.StartedUtcTicks -or !(Same-Path $status.ExecutablePath $identity.ExecutablePath)){throw "Diagnostic monitor readiness identity mismatch. See $statusPath"}
                if($status.State -eq 'Failed'){throw "Diagnostic monitor PID $monitorId reported failure before readiness. See $logPath"}
                if($status.State -eq 'Ready'){
                    $Receipt.DiagnosticMonitor=$identity;$Receipt.DiagnosticMonitorStartup=$null;Save-Json $receiptFile $Receipt
                    Write-Host ('Lifetime diagnostics ready: '+$sessionDirectory)
                    return
                }
            }
            if($timer.Elapsed.TotalSeconds -ge 15){throw "Diagnostic monitor PID $monitorId readiness timed out ($waitReason). See $logPath"}
            Start-Sleep -Milliseconds 100
        }while($true)
    }catch{
        $startupFailure=$_.Exception
        $script:diagnosticStartupDrainIncomplete=$true
        try{
            if(!$process.HasExited){
                Request-DiagnosticStop $Receipt
                if(!$process.WaitForExit($diagnosticDrainTimeoutMilliseconds)){throw [TimeoutException]::new('Diagnostic monitor startup drain timed out; the receipt, stop marker and evidence were preserved.')}
            }
            $script:diagnosticStartupDrainIncomplete=$false
        }catch{
            $causes=[AggregateException]::new([Exception[]]@($startupFailure,$_.Exception))
            throw [InvalidOperationException]::new(($startupFailure.Message+' Monitor cleanup failed: '+$_.Exception.Message),$causes)
        }
        throw
    }finally{$process.Dispose()}
}
function Assert-LocalConsoleLogsAvailable{
    foreach($stream in @('stdout','stderr')){
        $path=Join-Path $runtime ('local-server.'+$stream+'.log')
        Assert-LocalCandidateNoReparse $next $path
        # Probe the same sharing mode as the bounded writer, without creating or changing a log.
        try{$probe=[IO.File]::Open($path,[IO.FileMode]::Open,[IO.FileAccess]::Write,([IO.FileShare]::Read -bor [IO.FileShare]::Delete))}
        catch [IO.FileNotFoundException],[IO.DirectoryNotFoundException]{continue}
        catch{throw [IO.IOException]::new("Cannot open the server $stream log for exclusive writing: $path. "+$_.Exception.GetBaseException().Message,$_.Exception)}
        $probe.Dispose()
    }
}
function Get-DiagnosticSessionPath($Receipt){
    if(!$Receipt -or !$Receipt.DiagnosticSessionFile){return $null}
    if(!(Same-Path $Receipt.ProjectRoot $Root) -or !(Same-Path $Receipt.ServerRoot $next) -or [string]$Receipt.RunId -cnotmatch '^[0-9a-f]{32}$'){throw 'Diagnostic receipt does not belong to this project and run.'}
    $sessionPath=[IO.Path]::GetFullPath([string]$Receipt.DiagnosticSessionFile)
    $expected=Join-Path $runtime ('diagnostics/sessions/'+$Receipt.RunId+'/session.json')
    if(!(Same-Path $sessionPath $expected)){throw 'Diagnostic session path does not match this run.'}
    Assert-LocalCandidateNoReparse $runtime $sessionPath
    return $sessionPath
}
function Request-DiagnosticStop($Receipt){
    $sessionPath=Get-DiagnosticSessionPath $Receipt
    if(!$sessionPath){return}
    $markerPath=Join-Path (Split-Path -Parent $sessionPath) 'stop.request'
    Assert-LocalCandidateNoReparse $runtime $markerPath
    [IO.File]::WriteAllText($markerPath,[DateTime]::UtcNow.ToString('o'),[Text.UTF8Encoding]::new($false))
}
function Wait-DiagnosticStop($Receipt){
    if(!$Receipt){return}
    $launchOnly=!$Receipt.DiagnosticMonitor
    $identity=if($launchOnly){$Receipt.DiagnosticMonitorStartup}else{$Receipt.DiagnosticMonitor}
    if(!$identity){return}
    $sessionPath=Get-DiagnosticSessionPath $Receipt
    if(!$sessionPath){throw 'Diagnostic monitor has no session receipt.'}
    $script=Join-Path $Root 'Tool/Client-Diagnostics.ps1'
    if(!(Same-Path $identity.ExecutablePath $shell) -or $identity.CommandLine -notmatch [regex]::Escape($script) -or $identity.CommandLine -notmatch [regex]::Escape([string]$Receipt.RunId)){throw 'Diagnostic monitor identity does not match this session.'}
    $exitCode=$null
    $process=Get-DiagnosticProcessHandle $identity -LaunchOnly:$launchOnly
    if($process){
        try{
            if(!$process.WaitForExit($diagnosticDrainTimeoutMilliseconds)){throw 'Diagnostic monitor drain timed out; original evidence and stop marker were preserved.'}
            $exitCode=$process.ExitCode
        }finally{$process.Dispose()}
    }
    $statusPath=Join-Path (Split-Path -Parent $sessionPath) 'status.json'
    Assert-LocalCandidateNoReparse $runtime $statusPath
    $status=Read-Json $statusPath
    if(($null -ne $exitCode -and $exitCode -ne 0) -or !$status -or $status.RunId -ne $Receipt.RunId -or $status.ProcessId -ne $identity.ProcessId -or $status.StartedUtcTicks -ne $identity.StartedUtcTicks -or $status.State -ne 'Stopped' -or $status.PendingIncidents -ne 0){
        Recover-InterruptedDiagnostics $Receipt $status $exitCode $sessionPath $identity -LaunchOnly:$launchOnly
    }
}
function Get-DiagnosticProcessHandle($Identity,[switch]$LaunchOnly){
    if(!$Identity){return $null}
    if([int]$Identity.ProcessId -le 0 -or [long]$Identity.StartedUtcTicks -le 0 -or !$Identity.ExecutablePath){throw 'Incomplete process identity prevents diagnostic recovery.'}
    $process=$null
    try{
        if($LaunchOnly){
            # A later invocation may still be unable to query the original launch via CIM.
            try{$process=[Diagnostics.Process]::GetProcessById([int]$Identity.ProcessId)}catch [ArgumentException]{return $null}
            [void]$process.Handle
        }else{
            $rows=@(Get-CimInstance Win32_Process -Filter ('ProcessId='+[int]$Identity.ProcessId) -ErrorAction Stop)
            if(!$rows.Count){return $null}
            try{$process=Get-Process -Id ([int]$Identity.ProcessId) -ErrorAction Stop;[void]$process.Handle}
            catch{
                if(!@(Get-CimInstance Win32_Process -Filter ('ProcessId='+[int]$Identity.ProcessId) -ErrorAction Stop).Count){if($process){$process.Dispose()};return $null}
                throw
            }
        }
        if($process.HasExited -or $process.StartTime.ToUniversalTime().Ticks -ne [long]$Identity.StartedUtcTicks){$process.Dispose();return $null}
        $path=if($LaunchOnly){$process.MainModule.FileName}else{$rows[0].ExecutablePath}
        if(!(Same-Path $path $Identity.ExecutablePath)){throw 'Process path could not be verified for diagnostic recovery.'}
        return $process
    }catch{if($process){$process.Dispose()};throw}
}
function Test-DiagnosticIdentityAlive($Identity,[switch]$LaunchOnly){
    $process=Get-DiagnosticProcessHandle $Identity -LaunchOnly:$LaunchOnly
    if(!$process){return $false}
    try{return $true}finally{$process.Dispose()}
}
function Recover-InterruptedDiagnostics($Receipt,$Status,$ExitCode,[string]$SessionPath,$Identity,[switch]$LaunchOnly){
    # An interrupted observer cannot certify a drain. Preserve its facts and
    # retire only the active receipt after proving all recorded owners exited.
    if(Test-DiagnosticIdentityAlive $Identity -LaunchOnly:$LaunchOnly){throw 'Diagnostic monitor is still running; recovery was cancelled.'}
    $session=Read-Json $SessionPath
    if(!$session -or $session.RunId -cne $Receipt.RunId -or !(Same-Path $session.ProjectRoot $Root) -or !(Same-Path $session.ServerRoot $next)){throw 'Diagnostic session identity mismatch; original receipt was preserved.'}
    if($Status -and ($Status.RunId -cne $Receipt.RunId -or $Status.ProcessId -ne $Identity.ProcessId -or $Status.StartedUtcTicks -ne $Identity.StartedUtcTicks)){throw 'Diagnostic status identity mismatch; original receipt was preserved.'}
    foreach($record in @($Receipt.Server,$Receipt.Launcher,$Receipt.Capture.Process)+@($Receipt.ClientProcesses)+@($Status.Tracked)+@($Status.LivingIdentities)){
        if(Test-DiagnosticIdentityAlive $record){throw ('Recorded project process is still running; diagnostic recovery was cancelled: '+$record.ProcessId)}
    }
    if(@(Find-Servers).Count -or @(Owned-Clients $Receipt).Count){throw 'Project processes are still running; diagnostic recovery was cancelled.'}
    $directory=Split-Path -Parent $SessionPath
    $archive=Join-Path $directory 'interrupted-local-run.json'
    $recoveryPath=Join-Path $directory 'stop-recovery.json'
    Assert-LocalCandidateNoReparse $runtime $receiptFile
    Assert-LocalCandidateNoReparse $runtime $archive
    Assert-LocalCandidateNoReparse $runtime $recoveryPath
    $receiptHash=(Get-FileHash -LiteralPath $receiptFile -Algorithm SHA256 -ErrorAction Stop).Hash
    if(Test-Path -LiteralPath $archive){
        if((Get-FileHash -LiteralPath $archive -Algorithm SHA256 -ErrorAction Stop).Hash -ne $receiptHash){throw 'Interrupted diagnostic receipt archive differs; no evidence was overwritten.'}
    }else{
        $pendingArchive=Join-Path $directory ('.interrupted-receipt-'+[guid]::NewGuid().ToString('N')+'.tmp')
        Assert-LocalCandidateNoReparse $runtime $pendingArchive
        try{
            [IO.File]::Copy((Convert-DiagnosticIOPath $receiptFile),(Convert-DiagnosticIOPath $pendingArchive),$false)
            if((Get-FileHash -LiteralPath $pendingArchive -Algorithm SHA256 -ErrorAction Stop).Hash -ne $receiptHash){throw 'Interrupted diagnostic receipt copy is incomplete.'}
            [IO.File]::Move((Convert-DiagnosticIOPath $pendingArchive),(Convert-DiagnosticIOPath $archive))
        }finally{if([IO.File]::Exists((Convert-DiagnosticIOPath $pendingArchive))){[IO.File]::Delete((Convert-DiagnosticIOPath $pendingArchive))}}
    }
    if((Get-FileHash -LiteralPath $archive -Algorithm SHA256 -ErrorAction Stop).Hash -ne $receiptHash){throw 'Interrupted diagnostic receipt archive is incomplete; active receipt was preserved.'}
    if(Test-Path -LiteralPath $recoveryPath){
        $recovery=Read-Json $recoveryPath
        if(!$recovery -or $recovery.RunId -cne $Receipt.RunId -or $recovery.ReceiptSHA256 -ne $receiptHash -or $recovery.State -ne 'RecoveredAfterMonitorFailure' -or !$recovery.ObservationGap -or $recovery.Drained -ne $false){throw 'Existing diagnostic recovery does not match; active receipt was preserved.'}
    }else{
        Save-Json $recoveryPath ([ordered]@{Schema=1;RunId=$Receipt.RunId;State='RecoveredAfterMonitorFailure';ObservationGap=$true;Drained=$false;RecoveredUtc=[DateTime]::UtcNow.ToString('o');ProcessId=$Identity.ProcessId;StartedUtcTicks=$Identity.StartedUtcTicks;ExitCode=$ExitCode;PreviousState=$(if($Status){$Status.State}else{'Unavailable'});ReceiptSHA256=$receiptHash;ArchivedReceipt=$archive;SessionFile=$SessionPath;Reason='The observer exited without a valid completed drain; original status, logs and incidents are unchanged.'})
    }
    Write-Warning ('旧诊断监视已异常结束，原始记录已保留；此会话未确认正常排空。恢复记录：'+$recoveryPath)
}
function Read-Json([string]$Path){
    $stream=$null;$reader=$null
    if([IO.File]::Exists((Convert-DiagnosticIOPath $Path))){
        try{$stream=[IO.FileStream]::new((Convert-DiagnosticIOPath $Path),'Open','Read',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete));$reader=[IO.StreamReader]::new($stream,[Text.UTF8Encoding]::new($false,$true));return ($reader.ReadToEnd()|ConvertFrom-Json)}
        catch{Write-Warning ('Ignored invalid metadata: '+$Path+'; '+$_.Exception.Message)}
        finally{if($reader){$reader.Dispose()}elseif($stream){$stream.Dispose()}}
    };return $null
}
function Save-Json([string]$Path,$Value){
    $full=[IO.Path]::GetFullPath($Path);$prefix=$next.TrimEnd('\','/')+'\'
    if($full.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)){
        $relative=$full.Substring($prefix.Length).Replace('\','/')
        if($relative -eq 'runtime/local-run.json' -or $relative -match '^runtime/(logs/captures|diagnostics/sessions)/[0-9a-f]{32}/[^/]+\.json$'){
            $protected=@();if($diagnosticSessionFile){$protected+=@($diagnosticSessionFile,(Join-Path (Split-Path -Parent $diagnosticSessionFile) 'status.json'))}
            Write-BoundedMetadataJson $next $full $Value 12 $protected;return
        }
    }
    [void][IO.Directory]::CreateDirectory((Convert-DiagnosticIOPath (Split-Path -Parent $Path)))
    $tmp=Join-Path (Split-Path -Parent $Path) ('.entry-'+[guid]::NewGuid().ToString('N')+'.tmp')
    try{[IO.File]::WriteAllText((Convert-DiagnosticIOPath $tmp),($Value|ConvertTo-Json -Depth 12),[Text.UTF8Encoding]::new($false));Move-DiagnosticAtomicFile $tmp $Path}
    finally{if([IO.File]::Exists((Convert-DiagnosticIOPath $tmp))){[IO.File]::Delete((Convert-DiagnosticIOPath $tmp))}}
}
function Same-Path([string]$A,[string]$B){return $A -and $B -and [string]::Equals([IO.Path]::GetFullPath($A),[IO.Path]::GetFullPath($B),[StringComparison]::OrdinalIgnoreCase)}
function Process-Identity([int]$ProcessId){
    try{
        $p=Get-Process -Id $ProcessId -ErrorAction Stop
        $c=Get-CimInstance Win32_Process -Filter ('ProcessId='+$ProcessId) -ErrorAction Stop
        if($p.HasExited -or !$c -or !$c.ExecutablePath){return $null}
        return [pscustomobject]@{ProcessId=$ProcessId;ExecutablePath=[string]$c.ExecutablePath;StartedUtcTicks=$p.StartTime.ToUniversalTime().Ticks;CommandLine=[string]$c.CommandLine;ParentProcessId=[int]$c.ParentProcessId}
    }catch{return $null}
}
function Match-Identity($Identity){
    if(!$Identity){return $null};$live=Process-Identity ([int]$Identity.ProcessId)
    if($live -and (Same-Path $live.ExecutablePath $Identity.ExecutablePath) -and $live.StartedUtcTicks -eq [long]$Identity.StartedUtcTicks){return $live};return $null
}
function Is-Server($p){
    if(!$p -or !(Same-Path $p.ExecutablePath $dotnet)){return $false}
    # Both positional DLL and --root must be full, exact arguments.
    # Windows accepts both separators, including mixed paths from direct Host starts.
    $commandLine=([string]$p.CommandLine).Replace('/','\')
    return $commandLine -match ('(?:^|\s)"?'+[regex]::Escape($hostFile)+'"?(?=\s|$)') -and $commandLine -match ('(?:^|\s)--root\s+"?'+[regex]::Escape($next)+'"?(?=\s|$)')
}
function Get-RunInputsDigest {
    # Hash effective file inputs, including custom resource paths and environment
    # overrides. Never include mutable player databases or diagnostic output.
    $paths=@((Join-Path $next 'config/server.json'),(Join-Path $next 'config/local.json'))
    foreach($key in @(@('Resources','Pvf'),@('Resources','ClientProfile'),@('Gameplay','ChannelScript'))){
        $path=Resolve-StartupPath ([string](Get-RuntimeValue $next $key[0] $key[1])) $next
        if($path){$paths+=$path;if($key[1] -eq 'Pvf'){$paths+=(Join-Path (Split-Path -Parent $path) 'sk.dat')}}
    }
    $client=Resolve-StartupPath ([string](Get-RuntimeValue $next 'Gameplay' 'ClientDirectory')) $next
    if($client){$paths+=(Join-Path $client 'Script.pvf')}
    $records=@($paths | Sort-Object -Unique | ForEach-Object {
        [pscustomobject]@{Path=$_;SHA256=$(if([IO.File]::Exists($_)){(Get-LocalCandidateFileHash $_)}else{'<MISSING>'})}
    })
    $environment=@(Get-ChildItem Env: | Where-Object {$_.Name -like 'SERVE100_NEXT_*'} | Sort-Object Name | ForEach-Object {[ordered]@{Name=$_.Name;Value=$_.Value}})
    $bytes=[Text.Encoding]::UTF8.GetBytes(([ordered]@{Files=$records;Environment=$environment}|ConvertTo-Json -Depth 8 -Compress))
    $hash=[Security.Cryptography.SHA256]::Create()
    try{return [BitConverter]::ToString($hash.ComputeHash($bytes)).Replace('-','')}finally{$hash.Dispose()}
}
function Get-ReusableReadyServer {
    if($StoppedDataBackup){return $null}
    $saved=Read-Json $receiptFile;$ready=Read-Json $readyFile
    if(!$saved -or !$ready -or !$saved.RuntimeInputsDigest -or !$saved.Server){return $null}
    if(!(Same-Path $saved.ProjectRoot $Root) -or !(Same-Path $saved.ServerRoot $next) -or
        $ready.RunId -ne $saved.RunId -or $ready.ProcessId -ne $saved.Server.ProcessId -or
        $ready.StartedUtcTicks -ne $saved.Server.StartedUtcTicks -or !(Same-Path $ready.HostPath $hostFile) -or
        $ready.GamePort -ne 10019 -or $ready.ChannelPort -ne 7001){return $null}
    if(!(Is-Server (Match-Identity $saved.Server)) -or !(Match-Identity $saved.DiagnosticMonitor)){return $null}
    if($ready.HostSha256 -ne (Get-FileHash -LiteralPath $hostFile).Hash){return $null}
    $sessionPath=Get-DiagnosticSessionPath $saved
    $status=Read-Json (Join-Path (Split-Path -Parent $sessionPath) 'status.json')
    if(!$status -or $status.State -ne 'Ready' -or $status.RunId -ne $saved.RunId -or $status.ProcessId -ne $saved.DiagnosticMonitor.ProcessId){return $null}
    $configuredClient=Resolve-StartupPath ([string](Get-RuntimeValue $next 'Gameplay' 'ClientDirectory')) $next
    if(!$configuredClient -or !(Same-Path $configuredClient $saved.ClientDirectory) -or
        ($ClientDirectory -and !(Same-Path $configuredClient $ClientDirectory))){return $null}
    if(!(Test-LocalServerBuildReusable $Root (Read-Json (Join-Path $runtime 'installed-source.json')))){return $null}
    if((Get-RunInputsDigest) -ne $saved.RuntimeInputsDigest){return $null}
    return $saved
}
function Find-Servers{
    $found=@{}
    $ready=Read-Json $readyFile
    if($ready -and (Same-Path $ready.HostPath $hostFile)){
        $p=Process-Identity ([int]$ready.ProcessId)
        if((Is-Server $p) -and $p.StartedUtcTicks -eq [long]$ready.StartedUtcTicks){$found[$p.ProcessId]=$p}
    }
    foreach($c in @(Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'")){
        # Filter the already-read full image and Host/root arguments before
        # opening handles and querying every unrelated dotnet identity again.
        # A matching snapshot still requires the bound live identity below.
        if(!(Is-Server $c)){continue}
        $p=Process-Identity ([int]$c.ProcessId)
        if(Is-Server $p){$found[$p.ProcessId]=$p}
    }
    return @($found.Values)
}
function Stop-Verified($Identity){
    $live=Match-Identity $Identity
    if(!$live){return}
    $p=Get-Process -Id $live.ProcessId -ErrorAction Stop
    [void]$p.CloseMainWindow()
    if(!$p.WaitForExit(1500)){
        if(Match-Identity $Identity){Stop-Process -Id $live.ProcessId -Force -ErrorAction Stop}
        if(!$p.WaitForExit(10000)){throw ('Process did not exit: '+$live.ProcessId)}
    }
}
function Owned-Clients($Receipt){
    if($ServerOnly){return @()}
    $found=@{};$parents=@{}
    $configuration=Read-Json (Join-Path $next 'config/local.json')
    $clientBoundary=if($configuration -and $configuration.Gameplay.ClientDirectory){[IO.Path]::GetFullPath([string]$configuration.Gameplay.ClientDirectory).TrimEnd('\')+'\'}else{''}
    if($Receipt -and (Same-Path $Receipt.ProjectRoot $Root) -and (Same-Path $Receipt.ServerRoot $next)){
        foreach($identity in @($Receipt.ClientProcesses)){
            $p=Match-Identity $identity
            if($clientBoundary -and (Same-Path $Receipt.ClientDirectory $configuration.Gameplay.ClientDirectory) -and $identity.ExecutablePath -and $identity.ExecutablePath.StartsWith($clientBoundary,[StringComparison]::OrdinalIgnoreCase) -and ([IO.Path]::GetFileName($identity.ExecutablePath) -in @('DNF.exe','DNF100Launcher.exe','DNF100ResourceLauncher.exe','GameLoader.exe','TP3Helper.exe','Noop.exe'))){
                if($p){$found[$p.ProcessId]=$p}
                # Native DNF replaces its bootstrap with a child. Retain the
                # exited parent's identity, bounded by any later PID reuse.
                $reused=if(!$p){Process-Identity ([int]$identity.ProcessId)}else{$null}
                $parents[[int]$identity.ProcessId]=@{Start=[long]$identity.StartedUtcTicks;End=$(if($reused){[long]$reused.StartedUtcTicks}else{[long]::MaxValue})}
            }
        }
    }
    # Recover this bridge's launcher after an interrupted startup, without using process names alone.
    $all=@(Get-CimInstance Win32_Process)
    foreach($c in $all){
        if($c.Name -in @('DNF100Launcher.exe','DNF100ResourceLauncher.exe') -and $c.CommandLine -match ('(?:^|\s)--project\s+"?'+[regex]::Escape($bridge)+'"?(?=\s|$)')){
            $p=Process-Identity ([int]$c.ProcessId)
            $expectedLauncher=if($c.Name -eq 'DNF100ResourceLauncher.exe' -and $configuration){Get-ClientResourceLauncherPath -ClientRoot $configuration.Gameplay.ClientDirectory}elseif($configuration){$configuration.Gameplay.Launcher}else{''}
            if($p -and $expectedLauncher -and (Same-Path $p.ExecutablePath $expectedLauncher)){$found[$p.ProcessId]=$p;$parents[$p.ProcessId]=@{Start=[long]$p.StartedUtcTicks;End=[long]::MaxValue}}
        }
    }
    for($depth=0;$depth -lt 5;$depth++){
        foreach($c in $all){
            if($parents.ContainsKey([int]$c.ParentProcessId) -and $c.Name -in @('DNF.exe','DNF100Launcher.exe','GameLoader.exe','TP3Helper.exe','Noop.exe')){
                $p=Process-Identity ([int]$c.ProcessId)
                $parent=$parents[[int]$c.ParentProcessId]
                if($p -and $clientBoundary -and $p.ExecutablePath.StartsWith($clientBoundary,[StringComparison]::OrdinalIgnoreCase) -and $p.StartedUtcTicks -ge $parent.Start -and $p.StartedUtcTicks -lt $parent.End){$found[$p.ProcessId]=$p;$parents[$p.ProcessId]=@{Start=[long]$p.StartedUtcTicks;End=[long]::MaxValue}}
            }
        }
    }
    return @($found.Values)
}
function Merge-ClientHistory($Existing,$Live){
    $history=@{}
    foreach($item in @($Existing)+@($Live)){if($item){$history[([string]$item.ProcessId+':'+$item.StartedUtcTicks)]=$item}}
    return @($history.Values)
}
function Is-CaptureWindow($p){
    if(!$p -or !(Same-Path $p.ExecutablePath $shell)){return $false}
    $captureScript=Join-Path $Root 'Tool/Capture-Frames.ps1'
    return $p.CommandLine -match ('(?:^|\s)-File\s+"?'+[regex]::Escape($captureScript)+'"?(?=\s|$)') -and
        $p.CommandLine -match '(?:^|\s)-Mode\s+Watch(?=\s|$)' -and
        $p.CommandLine -match ('(?:^|\s)-Root\s+"?'+[regex]::Escape($Root)+'"?(?=\s|$)') -and
        $p.CommandLine -match ('(?:^|\s)-ServerRoot\s+"?'+[regex]::Escape($next)+'"?(?=\s|$)') -and
        $p.CommandLine -match '(?:^|\s)-CaptureId\s+[0-9a-f]{32}(?=\s|$)'
}
function Stop-CaptureWindows{
    foreach($candidate in @(Get-CimInstance Win32_Process -Filter "Name='powershell.exe'")){
        $identity=Process-Identity ([int]$candidate.ProcessId)
        if(!(Is-CaptureWindow $identity)){continue}
        $id=[regex]::Match($identity.CommandLine,'(?:^|\s)-CaptureId\s+([0-9a-f]{32})(?=\s|$)').Groups[1].Value
        $directory=Join-Path $runtime ('logs/captures/'+$id)
        if(Test-Path -LiteralPath (Join-Path $directory 'session.json')){
            [IO.File]::WriteAllText((Join-Path $directory 'stop.request'),[DateTime]::UtcNow.ToString('o'),[Text.UTF8Encoding]::new($false))
        }
        $process=Get-Process -Id $identity.ProcessId -ErrorAction SilentlyContinue
        if($process -and !$process.WaitForExit(5000)){Stop-Verified $identity}
    }
}
function Start-CaptureWindow($Receipt,[long]$StartOffset,[string]$StartFileIdentity){
    $id=[guid]::NewGuid().ToString('N')
    $directory=Join-Path $runtime ('logs/captures/'+$id)
    [void][IO.Directory]::CreateDirectory($directory)
    Save-Json (Join-Path $directory 'session.json') ([ordered]@{Schema=1;Id=$id;StartedUtc=[DateTime]::UtcNow.ToString('o');ProjectRoot=$Root;ServerRoot=$next;Server=$Receipt.Server;FramePath=(Get-FramePath $next);StartOffset=$StartOffset;StartFileIdentity=$StartFileIdentity})
    $arguments=@('-NoProfile','-ExecutionPolicy','Bypass','-File',(Join-Path $Root 'Tool/Capture-Frames.ps1'),'-Mode','Watch','-Root',$Root,'-ServerRoot',$next,'-CaptureId',$id)
    $argumentLine=($arguments|ForEach-Object{if($_ -match '^[-a-zA-Z0-9]+$'){[string]$_}else{ConvertTo-LocalCandidateArgument ([string]$_)}}) -join ' '
    # Like the server, the viewer must survive the invoking shell's process job.
    # The user-facing capture window is intentional; automation stays hidden.
    $captureStartup=New-CimInstance -ClassName Win32_ProcessStartup -ClientOnly -Property @{ShowWindow=[uint16]$(if($NonInteractive){0}else{1})}
    $captureCommand=(ConvertTo-LocalCandidateArgument $shell)+' '+$argumentLine
    $created=Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{CommandLine=$captureCommand;CurrentDirectory=$Root;ProcessStartupInformation=$captureStartup}
    if($created.ReturnValue -ne 0){throw ('Capture window creation failed (code='+$created.ReturnValue+').')}
    $process=Get-Process -Id ([int]$created.ProcessId) -ErrorAction Stop
    $identity=Process-Identity $process.Id
    if(!(Is-CaptureWindow $identity)){throw 'Could not identify the capture window process.'}
    $Receipt.Capture=[ordered]@{Id=$id;Directory=$directory;Process=$identity;FrameLog=(Get-FramePath $next);PacketLog=(Join-Path $directory 'packets.log');ErrorLog=(Join-Path $directory 'viewer.log')}
    Save-Json $receiptFile $Receipt
    $deadline=[DateTime]::UtcNow.AddSeconds(10)
    do{
        $status=Read-Json (Join-Path $directory 'status.json')
        if($status -and $status.Id -ceq $id -and $status.ProcessId -eq $process.Id -and $status.State -eq 'Ready'){break}
        if($process.HasExited -or ($status -and $status.State -eq 'Failed')){throw ('Capture window failed. See '+(Join-Path $directory 'viewer.log'))}
        if([DateTime]::UtcNow -ge $deadline){throw ('Capture window readiness timed out. See '+(Join-Path $directory 'viewer.log'))}
        Start-Sleep -Milliseconds 100
    }while($true)
    Write-Host ('抓包已就绪；完整帧日志：'+$Receipt.Capture.FrameLog)
    Write-Host ('本次抓包显示日志：'+$Receipt.Capture.PacketLog)
}
function Get-ProvedServerHandle($Identity){
    if(!$Identity){return $null}
    if([int]$Identity.ProcessId -le 0 -or [long]$Identity.StartedUtcTicks -le 0 -or !$Identity.ExecutablePath){throw 'Incomplete server identity prevents shutdown verification.'}
    $rows=@(Get-CimInstance Win32_Process -Filter ('ProcessId='+[int]$Identity.ProcessId) -ErrorAction Stop)
    if(!$rows.Count){return $null}
    $process=$null
    try{
        try{$process=Get-Process -Id ([int]$Identity.ProcessId) -ErrorAction Stop;[void]$process.Handle}
        catch{
            if(!@(Get-CimInstance Win32_Process -Filter ('ProcessId='+[int]$Identity.ProcessId) -ErrorAction Stop).Count){return $null}
            throw
        }
        if($process.HasExited -or $process.StartTime.ToUniversalTime().Ticks -ne [long]$Identity.StartedUtcTicks){$process.Dispose();return $null}
        if(!$rows[0].ExecutablePath -or !(Same-Path $rows[0].ExecutablePath $Identity.ExecutablePath)){throw 'Server executable path could not be verified before shutdown.'}
        if($rows[0].CommandLine -cne $Identity.CommandLine){throw 'Server command line changed during process verification.'}
        return $process
    }catch{if($process){$process.Dispose()};throw}
}
function Assert-LocalGamePortsAvailable([int[]]$Ports=@(7001,10019)){
    foreach($port in $Ports){
        $probe=[Net.Sockets.Socket]::new([Net.Sockets.AddressFamily]::InterNetwork,[Net.Sockets.SocketType]::Stream,[Net.Sockets.ProtocolType]::Tcp)
        try{
            $probe.ExclusiveAddressUse=$true
            try{$probe.Bind([Net.IPEndPoint]::new([Net.IPAddress]::Loopback,$port))}
            catch{
                $owners=''
                try{
                    foreach($ownerId in @(Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction Stop | Select-Object -ExpandProperty OwningProcess -Unique)){
                        $owner=Get-CimInstance Win32_Process -Filter ('ProcessId='+$ownerId)
                        $owners+=(' PID='+$ownerId+'，程序='+$owner.ExecutablePath+'；')
                    }
                }catch{} # Binding failure remains authoritative if ownership details are unavailable.
                throw ('本地游戏端口 127.0.0.1:'+ $port +' 已被占用。'+$owners+'请先在占用服务端所属目录运行 stop-server.bat 或“一键关闭.bat”，再启动本地编译版。')
            }
        }finally{$probe.Dispose()}
    }
}
function Stop-Local{
    $serverExitFailures=[Collections.Generic.List[string]]::new()
    $receipt=Read-Json $receiptFile
    Request-DiagnosticStop $receipt
    $owned=@(Owned-Clients $receipt)
    foreach($p in @($owned|Sort-Object @{Expression={if([IO.Path]::GetFileName($_.ExecutablePath) -eq 'DNF100Launcher.exe'){1}else{0}}})){Stop-Verified $p}
    $servers=@(Find-Servers)
    if($servers.Count){
        $serverHandles=@{}
        try{
        foreach($identity in $servers){
            $handle=Get-ProvedServerHandle $identity
            if($handle){$serverHandles[$identity.ProcessId]=$handle}
        }
        & $dotnet $hostFile --request-stop --root $next | Out-Host
        if($LASTEXITCODE -ne 0){throw 'Server stop request failed; existing artifacts were preserved.'}
        foreach($identity in $servers){
            $p=$serverHandles[$identity.ProcessId]
            $forced=$false
            if($p -and !$p.WaitForExit(25000)){
                $forced=$true
                $live=Match-Identity $identity
                if(Is-Server $live){Write-Warning 'Server shutdown timed out; ending the verified project process.';Stop-Verified $identity}
            }
            if($p -and !$forced -and $p.HasExited -and $p.ExitCode -ne 0){
                $serverExitFailures.Add(('Server PID='+$identity.ProcessId+' exited with code '+$p.ExitCode+' during shutdown.'))
            }
        }
        }finally{foreach($handle in $serverHandles.Values){$handle.Dispose()}}
    }
    if(@(Find-Servers).Count){throw 'The project server is still running; startup was cancelled.'}
    Stop-CaptureWindows
    Wait-DiagnosticStop $receipt
    if($serverExitFailures.Count){throw (($serverExitFailures -join ' ')+' Runtime logs and the receipt were preserved.')}
    if(Test-Path -LiteralPath $receiptFile){Remove-Item -LiteralPath $receiptFile -Force}
    Write-Host ('Closed this project: client processes='+$owned.Count+'; server processes='+$servers.Count)
}
function Prepare-LocalConfig{
    return (Get-StartupClientConfig -Root $Root -ClientDirectory $ClientDirectory -ServerOnly:$ServerOnly -NonInteractive:$NonInteractive -PrepareRuntimeInputs -ForceClientToolsBuild:($Mode -eq 'BuildRun'))
}
Push-Location -LiteralPath $Root
try{
    . (Join-Path $Root 'Tool/Build-LocalCandidate.ps1') -Root $Root
    . (Join-Path $PSScriptRoot 'Client-Selection.ps1')
    . (Join-Path $PSScriptRoot 'Runtime-Config.ps1')
    . (Join-Path $Root 'ClientTools/Resource-Launcher.ps1')
    if($SyncOrigin){
        . (Join-Path $Root 'Tool/Sync-Origin.ps1')
        if($OriginPlan){Assert-OriginReportPath $Root $OriginPlan; $originSyncReceipt=$OriginPlan}
    }
    Assert-LocalCandidateNoReparse $Root $next
    Assert-LocalCandidateNoReparse $next $runtime
    if($ProgressFile){
        $progressDirectory=[IO.Path]::GetFullPath((Join-Path $Root 'Work/LocalRun/progress'))
        $ProgressFile=[IO.Path]::GetFullPath($ProgressFile)
        if(!([IO.Path]::GetDirectoryName($ProgressFile).Equals($progressDirectory,[StringComparison]::OrdinalIgnoreCase)) -or [IO.Path]::GetFileName($ProgressFile) -notmatch '^[0-9a-f]{32}\.json$'){throw 'Invalid startup progress path.'}
        Assert-LocalCandidateNoReparse $Root $ProgressFile
        $progressReady=$true
        Set-LocalRunProgress 5 '检查启动环境' '检查目录和本项目启动锁'
    }
    # Shared start/stop lock prevents double clicks from starting competing sessions.
    $lockDirectory=Join-Path $Root 'Work/LocalRun'
    [void][IO.Directory]::CreateDirectory($lockDirectory)
    $lockKey=[BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($next.ToLowerInvariant()))).Replace('-','')
    $lifecycleLock=[IO.File]::Open((Join-Path $lockDirectory ($lockKey+'.lock')),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    if($Mode -eq 'Status'){
        $servers=@(Find-Servers);$clients=@(Owned-Clients (Read-Json $receiptFile))
        Write-Host ('Project status: server processes='+$servers.Count+'; client processes='+$clients.Count);exit 0
    }
    # Interactive daily entries open the UI; its NonInteractive handoff runs
    # the existing start pipeline directly and must not close its own window.
    $openLauncherUI=!$ServerOnly -and !$NonInteractive -and $Mode -in @('Start','BuildRun')
    if(!$ServerOnly -and ($Mode -eq 'Stop' -or $openLauncherUI)){Stop-LauncherUI $Root}
    if($originSyncReceipt){
        $pendingPlan=Read-LauncherUIJson $originSyncReceipt
        if(!$pendingPlan -or $pendingPlan.State -ne 'Ready' -or !$pendingPlan.Checked){throw '请先检查更新并查看提交列表。'}
        Set-OriginProgress $originSyncReceipt 'Ready' '关闭旧游戏会话'
    }
    $reuseCheckTimer=[Diagnostics.Stopwatch]::StartNew()
    $reusableReceipt=if($PreferExistingServer){Get-ReusableReadyServer}else{$null}
    if($reusableReceipt){
        $reusingServer=$true;$buildReused=$true;$startupSeconds=0;$preparationSeconds=[Math]::Round($preparationTimer.Elapsed.TotalSeconds,2);$buildCheckSeconds=[Math]::Round($reuseCheckTimer.Elapsed.TotalSeconds,2)
        Set-LocalRunProgress 95 '复用已就绪的服务端' '版本、资源、配置与进程身份一致，仅启动客户端'
    }else{
        Set-LocalRunProgress 10 '关闭旧会话' '正在保存数据并等待旧服务退出'
        Stop-Local
    }
    if($Mode -eq 'Stop'){Set-LocalRunProgress 100 '本地服务端已关闭' '' 'Complete';exit 0}
    if($openLauncherUI){
        Start-LauncherUI $Root $Mode $ClientDirectory ([bool]$NoCapture) $ReadyTimeoutSeconds $StoppedDataBackup
        exit 0
    }
    # The matching game launcher requires these fixed loopback endpoints. Server-only
    # runs may configure other/ephemeral ports and retain the Host's own validation.
    if(!$reusingServer){
    if(!$ServerOnly){Assert-LocalGamePortsAvailable}
    if($SyncOrigin){
        . (Join-Path $Root 'Tool/Sync-Origin.ps1')
        $originSyncReceipt=Invoke-OriginSourceSync $Root $OriginPlan
        # Refresh helpers from the fetched source; the lifecycle lock stays held.
        . (Join-Path $Root 'Tool/Build-LocalCandidate.ps1') -Root $Root
        . (Join-Path $Root 'Tool/Client-Selection.ps1')
        . (Join-Path $Root 'Tool/Runtime-Config.ps1')
        . (Join-Path $Root 'ClientTools/Resource-Launcher.ps1')
        Set-OriginProgress $originSyncReceipt 'Building' '编译登录器'
        [void](Get-LauncherUIPackage $Root -Force)
    }
    Set-LocalRunProgress 15 '检查运行日志' '核对服务端日志写入权限和占用状态'
    Assert-LocalConsoleLogsAvailable
    [Serve100.Infrastructure.Diagnostics.BoundedLogFile]::MaintainRuntimeHistory($next,(Get-FramePath $next),[string[]](Get-BoundedProtectedPaths $next))
    $stoppedBackupProof=if($StoppedDataBackup){Assert-LocalCandidateStoppedDataBackup $Root $StoppedDataBackup}
    if($stoppedBackupProof -and $stoppedBackupProof.Phase -cne 'Active'){
        throw 'The reviewed MySQL backup belongs to a closed writer gate. Complete activation before starting the Host.'
    }
    if(!$isolated){
        if($originSyncReceipt){Set-OriginProgress $originSyncReceipt 'Building' '准备资源与编译客户端工具'}
        Set-LocalRunProgress 20 '准备配置和客户端工具' '首次启动可能需要编译配套工具'
        $clientInfo=Prepare-LocalConfig
        Set-LocalRunProgress 30 '检查运行资源' '检查 PVF 和运行所需文件'
        & $shell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Root 'Tool/Check-Resources.ps1') -Root $Root -FrameworkRoot $next
        if($LASTEXITCODE -ne 0){throw 'Resource check failed.'}
        Set-LocalRunProgress 40 '检查服务端版本' '核对源码与已安装产物，判断是否需要编译'
        $installed=Read-Json (Join-Path $runtime 'installed-source.json')
        $buildCheckTimer=[Diagnostics.Stopwatch]::StartNew()
        $reuse=Test-LocalServerBuildReusable $Root $installed
        $buildCheckTimer.Stop();$buildCheckSeconds=[Math]::Round($buildCheckTimer.Elapsed.TotalSeconds,2)
        if(!$reuse){
            if($originSyncReceipt){Set-OriginProgress $originSyncReceipt 'Building' '编译服务端'}
            Set-LocalRunProgress 45 '编译并部署服务端' '正在编译并部署；优先使用本机依赖缓存，仅缺少依赖时需要联网下载'
            $buildArguments=@('-NoProfile','-ExecutionPolicy','Bypass','-File',(Join-Path $Root 'Tool/Build-LocalCandidate.ps1'),'-Root',$Root)
            if($stoppedBackupProof){$buildArguments+=@('-ExpectedSourceDigest',$stoppedBackupProof.SourceDigest)}
            & $shell @buildArguments
            if($LASTEXITCODE -ne 0){throw 'Candidate build failed; no server was started.'}
        }else{
            $buildReused=$true
            Set-LocalRunProgress 65 '复用已编译的服务端' '服务端源码、构建配置及产物校验一致，跳过编译'
            Write-Host 'Current server source matches the verified installed build; reusing artifacts.'
        }
    }else{$clientInfo=$null}
    if($originSyncReceipt){Set-OriginProgress $originSyncReceipt 'Starting' '启动服务端，等待就绪'}
    Set-LocalRunProgress 70 '准备启动服务端' '服务端产物已准备，检查运行配置'
    if(!(Test-Path -LiteralPath $hostFile)){throw 'Missing server host artifact.'}
    # Config preparation and a requested build must not invalidate the frozen
    # backup. The lifecycle lock remains held before the Host can open its DB.
    if($StoppedDataBackup){
        $stoppedBackupProof=Assert-LocalCandidateStoppedDataBackup $Root $StoppedDataBackup $stoppedBackupProof
    }
    [void][IO.Directory]::CreateDirectory($runtime)
    $framePath=Get-FramePath $next
    $captureStartOffset=0L;$captureStartFileIdentity=''
    if([IO.File]::Exists($framePath)){
        $captureSource=Open-CaptureReadFile $framePath
        try{$captureStartOffset=$captureSource.Length;$captureStartFileIdentity=$captureSource.Identity}
        finally{$captureSource.Stream.Dispose()}
    }
    $runId=[guid]::NewGuid().ToString('N')
    $sessionDir=Join-Path $runtime ('diagnostics/sessions/'+$runId)
    Assert-LocalCandidateNoReparse $runtime $sessionDir
    [void][IO.Directory]::CreateDirectory($sessionDir)
    Assert-LocalCandidateNoReparse $runtime $sessionDir
    $diagnosticSessionFile=Join-Path $sessionDir 'session.json'
    $launcherLog=Join-Path $bridge 'runtime/logs/client-launcher-latest.log'
    $launcherArchives=@()
    if(Test-Path -LiteralPath $launcherLog -PathType Leaf){
        $archive=Join-Path $sessionDir 'archived-launcher-before-start.log'
        Write-BoundedMetadataText $next $archive ([IO.File]::ReadAllText($launcherLog,[Text.UTF8Encoding]::new($false,$true))) $false @($diagnosticSessionFile)
        $launcherArchives=@([ordered]@{Path=$archive;Kind='PreviousRunArchive';CreatedUtc=[DateTime]::UtcNow.ToString('o')})
    }
    $installed=Read-Json (Join-Path $runtime 'installed-source.json')
    $buildIdentity=Read-Json (Join-Path $next 'artifacts/build/identity.json')
    $sessionSourceCommit=$null
    if((Test-Path -LiteralPath (Join-Path $Root '.git')) -and (Get-Command git -CommandType Application -ErrorAction SilentlyContinue)){
        $gitHead=(& git -C $Root rev-parse HEAD 2>$null)
        if($LASTEXITCODE -eq 0 -and $gitHead){$sessionSourceCommit=[string]$gitHead}
    }
    $diagnosticSession=[ordered]@{Schema=1;ProjectRoot=$Root;ServerRoot=$next;RunId=$runId;StartUtc=[DateTime]::UtcNow.ToString('o');ClientDirectory=$(if($ServerOnly){Resolve-StartupPath ([string](Get-RuntimeValue $next 'Gameplay' 'ClientDirectory')) $next}else{$clientInfo.Client});Server=$null;Launcher=$null;ClientProcesses=@();
        SourceCommit=$sessionSourceCommit;SourceDigest=$installed.SourceDigest;BuildId=$buildIdentity.BuildId;
        FrameLogPath=$framePath;FrameStartOffset=$captureStartOffset;FrameStartFileIdentity=$captureStartFileIdentity;StandardOutPath=(Join-Path $runtime 'local-server.stdout.log');StandardOutStartOffset=(File-Length (Join-Path $runtime 'local-server.stdout.log'));StandardOutStartFileIdentity=(Log-FileIdentity (Join-Path $runtime 'local-server.stdout.log'));
        StandardErrPath=(Join-Path $runtime 'local-server.stderr.log');StandardErrStartOffset=(File-Length (Join-Path $runtime 'local-server.stderr.log'));StandardErrStartFileIdentity=(Log-FileIdentity (Join-Path $runtime 'local-server.stderr.log'));
        ServerEventsPath=(Join-Path $runtime ('logs/server/'+$runId+'/events.jsonl'));ServerEventsStartOffset=0;
        ClientMonitorLogPath=(Join-Path $sessionDir 'monitor.jsonl');ClientMonitorStartOffset=0;LauncherLogPath=$launcherLog;LauncherLogStartOffset=0;LauncherLogSnapshots=$launcherArchives;Capture=$null}
    Save-DiagnosticSession
    $receipt=[ordered]@{RuntimeInputsDigest=(Get-RunInputsDigest);Schema=2;ProjectRoot=$Root;ServerRoot=$next;RunId=$runId;Server=$null;ClientDirectory=$diagnosticSession.ClientDirectory;ClientProcesses=@();DiagnosticSessionFile=$diagnosticSessionFile;DiagnosticMonitor=$null}
    Save-Json $receiptFile $receipt
    $attemptStarted=$true
    Set-LocalRunProgress 75 '启动诊断服务' '等待诊断服务就绪'
    Start-DiagnosticMonitor $receipt
    Set-LocalRunProgress 80 '创建服务端进程' '正在启动本地服务端'
    # WMI creates a detached process with no inherited entry-console pipes.
    # The Host owns the bounded console log files.
    # WMI does not inherit a process-scoped database variable. Forward only the
    # effective runtime reference and essential host settings, never the test or
    # maintenance environment wholesale. No credential goes in argv or receipts.
    $startupOptions=@{ShowWindow=[uint16]0}
    $storageSettings=Get-LocalStorageSettings $next
    $reference=$storageSettings['Storage:MySql:ConnectionStringEnvironmentVariable']
    if($storageSettings['Storage:Provider'] -ieq 'MySql' -and $reference -cmatch '\A[A-Za-z0-9_]+\z' -and [Environment]::GetEnvironmentVariable($reference)){
        $keep=@('SystemRoot','WINDIR','SystemDrive','ComSpec','PATH','PATHEXT','TEMP','TMP','USERPROFILE','LOCALAPPDATA','APPDATA','ProgramData',
            'ProgramFiles','ProgramFiles(x86)','ProgramW6432','PROCESSOR_ARCHITECTURE','NUMBER_OF_PROCESSORS','DOTNET_ROOT','DOTNET_ROOT_X64',$reference)
        $startupOptions.EnvironmentVariables=[string[]]@(Get-ChildItem Env: | Where-Object {
            $_.Name -in $keep -or $_.Name -like 'SERVE100_NEXT_*'
        } | Sort-Object Name | ForEach-Object {$_.Name+'='+$_.Value})
    }
    $startup=New-CimInstance -ClassName Win32_ProcessStartup -ClientOnly -Property $startupOptions
    if($next.Contains('%') -or $dotnet.Contains('%')){throw 'Percent characters are unsupported in the server launch path.'}
    $storageArgument=''
    if($stoppedBackupProof){
        $storageArgument=' --expected-storage '+$stoppedBackupProof.DatabaseId.ToString('D')+' '+$stoppedBackupProof.WriterGeneration.ToString([Globalization.CultureInfo]::InvariantCulture)
    }
    $command='"'+(Join-Path $env:SystemRoot 'System32/cmd.exe')+'" /d /v:off /s /c ""'+$dotnet+'" "'+$hostFile+'" --root "'+$next+'" --run-id '+$runId+' --bounded-console'+$storageArgument+' 1>NUL 2>NUL"'
    $created=Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{CommandLine=$command;CurrentDirectory=$next;ProcessStartupInformation=$startup}
    if($created.ReturnValue -ne 0){throw ('Server process creation failed: '+$created.ReturnValue)}
    $spawnDeadline=[DateTime]::UtcNow.AddSeconds(10)
    $identity=$null
    do{
        foreach($child in @(Get-CimInstance Win32_Process -Filter ('ParentProcessId='+$created.ProcessId))){
            $live=Process-Identity ([int]$child.ProcessId)
            if(Is-Server $live){
                $server=Get-ProvedServerHandle $live
                if($server){$identity=$live;break}
            }
        }
        if($server){break}
        Start-Sleep -Milliseconds 100
    }while([DateTime]::UtcNow -lt $spawnDeadline)
    if(!$server){throw ('The server process could not be identified or exited before identification. See '+(Join-Path $runtime 'local-server.stderr.log'))}
    $attemptStarted=$true
    $identity|Add-Member HostPath $hostFile
    $identity|Add-Member HostSHA256 ((Get-FileHash -LiteralPath $hostFile).Hash)
    $identity|Add-Member BuildId $buildIdentity.BuildId
    $receipt.Server=$identity;$diagnosticSession.Server=$identity;Save-DiagnosticSession
    Save-Json $receiptFile $receipt
    Set-LocalRunProgress 85 '等待服务端初始化' ('进程已启动，等待资源加载与就绪确认；最长 '+$ReadyTimeoutSeconds+' 秒')
    $deadline=[DateTime]::UtcNow.AddSeconds($ReadyTimeoutSeconds)
    do{
        $ready=Read-Json $readyFile
        if($ready -and $ready.RunId -eq $runId -and $ready.ProcessId -eq $server.Id -and $ready.StartedUtcTicks -eq $identity.StartedUtcTicks -and (Same-Path $ready.HostPath $hostFile) -and $ready.HostSHA256 -eq (Get-FileHash -LiteralPath $hostFile).Hash){break}
        if($server.HasExited){throw ('Server exited with code '+$server.ExitCode+' before readiness. See '+(Join-Path $runtime 'local-server.stderr.log'))}
        if([DateTime]::UtcNow -gt $deadline){throw ('Server readiness timed out after '+$ReadyTimeoutSeconds+' seconds. See '+(Join-Path $runtime 'local-server.stderr.log'))}
        Start-Sleep -Milliseconds 200
    }while($true)
    Set-LocalRunProgress 95 '本地服务端已就绪' '就绪信息已核验，正在完成启动流程'
    Write-Host ('Server ready. PID='+$server.Id)
    if($originSyncReceipt){Set-OriginProgress $originSyncReceipt 'Starting' '服务端已就绪，启动游戏'}
    if(!$NoCapture){Start-CaptureWindow $receipt $captureStartOffset $captureStartFileIdentity}
    else{Write-Host 'Capture window disabled; complete server frame logging remains enabled.'}
    if($receipt.Capture){$diagnosticSession.Capture=[ordered]@{PacketLogPath=$receipt.Capture.PacketLog;ViewerLogPath=$receipt.Capture.ErrorLog;StatusPath=(Join-Path $receipt.Capture.Directory 'status.json')};Save-DiagnosticSession}
    }else{
        $receipt=$reusableReceipt
        $diagnosticSessionFile=Get-DiagnosticSessionPath $receipt
        $diagnosticSession=Read-Json $diagnosticSessionFile
        if(@(Owned-Clients $receipt | Where-Object {[IO.Path]::GetFileName($_.ExecutablePath) -ieq 'DNF.exe'}).Count){
            Set-LocalRunProgress 100 '游戏已经运行' '已保留当前服务端和游戏会话' 'Complete'
            exit 0
        }
        $clientInfo=Get-StartupClientConfig -Root $Root -ClientDirectory $ClientDirectory -NonInteractive -ReadOnly
        if((Get-RunInputsDigest) -ne $receipt.RuntimeInputsDigest){throw '客户端配置发生变化，请先关闭服务端后重新启动。现有服务端已保留。'}
        if(!(Is-Server (Match-Identity $receipt.Server))){throw '原服务端已退出，请重试启动。'}
    }
    if(!$ServerOnly){
        Set-LocalRunProgress 98 '启动游戏' '服务端已就绪，等待客户端资源兼容准备完成'
        $prepared=@(& $dotnet $hostFile --prepare-client --root $next)
        if($LASTEXITCODE -ne 0){throw 'Client launch preparation failed.'}
        $receipt.ClientDirectory=$clientInfo.Client
        . (Join-Path $Root 'ClientTools/Resource-Launcher.ps1')
        $resourceLauncher=Get-ClientResourceLauncher -ClientRoot $clientInfo.Client -DelegateLauncher $clientInfo.Launcher -Project $bridge
        $clientLaunchStarted=[DateTime]::UtcNow.Ticks
        $launcher=Start-Process -FilePath $resourceLauncher.Path -ArgumentList $resourceLauncher.Arguments -WorkingDirectory $clientInfo.Client -WindowStyle Hidden -PassThru
        $launcherIdentity=Process-Identity $launcher.Id
        if(!$launcherIdentity){throw 'Could not identify the client launcher.'}
        $receipt.ClientProcesses=@($launcherIdentity);$diagnosticSession.Launcher=$launcherIdentity;$diagnosticSession.ClientProcesses=$receipt.ClientProcesses;Save-DiagnosticSession;Save-Json $receiptFile $receipt
        $deadline=[DateTime]::UtcNow.AddSeconds(210)
        $liveClients=@()
        $resourceReady=$false
        do{
            $liveClients=@(Owned-Clients ([pscustomobject]$receipt))
            $receipt.ClientProcesses=@(Merge-ClientHistory $receipt.ClientProcesses $liveClients);$diagnosticSession.ClientProcesses=$receipt.ClientProcesses;Save-DiagnosticSession;Save-Json $receiptFile $receipt
            if($launcher.HasExited){
                if($launcher.ExitCode -ne 0){throw ('Resource compatibility launcher failed; see '+(Join-Path $bridge 'runtime/logs/texture-path-latest.log'))}
                if(@($liveClients|Where-Object{[IO.Path]::GetFileName($_.ExecutablePath) -eq 'DNF.exe'}).Count){$resourceReady=$true;break}
                throw 'The resource launcher completed without a live owned game process.'
            }
            Start-Sleep -Milliseconds 300
        }while([DateTime]::UtcNow -lt $deadline)
        if(!$resourceReady){throw ('Resource compatibility did not complete before the startup deadline; see '+(Join-Path $bridge 'runtime/logs/texture-path-latest.log'))}
        Write-Host 'Client resource path compatibility installed. UI verification remains manual.'
        $quickTestRoot=Join-Path $Root 'runtime/plugins/QuickTest100'
        if(Test-Path -LiteralPath (Join-Path $quickTestRoot 'current.json') -PathType Leaf){
            try{
                . (Join-Path $Root 'ClientTools/QuickTest-Plugin.ps1')
                Invoke-QuickTestPlugin -PluginRoot $quickTestRoot -ClientRoot $clientInfo.Client -ResourceLog (Join-Path $bridge 'runtime/logs/texture-path-latest.log') -StartedAfterUtcTicks $clientLaunchStarted
            }catch{
                Write-Warning ('QuickTest auto-load failed; game and server remain running: '+$_.Exception.Message)
                exit 2
            }
        }
    }
    if($originSyncReceipt){
        $syncResult=Read-LauncherUIJson $originSyncReceipt
        $syncResult.State='Started';$syncResult.Stage='更新与启动完成';$syncResult.Detail=''
        Write-LauncherUIJson $originSyncReceipt $syncResult
    }
    Set-LocalRunProgress 100 '启动完成' '' 'Complete'
    exit 0
}catch [OperationCanceledException]{
    Set-LocalRunProgress $progressPercent $progressStage $_.Exception.Message 'Cancelled'
    Write-Host $_.Exception.Message
    exit 0
}catch{
    Set-LocalRunProgress $progressPercent $progressStage $_.Exception.Message 'Failed'
    [Console]::Error.WriteLine($_.Exception.Message)
    if($originSyncReceipt){
        $syncFailure=$_.Exception.ToString()
        try{
            $syncResult=Read-LauncherUIJson $originSyncReceipt
            $syncResult.State='StartupFailed';$syncResult.Stage='同步或启动失败';$syncResult.Error=$syncFailure
            Write-LauncherUIJson $originSyncReceipt $syncResult
        }catch{[Console]::Error.WriteLine('Sync receipt: '+$_.Exception.Message)}
    }
    if($diagnosticSessionFile){
        try{
            $incidentPath=Join-Path (Split-Path -Parent $diagnosticSessionFile) ('startup-failure-'+[guid]::NewGuid().ToString('N')+'.json')
            Save-Json $incidentPath ([ordered]@{Schema=1;Id=[guid]::NewGuid().ToString('N');RunId=$diagnosticSession.RunId;TimeUtc=[DateTime]::UtcNow.ToString('o');Classification='STARTUP_FAILURE';Reason=$_.Exception.ToString();RootCause='UNKNOWN';Process=$receipt.Server;Artifacts=@()})
            & (Join-Path $Root 'Tool/New-DiagnosticBundle.ps1') -SessionFile $diagnosticSessionFile -IncidentFile $incidentPath -OutputDirectory (Join-Path (Split-Path -Parent $diagnosticSessionFile) ('bundles/'+[IO.Path]::GetFileNameWithoutExtension($incidentPath))) | Out-Host
        }catch{[Console]::Error.WriteLine('Startup diagnostic bundle failed: '+$_.Exception.ToString())}
    }
    # Close only identities created by this attempt, never a name-based process set.
    if($reusingServer -and $receipt -and $launcherIdentity){try{foreach($ownedClient in @(Owned-Clients $receipt)){Stop-Verified $ownedClient}}catch{[Console]::Error.WriteLine('Client cleanup: '+$_.Exception.Message)}}
    if($attemptStarted -and $lifecycleLock -and !$diagnosticStartupDrainIncomplete){try{Stop-Local}catch{[Console]::Error.WriteLine('Cleanup: '+$_.Exception.Message)}}
    exit 1
}finally{if($server){$server.Dispose()};if($lifecycleLock){$lifecycleLock.Dispose()};Pop-Location}
