using System.Collections.Concurrent;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class BatTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("START BAT rejects unsafe counter ports, reused MySQL identity or schema, and legacy SQLite settings",UnsafeCounterConfiguration);
        yield return("BAT missing output and argument errors preserve nonzero exit",Failures);
        yield return("Root BAT absolute child entry from unrelated cwd: actual Next TEST and STOP without storage",()=>RootEntries(live:false));
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("START BAT in spaced directory: actual MySQL Generic Host and graceful stop",()=>StartStop(SmokeMode.Foundation));
        yield return("START STOP BAT long managed Host and PVF paths: separate MySQL counter and restart recovery",()=>StartStop(SmokeMode.Counter));
        yield return("START BAT shared boundary test mode: atomic MySQL state and graceful stop",()=>StartStop(SmokeMode.SharedBoundary));
        yield return("START STOP BAT local PVF override and environment stop path release MySQL writer and ports",()=>StartStop(SmokeMode.Foundation,layered:true));
        yield return("Root BAT absolute child entry from unrelated cwd: actual MySQL START and MANAGE STOP",()=>RootEntries(live:true));
    }
    internal static Process Start(string bat,string arguments,string cwd,IReadOnlyDictionary<string,string>? environment=null)
    {
        var info=new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe")
        {WorkingDirectory=cwd,UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardOutput=true,RedirectStandardError=true};
        // cmd parses its command tail itself; ArgumentList applies CRT escaping and
        // would turn embedded path quotes into literal backslash-quotes for cmd.
        info.Arguments="/d /c call \""+bat+"\" "+arguments;
        // The parent effective configuration is already captured into the isolated config file.
        // Parent machine ports/paths must not re-override this test's independent runtime.
        foreach(string key in info.Environment.Keys.Where(k=>k.StartsWith(EffectiveConfiguration.EnvironmentPrefix,StringComparison.OrdinalIgnoreCase)).ToArray())info.Environment.Remove(key);
        if(environment!=null)foreach(var pair in environment)info.Environment[pair.Key]=pair.Value;
        return Process.Start(info) ?? throw new InvalidOperationException("Cannot start BAT");
    }
    private enum SmokeMode { Foundation, Counter, SharedBoundary }
    internal static void CopyHost(string root)
    {
        string configuration=Program.Build.Source.GetProperty("Configuration").GetString()!.ToLowerInvariant();
        // The BAT entry expects a release directory; its isolated fixture must contain the current tested build.
        string source=Path.Combine(Program.Root,"artifacts/bin/Serve100.Host",configuration),output=Path.Combine(root,"artifacts/bin/Serve100.Host/release");
        foreach(string file in Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories))
        {string target=Path.Combine(output,Path.GetRelativePath(source,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target);}
    }
    private static async Task StartStop(SmokeMode mode,bool layered=false)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token=deadline.Token;
        bool counterEnabled=mode!=SmokeMode.Foundation,sharedBoundaryEnabled=mode==SmokeMode.SharedBoundary;
        await using var foundation=await MySqlTestDatabase.CreateAsync(token);
        await using var counter=counterEnabled?await MySqlTestDatabase.CreateAsync(token):null;
        var foundationState=await PrepareBatDatabase(foundation,["foundation"],token);
        var counterState=counter is null?null:await PrepareBatDatabase(counter,
            sharedBoundaryEnabled?["foundation","counter","adjustment"]:["foundation","counter"],token);
        if(counterState is not null)
        {
            Check.True(counterState.DatabaseId!=foundationState.DatabaseId);
            Check.True(counter!.Schema!=foundation.Schema);
        }
        string label=layered?"Effective configuration":mode==SmokeMode.Foundation?"Next":mode.ToString();
        string root=Path.Combine(Program.Work,label+" smoke with spaces"),cwd=Path.Combine(Program.Work,"unrelated cwd");Directory.CreateDirectory(cwd);
        const string hostRelative="artifacts/bin/Serve100.Host/release/Serve100.Host.dll";
        const string pvfRelative="resources/synthetic BAT probe.pvf";
        if(mode==SmokeMode.Counter)
        {
            root=Path.Combine(Path.GetTempPath(),"Next long counter "+Guid.NewGuid().ToString("N"));
            int padding=Math.Max(271-Path.GetFullPath(hostRelative,root).Length,261-Path.GetFullPath(pvfRelative,root).Length);
            if(padding>0)root=Path.Combine(root,new string('x',Math.Max(1,padding-1)));
            Check.True(Path.Combine(root,"START_SERVER.bat").Length<260 && Path.Combine(root,"STOP_SERVER.bat").Length<260,
                "Native BAT discovery must remain separate from long managed Host and resource loading");
        }
        Directory.CreateDirectory(Path.Combine(root,"config"));
        CopyHost(root);
        foreach(string bat in new[]{"START_SERVER.bat","STOP_SERVER.bat"})File.Copy(Path.Combine(Program.Root,bat),Path.Combine(root,bat));

        using var synthetic=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(Program.Fixtures,"SyntheticPvf.json"),token));
        var resource=synthetic.RootElement;
        Check.Equal("Synthetic",resource.GetProperty("Origin").GetString());
        byte[] pvfBytes=Convert.FromHexString(resource.GetProperty("RawHex").GetString()!);
        string pvfSha=Convert.ToHexString(SHA256.HashData(pvfBytes));
        Check.Equal(resource.GetProperty("Sha256").GetString(),pvfSha);
        string pvf=pvfRelative,probe=resource.GetProperty("ResourcePath").GetString()!;
        string bodySha=resource.GetProperty("BodySha256").GetString()!;
        if(mode==SmokeMode.Counter)Check.True(Path.GetFullPath(hostRelative,root).Length>270 && Path.GetFullPath(pvf,root).Length>260);
        Directory.CreateDirectory(Path.Combine(root,"resources"));
        await File.WriteAllBytesAsync(Path.Combine(root,pvf),pvfBytes,token);

        var (profile,_,_)=await MySqlTestDatabase.LoadProfileAsync(token);
        var options=new MySqlConnectionStringBuilder(profile);
        const string foundationSecret="S9A1_MYSQL_BAT_FOUNDATION",counterSecret="S9A1_MYSQL_BAT_COUNTER";
        var environment=new Dictionary<string,string>();
        JsonObject Storage(MySqlTestDatabase fixture,MySqlStorageState state,string variable)
        {
            options.Database=fixture.Schema;
            environment[variable]=options.ConnectionString;
            return new(){["Database"]=fixture.Schema,["DatabaseId"]=state.DatabaseId.ToString("D"),
                ["ServerUuid"]=fixture.Factory.ServerUuid.ToString("D"),["ConnectionStringEnvironmentVariable"]=variable};
        }
        var storage=new JsonObject{["Provider"]="MySql",["MySql"]=Storage(foundation,foundationState,foundationSecret)};
        if(counter is not null && counterState is not null)storage["TestMySql"]=Storage(counter,counterState,counterSecret);
        var Safe=CreateRedactor(environment.Values.Append(options.Password));
        var config=new JsonObject
        {
            ["Server"]=new JsonObject{["Address"]="127.0.0.1",["ChannelPort"]=0,["GamePort"]=0},
            ["Gameplay"]=new JsonObject{["LocalAccountEnabled"]=false},
            ["TestModules"]=new JsonObject{["CounterEnabled"]=counterEnabled,["SharedBoundaryEnabled"]=sharedBoundaryEnabled},
            ["Storage"]=storage,
            ["Diagnostics"]=new JsonObject{["Frames"]="runtime/logs/frames.jsonl"},
            ["Lifecycle"]=new JsonObject{["StopFile"]="runtime/stop.request"},
            ["Resources"]=new JsonObject{["Pvf"]=pvf,["Probe"]=probe}
        };
        string stopPath=Path.GetFullPath("runtime/stop.request",root);
        Dictionary<string,string>? stopEnvironment=null;
        if(layered)
        {
            // The checked-in/default resource can be absent while the local file is authoritative.
            config["Resources"]!["Pvf"]="missing default/Script.pvf";config["Resources"]!["Probe"]="missing/default-probe";
            config["Lifecycle"]!["StopFile"]="runtime/requests/server stop.request";
            File.WriteAllText(Path.Combine(root,"config/local.json"),new JsonObject
            { ["Resources"]=new JsonObject{["Pvf"]=pvf,["Probe"]=probe},
              ["Lifecycle"]=new JsonObject{["StopFile"]="runtime/requests/local stop.request"} }.ToJsonString());
            const string variable="SERVE100_NEXT_Lifecycle__StopFile",request="runtime/requests/env stop.request";
            environment[variable]=request;stopEnvironment=new(){[variable]=request};
            stopPath=Path.GetFullPath(request,root);
        }
        File.WriteAllText(Path.Combine(root,"config/server.json"),config.ToJsonString());
        var lines=new ConcurrentQueue<string>();using var process=Start(Path.Combine(root,"START_SERVER.bat"),"",cwd,environment);
        Task capture=Capture(process.StandardOutput,lines);Task<string> errors=process.StandardError.ReadToEndAsync();bool normal=false;
        string readyPath=ClientLaunchPreparation.ReadyPath(root);
        try
        {
            while(!lines.Any(l=>l.Contains("FoundationReady",StringComparison.Ordinal)))
            {if(process.HasExited)throw new InvalidOperationException("Host exited early: "+Safe(await errors)+Safe(string.Join('\n',lines)));await Task.Delay(50,token);}
            Check.True(lines.Any(line=>line.Contains("ResourceReady",StringComparison.Ordinal) && line.Contains(probe,StringComparison.Ordinal) && line.Contains(bodySha,StringComparison.Ordinal)),
                "The actual Host must probe the exact synthetic resource");
            using var ready=JsonDocument.Parse(await File.ReadAllTextAsync(readyPath,token));
            var metadata=ready.RootElement;
            int[] ports=[metadata.GetProperty("ChannelPort").GetInt32(),metadata.GetProperty("GamePort").GetInt32()];
            Check.True(ports.All(port=>port>0));Check.Equal(2,ports.Distinct().Count());
            Check.Equal(foundationState.DatabaseId,metadata.GetProperty("DatabaseId").GetGuid());
            Check.True(!metadata.GetProperty("LocalEntry").GetBoolean());
            string copiedHost=Path.GetFullPath("artifacts/bin/Serve100.Host/release/Serve100.Host.dll",root);
            Check.True(string.Equals(copiedHost,NormalizeNativePath(metadata.GetProperty("HostPath").GetString()!),StringComparison.OrdinalIgnoreCase));
            Check.Equal(Program.Build.HostOutputAssemblies.Single(assembly=>assembly.Project=="Serve100.Host").Sha256,
                metadata.GetProperty("HostSha256").GetString());
            Check.Equal(counterEnabled,lines.Any(l=>l.Contains("TestCounterReady",StringComparison.Ordinal)));
            Check.Equal(sharedBoundaryEnabled,lines.Any(l=>l.Contains("TestSharedBoundaryReady",StringComparison.Ordinal)));
            await CheckBatWriter(foundation,foundationState,held:true,token);
            if(counter is not null && counterState is not null)await CheckBatWriter(counter,counterState,held:true,token);
            using(var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
            {
                await client.ConnectAsync(IPAddress.Loopback,ports[1],token);
                await CounterTests.Write(client,ProtocolTests.Sample("retry_pcap0152_C2S_op4.bin"));
                await Task.Delay(100,token);
                if(counterEnabled)
                {
                    var opened=await CounterTests.Exchange(client,new(77,0,0,0,0));
                    Check.Equal(((byte)CounterStatus.Opened,77U,0L,0UL),(opened.Status,opened.CounterId,opened.Value,opened.Revision));
                    var added=await CounterTests.Exchange(client,new(77,1,1,0,40));
                    Check.Equal(((byte)CounterStatus.Committed,77U,1UL,40L,1UL),(added.Status,added.CounterId,added.RequestId,added.Value,added.Revision));
                    if(sharedBoundaryEnabled)
                    {
                        var request=new AdjustmentRequest(77,2,1,7);
                        byte[] raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,AdjustmentPackets.Class,AdjustmentPackets.RequestOpcode,9,AdjustmentPackets.WriteRequest(request));
                        await CounterTests.Write(client,raw);
                        byte[] reply=new byte[61];int received=0;using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        while(received<reply.Length)
                        {int count=await client.ReceiveAsync(reply.AsMemory(received),SocketFlags.None,timeout.Token);Check.True(count>0,"Unexpected adjustment reply EOF");received+=count;}
                        // Verify the complete frame independently before the normal DTO parser checks its fields.
                        Check.Equal((byte)0xFE,reply[0]);Check.Equal((ushort)0xFF04,BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(1)));
                        Check.Equal(61,BinaryPrimitives.ReadInt32LittleEndian(reply.AsSpan(3)));Check.Equal((ushort)9,BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(11)));
                        Check.Equal(47L,BinaryPrimitives.ReadInt64LittleEndian(reply.AsSpan(29)));
                        Check.Equal(2UL,BinaryPrimitives.ReadUInt64LittleEndian(reply.AsSpan(37)));
                        Check.Equal(7L,BinaryPrimitives.ReadInt64LittleEndian(reply.AsSpan(45)));Check.Equal(1L,BinaryPrimitives.ReadInt64LittleEndian(reply.AsSpan(53)));
                        var packet=PacketCodec.Decode(reply,TransportKind.Game,PacketDirection.ServerToClient);
                        var result=AdjustmentPackets.ReadReply(packet.Body);Check.Equal(77U,result.CounterId);Check.Equal(2UL,result.RequestId);
                        Check.Equal((byte)CounterStatus.Committed,result.Status);Check.Equal(47L,result.Value);Check.Equal(2UL,result.Revision);
                        Check.Equal(7L,result.TotalApplied);Check.Equal(1L,result.Operations);
                    }
                }
            }
            var stop=await ExitWithOutput(Path.Combine(root,"STOP_SERVER.bat"),"",cwd,stopEnvironment);
            Check.Equal(0,stop.Exit);Check.Equal("",stop.Error);
            using(var requested=JsonDocument.Parse(stop.Output))
            {
                Check.Equal("StopRequested",requested.RootElement.GetProperty("Outcome").GetString());
                Check.True(string.Equals(stopPath,Path.GetFullPath(requested.RootElement.GetProperty("Path").GetString()!),StringComparison.OrdinalIgnoreCase));
            }
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));await capture;Check.Equal(0,process.ExitCode);
            string stderr=await errors;Check.True(stderr.Length==0,Safe(stderr));
            Check.True(lines.Any(l=>l.Contains("ServerStopped",StringComparison.Ordinal)));
            Check.Equal("stop\n",File.ReadAllText(stopPath));Check.True(!File.Exists(readyPath));
            if(layered)
            {
                Check.True(!File.Exists(Path.Combine(root,"runtime/stop.request")));
                Check.True(!File.Exists(Path.Combine(root,"runtime/requests/server stop.request")));
                Check.True(!File.Exists(Path.Combine(root,"runtime/requests/local stop.request")));
            }
            foreach(int port in ports){using var bind=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);bind.Bind(new IPEndPoint(IPAddress.Loopback,port));}
            Check.True(!Directory.Exists(Path.Combine(root,"runtime/data")));
            Check.True(!Directory.Exists(Path.Combine(root,"runtime/test-modules")));
            await CheckBatWriter(foundation,foundationState,held:false,token);
            await using(var db=await foundation.Factory.OpenAsync(token,dedicated:true))
            {
                var tables=await MySqlSchemaValidator.ReadTablesAsync(db,token);
                Check.True(tables.ContainsKey("foundation_state")&&!tables.ContainsKey("test_counter_state")&&!tables.ContainsKey("test_adjustment_state"));
            }
            if(counter is not null && counterState is not null)
            {
                await CheckBatWriter(counter,counterState,held:false,token);
                await CheckColdBatCounter(counter,sharedBoundaryEnabled,token);
                if(!sharedBoundaryEnabled)
                {
                    await RestartCounterBat(root,cwd,environment,stopPath,foundation,foundationState,counter,counterState,Safe,token);
                    await CheckColdBatCounter(counter,shared:false,token,restarted:true);
                }
            }
            string frames=Path.Combine(root,"runtime/logs/frames.jsonl");
            AssertReleasedFile(frames);
            Check.True(File.ReadAllLines(frames).Any(l=>l.Contains("Received",StringComparison.Ordinal)));
            if(sharedBoundaryEnabled)
            {
                var traces=File.ReadAllLines(frames).Select(l=>JsonDocument.Parse(l)).ToArray();
                try
                {
                    Check.Equal(1,traces.Count(d=>d.RootElement.GetProperty("Outcome").GetString()=="TestAdjustmentCommitted"));
                    Check.Equal(1,traces.Count(d=>d.RootElement.GetProperty("Outcome").GetString()=="Sent" && d.RootElement.GetProperty("Opcode").GetInt32()==0xFF04 && d.RootElement.GetProperty("Length").GetInt32()==61));
                }
                finally{foreach(var trace in traces)trace.Dispose();}
            }
            Check.Equal(pvfSha,Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(root,pvf),token))));
            AssertReleasedFile(Path.Combine(root,pvf));
            normal=true;
        }
        finally
        {
            if(!process.HasExited)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(stopPath)!);File.WriteAllText(stopPath,"stop");
                try{await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));}
                catch(TimeoutException){process.Kill(entireProcessTree:true);await process.WaitForExitAsync();}
            }
            await capture;await errors;File.WriteAllLines(Path.Combine(Program.Work,"bat-"+label+"-smoke-stdout.jsonl"),lines.Select(Safe));
            File.WriteAllText(Path.Combine(Program.Work,"bat-"+label+"-smoke-result.json"),JsonSerializer.Serialize(new
                {NormalShutdown=normal,Root=root,Pid=process.Id,PvfSha256=pvfSha,FoundationDatabaseId=foundationState.DatabaseId,
                    CounterDatabaseId=counterState?.DatabaseId,CounterEnabled=counterEnabled,SharedBoundaryEnabled=sharedBoundaryEnabled}));
        }
    }
    internal static async Task<MySqlStorageState> PrepareBatDatabase(MySqlTestDatabase fixture,string[] modules,CancellationToken token)
    {
        var state=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,modules,token);
        // Only these disposable fixture schemas bypass the reviewed activation command.
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,
            "UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1",token);
        return state;
    }
    private static async Task CheckBatWriter(MySqlTestDatabase fixture,MySqlStorageState prepared,bool held,CancellationToken token)
    {
        await using var db=await fixture.Factory.OpenAsync(token,dedicated:true);
        var state=await MySqlSchemaMigrations.ReadStateAsync(db,null,"",token)??throw new InvalidDataException("BAT writer state is missing");
        Check.Equal(prepared.DatabaseId,state.DatabaseId);Check.Equal(prepared.Modules,state.Modules);
        Check.Equal(MySqlStoragePhase.Active,state.Phase);Check.True(state.WriteAdmissionOpened);
        Check.Equal(prepared.WriterGeneration+1,state.WriterGeneration);Check.True(state.WriterConnection is >0);
        using var ownership=MySqlWriteTransaction.OwnershipCommand(db,null,MySqlSchemaMigrations.LockName(fixture.Factory));
        var holder=await ownership.ExecuteScalarAsync(token);
        if(held)Check.Equal(state.WriterConnection!.Value,Convert.ToUInt64(holder));
        else Check.True(holder is null or DBNull,"STOP BAT must release the MySQL writer lock");
    }
    private static async Task CheckColdBatCounter(MySqlTestDatabase fixture,bool shared,CancellationToken token,bool restarted=false)
    {
        await using var db=await fixture.Factory.OpenAsync(token,dedicated:true);
        using var command=db.CreateCommand();
        command.CommandText="SELECT id,value,revision,last_request,last_delta,epoch FROM test_counter_state";
        long value=shared?47:restarted?37:40,revision=shared||restarted?2:1;
        int delta=shared?7:restarted?-3:40;
        long epoch=restarted?2:1;
        await using(var rows=await command.ExecuteReaderAsync(token))
        {
            Check.True(await rows.ReadAsync(token));
            Check.Equal((77L,value,revision,revision,delta,epoch),
                (rows.GetInt64(0),rows.GetInt64(1),rows.GetInt64(2),rows.GetInt64(3),rows.GetInt32(4),rows.GetInt64(5)));
            Check.True(!await rows.ReadAsync(token));
        }
        command.CommandText="SELECT counter_id,revision,request_id,delta,value FROM test_counter_commits ORDER BY revision";
        await using(var rows=await command.ExecuteReaderAsync(token))
        {
            Check.True(await rows.ReadAsync(token));
            Check.Equal((77L,1L,1L,40,40L),(rows.GetInt64(0),rows.GetInt64(1),rows.GetInt64(2),rows.GetInt32(3),rows.GetInt64(4)));
            if(shared||restarted)
            {
                Check.True(await rows.ReadAsync(token));
                Check.Equal((77L,2L,2L,delta,value),(rows.GetInt64(0),rows.GetInt64(1),rows.GetInt64(2),rows.GetInt32(3),rows.GetInt64(4)));
            }
            Check.True(!await rows.ReadAsync(token));
        }
        if(shared)
        {
            command.CommandText="SELECT counter_id,total_applied,operations,`last_value`,last_revision FROM test_adjustment_state";
            await using var rows=await command.ExecuteReaderAsync(token);
            Check.True(await rows.ReadAsync(token));
            Check.Equal((77L,7L,1L,value,revision),(rows.GetInt64(0),rows.GetInt64(1),rows.GetInt64(2),rows.GetInt64(3),rows.GetInt64(4)));
            Check.True(!await rows.ReadAsync(token));
        }
    }
    private static async Task Capture(StreamReader reader,ConcurrentQueue<string> lines)
    {while(await reader.ReadLineAsync() is { } line)lines.Enqueue(line);}

    private static async Task RootEntries(bool live)
    {
        Check.True(OperatingSystem.IsWindows(),"Root BAT entry regression is a Windows native command boundary");
        string repository=Path.GetFullPath(Path.Combine(Program.Root,".."));
        string fixture=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"Next root "+Guid.NewGuid().ToString("N")));
        string next=Path.Combine(fixture,"Server"),commands=Path.Combine(fixture,"Tool","Commands"),cwd=Path.Combine(fixture,"unrelated cwd");
        string audit=Path.Combine(Program.Work,live?"root-entry-bat":"root-entry-bat-offline");
        Directory.CreateDirectory(audit);Directory.CreateDirectory(commands);Directory.CreateDirectory(cwd);Directory.CreateDirectory(Path.Combine(next,"config"));
        string host=Path.Combine(next,"artifacts/bin/Serve100.Host/release/Serve100.Host.dll");
        Check.True(host.Length<260 && fixture.Contains(' '),"This fixture isolates native relative BAT resolution from MAX_PATH");CopyHost(next);
        var dlls=Program.Build.HostOutputAssemblies.Select(assembly=>new{assembly.Project,Path=Path.Combine(next,"artifacts/bin/Serve100.Host/release",assembly.File),
            Sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(next,"artifacts/bin/Serve100.Host/release",assembly.File))))}).ToArray();
        foreach(var dll in dlls)Check.Equal(Program.Build.HostOutputAssemblies.Single(assembly=>assembly.Project==dll.Project).Sha256,dll.Sha256);
        var bats=new List<object>();
        foreach(string bat in new[]{"TEST.bat","START.bat","STOP.bat","START_SERVER.bat","STOP_SERVER.bat","MANAGE.bat","LAUNCH_CLIENT.bat"})
        {string target=Path.Combine(commands,bat);File.Copy(Path.Combine(repository,"Tool","Commands",bat),target);bats.Add(new{Path=target,Sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(target)))});}
        foreach(string bat in new[]{"TEST.bat","START_SERVER.bat","STOP_SERVER.bat","LAUNCH_CLIENT.bat"})
        {string target=Path.Combine(next,bat);File.Copy(Path.Combine(Program.Root,bat),target);bats.Add(new{Path=target,Sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(target)))});}
        Directory.CreateDirectory(Path.Combine(next,"Tool"));
        File.Copy(Path.Combine(Program.Root,"Tool","Test-Source.ps1"),Path.Combine(next,"Tool","Test-Source.ps1"));
        Check.True(!Directory.Exists(Path.Combine(fixture,"Server","Serve100")) && !Directory.Exists(Path.Combine(fixture,"LegacyEntries")),"Only actual Next outputs and current entry BATs belong in this fixture");
        string stop=Path.GetFullPath("runtime/requests/root stop.request",next),trace=Path.GetFullPath("runtime/logs/root entry frames.jsonl",next);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token=deadline.Token;
        var storage=new JsonObject{["Provider"]="MySql"};
        Dictionary<string,string>? environment=null;
        Func<string,string>? safe=null;
        await using var database=live?await MySqlTestDatabase.CreateAsync(token):null;
        var prepared=database is null?null:await PrepareBatDatabase(database,["foundation"],token);
        if(database is not null && prepared is not null)
        {
            const string secret="S9A1_MYSQL_ROOT_BAT";
            var (profile,_,_)=await MySqlTestDatabase.LoadProfileAsync(token);
            var options=new MySqlConnectionStringBuilder(profile){Database=database.Schema};
            environment=new(){[secret]=options.ConnectionString};
            safe=CreateRedactor(environment.Values.Append(options.Password));
            storage["MySql"]=new JsonObject
            {
                ["Database"]=database.Schema,["DatabaseId"]=prepared.DatabaseId.ToString("D"),
                ["ServerUuid"]=database.Factory.ServerUuid.ToString("D"),["ConnectionStringEnvironmentVariable"]=secret
            };
        }
        var config=new JsonObject
        {
            ["Server"]=new JsonObject{["Address"]="127.0.0.1",["ChannelPort"]=0,["GamePort"]=0,["ReceiveQueueCapacity"]=1,["SendQueueCapacity"]=1,["SessionQueueCapacity"]=1},
            ["Gameplay"]=new JsonObject{["LocalAccountEnabled"]=false},
            ["TestModules"]=new JsonObject{["CounterEnabled"]=false,["SharedBoundaryEnabled"]=false},
            ["Storage"]=storage,
            ["Diagnostics"]=new JsonObject{["Frames"]="runtime/logs/root entry frames.jsonl"},
            ["Lifecycle"]=new JsonObject{["StopFile"]="runtime/requests/root stop.request"},
            ["Resources"]=new JsonObject{["Pvf"]="missing private resources/Script.pvf",["Probe"]="missing/private",["ClientProfile"]="missing private resources/profile.json"}
        };
        void SaveConfig()=>File.WriteAllText(Path.Combine(next,"config/server.json"),config.ToJsonString());
        var steps=new List<object>();bool successful=false;object? started=null;string? pvfSha=null;
        async Task<(int Exit,string Output,string Error)> Run(string name,string bat,string arguments="",bool withStorage=false)
        {
            string absolute=Path.Combine(commands,bat);
            var result=await ExitWithOutput(absolute,arguments,cwd,withStorage?environment:null,withStorage?safe:null);
            string prefix=Path.Combine(audit,name);await File.WriteAllTextAsync(prefix+".stdout.log",result.Output);await File.WriteAllTextAsync(prefix+".stderr.log",result.Error);
            steps.Add(new{Name=name,Bat=absolute,Arguments=arguments,WorkingDirectory=cwd,result.Exit,
                Stdout=prefix+".stdout.log",StdoutSha256=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(result.Output))),
                Stderr=prefix+".stderr.log",StderrSha256=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(result.Error)))});return result;
        }
        try
        {
            if(database is null || prepared is null || safe is null)
            {
                // Invalid suite must reach the real child parser before BUILD is called.
                var test=await Run("test-invalid-suite","TEST.bat","--suite invalid");Check.Equal(2,test.Exit);Check.True(test.Error.Contains("Use TEST.bat",StringComparison.Ordinal));
                Check.Equal(2,(await Run("manage-test-invalid-suite","MANAGE.bat","Test --suite invalid")).Exit);
                Check.True(!Directory.Exists(Path.Combine(next,"artifacts/build")),"Invalid TEST arguments must not build");
                using(var channelLease=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
                using(var gameLease=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
                {
                    channelLease.Bind(new IPEndPoint(IPAddress.Loopback,0));gameLease.Bind(new IPEndPoint(IPAddress.Loopback,0));
                    config["Server"]!["ChannelPort"]=((IPEndPoint)channelLease.LocalEndPoint!).Port;config["Server"]!["GamePort"]=((IPEndPoint)gameLease.LocalEndPoint!).Port;SaveConfig();
                    foreach(var entry in new[]{("stop","STOP.bat",""),("stop-server","STOP_SERVER.bat",""),("manage-stop","MANAGE.bat","-Action Stop")})
                    {
                        var result=await Run(entry.Item1,entry.Item2,entry.Item3);Check.Equal(0,result.Exit);Check.Equal("",result.Error);
                        using var requested=JsonDocument.Parse(result.Output);Check.Equal("StopRequested",requested.RootElement.GetProperty("Outcome").GetString());
                        string actualStop=Path.GetFullPath(requested.RootElement.GetProperty("Path").GetString()!);
                        Check.True(string.Equals(stop,actualStop,StringComparison.OrdinalIgnoreCase),"Root STOP must address the exact Next stop path: "+actualStop);Check.Equal("stop\n",File.ReadAllText(stop));
                        Check.True(!Directory.Exists(Path.Combine(next,"runtime/data")) && !Directory.Exists(Path.Combine(next,"runtime/logs")),"STOP must not initialize storage or diagnostics");
                        Check.True(!File.Exists(ClientLaunchPreparation.ReadyPath(next)),"STOP must not start a listener or publish readiness");
                    }
                }
                successful=true;
                return;
            }
            SaveConfig();
            var generation=prepared;
            foreach(var entry in new[]{("start-missing-pvf","START.bat"),("start-server-missing-pvf","START_SERVER.bat")})
            {
                var result=await Run(entry.Item1,entry.Item2,withStorage:true);Check.Equal(1,result.Exit);
                Check.True(result.Error.Contains("StartupOrShutdownFailed",StringComparison.Ordinal) && result.Error.Contains("missing private resources",StringComparison.Ordinal),"Root START must enter the actual Next Host and report its missing resource: "+result.Output+result.Error);
                Check.True(!File.Exists(ClientLaunchPreparation.ReadyPath(next)) && !result.Output.Contains("FoundationReady",StringComparison.Ordinal));
                await CheckBatWriter(database,generation,held:false,token);
                generation=generation with { WriterGeneration=generation.WriterGeneration+1 };
            }
            using var synthetic=JsonDocument.Parse(File.ReadAllText(Path.Combine(Program.Fixtures,"SyntheticPvf.json")));var resource=synthetic.RootElement;
            Check.Equal("Synthetic",resource.GetProperty("Origin").GetString());byte[] raw=Convert.FromHexString(resource.GetProperty("RawHex").GetString()!);
            pvfSha=Convert.ToHexString(SHA256.HashData(raw));Check.Equal(resource.GetProperty("Sha256").GetString(),pvfSha);
            string pvf=Path.Combine(next,"resources/synthetic root entry.pvf");Directory.CreateDirectory(Path.GetDirectoryName(pvf)!);File.WriteAllBytes(pvf,raw);
            string probe=resource.GetProperty("ResourcePath").GetString()!,bodySha=resource.GetProperty("BodySha256").GetString()!;
            config["Resources"]!["Pvf"]=pvf;config["Resources"]!["Probe"]=probe;config["Resources"]!["ClientProfile"]="";SaveConfig();
            var lines=new ConcurrentQueue<string>();using var process=Start(Path.Combine(commands,"START.bat"),"",cwd,environment);
            Task capture=Capture(process.StandardOutput,lines);Task<string> errors=process.StandardError.ReadToEndAsync();bool hostNormal=false;int[] ports=[];JsonElement? readySnapshot=null;
            try
            {
                var watch=Stopwatch.StartNew();
                while(!lines.Any(line=>line.Contains("FoundationReady",StringComparison.Ordinal)))
                {if(process.HasExited)throw new InvalidOperationException("Root START Host exited: "+safe(await errors)+safe(string.Join('\n',lines)));if(watch.Elapsed>TimeSpan.FromSeconds(30))throw new TimeoutException("Root START Host readiness timeout");await Task.Delay(25,token);}
                Check.True(lines.Any(line=>line.Contains("ResourceReady",StringComparison.Ordinal) && line.Contains(probe,StringComparison.Ordinal) && line.Contains(bodySha,StringComparison.Ordinal)),
                    "Root START must probe the exact synthetic resource");
                byte[] readyBytes=File.ReadAllBytes(ClientLaunchPreparation.ReadyPath(next));File.WriteAllBytes(Path.Combine(audit,"normal-start.ready.json"),readyBytes);
                using(var ready=JsonDocument.Parse(readyBytes))readySnapshot=ready.RootElement.Clone();
                var metadata=readySnapshot.Value;ports=[metadata.GetProperty("ChannelPort").GetInt32(),metadata.GetProperty("GamePort").GetInt32()];
                Check.True(ports.All(port=>port>0 && port!=7001 && port!=10019));Check.Equal(2,ports.Distinct().Count());
                Check.Equal(false,metadata.GetProperty("LocalEntry").GetBoolean());Check.Equal(prepared.DatabaseId,metadata.GetProperty("DatabaseId").GetGuid());
                await CheckBatWriter(database,generation,held:true,token);
                Check.True(string.Equals(Path.GetFullPath(host),Path.GetFullPath(metadata.GetProperty("HostPath").GetString()!),StringComparison.OrdinalIgnoreCase),"Readiness must identify the exact copied Next Host path");
                Check.Equal(Program.Build.HostOutputAssemblies.Single(a=>a.Project=="Serve100.Host").Sha256,metadata.GetProperty("HostSha256").GetString());
                using(var channel=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
                using(var game=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
                {
                    await channel.ConnectAsync(IPAddress.Loopback,ports[0],token);await game.ConnectAsync(IPAddress.Loopback,ports[1],token);
                    await CounterTests.Write(channel,PacketCodec.EncodeChannel(PacketDirection.ClientToServer,11,new byte[32]));
                    await CounterTests.Write(game,PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,4,7,[0,0]));
                    await Check.Eventually(()=>PendingTraces(trace)>=2);
                    Check.Equal(0,(await Run("normal-manage-stop","MANAGE.bat","Stop")).Exit);
                    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    foreach(var client in new[]{channel,game})try{Check.Equal(0,await client.ReceiveAsync(new byte[1],SocketFlags.None,timeout.Token));}catch(SocketException){Check.True(true);}
                }
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));await capture;
                Check.Equal(0,process.ExitCode);Check.Equal("",safe(await errors));Check.True(lines.Any(line=>line.Contains("ServerStopped",StringComparison.Ordinal)));
                foreach(int port in ports){using var bind=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);bind.Bind(new IPEndPoint(IPAddress.Loopback,port));}
                Check.Equal("stop\n",File.ReadAllText(stop));Check.True(!File.Exists(ClientLaunchPreparation.ReadyPath(next)));
                AssertReleasedFile(trace);AssertReleasedFile(pvf);
                Check.Equal(pvfSha,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(pvf))));
                await CheckBatWriter(database,generation,held:false,token);
                Check.True(!Directory.Exists(Path.Combine(next,"runtime/data")) && !Directory.Exists(Path.Combine(next,"runtime/test-modules")));
                hostNormal=true;successful=true;
            }
            finally
            {
                Directory.CreateDirectory(Path.GetDirectoryName(stop)!);File.WriteAllText(stop,"stop\n");
                if(!process.HasExited){try{await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));}catch(TimeoutException){process.Kill(entireProcessTree:true);await process.WaitForExitAsync();}}
                await capture;
                File.WriteAllLines(Path.Combine(audit,"normal-start.stdout.jsonl"),lines.Select(safe));
                File.WriteAllText(Path.Combine(audit,"normal-start.stderr.log"),safe(await errors));
                started=new{NormalShutdown=hostNormal,ProcessId=process.Id,ExitCode=process.ExitCode,Ports=ports,Ready=readySnapshot,
                    DatabaseId=prepared.DatabaseId,WriterGeneration=generation.WriterGeneration+1,
                    ReadyPath=Path.Combine(audit,"normal-start.ready.json"),
                    ReadySha256=File.Exists(Path.Combine(audit,"normal-start.ready.json"))?Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(audit,"normal-start.ready.json")))):null,
                    Stdout=Path.Combine(audit,"normal-start.stdout.jsonl"),StdoutSha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(audit,"normal-start.stdout.jsonl")))),
                    Stderr=Path.Combine(audit,"normal-start.stderr.log"),StderrSha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(audit,"normal-start.stderr.log"))))};
            }
        }
        finally
        {
            File.WriteAllText(Path.Combine(audit,"receipt.json"),JsonSerializer.Serialize(new{Schema=1,Build=Program.Build,Successful=successful,
                Mode=live?"NativeRootEntryMySqlSyntheticResources":"NativeRootEntryWithoutStorage",FixtureRoot=fixture,NextRoot=next,
                WorkingDirectory=cwd,EntryBats=bats,SyntheticPvfSha256=pvfSha,
                ActualHostOutputAssemblies=dlls,Steps=steps,Started=started,ClientUI="NOT_OBSERVED",Launcher="NOT_RUN",FixtureRetained=true},new JsonSerializerOptions{WriteIndented=true}));
        }
    }
    private static int PendingTraces(string path)
    {
        if(!File.Exists(path))return 0;
        using var reader=new StreamReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite));int pending=0;
        while(reader.ReadLine() is {} line)if(line.Contains("\"Outcome\":\"PENDING\"",StringComparison.Ordinal))pending++;
        return pending;
    }

    private static async Task RestartCounterBat(string root,string cwd,IReadOnlyDictionary<string,string> environment,string stopPath,
        MySqlTestDatabase foundation,MySqlStorageState foundationState,MySqlTestDatabase counter,MySqlStorageState counterState,
        Func<string,string> safe,CancellationToken token)
    {
        var priorFoundation=foundationState with { WriterGeneration=foundationState.WriterGeneration+1 };
        var priorCounter=counterState with { WriterGeneration=counterState.WriterGeneration+1 };
        string readyPath=ClientLaunchPreparation.ReadyPath(root);
        string trace=Path.Combine(root,"runtime/logs/frames.jsonl");
        Check.True(!File.Exists(readyPath));Check.Equal("stop\n",File.ReadAllText(stopPath));
        var lines=new ConcurrentQueue<string>();
        using var process=Start(Path.Combine(root,"START_SERVER.bat"),"",cwd,environment);
        Task capture=Capture(process.StandardOutput,lines);Task<string> errors=process.StandardError.ReadToEndAsync();
        try
        {
            while(!lines.Any(line=>line.Contains("FoundationReady",StringComparison.Ordinal)))
            {
                if(process.HasExited)throw new InvalidOperationException("Restarted counter Host exited: "+safe(await errors)+safe(string.Join('\n',lines)));
                await Task.Delay(50,token);
            }
            Check.True(lines.Any(line=>line.Contains("TestCounterReady",StringComparison.Ordinal)));
            Check.True(!File.Exists(stopPath),"Restart must clear its previous stop request");
            using var ready=JsonDocument.Parse(await File.ReadAllTextAsync(readyPath,token));
            Check.Equal(foundationState.DatabaseId,ready.RootElement.GetProperty("DatabaseId").GetGuid());
            int[] ports=[ready.RootElement.GetProperty("ChannelPort").GetInt32(),ready.RootElement.GetProperty("GamePort").GetInt32()];
            Check.True(ports.All(port=>port>0));Check.Equal(2,ports.Distinct().Count());
            await CheckBatWriter(foundation,priorFoundation,held:true,token);
            await CheckBatWriter(counter,priorCounter,held:true,token);
            using(var channel=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
            using(var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
            {
                await channel.ConnectAsync(IPAddress.Loopback,ports[0],token);await client.ConnectAsync(IPAddress.Loopback,ports[1],token);
                var opened=await CounterTests.Exchange(client,new(77,0,0,0,0));
                Check.Equal(((byte)CounterStatus.Opened,77U,40L,1UL),(opened.Status,opened.CounterId,opened.Value,opened.Revision));
                var committed=await CounterTests.Exchange(client,new(77,1,2,1,-3));
                Check.Equal(((byte)CounterStatus.Committed,77U,2UL,37L,2UL),(committed.Status,committed.CounterId,committed.RequestId,committed.Value,committed.Revision));
            }
            var stop=await ExitWithOutput(Path.Combine(root,"STOP_SERVER.bat"),"",cwd);
            Check.Equal(0,stop.Exit);Check.Equal("",stop.Error);
            using(var requested=JsonDocument.Parse(stop.Output))
            {
                Check.Equal("StopRequested",requested.RootElement.GetProperty("Outcome").GetString());
                Check.True(string.Equals(stopPath,Path.GetFullPath(requested.RootElement.GetProperty("Path").GetString()!),StringComparison.OrdinalIgnoreCase));
            }
            await process.WaitForExitAsync(token);await capture;Check.Equal(0,process.ExitCode);Check.Equal("",safe(await errors));
            Check.True(lines.Any(line=>line.Contains("ServerStopped",StringComparison.Ordinal)));
            Check.Equal("stop\n",File.ReadAllText(stopPath));Check.True(!File.Exists(readyPath));
            await CheckBatWriter(foundation,priorFoundation,held:false,token);
            await CheckBatWriter(counter,priorCounter,held:false,token);
            foreach(int port in ports){using var bind=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);bind.Bind(new IPEndPoint(IPAddress.Loopback,port));}
            Check.Equal(2,File.ReadLines(trace).Count(line=>line.Contains("TestCounterCommitted",StringComparison.Ordinal)));
        }
        finally
        {
            if(!process.HasExited)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(stopPath)!);File.WriteAllText(stopPath,"stop");
                try{await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));}
                catch(TimeoutException){process.Kill(entireProcessTree:true);await process.WaitForExitAsync();}
            }
            await capture;
            await File.WriteAllLinesAsync(Path.Combine(Program.Work,"bat-Counter-restart-stdout.jsonl"),lines.Select(safe));
            await File.WriteAllTextAsync(Path.Combine(Program.Work,"bat-Counter-restart-stderr.log"),safe(await errors));
        }
    }
    private static Func<string,string> CreateRedactor(IEnumerable<string> values)
    {
        var privateValues=values.Where(value=>value.Length!=0)
            .SelectMany(value=>new[]{value,JsonEncodedText.Encode(value).ToString()}).Distinct(StringComparer.Ordinal).ToArray();
        return text=>
        {
            foreach(string value in privateValues)text=text.Replace(value,"<redacted>",StringComparison.Ordinal);
            return text;
        };
    }
    private static string NormalizeNativePath(string path)
    {
        if(path.StartsWith(@"\\?\UNC\",StringComparison.OrdinalIgnoreCase))path=@"\\"+path[8..];
        else if(path.StartsWith(@"\\?\",StringComparison.Ordinal))path=path[4..];
        return Path.GetFullPath(path);
    }
    private static void AssertReleasedFile(string path)
    {using var exclusive=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);Check.True(exclusive.Length>0,"Released file must be nonempty: "+path);}
    internal static async Task<int> Exit(string bat,string args,string cwd,IReadOnlyDictionary<string,string>? environment=null)
        => (await ExitWithOutput(bat,args,cwd,environment)).Exit;
    internal static async Task<(int Exit,string Output,string Error)> ExitWithOutput(string bat,string args,string cwd,
        IReadOnlyDictionary<string,string>? environment=null,Func<string,string>? redact=null)
    {
        using var process=Start(bat,args,cwd,environment);
        Task<string> output=process.StandardOutput.ReadToEndAsync(),error=process.StandardError.ReadToEndAsync();
        string stdout="",stderr="";bool completed=false;
        string prefix=Path.Combine(Program.Work,"bat-exits",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path.GetDirectoryName(prefix)!);
        try {await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));completed=true;}
        finally
        {
            if(!process.HasExited){process.Kill(entireProcessTree:true);await process.WaitForExitAsync();}
            stdout=await output;stderr=await error;
            if(redact is not null){stdout=redact(stdout);stderr=redact(stderr);}
            await File.WriteAllTextAsync(prefix+".stdout.log",stdout);await File.WriteAllTextAsync(prefix+".stderr.log",stderr);
            await File.WriteAllTextAsync(prefix+".json",JsonSerializer.Serialize(new {Bat=bat,Arguments=args,WorkingDirectory=cwd,Completed=completed,
                ExitCode=process.ExitCode,Stdout=prefix+".stdout.log",Stderr=prefix+".stderr.log"}));
        }
        return(process.ExitCode,stdout,stderr);
    }
    private static async Task Failures()
    {
        string identity=Path.Combine(Program.Root,"artifacts/build/identity.json"),receipt=Path.Combine(AppContext.BaseDirectory,"build-verified.json");
        byte[]? beforeIdentity=File.Exists(identity)?File.ReadAllBytes(identity):null,beforeReceipt=File.Exists(receipt)?File.ReadAllBytes(receipt):null;
        string empty=Path.Combine(Program.Work,"missing build");Directory.CreateDirectory(empty);File.Copy(Path.Combine(Program.Root,"START_SERVER.bat"),Path.Combine(empty,"START_SERVER.bat"));
        File.Copy(Path.Combine(Program.Root,"STOP_SERVER.bat"),Path.Combine(empty,"STOP_SERVER.bat"));
        Check.Equal(1,await Exit(Path.Combine(empty,"START_SERVER.bat"),"",Program.Work));
        Check.Equal(1,await Exit(Path.Combine(empty,"STOP_SERVER.bat"),"",Program.Work));
        string invalid=Path.Combine(Program.Work,"invalid argument build");CopyHost(invalid);
        string invalidBat=Path.Combine(invalid,"START_SERVER.bat");File.Copy(Path.Combine(Program.Root,"START_SERVER.bat"),invalidBat);
        var rejected=await ExitWithOutput(invalidBat,"--invalid-argument",Program.Work);Check.Equal(1,rejected.Exit);
        using(var error=JsonDocument.Parse(rejected.Error))
        {
            Check.Equal("StartupOrShutdownFailed",error.RootElement.GetProperty("Outcome").GetString());
            Check.True(error.RootElement.GetProperty("Error").GetString()!.Contains("Supported arguments:",StringComparison.Ordinal),"The actual Host must reject the argument, not fail to find its DLL");
        }
        Check.True(await Exit(Path.Combine(Program.Root,"BUILD.bat"),"--not-a-valid-build-option",Program.Work)!=0);
        if(beforeIdentity!=null)Check.Bytes(beforeIdentity,File.ReadAllBytes(identity));
        if(beforeReceipt!=null)Check.Bytes(beforeReceipt,File.ReadAllBytes(receipt));
        // Invalid test args exit before running tests: verifies TEST.bat without recursive test execution.
        Check.Equal(2,await Exit(Path.Combine(Program.Root,"TEST.bat"),"--invalid-argument",Program.Work));
    }
    private static async Task UnsafeCounterConfiguration()
    {
        const string fixedPort="Test counter requires independent OS-assigned loopback ports (ChannelPort=0, GamePort=0)";
        const string reused="Counter test modules require a separate MySQL database identity and schema.";
        const string legacy="SQLite storage settings require the legacy backup converter before MySQL startup.";
        using var portLease=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        portLease.Bind(new IPEndPoint(IPAddress.Loopback,0));
        int port=((IPEndPoint)portLease.LocalEndPoint!).Port;
        string schema="s9a1_test_"+Guid.NewGuid().ToString("N"),separateSchema="s9a1_test_"+Guid.NewGuid().ToString("N");
        Guid uuid=Guid.NewGuid(),databaseId=Guid.NewGuid(),separateId=Guid.NewGuid();
        const string mainReference="S9A1_BAT_CONFIG_MAIN",testReference="S9A1_BAT_CONFIG_TEST";
        JsonObject Settings(string name,Guid id,string reference)=>new()
        {
            ["Database"]=name,["DatabaseId"]=id.ToString("D"),["ServerUuid"]=uuid.ToString("D"),["ConnectionStringEnvironmentVariable"]=reference
        };
        // The identity checks run before connecting. The bound port and inert user are independent of any configured database.
        string InertConnection(string name)=>$"Server=127.0.0.1;Port={port};Database={name};User ID=inert_bat_fixture;SSL Mode=Required";
        string canary=Path.Combine(Program.Work,"forbidden.db");
        byte[] canaryBytes=Guid.NewGuid().ToByteArray();File.WriteAllBytes(canary,canaryBytes);
        foreach(var scenario in new[]
        {
            (Name:"fixed channel port",Channel:port,Game:0,Schema:separateSchema,Id:separateId,Legacy:false,Expected:fixedPort),
            (Name:"fixed game port",Channel:0,Game:port,Schema:separateSchema,Id:separateId,Legacy:false,Expected:fixedPort),
            (Name:"reused logical identity",Channel:0,Game:0,Schema:separateSchema,Id:databaseId,Legacy:false,Expected:reused),
            (Name:"reused physical schema",Channel:0,Game:0,Schema:schema,Id:separateId,Legacy:false,Expected:reused),
            (Name:"legacy external path",Channel:0,Game:0,Schema:separateSchema,Id:separateId,Legacy:true,Expected:legacy)
        })
        {
            string root=Path.Combine(Program.Work,"unsafe counter "+scenario.Name);Directory.CreateDirectory(Path.Combine(root,"config"));
            var storage=new JsonObject
            {
                ["Provider"]="MySql",["MySql"]=Settings(schema,databaseId,mainReference),
                ["TestMySql"]=Settings(scenario.Schema,scenario.Id,testReference)
            };
            if(scenario.Legacy)storage["TestDatabase"]="../forbidden.db";
            var config=new JsonObject
            {
                ["Server"]=new JsonObject{["Address"]="127.0.0.1",["ChannelPort"]=scenario.Channel,["GamePort"]=scenario.Game},
                ["Gameplay"]=new JsonObject{["LocalAccountEnabled"]=false},
                ["TestModules"]=new JsonObject{["CounterEnabled"]=true,["SharedBoundaryEnabled"]=false},
                ["Storage"]=storage,
                ["Diagnostics"]=new JsonObject{["Frames"]="runtime/logs/frames.jsonl"},
                ["Lifecycle"]=new JsonObject{["StopFile"]="runtime/stop.request"}
            };
            File.WriteAllText(Path.Combine(root,"config/server.json"),config.ToJsonString());
            CopyHost(root);string bat=Path.Combine(root,"START_SERVER.bat");File.Copy(Path.Combine(Program.Root,"START_SERVER.bat"),bat);
            var rejected=await ExitWithOutput(bat,"",Program.Work,new Dictionary<string,string>
                {[mainReference]=InertConnection(schema),[testReference]=InertConnection(scenario.Schema)});
            Check.Equal(1,rejected.Exit);
            using(var error=JsonDocument.Parse(rejected.Error))
            {
                Check.Equal("StartupOrShutdownFailed",error.RootElement.GetProperty("Outcome").GetString());
                Check.True(error.RootElement.GetProperty("Error").GetString()!.StartsWith("System.InvalidOperationException: "+scenario.Expected,StringComparison.Ordinal),
                    "The actual Host must reject "+scenario.Name+" at its configured guard: "+rejected.Error);
            }
            Check.Equal("",rejected.Output);
            Check.True(!File.Exists(ClientLaunchPreparation.ReadyPath(root)) && !File.Exists(Path.Combine(root,"runtime/logs/frames.jsonl")));
            Check.True(!Directory.Exists(Path.Combine(root,"runtime/data")) && !Directory.Exists(Path.Combine(root,"runtime/test-modules")));
            if(scenario.Expected==fixedPort)Check.True(!Directory.Exists(Path.Combine(root,"runtime")),"Fixed-port test modules must fail before runtime initialization");
        }
        Check.Bytes(canaryBytes,File.ReadAllBytes(canary));
    }
}
