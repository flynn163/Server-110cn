using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using MySqlConnector;
using Serve100.Host;

namespace Serve100.Tests;

internal static class DiagnosticLifecycleTests
{
    private const string DatabaseVariable="S9A1_MYSQL_DIAGNOSTIC_FIXTURE";
    internal const string LocalEntryCase="Local entry diagnostics: detached observer, run identity, real TCP and planned drain";
    public static IEnumerable<(string,Func<Task>)> Cases(bool includeMySql)
    {
        yield return ("Diagnostic bundle scripts preserve evidence, budgets and incident isolation",()=>Script("Test-DiagnosticBundle.ps1",120));
        yield return ("Client observer and minidump scripts classify exact owned process exits",()=>Script("Test-ClientDiagnostics.ps1",120));
        if(includeMySql)yield return (LocalEntryCase,LocalEntry);
        yield return ("Local diagnostics reject linked sessions and stop marker before external writes",LinkedPaths);
        yield return ("Interrupted diagnostic monitors recover without changing evidence or accepting unsafe receipts",InterruptedRecovery);
    }
    private static string Repository=>Directory.GetParent(Program.Root)!.FullName;
    private static string PowerShellPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"System32/WindowsPowerShell/v1.0/powershell.exe");
    private static Process Start(string script,string[] args,string? testConnection=null)
    {
        var info=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"System32/WindowsPowerShell/v1.0/powershell.exe"))
            {UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Repository};
        info.ArgumentList.Add("-NoProfile");info.ArgumentList.Add("-ExecutionPolicy");info.ArgumentList.Add("Bypass");info.ArgumentList.Add("-File");info.ArgumentList.Add(script);
        foreach(string arg in args)info.ArgumentList.Add(arg);
        foreach(string key in info.Environment.Keys.Where(k=>k.StartsWith(EffectiveConfiguration.EnvironmentPrefix,StringComparison.OrdinalIgnoreCase)).ToArray())info.Environment.Remove(key);
        info.Environment.Remove(DatabaseVariable);
        if(testConnection is not null)info.Environment[DatabaseVariable]=testConnection;
        return Process.Start(info) ?? throw new InvalidOperationException("Cannot start diagnostic script");
    }
    private static async Task Script(string name,int seconds)
    {
        using var process=Start(Path.Combine(Repository,"Tool",name),["-Root",Repository]);
        Task<string> stdout=process.StandardOutput.ReadToEndAsync(),stderr=process.StandardError.ReadToEndAsync();
        try{await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(seconds));}
        catch{if(!process.HasExited)process.Kill(entireProcessTree:true);throw;}
        string output=await stdout,error=await stderr;
        await File.WriteAllTextAsync(Path.Combine(Program.Work,name+".stdout.log"),output);
        await File.WriteAllTextAsync(Path.Combine(Program.Work,name+".stderr.log"),error);
        Check.True(process.ExitCode==0,$"{name} failed ({process.ExitCode}): {output}\n{error}");
    }
    private static async Task<(int Exit,string Out,string Error)> Local(string next,string mode,int timeoutSeconds=60,string? testConnection=null)
    {
        var elapsed=Stopwatch.StartNew();var started=DateTimeOffset.UtcNow;
        using var process=Start(Path.Combine(Repository,"Tool/Local-Run.ps1"),["-Root",Repository,"-ServerRoot",next,"-Mode",mode,"-ServerOnly","-NoCapture","-NonInteractive","-ReadyTimeoutSeconds","20"],testConnection);
        long startedUtcTicks=process.StartTime.ToUniversalTime().Ticks;
        Task<string> output=process.StandardOutput.ReadToEndAsync(),error=process.StandardError.ReadToEndAsync();
        Exception? failure=null;
        try{await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(timeoutSeconds));}
        catch(Exception ex)
        {
            failure=ex;
            if(!process.HasExited)process.Kill(entireProcessTree:true);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        string stdout=await output,stderr=await error;elapsed.Stop();
        string calls=Path.Combine(Program.Work,"local-run-calls");Directory.CreateDirectory(calls);
        await File.WriteAllTextAsync(Path.Combine(calls,Guid.NewGuid().ToString("N")+".json"),JsonSerializer.Serialize(new
        {
            StartedUtc=started,Mode=mode,ServerRoot=next,TimeoutSeconds=timeoutSeconds,ElapsedSeconds=elapsed.Elapsed.TotalSeconds,
            ProcessId=process.Id,ExecutablePath=PowerShellPath,StartedUtcTicks=startedUtcTicks,Exited=process.HasExited,
            ExitCode=process.ExitCode,Failure=failure?.ToString(),Stdout=stdout,Stderr=stderr
        }));
        if(failure is not null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return(process.ExitCode,stdout,stderr);
    }
    private static async Task LinkedPaths()
    {
        string sandbox=Path.Combine(Repository,"Work/DiagnosticPaths",Guid.NewGuid().ToString("N"));
        string next=Path.Combine(sandbox,"Next"),runtime=Path.Combine(next,"runtime"),outside=Path.Combine(sandbox,"Outside");
        Directory.CreateDirectory(runtime);Directory.CreateDirectory(outside);BatTests.CopyHost(next);
        Directory.CreateDirectory(Path.Combine(next,"config"));
        File.WriteAllText(Path.Combine(next,"config/server.json"),"{\"Diagnostics\":{\"Frames\":\"runtime/logs/frames.jsonl\"}}");
        string link=Path.Combine(runtime,"diagnostics");
        using(await TestReparseLink.Create(link,outside,sandbox,directory:true))
        {
            var started=await Local(next,"Start",20);
            Check.True(started.Exit!=0 && (started.Out+started.Error).Contains("Reparse",StringComparison.OrdinalIgnoreCase),"Linked startup must reach its path check: "+started.Out+started.Error);
            Check.True(!Directory.EnumerateFileSystemEntries(outside).Any(),"Reject linked sessions before creating a directory outside runtime");
        }
        string runId=Guid.NewGuid().ToString("N"),sessionDir=Path.Combine(runtime,"diagnostics/sessions",runId);
        Directory.CreateDirectory(sessionDir);string sessionFile=Path.Combine(sessionDir,"session.json");
        File.WriteAllText(sessionFile,"{}");
        File.WriteAllText(Path.Combine(runtime,"local-run.json"),JsonSerializer.Serialize(new
        {Schema=2,ProjectRoot=Repository,ServerRoot=next,RunId=runId,DiagnosticSessionFile=sessionFile,ClientDirectory="",ClientProcesses=Array.Empty<object>()}));
        string externalMarker=Path.Combine(outside,"marker.txt"),marker=Path.Combine(sessionDir,"stop.request");
        File.WriteAllText(externalMarker,"independent outside marker");
        using(await TestReparseLink.Create(marker,externalMarker,sandbox))
        {
            var stopped=await Local(next,"Stop",20);
            Check.True(stopped.Exit!=0 && (stopped.Out+stopped.Error).Contains("Reparse",StringComparison.OrdinalIgnoreCase),"Linked stop marker must reach its path check: "+stopped.Out+stopped.Error);
            Check.Equal("independent outside marker",File.ReadAllText(externalMarker));
            Check.True(File.Exists(Path.Combine(runtime,"local-run.json")),"Rejected stop keeps its receipt for recovery");
        }
    }
    private static string Sha256(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static void CheckEvidence(Dictionary<string,string> evidence)
    {
        foreach(var file in evidence)Check.True(file.Value==Sha256(file.Key),"Recovery changed original diagnostic evidence: "+file.Key);
    }
    private static async Task StopFixture(Process process,string executable,long startedUtcTicks)
    {
        if(process.HasExited)return;
        Process actual;
        try{actual=Process.GetProcessById(process.Id);}
        catch(ArgumentException) when(process.HasExited){return;}
        using(actual)
        {
            if(process.HasExited || actual.HasExited)return;
            Check.Equal(process.Id,actual.Id);Check.True(string.Equals(Path.GetFullPath(executable),Path.GetFullPath(actual.MainModule!.FileName),StringComparison.OrdinalIgnoreCase),"Fixture image changed before termination");Check.Equal(startedUtcTicks,actual.StartTime.ToUniversalTime().Ticks);
            try{process.Kill();}
            catch(InvalidOperationException) when(process.HasExited){return;}
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
    }
    private static async Task InterruptedRecovery()
    {
        string sandbox=Path.GetFullPath(Path.Combine(Repository,"Work","DiagnosticRecovery",Guid.NewGuid().ToString("N")));
        string next=Path.Combine(sandbox,"Next with spaces"),runtime=Path.Combine(next,"runtime"),outside=Path.Combine(sandbox,"Outside");
        Directory.CreateDirectory(runtime);Directory.CreateDirectory(outside);Directory.CreateDirectory(Path.Combine(next,"config"));
        File.WriteAllText(Path.Combine(next,"config/server.json"),"{\"Diagnostics\":{\"Frames\":\"runtime/logs/frames.jsonl\"}}");
        string receiptFile=Path.Combine(runtime,"local-run.json"),monitorScript=Path.GetFullPath(Path.Combine(Repository,"Tool","Client-Diagnostics.ps1"));
        string shell=Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"System32","WindowsPowerShell","v1.0","powershell.exe"));
        string audit=Path.Combine(Program.Work,"local-diagnostics-recovery.json"),sessionFile="",statusFile="",sessionDir="";
        byte[] receiptBytes=[];Dictionary<string,string> evidence=[];bool finished=false;
        var budget=Stopwatch.StartNew();
        int Remaining(int maximum)
        {
            Check.True(budget.Elapsed.TotalSeconds<80,"Diagnostic recovery fixture exceeded its 80-second work budget");
            return Math.Max(1,Math.Min(maximum,(int)(80-budget.Elapsed.TotalSeconds)));
        }
        try
        {
            foreach(string previousState in new[]{"Ready","Failed"})
            {
                string runId=Guid.NewGuid().ToString("N");sessionDir=Path.Combine(runtime,"diagnostics","sessions",runId);
                Directory.CreateDirectory(sessionDir);sessionFile=Path.Combine(sessionDir,"session.json");statusFile=Path.Combine(sessionDir,"status.json");
                var session=new JsonObject
                {
                    ["Schema"]=1,["ProjectRoot"]=Repository,["ServerRoot"]=next,["RunId"]=runId,["StartUtc"]=DateTime.UtcNow.ToString("O"),
                    ["ClientDirectory"]="",["Server"]=null,["Launcher"]=null,["ClientProcesses"]=new JsonArray()
                };
                File.WriteAllText(sessionFile,session.ToJsonString());
                using var monitor=Start(monitorScript,["-Root",Repository,"-ServerRoot",next,"-RunId",runId,"-SessionFile",sessionFile]);
                long startedUtcTicks=monitor.StartTime.ToUniversalTime().Ticks;
                Task<string> output=monitor.StandardOutput.ReadToEndAsync(),error=monitor.StandardError.ReadToEndAsync();
                try
                {
                    var readyDeadline=DateTime.UtcNow.AddSeconds(Remaining(15));bool ready=false;
                    while(DateTime.UtcNow<readyDeadline)
                    {
                        if(File.Exists(statusFile))
                        {
                            using var stream=new FileStream(statusFile,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                            using var status=JsonDocument.Parse(stream);
                            ready=status.RootElement.GetProperty("State").GetString()=="Ready" && status.RootElement.GetProperty("RunId").GetString()==runId
                                && status.RootElement.GetProperty("ProcessId").GetInt32()==monitor.Id && status.RootElement.GetProperty("StartedUtcTicks").GetInt64()==startedUtcTicks;
                            if(ready)break;
                        }
                        Check.True(!monitor.HasExited,"Recovery fixture monitor exited before readiness: "+(monitor.HasExited?await output+await error:""));
                        await Task.Delay(100);
                    }
                    Check.True(ready,"Recovery fixture monitor readiness timed out");
                    Check.True(string.Equals(shell,monitor.MainModule!.FileName,StringComparison.OrdinalIgnoreCase),"Recovery fixture requires the exact spawned PowerShell image");
                    var identity=new JsonObject
                    {
                        ["ProcessId"]=monitor.Id,["ExecutablePath"]=shell,["StartedUtcTicks"]=startedUtcTicks,
                        ["CommandLine"]=$"\"{shell}\" -NoProfile -ExecutionPolicy Bypass -File \"{monitorScript}\" -Root \"{Repository}\" -ServerRoot \"{next}\" -RunId {runId} -SessionFile \"{sessionFile}\""
                    };
                    // End only the observer created above; no Host or client is started.
                    await StopFixture(monitor,shell,startedUtcTicks);
                    await output;await error;
                    var statusValue=JsonNode.Parse(File.ReadAllText(statusFile))!.AsObject();statusValue["State"]=previousState;
                    if(previousState=="Failed"){statusValue["PendingIncidents"]=2;statusValue["FailedBundles"]=1;}
                    File.WriteAllText(statusFile,statusValue.ToJsonString());
                    string incidentFile=Path.Combine(sessionDir,"exit-preserved.json");
                    File.WriteAllText(incidentFile,JsonSerializer.Serialize(new{Schema=1,RunId=runId,Classification="UNEXPLAINED_EXIT",RootCause="UNKNOWN",Collection=new{State="Pending"}}));
                    string rawFile=Path.Combine(sessionDir,"incidents","preserved","raw.bin");Directory.CreateDirectory(Path.GetDirectoryName(rawFile)!);
                    File.WriteAllBytes(rawFile,[0,255,1,128,13,10]);
                    var receipt=new JsonObject
                    {
                        ["Schema"]=2,["ProjectRoot"]=Repository,["ServerRoot"]=next,["RunId"]=runId,["Server"]=null,["Launcher"]=null,
                        ["ClientDirectory"]="",["ClientProcesses"]=new JsonArray(),["DiagnosticSessionFile"]=sessionFile,["DiagnosticMonitor"]=identity
                    };
                    receiptBytes=JsonSerializer.SerializeToUtf8Bytes(receipt);File.WriteAllBytes(receiptFile,receiptBytes);
                    evidence=new[]{sessionFile,statusFile,Path.Combine(sessionDir,"monitor.jsonl"),incidentFile,rawFile}.ToDictionary(path=>path,Sha256);
                    var stopped=await Local(next,"Stop",Remaining(15));
                    Check.True(stopped.Exit==0,"Interrupted monitor recovery failed: "+stopped.Out+stopped.Error);
                    Check.True(!File.Exists(receiptFile),"Recovery only releases the active receipt after saving its evidence");
                    Check.Bytes(receiptBytes,File.ReadAllBytes(Path.Combine(sessionDir,"interrupted-local-run.json")));
                    string recoveryFile=Path.Combine(sessionDir,"stop-recovery.json");using var recovery=JsonDocument.Parse(File.ReadAllText(recoveryFile));
                    var record=recovery.RootElement;
                    Check.Equal(1,record.GetProperty("Schema").GetInt32());Check.Equal(runId,record.GetProperty("RunId").GetString());
                    Check.Equal("RecoveredAfterMonitorFailure",record.GetProperty("State").GetString());
                    Check.True(record.GetProperty("ObservationGap").GetBoolean() && !record.GetProperty("Drained").GetBoolean(),"Recovery records a gap without claiming diagnostic drain");
                    Check.Equal(previousState,record.GetProperty("PreviousState").GetString());Check.Equal(monitor.Id,record.GetProperty("ProcessId").GetInt32());
                    Check.Equal(startedUtcTicks,record.GetProperty("StartedUtcTicks").GetInt64());
                    Check.Equal(Convert.ToHexString(SHA256.HashData(receiptBytes)),record.GetProperty("ReceiptSHA256").GetString());
                    Check.True(record.GetProperty("ExitCode").ValueKind==JsonValueKind.Null,"A new shell cannot invent the exited monitor's exit code");
                    Check.True(DateTime.TryParse(record.GetProperty("RecoveredUtc").GetString(),out _),"Recovery records its completion time");
                    CheckEvidence(evidence);
                    string recoveryHash=Sha256(recoveryFile),archiveHash=Sha256(Path.Combine(sessionDir,"interrupted-local-run.json"));
                    File.WriteAllBytes(receiptFile,receiptBytes);var resumed=await Local(next,"Stop",Remaining(15));
                    Check.True(resumed.Exit==0 && !File.Exists(receiptFile),"A matching archived recovery must finish an interrupted receipt release: "+resumed.Out+resumed.Error);
                    Check.Equal(recoveryHash,Sha256(recoveryFile));Check.Equal(archiveHash,Sha256(Path.Combine(sessionDir,"interrupted-local-run.json")));CheckEvidence(evidence);
                    var repeated=await Local(next,"Stop",Remaining(15));Check.True(repeated.Exit==0,"Repeated recovered Stop failed: "+repeated.Out+repeated.Error);
                    Check.Equal(recoveryHash,Sha256(recoveryFile));Check.Equal(archiveHash,Sha256(Path.Combine(sessionDir,"interrupted-local-run.json")));CheckEvidence(evidence);
                }
                finally
                {
                    await StopFixture(monitor,shell,startedUtcTicks);
                }
            }
            async Task Reject(string name)
            {
                File.WriteAllBytes(receiptFile,receiptBytes);var rejected=await Local(next,"Stop",Remaining(15));
                Check.True(rejected.Exit!=0,name+" must reject recovery: "+rejected.Out+rejected.Error);
                Check.Bytes(receiptBytes,File.ReadAllBytes(receiptFile));
                CheckEvidence(evidence);
            }
            string recoveryPath=Path.Combine(sessionDir,"stop-recovery.json"),savedRecovery=Path.Combine(sessionDir,"successful-stop-recovery.json");
            string externalRecovery=Path.Combine(outside,"protected-recovery.json");File.WriteAllText(externalRecovery,"independent outside evidence");
            File.Move(recoveryPath,savedRecovery);
            try
            {
                using var link=await TestReparseLink.Create(recoveryPath,externalRecovery,sandbox);
                await Reject("Linked recovery path");
                Check.Equal("independent outside evidence",File.ReadAllText(externalRecovery));
            }
            finally{File.Move(savedRecovery,recoveryPath);}
            string archivePath=Path.Combine(sessionDir,"interrupted-local-run.json");byte[] archiveBytes=File.ReadAllBytes(archivePath);
            byte[] conflictingArchive="independent prior receipt"u8.ToArray();File.WriteAllBytes(archivePath,conflictingArchive);
            try{await Reject("Conflicting recovery archive");Check.Bytes(conflictingArchive,File.ReadAllBytes(archivePath));}
            finally{File.WriteAllBytes(archivePath,archiveBytes);}
            File.Move(recoveryPath,savedRecovery);Directory.CreateDirectory(recoveryPath);
            try{await Reject("Unwritable recovery destination");Check.Bytes(archiveBytes,File.ReadAllBytes(archivePath));}
            finally{Directory.Delete(recoveryPath);File.Move(savedRecovery,recoveryPath);}
            byte[] recoveryBytes=File.ReadAllBytes(recoveryPath);
            foreach(string field in new[]{"RunId","ReceiptSHA256"})
            {
                var mismatchedRecovery=JsonNode.Parse(recoveryBytes)!.AsObject();mismatchedRecovery[field]=field=="RunId"?Guid.NewGuid().ToString("N"):new string('0',64);
                File.WriteAllText(recoveryPath,mismatchedRecovery.ToJsonString());byte[] mismatchBytes=File.ReadAllBytes(recoveryPath);
                try{await Reject("Mismatched recovery "+field);Check.Bytes(mismatchBytes,File.ReadAllBytes(recoveryPath));}
                finally{File.WriteAllBytes(recoveryPath,recoveryBytes);}
            }
            byte[] sessionBytes=File.ReadAllBytes(sessionFile);var mismatchedSession=JsonNode.Parse(sessionBytes)!.AsObject();mismatchedSession["ProjectRoot"]=outside;
            File.WriteAllText(sessionFile,mismatchedSession.ToJsonString());string mismatchHash=Sha256(sessionFile);evidence[sessionFile]=mismatchHash;
            try{await Reject("Mismatched diagnostic session");Check.Equal(mismatchHash,Sha256(sessionFile));}
            finally{File.WriteAllBytes(sessionFile,sessionBytes);evidence[sessionFile]=Sha256(sessionFile);}
            byte[] statusBytes=File.ReadAllBytes(statusFile);var mismatchedStatus=JsonNode.Parse(statusBytes)!.AsObject();
            mismatchedStatus["StartedUtcTicks"]=mismatchedStatus["StartedUtcTicks"]!.GetValue<long>()+1;
            File.WriteAllText(statusFile,mismatchedStatus.ToJsonString());evidence[statusFile]=Sha256(statusFile);
            try{await Reject("Mismatched diagnostic status identity");}
            finally{File.WriteAllBytes(statusFile,statusBytes);evidence[statusFile]=Sha256(statusFile);}
            string helperScript=Path.Combine(sandbox,"living-fixture.ps1");File.WriteAllText(helperScript,"Start-Sleep -Seconds 30");
            using(var living=Start(helperScript,[]))
            {
                long livingStarted=living.StartTime.ToUniversalTime().Ticks;
                Task<string> livingOutput=living.StandardOutput.ReadToEndAsync(),livingError=living.StandardError.ReadToEndAsync();
                try
                {
                    var livingStatus=JsonNode.Parse(statusBytes)!.AsObject();
                    livingStatus["Tracked"]=new JsonArray(new JsonObject{["ProcessId"]=living.Id,["ExecutablePath"]=shell,["StartedUtcTicks"]=livingStarted,["Role"]="ClientChild"});
                    File.WriteAllText(statusFile,livingStatus.ToJsonString());evidence[statusFile]=Sha256(statusFile);
                    await Reject("Living exact tracked identity");Check.True(!living.HasExited,"Rejected recovery must leave the unrelated fixture process alive");
                }
                finally
                {
                    await StopFixture(living,shell,livingStarted);await livingOutput;await livingError;
                    File.WriteAllBytes(statusFile,statusBytes);evidence[statusFile]=Sha256(statusFile);
                }
            }
            File.Delete(receiptFile);finished=true;
        }
        finally
        {
            await File.WriteAllTextAsync(audit,JsonSerializer.Serialize(new{NextRoot=next,SessionFile=sessionFile,Passed=finished,ElapsedSeconds=budget.Elapsed.TotalSeconds,WorkBudgetSeconds=80,TotalBudgetSeconds=85,ClientUI="NOT_OBSERVED",ActualDNF="NOT_RUN"}));
        }
    }
    private static async Task LocalEntry()
    {
        // The shipped host requires MySQL even with local accounts disabled.
        // Use a private schema and pass its credential only to the startup child.
        using var setup=new CancellationTokenSource(TimeSpan.FromSeconds(180));
        await using var database=await MySqlTestDatabase.CreateAsync(setup.Token);
        var state=await BatTests.PrepareBatDatabase(database,["foundation"],setup.Token);
        var (profile,_,_)=await MySqlTestDatabase.LoadProfileAsync(setup.Token);
        var options=new MySqlConnectionStringBuilder(profile){Database=database.Schema};
        string next=Path.Combine(Repository,"Work/DiagnosticLifecycle",Guid.NewGuid().ToString("N"),"Next with spaces");
        Directory.CreateDirectory(Path.Combine(next,"config"));BatTests.CopyHost(next);
        using var vector=JsonDocument.Parse(File.ReadAllText(Path.Combine(Program.Fixtures,"SyntheticPvf.json")));
        string pvf=Path.Combine(next,"synthetic.pvf");File.WriteAllBytes(pvf,Convert.FromHexString(vector.RootElement.GetProperty("RawHex").GetString()!));
        var config=new JsonObject
        {
            ["Server"]=new JsonObject{["Address"]="127.0.0.1",["ChannelPort"]=0,["GamePort"]=0},
            ["Gameplay"]=new JsonObject{["LocalAccountEnabled"]=false},
            ["Storage"]=new JsonObject{["Provider"]="MySql",["MySql"]=new JsonObject
            {
                ["Database"]=database.Schema,["DatabaseId"]=state.DatabaseId.ToString("D"),
                ["ServerUuid"]=database.Factory.ServerUuid.ToString("D"),
                ["ConnectionStringEnvironmentVariable"]=DatabaseVariable
            }},
            ["Diagnostics"]=new JsonObject{["Frames"]="runtime/logs/frames.jsonl"},
            ["Resources"]=new JsonObject{["Pvf"]=pvf,["Probe"]=vector.RootElement.GetProperty("ResourcePath").GetString(),["ClientProfile"]=""},
            ["Lifecycle"]=new JsonObject{["StopFile"]="runtime/stop.request"}
        };
        File.WriteAllText(Path.Combine(next,"config/server.json"),config.ToJsonString());
        string audit=Path.Combine(Program.Work,"local-diagnostics-lifecycle.json");bool finished=false;string? sessionFile=null;
        var budget=Stopwatch.StartNew();
        int Remaining(int maximum,int deadline=85)=>Math.Max(1,Math.Min(maximum,(int)(deadline-budget.Elapsed.TotalSeconds)));
        try
        {
            var started=await Local(next,"Start",Remaining(35),options.ConnectionString);
            Check.True(started.Exit==0,"Local diagnostics startup failed: "+started.Out+started.Error);
            using var ready=JsonDocument.Parse(File.ReadAllText(ClientLaunchPreparation.ReadyPath(next)));
            string receiptFile=Path.Combine(next,"runtime/local-run.json");byte[] receiptBytes=File.ReadAllBytes(receiptFile);
            using var receipt=JsonDocument.Parse(receiptBytes);
            string runId=receipt.RootElement.GetProperty("RunId").GetString()!;
            Check.Equal(runId,ready.RootElement.GetProperty("RunId").GetString());
            sessionFile=receipt.RootElement.GetProperty("DiagnosticSessionFile").GetString()!;
            using var session=JsonDocument.Parse(File.ReadAllText(sessionFile));
            Check.Equal(runId,session.RootElement.GetProperty("RunId").GetString());
            using(var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
            {
                await client.ConnectAsync(IPAddress.Loopback,ready.RootElement.GetProperty("GamePort").GetInt32());
                await client.SendAsync(ProtocolTests.Sample("retry_pcap0152_C2S_op4.bin"),SocketFlags.None);
                await Task.Delay(100);
            }
            var stopped=await Local(next,"Stop",Remaining(50));
            Check.True(stopped.Exit==0,"Local diagnostics shutdown failed: "+stopped.Out+stopped.Error);
            string sessionDir=Path.GetDirectoryName(sessionFile)!;
            Check.True(File.Exists(Path.Combine(sessionDir,"stop.request")),"Normal stop must mark intent before termination");
            using var status=JsonDocument.Parse(File.ReadAllText(Path.Combine(sessionDir,"status.json")));
            Check.Equal("Stopped",status.RootElement.GetProperty("State").GetString());
            Check.True(!File.Exists(Path.Combine(next,"runtime/local-run.json")),"Receipt only removed after drained monitor");
            string events=Path.Combine(next,"runtime/logs/server",runId,"events.jsonl");
            Check.True(File.ReadAllText(events).Contains("ServerRunStopped",StringComparison.Ordinal));
            var frames=File.ReadAllLines(Path.Combine(next,"runtime/logs/frames.jsonl"));
            Check.True(frames.Any(line=>line.Contains("Received",StringComparison.Ordinal)&&line.Contains(runId,StringComparison.Ordinal)),"Actual TCP frame must carry script run identity");
            string[] incidents=Directory.GetFiles(sessionDir,"exit-*.json");
            Check.True(incidents.Length>0,"Owned server termination must be archived");
            foreach(string file in incidents)
            {
                using var incident=JsonDocument.Parse(File.ReadAllText(file));
                Check.Equal("PLANNED_STOP",incident.RootElement.GetProperty("Classification").GetString());
            }
            // Replay a drained receipt in another shell after the monitor has gone.
            var evidence=new[]{sessionFile!,Path.Combine(sessionDir,"status.json"),Path.Combine(sessionDir,"monitor.jsonl")}.Concat(incidents).ToDictionary(path=>path,Sha256);
            File.WriteAllBytes(receiptFile,receiptBytes);var resumed=await Local(next,"Stop",Remaining(20));
            Check.True(resumed.Exit==0,"An exited monitor with a precise Stopped receipt must remain a normal stop: "+resumed.Out+resumed.Error);
            Check.True(!File.Exists(receiptFile) && !File.Exists(Path.Combine(sessionDir,"stop-recovery.json")),"A drained monitor needs no failure recovery record");
            CheckEvidence(evidence);
            finished=true;
        }
        finally
        {
            if(File.Exists(Path.Combine(next,"runtime/local-run.json")))
            {
                try{await Local(next,"Stop",Remaining(20,110));}
                catch(Exception cleanup){await File.WriteAllTextAsync(audit+".cleanup-error.log",cleanup.ToString());}
            }
            await File.WriteAllTextAsync(audit,JsonSerializer.Serialize(new{NextRoot=next,SessionFile=sessionFile,Passed=finished,ElapsedSeconds=budget.Elapsed.TotalSeconds,TotalBudgetSeconds=110}));
        }
    }
}
