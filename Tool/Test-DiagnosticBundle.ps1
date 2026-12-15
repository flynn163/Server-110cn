[CmdletBinding()]
param([string]$Root='')
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
[AppContext]::SetSwitch('Switch.System.IO.UseLegacyPathHandling',$false)
[AppContext]::SetSwitch('Switch.System.IO.BlockLongPaths',$false)
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Management/Microsoft.PowerShell.Management.psd1')
. (Join-Path $PSScriptRoot 'Test-ReparseFixture.ps1')
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
$Root=[IO.Path]::GetFullPath($Root).TrimEnd('\','/')
. (Join-Path $PSScriptRoot 'Capture-Source.ps1')
$testUtf8=[Text.UTF8Encoding]::new($false,$true)
$testPowerShell=[IO.Path]::GetFullPath((Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'))
$testDirectory=Join-Path $Root ('Work/DiagnosticBundleTests/'+[Guid]::NewGuid().ToString('N'))
$testServer=Join-Path $testDirectory 'server'
$testRunId=[Guid]::NewGuid().ToString('N')
$testSessionDirectory=Join-Path $testServer ('runtime/diagnostics/sessions/'+$testRunId)
$testSessionPath=Join-Path $testSessionDirectory 'session.json'
$testLogs=Join-Path $testServer 'runtime/logs'
$testChecks=[Collections.Generic.List[string]]::new()
$testChildren=[Collections.Generic.List[object]]::new()
$testClock=[Diagnostics.Stopwatch]::StartNew();$testFailure=$null;$testMaximumWorkingSet=0L

function Get-TestIOPath([string]$Path){
    $Path=$Path.Replace('/','\')
    if($Path.StartsWith('\\?\',[StringComparison]::Ordinal)){return $Path}
    if($Path.StartsWith('\\',[StringComparison]::Ordinal)){return '\\?\UNC\'+$Path.Substring(2)}
    return '\\?\'+$Path
}
function Get-TestNormalPath([string]$Path){
    if($Path.StartsWith('\\?\UNC\',[StringComparison]::OrdinalIgnoreCase)){return '\\'+$Path.Substring(8)}
    if($Path.StartsWith('\\?\',[StringComparison]::Ordinal)){return $Path.Substring(4)}
    return $Path
}
function Get-TestSHA256([string]$Path){
    $stream=$null;$hash=$null
    try{
        $stream=[IO.FileStream]::new((Get-TestIOPath $Path),'Open','Read',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete),131072)
        $hash=[Security.Cryptography.SHA256]::Create()
        return ([BitConverter]::ToString($hash.ComputeHash($stream))).Replace('-','')
    }finally{if($stream){$stream.Dispose()};if($hash){$hash.Dispose()}}
}

function Assert-Test([bool]$Condition,[string]$Message){if(!$Condition){throw $Message};$testChecks.Add($Message)}
function Write-Test([string]$Path,[string]$Text){
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName((Get-TestIOPath $Path)))|Out-Null
    [IO.File]::WriteAllText((Get-TestIOPath $Path),$Text,$testUtf8)
}
function Read-Test([string]$Path){return ([IO.File]::ReadAllText((Get-TestIOPath $Path),$testUtf8)|ConvertFrom-Json)}
function Test-Budget{
    if($testClock.Elapsed.TotalSeconds -gt 100){throw 'Synthetic bundle tests exceeded their 100-second deadline.'}
    $working=(Get-Process -Id $PID).WorkingSet64
    foreach($item in $testChildren){if(!$item.Process.HasExited){$item.Process.Refresh();$working+=$item.Process.WorkingSet64}}
    $script:testMaximumWorkingSet=[Math]::Max($testMaximumWorkingSet,$working)
    if($working -gt 450MB){throw 'Synthetic bundle tests exceeded their 450-MiB working-set budget.'}
}
function Save-TestChildOutput($Child){
    if($Child.OutputSaved){return}
    if(!$Child.OutputTask.Wait(5000) -or !$Child.ErrorTask.Wait(5000)){throw 'Exited helper output did not reach EOF within its capture deadline.'}
    $output=$Child.OutputTask.GetAwaiter().GetResult();$errorText=$Child.ErrorTask.GetAwaiter().GetResult()
    [IO.File]::WriteAllText((Get-TestIOPath $Child.OutputFile),$output,$testUtf8)
    [IO.File]::WriteAllText((Get-TestIOPath $Child.ErrorFile),$errorText,$testUtf8)
    $Child.OutputSaved=$true
}
function Invoke-TestBundle([string]$Incident,[string]$Output,[long]$Budget=64MB,[bool]$Dump=$false,[long]$AutoCopy=128MB){
    $index=$testChildren.Count
    $stdout=Join-Path $testDirectory ('child-'+$index+'.stdout.txt');$stderr=Join-Path $testDirectory ('child-'+$index+'.stderr.txt')
    $entry=Join-Path $PSScriptRoot 'New-DiagnosticBundle.ps1'
    $start=[Diagnostics.ProcessStartInfo]::new();$start.FileName=$testPowerShell
    $start.Arguments='-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "'+$entry+'" -SessionFile "'+$testSessionPath+'" -IncidentFile "'+$Incident+'" -OutputDirectory "'+$Output+'" -LogBudgetBytes '+$Budget+' -AutoCopyDumpBytes '+$AutoCopy
    if($Dump){$start.Arguments+=' -IncludeDump'}
    $start.UseShellExecute=$false;$start.CreateNoWindow=$true;$start.WindowStyle=[Diagnostics.ProcessWindowStyle]::Hidden
    $start.RedirectStandardOutput=$true;$start.RedirectStandardError=$true
    $start.StandardOutputEncoding=$testUtf8;$start.StandardErrorEncoding=$testUtf8
    $process=[Diagnostics.Process]::new();$process.StartInfo=$start
    if(!$process.Start()){throw 'Cannot launch the isolated Windows PowerShell bundle helper.'}
    # Drain both pipes concurrently; audited files are only written after EOF.
    $outputTask=$process.StandardOutput.ReadToEndAsync();$errorTask=$process.StandardError.ReadToEndAsync()
    $null=$process.Handle
    $startedTicks=$process.StartTime.ToUniversalTime().Ticks
    # Early Windows module enumeration can return just the system loader (ntdll).
    # Retry that transient result within the same deadline, never accepting it as the helper.
    $loaderPath=[IO.Path]::Combine([Environment]::SystemDirectory,'ntdll.dll')
    $identityDeadline=[DateTime]::UtcNow.AddSeconds(3)
    while(!$process.HasExited){
        $process.Refresh()
        $image=$process.MainModule.FileName
        if($process.StartTime.ToUniversalTime().Ticks -ne $startedTicks){
            throw 'Synthetic test helper start time changed.'
        }
        if($image -and ![string]::Equals($image,$loaderPath,[StringComparison]::OrdinalIgnoreCase)){
            if(![string]::Equals([IO.Path]::GetFullPath($image),$testPowerShell,[StringComparison]::OrdinalIgnoreCase)){
                throw ('Unexpected synthetic test helper executable: '+$image)
            }
            break
        }
        if([DateTime]::UtcNow -ge $identityDeadline){throw 'Synthetic test helper image path remained unavailable.'}
        Start-Sleep -Milliseconds 25
    }
    $child=@{Process=$process;ProcessId=$process.Id;Path=$testPowerShell;StartedUtcTicks=$startedTicks;OutputTask=$outputTask;ErrorTask=$errorTask;OutputFile=$stdout;ErrorFile=$stderr;OutputSaved=$false}
    $testChildren.Add($child)
    $deadline=[DateTime]::UtcNow.AddSeconds(35)
    while(!$process.HasExited -and [DateTime]::UtcNow -lt $deadline){Test-Budget;Start-Sleep -Milliseconds 100}
    if(!$process.HasExited){throw 'A synthetic bundle helper did not finish within 35 seconds.'}
    $process.WaitForExit();Save-TestChildOutput $child
    return @{ExitCode=$process.ExitCode;Output=$Output;Error=[IO.File]::ReadAllText((Get-TestIOPath $stderr),$testUtf8)}
}
function New-TestIncident([object[]]$Artifacts=@()){
    $id=[Guid]::NewGuid().ToString('N')
    $path=Join-Path $testSessionDirectory ('exit-'+$id+'.json')
    $incident=[ordered]@{Schema=1;Id=$id;TimeUtc=[DateTime]::UtcNow.ToString('o');ProcessId=987654;ExecutablePath=(Join-Path $testDirectory 'client/DNF.exe');StartedUtcTicks=638956800000000000L;ExitCode=-1073741819;Kind='ABNORMAL_EXIT';Reason='SYNTHETIC_FIXTURE';Artifacts=$Artifacts;MissingEvidence=@();Modules=@(@{Name='fixture.dll';RVA='0x1234';Identity='SYNTHETIC_ONLY'})}
    Write-Test $path ($incident|ConvertTo-Json -Depth 8)
    return @{Id=$id;Path=$path;Output=(Join-Path $testSessionDirectory ('bundles/'+$id+'/retained-analysis-'+('P'*64)))}
}
function Get-TestEntry($Manifest,[string]$Kind){return @($Manifest.Entries|Where-Object{$_.Kind -eq $Kind})[0]}

try{
    if(!(Test-Path -LiteralPath $testPowerShell -PathType Leaf)){throw 'Windows PowerShell 5 executable is unavailable.'}
    [IO.Directory]::CreateDirectory((Get-TestIOPath $testSessionDirectory))|Out-Null
    $hostPath=Join-Path $testServer 'artifacts/fake-host.dll'
    Write-Test $hostPath 'SYNTHETIC_DLL_IDENTITY_ONLY'
    $frames=Join-Path $testLogs 'frames.jsonl';$old='{"Fixture":"PRE_SESSION_MUST_BE_SKIPPED"}'+"`n"
    Write-Test $frames ($old+'{"Fixture":"CURRENT_RECORD","PlainBodyHex":"001122334455"}'+"`n"+'{BROKEN_JSON}'+"`n"+'{"Incomplete":"'+[char]0x4E2D)
    $splitTail=[IO.File]::ReadAllBytes((Get-TestIOPath $frames))
    [IO.File]::WriteAllBytes((Get-TestIOPath $frames),[byte[]]$splitTail[0..($splitTail.Length-2)])
    $stdout=Join-Path $testServer ('runtime/extended-path-fixture/'+('L'*100)+'/'+('M'*100)+'/server.stdout.log');Write-Test $stdout ("BEFORE_STDOUT`nCURRENT_STDOUT`n")
    $stderr=Join-Path $testServer 'runtime/server.stderr.log';Write-Test $stderr ("BEFORE_STDERR`nCURRENT_STDERR`n")
    $events=Join-Path $testLogs ('server/'+$testRunId+'/events.jsonl');Write-Test $events "{`"Fixture`":`"SERVER_EVENT`"}`n"
    $serverRun=Join-Path (Split-Path -Parent $events) 'run.json';Write-Test $serverRun ('{"Schema":1,"RunId":"'+$testRunId+'","Fixture":"CURRENT_SERVER_RUN"}')
    $serverFatal=Join-Path (Split-Path -Parent $events) 'fatal-fixture.json';Write-Test $serverFatal ('{"Schema":1,"RunId":"'+$testRunId+'","Fixture":"CURRENT_SERVER_FATAL"}')
    $otherRun=Join-Path $testLogs ('server/'+[Guid]::NewGuid().ToString('N')+'/fatal-foreign.json');Write-Test $otherRun '{"Fixture":"OTHER_RUN_MUST_NOT_COPY"}'
    $monitor=Join-Path $testSessionDirectory 'monitor.jsonl';Write-Test $monitor "{`"Fixture`":`"CLIENT_MONITOR`"}`n"
    $launcher=Join-Path $testLogs 'launcher.log';Write-Test $launcher "CURRENT_LAUNCHER`n"
    $archive=Join-Path $testSessionDirectory 'archived-launcher-before-start.log';Write-Test $archive "PREVIOUS_RUN_LAUNCHER`n"
    $session=[ordered]@{
        Schema=1;ProjectRoot=$Root;ServerRoot=$testServer;RunId=$testRunId;StartUtc=[DateTime]::UtcNow.ToString('o');ClientDirectory=(Join-Path $testDirectory 'client');
        Server=@{ProcessId=987655;ExecutablePath='SYNTHETIC';StartedUtcTicks=638956800000000000L;HostPath=$hostPath;HostSHA256=(Get-TestSHA256 $hostPath);BuildId='SYNTHETIC_BUILD'};
        Launcher=@{ProcessId=987656;ExecutablePath='SYNTHETIC';StartedUtcTicks=638956800000000000L};
        FrameLogPath=$frames;FrameStartOffset=$testUtf8.GetByteCount($old);StandardOutPath=$stdout;StandardOutStartOffset=$testUtf8.GetByteCount("BEFORE_STDOUT`n");StandardErrPath=$stderr;StandardErrStartOffset=$testUtf8.GetByteCount("BEFORE_STDERR`n");
        ServerEventsPath=$events;ServerEventsStartOffset=0;ClientMonitorLogPath=$monitor;ClientMonitorStartOffset=0;LauncherLogPath=$launcher;LauncherLogStartOffset=0;
        LauncherLogSnapshots=@(@{Path=$archive;Kind='PreviousRunArchive'});
        SecretConfiguration=@{Password='SECRET_SESSION_CONFIG_MUST_NOT_COPY'}
    }
    foreach($pair in @(@{Path=$frames;Field='FrameStartFileIdentity'},@{Path=$stdout;Field='StandardOutStartFileIdentity'},@{Path=$stderr;Field='StandardErrStartFileIdentity'})){
        $source=Open-CaptureReadFile (Get-TestIOPath $pair.Path)
        try{$session[$pair.Field]=$source.Identity}finally{$source.Stream.Dispose()}
    }
    Write-Test $testSessionPath ($session|ConvertTo-Json -Depth 8)
    $dump=Join-Path $testSessionDirectory 'incidents/fixture.dmp';Write-Test $dump 'SYNTHETIC_DUMP_NOT_REAL_MEMORY'
    $cra=Join-Path $testSessionDirectory 'incidents/CrashDNF-fixture.cra';Write-Test $cra 'SYNTHETIC_NATIVE_CRASH_REPORT'
    $event=Join-Path $testSessionDirectory 'incidents/event.xml';Write-Test $event '<Event><Fixture>EXACT_PID_PATH_TIME_FIXTURE</Fixture></Event>'
    $analysis=Join-Path $testSessionDirectory 'incidents/analysis.json';Write-Test $analysis '{"RootCause":"UNKNOWN","ExceptionModule":"fixture.dll","RVA":"0x1234"}'
    $nativeBug=Join-Path $testDirectory 'client/BugTrace.log';$nativeLag=Join-Path $testDirectory 'client/LagLog.txt'
    Write-Test $nativeBug '';Write-Test $nativeLag 'SYNTHETIC_LAG_CONTEXT'
    [IO.File]::WriteAllBytes((Get-TestIOPath $nativeBug),[byte[]]@(255,254,129,0,10,0,65,0))
    $nativeSnapshot=Join-Path $testSessionDirectory 'incidents/native-bug.log'
    [IO.File]::Copy((Get-TestIOPath $nativeBug),(Get-TestIOPath $nativeSnapshot),$false)
    $artifacts=@(
        @{Kind='MiniDump';Path=$dump;CreatedUtc=[DateTime]::UtcNow.ToString('o');SHA256=(Get-TestSHA256 $dump)},
        @{Kind='NativeCrashReport';Path=$cra;CreatedUtc=[DateTime]::UtcNow.ToString('o')},
        @{Kind='WindowsApplicationEventXml';Path=$event;CreatedUtc=[DateTime]::UtcNow.ToString('o')},
        @{Kind='MiniDumpAnalysis';Path=$analysis;CreatedUtc=[DateTime]::UtcNow.ToString('o')},
        @{Kind='NativeClientLog';Path=$nativeSnapshot;SourcePath=$nativeBug;CreatedUtc=[DateTime]::UtcNow.ToString('o');Association='OLDER_CONTEXT_NOT_CURRENT_CAUSE';SourceEncoding='UNKNOWN';Window='SESSION_APPEND_BYTES';StartOffset=0L;EndOffset=8L;RequestedEndOffset=8L;ExcludedBaselinePrefixBytes=0L;BaselineLength=0L;SessionBaselineLength=0L;AppendVerification='FULL_BASELINE_BYTES';ParserState='REPORTED_EXCEPTION_UNVERIFIED';ParserOmittedBytes=0L;SourceTimestampReliable=$false;RewrittenExistingPath=$false;CompleteWithinWindow=$true;SourceChanged=$false;ReportedException=@{ExceptionCode='0xC0000005';ExceptionAddress='0x1234';ReportedTime='SYNTHETIC_OLD_TIME'}},
        @{Kind='NativeClientLog';Path=$nativeLag;SourcePath=$nativeLag;CreatedUtc=[DateTime]::UtcNow.ToString('o');Association='TIME_WINDOW_CANDIDATE';SourceEncoding='UNKNOWN_RAW_BYTES';Window='SESSION_APPEND_BYTES';BaselineLength=0;StartOffset=0;EndOffset=100;CompleteWithinWindow=$false;OmittedTailBytes=3;SourceChanged=$true}
    )
    $first=New-TestIncident $artifacts;$result=Invoke-TestBundle $first.Path $first.Output 64MB $false 1
    Assert-Test ($result.ExitCode -eq 0) ('First incident produces a bundle; '+$result.Error)
    $manifest=Read-Test (Join-Path $first.Output 'manifest.json');$summary=Read-Test (Join-Path $first.Output 'summary.json')
    $frameEntry=Get-TestEntry $manifest 'Frames'
    $frameText=[IO.File]::ReadAllText((Get-TestIOPath (Join-Path $first.Output $frameEntry.ArtifactPath)),[Text.UTF8Encoding]::new($false,$false))
    Assert-Test (!$frameText.Contains('PRE_SESSION_MUST_BE_SKIPPED') -and $frameText.Contains('CURRENT_RECORD')) 'Frame snapshot uses the recorded session start offset'
    Assert-Test ($frameEntry.ValidJsonRecords -eq 1 -and $frameEntry.InvalidJsonRecords -eq 1 -and $frameEntry.IncompleteTailBytes -gt 0 -and !$frameEntry.Complete) 'Bad complete JSON and an incomplete UTF-8/JSON tail are retained and reported separately'
    Assert-Test ($frameEntry.CapturedEndOffset-$frameEntry.CapturedStartOffset -eq $frameEntry.CapturedBytes) 'Manifest reports the exact captured byte interval'
    Assert-Test ($frameEntry.CapturedBytes -eq ([IO.FileInfo]::new((Get-TestIOPath $frames))).Length-$session.FrameStartOffset) 'Partial UTF-8 bytes are retained without replacement or truncation'
    Assert-Test ($frameEntry.SHA256 -eq (Get-TestSHA256 (Join-Path $first.Output $frameEntry.ArtifactPath))) 'Captured frame hash matches its bytes'
    foreach($pair in @(@{Kind='ServerStdout';Old='BEFORE_STDOUT';Current='CURRENT_STDOUT'},@{Kind='ServerStderr';Old='BEFORE_STDERR';Current='CURRENT_STDERR'})){
        $entry=Get-TestEntry $manifest $pair.Kind;$text=[IO.File]::ReadAllText((Get-TestIOPath (Join-Path $first.Output $entry.ArtifactPath)),$testUtf8)
        Assert-Test (!$text.Contains($pair.Old) -and $text.Contains($pair.Current)) ($pair.Kind+' excludes earlier-run bytes')
    }
    Assert-Test ((Get-TestEntry $manifest 'LauncherSnapshot').Context -eq 'PreviousRunArchive') 'Archived launcher bytes are labelled as previous-run evidence'
    Assert-Test ((Get-TestEntry $manifest 'ServerRun').Complete -and (Get-TestEntry $manifest 'ServerFatal').Complete) 'Current-run metadata and emergency JSON documents are validated even without a trailing newline'
    Assert-Test ($stdout.Length -gt 260 -and (Get-TestEntry $manifest 'ServerStdout').Complete -and (Join-Path $first.Output 'metadata-hashes.json').Length -gt 260) 'Long source and bundle paths use Windows extended IO without shortening the fixture'
    Assert-Test ((Get-TestEntry $manifest 'WindowsApplicationEventXml').Complete -and (Get-TestEntry $manifest 'MiniDumpAnalysis').Complete) 'Event XML and dump-analysis JSON remain valid evidence at long destination paths'
    $nativeEntry=Get-TestEntry $manifest 'NativeClientLog'
    Assert-Test ($nativeEntry.Complete -and $nativeEntry.Status -eq 'NativeTextReference' -and $nativeEntry.SHA256 -eq (Get-TestSHA256 $nativeBug) -and $nativeEntry.SHA256 -eq (Get-TestSHA256 (Join-Path $first.Output $nativeEntry.ArtifactPath))) 'Native BugTrace bytes with unknown non-UTF8 encoding are preserved without JSON or line claims'
    Assert-Test ($nativeEntry.OriginalSourcePath -eq $nativeBug -and $nativeEntry.Association -eq 'OLDER_CONTEXT_NOT_CURRENT_CAUSE' -and $summary.ReportedNativeExceptions[0].ReportedException.ExceptionCode -eq '0xC0000005' -and $summary.RootCause -eq 'UNKNOWN') 'Native reported locations retain original provenance and older-context classification without assigning a root cause'
    Assert-Test ($nativeEntry.OriginalSourceRecheck.State -eq 'ExistsNoReparse' -and $nativeEntry.OriginalSourceRecheck.Scope -eq 'CURRENT_PATH_METADATA_ONLY') 'Existing native origins are rechecked for links without reading original contents'
    $nativeWindow=$nativeEntry.OriginalSourceWindow
    Assert-Test ($nativeWindow.RequestedEndOffset -eq 8 -and $nativeWindow.ExcludedBaselinePrefixBytes -eq 0 -and $nativeWindow.SessionBaselineLength -eq 0 -and $nativeWindow.AppendVerification -eq 'FULL_BASELINE_BYTES' -and $nativeWindow.ParserState -eq 'REPORTED_EXCEPTION_UNVERIFIED' -and $nativeWindow.ParserOmittedBytes -eq 0 -and $nativeWindow.SourceTimestampReliable -eq $false -and $nativeWindow.RewrittenExistingPath -eq $false) 'All native window, baseline, parser and uncertainty fields survive the manifest mapping'
    Assert-Test (@($manifest.Entries|Where-Object{$_.Kind -eq 'NativeClientLog'}).Count -eq 2) 'The exact BugTrace and LagLog native whitelist is collected'
    $lagEntry=@($manifest.Entries|Where-Object{$_.Kind -eq 'NativeClientLog'})[1]
    Assert-Test ($lagEntry.SnapshotBytesComplete -and !$lagEntry.Complete -and $lagEntry.Status -eq 'NativeTextReferenceIncomplete' -and $lagEntry.OriginalSourceWindow.OmittedTailBytes -eq 3 -and $lagEntry.OriginalSourceWindow.SourceChanged) 'A complete copied native snapshot does not conceal an incomplete or changed original source window'
    Assert-Test ($lagEntry.OriginalSourceWindow.RequestedEndOffset -eq 100 -and $lagEntry.OriginalSourceWindow.AppendVerification -eq 'NOT_RECORDED' -and $lagEntry.OriginalSourceWindow.ParserState -eq 'NOT_RECORDED' -and $null -eq $lagEntry.OriginalSourceWindow.ParserOmittedBytes -and $null -eq $lagEntry.OriginalSourceWindow.SourceTimestampReliable) 'Older native receipts retain unknown fields instead of inventing parser or timestamp verification'
    Assert-Test (@($manifest.Entries|Where-Object{$_.SourcePath -eq $otherRun}).Count -eq 0) 'Other server RunIds are never scanned or packaged'
    $dumpEntry=Get-TestEntry $manifest 'MiniDump'
    Assert-Test ($dumpEntry.Status -eq 'Referenced' -and $dumpEntry.Complete -and !$dumpEntry.Portable -and !$dumpEntry.ArtifactPath -and $dumpEntry.ReferenceReason -and $dumpEntry.SHA256 -eq (Get-TestSHA256 $dump)) 'A dump above the automatic copy budget uses an explicit full source reference, hash and retention warning'
    Assert-Test ($summary.RootCause -eq 'UNKNOWN' -and $summary.CollectIncomplete -and $summary.MissingEvidence.Count -gt 0) 'Incomplete evidence and missing symbols do not claim a located root cause'
    Assert-Test ((Read-Test (Join-Path $first.Output 'session.json')).PSObject.Properties.Name -notcontains 'SecretConfiguration') 'Session export uses a whitelist rather than raw configuration'
    $sealedHash=(Get-TestSHA256 (Join-Path $first.Output 'manifest.json'))
    $second=New-TestIncident $artifacts;$result=Invoke-TestBundle $second.Path $second.Output
    Assert-Test ($result.ExitCode -eq 0 -and $first.Output -ne $second.Output -and [IO.Directory]::Exists((Get-TestIOPath $first.Output))) 'Two incidents create independent retained directories'
    $portableManifest=Read-Test (Join-Path $second.Output 'manifest.json');$portableDump=Get-TestEntry $portableManifest 'MiniDump'
    Assert-Test ($portableDump.Complete -and $portableDump.Portable -and $portableDump.ArtifactPath -and (Get-TestSHA256 (Join-Path $second.Output $portableDump.ArtifactPath)) -eq $dumpEntry.SHA256) 'A small dump is automatically preserved as a complete portable copy'
    [IO.File]::Delete((Get-TestIOPath $dump))
    Assert-Test ((Get-TestSHA256 (Join-Path $second.Output $portableDump.ArtifactPath)) -eq $dumpEntry.SHA256) 'The preserved small dump remains analyzable after its synthetic external source is removed'
    Write-Test $dump 'SYNTHETIC_DUMP_NOT_REAL_MEMORY'
    $explicit=New-TestIncident $artifacts;$result=Invoke-TestBundle $explicit.Path $explicit.Output 64MB $true 1
    $explicitDump=Get-TestEntry (Read-Test (Join-Path $explicit.Output 'manifest.json')) 'MiniDump'
    Assert-Test ($result.ExitCode -eq 0 -and $explicitDump.Portable -and $explicitDump.Complete -and $explicitDump.SHA256 -eq $dumpEntry.SHA256) 'IncludeDump overrides the automatic copy budget and preserves the complete hash'
    $repeat=Invoke-TestBundle $first.Path $first.Output
    Assert-Test ($repeat.ExitCode -ne 0 -and (Get-TestSHA256 (Join-Path $first.Output 'manifest.json')) -eq $sealedHash) 'An existing incident bundle is never overwritten'
    Assert-Test (@([IO.Directory]::EnumerateFiles((Get-TestIOPath $testSessionDirectory),([IO.Path]::GetFileName($first.Path)+'.bundle-error-*.txt'),[IO.SearchOption]::TopDirectoryOnly)).Count -ge 1 -and [IO.File]::Exists((Get-TestIOPath $first.Path))) 'Bundle failure retains the complete incident plus an error sidecar'

    $bounded=New-TestIncident
    $session.FrameStartOffset=0;Write-Test $frames ((('{"Fixture":"BUDGET_TAIL","Padding":"'+('A'*80)+'"}'+"`n")*80))
    Write-Test $testSessionPath ($session|ConvertTo-Json -Depth 8)
    $result=Invoke-TestBundle $bounded.Path $bounded.Output 512
    Assert-Test ($result.ExitCode -eq 0) ('Bounded log fixture creates a manifest; '+$result.Error)
    $boundedManifest=Read-Test (Join-Path $bounded.Output 'manifest.json');$boundedFrames=Get-TestEntry $boundedManifest 'Frames'
    Assert-Test ($boundedManifest.LogBytesUsed -le 512 -and $boundedFrames.OmittedPrefixBytes -gt 0 -and $boundedFrames.ValidJsonRecords -gt 0 -and !$boundedFrames.Complete) 'Log budget retains whole tail records and reports every omitted prefix'
    Assert-Test (@($boundedManifest.Entries|Where-Object{$_.Status -eq 'BudgetExceeded'}).Count -gt 0) 'Exhausted budget is explicit for later evidence sources'

    $preRotation='{"Fixture":"PRE_ROTATION_MUST_BE_SKIPPED"}'+"`n"
    $sessionRecord='{"Fixture":"RETAINED_SESSION_RECORD"}'+"`n"
    Write-Test $frames ($preRotation+$sessionRecord)
    $prepared=Open-CaptureReadFile (Get-TestIOPath $frames)
    try{$session.FrameStartFileIdentity=$prepared.Identity;$sameLength=$prepared.Length}finally{$prepared.Stream.Dispose()}
    $session.FrameStartOffset=$testUtf8.GetByteCount($preRotation)
    $frameArchive=$frames+'.'+[DateTime]::UtcNow.Ticks.ToString('D20')+'-'+[Guid]::NewGuid().ToString('N')+'.retained'
    [IO.File]::Move((Get-TestIOPath $frames),(Get-TestIOPath $frameArchive))
    $newCurrent='{"Fixture":"NEW_CURRENT_GENERATION","Padding":""}'+"`n"
    $padding=[int]($sameLength-$testUtf8.GetByteCount($newCurrent))
    Write-Test $frames ('{"Fixture":"NEW_CURRENT_GENERATION","Padding":"'+(' '*$padding)+'"}'+"`n")
    Assert-Test (([IO.FileInfo]::new((Get-TestIOPath $frames))).Length -eq $sameLength) 'Bundle replacement frame source deliberately reuses the old generation length'
    $stdoutArchive=$stdout+'.'+[DateTime]::UtcNow.Ticks.ToString('D20')+'-'+[Guid]::NewGuid().ToString('N')+'.retained'
    [IO.File]::Move((Get-TestIOPath $stdout),(Get-TestIOPath $stdoutArchive))
    Write-Test $stdout "NEW_STDOUT_GENERATION`n"
    Write-Test $testSessionPath ($session|ConvertTo-Json -Depth 8)
    $rotated=New-TestIncident;$result=Invoke-TestBundle $rotated.Path $rotated.Output
    Assert-Test ($result.ExitCode -eq 0) ('Rotated retained-source bundle is collected; '+$result.Error)
    $rotatedManifest=Read-Test (Join-Path $rotated.Output 'manifest.json')
    $rotatedFrames=@($rotatedManifest.Entries|Where-Object {$_.Kind -eq 'Frames'})
    $frameTexts=@($rotatedFrames|ForEach-Object {[IO.File]::ReadAllText((Get-TestIOPath (Join-Path $rotated.Output $_.ArtifactPath)),$testUtf8)}) -join ''
    Assert-Test ($rotatedFrames.Count -eq 2 -and !$frameTexts.Contains('PRE_ROTATION_MUST_BE_SKIPPED') -and $frameTexts.Contains('RETAINED_SESSION_RECORD') -and $frameTexts.Contains('NEW_CURRENT_GENERATION')) 'Bundle reads the matching retained identity at its session offset and the new current generation from zero'
    Assert-Test ($rotatedFrames[0].SourceIdentity -eq $session.FrameStartFileIdentity -and $rotatedFrames[1].SourceIdentity -ne $session.FrameStartFileIdentity -and $rotatedFrames[1].CapturedStartOffset -eq 0 -and $rotatedFrames[1].HistoryScope -match 'not full') 'Each bundle source range identifies its generation and states retained-history scope'
    $rotatedStdout=@($rotatedManifest.Entries|Where-Object {$_.Kind -eq 'ServerStdout'})
    $stdoutTexts=@($rotatedStdout|ForEach-Object {[IO.File]::ReadAllText((Get-TestIOPath (Join-Path $rotated.Output $_.ArtifactPath)),$testUtf8)}) -join ''
    Assert-Test ($rotatedStdout.Count -eq 2 -and !$stdoutTexts.Contains('BEFORE_STDOUT') -and $stdoutTexts.Contains('CURRENT_STDOUT') -and $stdoutTexts.Contains('NEW_STDOUT_GENERATION')) 'Long-path stdout rotation also uses identity-bound offsets across retained generations'

    [IO.File]::Delete((Get-TestIOPath $frameArchive))
    $evicted=New-TestIncident;Write-Test $testSessionPath ($session|ConvertTo-Json -Depth 8)
    $result=Invoke-TestBundle $evicted.Path $evicted.Output
    $evictedFrames=Get-TestEntry (Read-Test (Join-Path $evicted.Output 'manifest.json')) 'Frames'
    Assert-Test ($result.ExitCode -eq 0 -and $evictedFrames.RetentionGap -and !$evictedFrames.Complete -and $evictedFrames.CapturedStartOffset -eq 0 -and $evictedFrames.ValidJsonRecords -eq 1) 'An evicted prepared generation reports a gap and never applies its old offset to an equal-length replacement'
    $session.Remove('FrameStartFileIdentity');$session.FrameStartOffset=3
    Write-Test $testSessionPath ($session|ConvertTo-Json -Depth 8)
    $legacy=New-TestIncident;$result=Invoke-TestBundle $legacy.Path $legacy.Output
    $legacyFrames=Get-TestEntry (Read-Test (Join-Path $legacy.Output 'manifest.json')) 'Frames'
    Assert-Test ($result.ExitCode -eq 0 -and $legacyFrames.RetentionGap -and !$legacyFrames.Complete -and $legacyFrames.CapturedStartOffset -eq 0 -and $legacyFrames.SessionRequestedStartOffset -eq 3 -and $legacyFrames.ValidJsonRecords -eq 1) 'Legacy nonzero offsets without source identity collect from zero with explicit incomplete history'

    $secret=Join-Path $testDirectory 'config/secret.json';Write-Test $secret '{"Password":"SECRET_CONFIG_MUST_NOT_COPY"}'
    $database=Join-Path $testDirectory 'player.db';Write-Test $database 'SECRET_DATABASE_MUST_NOT_COPY'
    $unlistedClientLog=Join-Path $testDirectory 'client/other.log';Write-Test $unlistedClientLog 'SECRET_OTHER_CLIENT_LOG_MUST_NOT_COPY'
    $linkedSnapshot=Join-Path $testSessionDirectory 'incidents/native-linked.log';Write-Test $linkedSnapshot 'SECRET_LINKED_NATIVE_SNAPSHOT_MUST_NOT_COPY'
    [IO.File]::Delete((Get-TestIOPath $nativeBug))
    New-DiagnosticFixtureLink $nativeBug $database $testDirectory
    Assert-Test (([IO.File]::GetAttributes((Get-TestIOPath $nativeBug)) -band [IO.FileAttributes]::ReparsePoint) -ne 0) 'The rejection fixture uses a reparse point at the exact BugTrace whitelist path'
    $maliciousArtifacts=@(@{Kind='MiniDumpAnalysis';Path=$secret},@{Kind='NativeCrashReport';Path=$database},@{Kind='MiniDumpAnalysis';Path=(Join-Path $testSessionDirectory '../outside.json')},@{Kind='NativeClientLog';Path=$unlistedClientLog},@{Kind='NativeClientLog';Path=$linkedSnapshot;SourcePath=$nativeBug;StartOffset=0;EndOffset=44;CompleteWithinWindow=$true})
    $malicious=New-TestIncident $maliciousArtifacts
    $session.StandardOutPath=Join-Path $testLogs 'missing.log'
    Write-Test $testSessionPath ($session|ConvertTo-Json -Depth 8)
    $lock=[IO.FileStream]::new((Get-TestIOPath $stderr),'Open','ReadWrite',[IO.FileShare]::None)
    try{$result=Invoke-TestBundle $malicious.Path $malicious.Output}finally{$lock.Dispose()}
    Assert-Test ($result.ExitCode -eq 0) ('Rejected/locked evidence still produces an explicit manifest; '+$result.Error)
    $maliciousManifest=Read-Test (Join-Path $malicious.Output 'manifest.json')
    Assert-Test ((Get-TestEntry $maliciousManifest 'ServerStdout').Status -eq 'ReadFailed' -and (Get-TestEntry $maliciousManifest 'ServerStderr').Status -eq 'ReadFailed') 'Missing and exclusively locked sources are manifest failures instead of silent omission'
    Assert-Test (@($maliciousManifest.Entries|Where-Object{$_.Kind -in @('MiniDumpAnalysis','NativeCrashReport') -and $_.Status -eq 'ReadFailed'}).Count -eq 3) 'Configuration, database and parent traversal artifact requests are rejected'
    Assert-Test ((Get-TestEntry $maliciousManifest 'NativeClientLog').Status -eq 'ReadFailed') 'Other client logs are rejected instead of scanning the client directory'
    $linkedEntry=@($maliciousManifest.Entries|Where-Object{$_.Kind -eq 'NativeClientLog' -and $_.SourcePath -eq $linkedSnapshot})[0]
    Assert-Test ($linkedEntry.Status -eq 'ReadFailed' -and $linkedEntry.OriginalSourceRecheck.State -eq 'Rejected' -and @($linkedEntry.Errors|Where-Object{$_ -like 'RejectedNativeOrigin:*'}).Count -eq 1 -and !$linkedEntry.ArtifactPath -and !$linkedEntry.Complete -and $maliciousManifest.CollectIncomplete -and @($maliciousManifest.MissingEvidence|Where-Object{$_ -like '*origin failed the path boundary check*'}).Count -eq 1) 'A linked original native source rejects its otherwise valid session snapshot with explicit gaps'
    Assert-Test ((Get-TestSHA256 $malicious.Path) -eq (Get-TestSHA256 (Join-Path $malicious.Output 'incident.json')) -and [IO.File]::Exists((Get-TestIOPath $linkedSnapshot))) 'Native-origin rejection preserves the complete incident and original snapshot'
    $exported=''
    foreach($file in [IO.Directory]::EnumerateFiles((Get-TestIOPath $malicious.Output),'*',[IO.SearchOption]::AllDirectories)){if([IO.Path]::GetExtension($file) -in @('.json','.log','.txt','.md','.xml','.cra')){$exported+=[IO.File]::ReadAllText($file,$testUtf8)}}
    Assert-Test (!$exported.Contains('SECRET_CONFIG_MUST_NOT_COPY') -and !$exported.Contains('SECRET_DATABASE_MUST_NOT_COPY') -and !$exported.Contains('SECRET_SESSION_CONFIG_MUST_NOT_COPY') -and !$exported.Contains('SECRET_OTHER_CLIENT_LOG_MUST_NOT_COPY') -and !$exported.Contains('SECRET_LINKED_NATIVE_SNAPSHOT_MUST_NOT_COPY')) 'Secret configuration, player database, unlisted client logs and rejected native snapshots never enter the bundle'
    $outsideOutput=Join-Path $testSessionDirectory '../traversal-bundle';$result=Invoke-TestBundle $malicious.Path $outsideOutput
    Assert-Test ($result.ExitCode -ne 0 -and ![IO.Directory]::Exists((Get-TestIOPath ([IO.Path]::GetFullPath($outsideOutput))))) 'Parent traversal in the output directory is rejected before creation'
    Assert-Test ([IO.File]::Exists((Get-TestIOPath $dump)) -and [IO.File]::Exists((Get-TestIOPath $cra)) -and [IO.File]::Exists((Get-TestIOPath $database))) 'All original incident evidence and excluded data are retained'
    # Delete only this synthetic file link. A removed original must not erase a
    # previously saved raw snapshot, or be reported as a successfully checked path.
    Remove-DiagnosticFixtureLink $nativeBug
    $missingNative=New-TestIncident @($artifacts[4]);$result=Invoke-TestBundle $missingNative.Path $missingNative.Output
    $missingNativeManifest=Read-Test (Join-Path $missingNative.Output 'manifest.json');$missingNativeEntry=Get-TestEntry $missingNativeManifest 'NativeClientLog'
    Assert-Test ($result.ExitCode -eq 0 -and $missingNativeEntry.Complete -and $missingNativeEntry.SnapshotBytesComplete -and $missingNativeEntry.OriginalSourceRecheck.State -eq 'MissingOriginalNotRechecked' -and $missingNativeManifest.CollectIncomplete -and @($missingNativeManifest.MissingEvidence|Where-Object{$_ -like '*original source no longer exists*'}).Count -eq 1) 'A deleted native origin retains its snapshot and explicitly records that the missing original cannot be rechecked'
    Assert-Test ($missingNativeEntry.SHA256 -eq (Get-TestSHA256 $nativeSnapshot) -and (Get-TestSHA256 (Join-Path $missingNative.Output $missingNativeEntry.ArtifactPath)) -eq $missingNativeEntry.SHA256 -and [IO.File]::Exists((Get-TestIOPath $database))) 'A retained missing-origin snapshot remains byte-exact and deleting the link preserves its synthetic target'
}catch{$testFailure=$_.Exception.Message}finally{
    foreach($item in $testChildren){
        try{
            if(!$item.Process.HasExited){
                $actual=Get-Process -Id $item.ProcessId -ErrorAction Stop
                if(![string]::Equals($actual.Path,$item.Path,[StringComparison]::OrdinalIgnoreCase) -or $actual.StartTime.ToUniversalTime().Ticks -ne $item.StartedUtcTicks){throw 'Refusing to stop a helper whose PID/path/start time changed.'}
                Stop-Process -Id $actual.Id -Force -ErrorAction Stop
                if(!$item.Process.WaitForExit(2000)){throw 'Owned bundle helper survived cleanup.'}
            }
            Save-TestChildOutput $item
            $item.Process.Dispose()
        }catch{if($testFailure){$testFailure+='; cleanup: '+$_.Exception.Message}else{$testFailure=$_.Exception.Message}}
    }
    $testClock.Stop()
    [IO.Directory]::CreateDirectory((Get-TestIOPath $testDirectory))|Out-Null
    $report=[ordered]@{Schema=1;State=$(if($testFailure){'Failed'}else{'Passed'});Baseline=(@(& git -C $Root rev-parse HEAD)[0]);Root=$Root;Output=$testDirectory;PowerShell=$testPowerShell;Checks=$testChecks.ToArray();ElapsedSeconds=[Math]::Round($testClock.Elapsed.TotalSeconds,3);MaximumWorkingSetMiB=[Math]::Round($testMaximumWorkingSet/1MB,2);Failure=$testFailure;Host='NOT_RUN';ClientUI='NOT_OBSERVED';RealClientMemory='NOT_READ';RealPvf='NOT_READ';Scripts=@{Bundle=(Get-TestSHA256 (Join-Path $PSScriptRoot 'New-DiagnosticBundle.ps1'));Test=(Get-TestSHA256 $PSCommandPath);Source=(Get-TestSHA256 (Join-Path $PSScriptRoot 'Capture-Source.ps1'))}}
    [IO.File]::WriteAllText((Get-TestIOPath (Join-Path $testDirectory 'result.json')),($report|ConvertTo-Json -Depth 8),$testUtf8)
}
if($testFailure){[Console]::Error.WriteLine($testFailure);Write-Host ('Evidence: '+$testDirectory);exit 1}
Write-Host ('PASS: '+$testChecks.Count+' synthetic checks; '+$testDirectory);exit 0
