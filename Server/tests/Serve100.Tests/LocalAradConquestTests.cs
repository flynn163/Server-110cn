using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalAradConquestTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Arad conquest native layout, real prizes, calendar and online credit",Rules);
        yield return ("Arad conquest TCP dispatch cancellation and atomic MySQL reward replay",Persistence);
    }
    private static readonly DateTimeOffset Start=new(2026,11,19,9,0,0,TimeSpan.FromHours(8));
    private static readonly ImmutableArray<LocalAradMember> Team=[new(1,0,1),new(1,0,2),new(1,0,3),new(1,0,4),default,default,default,default];
    private static byte[] Body(int dungeon,bool members)
    {
        var body=new PacketWriter().I32(1).I32(dungeon);
        if(members)foreach(var m in Team)body.U32(m.Mercenary).U32(m.Server).U32(m.Character);
        return body.Bytes();
    }
    private static int I32(byte[] body,int offset)=>BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(offset));
    private static Task Rules()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=LocalAradConquestResources.Load(pvf);
        Check.Equal(14,catalog.Zones.Values.Sum(z=>z.Stages.Length));
        Check.Equal(22464,catalog.Zones[1].Stages[0].Power);
        Check.Equal(4,catalog.Limits.Count);Check.Equal(8,catalog.Limits[30008]);Check.Equal(1,catalog.Limits[30007]);
        var items=new LocalPvfItemTemplates(pvf);LocalAradConquestResources.PrepareRewards(pvf,items,catalog);
        Check.Equal(18,items.PreparedTemplateIds.Count());Check.True(items.Get(10318826)!.FatigueTimeMonthlyDeletion);
        var claimed=LocalAradConquestPackets.Read(1833,Body(30001,true));
        Check.Equal(104,Body(30001,true).Length);Check.Equal(1u,claimed.Members[0].Mercenary);Check.Equal(1u,claimed.Members[0].Server);
        Check.Equal(30001,LocalAradConquestPackets.Read(1834,[..Body(30001,false),..new byte[8]]).Dungeon);
        Check.Throws<ProtocolException>(()=>LocalAradConquestPackets.Read(1834,[..Body(30001,false),1,..new byte[7]]));
        Check.Throws<ProtocolException>(()=>LocalAradConquestPackets.Read(1835,new byte[16]));
        var roster=new LocalAradRoster([],Team.Where(m=>m!=default).Select(m=>new LocalAradUnit(m,"",3,0,1,50,0,8000,0,0)).ToImmutableArray());
        var ready=LocalAradConquestRules.Refresh(new(TutorialCompleted:true),catalog,Start,17);
        Check.Equal(14,ready.Conquest!.Attributes.Count);Check.Equal(5,ready.Conquest.Attributes[30014].Distinct().Count());
        LocalAradAccountState Begin(LocalAradAccountState s,int dungeon)=>LocalAradConquestRules.Start(s,roster,catalog,1,dungeon,Team,Start,Guid.NewGuid(),0);
        Check.Throws<LocalAradConquestRejection>(()=>Begin(ready with {TutorialCompleted=false},30001));
        Check.Throws<LocalAradConquestRejection>(()=>Begin(ready,30003));
        var dispatched=Begin(ready,30001);var run=dispatched.Conquest!.Runs[30001];
        Check.Equal(Start.AddHours(12),run.ReadyAt);Check.True(LocalAradConquestRules.Busy(dispatched,Team[0]));
        Check.Throws<LocalAradConquestRejection>(()=>Begin(dispatched,30002));
        var online=LocalAradConquestRules.Refresh(dispatched,catalog,Start.AddHours(2),19,Start);
        long second=System.Diagnostics.Stopwatch.Frequency;
        var presence=new LocalAradPresenceClock(Start,0).Checkpoint(Start.AddSeconds(60),Start.AddSeconds(61),61*second);
        Check.Equal(Start.AddSeconds(60),presence.From(Start.AddSeconds(65),65*second));
        Check.Equal(Start.AddHours(2).AddSeconds(60),presence.From(Start.AddHours(2).AddSeconds(65),65*second));
        Check.Equal(Start.AddHours(10),online.Conquest!.Runs[30001].ReadyAt);
        Check.True(ReferenceEquals(online,LocalAradConquestRules.Refresh(online,catalog,Start.AddHours(2),19,Start)));
        var offline=LocalAradConquestRules.Refresh(online,catalog,Start.AddHours(7),19);
        Check.Equal(Start.AddHours(10),offline.Conquest!.Runs[30001].ReadyAt);
        var complete=LocalAradConquestRules.Refresh(offline,catalog,Start.AddHours(9),19,Start.AddHours(7));
        run=complete.Conquest!.Runs[30001];Check.Equal(Start.AddHours(8.5),run.ReadyAt);Check.Equal(12600d,run.OnlineSeconds);
        Check.Equal(2,run.Status);Check.Equal(1,run.Rewards[10319246]);Check.Equal(3,run.Rewards[10316361]);
        Check.False(LocalAradConquestRules.Busy(complete,Team[0]));
        ushort restingCode=0;
        try {LocalAradConquestRules.Start(complete,roster,catalog,1,30002,Team,Start.AddHours(8.5),Guid.NewGuid(),0);}
        catch(LocalAradConquestRejection ex) {restingCode=ex.Code;}
        Check.Equal((ushort)296,restingCode);
        var redispatched=LocalAradConquestRules.Start(complete,roster,catalog,1,30002,Team,Start.AddHours(12),Guid.NewGuid(),0);
        Check.Equal(1,redispatched.Conquest!.Runs[30002].Status);Check.True(LocalAradConquestRules.Busy(redispatched,Team[0]));
        var frames=LocalAradConquestModule.Frames(complete,catalog,Start.AddHours(9));
        Check.Equal((ushort)1969,frames[0].Opcode);Check.Equal(8020,frames[0].Body.Length);Check.Equal(2048,frames[1].Body.Length);
        Check.Equal(1,I32(frames[0].Body,0));Check.Equal(30001,I32(frames[0].Body,20));Check.Equal(2,I32(frames[0].Body,80));
        var taken=LocalAradConquestRules.Finish(complete,catalog,1,30001,true,Start.AddHours(9),out var payout);
        Check.True(payout!=null);Check.Equal(1,taken.Conquest!.Claims[30001]);
        Check.True(ReferenceEquals(taken,LocalAradConquestRules.Finish(taken,catalog,1,30001,true,Start.AddHours(9),out payout)));Check.True(payout==null);
        var next=LocalAradConquestRules.Refresh(taken,catalog,Start.AddDays(7),33);
        Check.Equal(0,next.Conquest!.Runs.Count);Check.Equal(0,next.Conquest.Claims.Count);Check.Equal(0,next.Conquest.Zone);
        return Task.CompletedTask;
    }

    private sealed class Clock:TimeProvider
    {
        public DateTimeOffset Now {get;set;}=Start;
        public override DateTimeOffset GetUtcNow()=>Now;
    }
    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {
        public string Status=>"Ready";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];
    }
    private sealed class Bootstrap(QuestCinematicTests.Fixture fixture,ICommandExecutor next):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"ConquestTest"}?ValueTask.FromResult(new CommandEffect("ConquestTest",new Seed(fixture.Account,fixture.Assets)))
                :next.ExecuteAsync(command,context,token);
    }
    private static async Task Persistence()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=LocalAradConquestResources.Load(pvf);var items=new LocalPvfItemTemplates(pvf);
        LocalAradConquestResources.PrepareRewards(pvf,items,catalog);
        var economy=LocalAradEconomyResources.Read(pvf);
        var provider=new LocalAradRosterProvider(pvf,LocalAdventureDirectory.Empty,LocalAradRuntimeResources.Read(pvf),economy);
        await using var fixture=await QuestCinematicTests.Fixture.CreateMySql();
        var store=(MySqlStateStore)fixture.AssetsStore;
        var mercs=Team.Where(m=>m!=default).ToImmutableDictionary(m=>m.Mercenary,m=>
            new LocalAradMercenary(m.Mercenary,3,0,checked((byte)m.Mercenary),50,economy.ExperienceTables[3][^1],0));
        var seeded=new LocalAdventureState {Arad=new(TutorialCompleted:true){Mercenaries=mercs}};
        await using(var db=await fixture.OpenMySqlAsync())
        {
            using var cmd=db.CreateCommand();
            cmd.CommandText="INSERT INTO local_account_adventure(account,name_key,state_json) VALUES(@account,NULL,@data)";
            cmd.Parameters.AddWithValue("@account",fixture.Account.Account);cmd.Parameters.AddWithValue("@data",JsonSerializer.SerializeToUtf8Bytes(seeded));
            await cmd.ExecuteNonQueryAsync();
        }
        var service=new LocalAradConquestService(catalog,items,provider,store,store);
        var clock=new Clock();var executor=new LocalAradConquestExecutor(service,new LocalMailboxPresentationExecutor(new FoundationExecutor()),clock);
        await using var owner=new GameSession(8,new Bootstrap(fixture,executor));
        await fixture.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("ConquestTest"));
        var request=new LocalAradConquestCommand(1833,1,30001,Team,1,true,null);
        using((await service.PrepareAsync(fixture.Account,request,null,Start,null,default)).Prepared){}
        await fixture.Reconnect(owner.Id);
        Check.True(fixture.Account.Adventure.Arad.Conquest==null);
        await owner.SubmitAsync(new ObserveFrameCommand("ConquestTest"));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalAradConquestModule.Routes(catalog)),
            new MemorySink(),NullLogger.Instance,()=>owner);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));await server.StartAsync(deadline.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var close=deadline.Token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        async Task Frames(ushort op,ushort seq,int status,bool mail=false)
        {
            await LocalEntryTests.ReadExpected(socket,0,1880,seq);await LocalEntryTests.ReadExpected(socket,0,1882,seq);
            var state=await LocalEntryTests.ReadExpected(socket,0,1969,seq);Check.Equal(status,I32(state.Body,80));
            await LocalEntryTests.ReadExpected(socket,0,1970,seq);
            if(mail)await LocalEntryTests.ReadExpected(socket,0,97,seq);
            var ack=await LocalEntryTests.Read(socket);
            if(mail)while(ack.Class==0&&ack.Opcode is 99 or 13)ack=await LocalEntryTests.Read(socket);
            Check.Equal((byte)1,ack.Class);Check.Equal(op,ack.Opcode);Check.Equal(seq,ack.Sequence);Check.Bytes([1],ack.Body);
        }
        await LocalEntryTests.Send(socket,1833,Body(30001,true),10);await Frames(1833,10,1);
        await LocalEntryTests.Send(socket,1833,Body(30001,true),10);await Frames(1833,10,1);
        await LocalEntryTests.Send(socket,1835,Body(30001,false),11);Check.Bytes([0,19,0],(await LocalEntryTests.ReadExpected(socket,1,1835,11)).Body);
        await LocalEntryTests.Send(socket,1834,[..Body(30001,false),..new byte[8]],12);await Frames(1834,12,0);
        await LocalEntryTests.Send(socket,1833,Body(30001,true),13);Check.Bytes([0,40,1],(await LocalEntryTests.ReadExpected(socket,1,1833,13)).Body);
        clock.Now=Start.AddHours(1);
        await LocalEntryTests.Send(socket,1833,Body(30001,true),14);await Frames(1833,14,1);
        clock.Now=Start.AddHours(14);
        var a=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        var take=new LocalAradConquestCommand(1835,1,30001,[],15,true,null);
        using((await service.PrepareAsync(a,take,null,clock.Now,null,default)).Prepared){}
        await LocalEntryTests.Send(socket,1835,Body(30001,false),15);await Frames(1835,15,0,true);
        await LocalEntryTests.Send(socket,1835,Body(30001,false),15);await Frames(1835,15,0,true);
        await LocalEntryTests.Send(socket,1835,Body(30001,false),16);await Frames(1835,16,0,true);
        var paid=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        var run=paid.Adventure.Arad.Conquest!.Runs[30001];Check.True(run.Claimed);Check.Equal(1,paid.Adventure.Arad.Conquest.Claims[30001]);
        var delivered=paid.Selected!.Gameplay.Mailbox.Mails.Single();Check.Equal("冒险团",delivered.Sender);
        Check.True(delivered.Attachments.All(row=>row.Asset.InstanceId!=Guid.Empty));
        Check.True(delivered.Attachments.Select(row=>(checked((int)row.Asset.Template.TemplateId),checked((int)row.Asset.Count)))
            .SequenceEqual(run.Rewards.Select(row=>(row.Key,row.Value))));
        socket.Dispose();await server.DisposeAsync();
        await fixture.Reconnect(Guid.NewGuid());
        Check.True(fixture.Account.Adventure.Arad.Same(paid.Adventure.Arad));
        Check.Equal(delivered.MailId,fixture.Account.Selected!.Gameplay.Mailbox.Mails.Single().MailId);
        await CloseCheckpoint(fixture,store,service);
    }

    private static async Task CloseCheckpoint(QuestCinematicTests.Fixture fixture,MySqlStateStore store,LocalAradConquestService service)
    {
        var account=fixture.Account;
        using(var reset=await store.PrepareAradAsync(account,fixture.Assets,new(account.Adventure with
            {Arad=account.Adventure.Arad with {Conquest=null}},account.Selected!,fixture.Assets,(_,_)=>{}),default))reset.Commit();
        var executor=new LocalAradConquestExecutor(service,new FoundationExecutor());
        await using var owner=new GameSession(8,new Bootstrap(fixture,executor));
        await fixture.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("ConquestTest"));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalAradConquestModule.Routes(service.Catalog)),
            new MemorySink(),NullLogger.Instance,()=>owner,aradConquest:service);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));await server.StartAsync(deadline.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        using var cancellation=deadline.Token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        await LocalEntryTests.Send(socket,1833,Body(30001,true),30);
        foreach(ushort op in new ushort[]{1880,1882,1969,1970})await LocalEntryTests.ReadExpected(socket,0,op,30);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1833,30)).Body);
        await Task.Delay(150,deadline.Token);
        socket.Dispose();await server.DisposeAsync();
        await fixture.Reconnect(Guid.NewGuid());
        var run=fixture.Account.Adventure.Arad.Conquest!.Runs[30001];
        Check.Equal(1,run.Status);Check.True(run.OnlineSeconds is >0 and <20);
        Check.True(run.OnlineThrough>run.Started&&run.ReadyAt<run.Started.AddHours(12));
        var through=run.OnlineThrough;
        var original=fixture.Account;
        // A retry receives the same durable upper bound, including after a new owner acquired the account.
        await service.CloseAsync(original,run.Started,through);
        await fixture.Reconnect(Guid.NewGuid());
        var retried=fixture.Account.Adventure.Arad.Conquest!.Runs[30001];
        Check.Equal(run.ReadyAt,retried.ReadyAt);Check.Equal(run.OnlineSeconds,retried.OnlineSeconds);
    }
}
