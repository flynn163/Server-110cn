using System.Runtime.ExceptionServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

// This adapter owns only projection and bounded loading deadlines. The original
// party owner and player owners retain every gameplay fact.
public sealed class LocalPartyDungeonHost(LocalPartyWorld world,LocalPartyDungeonCoordinator coordinator) : IAsyncDisposable
{
    private sealed class Deadline(Guid run,long generation,GameSession leader,CancellationTokenSource cancellation)
    {
        public Guid Run {get;}=run;
        public long Generation {get;}=generation;
        public GameSession Leader {get;}=leader;
        public CancellationTokenSource Cancellation {get;}=cancellation;
        public Task Work {get;set;}=Task.CompletedTask;
    }
    private const string PartyRetreatNotice="需要队长带队撤退，请等待队长操作。";
    private const string AdvancedRetreatNotice="当前处于高级地下城队伍中，请由队长带队撤退或返回等候区（如需单独离开可使用退队功能）。";
    private readonly object _gate=new();
    private readonly Dictionary<Guid,Deadline> _deadlines=[];
    private readonly HashSet<Deadline> _work=[];
    private readonly CancellationTokenSource _stop=new();
    private Action<LocalPartyChange,RouteContext>? _partyPublisher;
    private Exception? _failure;
    private bool _disposed;

    internal void BindPartyPublisher(Action<LocalPartyChange,RouteContext> publishParty)=>_partyPublisher=publishParty;

    public async ValueTask<RouteResult?> HandleAsync(WirePacket packet,RouteContext source,CancellationToken token,Action<LocalPartyChange,RouteContext>? publishParty=null)
    {
        if(publishParty is not null)_partyPublisher??=publishParty;
        var identity=LocalPartyIdentity.CaptureSelection(source.Session,source.ChannelId);
        var roster=coordinator.ForSession(source.Session.Id)?.Roster??(identity is null?null:world.For(identity));
        var gate=roster is not null?LocalSessionProjectionGate.ForParty(roster.Generation):LocalSessionProjectionGate.For(source.Session);
        await gate.WaitAsync(token);
        try{return await HandleCoreAsync(packet,source,token,publishParty);}
        finally{gate.Release();}
    }

    private async ValueTask<RouteResult?> HandleCoreAsync(WirePacket packet,RouteContext source,CancellationToken token,Action<LocalPartyChange,RouteContext>? publishParty)
    {
        if(packet.Transport!=TransportKind.Game||packet.Class!=1)return null;
        bool active=coordinator.Contains(source.Session.Id);
        if(active&&packet.Opcode is 7 or 3)
        {
            await CloseCoreAsync(source,CancellationToken.None,publishParty);
            return null;
        }
        bool admission=packet.Opcode is 15 or 16&&(active||world.RequiresSharedAdmission(source.Session.Id));
        if(admission&&packet.Opcode==15&&await Client110DungeonModule.TryPrepareWeiyangSelectorAsync(packet,source,token) is {} reserved)
            return reserved;
        if(active&&packet.Opcode is 13 or 14&&coordinator.ForSession(source.Session.Id) is {} ordinary&&LocalOperationHopeAdmission.IsOrdinaryPartyRun(ordinary.Run))
        {
            uint form=packet.Opcode==13?LocalPartyPackets.ReadLeave(packet.Body):0;
            byte? kick=packet.Opcode==14?LocalPartyPeerPackets.ReadKick(packet.Body):null;
            var actor=LocalPartyIdentity.CaptureSelection(source.Session,source.ChannelId);
            var departure=form==0&&actor is not null?await coordinator.LeaveOrdinaryAsync(actor,kick,token)
                :new LocalPartyDungeonResult(false,"Rejected","Unsupported party leave form",ordinary.Roster,[]);
            try
            {
                byte[] ack=kick is null?LocalPartyPackets.LeaveReply(departure.Accepted):LocalPartyPeerPackets.KickReply(departure.Accepted);
                await source.SendAsync(Frame(1,packet.Opcode,packet.Sequence,ack),token);
            }
            finally
            {
                bool departurePublished=false;
                if(departure.PartyChange is {} changed&&publishParty is not null)
                {
                    publishParty(kick is not null?changed with {Status="Kicked"}:changed,source);
                    departurePublished=true;
                }
                await ProjectAsync(departure,source,packet,CancellationToken.None,partyChangePublished:departurePublished);
            }
            return new("LocalPartyDungeon"+departure.Status,departure.Reason);
        }
        byte? retreatExitOption=null;
        if(active&&source.Client110Bridge&&packet.Opcode==72&&coordinator.ForSession(source.Session.Id) is {} exitCohort)
        {
            LocalDungeonSettlementExit exit110;
            try {exit110=Client110DungeonPackets.ReadExit110(packet.Body);}
            catch(ProtocolException){return null;}
            bool isLeader=exitCohort.Roster.Leader==source.Session.Id;
            bool multiMember=exitCohort.Roster.Members.Length>1;
            bool semiRaid=LocalPartyDungeonCoordinator.IsClient110AdvancedSemiRaidDungeon(exitCohort.Run.Definition?.Id??0u);
            if(Client110DungeonModule.TryMatchUnsettledRetreat110(source.Session.Snapshot,exit110))
            {
                if(!isLeader&&multiMember&&semiRaid)
                {
                    await source.SendAsync(Frame(1,72,packet.Sequence,Client110DungeonPackets.ExitRejected110(exit110.Option)),token);
                    await source.SendAsync(Frame(0,488,0,LocalServerNoticePackets.Announcement(AdvancedRetreatNotice)),token);
                    return new("LocalPartyDungeonExitDenied","Non-leader cannot retreat the whole semi-raid party");
                }
                retreatExitOption=exit110.Option;
            }
            else if(!isLeader&&multiMember)
            {
                if(exit110.Action==2)
                {
                    if(exit110.Option is 0 or 1)
                    {
                        await source.SendAsync(Frame(1,72,packet.Sequence,Client110DungeonPackets.ExitRejected110(exit110.Option)),token);
                        return new("LocalPartyDungeonChoiceDenied","Only the current leader can rechallenge or select another dungeon");
                    }
                    return null;
                }
                if(exit110.Option is 0 or 1)
                {
                    await source.SendAsync(Frame(1,72,packet.Sequence,Client110DungeonPackets.ExitRejected110(exit110.Option)),token);
                    await source.SendAsync(Frame(0,488,0,LocalServerNoticePackets.Announcement("只有队长可以选择再次挑战或切换地下城。")),token);
                    return new("LocalPartyDungeonExitDenied","Only the current leader can rechallenge or select another dungeon");
                }
                if(!semiRaid&&LocalOperationHopeAdmission.IsOrdinaryPartyRun(exitCohort.Run))
                {
                    var actor=LocalPartyIdentity.CaptureSelection(source.Session,source.ChannelId);
                    var departure=actor is not null?await coordinator.LeaveOrdinaryAsync(actor,null,token)
                        :new LocalPartyDungeonResult(false,"Rejected","No active ordinary party selection",exitCohort.Roster,[]);
                    if(!departure.Accepted)
                    {
                        await source.SendAsync(Frame(1,72,packet.Sequence,Client110DungeonPackets.ExitRejected110(exit110.Option)),token);
                        return new("LocalPartyDungeon"+departure.Status,departure.Reason);
                    }
                    var publisher=publishParty??_partyPublisher;
                    bool departurePublished=false;
                    if(departure.PartyChange is {} changed&&publisher is not null)
                    {
                        publisher(changed,source);
                        departurePublished=true;
                    }
                    await ProjectAsync(departure,source,packet,CancellationToken.None,partyChangePublished:departurePublished,exitOption:exit110.Option);
                    return new("LocalPartyDungeon"+departure.Status,departure.Reason);
                }
                await source.SendAsync(Frame(1,72,packet.Sequence,Client110DungeonPackets.ExitRejected110(exit110.Option)),token);
                await source.SendAsync(Frame(0,488,0,LocalServerNoticePackets.Announcement("请由队长带队返回城镇（如需单独离开可使用退队功能）。")),token);
                return new("LocalPartyDungeonExitDenied","Only the current leader can return the whole special party to town");
            }
        }
        LocalWeiyangDungeonCommand? compass=null;
        if(packet.Opcode==LocalWeiyangPackets.DungeonCommand&&(active||world.RequiresSharedAdmission(source.Session.Id)))
        {
            try
            {
                var entry=LocalWeiyangPackets.ReadDungeon(packet.Body);
                if(entry.Operation==2)compass=new(packet.Sequence,entry.Operation,entry.CompassSlot,entry.Body);
            }
            catch(ProtocolException){return null;} // The native handler projects the malformed-request response.
        }
        if(compass is null&&retreatExitOption is null&&!admission&&!(active&&packet.Opcode is 37 or 45 or 191 or 42 or 132))return null;
        var identity=LocalPartyIdentity.CaptureSelection(source.Session,source.ChannelId);
        if(identity is null)throw new LocalEntryLeaseException();
        SessionCommand command=(SessionCommand?)compass??(retreatExitOption is not null
            ?new LocalDungeonReturnCommand {Client110Native=true}
            :packet.Opcode switch
            {
                15=>new LocalDungeonSelectCommand(LocalDungeonPackets.ReadSelector(packet.Body)),
                16=>Enter(packet.Body,source.Client110Bridge),
                37=>Loaded(packet.Body),
                45=>Move(packet,source.Client110Bridge),
                191=>Control(packet.Body),
                132=>Return(packet.Body,true),
                42 when source.SharedMovieReturn is {} movie=>movie,
                _=>Return(packet.Body,false,source.Client110Bridge)
            });
        if(packet.Opcode==45&&source.Client110Bridge&&coordinator.ForSession(source.Session.Id) is {} moveCohort)
        {
            foreach(var member in moveCohort.Roster.Members)
            {
                if(Find(source,member.Identity) is {Client110Bridge:true} peer)
                    await Client110AvatarAutoPickup.SweepBeforeRoomMoveLockedAsync(peer,token,coordinator);
            }
        }
        bool releaseGiveUpLock=packet.Opcode==42
            &&source.Session.Snapshot.Get<LocalDungeonState>() is
                {Phase:LocalDungeonPhase.Ready or LocalDungeonPhase.Loading,DungeonCleared:false,RunId:var giveUpRun}
            &&giveUpRun!=Guid.Empty;
        var result=await coordinator.ExecuteAsync(identity,command,token);
        // Every member's committed projection is queued independently. Failure
        // of the requester cannot suppress a healthy follower's entry/return.
        var failedMember=!result.Accepted&&command is LocalDungeonEnterCommand or LocalDungeonSelectCommand
            ?result.Members.FirstOrDefault(member=>member.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.Rejected}):null;
        var rejected=failedMember?.Outcome as LocalDungeonOutcome;
        bool entryCostRefused=rejected is {Rejection:LocalDungeonRejection.WisdomTicketUnavailable}
            &&command is LocalDungeonEnterCommand;
        bool memberRequirement=rejected?.Rejection is LocalDungeonRejection.FatigueUnavailable or LocalDungeonRejection.LevelTooLow
            or LocalDungeonRejection.Client110FameUnavailable or LocalDungeonRejection.Client110DifficultyLocked
            or LocalDungeonRejection.OperationHopeCountUnavailable or LocalDungeonRejection.OperationHopeCountInvalid;
        bool publishedByParty=false;
        if(result.PartyChange is {} change&&publishParty is not null)
        {
            publishParty(change,source);
            publishedByParty=true;
        }
        if(!entryCostRefused&&!memberRequirement)await ProjectAsync(result,source,packet,CancellationToken.None,partyChangePublished:publishedByParty,exitOption:retreatExitOption,releaseGiveUpLock:releaseGiveUpLock);
        if(!result.Accepted)
        {
            byte[] body=packet.Opcode switch
            {
                1782=>LocalWeiyangPackets.Rejected(),16=>EntryFailure(result,source.Client110Bridge),
                15=>source.Client110Bridge?Client110DungeonPackets.SelectRejected(4):LocalEntryPackets.Failure(4),
                72 when retreatExitOption is {} opt=>Client110DungeonPackets.ExitRejected110(opt),
                45=>[0,4,0],_=>[]
            };
            var frames=new List<byte[]>();
            if(body.Length!=0)frames.Add(Frame(1,packet.Opcode,packet.Sequence,body));
            string name=rejected?.Account.Selected?.Name??"队员";
            string? notReadyMemberNotice=null;
            byte? notReadySlot=null;
            string message;
            if(TryParseMemberReason(result.Reason,"MemberNotAtEntrance:",out byte missingSlot,out string missingName))
            {
                notReadySlot=missingSlot;
                message=$"{missingName} 尚未到达当前地下城入口区域，请集合后再进图。";
                notReadyMemberNotice="队长正在尝试进入地下城，请尽快前往当前地下城入口区域集合。";
            }
            else if(TryParseMemberReason(result.Reason,"MemberBusy:",out byte busySlot,out string busyName))
            {
                notReadySlot=busySlot;
                message=$"{busyName} 当前正处于城镇恢复或其他界面中，请稍后再试。";
                notReadyMemberNotice="队长正在尝试进入地下城，请结束当前界面后准备进图。";
            }
            else
            {
                message=rejected?.Rejection switch
                {
                    LocalDungeonRejection.FatigueUnavailable=>$"{name} 的疲劳值不足，队伍无法进入该地下城。",
                    LocalDungeonRejection.LevelTooLow when rejected.RequiredEntryLevel is {} minimum=>$"{name} 的等级不足，进入该地下城需要达到{minimum}级。",
                    LocalDungeonRejection.LevelTooLow=>$"{name} 的等级不足，队伍无法进入该地下城。",
                    LocalDungeonRejection.Client110FameUnavailable=>$"{name} 的名望不足，当前难度需要冒险家名望 {rejected.RequiredFame:N0}。",
                    LocalDungeonRejection.Client110DifficultyLocked=>$"{name} 尚未解锁当前难度，请先通关前置难度。",
                    LocalDungeonRejection.OperationHopeCountUnavailable=>$"{name} 的代号：希望当日或本周入场次数已用完。",
                    LocalDungeonRejection.OperationHopeCountInvalid=>$"{name} 的代号：希望入场记录暂时无法校验。",
                    _ when result.Status=="AwaitingPartyRevival"=>"倒地后仍可随队过房。全队倒地且复活倒计时结束后，队伍才会一起回城。",
                    _ when result.Status=="ExitDenied"=>PartyRetreatNotice,
                    _ when result.Status=="MovieReturnDenied"=>"副本阶段已变化，本次过场已失效。",
                    _ when result.Status=="SelectorCancelDenied"=>"只有队长可以在选图时取消本次地下城选择。",
                    _ when compass is not null=>"未央入场失败，请确认队长持有组队司南，且全员已到入口并满足本阶玉荣力、任务和疲劳要求。",
                    _=>"当前无法共同进入或切换副本，请确认队长权限、全员位置、入场资格和网络连接。"
                };
            }
            if(notReadySlot is {} targetSlot&&notReadyMemberNotice is not null
                &&result.Roster?.Members.FirstOrDefault(m=>m.Slot==targetSlot) is {} targetMember
                &&targetMember.Identity!=identity&&Find(source,targetMember.Identity) is {} targetPeer)
            {
                Queue(targetPeer,[Frame(0,488,0,LocalServerNoticePackets.Announcement(notReadyMemberNotice))],()=>targetMember.Identity.IsCurrent(false));
            }
            if(entryCostRefused&&rejected?.Rejection==LocalDungeonRejection.WisdomTicketUnavailable&&failedMember is not null)
            {
                message=!string.IsNullOrWhiteSpace(rejected.EntryCostMessage)
                    ?$"{name} 的{rejected.EntryCostMessage}"
                    :$"{name} 的入场材料不足。进入智慧的引导需要{rejected.RequiredEntryTickets}个时间引导石或有效通行证。";
                if(failedMember.Identity!=identity&&Find(source,failedMember.Identity) is {} peer)
                    Queue(peer,[Frame(0,488,0,LocalServerNoticePackets.Announcement(message))],()=>failedMember.Identity.IsCurrent(false));
            }
            frames.Add(Frame(0,488,0,LocalServerNoticePackets.Announcement(message)));
            Queue(source,frames,()=>identity.IsCurrent(false));
        }
        await source.RecordResultAsync("LocalPartyDungeon"+result.Status,result.Reason);
        return new("LocalPartyDungeon"+result.Status,result.Reason);
    }

    internal bool HasActiveCohort(Guid partyGeneration)=>coordinator.HasCohort(partyGeneration);

    internal async ValueTask<(bool Accepted,string? Reason)> TryRejoinOrdinaryDungeonAsync(
        LocalPartyIdentity rejoining,
        ushort partyId,
        Guid expectedGeneration,
        byte preferredSlot,
        Guid expectedRunId,
        Guid originalFactOwner,
        long originalFactEpoch,
        System.Collections.Immutable.ImmutableDictionary<uint,LocalDungeonGroundDrop> originalGroundDrops,
        RouteContext source,
        ushort sequence,
        Action<LocalPartyChange,RouteContext> publishPartyToActivePeers,
        Action<LocalPartyRoster,RouteContext,LocalPartyIdentity> sendFullRosterToRejoiner,
        CancellationToken token)
    {
        var gate=LocalSessionProjectionGate.ForParty(expectedGeneration);
        await gate.WaitAsync(token);
        try
        {
            var result=await coordinator.RejoinOrdinaryAsync(
                rejoining,partyId,expectedGeneration,preferredSlot,expectedRunId,originalFactOwner,originalFactEpoch,originalGroundDrops,token);
            if(!result.Accepted||result.Roster is not {} afterRoster)
                return (false,result.Reason);

            // 1) 先向重连者本人回 1B ACK1646([1]) 与完整名册/端点表
            await source.SendAsync(Frame(1,Client110PartyPackets.RejoinPartyOpcode,sequence,Client110PartyPackets.RejoinPartyAccepted110()),token);
            sendFullRosterToRejoiner(afterRoster,source,rejoining);

            // 2) 向已在副本内的老队友发送增量加人序列（Mode0 + PeerMode1 + N11 + N9(kind=2) + N26 + N3 + N153）
            if(result.PartyChange is {} changed)
                publishPartyToActivePeers(changed,source);

            // 3) 向重连者下发队友 PeerMode1 + N3 + N26 + 44B N27（将客户端从城镇 GameState=1 切换至副本 GameState=2），紧接 EntryResumed (N28 + N29 + N3)
            var rejoinFrames=new List<byte[]>();
            var capture=source with
            {
                SendAsync=(bytes,_)=>{rejoinFrames.Add(bytes);return ValueTask.CompletedTask;},
                RecordResultAsync=(_,_)=>ValueTask.CompletedTask
            };
            var ctx110=Client110DungeonModule.WithBridgeFlag(capture);
            foreach(var entry in afterRoster.Members)
            {
                var peer=Find(source,entry.Identity);
                var character=peer?.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
                if(peer is null||character is null)continue;
                var view=LocalEntryModule.View(character);
                await ctx110.SendAsync(Frame(0,2,0,LocalActorProjection.Client110Mode0(ctx110,peer.Session.Snapshot,view)),token);
                if(peer.Session!=source.Session)
                    await ctx110.SendAsync(Frame(0,2,0,LocalActorProjection.Client110PeerMode1(ctx110,peer.Session.Snapshot,peer.Session.Id,view)),token);
            }
            foreach(var member in afterRoster.Members)
                await ctx110.SendAsync(Frame(0,3,0,LocalDungeonPackets.State(member.Identity.Character)),token);
            byte hostSlot=afterRoster.Members.Single(m=>m.Identity.Session.Id==afterRoster.Leader).Slot;
            await ctx110.SendAsync(Frame(0,26,0,LocalPartyP2pPackets.Host(hostSlot,afterRoster.Settings.Client110UnknownForest)),token);
            await ctx110.SendAsync(Frame(0,27,0,Client110DungeonPackets.EmptyN27()),token);

            if(result.Members.FirstOrDefault(m=>m.Identity==rejoining)?.Outcome is LocalDungeonOutcome resumed)
            {
                var synthetic=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,Client110PartyPackets.RejoinPartyOpcode,0,false,[],[]);
                await SendClient110DungeonAsync(synthetic,resumed,capture,0,isRequester:false,partyChanged:true,afterRoster,source,token);
            }
            Queue(source,rejoinFrames,()=>rejoining.IsCurrent(false)&&coordinator.For(rejoining)?.Run.RunId==expectedRunId);
            return (true,null);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task CloseAsync(RouteContext source,CancellationToken token,Action<LocalPartyChange,RouteContext>? publishParty=null)
    {
        var identity=LocalPartyIdentity.CaptureSelection(source.Session,source.ChannelId);
        var roster=coordinator.ForSession(source.Session.Id)?.Roster??(identity is null?null:world.For(identity));
        var gate=roster is not null?LocalSessionProjectionGate.ForParty(roster.Generation):LocalSessionProjectionGate.For(source.Session);
        await gate.WaitAsync(token);
        try{await CloseCoreAsync(source,token,publishParty);}
        finally{gate.Release();}
    }
    private async Task CloseCoreAsync(RouteContext source,CancellationToken token,Action<LocalPartyChange,RouteContext>? publishParty)
    {
        var result=await coordinator.CloseAsync(source.Session.Id,token);
        bool publishedByParty=false;
        if(result.PartyChange is {} change&&publishParty is not null)
        {
            publishParty(change,source);
            publishedByParty=true;
        }
        await ProjectAsync(result,source,null,CancellationToken.None,partyChangePublished:publishedByParty);
    }

    private async Task ProjectAsync(LocalPartyDungeonResult result,RouteContext source,WirePacket? request,CancellationToken token,bool partyChangePublished=false,byte? exitOption=null,bool releaseGiveUpLock=false)
    {
        if(result.PartyChange?.Roster is {} remaining)
        {
            byte hostSlot=remaining.Members.Single(m=>m.Identity.Session.Id==remaining.Leader).Slot;
            foreach(var member in remaining.Members)
                if(Find(source,member.Identity) is {} recipient&&!(partyChangePublished&&recipient.Client110Bridge))
                    Queue(recipient,[Frame(0,26,0,LocalPartyP2pPackets.Host(hostSlot,remaining.Settings.Client110UnknownForest))],()=>
                        member.Identity.IsCurrent(false)&&world.For(member.Identity) is {} live&&live.Generation==remaining.Generation&&live.Version==remaining.Version);
        }
        foreach(var member in result.Members)
        {
            var recipient=Find(source,member.Identity);
            if(recipient is null)continue;
            var frames=new List<byte[]>();
            var capture=recipient with
            {
                SendAsync=(bytes,_)=>{frames.Add(bytes);return ValueTask.CompletedTask;},
                RecordResultAsync=(_,_)=>ValueTask.CompletedTask
            };
            ushort sequence=recipient.Session==source.Session?request?.Sequence??0:(ushort)0;
            LocalPartyDungeonCohort? cohort=coordinator.For(member.Identity);
            if(member.Outcome is LocalWeiyangDungeonOutcome admission)
            {
                if(request is null||cohort is null)continue;
                bool payer=cohort.Roster.Leader==member.Identity.Session.Id;
                if(admission.Result==LocalWeiyangDungeonStatus.Admitted)
                    await LocalWeiyangModule.ProjectAdmissionAsync(request with {Sequence=sequence},admission,capture,payer,cohort.Roster,token);
                else if(admission.Result==LocalWeiyangDungeonStatus.Replayed&&payer)
                    frames.Add(Frame(1,1782,sequence,LocalWeiyangPackets.DungeonAcknowledged(0,2,-1)));
                Queue(recipient,frames,()=>member.Identity.IsCurrent(false)&&coordinator.For(member.Identity)?.Run.RunId==admission.Run.RunId);
            }
            else if(member.Outcome is LocalDungeonOutcome dungeon)
            {
                if(dungeon.Result==LocalDungeonStatus.SelectorAcknowledged&&recipient.Session!=source.Session)
                {
                    if(dungeon.RequiredEntryTickets>0)
                        Queue(recipient,[Frame(0,488,0,LocalDungeonFlow.WisdomTicketNotice(dungeon.RequiredEntryTickets))],()=>member.Identity.IsCurrent(false));
                    continue;
                }
                var packet=result.PartyChange is not null&&dungeon.Result==LocalDungeonStatus.Loaded
                    ?new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,37,0,false,[],[])
                    :request is null?throw new InvalidDataException("Dungeon projection requires its initiating request")
                    :request with {Sequence=sequence};
                if(recipient.Client110Bridge)
                {
                    await SendClient110DungeonAsync(packet,dungeon,capture,sequence,recipient.Session==source.Session,
                        result.PartyChange is not null,result.Roster,source,token);
                }
                else
                {
                    if(dungeon.Result==LocalDungeonStatus.EntryStarted)
                        await LocalDungeonFlow.SendSharedEntryAsync(dungeon,capture,sequence,recipient.Session==source.Session,token);
                    else
                        await LocalDungeonFlow.SendAsync(packet,dungeon,capture,token);
                    if(dungeon.Result==LocalDungeonStatus.Loaded&&(result.PartyChange is not null||recipient.Session!=source.Session))
                        frames.RemoveAll(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient) is {Class:1,Opcode:37});
                    if(dungeon.Result==LocalDungeonStatus.SelectorOpened&&result.Roster is {} roster)
                    {
                        var actors=new List<byte[]>();
                        foreach(var entry in roster.Members)
                        {
                            var peer=Find(source,entry.Identity)??throw new InvalidDataException("Shared selector lost an actual participant");
                            var character=peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected
                                ??throw new InvalidDataException("Shared selector participant has no character");
                            var view=LocalEntryModule.View(character);
                            actors.Add(Frame(0,2,sequence,LocalActorProjection.Mode0(peer,view)));
                            actors.Add(Frame(0,2,sequence,LocalActorProjection.Mode1(peer,view,true)));
                        }
                        frames.InsertRange(0,actors);
                        // N27 changes the native scene. Bind the actual host and
                        // member selection states before that transition.
                        int index=frames.FindIndex(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient).Opcode==27);
                        if(index<0)throw new InvalidDataException("Shared selector has no native preparation");
                        var prefix=roster.Members.Select(m=>Frame(0,3,sequence,LocalDungeonPackets.State(m.Identity.Character))).ToList();
                        prefix.Add(Frame(0,26,sequence,LocalPartyP2pPackets.Host(roster.Members.Single(m=>m.Identity.Session.Id==roster.Leader).Slot,roster.Settings.Client110UnknownForest)));
                        frames.InsertRange(index,prefix);
                    }
                }
                if(cohort is null)continue;
                var expected=cohort;
                bool selector=dungeon.Result==LocalDungeonStatus.SelectorOpened;
                Queue(recipient,frames,()=>member.Identity.IsCurrent(false)&&coordinator.For(member.Identity) is {} current
                    &&current.Roster.Generation==expected.Roster.Generation&&(current.Roster.Version==expected.Roster.Version
                        ||!selector&&LocalOperationHopeAdmission.IsOrdinaryPartyRun(current.Run)&&current.Roster.Members.All(expected.Roster.Members.Contains))
                    &&(selector||current.Run.RunId==expected.Run.RunId&&current.RoomGeneration==expected.RoomGeneration));
            }
            else if(member.Outcome is LocalRevivalOutcome returned)
            {
                ushort memberOpcode=recipient.Session==source.Session?(request?.Opcode??42):(ushort)42;
                if(recipient.Client110Bridge)
                {
                    await SendClient110RevivalAsync(returned,capture,sequence,memberOpcode,token,exitOption,
                        releaseGiveUpLock&&recipient.Session==source.Session);
                    if(returned.Result==LocalRevivalStatus.Returned&&memberOpcode==72)
                        await Client110DungeonModule.ProjectSpecialRewards110Async(capture,sequence,token);
                }
                else
                    await LocalRevivalModule.SendAsync(returned,capture,sequence,memberOpcode,token);
                var recovery=returned.Recovery;
                Queue(recipient,frames,()=>member.Identity.IsCurrent(false)
                    &&recipient.Session.Snapshot.Get<LocalTownRecovery>()==recovery);
            }
        }
        if(result.Roster is {} party)
        {
            var current=party.Members.Select(m=>coordinator.For(m.Identity)).FirstOrDefault(c=>c is not null);
            if(current?.Run.Phase==LocalDungeonPhase.Loading)Schedule(current,source);
            else Cancel(party.Generation);
            if(request?.Opcode==37&&current?.Run is {Phase:LocalDungeonPhase.Ready,WeiyangEntry:not null,DungeonCleared:true})
                await DrainWeiyangAsync(coordinator,current,source,token);
        }
    }

    // Called while holding the leader's projection gate. The original sender and
    // sequence of each queued C117/C46 belong to that member, including after a room reload.
    internal static async Task DrainWeiyangAsync(LocalPartyDungeonCoordinator coordinator,LocalPartyDungeonCohort cohort,
        RouteContext source,CancellationToken token)
    {
        foreach(var member in cohort.Roster.Members)
        {
            var recipient=Find(source,member.Identity);
            if(recipient is null||recipient.Session.Snapshot.Get<LocalDungeonPendingConfirmationState>() is not {} pending
                ||pending.RunId!=cohort.Run.RunId)continue;
            var frames=new List<byte[]>();
            var capture=recipient with {SendAsync=(bytes,_)=>{frames.Add(bytes);return ValueTask.CompletedTask;}};
            async ValueTask<LocalDungeonSettlementOutcome?> Submit(SessionCommand command)
            {
                var result=await coordinator.ExecuteAsync(member.Identity,command,token);
                return result.Accepted?result.Members.Single(m=>m.Identity==member.Identity).Outcome as LocalDungeonSettlementOutcome:null;
            }
            if(recipient.Client110Bridge)
                await DrainWeiyangClient110Async(capture,token,Submit);
            else
                await LocalDungeonCombatModule.TryWeiyangSettlementAfterLoadAsync(capture,token,Submit);
            Queue(recipient,frames,()=>CanDeliverWeiyangResult(member.Identity,cohort.Run.RunId));
        }
    }

    // The result batch precedes the return batch on each member's send queue.
    // Another member may confirm exit before the queued result reaches this socket.
    internal static bool CanDeliverWeiyangResult(LocalPartyIdentity identity,Guid runId)
    {
        if(!identity.IsCurrent(false))return false;
        var snapshot=identity.Session.Snapshot;
        var run=snapshot.Get<LocalDungeonState>();
        return run?.RunId==runId||run is {Phase:LocalDungeonPhase.Idle}
            &&snapshot.Get<LocalAccountSnapshot>() is {} account
            &&snapshot.Get<LocalDungeonSettlementState>() is {ResultSent:true} last&&last.RunId==runId
            &&(last.WeiyangExit&&last.Exited(account,run)
                ||snapshot.Get<LocalTownRecovery>() is {SelectorOnly:false} recovery&&recovery.RunId==runId&&recovery.Current(account));
    }

    internal void ScheduleCurrentLoading(RouteContext source,Guid runId)
    {
        if(coordinator.ForSession(source.Session.Id) is {Run:{Phase:LocalDungeonPhase.Loading,RunId:var current}} cohort
            &&current==runId)
            Schedule(cohort,source);
    }

    private void Schedule(LocalPartyDungeonCohort cohort,RouteContext source)
    {
        lock(_gate)
        {
            if(_disposed)return;
            if(_deadlines.TryGetValue(cohort.Roster.Generation,out var old))
            {
                if(old.Run==cohort.Run.RunId&&old.Generation==cohort.RoomGeneration)return;
                old.Cancellation.Cancel();
            }
            var deadline=new Deadline(cohort.Run.RunId,cohort.RoomGeneration,
                cohort.Roster.Members.Single(m=>m.Identity.Session.Id==cohort.Roster.Leader).Identity.Session,
                CancellationTokenSource.CreateLinkedTokenSource(_stop.Token));
            _deadlines[cohort.Roster.Generation]=deadline;
            _work.Add(deadline);
            deadline.Work=ExpireAsync(cohort.Roster.Generation,deadline,source);
        }
    }
    private async Task ExpireAsync(Guid party,Deadline deadline,RouteContext source)
    {
        try
        {
            await Task.Delay(LocalPartyDungeonCoordinator.LoadingTimeout,deadline.Cancellation.Token);
            var gate=LocalSessionProjectionGate.ForParty(party);
            await gate.WaitAsync(deadline.Cancellation.Token);
            try
            {
                var result=await coordinator.ExpireAsync(deadline.Run,deadline.Generation,deadline.Cancellation.Token);
                bool publishedByParty=false;
                if(result.PartyChange is {} changed&&_partyPublisher is {} publish)
                {
                    publish(changed,source);
                    publishedByParty=true;
                }
                await ProjectAsync(result,source,null,CancellationToken.None,partyChangePublished:publishedByParty);
                if(result.Status=="LoadingSlowMemberEvicted")
                {
                    byte[] evictedNotice=Frame(0,488,0,LocalServerNoticePackets.Announcement("加载地下城超时，已自动退出队伍返回城镇。"));
                    foreach(var departed in result.Members.Where(m=>m.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned}))
                        if(Find(source,departed.Identity) is {} slowPeer)
                            Queue(slowPeer,[evictedNotice],()=>departed.Identity.IsCurrent(false));
                    if(result.Roster is {} survivingRoster)
                    {
                        byte[] continueNotice=Frame(0,488,0,LocalServerNoticePackets.Announcement("有队员加载地下城超时已自动离队，副本继续进行。"));
                        foreach(var survivor in survivingRoster.Members)
                            if(Find(source,survivor.Identity) is {} fastPeer)
                                Queue(fastPeer,[continueNotice],()=>survivor.Identity.IsCurrent(false));
                    }
                }
                else if(result.Status=="LoadingExpired"&&result.Roster is {} expiredRoster)
                {
                    byte[] notice=Frame(0,488,0,LocalServerNoticePackets.Announcement("有队员加载地下城超时，队伍已自动返回城镇。"));
                    foreach(var member in expiredRoster.Members)
                        if(Find(source,member.Identity) is {} peer)
                            Queue(peer,[notice],()=>member.Identity.IsCurrent(false));
                }
            }
            finally{gate.Release();}
        }
        catch(OperationCanceledException) when(deadline.Cancellation.IsCancellationRequested) { }
        catch(Exception error)
        {
            lock(_gate)_failure??=error;
            try {await source.RecordResultAsync("LocalPartyLoadingFailure",error.GetType().Name);}
            catch(Exception) { /* The original background failure remains observable at shutdown. */ }
        }
        finally
        {
            lock(_gate)
            {
                if(_deadlines.GetValueOrDefault(party)==deadline)_deadlines.Remove(party);
                _work.Remove(deadline);
            }
            deadline.Cancellation.Dispose();
        }
    }
    private void Cancel(Guid party)
    {lock(_gate)if(_deadlines.TryGetValue(party,out var deadline))deadline.Cancellation.Cancel();}
    public async ValueTask DisposeAsync()
    {
        Task[] pending;
        lock(_gate)
        {
            if(_disposed)return;
            _disposed=true;_stop.Cancel();pending=_work.Select(d=>d.Work).ToArray();
        }
        await Task.WhenAll(pending);_stop.Dispose();
        if(_failure is {} failure)ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void Queue(RouteContext context,IReadOnlyList<byte[]> frames,Func<bool> guard)
    {
        if(frames.Count!=0&&context.TrySendBatch is not null)context.TrySendBatchChunked(frames,guard);
        else if(frames.Count!=0)throw new InvalidOperationException("Shared dungeon requires the existing bounded transport projection pump");
    }
    private static RouteContext? Find(RouteContext source,LocalPartyIdentity identity)=>source.Session==identity.Session?source
        :(source.OnlinePeers?.Invoke()??[]).FirstOrDefault(p=>p.Session==identity.Session&&p.ChannelId==identity.Channel);
    private static byte[] Frame(byte packetClass,ushort opcode,ushort sequence,byte[] body)
        =>PacketCodec.EncodeGame(PacketDirection.ServerToClient,packetClass,opcode,sequence,body);
    private static SessionCommand Enter(byte[] body,bool client110Bridge)
    {
        var dto=RequestParser.Enter(body);
        bool supported=client110Bridge
            ?Client110DungeonModule.SupportedOptions110(dto):LocalDungeonPackets.SupportedOptions(dto);
        return new LocalDungeonEnterCommand(dto.Dungeon,supported,dto.QuestHint)
            {Difficulty=dto.Difficulty,ChallengeStage=dto.Field5};
    }
    private static SessionCommand Loaded(byte[] body)
    {LocalDungeonPackets.ReadLoaded(body);return new LocalDungeonLoadedCommand();}
    private static async ValueTask SendClient110DungeonAsync(
        WirePacket packet,
        LocalDungeonOutcome outcome,
        RouteContext context,
        ushort sequence,
        bool isRequester,
        bool partyChanged,
        LocalPartyRoster? roster,
        RouteContext source,
        CancellationToken token)
    {
        var selected=outcome.Account.Selected??throw new ProtocolException("110CN shared dungeon result has no character");
        var actor=LocalDungeonFlow.ActorView(selected,outcome.Result);
        var ctx110=Client110DungeonModule.WithBridgeFlag(context);

        if(outcome.OperationHopeRemaining is {} hopeCounts&&outcome.Result!=LocalDungeonStatus.EntryStarted)
        {
            await ctx110.SendAsync(Frame(0,LocalEvildomWarPackets.CountersOpcode,sequence,
                LocalEvildomWarPackets.Counters(LocalOperationHopeLayout.Dungeon,hopeCounts.Daily,hopeCounts.Weekly)),token);
        }

        if(outcome.Result==LocalDungeonStatus.Rejected)
        {
            switch(packet.Opcode)
            {
                case 15:
                    await ctx110.SendAsync(Frame(1,15,sequence,Client110DungeonPackets.SelectRejected(4)),token);
                    break;
                case 16:
                    byte[] rejectBody=outcome.Rejection switch
                    {
                        LocalDungeonRejection.FatigueUnavailable=>Client110DungeonPackets.EnterFatigueRejected(),
                        LocalDungeonRejection.LevelTooLow=>Client110DungeonPackets.EnterLevelRejected(),
                        _=>Client110DungeonPackets.EnterRejected(4)
                    };
                    await ctx110.SendAsync(Frame(1,16,sequence,rejectBody),token);
                    break;
                case 45:
                    await ctx110.SendAsync(Frame(1,45,sequence,[0,4,0]),token);
                    break;
                case 37:
                case 191:
                    break;
                default:
                    throw new ProtocolException("110CN shared dungeon loading completion rejected: "+outcome.Reason);
            }
            return;
        }

        switch(outcome.Result)
        {
            case LocalDungeonStatus.SceneControl:
                await ctx110.SendAsync(Frame(0,170,sequence,
                    LocalDungeonPackets.SceneControl(actor.Id,outcome.SceneControlState,outcome.SceneControlKind)),token);
                break;

            case LocalDungeonStatus.SelectorAcknowledged:
                await ctx110.SendAsync(Frame(1,15,sequence,Client110DungeonPackets.SelectAccepted()),token);
                if(outcome.RequiredEntryTickets>0)
                    await ctx110.SendAsync(Frame(0,LocalServerNoticePackets.Opcode,sequence,LocalDungeonFlow.WisdomTicketNotice(outcome.RequiredEntryTickets)),token);
                break;

            case LocalDungeonStatus.SelectorOpened:
                if(roster is not null)
                {
                    // Supply 110CN Mode0 for every participant and Client110PeerMode1 for OTHER teammates only
                    // (PeerMode1 creates teammates' CDungeonCharacter & registers P2PSyncMgr before N27;
                    // NEVER emit Mode1 for self here, as 110CN Mode1 clears own 38 worn slots when count==0).
                    foreach(var entry in roster.Members)
                    {
                        var peer=Find(source,entry.Identity);
                        var character=peer?.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
                        if(peer is null||character is null)continue;
                        var view=LocalEntryModule.View(character);
                        await ctx110.SendAsync(Frame(0,2,sequence,LocalActorProjection.Client110Mode0(ctx110,peer.Session.Snapshot,view)),token);
                        if(peer.Session!=ctx110.Session)
                            await ctx110.SendAsync(Frame(0,2,sequence,LocalActorProjection.Client110PeerMode1(ctx110,peer.Session.Snapshot,peer.Session.Id,view)),token);
                    }
                }
                if(outcome.Run.Gate==LocalRubyCurse.Gate&&outcome.Assets is {} rubySelectorAssets)
                {
                    foreach(var projection in LocalRubyProjection.Packets(rubySelectorAssets,outcome.Run))
                        await ctx110.SendAsync(Frame(0,projection.Opcode,sequence,projection.Body),token);
                }
                await ctx110.SendAsync(Frame(1,15,sequence,Client110DungeonPackets.SelectAccepted()),token);
                await ctx110.SendAsync(Frame(0,36,sequence,Client110EntryPackets.Fatigue(actor)),token);
                await ctx110.SendAsync(Frame(0,5,sequence,Client110DungeonModule.BuildPermissionsN5(selected,outcome.Run.Permissions)),token);
                if(outcome.Run.Gate==LocalWatcherRules.Gate)
                    await ctx110.SendAsync(Frame(0,LocalWatcherPackets.GaugeOpcode110,sequence,LocalWatcherPackets.Gauge(LocalWatcherGaugeRules.Read(selected.Gameplay))),token);
                if(roster is not null)
                {
                    foreach(var member in roster.Members)
                        await ctx110.SendAsync(Frame(0,3,sequence,LocalDungeonPackets.State(member.Identity.Character)),token);
                    byte hostSlot=roster.Members.Single(m=>m.Identity.Session.Id==roster.Leader).Slot;
                    await ctx110.SendAsync(Frame(0,26,sequence,LocalPartyP2pPackets.Host(hostSlot,roster.Settings.Client110UnknownForest)),token);
                }
                await ctx110.SendAsync(Frame(0,27,sequence,Client110DungeonPackets.EmptyN27()),token);
                if(outcome.RequiredEntryTickets>0)
                    await ctx110.SendAsync(Frame(0,LocalServerNoticePackets.Opcode,sequence,LocalDungeonFlow.WisdomTicketNotice(outcome.RequiredEntryTickets)),token);
                break;

            case LocalDungeonStatus.EntryStarted:
                if(outcome.Run.Gate==LocalRubyCurse.Gate&&outcome.Assets is {} rubyEntryAssets)
                {
                    foreach(var projection in LocalRubyProjection.Packets(rubyEntryAssets,outcome.Run))
                        await ctx110.SendAsync(Frame(0,projection.Opcode,sequence,projection.Body),token);
                }
                // DNF.exe 0x3fc0513 -> 0x46c02c7 实证：首房加载态 N29 尾字节必须为 0xFF（null）才能一次性将全队注册进首房；
                // 运行态切房（C45 RoomStarted）再按成员物理槽位 0..3 下发。
                await Client110DungeonModule.SendEntryCoreAsync(outcome,ctx110,sequence,acknowledgeEntry:isRequester,token,
                    recipientSlot:null);
                if(roster is {Members.Length:>=2})
                {
                    foreach(var member in roster.Members)
                        await ctx110.SendAsync(Frame(0,3,sequence,LocalDungeonPackets.State(member.Identity.Character)),token);
                }
                if(outcome.Run.StormWrathWeek!=0)
                    await Client110DungeonModule.ProjectStormWrathWeeklyAsync(outcome.Account,ctx110,sequence,token);
                break;

            case LocalDungeonStatus.EntryResumed:
                await Client110DungeonModule.SendEntryCoreAsync(outcome,ctx110,sequence,acknowledgeEntry:isRequester,token,
                    recipientSlot:null);
                if(roster is {Members.Length:>=2})
                {
                    foreach(var member in roster.Members)
                        await ctx110.SendAsync(Frame(0,3,sequence,LocalDungeonPackets.State(member.Identity.Character)),token);
                }
                if(outcome.Run.StormWrathWeek!=0)
                    await Client110DungeonModule.ProjectStormWrathWeeklyAsync(outcome.Account,ctx110,sequence,token);
                break;

            case LocalDungeonStatus.EntryReplay:
                await ctx110.SendAsync(Frame(1,16,sequence,Client110DungeonPackets.EnterAccepted()),token);
                break;

            case LocalDungeonStatus.RoomStarted:
            {
                ReadOnlyMemory<byte> roomExtension=default;
                if(packet.Opcode==45&&packet.Body.Length>0)
                {
                    var move110=Client110DungeonPackets.ReadMoveRoom(packet.Body);
                    if(move110.RoomExtension.Length==Client110DungeonPackets.RoomExtensionBytes)
                        roomExtension=move110.RoomExtension.AsMemory();
                }
                await Client110DungeonModule.SendRoomAsync(outcome,ctx110,sequence,token,
                    recipientSlot:roster?.Members.FirstOrDefault(m=>m.Identity.Session.Id==ctx110.Session.Id)?.Slot,
                    roomExtension:roomExtension,
                    acknowledgeMove:isRequester);
                break;
            }

            case LocalDungeonStatus.RoomReplay:
                await ctx110.SendAsync(Frame(1,45,sequence,[1]),token);
                break;

            case LocalDungeonStatus.Loaded:
                if(isRequester&&!partyChanged)
                    await ctx110.SendAsync(Frame(1,37,sequence,[1]),token);
                await ctx110.SendAsync(Frame(0,37,sequence,LocalEntryModule.CharacterState(selected)),token);
                await ctx110.SendAsync(Frame(0,30,sequence,new byte[5]),token);
                await ctx110.SendAsync(Frame(0,120,sequence,LocalEntryPackets.TownScene()),token);
                await ctx110.SendAsync(Frame(0,36,sequence,Client110EntryPackets.Fatigue(actor)),token);
                if(outcome.Run.ReceiptOwner!=Guid.Empty&&outcome.Run.Scene is {} scene)
                {
                    ushort first=LocalDungeonNavigation.SceneActorBase(outcome.Run);
                    foreach(ushort dead in outcome.Run.DeadActors.Where(id=>id>=first&&id<first+scene.Monsters.Length).Order())
                    {
                        var roomDrops=outcome.Run.GroundDrops.Values
                            .Where(drop=>drop.MonsterActor==dead&&drop.RoomX==scene.X&&drop.RoomY==scene.Y)
                            .OrderBy(drop=>drop.SceneSlot)
                            .Select(Client110DungeonModule.WireDrop110)
                            .ToArray();
                        await ctx110.SendAsync(Frame(0,38,sequence,Client110DungeonPackets.DropsN38(dead,roomDrops,selected.Id)),token);
                    }
                    foreach(var dead in outcome.Run.DeadPassiveObjects.Where(row=>row.X==scene.X&&row.Y==scene.Y).OrderBy(row=>row.Code))
                    {
                        var passiveDrops=outcome.Run.GroundDrops.Values
                            .Where(drop=>drop.MonsterActor==dead.Code&&drop.RoomX==scene.X&&drop.RoomY==scene.Y)
                            .OrderBy(drop=>drop.SceneSlot)
                            .Select(Client110DungeonModule.WireDrop110)
                            .ToArray();
                        await ctx110.SendAsync(Frame(0,38,sequence,Client110DungeonPackets.DropsN38(checked((ushort)dead.Code),passiveDrops,selected.Id)),token);
                    }
                }
                if(outcome.Run.Gate!=LocalTutorialRules.Gate||!LocalTutorialRules.Pending(selected))
                {
                    if(roster is {Members.Length:>=2})
                    {
                        foreach(var member in roster.Members)
                        {
                            await ctx110.SendAsync(Frame(0,3,sequence,LocalDungeonPackets.State(member.Identity.Character)),token);
                            if(member.Identity.Session!=ctx110.Session
                                &&member.Identity.Session.Snapshot.Get<LocalDungeonState>() is {Death:not null} deadPeerRun
                                &&deadPeerRun.RunId==outcome.Run.RunId)
                            {
                                await ctx110.SendAsync(Frame(0,32,0,LocalRevivalPackets.State(member.Identity.Character,alive:false)),token);
                            }
                        }
                    }
                    else
                    {
                        await ctx110.SendAsync(Frame(0,3,sequence,LocalDungeonPackets.State(actor.Id)),token);
                    }
                }
                if(outcome.Run.Visited.Count==1&&LocalOperationHopeMission.Select(outcome.Run) is >0 and var hopeMission)
                    await ctx110.SendAsync(Frame(1,31,sequence,LocalQuestsPackets.Accepted(hopeMission,1)),token);
                break;

            case LocalDungeonStatus.LoadReplay:
                if(outcome.Run.Phase==LocalDungeonPhase.Ready&&outcome.Run.ReceiptOwner!=Guid.Empty)
                    goto case LocalDungeonStatus.Loaded;
                await ctx110.SendAsync(Frame(1,37,sequence,[1]),token);
                break;

            case LocalDungeonStatus.Sync:
                await ctx110.SendAsync(Frame(1,packet.Opcode,sequence,Client110EntryPackets.SyncAccepted()),token);
                break;

            case LocalDungeonStatus.LayerDeferred:
            case LocalDungeonStatus.LayerSkipped:
                break;
        }
    }

    private static async ValueTask SendClient110RevivalAsync(
        LocalRevivalOutcome outcome,
        RouteContext context,
        ushort sequence,
        ushort opcode,
        CancellationToken token,
        byte? exitOption=null,bool releaseGiveUpLock=false)
    {
        await context.RecordResultAsync("Client110Revival"+outcome.Result,
            $"run={outcome.Run.RunId}; cycle={outcome.Run.DeathCycle}; reason={outcome.Reason}");
        if(outcome.Result==LocalRevivalStatus.Rejected)
        {
            if(opcode==41)
            {
                await context.SendAsync(Frame(1,41,sequence,Client110DungeonPackets.ReviveRejected()),token);
                return;
            }
            if(opcode==72)
            {
                await context.SendAsync(Frame(1,72,sequence,Client110DungeonPackets.ExitRejected110(exitOption??2)),token);
                return;
            }
            if(opcode is 40 or 42 or 132)
                return;
            throw new ProtocolException(outcome.Reason??"110CN shared dungeon action rejected");
        }
        if(outcome.Result==LocalRevivalStatus.Ignored)return;
        if(outcome.Result==LocalRevivalStatus.Replay&&opcode==41)
        {
            await context.SendAsync(Frame(1,41,sequence,Client110DungeonPackets.ReviveRejected()),token);
            return;
        }
        var character=outcome.Account.Selected??throw new ProtocolException("110CN shared revival outcome has no character");
        switch(outcome.Result)
        {
            case LocalRevivalStatus.Dead:
                await context.SendAsync(Frame(0,32,sequence,LocalRevivalPackets.State(character.Id,alive:false)),token);
                break;

            case LocalRevivalStatus.Revived:
                if(opcode==41)
                    await context.SendAsync(Frame(1,41,sequence,Client110DungeonPackets.ReviveAccepted(character.Id)),token);
                byte[] stateBody=outcome.BlessedRevival
                    ?LocalRevivalPackets.BlessingRevived(character.Id)
                    :LocalRevivalPackets.State(character.Id,alive:true);
                await context.SendAsync(Frame(0,32,sequence,stateBody),token);
                if(outcome.Assets is {} revivedAssets)
                    await context.SendAsync(Frame(0,14,sequence,Client110DungeonPackets.ReviveCoinUpdate(checked((uint)revivedAssets.Coin))),token);
                if(outcome.Oculus is {} party)
                    await context.SendAsync(Frame(0,1771,sequence,LocalOculusModule.RunningState(party)),token);
                break;

            case LocalRevivalStatus.Returned:
                if(outcome.AbandonedHopeMission!=0)
                    await context.SendAsync(Frame(1,32,sequence,LocalQuestsPackets.Abandoned(outcome.AbandonedHopeMission)),token);
                if(opcode==41)
                    await context.SendAsync(Frame(1,41,sequence,Client110DungeonPackets.ReviveRejected()),token);
                else if(opcode==72)
                    await context.SendAsync(Frame(1,72,sequence,LocalDungeonSettlementPackets.Exit(1,exitOption??2)),token);
                var actor=LocalEntryModule.View(character);
                if(context.Session.Snapshot.Get<LocalChannelState>() is {} raidChannel&&LocalRaidLobbyRules.TryGetType(raidChannel.Kind,out _))
                {
                    if(!LocalRaidPreyReturnRecovery.TryReturnedPoint(context.Session.Id,context.Session.Snapshot,out var raidPoint))
                        throw new ProtocolException("Prey return lost its qualified current raid point");
                    actor=actor with {Town=checked((byte)raidPoint.Town),Area=checked((byte)raidPoint.Area),X=raidPoint.X,Y=raidPoint.Y,
                        Direction=raidPoint.Direction,AreaState=0};
                }
                else if(context.Session.Snapshot.Get<LocalChannelState>() is {Position:{} point} channel
                    &&(channel.Kind==LocalChannelKind.Oculus||channel.Kind==LocalChannelKind.SpecialLobby
                        &&(channel.SpecialChannelId is 69 or 72 or 73 or 88||LocalSpecialChannelRules.IsClient110(channel.SpecialChannelId))))
                {
                    actor=actor with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),X=point.X,Y=point.Y,
                        Direction=point.Direction,AreaState=0};
                }
                await context.SendAsync(Frame(0,23,sequence,Client110EntryPackets.Area(actor)),token);
                await context.SendAsync(Frame(0,24,sequence,Client110EntryPackets.Town(actor)),token);
                if(releaseGiveUpLock&&opcode==42)
                    await context.SendAsync(Frame(1,42,sequence,LocalRevivalPackets.GiveUpPenaltyApplied()),token);
                if(outcome.Assets is {} returnedAssets)
                    await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(
                        context,sequence,outcome.BeforeAssets,returnedAssets,token);
                break;
        }
    }

    private static async ValueTask DrainWeiyangClient110Async(
        RouteContext context,
        CancellationToken token,
        Func<SessionCommand,ValueTask<LocalDungeonSettlementOutcome?>> submit)
    {
        var snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalDungeonState>() is not {Phase:LocalDungeonPhase.Ready,DungeonCleared:true,WeiyangEntry:not null} run
            ||snapshot.Get<LocalAccountSnapshot>() is not {} account
            ||snapshot.Get<LocalDungeonPendingConfirmationState>() is not {} pending||!pending.Current(account,run))
            return;
        if(!pending.Confirmations.IsDefaultOrEmpty)
        {
            ushort sequence=pending.Confirmations[0].Sequence;
            var confirmation=await submit(new LocalDungeonTryConfirmPendingCommand());
            if(confirmation is null)return;
            await context.RecordResultAsync("Client110WeiyangLoadedConfirmation"+confirmation.Result,confirmation.Reason);
            await Client110DungeonModule.ProjectConfirmationAsync(confirmation,context,sequence,token);
        }
        snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalDungeonPendingConfirmationState>() is not {WeiyangResult:{} report} result||!result.Current(account,run))
            return;
        var outcome=await submit(new LocalDungeonDrainWeiyangResultCommand(run.RunId));
        if(outcome is null)return;
        await context.RecordResultAsync("Client110WeiyangLoadedResult"+outcome.Result,outcome.Reason);
        if(outcome.Result==LocalDungeonSettlementStatus.ConfirmationSkipped)return;
        if(outcome.Result!=LocalDungeonSettlementStatus.WeiyangCompleted)
            throw new ProtocolException(outcome.Reason??"Deferred 110CN Weiyang result failed");
        if(!outcome.Apply)return;

        await Client110DungeonModule.ProjectWeiyangResultAsync(outcome,context,report.Sequence,token);
        LocalAssetsSnapshot? assets=outcome.Assets;
        if(assets is null&&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} snapshotAssets&&snapshotAssets.BelongsTo(outcome.Account))
            assets=snapshotAssets;
        if(assets is not null)
        {
            var oddRows=assets.Items
                .Where(row=>row.Location==LocalWeiyangAssetRules.OddInventory&&!LocalWeiyangAssetRules.Worn(row))
                .OrderBy(row=>row.Slot)
                .Select(LocalWeiyangProjection.OddRow)
                .ToArray();
            if(oddRows.Length!=0)
                await context.SendAsync(Frame(0,14,report.Sequence,Client110WeiyangPackets.ItemRows(LocalWeiyangAssetRules.OddInventory,oddRows)),token);
            var compassRows=assets.Items
                .Where(row=>row.Location==LocalWeiyangAssetRules.CompassInventory)
                .OrderBy(row=>row.Slot)
                .Select(LocalWeiyangProjection.CompassRow)
                .ToArray();
            if(compassRows.Length!=0)
                await context.SendAsync(Frame(0,14,report.Sequence,Client110WeiyangPackets.ItemRows(LocalWeiyangAssetRules.CompassInventory,compassRows)),token);
        }
    }

    private static SessionCommand Move(WirePacket packet,bool client110Bridge)
    {
        if(client110Bridge)
        {
            var move110=Client110DungeonPackets.ReadMoveRoom(packet.Body);
            return new LocalDungeonMoveCommand(move110.X,move110.Y){Layer=move110.Layer,Sequence=packet.Sequence};
        }
        var move=LocalDungeonPackets.ReadMove(packet.Body);
        return new LocalDungeonMoveCommand(move.X,move.Y){Layer=move.Layer,Sequence=packet.Sequence};
    }
    private static SessionCommand Control(byte[] body)
    {var control=LocalDungeonPackets.ReadSceneControl(body);return new LocalDungeonSceneControlCommand(control.State,control.Kind);}
    private static SessionCommand Return(byte[] body,bool selector,bool client110=false)
    {LocalEntryPackets.ReadEmptyRequest(body);return selector?new LocalDungeonSelectionReturnCommand():new LocalDungeonReturnCommand {Client110Native=client110};}
    private static bool TryParseMemberReason(string? reason,string prefix,out byte slot,out string name)
    {
        slot=0;name="";
        if(string.IsNullOrEmpty(reason)||!reason.StartsWith(prefix,StringComparison.Ordinal))return false;
        string rest=reason[prefix.Length..];
        int sep=rest.IndexOf(':');
        if(sep<=0||!byte.TryParse(rest[..sep],out slot))return false;
        name=rest[(sep+1)..];
        return name.Length>0;
    }

    private static byte[] EntryFailure(LocalPartyDungeonResult result,bool client110Bridge)
    {
        var failure=result.Members.FirstOrDefault(m=>m.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.Rejected});
        var outcome=failure?.Outcome as LocalDungeonOutcome;
        byte slot=result.Roster?.Members.FirstOrDefault(m=>m.Identity==failure?.Identity)?.Slot??0;
        if(client110Bridge)
        {
            return outcome?.Rejection switch
            {
                LocalDungeonRejection.FatigueUnavailable=>Client110DungeonPackets.EnterFatigueRejected(slot),
                LocalDungeonRejection.LevelTooLow=>Client110DungeonPackets.EnterLevelRejected(slot),
                _=>Client110DungeonPackets.EnterRejected(4,slot)
            };
        }
        return outcome?.Rejection switch
        {
            LocalDungeonRejection.FatigueUnavailable=>LocalDungeonPackets.EntryFatigueRejected(slot),
            LocalDungeonRejection.LevelTooLow=>LocalDungeonPackets.EntryLevelRejected(slot),
            _=>LocalDungeonPackets.EntryRejected()
        };
    }
}
