using Serve100.Game;
using Serve100.Protocol;
using System.Runtime.CompilerServices;
using System.Diagnostics;

namespace Serve100.Host;

// The ordinary party owner commits every participant first. These handlers
// reuse the existing projection methods and bounded transport queues only.
public sealed class LocalGuildDungeonModule(LocalPartyDungeonCoordinator coordinator,ILocalGuildDungeonStore store,
    ILocalGuildDungeonCatalog catalog,ILocalQuestCatalog quests)
{
    private readonly LocalPartyDungeonCoordinator _coordinator=coordinator;
    private readonly ILocalQuestCatalog _quests=quests;
    // One weak, connection-owned projection fence; it owns no guild progress.
    private sealed class Fence {public readonly object Gate=new();public long Epoch;public ushort Character;public uint Guild;public long Revision=-1;}
    private static readonly ConditionalWeakTable<GameSession,Fence> Fences=new();
    public async ValueTask TickAsync(RouteContext context,bool luckDue,CancellationToken token)
    {
        var cohort=_coordinator.ForSession(context.Session.Id);if(cohort is null||cohort.Run.GuildParty is null&&!LocalOperationHopeAdmission.IsSharedCombatRun(cohort.Run))return;
        var gate=LocalSessionProjectionGate.ForParty(cohort.Roster.Generation);await gate.WaitAsync(token);
        try
        {
            var snapshot=context.Session.Snapshot;var run=snapshot.Get<LocalDungeonState>();
            var identity=LocalPartyIdentity.CaptureSelection(context.Session,context.ChannelId);
            if(identity is null||run is null||run.GuildParty?.Matches(run)!=true&&!LocalOperationHopeAdmission.IsSharedCombatRun(run))return;
            var commands=new List<SessionCommand>();
            long now=Stopwatch.GetTimestamp();
            if(run.Death is not null&&!run.DungeonCleared&&cohort.Roster.Members.All(m=>
                m.Identity.Session.Snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Ready,Death:not null} memberRun
                &&memberRun.RunId==run.RunId&&LocalRevivalRules.Due(memberRun,now,Stopwatch.Frequency)))
                commands.Add(new LocalDeathExpiryCommand(run.RunId,run.DeathCycle));
            else
            {
                if(luckDue)commands.Add(new LocalDungeonLuckTickCommand(identity.Character,snapshot.Get<LocalDungeonLuckClock>()?.Timestamp??0));
                var card=snapshot.Get<LocalDungeonSettlementState>();
                if(LocalDungeonSettlementRules.CardTimeoutDue(card,run,TimeProvider.System))commands.Add(new LocalDungeonCardTimeoutCommand(card!.RunId,card.FreeCardOpenedAt!.Value){Client110Bridge=context.Client110Bridge});
            }
            foreach(var command in commands)
            {
                var returnAssetsBefore=context.Client110Bridge&&command is LocalDeathExpiryCommand
                    ?cohort.Roster.Members.ToDictionary(m=>m.Identity.Session.Id,
                        m=>m.Identity.Session.Snapshot.Get<LocalAssetsSnapshot>())
                    :null;
                var result=await _coordinator.ExecuteAsync(identity,command,token);if(!result.Accepted)continue;
                var timeoutCardSnapshot=context.Client110Bridge&&result.Roster is {Members.Length:>=2} timeoutRoster
                    &&result.Members.Any(m=>m.Outcome is LocalDungeonSettlementOutcome {Result:LocalDungeonSettlementStatus.FreeCard})
                    ?BuildPartyCardSnapshotSeats110(timeoutRoster,run.RunId):null;
                foreach(var member in result.Members)
                {
                    var recipient=member.Identity.Session==context.Session?context:(context.OnlinePeers?.Invoke()??[]).FirstOrDefault(p=>p.Session==member.Identity.Session);
                    if(recipient is null)continue;
                    var frames=new List<byte[]>();var capture=recipient with{SendAsync=(bytes,_)=>{frames.Add(bytes);return ValueTask.CompletedTask;},RecordResultAsync=(_,_)=>ValueTask.CompletedTask};
                    if(member.Outcome is LocalRevivalOutcome revived)
                    {
                        if(recipient.Client110Bridge)
                            await Client110DungeonModule.ProjectRevivalAsync(revived,capture,0,42,token,
                                returnAssetsBefore?.GetValueOrDefault(member.Identity.Session.Id));
                        else
                            await LocalRevivalModule.SendAsync(revived,capture,0,42,token);
                    }
                    else if(member.Outcome is LocalDungeonSettlementOutcome {Result:LocalDungeonSettlementStatus.FreeCard} cardOutcome)
                    {
                        if(recipient.Client110Bridge)
                        {
                            if(result.Roster is {} cardRoster)cardOutcome=ResolvePartyRechallenge110(cardOutcome,cardRoster);
                            await Client110DungeonModule.ProjectFreeCardAsync(cardOutcome,capture,0,token,timeoutCardSnapshot);
                            await Client110DungeonModule.SendRechallengeIfPresentAsync(cardOutcome,capture,0,token);
                        }
                        else
                            await LocalDungeonSettlementModule.ProjectFreeCardAsync(cardOutcome,capture,0,token);
                    }
                    if(frames.Count==0)continue;
                    bool Current()=>member.Identity.IsCurrent(false)&&(member.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned}
                        ?member.Identity.Session.Snapshot.Get<LocalDungeonState>()?.Phase==LocalDungeonPhase.Idle
                        :member.Identity.Session.Snapshot.Get<LocalDungeonState>()?.RunId==run.RunId);
                    if(recipient.TrySendBatch is not null)recipient.TrySendBatchChunked(frames,Current);
                    else if(Current())foreach(byte[] frame in frames)await recipient.SendAsync(frame,token);
                }
                if(timeoutCardSnapshot is {Count:>0}&&result.Roster is {} broadcastTimeoutRoster)
                {
                    var changedIdentities=result.Members
                        .Where(m=>m.Outcome is LocalDungeonSettlementOutcome {Result:LocalDungeonSettlementStatus.FreeCard})
                        .Select(m=>m.Identity)
                        .ToHashSet();
                    BroadcastPartyCardSnapshot110(broadcastTimeoutRoster,changedIdentities,context,run.RunId,timeoutCardSnapshot);
                }
            }
        }
        finally{gate.Release();}
    }
    private void ProjectPeerLife(LocalPartyDungeonResult result,LocalPartyIdentity subject,
        RouteContext source,LocalDungeonState run,byte[] body)
    {
        if(result.Roster is not {} roster||_coordinator.For(subject) is not {} cohort)return;
        var frame=Frame(0,32,0,body);
        foreach(var peer in source.OnlinePeers?.Invoke()??[])
        {
            var member=roster.Members.FirstOrDefault(row=>row.Identity.Session==peer.Session&&row.Identity.Channel==peer.ChannelId);
            if(member is null||member.Identity==subject)continue;
            bool Current()=>_coordinator.For(member.Identity) is {} active
                &&active.Roster.Generation==roster.Generation&&active.RoomGeneration==cohort.RoomGeneration
                &&LocalRevivalModule.SeesPlayerState(member.Identity,run);
            if(!Current())continue;
            if(peer.TrySendBatch is not {} queue)
                throw new InvalidOperationException("Shared dungeon requires the existing bounded projection pump");
            queue([frame],Current);
        }
    }

    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1}
                &&route.Key.Opcode is 15 or 39 or 40 or 41 or 43 or 46 or 69 or 70 or 71 or 72 or 117 or 1426 or 120 or 143 or 339
                ?new(route.Key,new Handler(this,route.Value)):route;
    }
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Client110SharedCombatRoutes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1}
                &&route.Key.Opcode is 39 or 40 or 41 or 43 or 46 or 69 or 70 or 71 or 72 or 117 or 1426
                ?new(route.Key,new Handler(this,route.Value)):route;
    }
    private sealed class Handler(LocalGuildDungeonModule owner,IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var run=context.Session.Snapshot.Get<LocalDungeonState>();
            if(run is null||run.GuildParty?.Matches(run)!=true&&!LocalOperationHopeAdmission.IsSharedCombatRun(run)||packet.Opcode is 15 or 120 or 143 or 339)
            {
                var result=await inner.HandleAsync(packet,context,token);
                if(context.Client110Bridge)
                    return result;
                if(packet.Opcode==15&&context.Session.Snapshot.Get<LocalDungeonState>()?.Gate==LocalGuildDungeonRules.Gate
                    ||packet.Opcode==46&&result.Outcome=="LocalDungeonSettlementCompleted")await owner.BroadcastProgressAsync(context,packet.Sequence,token);
                else if(packet.Opcode is 120 or 143 or 339||context.Session.Snapshot.Get<LocalDungeonState>()?.Gate==LocalGuildDungeonRules.Gate)
                    await owner.ProjectProgressAsync(context,packet.Sequence,token);
                return result;
            }
            var cohort=owner._coordinator.ForSession(context.Session.Id);
            if(cohort is null)throw new ProtocolException("Guild party projection lost its existing cohort owner");
            var gate=LocalSessionProjectionGate.ForParty(cohort.Roster.Generation);await gate.WaitAsync(token);
            try
            {
                var identity=LocalPartyIdentity.CaptureSelection(context.Session,context.ChannelId)??throw new LocalEntryLeaseException();
                var liveRun=context.Session.Snapshot.Get<LocalDungeonState>()??run;
                bool wisdom=LocalOperationHopeAdmission.IsWisdomPartyRun(liveRun);
                bool ordinary=LocalOperationHopeAdmission.IsOrdinaryPartyRun(liveRun);
                bool weiyang=liveRun.WeiyangEntry is not null;
                string module=ordinary?"LocalOrdinaryParty":weiyang?"LocalWeiyangParty":wisdom?"LocalWisdomParty":liveRun.Gate==LocalStormLaneRules.Gate?"LocalStormLaneParty":liveRun.GuildParty is null?"LocalHopeParty":"LocalGuildParty";
                if(context.Client110Bridge&&packet.Opcode==43)
                {
                    var pickupDto=Client110DungeonPackets.ReadGroundPickup(packet.Body);
                    if(Client110DungeonModule.IsStaleClient110SceneSlot(liveRun,pickupDto))
                    {
                        await context.SendAsync(Frame(1,43,packet.Sequence,LocalDungeonDropPackets.PickupRejected(21)),token);
                        return new(ordinary?"LocalOrdinaryPartyRejected":weiyang?"LocalWeiyangPartyRejected":wisdom?"LocalWisdomPartyRejected":"LocalGuildPartyRejected","Ground object already picked or absent");
                    }
                }
                var pendingBeforeCard=packet.Opcode==71?context.Session.Snapshot.Get<LocalDungeonSettlementState>():null;
                var command=Read(packet,LocalOperationHopeAdmission.CardMember(liveRun),context.Client110Bridge,pendingBeforeCard,liveRun,
                    packet.Opcode==72?context.Session.Snapshot.Get<LocalWeiyangCompassPreview>():null);
                // 普通逆鳞的另一端可能在击杀方 C39、C117 之前就发出 C46。C46 无 ACK，
                // 这份先到的评分不能决定通关。等击杀方确认后按原流程处理正式评分。
                if(context.Client110Bridge&&ordinary&&command is LocalDungeonPlayResultCommand score
                    &&liveRun is {Phase:LocalDungeonPhase.Ready,Definition:{Id:>=100003295 and <=100003297} storm,Room:{} bossRoom}
                    &&bossRoom.X==storm.BossX&&bossRoom.Y==storm.BossY
                    &&cohort.Run.RunId==liveRun.RunId&&cohort.Roster.Members.Length>=2
                    &&score.CompleteBody.Length>=4&&score.CompleteBody[3]==cohort.Roster.Members.Length
                    &&score.CompleteBody.Length-7*score.CompleteBody[3] is 42 or 46
                    &&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} currentAssets
                    &&!currentAssets.Receipts.ContainsKey(LocalDungeonSettlementRules.EntryKey(liveRun)))
                    return new("LocalOrdinaryPartyEarlyScore","Storm Wrath score arrived before the shared boss confirmation");
                var pickupBefore=command is LocalDungeonPickupCommand?context.Session.Snapshot.Get<LocalAssetsSnapshot>():null;
                // Capture each recipient before the shared command publishes its
                // return. The sender's inventory is never a peer's baseline.
                var returnAssetsBefore=context.Client110Bridge&&command is
                    (LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand or LocalDungeonSettlementExitCommand or LocalCoinRevivalCommand)
                    ?cohort.Roster.Members.ToDictionary(m=>m.Identity.Session.Id,
                        m=>m.Identity.Session.Snapshot.Get<LocalAssetsSnapshot>())
                    :null;
                var result=await owner._coordinator.ExecuteAsync(identity,command,token);
                bool downgradedToTownReturn=false;
                if(!result.Accepted&&context.Client110Bridge&&command is LocalDungeonSettlementExitCommand {Action:1,Option:0}
                    &&cohort.Roster.Leader==identity.Session.Id
                    &&cohort.Roster.Members.All(m=>m.Identity.Session.Snapshot.Get<LocalDungeonSettlementState>() is {ResultSent:true} st&&st.RunId==liveRun.RunId))
                {
                    var fallbackReturn=new LocalDungeonSettlementExitCommand(1,2,System.Collections.Immutable.ImmutableArray.Create<byte>(1,2,1));
                    var fallbackResult=await owner._coordinator.ExecuteAsync(identity,fallbackReturn,token);
                    if(fallbackResult.Accepted)
                    {
                        command=fallbackReturn;
                        result=fallbackResult;
                        downgradedToTownReturn=true;
                    }
                }
                if(!result.Accepted)
                {
                    if(command is LocalCoinRevivalCommand)
                        await context.SendAsync(Frame(1,41,packet.Sequence,context.Client110Bridge?Client110DungeonPackets.ReviveRejected():LocalRevivalPackets.Rejected()),token);
                    else if((ordinary||weiyang&&context.Client110Bridge)&&command is LocalDungeonDeathCommand rejectedDeath)
                        await context.SendAsync(Frame(1,39,packet.Sequence,context.Client110Bridge
                            ?Client110DungeonPackets.MonsterDeathRejected(4,rejectedDeath.ActorKey<=ushort.MaxValue?(ushort)rejectedDeath.ActorKey:ushort.MaxValue)
                            :LocalDungeonPackets.DeathRejected(rejectedDeath.ActorKey)),token);
                    else if((ordinary||context.Client110Bridge)&&command is LocalDungeonPaidCardCommand)
                    {
                        byte[] paidRejectBody=context.Client110Bridge&&cohort.Roster.Members.Length>=2
                            ?Client110DungeonPackets.PartyCardSnapshotAck71(accepted:false,BuildPartyCardSnapshotSeats110(cohort.Roster,liveRun.RunId))
                            :LocalDungeonSettlementPackets.PaidCardRejected(
                                context.Session.Snapshot.Get<LocalDungeonSettlementState>() is {EmptyCardRevealed:true} card&&card.RunId==liveRun.RunId,
                                LocalOperationHopeAdmission.CardMember(liveRun));
                        await context.SendAsync(Frame(1,71,packet.Sequence,paidRejectBody),token);
                    }
                    else if(context.Client110Bridge&&command is LocalDungeonSettlementExitCommand rejectedExit110)
                        await context.SendAsync(Frame(1,72,packet.Sequence,Client110DungeonPackets.ExitRejected110(rejectedExit110.Option)),token);
                    else if(ordinary&&command is LocalDungeonSettlementExitCommand {Action:2})
                        await context.SendAsync(Frame(1,72,packet.Sequence,[0,4,0,0]),token);
                    else if(packet.Opcode==43)
                    {
                        if(context.Client110Bridge)
                        {
                            var rejectedAccount=context.Session.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.Session.Id);
                            var rejectedOutcome=new LocalDungeonPickupOutcome(LocalDungeonPickupStatus.Rejected,rejectedAccount,pickupBefore,liveRun,Reason:result.Reason);
                            await Client110DungeonModule.ProjectPickupAsync(packet,context,rejectedOutcome,token,pickupBefore);
                        }
                        else
                            await context.SendAsync(Frame(1,43,packet.Sequence,LocalDungeonDropPackets.PickupRejected()),token);
                    }
                    else if(packet.Opcode==117)await context.SendAsync(Frame(0,115,packet.Sequence,LocalDungeonSettlementPackets.ConfirmationRejected()),token);
                    else if((wisdom||weiyang)&&packet.Opcode==72)await context.SendAsync(Frame(1,72,packet.Sequence,[0,4,0,0]),token);
                    else if(wisdom&&packet.Opcode==71)await context.SendAsync(Frame(1,71,packet.Sequence,LocalDungeonSettlementPackets.PaidCardRejected(false)),token);
                    else await context.SendAsync(Frame(0,488,packet.Sequence,LocalServerNoticePackets.Announcement(ordinary?"副本操作未完成，请确认队伍、房间加载和通关结算状态。":weiyang?"未央操作未完成，请确认全员已完成当前房间或通关结算。":wisdom?"智慧的引导操作未完成，请确认队伍和副本状态。":run.Gate==LocalStormLaneRules.Gate?"风暴航路操作未完成，请确认队伍和副本状态。":LocalOperationHopeAdmission.IsPartyRun(run)?"代号：希望操作未完成，请确认队伍和副本状态。":"公会副本操作未完成，请确认队伍、公会资格和副本状态。")),token);
                    return new(ordinary?"LocalOrdinaryPartyRejected":weiyang?"LocalWeiyangPartyRejected":wisdom?"LocalWisdomPartyRejected":"LocalGuildPartyRejected",result.Reason);
                }
                var removals=new List<LocalPartyDungeonResult>();
                if(command is LocalDungeonDeathCommand&&(ordinary||wisdom||weiyang||run.Gate==LocalStormLaneRules.Gate)
                    &&result.Members.Any(m=>m.Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted or LocalDungeonCombatStatus.Replay})
                    &&owner._coordinator.For(identity)?.Run is {} room)
                {
                    foreach(ushort actor in room.PendingBossCleanup.Keys.Order())
                    {
                        var removal=await owner._coordinator.ExecuteAsync(identity,new LocalDungeonDrainCleanupCommand(room.RunId,actor),token);
                        if(removal.Accepted&&removal.Members.All(m=>m.Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted or LocalDungeonCombatStatus.Replay}))
                            removals.Add(removal);
                    }
                }
                LocalPartyDungeonResult? confirmation=null;
                var confirmationSequences=new Dictionary<Guid,ushort>();
                if(!weiyang&&command is LocalDungeonDeathCommand&&LocalOperationHopeAdmission.IsSharedCombatRun(run)
                    &&owner._coordinator.For(identity)?.Run.DungeonCleared==true
                    &&context.Session.Snapshot.Get<LocalDungeonPendingConfirmationState>() is {} pending
                    &&pending.Current(context.Session.Snapshot.Get<LocalAccountSnapshot>()!,context.Session.Snapshot.Get<LocalDungeonState>()!))
                {
                    foreach(var participant in result.Members)
                        if(participant.Identity.Session.Snapshot.Get<LocalDungeonPendingConfirmationState>() is {Confirmations.Length:>0} saved)
                            confirmationSequences[participant.Identity.Session.Id]=saved.Confirmations[0].Sequence;
                    confirmation=await owner._coordinator.ExecuteAsync(identity,new LocalDungeonTryConfirmPendingCommand(),token);
                }
                var partyFreeSeats=context.Client110Bridge&&packet.Opcode==46&&result.Roster is {Members.Length:>=2} n35Roster
                    ?BuildPartyFreeCardSeats110(n35Roster,liveRun.RunId,result.Members):null;
                var partyLayoutFatigues=context.Client110Bridge&&packet.Opcode==70&&result.Roster is {Members.Length:>=2} ack70Roster
                    ?BuildPartyLayoutFatigues110(ack70Roster,liveRun.RunId):null;
                var partyCardSnapshot=context.Client110Bridge&&packet.Opcode==71&&result.Roster is {Members.Length:>=2} ack71Roster
                    ?BuildPartyCardSnapshotSeats110(ack71Roster,liveRun.RunId):null;
                foreach(var member in result.Members)
                {
                    var recipient=member.Identity.Session==context.Session?context:(context.OnlinePeers?.Invoke()??[])
                        .FirstOrDefault(p=>p.Session==member.Identity.Session&&p.ChannelId==member.Identity.Channel);
                    if(recipient is null)continue;
                    var frames=new List<byte[]>();var capture=recipient with {SendAsync=(bytes,_)=>{frames.Add(bytes);return ValueTask.CompletedTask;},RecordResultAsync=(_,_)=>ValueTask.CompletedTask};
                    ushort sequence=member.Identity==identity?packet.Sequence:(ushort)0;
                    var projectedPacket=packet with{Sequence=sequence};
                    switch(member.Outcome)
                    {
                        case LocalDungeonCombatOutcome combat:
                            if(recipient.Client110Bridge)
                                await Client110DungeonModule.ProjectCombatAsync(combat,owner._quests,capture,sequence,token,drainPending:false,autoPickupLiveContext:recipient);
                            else
                                await LocalDungeonCombatModule.ProjectDeathAsync(combat,owner._quests,capture,sequence,token,drainPending:false);
                            break;
                        case LocalDungeonPickupOutcome pickup:
                            if(recipient.Client110Bridge)
                                await Client110DungeonModule.ProjectPickupAsync(projectedPacket,capture,pickup,token,member.Identity==identity?pickupBefore:null);
                            else
                                await LocalDungeonDropsModule.ProjectPickupAsync(projectedPacket,capture,pickup,token,member.Identity==identity?pickupBefore:null);
                            break;
                        case LocalDungeonSettlementOutcome settlement:
                            if(recipient.Client110Bridge)
                            {
                                if(result.Roster is {} settlementRoster)settlement=ResolvePartyRechallenge110(settlement,settlementRoster);
                                if(packet.Opcode==117)
                                    await Client110DungeonModule.ProjectConfirmationAsync(settlement,capture,sequence,token);
                                else
                                {
                                    await Client110DungeonModule.ProjectSettlementAsync(projectedPacket,command,settlement,capture,pendingBeforeCard,token,
                                        returnAssetsBefore?.GetValueOrDefault(member.Identity.Session.Id),
                                        partyFreeSeats,partyLayoutFatigues,partyCardSnapshot);
                                    if(downgradedToTownReturn&&settlement.Result is LocalDungeonSettlementStatus.Exited or LocalDungeonSettlementStatus.ExitReplay)
                                        await capture.SendAsync(Frame(0,488,0,LocalServerNoticePackets.Announcement("有队员疲劳值或入场材料不足，队伍已自动返回城镇。")),token);
                                }
                            }
                            else
                            {
                                if(packet.Opcode==117)await LocalDungeonSettlementModule.ProjectConfirmationAsync(settlement,capture,sequence,token);
                                else await LocalDungeonSettlementModule.ProjectAsync(projectedPacket,command,settlement,capture,token);
                            }
                            break;
                        case LocalRevivalOutcome revival:
                            if(recipient.Client110Bridge)
                                await Client110DungeonModule.ProjectRevivalAsync(revival,capture,sequence,member.Identity==identity?packet.Opcode:(ushort)42,token,
                                    returnAssetsBefore?.GetValueOrDefault(member.Identity.Session.Id));
                            else
                                await LocalRevivalModule.SendAsync(revival,capture,sequence,member.Identity==identity?packet.Opcode:(ushort)42,token);
                            break;
                    }
                    foreach(var removal in removals)
                    {
                        QueueFrames();
                        var cleanup=(LocalDungeonCombatOutcome)removal.Members.Single(m=>m.Identity==member.Identity).Outcome;
                        if(recipient.Client110Bridge)
                            await Client110DungeonModule.ProjectCombatAsync(cleanup,owner._quests,capture,sequence,token,drainPending:false,autoPickupLiveContext:recipient);
                        else
                            await LocalDungeonCombatModule.ProjectDeathAsync(cleanup,owner._quests,capture,sequence,token,drainPending:false);
                    }
                    if(confirmation?.Accepted==true&&confirmation.Members.FirstOrDefault(m=>m.Identity==member.Identity)?.Outcome is LocalDungeonSettlementOutcome deferred)
                    {
                        if(recipient.Client110Bridge)
                            await Client110DungeonModule.ProjectConfirmationAsync(deferred,capture,confirmationSequences.GetValueOrDefault(member.Identity.Session.Id),token);
                        else
                            await LocalDungeonSettlementModule.ProjectConfirmationAsync(deferred,capture,confirmationSequences.GetValueOrDefault(member.Identity.Session.Id),token);
                    }
                    if (recipient.Client110Bridge && context.ProjectPartyClear is { } project && !liveRun.DungeonCleared
                        && member.Identity.IsCurrent(false)
                        && recipient.Session.Snapshot.Get<LocalDungeonState>() is { DungeonCleared: true } clearedRun
                        && clearedRun.RunId == liveRun.RunId && clearedRun.CharacterId == member.Identity.Character)
                    {
                        var progress = member.ClearProgress
                            ?? removals.SelectMany(row => row.Members).FirstOrDefault(m => m.Identity == member.Identity && m.ClearProgress is not null)?.ClearProgress
                            ?? confirmation?.Members.FirstOrDefault(m => m.Identity == member.Identity)?.ClearProgress;
                        await project(capture, sequence, clearedRun, progress, token);
                    }
                    QueueFrames();
                    if(recipient.Client110Bridge&&member.Outcome is LocalDungeonPickupOutcome {Result:LocalDungeonPickupStatus.Accepted})
                        await Client110AvatarAutoPickup.SweepChainAfterManualPickupLockedAsync(recipient,token,owner._coordinator);
                    void QueueFrames()
                    {
                        if(frames.Count==0)return;
                        if(recipient.TrySendBatch is null)throw new InvalidOperationException("Shared dungeon requires the existing bounded projection pump");
                        var batch=frames.ToArray();
                        frames.Clear();
                        if(member.Outcome is LocalDungeonSettlementOutcome {Result:LocalDungeonSettlementStatus.WeiyangCompleted})
                        {
                            recipient.TrySendBatchChunked(batch,()=>LocalPartyDungeonHost.CanDeliverWeiyangResult(member.Identity,run.RunId));
                            return;
                        }
                        recipient.TrySendBatchChunked(batch,()=>member.Identity.IsCurrent(false)&&(member.Identity.Session.Snapshot.Get<LocalDungeonState>()?.RunId==run.RunId
                            ||member.Outcome is LocalDungeonSettlementOutcome {Result:LocalDungeonSettlementStatus.Exited} or LocalRevivalOutcome {Result:LocalRevivalStatus.Returned}
                                &&member.Identity.Session.Snapshot.Get<LocalDungeonState>()?.Phase==LocalDungeonPhase.Idle));
                    }
                }
                if(partyCardSnapshot is {Count:>0}&&result.Roster is {} broadcastCardRoster)
                {
                    var cardSenders=result.Members
                        .Where(m=>m.Outcome is LocalDungeonSettlementOutcome
                        {
                            Result:LocalDungeonSettlementStatus.FreeCard
                                or LocalDungeonSettlementStatus.EmptyPaidCard
                                or LocalDungeonSettlementStatus.PaidCard
                        })
                        .Select(m=>m.Identity)
                        .ToHashSet();
                    if(cardSenders.Count>0)
                        BroadcastPartyCardSnapshot110(broadcastCardRoster,cardSenders,context,liveRun.RunId,partyCardSnapshot);
                }
                if(command is LocalPlayerDeathCommand or LocalCoinRevivalCommand)
                {
                    foreach(var revivedMember in result.Members)
                        if(revivedMember.Outcome is LocalRevivalOutcome {SponsorTargetActor:0} life
                            &&LocalRevivalModule.PlayerState(life) is {} lifeBody)
                            owner.ProjectPeerLife(result,revivedMember.Identity,context,life.Run,lifeBody);
                }
                if(weiyang&&command is LocalDungeonDeathCommand&&owner._coordinator.For(identity) is {Run.DungeonCleared:true} cleared)
                    await LocalPartyDungeonHost.DrainWeiyangAsync(owner._coordinator,cleared,context,CancellationToken.None);
                if(!context.Client110Bridge&&run.GuildParty is not null&&result.Members.Any(m=>m.Outcome is LocalDungeonSettlementOutcome {Result:LocalDungeonSettlementStatus.Completed or LocalDungeonSettlementStatus.ResultReplay}))
                    await owner.BroadcastProgressAsync(context,packet.Sequence,token);
                return new(module+result.Status,result.Reason);
            }
            finally{gate.Release();}
        }
    }
    public async ValueTask ProjectProgressAsync(RouteContext context,ushort sequence,CancellationToken token)
    {
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if(account?.Selected?.Gameplay.Guild is null)return;
        var snapshot=await store.ReadGuildDungeonAsync(account,token);LocalGuildGrowthRules.RequireMember(account,snapshot.Guild,snapshot.Progress,town:false);
        await ProjectProgressAsync(context,account,snapshot,sequence,token);
    }
    private async ValueTask BroadcastProgressAsync(RouteContext source,ushort sequence,CancellationToken token)
    {
        var account=source.Session.Snapshot.Get<LocalAccountSnapshot>();if(account?.Selected?.Gameplay.Guild is null)return;
        var snapshot=await store.ReadGuildDungeonAsync(account,token);
        foreach(var recipient in (source.OnlinePeers?.Invoke()??[]).Append(source).DistinctBy(p=>p.Session.Id))
            if(recipient.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected.Gameplay.Guild:{} guild} current&&guild.Id==snapshot.Guild.Id
                &&snapshot.Guild.Members.Any(m=>m.Id==current.Selected!.Id))
                await ProjectProgressAsync(recipient,current,snapshot,recipient.Session==source.Session?sequence:(ushort)0,token);
    }
    private async ValueTask ProjectProgressAsync(RouteContext context,LocalAccountSnapshot account,LocalGuildDungeonSnapshot snapshot,ushort sequence,CancellationToken token)
    {
        var rules=catalog.Resources;
        var rows=rules.Dungeons.Select(rule=>new LocalGuildDungeonRow(rule.Id,LocalGuildDungeonRules.ClientClearCount(rule,snapshot.Progress.DungeonGauges.GetValueOrDefault(rule.Id)))).ToArray();
        byte[] frame=Frame(0,731,sequence,LocalGuildProgressPackets.DungeonInfo(new(true,0,0,0,rows)));
        var fence=Fences.GetValue(context.Session,_=>new());
        bool Current()
        {
            var current=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            lock(fence.Gate)return current is {Selected:{} selected}&&current.OwnerGuid==account.OwnerGuid&&current.Epoch==account.Epoch
                &&selected.Id==account.Selected!.Id&&selected.Gameplay.Guild?.Id==snapshot.Guild.Id&&fence.Epoch==account.Epoch
                &&fence.Character==selected.Id&&fence.Guild==snapshot.Guild.Id&&fence.Revision==snapshot.Progress.Revision;
        }
        lock(fence.Gate)
        {
            if(fence.Epoch!=account.Epoch||fence.Character!=account.Selected!.Id||fence.Guild!=snapshot.Guild.Id)
            {fence.Epoch=account.Epoch;fence.Character=account.Selected!.Id;fence.Guild=snapshot.Guild.Id;fence.Revision=-1;}
            if(fence.Revision>snapshot.Progress.Revision)return;fence.Revision=snapshot.Progress.Revision;
        }
        if(context.TrySendBatch is {} queue)queue([frame],Current);
        else if(Current())await context.SendAsync(frame,token);
    }
    private static SessionCommand Read(WirePacket packet,byte member,bool client110Bridge,LocalDungeonSettlementState? pendingBeforeCard,
        LocalDungeonState? activeRun,LocalWeiyangCompassPreview? preview)
    {
        switch(packet.Opcode)
        {
            case 39:
                if(client110Bridge)
                {
                    var report=Client110DungeonPackets.ReadMonsterDeath(packet.Body);
                    System.Collections.Immutable.ImmutableArray<byte> canonical;
                    if(!report.OpaqueTrailer.IsEmpty)
                        canonical=report.CompleteBody;
                    else
                    {
                        byte[] extended=new byte[report.CompleteBody.Length+4];
                        report.CompleteBody.CopyTo(extended);
                        canonical=System.Collections.Immutable.ImmutableArray.Create(extended);
                    }
                    return new LocalDungeonDeathCommand(report.ActorKey,report.ReportedOwnerKey,canonical);
                }
                var death=LocalDungeonPackets.ReadDeathReport(packet.Body);return new LocalDungeonDeathCommand(death.ActorKey,death.ReportedOwnerKey,death.CompleteBody);
            case 40:
                if(client110Bridge)
                {
                    var (x,y,related)=Client110DungeonPackets.ReadPlayerDeath(packet.Body);
                    return new LocalPlayerDeathCommand(x,y,related);
                }
                var player=LocalRevivalPackets.ReadDeath(packet.Body);return new LocalPlayerDeathCommand(player.X,player.Y,player.Related);
            case 41:return new LocalCoinRevivalCommand(LocalRevivalPackets.ReadRevive(packet.Body));
            case 43:
                if(client110Bridge)
                {
                    var pickup110=Client110DungeonPackets.ReadGroundPickup(packet.Body);
                    return Client110DungeonModule.ResolvePickupCommand110(activeRun,pickup110);
                }
                var pickup=LocalDungeonDropPackets.ReadPickup(packet.Body);
                return new LocalDungeonPickupCommand(pickup.ObjectKey,pickup.CompleteBody);
            case 117:var boss=LocalDungeonSettlementPackets.ReadBossConfirmation(packet.Body);return new LocalDungeonBossConfirmationCommand(boss.Actor,boss.ReportedOwnerKey,boss.CompleteBody){Sequence=packet.Sequence};
            case 46:var play=LocalDungeonSettlementPackets.ReadPlayResult(packet.Body);return new LocalDungeonPlayResultCommand(play.RankPoint,play.CompleteBody){Sequence=packet.Sequence};
            case 69:LocalDungeonSettlementPackets.ReadEmpty(packet.Body);return new LocalDungeonCardScrollCommand{Client110Bridge=client110Bridge};
            case 70:LocalDungeonSettlementPackets.ReadEmpty(packet.Body);return new LocalDungeonCardLayoutCommand{Client110Bridge=client110Bridge};
            case 1426:LocalDungeonSettlementPackets.ReadEmpty(packet.Body);return new LocalDungeonCardSkipCommand{Client110Bridge=client110Bridge};
            case 71:
                ReadOnlySpan<byte> cardBody=packet.Body;
                if(client110Bridge&&cardBody.Length==2&&cardBody[0]==1&&cardBody[1]==0&&member==1&&pendingBeforeCard is not {EmptyCardRevealed:true})
                    cardBody=cardBody[..1];
                var card=LocalDungeonSettlementPackets.ReadMemberCard(cardBody,member);
                return card.Paid?new LocalDungeonPaidCardCommand(card.Member,card.CompleteBody):new LocalDungeonFreeCardCommand(card.Member,card.Automatic,card.CompleteBody){Client110Bridge=client110Bridge};
            case 72:
                if(client110Bridge)return Client110DungeonModule.SettlementExit110(Client110DungeonPackets.ReadExit110(packet.Body),activeRun,preview);
                var exit=LocalDungeonSettlementPackets.ReadExit(packet.Body);
                return new LocalDungeonSettlementExitCommand(exit.Action,exit.Option,exit.CompleteBody);
            default:throw new ProtocolException("Unsupported shared guild dungeon event");
        }
    }
    private static IReadOnlyList<Client110DungeonPackets.Client110PartyFreeCardSeat>? BuildPartyFreeCardSeats110(
        LocalPartyRoster roster,
        Guid runId,
        System.Collections.Immutable.ImmutableArray<LocalPartyDungeonMemberProjection> projectedMembers)
    {
        var seats=new List<Client110DungeonPackets.Client110PartyFreeCardSeat>(roster.Members.Length);
        foreach(var member in roster.Members)
        {
            if(member.Slot>=8)continue;
            LocalDungeonSettlementReceiptResult? receipt=null;
            if(projectedMembers.FirstOrDefault(p=>p.Identity==member.Identity)?.Outcome is LocalDungeonSettlementOutcome {Receipt:{} outcomeReceipt})
            {
                receipt=outcomeReceipt;
            }
            else
            {
                var snap=member.Identity.Session.Snapshot;
                var acc=snap.Get<LocalAccountSnapshot>();
                var run=snap.Get<LocalDungeonState>();
                var assets=snap.Get<LocalAssetsSnapshot>();
                if(acc is not null&&run is not null&&assets is not null&&run.RunId==runId&&assets.BelongsTo(acc))
                {
                    try
                    {
                        var entry=LocalDungeonSettlementRules.ReadEntry(acc,assets,run);
                        receipt=LocalDungeonSettlementRules.ReadResult(assets,run,entry);
                    }
                    catch(InvalidDataException) { }
                }
            }
            if(receipt is null)continue;
            seats.Add(new(member.Slot,receipt.FreeCardReward?.Gold??0,Client110DungeonModule.BuildFreeCardViews(receipt)));
        }
        return seats.Count>1?seats:null;
    }

    private static IReadOnlyList<(byte Slot,ushort RemainingFatigue)>? BuildPartyLayoutFatigues110(LocalPartyRoster roster,Guid runId)
    {
        var list=new List<(byte Slot,ushort RemainingFatigue)>(roster.Members.Length);
        var now=DateTimeOffset.UtcNow;
        foreach(var member in roster.Members)
        {
            if(member.Slot>=8)continue;
            var snap=member.Identity.Session.Snapshot;
            var acc=snap.Get<LocalAccountSnapshot>();
            var run=snap.Get<LocalDungeonState>();
            if(acc?.Selected is not {} ch||run?.RunId!=runId)continue;
            ushort fat=LocalProgressionRules.RefreshFatigue(ch.Gameplay.Progression,now).Fatigue;
            list.Add((member.Slot,fat));
        }
        return list.Count>1?list:null;
    }

    private static IReadOnlyList<Client110DungeonPackets.Client110PartyCardSnapshotSeat> BuildPartyCardSnapshotSeats110(LocalPartyRoster roster,Guid runId)
    {
        var seats=new List<Client110DungeonPackets.Client110PartyCardSnapshotSeat>(roster.Members.Length);
        foreach(var member in roster.Members)
        {
            if(member.Slot>=8)continue;
            var snap=member.Identity.Session.Snapshot;
            var acc=snap.Get<LocalAccountSnapshot>();
            var run=snap.Get<LocalDungeonState>();
            var st=snap.Get<LocalDungeonSettlementState>();
            var assets=snap.Get<LocalAssetsSnapshot>();
            if(acc is null||run is null||run.RunId!=runId)continue;
            bool currentSt=st?.Current(acc,run)==true;
            bool freeRevealed=currentSt&&st!.EmptyCardRevealed;
            bool paidRevealed=currentSt&&st!.PaidCardRevealed;
            LocalDungeonCardRewardView[]? paidViews=null;
            bool isSpecial=false;
            if(paidRevealed&&assets is not null&&assets.BelongsTo(acc))
            {
                try
                {
                    var entry=LocalDungeonSettlementRules.ReadEntry(acc,assets,run);
                    var receipt=LocalDungeonSettlementRules.ReadResult(assets,run,entry);
                    if(receipt.PaidCardReward is {} paidPlan&&LocalDungeonSettlementRules.HasPaidCardClaim(assets,run,receipt))
                    {
                        paidViews=Client110DungeonModule.BuildPaidRewardViews(paidPlan);
                        isSpecial=paidPlan.Surprise;
                    }
                }
                catch(InvalidDataException) { }
            }
            seats.Add(new(member.Slot,freeRevealed,paidRevealed,paidViews,isSpecial));
        }
        return seats;
    }

    private static bool CanReceivePartyCardBroadcast110(LocalPartyIdentity identity,Guid runId)
    {
        if(!identity.IsCurrent(false))return false;
        var snap=identity.Session.Snapshot;
        var acc=snap.Get<LocalAccountSnapshot>();
        var run=snap.Get<LocalDungeonState>();
        var st=snap.Get<LocalDungeonSettlementState>();
        return acc is not null&&run is {Phase:LocalDungeonPhase.Ready,DungeonCleared:true}&&run.RunId==runId
            &&st is {ResultSent:true,ExitOption:null}&&st.Current(acc,run);
    }

    private static void BroadcastPartyCardSnapshot110(
        LocalPartyRoster roster,
        IReadOnlySet<LocalPartyIdentity> excludedSenders,
        RouteContext source,
        Guid runId,
        IReadOnlyList<Client110DungeonPackets.Client110PartyCardSnapshotSeat> seats)
    {
        byte[] frame=Frame(1,71,0,Client110DungeonPackets.PartyCardSnapshotAck71(accepted:true,seats));
        var peers=source.OnlinePeers?.Invoke()??[];
        foreach(var member in roster.Members)
        {
            if(excludedSenders.Contains(member.Identity))continue;
            if(!CanReceivePartyCardBroadcast110(member.Identity,runId))continue;
            var recipient=member.Identity.Session==source.Session?source
                :peers.FirstOrDefault(p=>p.Session==member.Identity.Session&&p.ChannelId==member.Identity.Channel);
            if(recipient is not {Client110Bridge:true,TrySendBatch:{} queue})continue;
            var targetId=member.Identity;
            queue([frame],()=>CanReceivePartyCardBroadcast110(targetId,runId));
        }
    }

    private static LocalDungeonSettlementOutcome ResolvePartyRechallenge110(LocalDungeonSettlementOutcome outcome,LocalPartyRoster roster)
    {
        if(outcome.Rechallenge is not {} merged||roster.Members.Length<2)return outcome;
        var now=DateTimeOffset.UtcNow;
        foreach(var member in roster.Members)
        {
            var snap=member.Identity.Session.Snapshot;
            var account=snap.Get<LocalAccountSnapshot>();
            var assets=snap.Get<LocalAssetsSnapshot>();
            if(account?.Selected is not {} character||assets is null||!assets.BelongsTo(account))continue;
            LocalDungeonRechallengeStatus? peerStatus;
            try{peerStatus=LocalDungeonSettlementRules.Rechallenge(character,assets,outcome.Run.Definition,now,client110Bridge:true);}
            catch(InvalidDataException){peerStatus=LocalDungeonRechallengeStatus.EntryCostUnavailable;}
            if(peerStatus==LocalDungeonRechallengeStatus.FatigueUnavailable)
                return outcome with {Rechallenge=LocalDungeonRechallengeStatus.FatigueUnavailable};
            if(peerStatus==LocalDungeonRechallengeStatus.EntryCostUnavailable&&merged==LocalDungeonRechallengeStatus.Allowed)
                merged=LocalDungeonRechallengeStatus.EntryCostUnavailable;
        }
        return merged==outcome.Rechallenge?outcome:outcome with {Rechallenge=merged};
    }
    private static byte[] Frame(byte kind,ushort opcode,ushort sequence,byte[] body)=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,opcode,sequence,body);
}
