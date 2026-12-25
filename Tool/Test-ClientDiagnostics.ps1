[CmdletBinding()]
param([string]$Root='',[string]$Work='')
$ErrorActionPreference='Stop'
if($PSVersionTable.PSVersion.Major -gt 5){
    $fixturePowerShell=Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
    if(!(Test-Path -LiteralPath $fixturePowerShell -PathType Leaf)){throw 'This Windows fixture requires Windows PowerShell 5.1 (ConsoleApplication compiler and WMI).'}
    & $fixturePowerShell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $PSCommandPath -Root $Root -Work $Work
    exit $LASTEXITCODE
}
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Management/Microsoft.PowerShell.Management.psd1')
. (Join-Path $PSScriptRoot 'Test-ReparseFixture.ps1')
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Diagnostics/Microsoft.PowerShell.Diagnostics.psd1')
Import-Module (Join-Path $PSHOME 'Modules/CimCmdlets/CimCmdlets.psd1')
[AppContext]::SetSwitch('Switch.System.IO.UseLegacyPathHandling',$false)
[AppContext]::SetSwitch('Switch.System.IO.BlockLongPaths',$false)
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
$Root=[IO.Path]::GetFullPath($Root).TrimEnd('\','/')
if(!$Work){$Work=Join-Path $Root ('Work/ClientDiagnosticsTests/'+[Guid]::NewGuid().ToString('N'))}
$Work=[IO.Path]::GetFullPath($Work).TrimEnd('\','/')
if(!$Work.StartsWith((Join-Path $Root 'Work')+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Test output must be isolated below Root/Work.'}
[IO.Directory]::CreateDirectory($Work)|Out-Null
$utf8=[Text.UTF8Encoding]::new($false);$clock=[Diagnostics.Stopwatch]::StartNew();$checks=[Collections.Generic.List[string]]::new()
$failure=$null;$owned=[Collections.Generic.List[object]]::new();$watcher=$null;$maximumWorkingSet=0L
$powershell=Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
$testRoot=$Root
. (Join-Path $PSScriptRoot 'Read-MiniDump.ps1') -Library
. (Join-Path $PSScriptRoot 'Client-Diagnostics.ps1') -Library
. (Join-Path $PSScriptRoot 'Configure-CrashDumps.ps1') -Library
$Root=$testRoot
function Assert-DiagnosticTest([bool]$Condition,[string]$Message){if(!$Condition){throw $Message};$checks.Add($Message)}
function Test-DiagnosticBudget{
    if($clock.Elapsed.TotalSeconds -gt 90){throw 'Client diagnostics fixture exceeded its 90-second budget.'}
    $working=(Get-Process -Id $PID).WorkingSet64
    foreach($record in $owned){if(!$record.Process.HasExited){$record.Process.Refresh();$working+=$record.Process.WorkingSet64}}
    $script:maximumWorkingSet=[Math]::Max($maximumWorkingSet,$working)
    if($working -gt 700MB){throw 'Client diagnostics fixture exceeded its 700-MiB process working-set budget.'}
}
function Wait-DiagnosticTest([scriptblock]$Condition,[string]$Message,[int]$Seconds=10){
    $deadline=[DateTime]::UtcNow.AddSeconds($Seconds)
    do{Test-DiagnosticBudget;if(& $Condition){return};if($watcher -and $watcher.HasExited){throw ($Message+'; watcher exited '+$watcher.ExitCode+'; '+[IO.File]::ReadAllText((Join-Path $Work 'watcher.stderr.txt')))};Start-Sleep -Milliseconds 100}while([DateTime]::UtcNow -lt $deadline)
    throw ($Message+'; deadline exceeded')
}
function Write-DiagnosticTestJson([string]$Path,$Value){
    $pending=Convert-DiagnosticIOPath (Join-Path ([IO.Path]::GetDirectoryName($Path)) ('.w-'+[Guid]::NewGuid().ToString('N').Substring(0,12)+'.tmp'));$destination=Convert-DiagnosticIOPath $Path
    [IO.File]::WriteAllText($pending,($Value|ConvertTo-Json -Depth 12),$utf8)
    Move-DiagnosticAtomicFile $pending $destination
}
function Get-DiagnosticTestIdentity($Process){
    $null=$Process.Handle
    # Process.Path can be null before MainModule is ready. Read the image path
    # from the retained original handle, so a PID lookup cannot substitute a
    # later process and no incomplete identity ever enters a session receipt.
    $path=[ClientDiagnosticNativeFile]::ProcessPath($Process.Handle);$birth=$Process.StartTime.ToUniversalTime().Ticks
    if(!$path -or !$birth -or ![IO.Path]::IsPathRooted($path)){throw 'Fixture process identity is incomplete.'}
    return @{ProcessId=$Process.Id;ExecutablePath=$path;StartedUtcTicks=$birth}
}
function Add-DiagnosticTestOwned($Process){$identity=Get-DiagnosticTestIdentity $Process;$owned.Add(@{Process=$Process;Identity=$identity});return $identity}
function Stop-DiagnosticTestOwned($Record){
    if($Record.Process.HasExited){return}
    $actual=$null
    try{
        $actual=Get-Process -Id $Record.Identity.ProcessId -ErrorAction Stop;$identity=Get-DiagnosticTestIdentity $actual
        if($identity.StartedUtcTicks -ne $Record.Identity.StartedUtcTicks -or ![string]::Equals($identity.ExecutablePath,$Record.Identity.ExecutablePath,[StringComparison]::OrdinalIgnoreCase)){throw 'Refusing fixture cleanup: PID, executable or creation time changed.'}
        Stop-Process -Id $actual.Id -Force -ErrorAction Stop
        if(!$Record.Process.WaitForExit(3000)){throw 'Owned fixture process did not exit.'}
    }catch{if($Record.Process.HasExited){return};throw}finally{if($actual){$actual.Dispose()}}
}
function Read-DiagnosticTestJson([string]$File){
    # The monitor atomically replaces metadata as collection and bundling finish.
    $stream=$null;$reader=$null
    try{
        $stream=[IO.File]::Open($File,'Open','Read',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
        $reader=[IO.StreamReader]::new($stream,[Text.UTF8Encoding]::new($false,$true))
        return ($reader.ReadToEnd()|ConvertFrom-Json)
    }catch [IO.IOException]{return $null}
    finally{if($reader){$reader.Dispose()}elseif($stream){$stream.Dispose()}}
}
function Read-DiagnosticTestStatus{return Read-DiagnosticTestJson (Convert-DiagnosticIOPath $statusPath)}
function Read-DiagnosticTestIncidents{
    foreach($file in [IO.Directory]::EnumerateFiles((Convert-DiagnosticIOPath $sessionDirectory),'exit-*.json')){
        $incident=Read-DiagnosticTestJson $file
        if($null -ne $incident){$incident}
    }
}
function Wait-DiagnosticClientExits([int]$Expected,[string]$Message){
    # Assert the same complete snapshot that satisfied the wait, without a second unlocked read.
    $snapshot=@{}
    Wait-DiagnosticTest {
        $snapshot.Clients=@(Read-DiagnosticTestIncidents|Where-Object{$_.Process.Role -eq 'Client'})
        $snapshot.Clients.Count -ge $Expected -and @($snapshot.Clients|Where-Object{$_.Collection.State -ne 'Completed'}).Count -eq 0
    } $Message 15
    return $snapshot.Clients
}
function Set-FixtureInteger([byte[]]$Bytes,[int]$Offset,$Number,[int]$Width=4){
    $value=if($Width -eq 8){[BitConverter]::GetBytes([uint64]$Number)}elseif($Width -eq 2){[BitConverter]::GetBytes([uint16]$Number)}else{[BitConverter]::GetBytes([uint32]$Number)}
    [Array]::Copy($value,0,$Bytes,$Offset,$Width)
}
function New-DiagnosticDumpFixture([string]$Path,[int]$Architecture=9,[bool]$Sparse=$false){
    $bytes=New-Object byte[] 2048;[Array]::Copy([Text.Encoding]::ASCII.GetBytes('MDMP'),$bytes,4)
    Set-FixtureInteger $bytes 4 42899;Set-FixtureInteger $bytes 8 4;Set-FixtureInteger $bytes 12 32
    $entries=@(@(7,56,256),@(4,112,320),@(6,168,512),@(15,24,700))
    for($index=0;$index -lt $entries.Count;$index++){for($field=0;$field -lt 3;$field++){Set-FixtureInteger $bytes (32+$index*12+$field*4) $entries[$index][$field]}}
    Set-FixtureInteger $bytes 256 $Architecture 2;Set-FixtureInteger $bytes 264 10;Set-FixtureInteger $bytes 272 26100
    Set-FixtureInteger $bytes 320 1;Set-FixtureInteger $bytes 324 4194304 8;Set-FixtureInteger $bytes 332 65536
    Set-FixtureInteger $bytes 344 1200;Set-FixtureInteger $bytes 356 65538;Set-FixtureInteger $bytes 360 196612
    Set-FixtureInteger $bytes 400 48;Set-FixtureInteger $bytes 404 1300
    $name=[Text.Encoding]::Unicode.GetBytes('C:\fixture\DNF.exe');Set-FixtureInteger $bytes 1200 $name.Length;[Array]::Copy($name,0,$bytes,1204,$name.Length)
    [Array]::Copy([Text.Encoding]::ASCII.GetBytes('RSDS'),0,$bytes,1300,4);[Array]::Copy(([Guid]'00112233-4455-6677-8899-aabbccddeeff').ToByteArray(),0,$bytes,1304,16);Set-FixtureInteger $bytes 1320 2
    $pdb=[Text.Encoding]::UTF8.GetBytes('fixture.pdb'+[char]0);[Array]::Copy($pdb,0,$bytes,1324,$pdb.Length)
    Set-FixtureInteger $bytes 512 77;Set-FixtureInteger $bytes 520 3221225477;Set-FixtureInteger $bytes 536 4198964 8
    Set-FixtureInteger $bytes 544 2;Set-FixtureInteger $bytes 552 1 8;Set-FixtureInteger $bytes 560 3735928559 8
    Set-FixtureInteger $bytes 672 256;Set-FixtureInteger $bytes 676 800
    if($Architecture -eq 0){Set-FixtureInteger $bytes 800 65537;Set-FixtureInteger $bytes 984 4198964;Set-FixtureInteger $bytes 996 65536}
    else{Set-FixtureInteger $bytes 848 1048577;Set-FixtureInteger $bytes 952 65536 8;Set-FixtureInteger $bytes 1048 4198964 8}
    Set-FixtureInteger $bytes 700 24;Set-FixtureInteger $bytes 704 1;Set-FixtureInteger $bytes 708 12345
    $stream=[IO.FileStream]::new($Path,'CreateNew','Write',[IO.FileShare]::Read)
    try{$stream.Write($bytes,0,$bytes.Length);if($Sparse){$stream.SetLength(512MB)}}finally{$stream.Dispose()}
}
function New-DiagnosticEventXml([int]$EventId,[int]$ProcessId,[string]$AppPath,[string]$ReportId='fixture-report'){
    $provider=if($EventId -eq 1000){'Application Error'}else{'Windows Error Reporting'}
    return '<Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event"><System><Provider Name="'+$provider+'"/><EventID>'+$EventId+'</EventID><EventRecordID>101</EventRecordID><TimeCreated SystemTime="'+[DateTime]::UtcNow.ToString('o')+'"/></System><EventData><Data Name="ProcessId">'+$ProcessId+'</Data><Data Name="AppPath">'+[Security.SecurityElement]::Escape($AppPath)+'</Data><Data Name="ReportId">'+$ReportId+'</Data></EventData></Event>'
}

try{
    $dumpPath=Join-Path $Work 'fixture-x64.dmp';New-DiagnosticDumpFixture $dumpPath 9 $true
    $analysis=Read-DiagnosticMiniDump $dumpPath
    Assert-DiagnosticTest ($analysis.State -eq 'Parsed' -and $analysis.Architecture -eq 'x64' -and $analysis.ProcessId -eq 12345) 'x64 dump validates architecture and PID from bounded metadata'
    Assert-DiagnosticTest ($analysis.FileLength -eq 512MB -and $analysis.BytesRead -lt 8192) 'A large sparse full-dump fixture reads less than 8 KiB of metadata'
    Assert-DiagnosticTest ($analysis.Exception.Code -eq '0xC0000005' -and $analysis.Exception.ThreadId -eq 77 -and $analysis.Exception.AccessViolation.Operation -eq 'WRITE' -and $analysis.Exception.AccessViolation.Address -eq '0x00000000DEADBEEF') 'Exception code, thread and access violation parameters are preserved'
    Assert-DiagnosticTest ($analysis.Exception.Location.Rva -eq '0x1234' -and $analysis.Exception.Location.ModulePath -eq 'C:\fixture\DNF.exe' -and $analysis.Modules[0].Pdb.Guid -eq '00112233-4455-6677-8899-aabbccddeeff' -and $analysis.Modules[0].Pdb.Age -eq 2) 'Address maps to exact module plus RVA and RSDS PDB identity'
    Assert-DiagnosticTest ($analysis.Context.InstructionRegister -eq 'RIP' -and $analysis.Context.StackRegister -eq 'RSP' -and $analysis.Conclusion -eq 'CONFIRMED_EXCEPTION_LOCATION' -and $analysis.RootCause -eq 'UNKNOWN') 'Register location is reported without inventing symbols or root cause'
    $x86Path=Join-Path $Work 'fixture-x86.dmp';New-DiagnosticDumpFixture $x86Path 0
    $x86=Read-DiagnosticMiniDump $x86Path;Assert-DiagnosticTest ($x86.State -eq 'Parsed' -and $x86.Context.InstructionRegister -eq 'EIP' -and $x86.Context.StackRegister -eq 'ESP') 'x86 context uses EIP and ESP'
    $badArch=Join-Path $Work 'fixture-unknown.dmp';New-DiagnosticDumpFixture $badArch 12
    Assert-DiagnosticTest ((Read-DiagnosticMiniDump $badArch).State -eq 'Failed') 'Unknown architecture fails explicitly'
    $truncated=Join-Path $Work 'fixture-truncated.dmp';[IO.File]::WriteAllBytes($truncated,[byte[]]@(77,68,77,80))
    Assert-DiagnosticTest ((Read-DiagnosticMiniDump $truncated).State -eq 'Failed') 'Truncated dump fails explicitly'
    $unknown=Join-Path $Work 'CrashDNF2.cra';[IO.File]::WriteAllBytes($unknown,[byte[]]@(0))
    Assert-DiagnosticTest ((Read-DiagnosticMiniDump $unknown).Conclusion -eq 'UNKNOWN') 'A one-byte native .cra report is not treated as a minidump'
    $fakeIncident=@{ProcessId=456;ExecutablePath='C:\fixture\DNF.exe';StartedUtcTicks=[DateTime]::UtcNow.AddSeconds(-5).Ticks;TimeUtc=[DateTime]::UtcNow.ToString('o')}
    Assert-DiagnosticTest ($null -ne (Test-DiagnosticApplicationEvent (New-DiagnosticEventXml 1000 456 $fakeIncident.ExecutablePath) $fakeIncident)) 'Windows 1000 binds exact PID, path and time'
    Assert-DiagnosticTest ($null -eq (Test-DiagnosticApplicationEvent (New-DiagnosticEventXml 1000 457 $fakeIncident.ExecutablePath) $fakeIncident)) 'Another PID is excluded even with the same DNF filename'
    Assert-DiagnosticTest ($null -eq (Test-DiagnosticApplicationEvent (New-DiagnosticEventXml 1000 456 'C:\other\DNF.exe') $fakeIncident)) 'Another directory is excluded even with the same PID'
    Assert-DiagnosticTest ($null -eq (Test-DiagnosticApplicationEvent (New-DiagnosticEventXml 1001 0 '' 'other-report') $fakeIncident @('fixture-report'))) 'An unlinked WER 1001 does not become crash evidence'
    Assert-DiagnosticTest ($null -ne (Test-DiagnosticApplicationEvent (New-DiagnosticEventXml 1001 0 '' 'fixture-report') $fakeIncident @('fixture-report'))) 'A WER report ID can link to previously verified 1000 evidence'
    $before=@{Exists=$true;Values=@(@{Name='DumpType';Kind='DWord';Data=1});SubkeyNames=@()}
    $other=@{Exists=$true;Values=@(@{Name='DumpType';Kind='DWord';Data=2});SubkeyNames=@()}
    Assert-DiagnosticTest (!(Test-CrashDumpStateEqual $before $other) -and (Test-CrashDumpStateEqual $before $before)) 'WER restore comparison detects later owner changes without modifying registry'
    $nativeFixture=Join-Path $Work 'native-log-fixture.log'
    $history="MiniDumpType:0;`r`nTime:2020-01-01 01:02:03;`r`nThread ID:0xAAAA;`r`nExceptionAddress:0x1234;`r`nExceptionCode:0xC0000005;`r`n"
    $newReport="MiniDumpType:0;`r`nTime:2026-10-11 17:30:00;`r`nThread ID:0x0000DFAC;`r`nExceptionAddress:0x647F480;`r`nExceptionCode:0xC0000005;`r`n[0x647f480]:[0x0000000140000000]:[DNF.exe]:[0x145078CE3,0x0];`r`n"
    [IO.File]::WriteAllText($nativeFixture,$history,[Text.Encoding]::ASCII)
    $nativeBaseline=Get-DiagnosticNativeLogBaseline $nativeFixture
    [IO.File]::AppendAllText($nativeFixture,$newReport,[Text.Encoding]::ASCII)
    $nativeWindow=Get-DiagnosticNativeLogWindow $nativeBaseline
    Assert-DiagnosticTest ($nativeWindow.State -eq 'Available' -and $nativeWindow.Window -eq 'SESSION_APPEND_BYTES' -and $nativeWindow.StartOffset -eq $nativeBaseline.Length -and $nativeWindow.EndOffset -eq $nativeBaseline.Length+$newReport.Length) 'Native append window excludes every byte from the pre-session report'
    $nativeSnapshot=Join-Path $Work 'native-window.log';[IO.File]::WriteAllBytes($nativeSnapshot,$nativeWindow.Source.Bytes[$nativeWindow.StartOffset..($nativeWindow.EndOffset-1)])
    $tokens=Read-DiagnosticBugTrace $nativeSnapshot 'TIME_WINDOW_CANDIDATE'
    Assert-DiagnosticTest ($tokens.ReportedException.Count -eq 1 -and $tokens.ReportedException[0].ReportedTimeRaw -eq '2026-10-11 17:30:00' -and $tokens.ReportedException[0].ExceptionAddressRaw -ceq '0x647F480' -and $tokens.ReportedException[0].Frames[0].AddressRaw -ceq '0x647f480' -and $tokens.ReportedException[0].Frames[0].ModuleBaseRaw -ceq '0x0000000140000000') 'BugTrace ASCII tokens retain raw address spellings and report only the new window'
    Assert-DiagnosticTest ($tokens.SourceEncoding -eq 'UNKNOWN_RAW_BYTES' -and $tokens.ReportedException[0].AddressSemantics -eq 'RAW_NOT_NORMALIZED' -and $tokens.ReportedException[0].ProcessId -eq $null -and $tokens.RootCause -eq 'UNKNOWN') 'Native reports do not invent encoding, PID, RVA or proven root cause'
    $cursor=Get-DiagnosticNativeLogBaseline $nativeFixture
    Assert-DiagnosticTest ((Get-DiagnosticNativeLogWindow $cursor).State -eq 'Unchanged') 'A native-log cursor prevents the next exit from reusing a previous report'
    [IO.File]::WriteAllText($nativeFixture,'OVERWRITTEN'+$newReport,[Text.Encoding]::ASCII)
    $rewrite=Get-DiagnosticNativeLogWindow $cursor
    Assert-DiagnosticTest ($rewrite.Window -eq 'SESSION_REWRITTEN_BYTES' -and $rewrite.SourceChanged -and $rewrite.StartOffset -eq 0) 'Overwriting the same BugTrace path is detected separately from append'
    $rewriteCursor=Get-DiagnosticNativeLogBaseline $nativeFixture
    [IO.File]::SetLastWriteTimeUtc($nativeFixture,[DateTime]::UtcNow.AddSeconds(1))
    Assert-DiagnosticTest ((Get-DiagnosticNativeLogWindow $rewriteCursor).State -eq 'Unchanged') 'Touching unchanged historical bytes does not manufacture a new report'
    $unknownNative=Join-Path $Work 'unknown-encoding.log';[IO.File]::WriteAllBytes($unknownNative,[byte[]]@(255,254,128,0))
    $unknownTokens=Read-DiagnosticBugTrace $unknownNative
    Assert-DiagnosticTest ($unknownTokens.SourceEncoding -eq 'UNKNOWN_RAW_BYTES' -and $unknownTokens.ReportedException.Count -eq 0 -and $unknownTokens.Association -eq 'HISTORICAL_CONTEXT') 'Unknown native bytes are preserved without a guessed text exception'
    $nativeLinkRoot=Join-Path $Work 'native-link-sources';$nativeLinkTarget=Join-Path $Work 'native-link-target'
    foreach($directory in @($nativeLinkRoot,$nativeLinkTarget)){[IO.Directory]::CreateDirectory($directory)|Out-Null}
    $protectedNative=Join-Path $nativeLinkTarget 'BugTrace.log';[IO.File]::WriteAllText($protectedNative,'EXTERNAL_PRIVATE_FIXTURE'+"`r`n"+$newReport,[Text.Encoding]::ASCII)
    [IO.File]::WriteAllText((Join-Path $nativeLinkTarget 'LagLog.txt'),'EXTERNAL_PRIVATE_HEALTH_FIXTURE',[Text.Encoding]::ASCII)
    $nativeFileLink=Join-Path $nativeLinkRoot 'BugTrace.log';$nativeParentLink=Join-Path $Work 'native-linked-parent'
    try{
        New-DiagnosticFixtureLink $nativeFileLink $protectedNative $Work
        $refusedBaseline=Get-DiagnosticNativeLogBaseline $nativeFileLink;$refusedTokens=Read-DiagnosticBugTrace $nativeFileLink
        Assert-DiagnosticTest ($refusedBaseline.State -eq 'Failed' -and $refusedBaseline.BytesRead -eq 0 -and $refusedBaseline.Error -like '*NATIVE_SOURCE_PATH_REJECTED*' -and $refusedBaseline.Bytes.Length -eq 0) 'Native baseline refuses a whitelisted filename reparse point before reading external bytes'
        Assert-DiagnosticTest ($refusedTokens.State -eq 'Failed' -and $refusedTokens.BytesRead -eq 0 -and $refusedTokens.ReportedException.Count -eq 0 -and $refusedTokens.Error -like '*REPARSE_POINT*') 'BugTrace token parser also refuses the source file reparse point before reading'
        $refusedWindow=Get-DiagnosticNativeLogWindow $refusedBaseline
        Assert-DiagnosticTest ($refusedWindow.State -eq 'Failed' -and $refusedWindow.Error -like '*NATIVE_SOURCE_PATH_REJECTED*') 'Native window retains the path rejection reason for incident MissingEvidence'
        New-DiagnosticFixtureLink $nativeParentLink $nativeLinkTarget $Work
        $parentBaseline=Get-DiagnosticNativeLogBaseline (Join-Path $nativeParentLink 'LagLog.txt');$parentTokens=Read-DiagnosticBugTrace (Join-Path $nativeParentLink 'BugTrace.log')
        Assert-DiagnosticTest ($parentBaseline.State -eq 'Failed' -and $parentBaseline.BytesRead -eq 0 -and $parentBaseline.Error -like '*REPARSE_POINT*' -and $parentTokens.State -eq 'Failed' -and $parentTokens.BytesRead -eq 0) 'An ordinary native log beneath a linked parent directory is refused without reading its target'
    }finally{
        # Delete the known links themselves; never recurse through their targets.
        Remove-DiagnosticFixtureLink $nativeFileLink
        Remove-DiagnosticFixtureLink $nativeParentLink
    }
    Assert-DiagnosticTest ([IO.File]::ReadAllText($protectedNative).StartsWith('EXTERNAL_PRIVATE_FIXTURE') -and (Get-DiagnosticNativeLogBaseline $protectedNative).State -eq 'Captured') 'Link rejection and fixture cleanup preserve the ordinary source file'
    $client=Join-Path $Work 'client';$otherClient=Join-Path $Work 'other-client';$serverRoot=Join-Path $Work 'server'
    foreach($directory in @($client,$otherClient,$serverRoot)){[IO.Directory]::CreateDirectory($directory)|Out-Null}
    $program=@'
using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
public static class DiagnosticFixture {
    public static int Main(string[] args) {
        string root=Path.GetDirectoryName(typeof(DiagnosticFixture).Assembly.Location);
        if(args.Length>0 && args[0]=="launcher") {Process.Start(new ProcessStartInfo(Path.Combine(root,"DNFbootstrap.exe"),"bootstrap "+args[1]){UseShellExecute=false,CreateNoWindow=true});Thread.Sleep(1500);return 0;}
        if(args.Length>0 && args[0]=="bootstrap") {Process.Start(new ProcessStartInfo(Path.Combine(root,"DNF.exe"),"client "+args[1]){UseShellExecute=false,CreateNoWindow=true});Thread.Sleep(1800);return 0;}
        if(args.Length>0 && args[0]=="client") {
            Thread.Sleep(4200);
            File.WriteAllBytes(Path.Combine(root,"CrashDNF-"+Process.GetCurrentProcess().Id+".cra"),new byte[]{0});
            string report="MiniDumpType:0;\r\nTime:"+DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")+";\r\nThread ID:0x0000DFAC;\r\nExceptionAddress:0x647F480;\r\nExceptionCode:0xC0000005;\r\n[0x647f480]:[0x0000000140000000]:[DNF.exe]:[0x0];\r\n";
            File.AppendAllText(Path.Combine(root,"BugTrace.log"),report,System.Text.Encoding.ASCII);
            File.AppendAllText(Path.Combine(root,"LagLog.txt"),"native-health-new\r\n",System.Text.Encoding.ASCII);
            return Int32.Parse(args[1]);
        }
        if(args.Length>0 && args[0]=="server-stop-file") {
            for(int attempt=0;attempt<1200;attempt++) {
                if(File.Exists(Path.Combine(root,args[1]))) return 0;
                Thread.Sleep(50);
            }
            return 41;
        }
        Thread.Sleep(60000);return 0;
    }
}
'@
    $launcherPath=Join-Path $client 'DNF100Launcher.exe'
    Add-Type -TypeDefinition $program -OutputAssembly $launcherPath -OutputType ConsoleApplication
    foreach($name in @('DNFbootstrap.exe','DNF.exe')){Copy-Item -LiteralPath $launcherPath -Destination (Join-Path $client $name)}
    Copy-Item -LiteralPath $launcherPath -Destination (Join-Path $otherClient 'DNF.exe')
    $serverPath=Join-Path $serverRoot 'synthetic-server.exe';Copy-Item -LiteralPath $launcherPath -Destination $serverPath
    [IO.File]::WriteAllBytes((Join-Path $client 'CrashDNF-old.cra'),[byte[]]@(0))
    [IO.File]::WriteAllText((Join-Path $client 'BugTrace.log'),$history,[Text.Encoding]::ASCII)
    [IO.File]::WriteAllText((Join-Path $client 'LagLog.txt'),'PRE_SESSION_NATIVE_HEALTH',[Text.Encoding]::ASCII)
    $runId=[Guid]::NewGuid().ToString('N');$sessionDirectory=Join-Path $serverRoot ('runtime/diagnostics/sessions/'+$runId);[IO.Directory]::CreateDirectory($sessionDirectory)|Out-Null
    $sessionPath=Join-Path $sessionDirectory 'session.json';$statusPath=Join-Path $sessionDirectory 'status.json'
    $session=[ordered]@{Schema=1;RunId=$runId;ProjectRoot=$Root;ServerRoot=$serverRoot;ClientDirectory=$client;StartUtc=[DateTime]::UtcNow.ToString('o');Launcher=$null;Server=$null;ClientProcesses=@();ClientMonitorLogPath=(Join-Path $sessionDirectory 'monitor.jsonl');FrameLogPath=(Join-Path $serverRoot 'frames.jsonl');FrameStartOffset=0;StandardOutPath=(Join-Path $serverRoot 'stdout.txt');StandardOutStartOffset=0;StandardErrPath=(Join-Path $serverRoot 'stderr.txt');StandardErrStartOffset=0}
    foreach($file in @($session.FrameLogPath,$session.StandardOutPath,$session.StandardErrPath)){[IO.File]::WriteAllText($file,'',$utf8)}
    Write-DiagnosticTestJson $sessionPath $session
    $entry=Join-Path $PSScriptRoot 'Client-Diagnostics.ps1'
    $arguments=@('-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',('"'+$entry+'"'),
        '-Root',('"'+$Root+'"'),'-ServerRoot',('"'+$serverRoot+'"'),'-RunId',$runId,
        '-SessionFile',('"'+$sessionPath+'"'),'-PostExitSeconds',2,'-PollMilliseconds',100)
    $watcher=Start-Process -FilePath $powershell -ArgumentList $arguments -WindowStyle Hidden -RedirectStandardOutput (Join-Path $Work 'watcher.stdout.txt') -RedirectStandardError (Join-Path $Work 'watcher.stderr.txt') -PassThru
    $null=Add-DiagnosticTestOwned $watcher
    Wait-DiagnosticTest { $status=Read-DiagnosticTestStatus;$status -and $status.State -eq 'Ready' } 'Watcher not Ready before launcher/server creation' 12
    Assert-DiagnosticTest (!(Read-DiagnosticTestStatus).Tracked.Count) 'Empty initial Launcher and Server receipts keep the monitor Ready'
    $server=Start-Process -FilePath $serverPath -WindowStyle Hidden -PassThru;$session.Server=Add-DiagnosticTestOwned $server
    Write-DiagnosticTestJson $sessionPath $session
    Wait-DiagnosticTest {$status=Read-DiagnosticTestStatus;$status -and $status.ReceiptCoverage.Server.State -eq 'Bound' -and @($status.Tracked|Where-Object{$_.Role -eq 'Server' -and $_.ProcessId -eq $session.Server.ProcessId -and $_.StartedUtcTicks -eq $session.Server.StartedUtcTicks -and $_.ExecutablePath -eq $serverPath}).Count -eq 1} 'Exact server identity was not observed before the client lifecycle' 10
    Assert-DiagnosticTest ($session.Server.ExecutablePath -eq $serverPath -and (Read-DiagnosticTestStatus).ReceiptCoverage.Server.State -eq 'Bound') 'A complete server receipt is observed before testing client and slow server shutdown'
    $foreign=Start-Process -FilePath (Join-Path $otherClient 'DNF.exe') -WindowStyle Hidden -PassThru;$foreignIdentity=Add-DiagnosticTestOwned $foreign
    $launcher=Start-Process -FilePath $launcherPath -ArgumentList @('launcher','42') -WindowStyle Hidden -PassThru;$session.Launcher=Add-DiagnosticTestOwned $launcher
    Write-DiagnosticTestJson $sessionPath $session
    Wait-DiagnosticTest { @((Read-DiagnosticTestStatus).Tracked|Where-Object{$_.Role -eq 'Client'}).Count -ge 1 } 'Client parent chain not bound'
    $first=@(Wait-DiagnosticClientExits 1 'Abnormal client exit was not drained')[0]
    Assert-DiagnosticTest ($first.ExitCode -eq 42 -and $first.Kind -eq 'ABNORMAL_EXIT' -and $first.Process.ParentChain.Count -ge 2) 'Bootstrap descendant retains PID, path, creation time, parent chain and actual exit code'
    Assert-DiagnosticTest ($first.Artifacts.Kind -contains 'NativeCrashReport' -and $first.Evidence.NativeCrashFiles -like '*UnknownFormat*') 'New native .cra raw bytes are preserved with unknown format and no exception claim'
    $craArtifact=@($first.Artifacts|Where-Object{$_.Kind -eq 'NativeCrashReport'})[0]
    Assert-DiagnosticTest ($craArtifact.StableSamples -ge 2 -and ([DateTime]::Parse($craArtifact.StableConfirmedUtc).ToUniversalTime()-[DateTime]::Parse($craArtifact.StableFirstObservedUtc).ToUniversalTime()).TotalMilliseconds -ge 100) 'Native cra requires two distinct stable samples separated by at least 100ms'
    Assert-DiagnosticTest ($first.Collection.FinalScanUtc -and $first.Collection.FileScanCount -gt 0 -and $first.Collection.PSObject.Properties['DeadlineOverrunMilliseconds'] -and $first.Collection.PSObject.Properties['PotentialCollectionGap']) 'Final file scan and real deadline overrun or collection gap remain observable'
    $nativeArtifacts=@($first.Artifacts|Where-Object{$_.Kind -eq 'NativeClientLog'})
    Assert-DiagnosticTest ($nativeArtifacts.Count -eq 2 -and !@($nativeArtifacts|Where-Object{$_.Window -ne 'SESSION_APPEND_BYTES' -or $_.SourceEncoding -ne 'UNKNOWN_RAW_BYTES' -or $_.SourceChanged}).Count) 'Both whitelisted native logs collect only stable post-baseline append bytes'
    $bugSnapshot=@($nativeArtifacts|Where-Object{$_.SourcePath -like '*BugTrace.log'})[0]
    Assert-DiagnosticTest ($bugSnapshot.ReportedException.Count -eq 1 -and $bugSnapshot.ReportedException[0].ExceptionAddressRaw -eq '0x647F480' -and $bugSnapshot.ReportedException[0].Association -eq 'TIME_WINDOW_CANDIDATE') 'An incident includes unverified BugTrace tokens without historical exception blocks'
    Assert-DiagnosticTest (![IO.File]::ReadAllText((Convert-DiagnosticIOPath $bugSnapshot.Path)).Contains('2020-01-01') -and ![IO.File]::ReadAllText((Convert-DiagnosticIOPath (@($nativeArtifacts|Where-Object{$_.SourcePath -like '*LagLog.txt'})[0].Path))).Contains('PRE_SESSION_NATIVE_HEALTH')) 'Native raw snapshots exclude old BugTrace and LagLog content'
    Assert-DiagnosticTest (!@($first.Artifacts|Where-Object{$_.SourcePath -like '*CrashDNF-old.cra'}).Count) 'Pre-session native reports are excluded'
    Assert-DiagnosticTest (!$watcher.HasExited -and !$server.HasExited -and (Read-DiagnosticTestStatus).State -eq 'Ready') 'Launcher ready exit and client crash leave the server and monitor running'
    Assert-DiagnosticTest (!@((Read-DiagnosticTestStatus).Tracked|Where-Object{$_.ProcessId -eq $foreignIdentity.ProcessId}).Count) 'Another directory same-named DNF process is not monitored'
    $launcher2=Start-Process -FilePath $launcherPath -ArgumentList @('launcher','0') -WindowStyle Hidden -PassThru;$session.Launcher=Add-DiagnosticTestOwned $launcher2;Write-DiagnosticTestJson $sessionPath $session
    $clients=@(Wait-DiagnosticClientExits 2 'Zero-exit client was not collected separately')
    Assert-DiagnosticTest ($clients.Count -eq 2 -and @($clients.Id|Select-Object -Unique).Count -eq 2 -and @($clients|Where-Object{$_.ExitCode -eq 0 -and $_.Kind -eq 'UNEXPLAINED_EXIT'}).Count -eq 1) 'Every exit has a unique incident ID and zero exit without exception stays unexplained'
    [IO.File]::WriteAllText((Join-Path $sessionDirectory 'stop.request'),'fixture planned stop',$utf8)
    $slowStopDeadline=[DateTime]::UtcNow.AddSeconds(11)
    while([DateTime]::UtcNow -lt $slowStopDeadline){Test-DiagnosticBudget;if($server.HasExited){throw 'The slow-shutdown server fixture exited before its explicit verified stop.'};if($watcher.HasExited){throw 'A slow owned server shutdown lost the monitor before the server exit.'};Start-Sleep -Milliseconds 500}
    Assert-DiagnosticTest (!$watcher.HasExited) 'A slow owned server shutdown keeps monitoring alive beyond the old 10-second window'
    Assert-DiagnosticTest ((Read-DiagnosticTestStatus).State -eq 'Draining' -and @((Read-DiagnosticTestStatus).LivingIdentities|Where-Object{$_.ProcessId -eq $server.Id}).Count -eq 1) 'Stop is intent until the slow server actually exits'
    Stop-DiagnosticTestOwned (@($owned|Where-Object{$_.Identity.ProcessId -eq $server.Id})[0])
    $deadline=[DateTime]::UtcNow.AddSeconds(40)
    while(!$watcher.HasExited -and [DateTime]::UtcNow -lt $deadline){Test-DiagnosticBudget;Start-Sleep -Milliseconds 100}
    Assert-DiagnosticTest ($watcher.HasExited -and $watcher.ExitCode -eq 0 -and (Read-DiagnosticTestStatus).State -eq 'Stopped') 'Explicit stop drains accepted incidents and releases the hidden monitor'
    $forcedExit=@(Read-DiagnosticTestIncidents|Where-Object{$_.Process.Role -eq 'Server' -and $_.Kind -eq 'PLANNED_STOP'})
    Assert-DiagnosticTest ($forcedExit.Count -eq 1 -and $null -ne $forcedExit[0].ExitCode -and $forcedExit[0].ExitCode -ne 0 -and $forcedExit[0].Collection.State -eq 'Completed' -and $forcedExit[0].Bundle.State -eq 'Completed') 'A nonzero server exit after a stop request still completes evidence collection and packaging'
    $logLines=@([IO.File]::ReadAllLines($session.ClientMonitorLogPath)|ForEach-Object{$_|ConvertFrom-Json})
    Assert-DiagnosticTest ($logLines.Count -gt 0 -and !@($logLines|Where-Object{!$_.TimeUtc -or $_.RunId -ne $runId}).Count) 'Monitor log is valid JSONL with UTC and exact run identity'

    $cleanRunId=[Guid]::NewGuid().ToString('N');$sessionDirectory=Join-Path $serverRoot ('runtime/diagnostics/sessions/'+$cleanRunId);[void][IO.Directory]::CreateDirectory($sessionDirectory)
    $sessionPath=Join-Path $sessionDirectory 'session.json';$statusPath=Join-Path $sessionDirectory 'status.json'
    $cleanServer=Start-Process -FilePath $serverPath -ArgumentList @('server-stop-file','clean-stop.signal') -WindowStyle Hidden -PassThru
    $cleanServerIdentity=Add-DiagnosticTestOwned $cleanServer
    $cleanSession=@{Schema=1;RunId=$cleanRunId;ProjectRoot=$Root;ServerRoot=$serverRoot;ClientDirectory='';StartUtc=[DateTime]::UtcNow.ToString('o');Launcher=$null;Server=$cleanServerIdentity;ClientProcesses=@();ClientMonitorLogPath=(Join-Path $sessionDirectory 'monitor.jsonl')}
    Write-DiagnosticTestJson $sessionPath $cleanSession
    $arguments=@('-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',('"'+$entry+'"'),
        '-Root',('"'+$Root+'"'),'-ServerRoot',('"'+$serverRoot+'"'),'-RunId',$cleanRunId,
        '-SessionFile',('"'+$sessionPath+'"'),'-PostExitSeconds',10,'-PollMilliseconds',100)
    $watcher=Start-Process -FilePath $powershell -ArgumentList $arguments -WindowStyle Hidden -RedirectStandardOutput (Join-Path $Work 'clean-watcher.stdout.txt') -RedirectStandardError (Join-Path $Work 'clean-watcher.stderr.txt') -PassThru
    $null=Add-DiagnosticTestOwned $watcher
    Wait-DiagnosticTest {$status=Read-DiagnosticTestStatus;$status -and $status.ReceiptCoverage.Server.State -eq 'Bound'} 'Clean server identity was not bound' 10
    [IO.File]::WriteAllText((Join-Path $sessionDirectory 'stop.request'),'fixture planned stop',$utf8)
    [IO.File]::WriteAllText((Join-Path $serverRoot 'clean-stop.signal'),'fixture normal exit',$utf8)
    $deadline=[DateTime]::UtcNow.AddSeconds(25)
    while(!$watcher.HasExited -and [DateTime]::UtcNow -lt $deadline){Test-DiagnosticBudget;Start-Sleep -Milliseconds 100}
    $cleanStatus=Read-DiagnosticTestStatus
    $cleanExits=@(Read-DiagnosticTestIncidents)
    Assert-DiagnosticTest ($watcher.HasExited -and $watcher.ExitCode -eq 0 -and $cleanStatus.State -eq 'Stopped' -and $cleanStatus.ReceiptCoverage.Server.State -eq 'ExitObserved' -and $cleanStatus.PendingIncidents -eq 0 -and $cleanExits.Count -eq 1) 'A bound, planned zero-exit server drains to Stopped with a single persisted exit'
    $cleanExit=$cleanExits[0]
    Assert-DiagnosticTest ($cleanExit.Kind -eq 'PLANNED_STOP' -and $cleanExit.ExitCode -eq 0 -and $cleanExit.Process.Role -eq 'Server' -and $cleanExit.ProcessId -eq $cleanServerIdentity.ProcessId -and $cleanExit.ExecutablePath -eq $cleanServerIdentity.ExecutablePath -and $cleanExit.StartedUtcTicks -eq $cleanServerIdentity.StartedUtcTicks -and ([DateTime]$cleanExit.Collection.StopRequestedUtc) -le ([DateTime]$cleanExit.TimeUtc)) 'The normal stop records the actual exit time, stop request, exit code and exact server identity'
    $cleanLog=@([IO.File]::ReadAllLines($cleanSession.ClientMonitorLogPath)|ForEach-Object{$_|ConvertFrom-Json})
    Assert-DiagnosticTest ($cleanExit.Collection.State -eq 'MetadataOnly' -and $cleanExit.Collection.BudgetSeconds -eq 0 -and $cleanExit.Bundle.State -eq 'NotRequired' -and !$cleanExit.Artifacts.Count -and ($cleanLog.Outcome -contains 'DRAIN_PLANNED_SERVER_STOP') -and ($cleanLog.Outcome -notcontains 'COLLECTED') -and ![IO.Directory]::Exists((Join-Path $sessionDirectory 'bundles'))) 'The server-only normal stop uses the immediate drain and creates no incident bundle'

    # A non-null but incomplete root receipt is different from the initially
    # empty startup receipt: it must prevent a false all-owned-exited result.
    $badRunId=[Guid]::NewGuid().ToString('N');$sessionDirectory=Join-Path $serverRoot ('runtime/diagnostics/sessions/'+$badRunId);[IO.Directory]::CreateDirectory($sessionDirectory)|Out-Null
    $sessionPath=Join-Path $sessionDirectory 'session.json';$statusPath=Join-Path $sessionDirectory 'status.json'
    $badServer=Start-Process -FilePath $serverPath -WindowStyle Hidden -PassThru;$badServerIdentity=Add-DiagnosticTestOwned $badServer
    $badSession=@{Schema=1;RunId=$badRunId;ProjectRoot=$Root;ServerRoot=$serverRoot;ClientDirectory='';StartUtc=[DateTime]::UtcNow.ToString('o');Launcher=$null;Server=@{ProcessId=$badServerIdentity.ProcessId;ExecutablePath=$null;StartedUtcTicks=$badServerIdentity.StartedUtcTicks};ClientProcesses=@();ClientMonitorLogPath=(Join-Path $sessionDirectory 'monitor.jsonl')}
    Write-DiagnosticTestJson $sessionPath $badSession
    $arguments=@('-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',('"'+$entry+'"'),
        '-Root',('"'+$Root+'"'),'-ServerRoot',('"'+$serverRoot+'"'),'-RunId',$badRunId,
        '-SessionFile',('"'+$sessionPath+'"'),'-PostExitSeconds',2,'-PollMilliseconds',100,'-ShutdownBudgetSeconds',15)
    $watcher=Start-Process -FilePath $powershell -ArgumentList $arguments -WindowStyle Hidden -RedirectStandardOutput (Join-Path $Work 'unresolved-watcher.stdout.txt') -RedirectStandardError (Join-Path $Work 'unresolved-watcher.stderr.txt') -PassThru
    $null=Add-DiagnosticTestOwned $watcher
    Wait-DiagnosticTest {$status=Read-DiagnosticTestStatus;$status -and $status.State -eq 'Ready' -and $status.ReceiptCoverage.Server.State -eq 'Incomplete'} 'Incomplete non-null server receipt was not recorded' 10
    Assert-DiagnosticTest ((Read-DiagnosticTestStatus).ObservationGap -and (Read-DiagnosticTestStatus).UnresolvedReceiptRoles -contains 'Server' -and !(Read-DiagnosticTestStatus).Tracked.Count -and !$badServer.HasExited) 'Missing server path is an explicit ownership gap and never grants ownership by name'
    [IO.File]::WriteAllText((Join-Path $sessionDirectory 'stop.request'),'incomplete identity shutdown fixture',$utf8)
    $deadline=[DateTime]::UtcNow.AddSeconds(22)
    while(!$watcher.HasExited -and [DateTime]::UtcNow -lt $deadline){Test-DiagnosticBudget;Start-Sleep -Milliseconds 100}
    $unresolvedStatus=Read-DiagnosticTestStatus
    Assert-DiagnosticTest ($watcher.HasExited -and $watcher.ExitCode -eq 1 -and $unresolvedStatus.State -eq 'Failed' -and $unresolvedStatus.ObservationGap -and $unresolvedStatus.ReceiptCoverage.Server.State -eq 'Incomplete' -and [IO.File]::Exists($sessionPath) -and !$badServer.HasExited) 'An unresolved non-null receipt expires its shutdown budget as Failed, retaining the receipt and living unowned server'
    Assert-DiagnosticTest ([IO.File]::ReadAllText($badSession.ClientMonitorLogPath).Contains('unresolved non-null receipts')) 'Shutdown failure explains the unresolved receipt instead of claiming Stopped'
}catch{$failure=$_.Exception.ToString()+"`n"+$_.ScriptStackTrace}
finally{
    if($sessionDirectory -and (Test-Path -LiteralPath $sessionDirectory)){[IO.File]::WriteAllText((Join-Path $sessionDirectory 'stop.request'),'fixture cleanup',$utf8)}
    foreach($record in $owned){try{Stop-DiagnosticTestOwned $record}catch{if(!$failure){$failure=$_.Exception.Message}else{$failure+="`ncleanup: "+$_.Exception.Message}}finally{$record.Process.Dispose()}}
    # Only children with a verified fixture-directory path are candidates; their
    # actual PID/path/start-time identity is acquired again before termination.
    if($client){foreach($candidate in @(Get-CimInstance Win32_Process -ErrorAction SilentlyContinue|Where-Object{$_.ExecutablePath -and $_.ExecutablePath.StartsWith($client+'\',[StringComparison]::OrdinalIgnoreCase)})){
        try{$process=Get-Process -Id $candidate.ProcessId -ErrorAction Stop;$record=@{Process=$process;Identity=(Get-DiagnosticTestIdentity $process)};Stop-DiagnosticTestOwned $record;$process.Dispose()}catch{if(!$failure){$failure=$_.Exception.Message}}
    }}
    $clock.Stop()
    $result=[ordered]@{Schema=1;State=$(if($failure){'Failed'}else{'Passed'});Root=$Root;Work=$Work;Checks=$checks.ToArray();ElapsedSeconds=[Math]::Round($clock.Elapsed.TotalSeconds,3);MaximumWorkingSetMiB=[Math]::Round($maximumWorkingSet/1MB,2);Failure=$failure;ClientUI='NOT_OBSERVED';ActualDNF='NOT_RUN';RealPVF='NOT_READ';MachineWER='NOT_MODIFIED';ScriptSHA256=@{Test=(Get-FileHash -LiteralPath $PSCommandPath -Algorithm SHA256).Hash;Monitor=(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'Client-Diagnostics.ps1') -Algorithm SHA256).Hash;MiniDump=(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'Read-MiniDump.ps1') -Algorithm SHA256).Hash;WER=(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'Configure-CrashDumps.ps1') -Algorithm SHA256).Hash}}
    Write-DiagnosticTestJson (Join-Path $Work 'result.json') $result
}
if($failure){[Console]::Error.WriteLine($failure);Write-Host ('Evidence: '+$Work);exit 1}
Write-Host ('PASS: '+$checks.Count+' checks; '+$result.ElapsedSeconds+'s; '+$Work);exit 0
