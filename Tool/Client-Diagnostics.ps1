[CmdletBinding()]
param([string]$Root='', [string]$ServerRoot='', [string]$RunId='', [string]$SessionFile='',
    [ValidateRange(1,10)][int]$PostExitSeconds=8, [ValidateRange(50,1000)][int]$PollMilliseconds=200,
    [ValidateRange(15,120)][int]$ShutdownBudgetSeconds=45,
    [switch]$Library)
$ErrorActionPreference='Stop'
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Management/Microsoft.PowerShell.Management.psd1')
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Diagnostics/Microsoft.PowerShell.Diagnostics.psd1')
Import-Module (Join-Path $PSHOME 'Modules/CimCmdlets/CimCmdlets.psd1')
[AppContext]::SetSwitch('Switch.System.IO.UseLegacyPathHandling',$false)
[AppContext]::SetSwitch('Switch.System.IO.BlockLongPaths',$false)

function Convert-DiagnosticProcessId([string]$Value){
    if($Value -match '^0x[0-9a-f]+$'){return [Convert]::ToInt64($Value.Substring(2),16)}
    $number=0L;if([long]::TryParse($Value,[ref]$number)){return $number};return $null
}
function Test-DiagnosticApplicationEvent {
    param([string]$Xml,$Incident,[string[]]$ConfirmedReportIds=@())
    try{
        $document=[xml]$Xml;$ns=[Xml.XmlNamespaceManager]::new($document.NameTable);$ns.AddNamespace('e','http://schemas.microsoft.com/win/2004/08/events/event')
        $eventId=[int]$document.SelectSingleNode('/e:Event/e:System/e:EventID',$ns).InnerText
        $time=[DateTime]::Parse($document.SelectSingleNode('/e:Event/e:System/e:TimeCreated',$ns).GetAttribute('SystemTime')).ToUniversalTime()
        $provider=$document.SelectSingleNode('/e:Event/e:System/e:Provider',$ns).GetAttribute('Name')
        if(($eventId -eq 1000 -and $provider -ne 'Application Error') -or ($eventId -eq 1001 -and $provider -ne 'Windows Error Reporting') -or $eventId -notin @(1000,1001)){return $null}
        $start=[DateTime]::new([long]$Incident.StartedUtcTicks,[DateTimeKind]::Utc);$exitTime=[DateTime]::Parse($Incident.TimeUtc).ToUniversalTime()
        if($time -lt $start -or $time -lt $exitTime.AddMinutes(-2) -or $time -gt $exitTime.AddSeconds(12)){return $null}
        $data=@{};foreach($node in $document.SelectNodes('/e:Event/e:EventData/e:Data',$ns)){$data[$node.GetAttribute('Name')]=$node.InnerText}
        $appPath=if($data.ContainsKey('AppPath')){$data.AppPath}elseif($data.ContainsKey('ApplicationPath')){$data.ApplicationPath}else{''}
        $processId=if($data.ContainsKey('ProcessId')){Convert-DiagnosticProcessId $data.ProcessId}elseif($data.ContainsKey('PID')){Convert-DiagnosticProcessId $data.PID}else{$null}
        $reportId=if($data.ContainsKey('ReportId')){$data.ReportId}elseif($data.ContainsKey('IntegratorReportId')){$data.IntegratorReportId}else{''}
        $pathMatches=$appPath -and [string]::Equals($appPath,[string]$Incident.ExecutablePath,[StringComparison]::OrdinalIgnoreCase)
        $match=$pathMatches -and $processId -eq [long]$Incident.ProcessId
        if($data.ContainsKey('ProcessCreationTime') -and $data.ProcessCreationTime){
            $creation=Convert-DiagnosticProcessId $data.ProcessCreationTime
            if($creation){$match=$match -and [DateTime]::FromFileTimeUtc($creation).Ticks -eq [long]$Incident.StartedUtcTicks}
        }
        if(!$match -and $eventId -eq 1001 -and $reportId -and $reportId -in $ConfirmedReportIds){
            # WER 1001 often omits PID; a report ID already bound by exact 1000
            # identity can supply the link. Conflicting paths are rejected.
            $match=(!$appPath -or $pathMatches)
        }
        if(!$match){return $null}
        [pscustomobject]@{EventId=$eventId;TimeUtc=$time.ToString('o');ReportId=$reportId;Provider=$provider;Correlation=$(if($processId -eq $Incident.ProcessId -and $pathMatches){'EXACT_PID_PATH_TIME'}else{'REPORT_ID_FROM_EXACT_1000'});RecordId=$document.SelectSingleNode('/e:Event/e:System/e:EventRecordID',$ns).InnerText}
    }catch{return $null}
}

function Convert-DiagnosticNativeIOPath([string]$Path){
    if($Path.StartsWith('\\?\')){return $Path};$full=[IO.Path]::GetFullPath($Path)
    if($full.StartsWith('\\')){return '\\?\UNC\'+$full.Substring(2)};return '\\?\'+$full
}
if(!('ClientDiagnosticNativeFile' -as [type])){
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
public static class ClientDiagnosticNativeFile {
    [DllImport("kernel32.dll", EntryPoint="GetFinalPathNameByHandleW", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint length, uint flags);
    [DllImport("kernel32.dll", EntryPoint="QueryFullProcessImageNameW", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern bool QueryFullProcessImageName(IntPtr handle, uint flags, StringBuilder path, ref uint length);
    public static string ProcessPath(IntPtr handle) {
        var path=new StringBuilder(32768);uint size=(uint)path.Capacity;
        if(!QueryFullProcessImageName(handle,0,path,ref size)) throw new Win32Exception(Marshal.GetLastWin32Error());
        if(size==0) throw new InvalidOperationException("Process image path is unavailable.");
        return path.ToString();
    }
    public static string FinalPath(SafeFileHandle handle) {
        var path=new StringBuilder(32768);
        uint size=GetFinalPathNameByHandle(handle,path,(uint)path.Capacity,0);
        if(size==0) throw new Win32Exception(Marshal.GetLastWin32Error());
        if(size>=path.Capacity) throw new InvalidOperationException("Native source final path exceeds the bounded path buffer.");
        return path.ToString();
    }
}
'@
}
function Assert-DiagnosticNativeSourcePath([string]$Path){
    $current=[IO.Path]::GetFullPath($Path);$depth=0
    while($current){
        if(++$depth -gt 256){throw 'NATIVE_SOURCE_PATH_REJECTED: parent chain exceeds the 256-component budget.'}
        try{
            $attributes=[IO.File]::GetAttributes((Convert-DiagnosticNativeIOPath $current))
            if(($attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw ('NATIVE_SOURCE_PATH_REJECTED: REPARSE_POINT at '+$current)}
        }catch{
            $cause=$_.Exception.GetBaseException()
            if($cause -isnot [IO.FileNotFoundException] -and $cause -isnot [IO.DirectoryNotFoundException]){throw}
        }
        $parent=[IO.Path]::GetDirectoryName($current)
        if(!$parent -or [string]::Equals($parent,$current,[StringComparison]::OrdinalIgnoreCase)){break};$current=$parent
    }
}
function Open-DiagnosticNativeSource([string]$Path){
    Assert-DiagnosticNativeSourcePath $Path
    $stream=[IO.FileStream]::new((Convert-DiagnosticNativeIOPath $Path),'Open','Read',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    try{
        # Check again after open, then verify the opened handle itself before any
        # Read. A replaced link cannot redirect the reader to an external target.
        Assert-DiagnosticNativeSourcePath $Path
        $actual=[ClientDiagnosticNativeFile]::FinalPath($stream.SafeFileHandle)
        $approved=Convert-DiagnosticNativeIOPath $Path
        if(![string]::Equals($actual,$approved,[StringComparison]::OrdinalIgnoreCase)){throw ('NATIVE_SOURCE_PATH_REJECTED: opened handle resolves outside the approved path '+$Path)}
        return $stream
    }catch{$stream.Dispose();throw}
}
function Get-DiagnosticNativeLogBaseline([string]$Path){
    $value=[ordered]@{Path=$Path;Exists=$false;Length=0L;ModifiedUtc=$null;Bytes=[byte[]]@();BytesRead=0L;FullBaselineCovered=$true;State='Missing';Error=$null}
    $stream=$null
    try{
        $io=Convert-DiagnosticNativeIOPath $Path
        Assert-DiagnosticNativeSourcePath $Path
        if(![IO.File]::Exists($io)){return [pscustomobject]$value}
        $info=[IO.FileInfo]::new($io);$value.Exists=$true;$value.Length=$info.Length;$value.ModifiedUtc=$info.LastWriteTimeUtc.ToString('o')
        $size=[int][Math]::Min(1MB,$info.Length);$value.Bytes=New-Object byte[] $size
        $stream=Open-DiagnosticNativeSource $Path;$offset=0
        while($offset -lt $size){$read=$stream.Read($value.Bytes,$offset,$size-$offset);if(!$read){throw 'Native log changed while capturing its bounded baseline.'};$offset+=$read;$value.BytesRead+=$read}
        Assert-DiagnosticNativeSourcePath $Path
        $after=[IO.FileInfo]::new($io)
        if($after.Length -ne $value.Length -or $after.LastWriteTimeUtc.ToString('o') -cne $value.ModifiedUtc){throw 'Native log changed while capturing its bounded baseline.'}
        $value.FullBaselineCovered=($size -eq $info.Length);$value.State='Captured'
    }catch{$value.State='Failed';$value.Error=$_.Exception.Message}
    finally{if($stream){$stream.Dispose()}}
    return [pscustomobject]$value
}
function Get-DiagnosticNativeLogWindow($Baseline){
    $current=Get-DiagnosticNativeLogBaseline $Baseline.Path
    $value=[ordered]@{State='Unchanged';Source=$current;Window='UNCHANGED_BYTES';StartOffset=0L;EndOffset=0L;BaselineLength=$Baseline.Length;BaselineModifiedUtc=$Baseline.ModifiedUtc;SourceChanged=$false;AppendVerification='FULL_BASELINE_BYTES';Error=$null}
    if($current.State -eq 'Failed' -or $Baseline.State -eq 'Failed'){$value.State='Failed';$value.Error=if($current.State -eq 'Failed'){$current.Error}else{$Baseline.Error};return [pscustomobject]$value}
    if(!$current.Exists){return [pscustomobject]$value}
    if(!$Baseline.Exists){$value.State='Available';$value.Window='NEW_FILE_BYTES';$value.EndOffset=$current.Length;return [pscustomobject]$value}
    if(!$Baseline.FullBaselineCovered){$value.AppendVerification='BOUNDED_PREFIX_ONLY_POTENTIAL_REWRITE_GAP'}
    $overlap=[Math]::Min($current.Bytes.Length,$Baseline.Bytes.Length);$firstDifference=-1L
    for($index=0;$index -lt $overlap;$index++){if($current.Bytes[$index] -ne $Baseline.Bytes[$index]){$firstDifference=$index;break}}
    if($firstDifference -lt 0 -and $current.Length -eq $Baseline.Length -and $current.FullBaselineCovered -and $Baseline.FullBaselineCovered){return [pscustomobject]$value}
    if($firstDifference -lt 0 -and $current.Length -eq $Baseline.Length -and !$Baseline.FullBaselineCovered){
        # No bytes from an unobserved historical suffix may be presented as new.
        $value.State='Unverified';$value.Window='UNVERIFIED_SUFFIX_CHANGE';$value.Error='Only the first 1 MiB of the baseline was retained; unchanged suffix bytes cannot be proven.'
        return [pscustomobject]$value
    }
    $value.State='Available'
    if($firstDifference -lt 0 -and $current.Length -ge $Baseline.Length){
        $value.Window='SESSION_APPEND_BYTES';$value.StartOffset=$Baseline.Length;$value.EndOffset=$current.Length
        if(!$Baseline.FullBaselineCovered){$value.AppendVerification='BOUNDED_PREFIX_ONLY_POTENTIAL_REWRITE_GAP'}
    }else{
        $value.Window='SESSION_REWRITTEN_BYTES';$value.SourceChanged=$true
        $value.StartOffset=if($firstDifference -ge 0){$firstDifference}else{0L};$value.EndOffset=$current.Length
        if($current.FullBaselineCovered -and $Baseline.FullBaselineCovered -and $current.Length -eq $Baseline.Length){
            $lastDifference=$current.Bytes.Length-1
            while($lastDifference -ge $value.StartOffset -and $current.Bytes[$lastDifference] -eq $Baseline.Bytes[$lastDifference]){$lastDifference--}
            $value.EndOffset=$lastDifference+1L
        }
    }
    return [pscustomobject]$value
}
function Read-DiagnosticBugTrace {
    [CmdletBinding()]
    param([Parameter(Mandatory=$true)][string]$Path,[ValidateSet('TIME_WINDOW_CANDIDATE','HISTORICAL_CONTEXT')][string]$Association='HISTORICAL_CONTEXT')
    $stream=$null
    $result=[ordered]@{State='NoRecognizedASCIIFields';SourceEncoding='UNKNOWN_RAW_BYTES';Parser='ASCII_TOKENS_ONLY';Association=$Association;RootCause='UNKNOWN';ReportedException=@();BytesRead=0L;OmittedBytes=0L;Error=$null}
    try{
        $stream=Open-DiagnosticNativeSource $Path
        $size=[int][Math]::Min(1MB,$stream.Length);$result.OmittedBytes=[Math]::Max(0L,$stream.Length-$size);$bytes=New-Object byte[] $size;$read=0
        while($read -lt $size){$got=$stream.Read($bytes,$read,$size-$read);if(!$got){throw 'Native text report changed during token extraction.'};$read+=$got;$result.BytesRead+=$got}
        # Latin-1 is used only as a reversible byte-to-character mapping for the
        # ASCII grammar. It is explicitly not a guess at the file's encoding.
        $text=[Text.Encoding]::GetEncoding(28591).GetString($bytes)
        $blocks=[regex]::Split($text,'(?m)(?=^MiniDumpType\s*:)');$reports=[Collections.Generic.List[object]]::new()
        foreach($block in $blocks){
            $code=[regex]::Match($block,'(?m)^ExceptionCode\s*:\s*(0x[0-9A-Fa-f]+)\s*;');$address=[regex]::Match($block,'(?m)^ExceptionAddress\s*:\s*(0x[0-9A-Fa-f]+)\s*;')
            if(!$code.Success -and !$address.Success){continue}
            if($reports.Count -ge 32){$result.State='PartialReportLimit';break}
            $time=[regex]::Match($block,'(?m)^Time\s*:\s*([^;\r\n]+)\s*;');$thread=[regex]::Match($block,'(?m)^Thread ID\s*:\s*(0x[0-9A-Fa-f]+)\s*;');$frames=@()
            $frameMatches=[regex]::Matches($block,'(?m)^\[(0x[0-9A-Fa-f]+)\]:\[(0x[0-9A-Fa-f]+)\]:\[([\x20-\x7E]+?)\]:\[([^\r\n]*)\]\s*;')
            foreach($match in $frameMatches){
                if($frames.Count -ge 256){break}
                $frames+=@{AddressRaw=$match.Groups[1].Value;ModuleBaseRaw=$match.Groups[2].Value;ModuleNameRaw=$match.Groups[3].Value;ArgumentsRaw=$match.Groups[4].Value;AddressSemantics='RAW_NOT_NORMALIZED'}
            }
            $reports.Add(@{ReportedTimeRaw=$time.Groups[1].Value;ReportedTimeZone='UNSPECIFIED_BY_SOURCE';ThreadIdRaw=$thread.Groups[1].Value;ExceptionCodeRaw=$code.Groups[1].Value;ExceptionAddressRaw=$address.Groups[1].Value;AddressSemantics='RAW_NOT_NORMALIZED';Frames=$frames;OmittedFrames=[Math]::Max(0,$frameMatches.Count-$frames.Count);ProcessId=$null;Association=$Association;RootCause='UNKNOWN';Conclusion='REPORTED_EXCEPTION_UNVERIFIED'})
        }
        $result.ReportedException=$reports.ToArray();if($reports.Count -and $result.State -ne 'PartialReportLimit'){$result.State='ReportedExceptionTokens'}
    }catch{$result.State='Failed';$result.Error=$_.Exception.Message}finally{if($stream){$stream.Dispose()}}
    return [pscustomobject]$result
}

if($Library){return}
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
$Root=[IO.Path]::GetFullPath($Root).TrimEnd('\','/')
if(!$ServerRoot){$ServerRoot=Join-Path $Root 'Server'}
$ServerRoot=[IO.Path]::GetFullPath($ServerRoot).TrimEnd('\','/')
if($RunId -notmatch '^[0-9a-f]{32}$'){throw 'RunId must be a lowercase Guid N identifier.'}
$sessionDirectory=Join-Path $ServerRoot ('runtime/diagnostics/sessions/'+$RunId)
$expectedSession=Join-Path $sessionDirectory 'session.json'
if(!$SessionFile){$SessionFile=$expectedSession}
if(![string]::Equals([IO.Path]::GetFullPath($SessionFile),$expectedSession,[StringComparison]::OrdinalIgnoreCase)){throw 'SessionFile must match ServerRoot/runtime/diagnostics/sessions/RunId/session.json.'}
$allowedServer=Join-Path $Root 'Server';$allowedWork=([IO.Path]::GetFullPath((Join-Path $Root 'Work'))).TrimEnd('\')+'\'
if(![string]::Equals($ServerRoot,$allowedServer,[StringComparison]::OrdinalIgnoreCase) -and !$ServerRoot.StartsWith($allowedWork,[StringComparison]::OrdinalIgnoreCase)){throw 'ServerRoot must belong to this project or its isolated Work directory.'}
. (Join-Path $PSScriptRoot 'Read-MiniDump.ps1') -Library
. (Join-Path $PSScriptRoot 'Bounded-Logs.ps1')
$utf8=[Text.UTF8Encoding]::new($false)
$statusPath=Join-Path $sessionDirectory 'status.json';$stopPath=Join-Path $sessionDirectory 'stop.request'
$tracked=@{};$pending=@{};$baselineFiles=@{};$newFiles=@{};$claimedFiles=@{};$hashCache=@{};$nativeLogBaselines=@{};$nativeLogInitial=@{};$incidents=[Collections.Generic.List[object]]::new()
$receiptCoverage=@{Launcher=@{Role='Launcher';State='None';IdentityKey=$null;ExecutablePath=$null};Server=@{Role='Server';State='None';IdentityKey=$null;ExecutablePath=$null}}
$issues=[Collections.Generic.List[string]]::new();$omittedIssueCount=0L;$totalIncidentCount=0L;$failedBundles=0L;$incompleteIncidents=0L;$hashedBytes=0L;$source=$null;$stopUtc=$null;$drainDeadline=$null;$shutdownDeadline=$null;$lastHeartbeat=[DateTime]::MinValue;$lastFileScan=[DateTime]::MinValue;$monitorLog=$null
$state='Starting';$start=[DateTime]::UtcNow;$clientDirectory='';$monitorIdentity=$null;$maximumLoopMilliseconds=0.0;$maximumFileScanGapMilliseconds=0.0;$lastFileScanCompleted=[DateTime]::MinValue;$fileScanCount=0L

function Write-DiagnosticJson([string]$Path,$Value){
    if([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($Path)) -eq $sessionDirectory){
        Write-BoundedMetadataJson $ServerRoot $Path $Value 20 @($SessionFile,$statusPath);return
    }
    $temporary=Join-Path ([IO.Path]::GetDirectoryName($Path)) ('.w-'+[Guid]::NewGuid().ToString('N').Substring(0,12)+'.tmp')
    $sourcePath=Convert-DiagnosticIOPath $temporary;$targetPath=Convert-DiagnosticIOPath $Path
    try{
        [IO.File]::WriteAllText($sourcePath,($Value|ConvertTo-Json -Depth 20),$utf8)
        Move-DiagnosticAtomicFile $sourcePath $targetPath
    }finally{if([IO.File]::Exists($sourcePath)){[IO.File]::Delete($sourcePath)}}
}
function Read-DiagnosticSession{
    # The owner atomically replaces a complete receipt. Read one version and
    # allow replacement while the handle is open. Only sharing conflicts retry.
    $path=Convert-DiagnosticIOPath $SessionFile
    for($attempt=0;;$attempt++){
        try{
            $stream=[IO.File]::Open($path,[IO.FileMode]::Open,[IO.FileAccess]::Read,([IO.FileShare]::Read -bor [IO.FileShare]::Delete))
            break
        }catch{
            $cause=$_.Exception.GetBaseException()
            if($attempt -ge 5 -or $cause -isnot [IO.IOException] -or ($cause.HResult -band 65535) -notin 32,33){throw}
            Start-Sleep -Milliseconds 20
        }
    }
    try{
        $reader=[IO.StreamReader]::new($stream,$utf8,$true)
        try{$raw=$reader.ReadToEnd()}finally{$reader.Dispose()}
    }finally{$stream.Dispose()}
    $value=$raw|ConvertFrom-Json
    if($value.RunId -cne $RunId -or ![string]::Equals([string]$value.ProjectRoot,$Root,[StringComparison]::OrdinalIgnoreCase) -or ![string]::Equals([string]$value.ServerRoot,$ServerRoot,[StringComparison]::OrdinalIgnoreCase)){throw 'Session receipt does not match Root, ServerRoot and RunId.'}
    if($clientDirectory -and ![string]::Equals([string]$value.ClientDirectory,$clientDirectory,[StringComparison]::OrdinalIgnoreCase)){throw 'ClientDirectory changed after monitoring began.'}
    return $value
}
function Write-DiagnosticLog([string]$Message,[string]$Exception='',$Data=$null,[int]$TargetProcessId=0){
    if($monitorLog){Write-BoundedMetadataText $ServerRoot $logPath ([ordered]@{TimeUtc=[DateTime]::UtcNow.ToString('o');RunId=$RunId;ProcessId=$(if($TargetProcessId){$TargetProcessId}else{$PID});MonitorProcessId=$PID;Outcome=($Message.Split(' ')[0]);Message=$Message;Exception=$Exception;Data=$Data}|ConvertTo-Json -Depth 12 -Compress) $true @($SessionFile,$statusPath)}
}
function Add-DiagnosticIssue([string]$Message){if(!$issues.Contains($Message)){if($issues.Count -lt 64){$issues.Add($Message)}else{$script:omittedIssueCount++};Write-DiagnosticLog ('ISSUE '+$Message)}}
function Save-DiagnosticStatus([string]$State){
    $unresolved=@($receiptCoverage.Values|Where-Object{$_.State -notin @('None','Bound','ExitObserved')})
    Write-DiagnosticJson $statusPath ([ordered]@{Schema=1;Id=$RunId;RunId=$RunId;State=$State;ProcessId=$PID;ExecutablePath=$monitorIdentity.ExecutablePath;StartedUtcTicks=$monitorIdentity.StartedUtcTicks;UpdatedUtc=[DateTime]::UtcNow.ToString('o');Tracked=@($tracked.Values|ForEach-Object{$_.Identity});LivingIdentities=@($tracked.Values|Where-Object{!$_.Handle.HasExited}|ForEach-Object{$_.Identity});ReceiptCoverage=$receiptCoverage;UnresolvedReceiptRoles=@($unresolved|ForEach-Object{$_.Role});UnresolvedReceiptIdentities=$unresolved;Pending=$pending.Count;Incidents=$totalIncidentCount;RetainedIncidents=$incidents.Count;PendingIncidents=@($incidents|Where-Object{!$_.Finalized -or $_.Value.Bundle.State -eq 'Running'}).Count;FailedBundles=$failedBundles;IncompleteIncidents=$incompleteIncidents;CollectedIncomplete=($incompleteIncidents -gt 0);FileScanCount=$fileScanCount;MaximumLoopMilliseconds=[Math]::Round($maximumLoopMilliseconds,3);MaximumFileScanGapMilliseconds=[Math]::Round($maximumFileScanGapMilliseconds,3);Issues=$issues.ToArray();OmittedIssueCount=$omittedIssueCount;FullIssueHistory=$logPath;PotentialShortLivedProcessGap=(@($issues|Where-Object{$_ -match 'birth|Birth|observation|Observation|short|gap|Gap|limit'}).Count -gt 0);ObservationGap=($State -eq 'Failed' -or $unresolved.Count -gt 0 -or @($issues|Where-Object{$_ -match 'gap|Gap'}).Count -gt 0);ObservationCoverage='BEST_EFFORT_PASSIVE_HANDLES';PostExitSeconds=$PostExitSeconds;ShutdownBudgetSeconds=$ShutdownBudgetSeconds;ShutdownDeadlineUtc=$(if($shutdownDeadline){$shutdownDeadline.ToString('o')}else{$null});PassiveMonitor=$true;DebuggerAttached=$false})
}
function Get-DiagnosticHash([string]$Path){
    $current=[IO.FileInfo]::new((Convert-DiagnosticIOPath $Path))
    $changed=$hashCache.ContainsKey($Path) -and ($hashCache[$Path].Length -ne $current.Length -or $hashCache[$Path].ModifiedUtcTicks -ne $current.LastWriteTimeUtc.Ticks)
    if($hashCache.ContainsKey($Path) -and !$changed){return $hashCache[$Path]}
    $value=[ordered]@{Path=$Path;SHA256=$null;State='Unavailable';Length=$null;ModifiedUtcTicks=$current.LastWriteTimeUtc.Ticks;SourceChanged=$changed;PreviousSHA256=$(if($changed){$hashCache[$Path].SHA256}else{$null});IdentityScope='ON_DISK_FILE_NOT_LOADED_MEMORY';Error=$null}
    $file=$null;$sha=$null
    try{
        $info=[IO.FileInfo]::new((Convert-DiagnosticIOPath $Path));$value.Length=$info.Length
        if($info.Length -gt 128MB){throw 'Module exceeds the 128-MiB per-file hash budget.'}
        if($hashedBytes+$info.Length -gt 512MB){throw 'Session module hashes exceed the 512-MiB read budget.'}
        $file=[IO.FileStream]::new((Convert-DiagnosticIOPath $Path),'Open','Read',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete));$sha=[Security.Cryptography.SHA256]::Create()
        $value.SHA256=([BitConverter]::ToString($sha.ComputeHash($file))).Replace('-','');$value.State='Hashed';$script:hashedBytes+=$info.Length
    }catch{$value.Error=$_.Exception.Message}finally{if($sha){$sha.Dispose()};if($file){$file.Dispose()}}
    $hashCache[$Path]=$value;return $value
}
function Add-DiagnosticHandle($Handle,[string]$Role,$Parents=@()){
    if(!$Handle){return $false}
    $key=[string]$Handle.ProcessId+':'+$Handle.StartedUtcTicks
    if($tracked.ContainsKey($key)){$Handle.Dispose();return $true}
    $identity=[ordered]@{ProcessId=$Handle.ProcessId;ExecutablePath=$Handle.ExecutablePath;StartedUtcTicks=$Handle.StartedUtcTicks;ParentProcessId=$Handle.ParentProcessId;Role=$Role;ParentChain=@($Parents)}
    $tracked[$key]=@{Identity=$identity;Handle=$Handle;Health=[Collections.Generic.List[object]]::new();TotalHealthSamples=0L;Timeline=@(@{TimeUtc=[DateTime]::UtcNow.ToString('o');State='Observed';Source=$Handle.Source});Modules=@();LastModuleSample=[DateTime]::MinValue;ModuleStatus='NotSampled';ExitObserved=$false;ExitUtc=$null}
    Write-DiagnosticLog ('OBSERVED '+$Role+' '+$key+' '+$Handle.ExecutablePath)
    return $true
}
function Bind-DiagnosticIdentity($Identity,[string]$Role){
    if(!$Identity){$receiptCoverage[$Role]=@{Role=$Role;State='None';IdentityKey=$null;ExecutablePath=$null};return}
    $path=if($Identity.ExecutablePath){[string]$Identity.ExecutablePath}else{[string]$Identity.Path}
    $key=[string]$Identity.ProcessId+':'+$Identity.StartedUtcTicks
    $previous=$receiptCoverage[$Role]
    if(!$path -or !$Identity.StartedUtcTicks -or !$Identity.ProcessId){
        $receiptCoverage[$Role]=@{Role=$Role;State='Incomplete';IdentityKey=$key;ExecutablePath=$path;ProcessId=$Identity.ProcessId;StartedUtcTicks=$Identity.StartedUtcTicks;Reason='Non-null receipt lacks executable path, PID or creation time.'}
        Add-DiagnosticIssue ('Incomplete '+$Role+' receipt identity.');return
    }
    if($tracked.ContainsKey($key)){
        $record=$tracked[$key]
        if(![string]::Equals($record.Identity.ExecutablePath,$path,[StringComparison]::OrdinalIgnoreCase)){$receiptCoverage[$Role]=@{Role=$Role;State='Mismatch';IdentityKey=$key;ExecutablePath=$path;ProcessId=$Identity.ProcessId;StartedUtcTicks=$Identity.StartedUtcTicks;Reason='Receipt path differs from the bound process.'};Add-DiagnosticIssue ('Identity mismatch for '+$Role+' '+$key+'.');return}
        $receiptCoverage[$Role]=@{Role=$Role;State=$(if($record.ExitObserved){'ExitObserved'}else{'Bound'});IdentityKey=$key;ExecutablePath=$path;ProcessId=$Identity.ProcessId;StartedUtcTicks=$Identity.StartedUtcTicks};return
    }
    # A previously observed exit remains proved after its detailed history has
    # been released. Coverage retains at most the two current root receipts.
    if($previous.State -eq 'ExitObserved' -and $previous.IdentityKey -eq $key -and [string]::Equals($previous.ExecutablePath,$path,[StringComparison]::OrdinalIgnoreCase)){return}
    $receiptCoverage[$Role]=@{Role=$Role;State='Unresolved';IdentityKey=$key;ExecutablePath=$path;ProcessId=$Identity.ProcessId;StartedUtcTicks=$Identity.StartedUtcTicks;Reason='The exact receipt identity has not been bound to an open process handle.'}
    $handle=$null
    if($pending.ContainsKey($key)){$handle=$pending[$key];$pending.Remove($key)}else{$handle=[ClientDiagnosticHandle]::TryOpen([int]$Identity.ProcessId,0,'Receipt')}
    if($handle){
        if($handle.StartedUtcTicks -eq [long]$Identity.StartedUtcTicks -and [string]::Equals($handle.ExecutablePath,$path,[StringComparison]::OrdinalIgnoreCase)){
            if(Add-DiagnosticHandle $handle $Role){$receiptCoverage[$Role].State='Bound';$receiptCoverage[$Role].Remove('Reason')}
        }else{$handle.Dispose();$receiptCoverage[$Role].State='Mismatch';$receiptCoverage[$Role].Reason='Open process path or creation time differs from the receipt.';Add-DiagnosticIssue ('Identity mismatch for '+$Role+' '+$key+'.')}
    }else{Add-DiagnosticIssue ('Handle unavailable for '+$Role+' '+$key+'; a process may have exited before receipt binding.')}
}
function Bind-DiagnosticChildren{
    $changed=$true
    while($changed){
        $changed=$false
        foreach($key in @($pending.Keys)){
            $candidate=$pending[$key]
            foreach($parent in @($tracked.Values|Where-Object{$_.Identity.Role -ne 'Server' -and $_.Identity.ProcessId -eq $candidate.ParentProcessId})){
                $end=if($parent.Handle.HasExited){$parent.Handle.ExitUtcTicks}else{[long]::MaxValue}
                if($candidate.StartedUtcTicks -ge $parent.Identity.StartedUtcTicks -and $candidate.StartedUtcTicks -le $end){
                    $chain=@($parent.Identity.ParentChain)+@(@{ProcessId=$parent.Identity.ProcessId;ExecutablePath=$parent.Identity.ExecutablePath;StartedUtcTicks=$parent.Identity.StartedUtcTicks})
                    $role=if([IO.Path]::GetFileName($candidate.ExecutablePath) -ieq 'DNF.exe'){'Client'}else{'ClientChild'}
                    [void](Add-DiagnosticHandle $candidate $role $chain);$pending.Remove($key);$changed=$true;break
                }
            }
            if($pending.ContainsKey($key) -and [DateTime]::UtcNow.Ticks-$candidate.StartedUtcTicks -gt [TimeSpan]::FromSeconds(30).Ticks){$candidate.Dispose();$pending.Remove($key);Add-DiagnosticIssue 'Unbound client-directory process discarded; no verified launcher parent chain.'}
        }
    }
}
function Sample-DiagnosticProcess($Record){
    if($Record.Handle.HasExited){return}
    $process=$null
    try{
        $process=Get-Process -Id $Record.Identity.ProcessId -ErrorAction Stop
        if($process.StartTime.ToUniversalTime().Ticks -ne $Record.Identity.StartedUtcTicks){return}
        $sample=[ordered]@{TimeUtc=[DateTime]::UtcNow.ToString('o');StartedUtcTicks=$Record.Identity.StartedUtcTicks;ExecutablePath=$Record.Identity.ExecutablePath;WorkingSet=$process.WorkingSet64;PrivateBytes=$process.PrivateMemorySize64;HandleCount=$process.HandleCount;Threads=$process.Threads.Count;CpuMilliseconds=$process.TotalProcessorTime.TotalMilliseconds;Responding=$process.Responding}
        $Record.Health.Add($sample);$Record.TotalHealthSamples++;if($Record.Health.Count -gt 120){$Record.Health.RemoveAt(0)}
        Write-DiagnosticLog 'HEALTH' -Data $sample -TargetProcessId $Record.Identity.ProcessId
        if([DateTime]::UtcNow -ge $Record.LastModuleSample.AddSeconds(15)){
            try{
                $sampleTime=[DateTime]::UtcNow.ToString('o')
                $modules=@();foreach($module in $process.Modules){
                    if($modules.Count -ge 256){$Record.ModuleStatus='PartialModuleLimit';break}
                    $hash=Get-DiagnosticHash $module.FileName
                    $baseAddress=('0x{0:X16}' -f $module.BaseAddress.ToInt64());$previous=@($Record.Modules|Where-Object{$_.Path -ieq $module.FileName -and $_.BaseAddress -eq $baseAddress})
                    $loadedUtc=if($previous.Count){$previous[0].LoadedUtc}else{$sampleTime}
                    $entry=@{Path=$module.FileName;BaseAddress=$baseAddress;Size=$module.ModuleMemorySize;Version=$module.FileVersionInfo.FileVersion;Hash=$hash;LoadedUtc=$loadedUtc;LastObservedUtc=$sampleTime;LoadTimeStatus='FIRST_OBSERVATION_NOT_EXACT_LOADER_TIME'}
                    $modules+=,$entry
                    if(!$previous.Count -or $hash.SourceChanged){Write-DiagnosticLog 'MODULE_OBSERVED' -Data $entry -TargetProcessId $Record.Identity.ProcessId}
                }
                foreach($previous in $Record.Modules){if(!@($modules|Where-Object{$_.Path -ieq $previous.Path -and $_.BaseAddress -eq $previous.BaseAddress}).Count){Write-DiagnosticLog 'MODULE_NO_LONGER_OBSERVED' -Data $previous -TargetProcessId $Record.Identity.ProcessId}}
                $Record.Modules=$modules;if($Record.ModuleStatus -ne 'PartialModuleLimit'){$Record.ModuleStatus='Sampled'}
            }catch{$Record.ModuleStatus='Unavailable: '+$_.Exception.Message}
            $Record.LastModuleSample=[DateTime]::UtcNow
        }
    }catch{Add-DiagnosticIssue ('Health sample unavailable: '+$_.Exception.Message)}finally{if($process){$process.Dispose()}}
}
function Get-DiagnosticCrashDirectories($Session){
    $paths=@()
    if($clientDirectory){$paths+=,$clientDirectory;foreach($child in @('log','logs','crash','crashes','dump','dumps')){$paths+=Join-Path $clientDirectory $child}}
    if($env:LOCALAPPDATA){$paths+=Join-Path $env:LOCALAPPDATA 'CrashDumps'}
    foreach($path in @($Session.DumpDirectories)+@($Session.CrashDirectories)){if($path -and [IO.Path]::IsPathRooted([string]$path)){$paths+=[IO.Path]::GetFullPath([string]$path)}}
    foreach($view in @([Microsoft.Win32.RegistryView]::Registry64,[Microsoft.Win32.RegistryView]::Registry32)){
        $registry=$null
        try{
            $registry=[Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine,$view)
            foreach($app in @('DNF.exe','DNF100Launcher.exe')){
                $key=$registry.OpenSubKey('SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\'+$app,$false)
                if($key){try{$folder=[Environment]::ExpandEnvironmentVariables([string]$key.GetValue('DumpFolder',''));if($folder -and [IO.Path]::IsPathRooted($folder)){$paths+=$folder}}finally{$key.Dispose()}}
            }
        }catch{Add-DiagnosticIssue ('WER dump directory discovery unavailable: '+$_.Exception.Message)}finally{if($registry){$registry.Dispose()}}
    }
    return @($paths|Select-Object -Unique|Select-Object -First 32)
}
function Scan-DiagnosticFiles([bool]$Baseline){
    $scanUtc=[DateTime]::UtcNow
    if(!$Baseline){
        $script:fileScanCount++
        if($lastFileScanCompleted -ne [DateTime]::MinValue){$script:maximumFileScanGapMilliseconds=[Math]::Max($maximumFileScanGapMilliseconds,($scanUtc-$lastFileScanCompleted).TotalMilliseconds)}
    }
    $seen=0
    foreach($directory in $crashDirectories){
        if(!(Test-Path -LiteralPath $directory -PathType Container)){continue}
        foreach($pattern in @('CrashDNF*.cra','*.dmp')){
            foreach($info in @(Get-ChildItem -LiteralPath $directory -Filter $pattern -File -ErrorAction SilentlyContinue)){
                if(++$seen -gt 512){Add-DiagnosticIssue 'Crash-file scan exceeded the 512-file budget; configure dedicated directories.';return}
                $path=$info.FullName
                $stamp=@{Length=$info.Length;ModifiedUtcTicks=$info.LastWriteTimeUtc.Ticks;SHA256=$null}
                if($Baseline){
                    if($info.Extension -ieq '.cra' -and $info.Length -le 1MB){try{$stamp.SHA256=(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash}catch{}}
                    $baselineFiles[$path]=$stamp;continue
                }
                $rewritten=$false;$identical=$false
                if($baselineFiles.ContainsKey($path)){
                    $original=$baselineFiles[$path]
                    if(($info.Length -eq $original.Length -and $info.LastWriteTimeUtc.Ticks -eq $original.ModifiedUtcTicks) -or $info.LastWriteTimeUtc -lt $start){continue}
                    $rewritten=$true
                    if($original.SHA256 -and $info.Length -le 1MB){try{$identical=((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ceq $original.SHA256)}catch{}}
                }elseif($info.CreationTimeUtc -lt $start){continue}
                $stable=1;$firstStable=$scanUtc;$lastStable=$scanUtc;$confirmedStable=$null
                if($newFiles.ContainsKey($path) -and $newFiles[$path].Length -eq $info.Length -and $newFiles[$path].ModifiedUtc -ceq $info.LastWriteTimeUtc.ToString('o')){
                    $previous=$newFiles[$path];$stable=$previous.StableSamples;$firstStable=[DateTime]::Parse($previous.StableFirstObservedUtc).ToUniversalTime();$lastStable=[DateTime]::Parse($previous.StableLastObservedUtc).ToUniversalTime();$confirmedStable=$previous.StableConfirmedUtc
                    if(($scanUtc-$lastStable).TotalMilliseconds -ge 100){$stable=[Math]::Min(3,1+$stable);$lastStable=$scanUtc;if(!$confirmedStable -and $stable -ge 2){$confirmedStable=$scanUtc.ToString('o')}}
                }
                $newFiles[$path]=@{Path=$path;Length=$info.Length;CreatedUtc=$info.CreationTimeUtc.ToString('o');ModifiedUtc=$info.LastWriteTimeUtc.ToString('o');StableSamples=$stable;StableFirstObservedUtc=$firstStable.ToString('o');StableLastObservedUtc=$lastStable.ToString('o');StableConfirmedUtc=$confirmedStable;RewrittenExistingPath=$rewritten;IdenticalToBaselineBytes=$identical;Kind=$(if($info.Extension -ieq '.dmp'){'MiniDump'}else{'NativeCrashReport'})}
                if($stable -le 2){Write-DiagnosticLog 'CRASH_FILE_SAMPLE' -Data $newFiles[$path]}
            }
        }
    }
    if(!$Baseline){$script:lastFileScanCompleted=[DateTime]::UtcNow}
}
function New-DiagnosticIncident($Record){
    $now=[DateTime]::UtcNow;$exitTicks=$Record.Handle.ExitUtcTicks
    $time=if($exitTicks){[DateTime]::new($exitTicks,[DateTimeKind]::Utc)}else{$now}
    $planned=$stopUtc -and $stopUtc -le $time
    $code=$Record.Handle.ExitCode
    $kind=if($planned){'PLANNED_STOP'}elseif($null -ne $code -and $code -ne 0){'ABNORMAL_EXIT'}elseif($Record.Identity.Role -in @('Launcher','Server','ClientChild') -and $code -eq 0){'NORMAL_EXIT'}else{'UNEXPLAINED_EXIT'}
    $key=[string]$Record.Identity.ProcessId+':'+$Record.Identity.StartedUtcTicks
    $coverage=$receiptCoverage[$Record.Identity.Role]
    $receiptBound=$coverage -and $coverage.State -eq 'Bound' -and $coverage.IdentityKey -eq $key
    $metadataOnly=$receiptBound -and $Record.Identity.Role -eq 'Server' -and $exitTicks -and $planned -and $null -ne $code -and $code -eq 0
    $id=[Guid]::NewGuid().ToString('N')
    $value=[ordered]@{Schema=1;Id=$id;RunId=$RunId;TimeUtc=$time.ToString('o');ProcessId=$Record.Identity.ProcessId;ExecutablePath=$Record.Identity.ExecutablePath;StartedUtcTicks=$Record.Identity.StartedUtcTicks;ExitCode=$code;Kind=$kind;Classification=$kind;Reason=$(if($planned){'Explicit stop.request preceded the actual exit.'}elseif($code -eq 0){'Exit code is zero; client self-exit has no confirmed exception.'}else{'Nonzero exit code; exception and root cause require additional evidence.'});RootCause='UNKNOWN';Process=$Record.Identity;Timeline=@($Record.Timeline)+@(@{TimeUtc=$time.ToString('o');State='Exited';ExitCode=$code});Artifacts=@();MissingEvidence=@()}
    $incident=@{Value=$value;Path=(Join-Path $sessionDirectory ('exit-'+$id+'.json'));Deadline=$now;Finalized=$metadataOnly}
    if($metadataOnly){
        $value.Evidence=@{ApplicationEvents='NotCollectedPlannedServerStop';NativeCrashFiles='NotCollectedPlannedServerStop';MiniDump='NotCollectedPlannedServerStop'}
        $value.Collection=@{State='MetadataOnly';ObservedUtc=$now.ToString('o');CompletedUtc=$now.ToString('o');StopRequestedUtc=$stopUtc.ToString('o');BudgetSeconds=0}
        $value.Bundle=@{State='NotRequired'}
    }else{
        $incident.Directory=Join-Path $sessionDirectory ('incidents/'+$id)
        [void][IO.Directory]::CreateDirectory((Convert-DiagnosticIOPath $incident.Directory))
        $incident.Deadline=$now.AddSeconds($PostExitSeconds);$incident.EventKeys=@{};$incident.ReportIds=@()
        $value.Health=$Record.Health.ToArray();$value.Modules=$Record.Modules;$value.ModuleStatus=$Record.ModuleStatus
        $value.HealthRetention=@{TotalSamples=$Record.TotalHealthSamples;RetainedSamples=$Record.Health.Count;MemoryRetention='MOST_RECENT_120';CompleteHistoryPath=$logPath;FilterProcessId=$Record.Identity.ProcessId;FilterStartedUtcTicks=$Record.Identity.StartedUtcTicks}
        $value.ModuleSnapshot=@{LastSampleUtc=$(if($Record.LastModuleSample -ne [DateTime]::MinValue){$Record.LastModuleSample.ToString('o')}else{$null});PeriodSeconds=15;CompleteChangeHistoryPath=$logPath;Snapshot='LAST_OBSERVED_BEFORE_EXIT';ExactLoaderTimes='NOT_AVAILABLE'}
        $value.Evidence=@{ApplicationEvents='Pending';NativeCrashFiles='Pending';MiniDump='Pending'}
        $value.Collection=@{State='Waiting';ObservedUtc=$now.ToString('o');DeadlineUtc=$incident.Deadline.ToString('o');BudgetSeconds=$PostExitSeconds;EventCorrelation='EXACT_PID_PATH_TIME_OR_LINKED_REPORT_ID';UnchangedPreexistingCrashFilesExcluded=$baselineFiles.Count}
        $value.Bundle=@{State='Pending'}
    }
    $incidents.Add($incident);$script:totalIncidentCount++;$Record.ExitObserved=$true;$Record.ExitUtc=$time
    if($receiptBound){$coverage.State='ExitObserved'}
    Write-DiagnosticLog ('EXIT '+$id+' '+$value.Kind+' PID='+$value.ProcessId+' exit='+$value.ExitCode)
    Write-DiagnosticJson $incident.Path $value
    return $incident
}
function Collect-DiagnosticEvents($Incident){
    try{
        $queryStart=[DateTime]::Parse($Incident.Value.TimeUtc).ToUniversalTime().AddMinutes(-2)
        $processStart=[DateTime]::new([long]$Incident.Value.StartedUtcTicks,[DateTimeKind]::Utc);if($queryStart -lt $processStart){$queryStart=$processStart}
        $queryEnd=[DateTime]::UtcNow;$events=@();$coverage=@()
        foreach($provider in @(@{Name='Application Error';Id=1000},@{Name='Windows Error Reporting';Id=1001})){
            $selected=@()
            try{$selected=@(Get-WinEvent -FilterHashtable @{LogName='Application';ProviderName=$provider.Name;Id=$provider.Id;StartTime=$queryStart;EndTime=$queryEnd} -MaxEvents 256 -ErrorAction Stop)}catch{if($_.FullyQualifiedErrorId -notlike 'NoMatchingEventsFound*'){throw}}
            $coverage+=@{Provider=$provider.Name;EventId=$provider.Id;StartUtc=$queryStart.ToString('o');EndUtc=$queryEnd.ToString('o');MaxEvents=256;Returned=$selected.Count;PotentialEventGap=($selected.Count -eq 256);OldestReturnedUtc=$(if($selected.Count){($selected|Sort-Object TimeCreated|Select-Object -First 1).TimeCreated.ToUniversalTime().ToString('o')}else{$null})}
            $events+=$selected
        }
        $Incident.Value.Collection.EventQueryCoverage=$coverage
        if(@($coverage|Where-Object{$_.PotentialEventGap}).Count){$Incident.Value.MissingEvidence+='POTENTIAL_EVENT_GAP_QUERY_LIMIT'}
        # Bind 1000 first so a later 1001 can use its already verified report ID.
        foreach($event in @($events|Sort-Object Id,TimeCreated)){
            $xml=$event.ToXml();$match=Test-DiagnosticApplicationEvent -Xml $xml -Incident $Incident.Value -ConfirmedReportIds $Incident.ReportIds
            if(!$match){continue};$key=[string]$match.EventId+':'+$match.RecordId
            if($Incident.EventKeys.ContainsKey($key)){continue}
            $path=Join-Path $Incident.Directory ('application-'+$match.EventId+'-'+$match.RecordId+'.xml')
            [IO.File]::WriteAllText((Convert-DiagnosticIOPath $path),$xml,$utf8)
            $Incident.Value.Artifacts+=@{Path=$path;Kind='WindowsApplicationEventXml';CreatedUtc=$match.TimeUtc;Correlation=$match.Correlation;RecordId=$match.RecordId;EventId=$match.EventId;Length=([IO.FileInfo]::new((Convert-DiagnosticIOPath $path))).Length;SHA256=(Get-DiagnosticFileSHA256 $path)}
            $Incident.EventKeys[$key]=$true;if($match.ReportId){$Incident.ReportIds+=,$match.ReportId}
            $Incident.Value.Evidence.ApplicationEvents='Collected'
            if($Incident.Value.Kind -ne 'PLANNED_STOP'){$Incident.Value.Kind='ABNORMAL_EXIT';$Incident.Value.Classification=$Incident.Value.Kind;$Incident.Value.Reason='Precisely correlated Windows crash event; root cause remains UNKNOWN.'}
        }
        if(!$Incident.EventKeys.Count){$Incident.Value.Evidence.ApplicationEvents='NoMatchingEventsYet'}
    }catch{
        if($_.FullyQualifiedErrorId -like 'NoMatchingEventsFound*'){$Incident.Value.Evidence.ApplicationEvents='NoMatchingEventsYet'}else{$Incident.Value.Evidence.ApplicationEvents='Unavailable';$Incident.Value.MissingEvidence+=('APPLICATION_EVENT_QUERY_FAILED: '+$_.Exception.Message)}
    }
}
function Collect-DiagnosticCrashFiles($Incident){
    $time=[DateTime]::Parse($Incident.Value.TimeUtc).ToUniversalTime()
    foreach($file in @($newFiles.Values)){
        if($file.Kind -eq 'NativeCrashReport' -and $Incident.Value.Process.Role -ne 'Client'){continue}
        $claimKey=$file.Path+'|'+$file.Length+'|'+$file.ModifiedUtc
        if($claimedFiles.ContainsKey($claimKey)){continue}
        $modified=[DateTime]::Parse($file.ModifiedUtc).ToUniversalTime()
        if($modified -lt $time.AddSeconds(-10) -or $modified -gt $Incident.Deadline -or [DateTime]::UtcNow-$modified -lt [TimeSpan]::FromMilliseconds(500)){continue}
        if($file.StableSamples -lt 2){$Incident.Value.MissingEvidence+=('CRASH_FILE_NOT_STABLE_WITHIN_BUDGET: '+$file.Path);continue}
        try{
            $association='NEW_FILE_TIME_WINDOW_ONLY';$path=$file.Path
            if($file.Kind -eq 'MiniDump'){
                $analysis=Read-DiagnosticMiniDump -Path $file.Path
                $afterAnalysis=[IO.FileInfo]::new($file.Path);$sourceChanged=($afterAnalysis.Length -ne $file.Length -or $afterAnalysis.LastWriteTimeUtc.ToString('o') -cne $file.ModifiedUtc)
                $analysis|Add-Member -NotePropertyName SourceChanged -NotePropertyValue $sourceChanged
                $analysis|Add-Member -NotePropertyName Incomplete -NotePropertyValue ($analysis.State -eq 'Failed' -or $sourceChanged)
                if($sourceChanged){$analysis.State='Failed';$analysis.Conclusion='UNKNOWN';$analysis.Error='SOURCE_CHANGED_DURING_METADATA_ANALYSIS';$Incident.Value.MissingEvidence+='DUMP_SOURCE_CHANGED_DURING_ANALYSIS'}
                if($analysis.ProcessId -and $analysis.ProcessId -ne $Incident.Value.ProcessId){continue}
                if($analysis.ProcessId){$association='DUMP_PROCESS_ID_AND_SESSION_TIME'}
                elseif([IO.Path]::GetFileName($file.Path) -match ('^'+[regex]::Escape([IO.Path]::GetFileName($Incident.Value.ExecutablePath))+'\.'+$Incident.Value.ProcessId+'\.')){$association='WER_FILENAME_PID_AND_SESSION_TIME'}
                else{
                    $peers=@($incidents|Where-Object{[Math]::Abs(([DateTime]::Parse($_.Value.TimeUtc).ToUniversalTime()-$modified).TotalSeconds) -le 10 -and $_.Value.Process.Role -eq 'Client'})
                    if($peers.Count -ne 1 -or $Incident.Value.Process.Role -ne 'Client'){continue}
                }
                $analysisPath=Join-Path $Incident.Directory ('dump-'+[Guid]::NewGuid().ToString('N').Substring(0,8)+'.json');Write-DiagnosticJson $analysisPath $analysis
                $Incident.Value.Artifacts+=@{Path=$analysisPath;Kind='MiniDumpAnalysis';CreatedUtc=[DateTime]::UtcNow.ToString('o');Length=([IO.FileInfo]::new((Convert-DiagnosticIOPath $analysisPath))).Length;SHA256=(Get-DiagnosticFileSHA256 $analysisPath);Association=$association}
                $Incident.Value.Evidence.MiniDump=$analysis.State
                if($analysis.State -eq 'Parsed' -and $analysis.Exception -and $association -ne 'NEW_FILE_TIME_WINDOW_ONLY' -and $Incident.Value.Kind -ne 'PLANNED_STOP'){$Incident.Value.Kind='ABNORMAL_EXIT';$Incident.Value.Classification=$Incident.Value.Kind;$Incident.Value.Reason='A process-correlated dump confirms an exception location; root cause remains UNKNOWN.'}
            }else{
                if($Incident.Value.Process.Role -ne 'Client'){continue}
                $peers=@($incidents|Where-Object{[Math]::Abs(([DateTime]::Parse($_.Value.TimeUtc).ToUniversalTime()-$modified).TotalSeconds) -le 10 -and $_.Value.Process.Role -eq 'Client'})
                if($peers.Count -ne 1){$Incident.Value.MissingEvidence+='NATIVE_REPORT_TIME_WINDOW_AMBIGUOUS';continue}
                if($file.Length -gt 64MB){throw 'Native crash report exceeds the 64-MiB copy budget.'}
                $path=Join-Path $Incident.Directory ('native-'+[Guid]::NewGuid().ToString('N').Substring(0,8)+'.cra')
                $inputStream=[IO.FileStream]::new((Convert-DiagnosticIOPath $file.Path),'Open','Read',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete));$outputStream=$null
                try{
                    $outputStream=[IO.FileStream]::new((Convert-DiagnosticIOPath $path),'CreateNew','Write',[IO.FileShare]::Read);$buffer=New-Object byte[] 65536;$copied=0L
                    while(($count=$inputStream.Read($buffer,0,$buffer.Length)) -gt 0){$copied+=$count;if($copied -gt 64MB){throw 'Growing native report exceeded the 64-MiB copy budget.'};$outputStream.Write($buffer,0,$count)}
                    $outputStream.Flush()
                }finally{if($outputStream){$outputStream.Dispose()};$inputStream.Dispose()}
                $after=[IO.FileInfo]::new($file.Path)
                if($after.Length -ne $file.Length -or $after.LastWriteTimeUtc.ToString('o') -cne $file.ModifiedUtc){throw 'Native crash report changed while copying; original retained and candidate not claimed.'}
                $Incident.Value.Evidence.NativeCrashFiles='CollectedCandidate_UnknownFormat_NoExceptionEvidence'
            }
            $Incident.Value.Artifacts+=@{Path=$path;SourcePath=$file.Path;SourceRoot=[IO.Path]::GetDirectoryName($file.Path);Kind=$file.Kind;CreatedUtc=$file.CreatedUtc;ModifiedUtc=$file.ModifiedUtc;RewrittenExistingPath=$file.RewrittenExistingPath;IdenticalToBaselineBytes=$file.IdenticalToBaselineBytes;Length=([IO.FileInfo]::new((Convert-DiagnosticIOPath $path))).Length;Association=$association;Format=$(if($file.Kind -eq 'NativeCrashReport'){'UNKNOWN_NATIVE_REPORT_FORMAT'}else{'MDMP_METADATA_PARSER_RESULT'});ExceptionEvidence=$(if($file.Kind -eq 'NativeCrashReport'){'NoExceptionEvidence'}else{'SEE_ANALYSIS'});SHA256=$(if($file.Kind -ne 'MiniDump'){(Get-DiagnosticFileSHA256 $path)}else{$null});HashStatus=$(if($file.Kind -eq 'MiniDump'){'DEFERRED_TO_BUNDLE'}else{'Hashed'})}
            $claimedFiles[$claimKey]=$Incident.Value.Id
            $withinDeadline=$file.StableConfirmedUtc -and [DateTime]::Parse($file.StableConfirmedUtc).ToUniversalTime() -le $Incident.Deadline
            $Incident.Value.Artifacts[-1].StableSamples=$file.StableSamples;$Incident.Value.Artifacts[-1].StableFirstObservedUtc=$file.StableFirstObservedUtc;$Incident.Value.Artifacts[-1].StableLastObservedUtc=$file.StableLastObservedUtc;$Incident.Value.Artifacts[-1].StableConfirmedUtc=$file.StableConfirmedUtc;$Incident.Value.Artifacts[-1].CollectionWithinBudget=[bool]$withinDeadline
            if(!$withinDeadline){$Incident.Value.MissingEvidence+='CRASH_FILE_STABILITY_CONFIRMED_AFTER_BUDGET'}
            if($association -eq 'NEW_FILE_TIME_WINDOW_ONLY'){$Incident.Value.MissingEvidence+='NATIVE_FILE_PROCESS_IDENTITY_NOT_CONFIRMED'}
        }catch{$Incident.Value.MissingEvidence+=('CRASH_FILE_COLLECTION_FAILED: '+$_.Exception.Message)}
    }
}
function Collect-DiagnosticNativeLogs($Incident){
    $collection=@{State='NotApplicableRole';Files=@();SourceEncoding='UNKNOWN_RAW_BYTES';Association='TIME_WINDOW_CANDIDATE'}
    $Incident.Value['NativeClientLogCollection']=$collection
    if($Incident.Value.Process.Role -ne 'Client'){$Incident.Value.Evidence['NativeClientLogs']='NotApplicableRole';return}
    $collection.State='CollectedWindow';$collected=0
    foreach($name in @('BugTrace.log','LagLog.txt')){
        if(!$nativeLogBaselines.ContainsKey($name)){continue}
        $baseline=$nativeLogBaselines[$name];$window=Get-DiagnosticNativeLogWindow $baseline
        $record=@{Name=$name;State=$window.State;Window=$window.Window;BaselineLength=$baseline.Length;SessionBaselineLength=$nativeLogInitial[$name].Length;StartOffset=$window.StartOffset;EndOffset=$window.EndOffset;SourceModifiedUtc=$window.Source.ModifiedUtc;AppendVerification=$window.AppendVerification;Error=$window.Error}
        $collection.Files+=,$record
        if($window.State -eq 'Failed'){
            $Incident.Value.MissingEvidence+='NATIVE_CLIENT_LOG_BASELINE_UNAVAILABLE'
            if($window.Error -like '*NATIVE_SOURCE_PATH_REJECTED*'){$Incident.Value.MissingEvidence+=('NATIVE_CLIENT_LOG_PATH_REJECTED: '+$name);Write-DiagnosticLog 'NATIVE_CLIENT_LOG_PATH_REJECTED' -Data $record -TargetProcessId $Incident.Value.ProcessId}
            continue
        }
        if($window.State -eq 'Unverified'){$Incident.Value.MissingEvidence+='NATIVE_CLIENT_LOG_BASELINE_SUFFIX_UNVERIFIED';continue}
        if($window.State -ne 'Available' -or $window.EndOffset -le $window.StartOffset){continue}
        $nativeInputStream=$null;$nativeOutputStream=$null
        try{
            $modified=[DateTime]::Parse($window.Source.ModifiedUtc).ToUniversalTime()
            if($modified -gt $Incident.Deadline){$record.State='ChangedOutsideCollectionWindow';$Incident.Value.MissingEvidence+='NATIVE_CLIENT_LOG_OUTSIDE_COLLECTION_WINDOW';continue}
            $timestampReliable=$modified -ge $start
            if(!$timestampReliable){$Incident.Value.MissingEvidence+='NATIVE_CLIENT_LOG_MODIFIED_TIMESTAMP_PREDATES_SESSION_BUT_BYTES_CHANGED'}
            $extension=[IO.Path]::GetExtension($name);$path=Join-Path $Incident.Directory ('native-log-'+[Guid]::NewGuid().ToString('N').Substring(0,8)+$extension)
            $available=$window.EndOffset-$window.StartOffset;$count=[Math]::Min(4MB,$available)
            $nativeInputStream=Open-DiagnosticNativeSource $baseline.Path;[void]$nativeInputStream.Seek($window.StartOffset,[IO.SeekOrigin]::Begin)
            $nativeOutputStream=[IO.FileStream]::new((Convert-DiagnosticIOPath $path),'CreateNew','Write',[IO.FileShare]::Read);$buffer=New-Object byte[] 65536;$remaining=$count
            while($remaining -gt 0){$read=$nativeInputStream.Read($buffer,0,[int][Math]::Min($buffer.Length,$remaining));if(!$read){throw 'Native log was truncated while copying its byte window.'};$nativeOutputStream.Write($buffer,0,$read);$remaining-=$read};$nativeOutputStream.Flush();$nativeOutputStream.Dispose();$nativeOutputStream=$null
            Assert-DiagnosticNativeSourcePath $baseline.Path
            $after=[IO.FileInfo]::new((Convert-DiagnosticIOPath $baseline.Path));$changedDuringCopy=($after.Length -ne $window.Source.Length -or $after.LastWriteTimeUtc.ToString('o') -cne $window.Source.ModifiedUtc)
            $reported=@();$tokens=$null;if($name -eq 'BugTrace.log'){$tokens=Read-DiagnosticBugTrace -Path $path -Association 'TIME_WINDOW_CANDIDATE';$reported=$tokens.ReportedException}
            $artifact=@{Path=$path;SourcePath=$baseline.Path;Kind='NativeClientLog';Association='TIME_WINDOW_CANDIDATE';Window=$window.Window;StartOffset=$window.StartOffset;EndOffset=($window.StartOffset+$count);RequestedEndOffset=$window.EndOffset;BaselineLength=$baseline.Length;SessionBaselineLength=$nativeLogInitial[$name].Length;BaselineModifiedUtc=$baseline.ModifiedUtc;SourceModifiedUtc=$window.Source.ModifiedUtc;SourceTimestampReliable=$timestampReliable;SourceChanged=$changedDuringCopy;RewrittenExistingPath=$window.SourceChanged;AppendVerification=$window.AppendVerification;ExcludedBaselinePrefixBytes=$window.StartOffset;OmittedPrefixBytes=0L;OmittedTailBytes=($available-$count);CompleteWithinWindow=(!$changedDuringCopy -and $count -eq $available);SourceEncoding='UNKNOWN_RAW_BYTES';Parser='ASCII_TOKENS_ONLY';ParserState=$(if($tokens){$tokens.State}else{'NOT_APPLICABLE'});ParserOmittedBytes=$(if($tokens){$tokens.OmittedBytes}else{0L});ReportedException=$reported;RootCause='UNKNOWN';CreatedUtc=[DateTime]::UtcNow.ToString('o');Length=$count;SHA256=(Get-DiagnosticFileSHA256 $path)}
            $Incident.Value.Artifacts+=,$artifact;$collected++;$record.State=if($artifact.CompleteWithinWindow){'Collected'}else{'CollectedIncomplete'}
            if(!$artifact.CompleteWithinWindow -or $window.AppendVerification -like '*GAP*'){$Incident.Value.MissingEvidence+='NATIVE_CLIENT_LOG_WINDOW_INCOMPLETE'}
            if($tokens -and ($tokens.OmittedBytes -gt 0 -or $tokens.State -in @('Failed','PartialReportLimit') -or @($reported|Where-Object{$_.OmittedFrames -gt 0}).Count)){$Incident.Value.MissingEvidence+='NATIVE_CLIENT_LOG_TOKEN_SUMMARY_INCOMPLETE'}
            $Incident.Value.MissingEvidence+='NATIVE_CLIENT_LOG_PROCESS_IDENTITY_UNVERIFIED'
            if(!$changedDuringCopy){$nativeLogBaselines[$name]=$window.Source}
            Write-DiagnosticLog 'NATIVE_CLIENT_LOG_WINDOW' -Data $artifact -TargetProcessId $Incident.Value.ProcessId
        }catch{$record.State='Failed';$record.Error=$_.Exception.Message;$Incident.Value.MissingEvidence+=('NATIVE_CLIENT_LOG_COLLECTION_FAILED: '+$_.Exception.Message);if($_.Exception.Message -like '*NATIVE_SOURCE_PATH_REJECTED*'){$Incident.Value.MissingEvidence+=('NATIVE_CLIENT_LOG_PATH_REJECTED: '+$name)};Write-DiagnosticLog 'NATIVE_CLIENT_LOG_FAILED' ($_.Exception.ToString()+"`n"+$_.ScriptStackTrace)}
        finally{if($nativeOutputStream){$nativeOutputStream.Dispose()};if($nativeInputStream){$nativeInputStream.Dispose()}}
    }
    $Incident.Value.Evidence['NativeClientLogs']=if($collected){'CollectedUnverifiedByteWindows'}else{'NoNewBytesWithinBudget'}
}
function Complete-DiagnosticIncident($Incident){
    $finalStart=[DateTime]::UtcNow
    Scan-DiagnosticFiles $false
    Collect-DiagnosticEvents $Incident
    Scan-DiagnosticFiles $false
    $Incident.Value.Collection['FinalScanUtc']=$lastFileScanCompleted.ToString('o');$Incident.Value.Collection['FileScanCount']=$fileScanCount
    $Incident.Value.Collection['MaximumFileScanGapMilliseconds']=[Math]::Round($maximumFileScanGapMilliseconds,3)
    $Incident.Value.Collection['FinalStartDelayMilliseconds']=[Math]::Max(0.0,($finalStart-$Incident.Deadline).TotalMilliseconds)
    Collect-DiagnosticCrashFiles $Incident;Collect-DiagnosticNativeLogs $Incident
    foreach($key in @('ApplicationEvents','NativeCrashFiles','MiniDump')){if($Incident.Value.Evidence[$key] -in @('Pending','NoMatchingEventsYet')){$Incident.Value.Evidence[$key]='NotFoundWithinBudget';$Incident.Value.MissingEvidence+=($key.ToUpperInvariant()+'_NOT_FOUND_WITHIN_BUDGET')}}
    $Incident.Value.MissingEvidence=@($Incident.Value.MissingEvidence|Select-Object -Unique)
    $Incident.Value.Classification=$Incident.Value.Kind
    $Incident.Value.Collection.State='Completed';$Incident.Value.Collection.CompletedUtc=[DateTime]::UtcNow.ToString('o')
    $Incident.Value.Collection['DeadlineOverrunMilliseconds']=[Math]::Max(0.0,([DateTime]::UtcNow-$Incident.Deadline).TotalMilliseconds)
    $Incident.Value.Collection['PotentialCollectionGap']=($maximumFileScanGapMilliseconds -gt $PostExitSeconds*1000 -or $Incident.Value.Collection.FinalStartDelayMilliseconds -gt 1000+$PollMilliseconds)
    if($Incident.Value.Collection.PotentialCollectionGap){$Incident.Value.MissingEvidence+='COLLECTION_LOOP_OR_DEADLINE_GAP';$Incident.Value.Collection.CollectedIncomplete=$true}
    $Incident.Value.MissingEvidence=@($Incident.Value.MissingEvidence|Select-Object -Unique)
    if($Incident.Value.MissingEvidence.Count){$script:incompleteIncidents++;$Incident.Value.Collection['CollectedIncomplete']=$true}else{$Incident.Value.Collection['CollectedIncomplete']=$false}
    $Incident.Value.Bundle=@{State='Running';OutputDirectory=(Join-Path $sessionDirectory ('bundles/'+$Incident.Value.Id))}
    Write-DiagnosticJson $Incident.Path $Incident.Value
    try{
        $bundle=Join-Path $PSScriptRoot 'New-DiagnosticBundle.ps1'
        if(!(Test-Path -LiteralPath $bundle -PathType Leaf)){throw 'New-DiagnosticBundle.ps1 is unavailable.'}
        # An isolated helper keeps bundle exit codes from terminating this watcher.
        $ps=Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
        $arguments=@('-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',('"'+$bundle+'"'),
            '-SessionFile',('"'+$SessionFile+'"'),'-IncidentFile',('"'+$Incident.Path+'"'),
            '-OutputDirectory',('"'+$Incident.Value.Bundle.OutputDirectory+'"'))
        $helper=Start-Process -FilePath $ps -ArgumentList $arguments -WindowStyle Hidden -RedirectStandardOutput (Join-Path $Incident.Directory 'bundle.stdout.txt') -RedirectStandardError (Join-Path $Incident.Directory 'bundle.stderr.txt') -PassThru
        $null=$helper.Handle
        $Incident.BundleProcess=$helper;$Incident.BundleIdentity=@{ProcessId=$helper.Id;ExecutablePath=$helper.Path;StartedUtcTicks=$helper.StartTime.ToUniversalTime().Ticks};$Incident.BundleDeadline=[DateTime]::UtcNow.AddSeconds(30)
    }catch{$Incident.Value.Bundle.State='Failed';$Incident.Value.Bundle.Error=$_.Exception.Message;$script:failedBundles++;Write-DiagnosticLog 'BUNDLE_START_FAILED' ($_.Exception.ToString()+"`n"+$_.ScriptStackTrace)}
    $Incident.Finalized=$true;Write-DiagnosticJson $Incident.Path $Incident.Value
    Write-DiagnosticLog ('COLLECTED '+$Incident.Value.Id+' '+$Incident.Value.Kind)
}

try{
    $session=Read-DiagnosticSession;$start=[DateTime]::Parse([string]$session.StartUtc).ToUniversalTime();$clientDirectory=if($session.ClientDirectory){[IO.Path]::GetFullPath([string]$session.ClientDirectory).TrimEnd('\','/')}else{''}
    $logPath=if($session.ClientMonitorLogPath){[IO.Path]::GetFullPath([string]$session.ClientMonitorLogPath)}else{Join-Path $sessionDirectory 'monitor.jsonl'}
    if(!$logPath.StartsWith($sessionDirectory+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'ClientMonitorLogPath must be inside this diagnostic session.'}
    $monitorLog=$true
    Write-DiagnosticLog ('START run='+$RunId+' passive monitor; debugger=false')
    $self=Get-Process -Id $PID;$monitorIdentity=@{ProcessId=$PID;ExecutablePath=$self.Path;StartedUtcTicks=$self.StartTime.ToUniversalTime().Ticks};$self.Dispose()
    Add-Type -ReferencedAssemblies @('System.Management','System.Core') -TypeDefinition @'
using System;
using System.Text;
using System.Management;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
public sealed class ClientDiagnosticHandle : IDisposable {
    [DllImport("kernel32.dll", SetLastError=true)] static extern IntPtr OpenProcess(uint rights, bool inherit, int id);
    [DllImport("kernel32.dll", SetLastError=true, CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, uint flags, StringBuilder text, ref int size);
    [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr h, out long birth, out long end, out long kernel, out long user);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out uint code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    IntPtr handle;
    public int ProcessId {get;private set;} public int ParentProcessId {get;private set;}
    public string ExecutablePath {get;private set;} public string Source {get;private set;}
    public long StartedUtcTicks {get;private set;}
    public bool HasExited {get{return handle != IntPtr.Zero && WaitForSingleObject(handle,0)==0;}}
    public long ExitUtcTicks {get{long birth,end,kernel,user;return GetProcessTimes(handle,out birth,out end,out kernel,out user)&&end!=0?DateTime.FromFileTimeUtc(end).Ticks:0;}}
    public long? ExitCode {get{uint code;return HasExited && GetExitCodeProcess(handle,out code)?(long?)code:null;}}
    public static ClientDiagnosticHandle TryOpen(int id,int parent,string source) {
        // QUERY_LIMITED_INFORMATION|SYNCHRONIZE, never DEBUG/VM_WRITE/VM_READ.
        IntPtr h=OpenProcess(0x1000|0x100000,false,id);if(h==IntPtr.Zero)return null;
        int size=32768;var path=new StringBuilder(size);long birth,end,kernel,user;
        if(!QueryFullProcessImageName(h,0,path,ref size)||!GetProcessTimes(h,out birth,out end,out kernel,out user)){CloseHandle(h);return null;}
        return new ClientDiagnosticHandle {handle=h,ProcessId=id,ParentProcessId=parent,ExecutablePath=path.ToString(),StartedUtcTicks=DateTime.FromFileTimeUtc(birth).Ticks,Source=source};
    }
    public void Dispose(){var h=handle;handle=IntPtr.Zero;if(h!=IntPtr.Zero)CloseHandle(h);}
}
public sealed class ClientDiagnosticBirthSource : IDisposable {
    ManagementEventWatcher watcher;
    readonly string boundary;
    public readonly ConcurrentQueue<ClientDiagnosticHandle> Queue=new ConcurrentQueue<ClientDiagnosticHandle>();
    public readonly ConcurrentQueue<string> Errors=new ConcurrentQueue<string>();
    public ClientDiagnosticBirthSource(string directory){boundary=directory.TrimEnd('\\')+"\\";}
    public void Start(){watcher=new ManagementEventWatcher(new WqlEventQuery("SELECT * FROM Win32_ProcessStartTrace"));watcher.EventArrived+=OnBirth;watcher.Start();}
    void OnBirth(object sender,EventArrivedEventArgs args){
        try {int id=Convert.ToInt32(args.NewEvent["ProcessID"]),parent=Convert.ToInt32(args.NewEvent["ParentProcessID"]);
            var item=ClientDiagnosticHandle.TryOpen(id,parent,"WMI_PROCESS_START");
            if(item==null){string name=Convert.ToString(args.NewEvent["ProcessName"]);if(name.Equals("DNF.exe",StringComparison.OrdinalIgnoreCase)||name.Equals("DNFbootstrap.exe",StringComparison.OrdinalIgnoreCase)||name.Equals("DNF100Launcher.exe",StringComparison.OrdinalIgnoreCase))Errors.Enqueue("Birth handle unavailable for "+name+" PID "+id+"; path/identity cannot be confirmed.");return;}
            if(item.ExecutablePath.StartsWith(boundary,StringComparison.OrdinalIgnoreCase)){if(Queue.Count<256)Queue.Enqueue(item);else{item.Dispose();Errors.Enqueue("Process birth queue exceeded 256; observation gap.");}}else item.Dispose();
        }catch(Exception error){Errors.Enqueue(error.Message);}
    }
    public void Dispose(){if(watcher!=null){watcher.EventArrived-=OnBirth;try{watcher.Stop();}catch{}watcher.Dispose();watcher=null;}ClientDiagnosticHandle item;while(Queue.TryDequeue(out item))item.Dispose();}
}
'@
    $crashDirectories=Get-DiagnosticCrashDirectories $session;Scan-DiagnosticFiles $true
    if($clientDirectory){foreach($name in @('BugTrace.log','LagLog.txt')){$baseline=Get-DiagnosticNativeLogBaseline (Join-Path $clientDirectory $name);$nativeLogBaselines[$name]=$baseline;$nativeLogInitial[$name]=$baseline;Write-DiagnosticLog 'NATIVE_CLIENT_LOG_BASELINE' -Data @{Name=$name;State=$baseline.State;Length=$baseline.Length;ModifiedUtc=$baseline.ModifiedUtc;FullBaselineCovered=$baseline.FullBaselineCovered;Error=$baseline.Error}}}
    if($clientDirectory){$source=[ClientDiagnosticBirthSource]::new($clientDirectory);try{$source.Start()}catch{Add-DiagnosticIssue ('WMI process birth observation unavailable; polling fallback may miss short processes: '+$_.Exception.Message);Write-DiagnosticLog 'WMI_SUBSCRIPTION_FAILED PotentialShortLivedProcessGap=true' ($_.Exception.ToString()+"`n"+$_.ScriptStackTrace)}}
    $boundary=if($clientDirectory){$clientDirectory+'\'}else{''}
    $lastProcessScan=[DateTime]::MinValue
    Save-DiagnosticStatus 'Ready'
    while($true){
        $now=[DateTime]::UtcNow;$session=Read-DiagnosticSession
        if(!$stopUtc -and (Test-Path -LiteralPath $stopPath -PathType Leaf)){
            $stopUtc=([IO.FileInfo]::new($stopPath)).CreationTimeUtc;$state='Draining';$shutdownDeadline=$now.AddSeconds($ShutdownBudgetSeconds)
            Write-DiagnosticLog ('STOP_REQUEST '+$stopUtc.ToString('o'))
        }
        if($source){
            $birth=$null;while($source.Queue.TryDequeue([ref]$birth)){$key=[string]$birth.ProcessId+':'+$birth.StartedUtcTicks;if($pending.ContainsKey($key) -or $tracked.ContainsKey($key)){$birth.Dispose()}else{$pending[$key]=$birth};$birth=$null}
            $message=$null;while($source.Errors.TryDequeue([ref]$message)){Add-DiagnosticIssue $message;$message=$null}
        }
        # Polling recovers missed WMI notifications, but every candidate is still
        # checked by an open handle and later bound to the launcher's parent chain.
        if($boundary -and $now -ge $lastProcessScan.AddSeconds(1)){
            try{
                foreach($candidate in @(Get-CimInstance Win32_Process -ErrorAction Stop)){
                    if(!$candidate.ExecutablePath -or !$candidate.ExecutablePath.StartsWith($boundary,[StringComparison]::OrdinalIgnoreCase)){continue}
                    $handle=[ClientDiagnosticHandle]::TryOpen([int]$candidate.ProcessId,[int]$candidate.ParentProcessId,'POLL_RECOVERY')
                    if(!$handle){continue};$key=[string]$handle.ProcessId+':'+$handle.StartedUtcTicks
                    if($handle.StartedUtcTicks -lt $start.Ticks -or $pending.ContainsKey($key) -or $tracked.ContainsKey($key)){$handle.Dispose()}else{$pending[$key]=$handle}
                }
            }catch{Add-DiagnosticIssue ('Process scan unavailable: '+$_.Exception.Message)}
            $lastProcessScan=$now
        }
        Bind-DiagnosticIdentity $session.Launcher 'Launcher';Bind-DiagnosticIdentity $session.Server 'Server'
        # ClientProcesses are corroborated discoveries, not extra ownership roots.
        Bind-DiagnosticChildren
        if([DateTime]::UtcNow -ge $lastFileScanCompleted.AddMilliseconds(200)){Scan-DiagnosticFiles $false;$lastFileScan=$now}
        foreach($record in @($tracked.Values)){
            if(!$record.ExitObserved -and $record.Handle.HasExited){
                $null=New-DiagnosticIncident $record
                # A server exit is an observation, not a user stop request. A
                # surviving client may exit much later and must stay monitored.
                if($record.Identity.Role -eq 'Server'){$state='Draining'}
            }elseif(!$record.ExitObserved -and $now -ge $lastHeartbeat.AddSeconds(1)){Sample-DiagnosticProcess $record}
        }
        foreach($incident in $incidents){
            if(!$incident.Finalized -and $now -ge $incident.Deadline){Complete-DiagnosticIncident $incident}
            elseif(!$incident.Finalized -and $now -ge $lastHeartbeat.AddSeconds(1)){Collect-DiagnosticEvents $incident}
            if($incident.ContainsKey('BundleProcess') -and $incident.Value.Bundle.State -eq 'Running'){
                $helper=$incident.BundleProcess
                if($helper.HasExited){$incident.Value.Bundle.State=if($helper.ExitCode -eq 0){'Completed'}else{'Failed'};if($helper.ExitCode -ne 0){$script:failedBundles++;$incident.Value.Bundle.Error='Bundle helper returned a nonzero exit code.';Write-DiagnosticLog ('BUNDLE_FAILED '+$incident.Value.Id+' exit='+$helper.ExitCode)};$incident.Value.Bundle.ExitCode=$helper.ExitCode;Write-DiagnosticJson $incident.Path $incident.Value;$helper.Dispose();$incident.Remove('BundleProcess')}
                elseif($now -ge $incident.BundleDeadline){
                    $script:failedBundles++
                    $incident.Value.Bundle.State='Failed';$incident.Value.Bundle.Error='Bundle helper exceeded its 30-second budget.';Write-DiagnosticJson $incident.Path $incident.Value
                    $actual=Get-Process -Id $incident.BundleIdentity.ProcessId -ErrorAction Stop
                    try{if($actual.StartTime.ToUniversalTime().Ticks -eq $incident.BundleIdentity.StartedUtcTicks -and [string]::Equals($actual.Path,$incident.BundleIdentity.ExecutablePath,[StringComparison]::OrdinalIgnoreCase)){Stop-Process -Id $actual.Id -Force -ErrorAction Stop}}finally{$actual.Dispose()}
                    $incident.Value.Bundle.State='Failed';$incident.Value.Bundle.Error='Bundle helper exceeded its 30-second budget.';Write-DiagnosticJson $incident.Path $incident.Value;$helper.Dispose();$incident.Remove('BundleProcess')
                }
            }
        }
        # Completed evidence lives on disk. Dispose handles and remove retained
        # histories after the birth-notification grace interval, so repeated
        # client launches do not grow a long-running monitor without bound.
        foreach($incident in @($incidents.ToArray())){
            if($incident.Finalized -and $incident.Value.Bundle.State -ne 'Running' -and $now -gt $incident.Deadline.AddSeconds(30)){[void]$incidents.Remove($incident)}
        }
        foreach($key in @($tracked.Keys)){
            $record=$tracked[$key]
            if($record.ExitObserved -and $record.ExitUtc -and $now -gt $record.ExitUtc.AddSeconds(30) -and !@($pending.Values|Where-Object{$_.ParentProcessId -eq $record.Identity.ProcessId}).Count){$record.Handle.Dispose();$tracked.Remove($key)}
        }
        if($state -eq 'Draining'){
            if(@($tracked.Values|Where-Object{!$_.Handle.HasExited}).Count -or @($receiptCoverage.Values|Where-Object{$_.State -notin @('None','Bound','ExitObserved')}).Count){$drainDeadline=$null}
            elseif(!$drainDeadline){
                # Preserve the observation window if any client receipt, birth,
                # earlier incident or unresolved observation could need it.
                $cleanServerOnly=$totalIncidentCount -eq 1 -and $incidents.Count -eq 1 -and
                    $incidents[0].Value.Collection.State -eq 'MetadataOnly' -and $tracked.Count -eq 1 -and
                    !$session.Launcher -and !$session.ClientProcesses -and !$pending.Count -and !$issues.Count -and
                    (!$source -or ($source.Queue.IsEmpty -and $source.Errors.IsEmpty))
                if($cleanServerOnly){$drainDeadline=$now;Write-DiagnosticLog 'DRAIN_PLANNED_SERVER_STOP'}
                else{$drainDeadline=$now.AddSeconds($PostExitSeconds);Write-DiagnosticLog 'DRAIN_ALL_OWNED_EXITED'}
            }
        }
        if($now -ge $lastHeartbeat.AddSeconds(1)){Save-DiagnosticStatus $(if($state -eq 'Draining'){'Draining'}else{'Ready'});$lastHeartbeat=$now}
        if($drainDeadline -and $now -ge $drainDeadline -and !@($incidents|Where-Object{!$_.Finalized -or $_.Value.Bundle.State -eq 'Running'}).Count){break}
        if($shutdownDeadline -and $now -ge $shutdownDeadline){throw 'Shutdown budget expired with living owned identities, unresolved non-null receipts or undrained evidence; ObservationGap=true. Receipt and existing evidence are retained.'}
        $script:maximumLoopMilliseconds=[Math]::Max($maximumLoopMilliseconds,([DateTime]::UtcNow-$now).TotalMilliseconds)
        Start-Sleep -Milliseconds $PollMilliseconds
    }
    if($failedBundles -gt 0){throw ('Bundle collection failed for '+$failedBundles+' incident(s); completed evidence and receipt are retained.')}
    Save-DiagnosticStatus 'Stopped'
    Write-DiagnosticLog 'STOPPED all accepted incidents drained'
}catch{
    Add-DiagnosticIssue $_.Exception.Message
    Write-DiagnosticLog 'FAILED' ($_.Exception.ToString()+"`n"+$_.ScriptStackTrace)
    if($monitorIdentity){try{Save-DiagnosticStatus 'Failed'}catch{}}
    [Console]::Error.WriteLine($_.Exception.Message);exit 1
}finally{
    if($source){$source.Dispose()};foreach($record in $tracked.Values){$record.Handle.Dispose()};foreach($handle in $pending.Values){$handle.Dispose()}
    foreach($incident in $incidents){
        if($incident.ContainsKey('BundleProcess')){
            try{
                if(!$incident.BundleProcess.HasExited){
                    $actual=Get-Process -Id $incident.BundleIdentity.ProcessId -ErrorAction Stop
                    try{if($actual.StartTime.ToUniversalTime().Ticks -eq $incident.BundleIdentity.StartedUtcTicks -and [string]::Equals($actual.Path,$incident.BundleIdentity.ExecutablePath,[StringComparison]::OrdinalIgnoreCase)){Stop-Process -Id $actual.Id -Force -ErrorAction Stop}}finally{$actual.Dispose()}
                }
            }catch{[Console]::Error.WriteLine('Bundle helper cleanup failed: '+$_.Exception.Message)}
            $incident.BundleProcess.Dispose()
        }
    }
}
