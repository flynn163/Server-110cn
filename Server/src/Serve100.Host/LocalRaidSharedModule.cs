using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Adapts native requests to the single shared raid owner. Recipient
/// scene broadcasts remain on LocalRaidRecruitDelivery's existing worker.</summary>
public sealed class LocalRaidSharedModule
{
    private readonly LocalRaidRecruiting recruiting;
    private readonly LocalRaidRecruitDelivery delivery;
    private readonly LocalRaidSharedAdmissionCoordinator admission;
    private readonly LocalRaidSharedRevivalCoordinator revival;
    public LocalRaidSharedModule(LocalRaidRecruiting recruiting,LocalRaidRecruitDelivery delivery,
        LocalRaidSharedAdmissionCoordinator admission,LocalRaidSharedRevivalCoordinator revival)
    {(this.recruiting,this.delivery,this.admission,this.revival)=(recruiting,delivery,admission,revival);}

    internal static async Task<LocalRaidSharedSyncOutcome> SynchronizeAsync(GameSession session,CancellationToken token)
    {
        for(int attempt=0;attempt<8;attempt++)
        {
            var result=await session.SubmitAsync(new LocalRaidSharedSyncCommand(),token);
            var sync=result.Outcome as LocalRaidSharedSyncOutcome??throw new ProtocolException("Missing shared player projection outcome");
            if(sync.Result!=LocalRaidSharedSyncStatus.SnapshotChanged)return sync;
            await Task.Yield();
        }
        throw new ProtocolException("The player's own shared scene did not stabilize within the bounded synchronization attempts");
    }
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        bool symbol=false,selectCard=false,rejoin=false,preyTarget=false,leaveParty=false,kick=false,directMove=false;
        foreach(var route in inner)
        {
            if(route.Key==new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,654))symbol=true;
            else if(route.Key==new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,LocalRaidPackets.SelectRewardCardOpcode))selectCard=true;
            else if(route.Key==new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,LocalRaidPackets.RejoinOpcode))rejoin=true;
            else if(route.Key==new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,LocalRaidPackets.PreyTargetOpcode))preyTarget=true;
            else if(route.Key==new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,13))leaveParty=true;
            else if(route.Key==new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,14))kick=true;
            else if(route.Key==new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,Client110BakalRaidPackets.DungeonDirectMoveOpcode))directMove=true;
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer}
                ?new(route.Key,new Handler(this,route.Value)):route;
        }
        if(!symbol)yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,654),new Handler(this,null));
        if(!selectCard)yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalRaidPackets.SelectRewardCardOpcode),new Handler(this,null));
        if(!rejoin)yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalRaidPackets.RejoinOpcode),new Handler(this,null));
        if(!preyTarget)yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalRaidPackets.PreyTargetOpcode),new Handler(this,null));
        if(!leaveParty)yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,13),new Handler(this,null));
        if(!kick)yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,14),new Handler(this,null));
        if(!directMove)yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,Client110BakalRaidPackets.DungeonDirectMoveOpcode),new Handler(this,null));
    }
    private bool NeedsShared(GameSession session,WirePacket packet)
    {
        if(session.Snapshot.Get<LocalRaidSharedPlayerProjection>()?.Runtime is not null)return true;
        if(!recruiting.TryGetIdentity(session.Id,out var identity))return false;
        var state=recruiting.Snapshot;
        if(!state.Memberships.TryGetValue(identity.Account,out var member)||member.Identity!=identity)return false;
        if(state.Runtimes.ContainsKey(member.RaidId))return true;
        return packet.Class==1&&packet.Opcode is LocalRaidPackets.EntryCostOpcode or LocalRaidPackets.StartOpcode;
    }
    private sealed class Handler(LocalRaidSharedModule owner,IFrameHandler? inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            // 110CN 巴卡尔频道（83）由内层 Client110BakalRaidModule 独占处理 C660/C652，绝不被 100 级外层团本模块劫持。
            if(context.Client110Bridge&&context.ChannelId==Client110BakalRaidPackets.ChannelId&&inner is not null)
                return await inner.HandleAsync(packet,context,token);
            if(packet.Class==1&&packet.Opcode==LocalRaidPackets.RejoinOpcode)
                return await LocalRaidModule.HandleRejoinAsync(packet,context,owner.recruiting,owner.delivery,token);
            if(packet.Class==1&&packet.Opcode==LocalRaidPackets.SelectRewardCardOpcode)
                return await LocalRaidModule.HandleSelectRewardCardAsync(packet,context,token);
            if(!owner.NeedsShared(context.Session,packet))
            {
                if(inner is null)
                {
                    if(packet.Opcode==LocalRaidPackets.PreyTargetOpcode)LocalRaidPackets.ReadPreyTarget(packet.Body);
                    else if(packet.Opcode==14)
                    {
                        LocalPartyPeerPackets.ReadKick(packet.Body);
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,14,packet.Sequence,
                            LocalPartyPeerPackets.KickReply(false)),token);
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                            packet.Sequence,LocalServerNoticePackets.Announcement("攻坚招募期间请由团长在攻坚队界面调整分队或请离队员。")),token);
                        return new("LocalRaidPartyKickRejected","Use raid management to adjust or remove raid members");
                    }
                    else if(packet.Opcode==Client110BakalRaidPackets.DungeonDirectMoveOpcode)
                    {
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,
                            Client110BakalRaidPackets.Ack2061DirectMoveRejected(4)),token);
                        return new("Client110DirectMoveIgnored","No active direct-move dungeon context");
                    }
                    return new("RaidSymbolOutsideRuntime");
                }
                return await inner.HandleAsync(packet,context,token);
            }
            RouteResult? result=null;
            LocalRaidSharedPlayerProjection? logProjection=null;
            LocalPlayerIdentity? logIdentity=null;
            uint? requestedDungeon=null;
            byte? fiendwarTargetArea=null;
            Guid fiendwarRaidId=Guid.Empty;
            long fiendwarGeneration=0;
            var gate=LocalRevivalModule.ProjectionGate(context.Session);
            await gate.WaitAsync(token);
            try
            {
                var sync=await SynchronizeAsync(context.Session,token);
                if(sync.Result==LocalRaidSharedSyncStatus.Stale)
                    throw new LocalPlayerProjectionStaleException();
                if(packet.Class==1&&owner.recruiting.TryGetIdentity(context.Session.Id,out var identity))
                {
                    logIdentity=identity;
                    var projection=context.Session.Snapshot.Get<LocalRaidSharedPlayerProjection>();
                    logProjection=projection;
                    if(packet.Opcode==LocalEntryPackets.TownChangeOpcode
                        &&context.Session.Snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.Fiendwar,Position:{} fwOrigin}
                        &&projection is {Active:true,Runtime:{Phase:LocalRaidSharedRuntimePhase.Running,Stage.Scope.RaidType:2,Stage.Cleared:false} fwRuntime}
                        &&fwRuntime.Mechanics.FiendwarDomain is {} fwDom)
                    {
                        var tc=context.Client110Bridge
                            ?Client110EntryPackets.ReadTownChangeRequest(packet.Body)
                            :LocalEntryPackets.ReadTownChangeRequest(packet.Body);
                        if(tc.Town==fwOrigin.Town&&tc.Area!=fwOrigin.Area&&LocalRaidLobbyRules.IsFiendwarBoardArea(tc.Area)
                            &&(projection.Run is null||projection.Run.Members.All(m=>m.Identity!=identity||m.Life==LocalRaidSharedMemberLife.Exited)))
                        {
                            if(!FiendwarDomainPlanner.CanMoveToArea(fwRuntime.Reservation.Program,fwDom,identity.Uid,tc.Area,
                                owner.recruiting.CurrentTimestamp,fwRuntime.Origin.TimestampFrequency,out _,out int jailedSec))
                            {
                                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalEntryPackets.TownChangeOpcode,
                                    packet.Sequence,context.Client110Bridge
                                        ?Client110EntryPackets.TownChangeRejected(tc.Town,tc.Area)
                                        :LocalEntryPackets.TownChangeRejected(tc.Town,tc.Area)),token);
                                string msg=jailedSec>0?$"阵亡惩罚中，剩余 {jailedSec} 秒，暂时无法离开基地。":"无法移动到不相邻的漩涡区域。";
                                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                                    packet.Sequence,LocalServerNoticePackets.Announcement(msg)),token);
                                result=new("SharedRaidFiendwarMoveRejected",msg);
                            }
                            else
                            {
                                fiendwarTargetArea=tc.Area;
                                fiendwarRaidId=fwRuntime.RaidId;
                                fiendwarGeneration=fwRuntime.Generation;
                            }
                        }
                    }
                    else if(packet.Opcode==650)result=await owner.CostsAsync(packet,context,token);
                    else if(packet.Opcode==658)
                    {
                        LocalRaidPackets.ReadStart(packet.Body);
                        if(projection?.Runtime is {Phase:LocalRaidSharedRuntimePhase.Running,Stage.Cleared:true} activeRuntime
                            &&activeRuntime.Mechanics.SharedSource?.NextPhaseAtTick is not null)
                        {
                            var skipped=await owner.recruiting.SkipPhaseBreakAsync(identity,token);
                            bool breakAccepted=skipped.Result==LocalRaidSharedRuntimeStatus.PhaseBreakSkipped;
                            if(breakAccepted)await SynchronizeAsync(context.Session,token);
                            await Reply(breakAccepted?LocalRaidPackets.Accepted():LocalRaidPackets.StartRejected(0));
                            if(!breakAccepted)
                                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                                    packet.Sequence,LocalServerNoticePackets.Announcement("请等待一阶段结算完成且全体在线队员返回等待区后再开启二阶段。")),token);
                            if(breakAccepted||skipped.Changed)owner.delivery.Publish();
                            result=await Record(skipped);
                        }
                        else
                        {
                            var beforeAdmissionAssets=context.Client110Bridge?context.Session.Snapshot.Get<LocalAssetsSnapshot>():null;
                            var shared=owner.recruiting.Snapshot;
                            var peerBeforeAssets=new List<(RouteContext Peer,LocalAssetsSnapshot Before)>();
                            if(shared.Memberships.TryGetValue(identity.Account,out var preMembership)&&preMembership.Identity==identity
                                &&shared.Raids.TryGetValue(preMembership.RaidId,out var preLobby))
                            {
                                foreach(var member in preLobby.Members)
                                {
                                    if(member.Identity==identity)continue;
                                    var peer=context.OnlinePeer(member.Identity.Session.Id);
                                    if(peer is {Client110Bridge:true}&&peer.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} peerSnap)
                                        peerBeforeAssets.Add((peer,peerSnap));
                                }
                            }
                            bool peersReady=shared.Memberships.TryGetValue(identity.Account,out var membership)&&membership.Identity==identity
                                &&(shared.Raids.TryGetValue(membership.RaidId,out var lobby)&&lobby.RaidType is 3 or 6 or 7
                                    ||shared.Parties.Values.Where(party=>party.RaidId==membership.RaidId&&party.Members.Length>1)
                                        .All(party=>context.Players is {} players&&LocalRaidP2pModule.PeersReady(party,players)));
                            var outcome=peersReady?await owner.admission.StartAsync(identity,token)
                                :new LocalRaidSharedRuntimeOutcome(LocalRaidSharedRuntimeStatus.Rejected,false,shared.Version,null,
                                    Reason:"Every actual party member must finish native direct-peer endpoint registration before fees are committed");
                            bool accepted=outcome.Result is LocalRaidSharedRuntimeStatus.Activated or LocalRaidSharedRuntimeStatus.ActivationReplay;
                            if(accepted||outcome.Changed)await SynchronizeAsync(context.Session,token);
                            await Reply(accepted?LocalRaidPackets.Accepted():LocalRaidPackets.StartRejected(0));
                            if(accepted&&context.Client110Bridge
                                &&beforeAdmissionAssets is not null
                                &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {} admittedAccount
                                &&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} afterAdmissionAssets
                                &&beforeAdmissionAssets.BelongsTo(admittedAccount)
                                &&afterAdmissionAssets.BelongsTo(admittedAccount)
                                &&beforeAdmissionAssets.Revision!=afterAdmissionAssets.Revision)
                            {
                                foreach(var deltaBody in Client110DungeonModule.BuildBagDeltaN14(beforeAdmissionAssets,afterAdmissionAssets))
                                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,packet.Sequence,deltaBody),token);
                            }
                            if(accepted&&peerBeforeAssets.Count>0)
                            {
                                foreach(var (peer,peerBefore) in peerBeforeAssets)
                                {
                                    if(peer.Session.Snapshot.Get<LocalAccountSnapshot>() is not {} peerAcc
                                        ||peer.Session.Snapshot.Get<LocalAssetsSnapshot>() is not {} peerAfter
                                        ||!peerBefore.BelongsTo(peerAcc)||!peerAfter.BelongsTo(peerAcc)
                                        ||peerBefore.Revision==peerAfter.Revision)continue;
                                    var peerFrames=Client110DungeonModule.BuildBagDeltaN14(peerBefore,peerAfter)
                                        .Select(deltaBody=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,0,deltaBody)).ToArray();
                                    if(peerFrames.Length>0&&peer.TrySendBatch is {} enqueuePeer)
                                        enqueuePeer(peerFrames,()=>peer.Session.Snapshot.Active);
                                }
                            }
                            if(!accepted)
                            {
                                string message=outcome.Reason switch
                                {
                                    "Every real member must have exactly one valid assigned party"=>"请先为每名攻坚队员分配一个分队位置，包括团长自己，再找等待区的NPC开始攻坚。",
                                    "Raid start minimum member count is not met"=>"攻坚队人数未达到该团本的入场要求。",
                                    LocalRaidSharedAdmissionRules.MissingTicket=>"有攻坚队员的入场材料数量不足，请检查背包。",
                                    LocalRaidSharedAdmissionRules.LockedTicket=>"有攻坚队员的入场材料已锁定，请解锁后再开始攻坚。",
                                    LocalRaidSharedAdmissionRules.ExpiredTicket=>"有攻坚队员的入场材料已过期，请更换后再开始攻坚。",
                                    "Every actual party member must finish native direct-peer endpoint registration before fees are committed"=>"分队成员的组队连接尚未就绪，请稍后再开始攻坚。",
                                    "All real members must be qualified and waiting"=>"请确认所有攻坚队员均符合入场资格，并已进入等待区。",
                                    _=>"暂时无法开始攻坚，请确认团长权限、全员入场资格和剩余次数。"
                                };
                                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                                    packet.Sequence,LocalServerNoticePackets.Announcement(message)),token);
                            }
                            owner.delivery.Publish();result=await Record(outcome);
                        }
                    }
                    else if(projection is {Active:true,Runtime:{Phase:LocalRaidSharedRuntimePhase.Running} runtime})
                    {
                        LocalRaidSharedRuntimeInput? input=null;string? refusal=null;byte exitOption=0;
                        var fence=projection.Fence;
                        var personal=projection.PersonalFence;
                        bool IsLateClearedReturn()
                        {
                            var own=projection.Run?.Members.SingleOrDefault(m=>m.Identity==identity);
                            if(own is {Life:LocalRaidSharedMemberLife.Ready or LocalRaidSharedMemberLife.Dead})return false;
                            return context.Session.Snapshot.Get<LocalRaidSharedTownRecovery>() is {} rec
                                &&rec.Identity==identity&&rec.RaidId==runtime.RaidId&&rec.RunId!=projection.Run?.RunId
                                &&runtime.Participation.ClearedRuns.Contains(new(runtime.Stage.Scope.PhaseGeneration,rec.RunId));
                        }
                        switch(packet.Opcode)
                        {
                            case 13:
                                LocalPartyPackets.ReadLeave(packet.Body);
                                await Reply(LocalPartyPackets.LeaveReply(false));
                                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                                    packet.Sequence,LocalServerNoticePackets.Announcement("攻坚进行中无法退出分队，如需离开攻坚队请使用退出攻坚队按钮。")),token);
                                await RecordRaw("SharedRaidPartyLeaveRejected","Shared runtime owns this roster and phase; use its runtime commands",runtime,projection.Run);
                                result=new("SharedRaidPartyLeaveRejected","Shared runtime owns this roster and phase; use its runtime commands");
                                break;
                            case 14:
                                LocalPartyPeerPackets.ReadKick(packet.Body);
                                await Reply(LocalPartyPeerPackets.KickReply(false));
                                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                                    packet.Sequence,LocalServerNoticePackets.Announcement("攻坚开始后无法调整或踢出分队成员。")),token);
                                await RecordRaw("SharedRaidPartyKickRejected","Party kick is unavailable during an active shared raid",runtime,projection.Run);
                                result=new("SharedRaidPartyKickRejected","Party kick is unavailable during an active shared raid");
                                break;
                            case 15:
                                uint selectedDungeon=LocalDungeonPackets.ReadSelector(packet.Body);
                                requestedDungeon=selectedDungeon;
                                input=new LocalRaidSharedSelectInput(runtime.RaidId,runtime.Generation,selectedDungeon,packet.Sequence);break;
                            case 16:
                                var enter=RequestParser.Enter(packet.Body);
                                requestedDungeon=enter.Dungeon;
                                bool supportedOptions=context.Client110Bridge?Client110DungeonModule.SupportedOptions110(enter):LocalDungeonPackets.SupportedOptions(enter);
                                if(fence is null||projection.Run is not {} selected||enter.Dungeon!=selected.Prepared.Dungeon
                                    ||enter.Difficulty!=selected.Prepared.Layout.Difficulty||enter.Field5!=selected.Prepared.Layout.ChallengeStage
                                    ||!supportedOptions||enter.QuestHint is not (0 or uint.MaxValue))
                                    refusal="Entry options do not match the current prepared shared dungeon";
                                else input=new LocalRaidSharedEnterInput(fence,packet.Sequence);
                                break;
                            case 37:
                                LocalDungeonPackets.ReadLoaded(packet.Body);
                                if(personal is not null)input=new LocalRaidSharedPersonalSceneInput(personal,LocalRaidSharedPersonalSceneAction.Loaded,0,packet.Sequence);
                                else if(fence is not null)input=new LocalRaidSharedLoadedInput(fence,packet.Sequence);break;
                            case 45:
                                if(context.Client110Bridge)
                                {
                                    var move110=Client110DungeonPackets.ReadMoveRoom(packet.Body);
                                    if(move110.Layer)refusal="This shared room has no declared alternate layer";
                                    else if(fence is not null)input=new LocalRaidSharedMoveInput(fence,move110.X,move110.Y,packet.Sequence);
                                }
                                else
                                {
                                    var move=LocalDungeonPackets.ReadMove(packet.Body);
                                    if(move.Layer)refusal="This shared room has no declared alternate layer";
                                    else if(fence is not null)input=new LocalRaidSharedMoveInput(fence,move.X,move.Y,packet.Sequence);
                                }
                                break;
                            case 39:
                                LocalDungeonDeathReport death;
                                ImmutableArray<byte> deathBody;
                                if(context.Client110Bridge)
                                {
                                    death=Client110DungeonPackets.ReadMonsterDeath(packet.Body);
                                    // Live 110CN clients append the 4B OpaqueTrailer in pre-send hook 0x4371d50 (already 74+14*n);
                                    // zero-extend only when a compact 70+14*n frame arrives without the trailer.
                                    if(!death.OpaqueTrailer.IsEmpty)
                                        deathBody=death.CompleteBody;
                                    else
                                    {
                                        byte[] canonical=new byte[death.CompleteBody.Length+4];
                                        death.CompleteBody.CopyTo(canonical);
                                        deathBody=canonical.ToImmutableArray();
                                    }
                                }
                                else
                                {
                                    death=LocalDungeonPackets.ReadDeathReport(packet.Body);
                                    deathBody=death.CompleteBody;
                                }
                                bool isLukeDestroyObj=personal is null&&fence is not null&&runtime.Stage.Scope.RaidType==1
                                    &&projection.Run is {Room:{} dRoom,Prepared:{} dPrep}
                                    &&dRoom.X==dPrep.Layout.BossX&&dRoom.Y==dPrep.Layout.BossY&&dRoom.Monsters.Length==0
                                    &&dPrep.Layout.RaidClearCondition is {DestroyObject:true};
                                if(personal is null&&fence is not null&&runtime.Stage.Scope is {RaidType:6,StageIndex:1}
                                    &&projection.Run?.Prepared is {} sirocoRun
                                    &&(LocalRaidSirocoModeSource.IsFinal(sirocoRun.Mode,sirocoRun.Dungeon)||sirocoRun.Dungeon is 100000411 or 100000412 or 100000413))
                                    input=new LocalRaidSharedSirocoTerminalInput(fence,death.ActorKey,new(death.ReportedOwnerKey,deathBody),packet.Sequence);
                                else if(isLukeDestroyObj&&fence is not null)
                                    input=new LocalRaidSharedMonsterDeathInput(fence,unchecked((ushort)death.ActorKey),packet.Sequence)
                                        {Report=new(death.ReportedOwnerKey,deathBody),RawActorKey=death.ActorKey,IsObjectDestroy=true};
                                else if(death.ActorKey>=ushort.MaxValue)
                                    refusal="The reported actor exceeds this static scene's native identity width";
                                else if(personal is not null)input=new LocalRaidSharedPersonalSceneInput(personal,LocalRaidSharedPersonalSceneAction.MonsterDeath,(ushort)death.ActorKey,packet.Sequence)
                                    {Report=new(death.ReportedOwnerKey,deathBody)};
                                else if(fence is not null)input=new LocalRaidSharedMonsterDeathInput(fence,(ushort)death.ActorKey,packet.Sequence)
                                    {Report=new(death.ReportedOwnerKey,deathBody)};
                                break;
                            case 40:
                                var died=context.Client110Bridge
                                    ?Client110DungeonPackets.ReadPlayerDeath(packet.Body)
                                    :LocalRevivalPackets.ReadDeath(packet.Body);
                                if(died.Related!=0&&died.Related!=identity.Uid)refusal="Player death cannot report another real member";
                                else if(personal is not null)input=new LocalRaidSharedPersonalSceneInput(personal,LocalRaidSharedPersonalSceneAction.PlayerDeath,0,packet.Sequence);
                                else if(fence is not null)input=new LocalRaidSharedPlayerDeathInput(fence,packet.Sequence);
                                break;
                            case 41:
                                ushort target=LocalRevivalPackets.ReadRevive(packet.Body);
                                if(target==0||fence is null||personal is not null)
                                    await Reply(context.Client110Bridge?Client110DungeonPackets.ReviveRejected():LocalRevivalPackets.Rejected());
                                else
                                {
                                    var revived=await owner.revival.ReviveAsync(identity,fence,target,token);
                                    bool acceptedRevival=revived.Result==LocalRaidSharedRuntimeStatus.Revived;
                                    if(acceptedRevival)await SynchronizeAsync(context.Session,token);
                                    await Reply(acceptedRevival
                                        ?(context.Client110Bridge?Client110DungeonPackets.ReviveAccepted(target):LocalRevivalPackets.Accepted(target))
                                        :(context.Client110Bridge?Client110DungeonPackets.ReviveRejected():LocalRevivalPackets.Rejected()));
                                    if(acceptedRevival&&target!=identity.Uid&&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} payerAssets)
                                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,packet.Sequence,
                                            context.Client110Bridge
                                                ?Client110DungeonPackets.ReviveCoinUpdate(checked((uint)payerAssets.Coin))
                                                :LocalRevivalPackets.Coin(checked((uint)payerAssets.Coin))),token);
                                    owner.delivery.Publish();result=await Record(revived);
                                }
                                result??=new("SharedRaidRevivalRejected");break;
                            case 42:
                                LocalEntryPackets.ReadEmptyRequest(packet.Body);
                                if(IsLateClearedReturn())
                                {
                                    await RecordRaw("SharedRaidReturnReplay",null,runtime,projection.Run);
                                    result=new("SharedRaidReturnReplay");
                                }
                                else if(fence is not null)input=new LocalRaidSharedReturnInput(fence,packet.Sequence);break;
                            case 132:
                                LocalEntryPackets.ReadEmptyRequest(packet.Body);
                                if(fence is not null)input=new LocalRaidSharedReturnInput(fence,packet.Sequence);break;
                            case 72:
                                var exit=context.Client110Bridge
                                    ?Client110DungeonPackets.ReadExit110(packet.Body)
                                    :LocalDungeonSettlementPackets.ReadExit(packet.Body);
                                exitOption=exit.Option;
                                if(exit is {Action:1 or 2,Option:2}&&LocalRaidSharedTownRecovery.RestoredOzmaPhaseOne(context.Session.Id,context.Session.Snapshot))
                                {
                                    await Reply(LocalDungeonSettlementPackets.Exit(exit.Action,exitOption));
                                    return new(exit.Action==2?"SharedRaidExitPreview":"SharedRaidRestoredPhaseReturn");
                                }
                                if(exit.Action is 1 or 2&&IsLateClearedReturn())
                                {
                                    await Reply(LocalDungeonSettlementPackets.Exit(exit.Action,exitOption));
                                    await RecordRaw("SharedRaidReturnReplay",null,runtime,projection.Run);
                                    result=new("SharedRaidReturnReplay");
                                    break;
                                }
                                if(exit is {Action:1 or 2,Option:1 or 2}&&projection.Run is {AreaTransition:true} transitionedRun
                                    &&transitionedRun.Members.Any(m=>m.Identity==identity&&m.Life==LocalRaidSharedMemberLife.Exited))
                                {
                                    await Reply(LocalDungeonSettlementPackets.Exit(exit.Action,exitOption));
                                    await RecordRaw("SharedRaidReturnReplay",null,runtime,projection.Run);
                                    result=new("SharedRaidReturnReplay");
                                    break;
                                }
                                bool ozmaRetreat=exit.Option==2&&projection.Run is
                                    {Entered:true,Cleared:false,Prepared:{RaidType:7,Mode:LocalRaidMode.Normal or LocalRaidMode.Guide}} ozmaRetreatRun
                                    &&ozmaRetreatRun.Members.Any(m=>m.Identity==identity
                                        &&m.Life is not (LocalRaidSharedMemberLife.Waiting or LocalRaidSharedMemberLife.Exited));
                                bool sirocoRetreat=exit.Option==2&&projection.Run is
                                    {Entered:true,Cleared:false,Prepared:{RaidType:6,Mode:LocalRaidMode.Normal or LocalRaidMode.Guide or LocalRaidMode.Hard}} sirocoRetreatRun
                                    &&sirocoRetreatRun.Members.Any(m=>m.Identity==identity
                                        &&m.Life is not (LocalRaidSharedMemberLife.Waiting or LocalRaidSharedMemberLife.Exited));
                                bool confirmedRetreat=ozmaRetreat||sirocoRetreat;
                                bool boardDungeonTransition=exit.Option==1&&projection.Run is {Entered:true} boardRun
                                    &&LocalRaidOzmaModeRules.SupportsBoardDungeonTransition(runtime.Reservation.Program,boardRun);
                                bool validExitTarget=fence is not null&&(projection.Run is {Cleared:true}||confirmedRetreat||boardDungeonTransition);
                                if(context.Client110Bridge&&exit.Action==2&&validExitTarget)
                                {
                                    await Reply(LocalDungeonSettlementPackets.Exit(2,exitOption));
                                    await RecordRaw("SharedRaidExitPreview",null,runtime,projection.Run);
                                    result=new("SharedRaidExitPreview");
                                    break;
                                }
                                if(exit.Action==1&&validExitTarget)
                                    input=new LocalRaidSharedReturnInput(fence!,packet.Sequence){ConfirmedRetreat=confirmedRetreat,AreaTransition=boardDungeonTransition};
                                else refusal="The shared raid exit requires an actual cleared run";
                                break;
                            case Client110BakalRaidPackets.DungeonDirectMoveOpcode:
                                if(context.Client110Bridge)
                                {
                                    var directReq=Client110BakalRaidPackets.ReadDungeonDirectMove(packet.Body);
                                    if(directReq.DungeonId>0)requestedDungeon=(uint)directReq.DungeonId;
                                    if(directReq.DungeonId<=0||fence is null||projection.Run is not {Entered:true} directBoardRun
                                        ||!LocalRaidOzmaModeRules.SupportsBoardDungeonTransition(runtime.Reservation.Program,directBoardRun,requestedDungeon))
                                    {
                                        await Reply(Client110BakalRaidPackets.Ack2061DirectMoveRejected(4));
                                        string dmReason="Direct-move requires an active board-transition raid dungeon";
                                        await RecordRaw("SharedRaidDirectMoveRejected",dmReason,runtime,projection.Run);
                                        result=new("SharedRaidDirectMoveRejected",dmReason);
                                        break;
                                    }
                                    bool publishDirectMove=false;
                                    LocalRaidSharedRuntimeOutcome entOutcome;
                                    LocalRaidSharedRun selectedDirectRun;
                                    bool clearedCombatBoardMove=directBoardRun.Cleared
                                        &&!LocalRaidOzmaModeRules.IsNormalAreaDungeon(runtime.Reservation.Program,directBoardRun);
                                    if(clearedCombatBoardMove)
                                    {
                                        var effect=await context.Session.SubmitAsync(new LocalRaidSharedForwardCommand(
                                            new LocalRaidSharedReturnInput(fence,packet.Sequence)
                                            {AreaTransition=true,ClearedBoardDestination=requestedDungeon}),token);
                                        entOutcome=(effect.Outcome as LocalRaidSharedForwardOutcome)?.Shared
                                            ??throw new ProtocolException("The shared raid owner omitted its cleared board move result");
                                        if(entOutcome.Result!=LocalRaidSharedRuntimeStatus.Entered||entOutcome.Run is not {} enteredBoardRun)
                                        {
                                            await Reply(Client110BakalRaidPackets.Ack2061DirectMoveRejected(4));
                                            await RecordRaw("SharedRaidDirectMoveRejected",entOutcome.Reason,runtime,directBoardRun);
                                            result=new("SharedRaidDirectMoveRejected",entOutcome.Reason);
                                            break;
                                        }
                                        selectedDirectRun=enteredBoardRun;
                                    }
                                    else
                                    {
                                        var retEffect=await context.Session.SubmitAsync(new LocalRaidSharedForwardCommand(
                                            new LocalRaidSharedReturnInput(fence,packet.Sequence){AreaTransition=true}),token);
                                        var retOutcome=(retEffect.Outcome as LocalRaidSharedForwardOutcome)?.Shared
                                            ??throw new ProtocolException("The shared raid owner omitted its direct-move return result");
                                        if(retOutcome.Result==LocalRaidSharedRuntimeStatus.Rejected)
                                        {
                                            await Reply(Client110BakalRaidPackets.Ack2061DirectMoveRejected(4));
                                            await RecordRaw("SharedRaidDirectMoveRejected",retOutcome.Reason,runtime,projection.Run);
                                            result=new("SharedRaidDirectMoveRejected",retOutcome.Reason);
                                            break;
                                        }
                                        publishDirectMove|=retOutcome.Changed;
                                        await SynchronizeAsync(context.Session,token);

                                        var selEffect=await context.Session.SubmitAsync(new LocalRaidSharedForwardCommand(
                                            new LocalRaidSharedSelectInput(runtime.RaidId,runtime.Generation,(uint)directReq.DungeonId,packet.Sequence)),token);
                                        var selOutcome=(selEffect.Outcome as LocalRaidSharedForwardOutcome)?.Shared
                                            ??throw new ProtocolException("The shared raid owner omitted its direct-move select result");
                                        if(selOutcome.Result==LocalRaidSharedRuntimeStatus.Rejected||selOutcome.Run is not {} pendingDirectRun)
                                        {
                                            if(publishDirectMove)owner.delivery.Publish();
                                            await Reply(Client110BakalRaidPackets.Ack2061DirectMoveRejected(4));
                                            await RecordRaw("SharedRaidDirectMoveRejected",selOutcome.Reason,runtime,selOutcome.Run);
                                            result=new("SharedRaidDirectMoveRejected",selOutcome.Reason);
                                            break;
                                        }
                                        selectedDirectRun=pendingDirectRun;
                                        publishDirectMove|=selOutcome.Changed;
                                        await SynchronizeAsync(context.Session,token);

                                        var enterProjection=context.Session.Snapshot.Get<LocalRaidSharedPlayerProjection>();
                                        if(enterProjection?.Fence is not {} directEnterFence)
                                        {
                                            if(publishDirectMove)owner.delivery.Publish();
                                            await Reply(Client110BakalRaidPackets.Ack2061DirectMoveRejected(4));
                                            await RecordRaw("SharedRaidDirectMoveRejected","Missing direct-move enter fence",runtime,selectedDirectRun);
                                            result=new("SharedRaidDirectMoveRejected","Missing direct-move enter fence");
                                            break;
                                        }
                                        var entEffect=await context.Session.SubmitAsync(new LocalRaidSharedForwardCommand(
                                            new LocalRaidSharedEnterInput(directEnterFence,packet.Sequence)),token);
                                        entOutcome=(entEffect.Outcome as LocalRaidSharedForwardOutcome)?.Shared
                                            ??throw new ProtocolException("The shared raid owner omitted its direct-move enter result");
                                        if(entOutcome.Result==LocalRaidSharedRuntimeStatus.Rejected)
                                        {
                                            if(publishDirectMove)owner.delivery.Publish();
                                            await Reply(Client110BakalRaidPackets.Ack2061DirectMoveRejected(4));
                                            await RecordRaw("SharedRaidDirectMoveRejected",entOutcome.Reason,runtime,selectedDirectRun);
                                            result=new("SharedRaidDirectMoveRejected",entOutcome.Reason);
                                            break;
                                        }
                                    }
                                    publishDirectMove|=entOutcome.Changed;
                                    await SynchronizeAsync(context.Session,token);

                                    await Reply(Client110BakalRaidPackets.Ack2061DirectMoveAccepted());
                                    if(selectedDirectRun.Members.Length>=2)
                                    {
                                        if(context.Players is {} players)
                                            foreach(var row in selectedDirectRun.Members)
                                            {
                                                if(row.Life==LocalRaidSharedMemberLife.Exited||!players.TryGet(row.Identity.Session,out var peerView)
                                                    ||peerView.Identity!=row.Identity||peerView.Account.Selected is not {} peerChar)continue;
                                                var peerActor=LocalEntryModule.View(peerChar);
                                                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,packet.Sequence,
                                                    LocalActorProjection.Mode0(context,peerView.Snapshot,peerActor)),token);
                                                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,packet.Sequence,
                                                    LocalActorProjection.TownMode1(context,peerView.Snapshot,row.Identity.OwnerGuid,peerActor)),token);
                                                if(row.Identity==identity
                                                    &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {} ownAcc
                                                    &&ownAcc.Selected is {} ownChar
                                                    &&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} ownAssets
                                                    &&ownAssets.BelongsTo(ownAcc))
                                                {
                                                    foreach(var (wornOpcode,wornBody) in Client110AssetsSkillsModule.BuildWornRestoreAfterMode1(
                                                        ownChar,ownAssets,petNames:context.PetNames))
                                                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,wornOpcode,packet.Sequence,wornBody),token);
                                                }
                                            }
                                        foreach(var row in selectedDirectRun.Members)
                                            if(row.Life!=LocalRaidSharedMemberLife.Exited)
                                                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,3,packet.Sequence,
                                                    LocalDungeonPackets.State(row.Identity.Uid)),token);
                                        byte hostSlot=selectedDirectRun.Members.SingleOrDefault(row=>row.Identity==selectedDirectRun.Leader)?.Slot??0;
                                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,26,packet.Sequence,
                                            LocalPartyP2pPackets.Host(hostSlot)),token);
                                    }
                                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,5,packet.Sequence,
                                        LocalDungeonPackets.Permissions([selectedDirectRun.Prepared.Dungeon])),token);
                                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,27,packet.Sequence,
                                        Client110DungeonPackets.DirectMoveN27(clearedCombatBoardMove
                                            ?Client110DungeonPackets.DirectMoveEnableMask
                                            :Client110DungeonPackets.DirectMoveKeepAllStateMask)),token);
                                    if(publishDirectMove)owner.delivery.Publish();
                                    result=await Record(entOutcome);
                                }
                                break;
                            case 117:
                                var confirmation=LocalDungeonSettlementPackets.ReadBossConfirmation(packet.Body);
                                bool deadObject=personal is null&&fence is not null&&projection.Run is {} bossRun
                                    &&(bossRun.DeadActors.Contains(confirmation.Actor)
                                        ||bossRun.SourceQualifiedTerminal is {} terminal&&unchecked((ushort)terminal.NativeIdentity)==confirmation.Actor
                                        ||bossRun.Cleared&&bossRun.Prepared.Layout.RaidClearCondition is {DestroyObject:true});
                                bool bossCleared=deadObject&&projection.Run!.Cleared;
                                bool objectConfirmed=deadObject||projection.CanAcknowledgePendingObject(
                                    owner.recruiting.Snapshot.Runtimes.GetValueOrDefault(runtime.RaidId),confirmation.Actor);
                                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,115,packet.Sequence,
                                    bossCleared?LocalDungeonSettlementPackets.BossConfirmed(confirmation.Actor)
                                        :objectConfirmed?LocalDungeonSettlementPackets.ObjectConfirmed(confirmation.Actor)
                                        :LocalDungeonSettlementPackets.ConfirmationRejected()),token);
                                if(context.Client110Bridge&&bossCleared)
                                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,31,packet.Sequence,
                                        Client110DungeonPackets.DungeonClearedNoticeN31()),token);
                                result=new(bossCleared?"SharedRaidBossConfirmed":objectConfirmed?"SharedRaidObjectConfirmed":"SharedRaidBossConfirmationRejected");
                                break;
                            case 654:
                                var symbol=LocalRaidPackets.ReadSymbol(packet.Body);
                                if(fence is not null)input=new LocalRaidSharedSourceSymbolInput(fence,symbol.KeyRaw,symbol.ValueRaw,symbol.ModeRaw,packet.Sequence);break;
                            case LocalRaidPackets.PreyTargetOpcode:
                                var preyTarget=LocalRaidPackets.ReadPreyTarget(packet.Body);
                                input=new LocalRaidSharedPreyTargetInput(runtime.RaidId,runtime.Generation,preyTarget.ActionRaw,preyTarget.PartySlotRaw,preyTarget.AreaKeyRaw,packet.Sequence);break;
                            // Dedicated raids never enter the ordinary drop/card owner.
                            case 43:case 46:case 69:case 70:case 71:case 1645:
                                refusal="The shared raid owns its completion and rewards";break;
                        }
                        if(input is not null)
                        {
                            var effect=await context.Session.SubmitAsync(new LocalRaidSharedForwardCommand(input),token);
                            var outcome=(effect.Outcome as LocalRaidSharedForwardOutcome)?.Shared
                                ??throw new ProtocolException("The shared raid owner omitted its input result");
                            bool accepted=outcome.Result!=LocalRaidSharedRuntimeStatus.Rejected;
                            // Refresh actual durable HP/assets before this player's following request.
                            await SynchronizeAsync(context.Session,token);
                            if(packet.Opcode is 15 or 16 or 37 or 45)
                                await Reply(accepted
                                    ?(packet.Opcode==16?(context.Client110Bridge?Client110DungeonPackets.EnterAccepted():LocalDungeonPackets.EntryAccepted(identity.Uid)):LocalEntryPackets.Ack())
                                    :packet.Opcode==16?(context.Client110Bridge?Client110DungeonPackets.EnterRejected(4):LocalDungeonPackets.EntryRejected())
                                    :packet.Opcode==45?[0,4,0]
                                    :LocalEntryPackets.Failure(4));
                            else if(packet.Opcode==72)
                                await Reply(accepted?LocalDungeonSettlementPackets.Exit(1,exitOption):[0,4,0,0]);
                            if(packet.Opcode==15&&accepted&&outcome.Run is {} selectedRun)
                            {
                                if(outcome.Result==LocalRaidSharedRuntimeStatus.Selected&&selectedRun.Members.Length>=2)
                                {
                                    if(context.Players is {} players)
                                        foreach(var row in selectedRun.Members)
                                        {
                                            if(row.Life==LocalRaidSharedMemberLife.Exited||!players.TryGet(row.Identity.Session,out var peerView)
                                                ||peerView.Identity!=row.Identity||peerView.Account.Selected is not {} peerChar)continue;
                                            var peerActor=LocalEntryModule.View(peerChar);
                                            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,packet.Sequence,
                                                LocalActorProjection.Mode0(context,peerView.Snapshot,peerActor)),token);
                                            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,packet.Sequence,
                                                LocalActorProjection.TownMode1(context,peerView.Snapshot,row.Identity.OwnerGuid,peerActor)),token);
                                            if(context.Client110Bridge&&row.Identity==identity
                                                &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {} ownAcc
                                                &&ownAcc.Selected is {} ownChar
                                                &&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} ownAssets
                                                &&ownAssets.BelongsTo(ownAcc))
                                            {
                                                foreach(var (wornOpcode,wornBody) in Client110AssetsSkillsModule.BuildWornRestoreAfterMode1(
                                                    ownChar,ownAssets,petNames:context.PetNames))
                                                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,wornOpcode,packet.Sequence,wornBody),token);
                                            }
                                        }
                                    foreach(var row in selectedRun.Members)
                                        if(row.Life!=LocalRaidSharedMemberLife.Exited)
                                            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,3,packet.Sequence,
                                                LocalDungeonPackets.State(row.Identity.Uid)),token);
                                    byte hostSlot=selectedRun.Members.SingleOrDefault(row=>row.Identity==selectedRun.Leader)?.Slot??0;
                                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,26,packet.Sequence,
                                        LocalPartyP2pPackets.Host(hostSlot)),token);
                                }
                                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,5,packet.Sequence,
                                    LocalDungeonPackets.Permissions([selectedRun.Prepared.Dungeon])),token);
                                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,27,packet.Sequence,
                                    context.Client110Bridge?Client110DungeonPackets.EmptyN27():LocalDungeonPackets.SelectorPreparation47()),token);
                            }
                            if(!accepted&&packet.Opcode is 15 or 16)
                            {
                                string? notice=outcome.Reason switch
                                {
                                    "A party member is still under source dungeon retry cooldown"=>"队伍中有成员处于该地下城的再次入场冷却时间内。",
                                    "A party member is still under Fiendwar death imprisonment"=>"队伍中有成员处于阵亡惩罚中，暂时无法进入战斗。",
                                    "Fiendwar leader is not positioned at the target or adjacent command area"=>"请先移动到目标区域或相邻的指挥所区域再进入战斗。",
                                    _=>null
                                };
                                if(notice is not null)
                                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                                        packet.Sequence,LocalServerNoticePackets.Announcement(notice)),token);
                            }
                            if(outcome.Changed)owner.delivery.Publish();
                            object? throneDetail=null;
                            if(projection.Run is {Prepared:{RaidType:7,Mode:LocalRaidMode.Guide,Dungeon:400001555},
                                Room.MapId:>=400004368 and <=400004370} throne)
                            {
                                if(input is LocalRaidSharedMonsterDeathInput hit)
                                {
                                    var monsters=LocalRaidOzmaModeRules.CurrentActors(throne);
                                    throneDetail=new
                                    {
                                        outcome.Reason,runtime.RaidId,runtime.Generation,throne.RunId,Dungeon=(uint?)throne.Prepared.Dungeon,
                                        Room=FormatRoom(throne.Room),Party=(byte?)throne.GroupNumber,UI="NOT_OBSERVED",
                                        throne.Room.MapId,throne.RoomGeneration,ReportedActor=hit.Actor,
                                        ReportedMonster=monsters.FirstOrDefault(row=>row.Actor==hit.Actor).Monster?.Code,
                                        Monsters=monsters.Select(row=>new {row.Actor,row.Monster.Code,row.Monster.NativeSpawnIndex,row.Monster.Dummy}),
                                        PatternHp=runtime.Stage.Symbols.GetValueOrDefault(302),FinalForm=runtime.Stage.Symbols.GetValueOrDefault(240),
                                        Deathless=runtime.Stage.Symbols.GetValueOrDefault(242),HuntBoss=throne.Prepared.Layout.RaidClearCondition?.Code,
                                        RunCleared=outcome.Run?.Cleared,PhaseCleared=outcome.Runtime?.Stage.Cleared
                                    };
                                }
                                else if(input is LocalRaidSharedSourceSymbolInput {Key:234} damage)
                                    throneDetail=new
                                    {
                                        outcome.Reason,runtime.RaidId,runtime.Generation,throne.RunId,Dungeon=(uint?)throne.Prepared.Dungeon,
                                        Room=FormatRoom(throne.Room),Party=(byte?)throne.GroupNumber,UI="NOT_OBSERVED",
                                        throne.Room.MapId,throne.RoomGeneration,ReportedDamage=damage.Value,
                                        PreviousDamage=runtime.Stage.Symbols.GetValueOrDefault(234),
                                        Damage=outcome.Runtime?.Stage.Symbols.GetValueOrDefault(234),
                                        PatternHp=outcome.Runtime?.Stage.Symbols.GetValueOrDefault(302)
                                    };
                            }
                            else if(projection.Run is {Prepared:{RaidType:6,Mode:LocalRaidMode.Guide,Dungeon:100000411},
                                Room.MapId:100001690} coffin
                                &&(input is LocalRaidSharedSirocoTerminalInput or LocalRaidSharedSourceSymbolInput {Key:227}))
                                throneDetail=new
                                {
                                    outcome.Reason,runtime.RaidId,runtime.Generation,coffin.RunId,Dungeon=(uint?)coffin.Prepared.Dungeon,
                                    Room=FormatRoom(coffin.Room),Party=(byte?)coffin.GroupNumber,UI="NOT_OBSERVED",
                                    coffin.Room.MapId,coffin.RoomGeneration,Form=runtime.Stage.Symbols.GetValueOrDefault(221),
                                    RemainingAtEntry=runtime.Stage.Symbols.GetValueOrDefault(226),
                                    ReportedIdentity=(input as LocalRaidSharedSirocoTerminalInput)?.NativeIdentity,
                                    ReportedDamage=(input as LocalRaidSharedSourceSymbolInput)?.Value,
                                    PreviousDamage=runtime.Stage.Symbols.GetValueOrDefault(227),
                                    ControllerPending=outcome.Run?.PendingSirocoTerminal is not null,
                                    PhaseCleared=outcome.Runtime?.Stage.Cleared
                                };
                            result=await Record(outcome,throneDetail);
                        }
                        else if(result is null&&(refusal is not null||packet.Opcode is 16 or 37 or 39 or 40 or 42 or 45 or 72 or 132 or 654))
                        {
                            if(packet.Opcode is 15 or 16 or 37 or 45)
                                await Reply(packet.Opcode==16
                                    ?(context.Client110Bridge?Client110DungeonPackets.EnterRejected(4):LocalDungeonPackets.EntryRejected())
                                    :packet.Opcode==45?[0,4,0]
                                    :LocalEntryPackets.Failure(4));
                            else if(packet.Opcode==72)
                                await Reply(context.Client110Bridge?Client110DungeonPackets.ExitRejected110(exitOption):[0,4,0,0]);
                            string reason=refusal??"No current shared room fence";
                            await RecordRaw("SharedRaidRejected",reason,runtime,projection.Run);
                            result=new("SharedRaidRejected",reason);
                        }
                    }
                    else if(projection?.Runtime is {Phase:LocalRaidSharedRuntimePhase.Ended}&&packet.Opcode==37)
                    {
                        // A real load completion can arrive after a source kick.
                        // Finish its ACK without reactivating the retired world.
                        LocalDungeonPackets.ReadLoaded(packet.Body);await Reply(LocalEntryPackets.Ack());
                        result=new("SharedRaidRetiredLoadAcknowledged");
                    }
                }
            }
            finally{gate.Release();}
            // Legacy handlers acquire their own projection gate. Never nest it.
            if(result is null&&inner is null&&packet.Opcode==LocalRaidPackets.PreyTargetOpcode)LocalRaidPackets.ReadPreyTarget(packet.Body);
            if(result is null&&inner is null&&packet.Opcode==14)
            {
                LocalPartyPeerPackets.ReadKick(packet.Body);
                await Reply(LocalPartyPeerPackets.KickReply(false));
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                    packet.Sequence,LocalServerNoticePackets.Announcement("当前攻坚队状态下无法踢出分队成员。")),token);
                return new("SharedRaidPartyKickRejected","Party kick is unavailable in the current raid state");
            }
            if(result is not null)return result;
            var innerResult=inner is null?new("RaidSymbolOutsideRuntime"):await inner.HandleAsync(packet,context,token);
            if(fiendwarTargetArea is {} targetArea&&innerResult.Outcome=="LocalEntryRaidAreaChanged")
                await HandleFiendwarAreaEnteredAsync(owner,context,packet.Sequence,fiendwarRaidId,fiendwarGeneration,targetArea,token);
            return innerResult;
            ValueTask Reply(byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,body),token);
            static string? FormatRoom(LocalDungeonRoom? room)=>room is null?null:$"{room.MapId}({room.X},{room.Y})";
            object BuildDetail(string? reason,LocalRaidSharedRuntime? detailRuntime,LocalRaidSharedRun? detailRun,LocalSharedRaidParty? detailParty)
            {
                var run=detailRun??logProjection?.Run;
                var room=logProjection?.PersonalScene is {Active:true} ps?ps.Room:run?.Room;
                uint? dungeon=detailRun?.Prepared.Dungeon??requestedDungeon??logProjection?.Run?.Prepared.Dungeon;
                byte? party=detailRun?.GroupNumber??logProjection?.Party?.GroupNumber??logProjection?.Run?.GroupNumber??detailParty?.GroupNumber
                    ??(logIdentity is {} id?logProjection?.Raid?.Members.SingleOrDefault(m=>m.Identity==id)?.GroupNumber:null);
                return new
                {
                    Reason=reason,
                    RaidId=detailRuntime?.RaidId??logProjection?.Runtime?.RaidId,
                    Generation=detailRuntime?.Generation??logProjection?.Runtime?.Generation,
                    RunId=detailRun?.RunId,
                    Dungeon=dungeon,
                    Room=FormatRoom(room),
                    Party=party,
                    UI="NOT_OBSERVED"
                };
            }
            ValueTask RecordRaw(string outcomeName,string? reason,LocalRaidSharedRuntime? detailRuntime,LocalRaidSharedRun? detailRun)
                =>context.RecordResultAsync(outcomeName,System.Text.Json.JsonSerializer.Serialize(BuildDetail(reason,detailRuntime,detailRun,null)));
            async ValueTask<RouteResult> Record(LocalRaidSharedRuntimeOutcome outcome,object? detail=null)
            {
                await context.RecordResultAsync("SharedRaid"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(
                    detail??BuildDetail(outcome.Reason,outcome.Runtime,outcome.Run,outcome.Party)));
                return new("SharedRaid"+outcome.Result,outcome.Reason);
            }
        }
    }
    private async ValueTask<RouteResult> CostsAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        byte kind=LocalRaidPackets.ReadEntryCost(packet.Body);
        var result=await context.Session.SubmitAsync(new LocalRaidSharedCostCommand(kind),token);
        var outcome=result.Outcome as LocalRaidOutcome??throw new ProtocolException("The shared stock owner omitted its read");
        bool accepted=outcome.Result==LocalRaidStatus.Costs;
        var rows=outcome.Costs.Select(row=>new LocalRaidCostRow(row.Member,row.Enough?(byte)1:(byte)0,
            checked((ushort)Math.Min((ulong)short.MaxValue,row.InventoryCount)))).ToArray();
        byte[]? body=accepted?LocalRaidPackets.Costs(rows):null;
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,650,packet.Sequence,
            accepted?LocalRaidPackets.Accepted():LocalRaidPackets.Rejected(0)),token);
        if(body is not null)await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,585,packet.Sequence,body),token);
        return new(accepted?"SharedRaidCosts":"SharedRaidCostsRejected",outcome.Reason);
    }
    private static async Task HandleFiendwarAreaEnteredAsync(LocalRaidSharedModule owner,RouteContext context,ushort sequence,
        Guid raidId,long generation,byte targetArea,CancellationToken token)
    {
        bool publish=false;
        var gate=LocalRevivalModule.ProjectionGate(context.Session);
        await gate.WaitAsync(token);
        try
        {
            if(!owner.recruiting.TryGetIdentity(context.Session.Id,out var identity))return;
            var moveEffect=await context.Session.SubmitAsync(new LocalRaidSharedForwardCommand(
                new LocalRaidSharedFiendwarMoveAreaInput(raidId,generation,targetArea,sequence)),token);
            if((moveEffect.Outcome as LocalRaidSharedForwardOutcome)?.Shared is not {} moveOutcome
                ||moveOutcome.Result==LocalRaidSharedRuntimeStatus.Rejected)return;
            publish|=moveOutcome.Changed;
            await SynchronizeAsync(context.Session,token);
            var projection=context.Session.Snapshot.Get<LocalRaidSharedPlayerProjection>();
            if(projection is not {Active:true,Runtime:{Phase:LocalRaidSharedRuntimePhase.Running,Stage.Scope.RaidType:2,Stage.Cleared:false} runtime})return;
            if(runtime.Mechanics.FiendwarDomain is not {} fwDom)return;
            var areaDef=FiendwarDomainPlanner.FindArea(runtime.Reservation.Program,targetArea);
            if(areaDef is null||areaDef.DungeonId<=0||FiendwarDomainPlanner.IsBossArea(areaDef))return;
            if(projection.Run is {Members:var runMembers}&&runMembers.Any(m=>m.Life!=LocalRaidSharedMemberLife.Exited))return;
            var leader=projection.Party?.Leader??projection.Raid?.Leader;
            if(leader!=identity)return;
            if(!FiendwarDomainPlanner.CanEnterAreaDungeon(runtime.Reservation.Program,runtime.Stage,fwDom,areaDef,out _,out _))return;
            var selectEffect=await context.Session.SubmitAsync(new LocalRaidSharedForwardCommand(
                new LocalRaidSharedSelectInput(runtime.RaidId,runtime.Generation,(uint)areaDef.DungeonId,sequence)),token);
            if((selectEffect.Outcome as LocalRaidSharedForwardOutcome)?.Shared is not {} selectOutcome
                ||selectOutcome.Result==LocalRaidSharedRuntimeStatus.Rejected)return;
            publish|=selectOutcome.Changed;
            await SynchronizeAsync(context.Session,token);
            projection=context.Session.Snapshot.Get<LocalRaidSharedPlayerProjection>();
            if(projection?.Fence is not {} enterFence)return;
            var enterEffect=await context.Session.SubmitAsync(new LocalRaidSharedForwardCommand(
                new LocalRaidSharedEnterInput(enterFence,sequence)),token);
            if((enterEffect.Outcome as LocalRaidSharedForwardOutcome)?.Shared is {} enterOutcome
                &&enterOutcome.Result!=LocalRaidSharedRuntimeStatus.Rejected)
            {
                publish|=enterOutcome.Changed;
                await SynchronizeAsync(context.Session,token);
            }
        }
        finally
        {
            gate.Release();
            if(publish)owner.delivery.Publish();
        }
    }
}
