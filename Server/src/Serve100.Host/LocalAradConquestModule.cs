using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal readonly record struct LocalAradPresenceClock(DateTimeOffset Since,long Timestamp,TimeSpan Accrued=default)
{
    private TimeSpan Elapsed(long stamp)=>Accrued+Stopwatch.GetElapsedTime(Timestamp,stamp);
    public DateTimeOffset From(DateTimeOffset now,long stamp)
    {
        var earliest=now-Elapsed(stamp);
        return earliest>Since?earliest:Since;
    }
    public LocalAradPresenceClock Checkpoint(DateTimeOffset through,DateTimeOffset now,long stamp)
    {
        // Preserve the observed time spent finishing the transaction. A wall-clock jump
        // cannot add hours to a session that was connected for only a few seconds.
        var age=TimeSpan.FromTicks(Math.Clamp((now-through).Ticks,0,Elapsed(stamp).Ticks));
        return new(through,stamp,age);
    }
}

internal static class LocalAradConquestModule
{
    private sealed record Initialized(long Epoch,ushort Character);
    private static readonly ConditionalWeakTable<GameSession,Initialized> InitializedSessions=new();
    internal static void MarkInitialized(RouteContext context)
    {
        if(context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:{} character} account)
            InitializedSessions.AddOrUpdate(context.Session,new(account.Epoch,character.Id));
    }
    internal static bool IsInitialized(RouteContext context,LocalAccountSnapshot account)
        =>account.Selected is {} character
            &&InitializedSessions.TryGetValue(context.Session,out var initialized)
            &&initialized.Epoch==account.Epoch
            &&initialized.Character==character.Id;

    internal static (ushort Opcode,byte[] Body)[] Frames(LocalAradAccountState state,LocalAradConquestCatalog catalog,DateTimeOffset now,bool client110=false)
    {
        var conquest=state.Conquest;
        var zones=catalog.Zones.Values.Select(z=>new LocalAradConquestZoneView(z.Id,z.Stages.Select(stage=>
        {
            var run=conquest?.Runs.GetValueOrDefault(stage.Dungeon);
            var attributes=run is {Status:>0}?run.Attributes:conquest?.Attributes.GetValueOrDefault(stage.Dungeon)??[];
            return new LocalAradConquestStageView(stage.Dungeon,stage.Scene,conquest?.Clears.GetValueOrDefault(stage.Dungeon)??0,
                run?.Status??0,run?.Score??0,run==null?0:checked((int)run.Started.ToUnixTimeSeconds()),
                run==null?0:checked((int)run.ReadyAt.ToUnixTimeSeconds()),attributes,
                run?.Members.Select(m=>new LocalAradConquestMemberView(m.Server,m.Character,m.Mercenary)).ToArray()??[],
                run?.Rewards.ToArray()??[]);
        }).ToArray())).ToArray();
        return [(1969,LocalAradConquestPackets.State(new(conquest?.Zone??0,checked((int)now.ToUnixTimeSeconds()),zones),client110)),
            (1970,LocalAradConquestPackets.Counts(catalog.Limits.Keys.Select(id=>(id,conquest?.Claims.GetValueOrDefault(id)??0)).ToArray()))];
    }

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(LocalAradConquestCatalog catalog)
    {
        var handler=new Handler(catalog);
        foreach(ushort opcode in new ushort[]{1833,1834,1835})yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),handler);
    }
    private sealed class Handler(LocalAradConquestCatalog catalog):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ValueTask Ack(byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,body),token);
            LocalAradConquestRequest request;
            try{request=LocalAradConquestPackets.Read(packet.Opcode,packet.Body);}
            catch(ProtocolException){await Ack(LocalAdventurePackets.Rejected(3));return new("LocalAradConquest","Rejected");}
            var command=new LocalAradConquestCommand(packet.Opcode,request.Zone,request.Dungeon,
                request.Members.Select(m=>new LocalAradMember(m.Server,m.Character,m.Mercenary)).ToImmutableArray(),
                context.NativeRequestPosition??packet.Sequence,context.NativeRequestIsNew??true,context.AradOnlineSince);
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=(LocalAradConquestOutcome)result.Outcome!;
            if(outcome.Error is {} error)await Ack(LocalAdventurePackets.Rejected(error));
            else
            {
                await LocalAradRuntimeModule.SendRosterAsync(context,outcome.Roster!,1,packet.Sequence,token);
                await SendStateAsync(context,outcome,catalog,packet.Sequence,token);
                if(packet.Opcode==1835)
                {
                    await LocalCommerceModule.ProjectMailboxAsync(context,packet.Sequence,outcome.Account,token);
                    if(outcome.Assets is {} assets)
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,
                            LocalFateModule.CollectionPacket(assets,outcome.Account.Adventure.Arad,context.Client110Bridge)),token);
                }
                await Ack([1]);
            }
            return new("LocalAradConquest",outcome.Status);
        }
    }
    private static async ValueTask SendStateAsync(RouteContext context,LocalAradConquestOutcome outcome,LocalAradConquestCatalog catalog,
        ushort sequence,CancellationToken token)
    {
        foreach(var (opcode,body) in Frames(outcome.Account.Adventure.Arad,catalog,outcome.At,context.Client110Bridge))
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
    }

    public static async ValueTask<bool> CheckpointAsync(RouteContext context,LocalAradConquestCatalog catalog,DateTimeOffset through,
        bool notify,CancellationToken token)
    {
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if(!LocalAradConquestService.Active(account)||context.AradOnlineSince is not {} from||through<=from)return true;
        var result=await context.Session.SubmitAsync(new LocalAradConquestTick(from,through),token);
        if(result.Outcome is not LocalAradConquestOutcome outcome||outcome.Error.HasValue)
            return false;
        if(notify&&outcome.Changed&&InitializedSessions.TryGetValue(context.Session,out var initialized)
            &&outcome.Account.Epoch==initialized.Epoch&&outcome.Account.Selected?.Id==initialized.Character)
            await SendStateAsync(context,outcome,catalog,0,token);
        return true;
    }
}
