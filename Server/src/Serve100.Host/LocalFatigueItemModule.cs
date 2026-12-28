using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalFatigueItemModule
{
    internal static async ValueTask<LocalEntryOutcome> HeartbeatAsync(RouteContext context,ushort? character,CancellationToken token)
    {
        var effect=await context.Session.SubmitAsync(new LocalHeartbeatCommand{FatigueCharacter=character},token);
        return effect.Outcome is LocalEntryOutcome {Status:LocalEntryStatus.Heartbeat} heartbeat
            ?heartbeat:throw new ProtocolException("Fatigue heartbeat could not confirm the current account");
    }

    internal static async ValueTask ProjectRefreshAsync(LocalEntryOutcome heartbeat,RouteContext context,ushort sequence,CancellationToken token)
    {
        if(heartbeat.RefreshedFatigueAssets is null)return;
        var character=heartbeat.State.Selected!;
        byte[] body=context.Client110Bridge
            ?Client110EntryPackets.Fatigue(LocalEntryModule.View(character))
            :LocalEntryPackets.Fatigue(LocalEntryModule.View(character));
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,36,sequence,body),token);
    }

    internal static async ValueTask<bool> TryAutoRefreshOnlineDailyFatigueAsync(RouteContext context,DateTimeOffset now,
        CancellationToken token, long? observedDay = null)
    {
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (!await RefreshOnlineFatigueAsync(context, now, token)) return false;
        // Another command may already have restored fatigue before the connection observed the new day.
        if (context.Client110Bridge && account?.Selected is { } character
            && (observedDay ?? character.Gameplay.Progression.FatigueDay) < LocalProgressionRules.DayKey(now))
            await Client110ItemUsage.SendAsync(context, 0, account, now, reset: true, token);
        return true;
    }

    private static async ValueTask<bool> RefreshOnlineFatigueAsync(RouteContext context,DateTimeOffset now,CancellationToken token)
    {
        var snapshot=context.Session.Snapshot;
        if(!snapshot.Active||snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle})return false;
        var account=snapshot.Get<LocalAccountSnapshot>();
        if(account?.Selected is not {Gameplay.Initialized:true} character||!LocalEntryRules.Owns(account,context.Session.Id))
            return false;
        if(snapshot.Get<LocalChannelState>() is not {Ready:true})return false;
        long today=LocalProgressionRules.DayKey(now);
        ushort expectedLimit=LocalPremiumRules.EffectiveFatigueLimit(account.Premium,now);
        bool dayChanged=character.Gameplay.Progression.FatigueDay>0&&character.Gameplay.Progression.FatigueDay<today;
        bool limitChanged=character.Gameplay.Progression.FatigueLimit!=expectedLimit;
        if(!dayChanged&&!limitChanged)
            return true;
        bool blackDiamondExpired=character.Gameplay.Progression.FatigueLimit>LocalPremiumRules.BaseFatigueLimit
            &&expectedLimit==LocalPremiumRules.BaseFatigueLimit;
        try
        {
            var refreshed=await HeartbeatAsync(context,character.Id,token);
            await ProjectRefreshAsync(refreshed,context,0,token);
            if(blackDiamondExpired&&context.Client110Bridge)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                    66,0,LocalPremiumPackets.Status(LocalPremiumRules.BlackDiamond,0)),token);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                    Client110MallGiftPackets.VipServiceNoticeOpcode,0,Client110MallGiftPackets.VipServiceNoticeN487(0)),token);
                var run=context.Session.Snapshot.Get<LocalDungeonState>();
                bool inDungeon=run is not null&&run.Owner==refreshed.State.OwnerGuid&&run.Epoch==refreshed.State.Epoch
                    &&run.CharacterId==character.Id&&run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready;
                if(!inDungeon&&refreshed.State.Selected is {} latest)
                    await LocalTownAppearance.SendAsync(context,0,LocalEntryModule.View(latest),replay:false,token);
            }
            var updated=refreshed.State.Selected?.Gameplay.Progression;
            return refreshed.RefreshedFatigueAssets is not null
                || (updated is not null && updated.FatigueDay>=today && updated.FatigueLimit==expectedLimit);
        }
        catch(ProtocolException) { return false; }
        catch(InvalidOperationException) { return false; }
    }

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:507}
                ?new(route.Key,LocalItemActionModule.Register(route.Value,LocalItemActionOwner.FatigueItem,new Handler())):route;
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            // Action58 uses the same nineteen-byte source/action envelope.
            // Native039EA3D0 has no action58-specific success tail.
            var use=LocalItemActionModule.Request(context);
            if(use.List!=0)throw new ProtocolException("Fatigue item inventory selector is not an ordinary bag");
            var result=await context.Session.SubmitAsync(new LocalFatigueItemCommand(packet.Sequence,use.Slot,use.List,
                use.Reserved,use.Action,use.Argument0,use.Argument1),token);
            var outcome=result.Outcome as LocalFatigueItemOutcome??throw new ProtocolException("Fatigue item owner omitted its result");
            if(outcome.Result==LocalFatigueItemStatus.LeaseLost)throw new ProtocolException("Fatigue item account owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>
                {(1,507,outcome.Result==LocalFatigueItemStatus.Used?LocalQuestTicketPackets.Accepted(use):LocalQuestTicketPackets.Rejected(use))};
            if(outcome.Result is LocalFatigueItemStatus.Used or LocalFatigueItemStatus.Replay)
            {
                if(outcome.Account.Selected is not {} character||outcome.Assets is not {} assets)
                    throw new ProtocolException("Fatigue item omitted its committed character or inventory");
                LocalAssetsRules.Validate(assets,outcome.Account);
                bodies.Add((0,36,context.Client110Bridge
                    ?Client110EntryPackets.Fatigue(LocalEntryModule.View(character))
                    :LocalEntryPackets.Fatigue(LocalEntryModule.View(character))));
                bodies.Add((0,14,LocalAssetsModule.ConsumableSlotPacket(assets,use.Slot)));
            }
            // A successful ACK consumes the old native source; send authoritative
            // fatigue and replacement inventory afterwards. Replay never repeats
            // that success callback. Freeze every frame before the first send.
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,
                packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            var reported=outcome.Account.Selected;
            if(outcome.RefreshDayOnRejection)
            {
                var refreshed=await HeartbeatAsync(context,reported!.Id,token);
                await ProjectRefreshAsync(refreshed,context,packet.Sequence,token);
                reported=refreshed.State.Selected;
            }
            await context.RecordResultAsync("LocalFatigueItem"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {use.Slot,outcome.Reason,Fatigue=reported?.Gameplay.Progression.Fatigue,
                    Revision=reported?.Revision,ClientUI="NOT_OBSERVED",
                    Diagnostic=outcome.Diagnostic is {} diagnostic?new
                        {diagnostic.ItemKeyId,diagnostic.Action,diagnostic.DefinitionPresent,Code=diagnostic.Code.ToString()}:null}));
            return new("LocalFatigueItem"+outcome.Result,outcome.Reason);
        }
    }
}
