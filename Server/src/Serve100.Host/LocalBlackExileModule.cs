using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Native adapters for the two raid coordinators. Gameplay and all
/// persistent effects remain on the existing party and member owners.</summary>
public sealed class LocalBlackExileModule(LocalPartyWorld world,LocalExileCoordinator exile,
    LocalBlackPurgatoryCoordinator purgatory,ILocalExileCatalog exileCatalog,
    ILocalBlackPurgatoryCatalog purgatoryCatalog,ILocalQuestCatalog quests,ILocalEntryStore entryStore,TimeProvider? timeProvider=null)
{
    private readonly TimeProvider _time=timeProvider??TimeProvider.System;
    public bool Handles(WirePacket packet)=>packet.Transport==TransportKind.Game&&packet.Class==1&&packet.Opcode is 1816 or 1851;

    public async ValueTask<RouteResult?> HandleAsync(WirePacket packet,RouteContext source,CancellationToken token)
    {
        if(packet.Transport!=TransportKind.Game||packet.Class!=1)return null;
        var channel=source.Session.Snapshot.Get<LocalChannelState>();
        bool special=channel is {Kind:LocalChannelKind.SpecialLobby,SpecialChannelId:72 or 73};
        if(!special)
        {
            if(!Handles(packet))return null;
            await source.SendAsync(Frame(1,packet.Opcode,packet.Sequence,LocalExilePackets.CommandRejected()),token);
            return new("LocalRaidWrongChannel");
        }
        ushort id=channel!.SpecialChannelId;
        if(packet.Opcode==1816&&id!=72||packet.Opcode==1851&&id!=73)
        {
            await source.SendAsync(Frame(1,packet.Opcode,packet.Sequence,LocalExilePackets.CommandRejected()),token);
            return new("LocalRaidWrongStart");
        }
        if(packet.Opcode is 3 or 7)
        {await CloseAsync(source,CancellationToken.None);return null;}
        if(packet.Opcode is not (1816 or 1851 or 1735 or 15 or 16 or 37 or 45 or 39 or 40 or 41 or 42 or 132 or 191 or 72 or 117 or 1645))return null;
        var identity=LocalPartyIdentity.CaptureSelection(source.Session,source.ChannelId);
        if(identity is null)throw new LocalEntryLeaseException();
        SessionCommand command=Decode(packet,id,source.Client110Bridge);
        var roster=id==72?exile.ForSession(source.Session.Id)?.Roster:purgatory.ForSession(source.Session.Id)?.Roster;
        roster??=world.For(identity);
        var leader=roster?.Members.FirstOrDefault(member=>member.Identity.Session.Id==roster.Leader)?.Identity.Session??source.Session;
        var gate=LocalSessionProjectionGate.For(leader);await gate.WaitAsync(token);
        try
        {
            if(id==72)
            {
                var result=await exile.ExecuteAsync(identity,command,token);
                await ProjectAsync(result,source,packet,CancellationToken.None);
                await source.RecordResultAsync("LocalExile"+result.Status,result.Reason);
                return new("LocalExile"+result.Status,result.Reason);
            }
            else
            {
                var result=await purgatory.ExecuteAsync(identity,command,token);
                await ProjectAsync(result,source,packet,CancellationToken.None);
                await source.RecordResultAsync("LocalBlackPurgatory"+result.Status,result.Reason);
                return new("LocalBlackPurgatory"+result.Status,result.Reason);
            }
        }
        finally{gate.Release();}
    }

    public async Task TickAsync(RouteContext source,CancellationToken token)
    {
        var ex=exile.ForSession(source.Session.Id);var black=purgatory.ForSession(source.Session.Id);
        if(ex?.Roster.Leader!=source.Session.Id&&black?.Roster.Leader!=source.Session.Id)return;
        var gate=LocalSessionProjectionGate.For(source.Session);await gate.WaitAsync(token);
        try
        {
            if(ex is not null&&ex.Roster.Leader==source.Session.Id)
            {
                var result=await exile.TickAsync(ex.Challenge,token);
                if(result.Status!="ClockIgnored")await ProjectAsync(result,source,null,CancellationToken.None);
            }
            if(black is not null&&black.Roster.Leader==source.Session.Id)
            {
                var leader=black.Roster.Members.Single(member=>member.Identity.Session.Id==source.Session.Id).Identity;
                var result=await purgatory.ExecuteAsync(leader,new LocalBlackPurgatoryClockCommand(black.ChallengeId),token);
                if(!ReferenceEquals(result.State,black)||!result.Members.IsEmpty)
                    await ProjectAsync(result,source,null,CancellationToken.None);
            }
        }
        finally{gate.Release();}
    }

    public async Task CloseAsync(RouteContext source,CancellationToken token)
    {
        if(exile.Contains(source.Session.Id))await ProjectAsync(await exile.CloseAsync(source.Session.Id,token),source,null,token);
        if(purgatory.Contains(source.Session.Id))await ProjectAsync(await purgatory.CloseAsync(source.Session.Id,token),source,null,token);
    }

    public async Task PartyChangedAsync(LocalPartyChange change,RouteContext source,CancellationToken token)
    {
        // Topology already committed on its original owner. Retire every old
        // frozen challenge once before projecting the new roster, including
        // an entrant whose own identity was absent from the old challenge.
        var members=(change.Events.IsDefault?[]:change.Events).SelectMany(delta=>(delta.Before?.Members??[]).Concat(delta.After?.Members??[]))
            .Select(member=>member.Identity.Session.Id).Distinct().ToArray();
        foreach(Guid id in members)
        {
            if(exile.Contains(id))await ProjectAsync(await exile.CloseAsync(id,token),source,null,token);
            if(purgatory.Contains(id))await ProjectAsync(await purgatory.CloseAsync(id,token),source,null,token);
        }
        foreach(var delta in change.Events.IsDefault?[]:change.Events)
        {
            if(delta.Before is not {} before)continue;
            foreach(var member in before.Members)
            {
                var id=member.Identity;
                if(id.RaidChannel is not (72 or 73)||delta.After?.Members.Any(m=>m.Identity==id)==true)continue;
                byte waiting;LocalTownPoint recruiting;
                if(id.RaidChannel==73&&purgatoryCatalog.Get(before.Settings.SemiRaidMode) is {} black)
                {
                    var point=black.Rules.RecruitingArea;waiting=black.Rules.WaitingArea.Area;
                    recruiting=new(point.Town,point.Area,point.X,point.Y,5);
                }
                else if(id.RaidChannel==72&&exileCatalog.Get(before.Settings.SemiRaidMode) is {} mountain)
                {
                    var point=mountain.Rules.RecruitingArea;waiting=mountain.Rules.WaitingArea.Area;
                    recruiting=new(point.Town,point.Area,point.X,point.Y,5);
                }
                else continue;
                var returned=await LocalBlackExileLobbyRules.ReturnDepartedAsync(world,entryStore,id,waiting,recruiting,token);
                if(returned?.Channel is not {} channel||Find(source,id) is not {} recipient)continue;
                bool Current()=>id.IsCurrent(false)&&world.For(id) is null&&id.Session.Snapshot.Get<LocalChannelState>()?.Position==channel.Position;
                var frames=LobbyFrames(returned.State,channel,0,recipient.Client110Bridge);
                if(recipient.TrySendBatch is not null)recipient.TrySendBatchChunked(frames,Current);
                else if(Current())foreach(var frame in frames)await recipient.SendAsync(frame,token);
            }
        }
    }

    private async Task ProjectAsync(LocalExileResult result,RouteContext source,WirePacket? request,CancellationToken token)
    {
        var members=result.Members.Select(member=>new Member(member.Identity,member.Outcome,member.Followup)).ToImmutableArray();
        var mode=result.State is {} exState?exileCatalog.Get(exState.Mode):null;
        byte[]? dungeonTimer110=result.State is {Run.Definition:{} def} ex&&mode?.Dungeons.FirstOrDefault(row=>row.Dungeon.Id==def.Id) is {TimeLimitSeconds:>0} exileDungeon
            ?BuildDungeonTimer110(exileDungeon.TimeLimitSeconds,ex.DungeonStartedAtTimestamp):null;
        await ProjectMembers(result.Accepted,result.Status,result.Reason,result.Roster,members,source,request,
            context=>result.State is null?null:ExileState(result.State,mode!),
            result.State?.PendingRewards??ImmutableDictionary<ushort,LocalBlackExileRewardPlan>.Empty,
            result.State?.RewardsClaimed==true,result.State?.Challenge??Guid.Empty,token,dungeonTimer110:dungeonTimer110);
    }
    private async Task ProjectAsync(LocalBlackPurgatoryResult result,RouteContext source,WirePacket? request,CancellationToken token)
    {
        var members=result.Members.Select(member=>new Member(member.Identity,member.Outcome,null)).ToImmutableArray();
        var mode=result.State is {} state?purgatoryCatalog.Get(state.Mode):null;
        string? deathNotice=null;
        if(request?.Opcode==40&&result.State is {} black&&mode is not null
            &&members.Any(member=>member.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Dead,Apply:true}))
        {
            int total=mode.Rules.SourceCoinLimit;
            deathNotice=$"本次挑战全队复活币剩余 {Math.Max(0,total-black.CoinsUsed)}/{total} 次。";
        }
        byte[]? dungeonTimer110=result.State is {} blackState&&mode is {Rules.PlayTimeSeconds:>0}
            ?BuildDungeonTimer110(mode.Rules.PlayTimeSeconds,blackState.StartedAtTimestamp):null;
        await ProjectMembers(result.Accepted,result.Status,result.Reason,result.Roster,members,source,request,
            context=>result.State is null?null:BlackState(result.State,mode!),
            result.State?.PendingRewards??ImmutableDictionary<ushort,LocalBlackExileRewardPlan>.Empty,
            result.State?.RewardsClaimed==true,result.State?.ChallengeId??Guid.Empty,token,deathNotice,dungeonTimer110);
    }
    private sealed record Member(LocalPartyIdentity Identity,IModuleOutcome Outcome,LocalRevivalOutcome? Followup);

    private async Task ProjectMembers(bool accepted,string status,string? reason,LocalPartyRoster? roster,
        ImmutableArray<Member> members,RouteContext source,WirePacket? request,Func<RouteContext,(ushort Opcode,byte[] Body)?> state,
        ImmutableDictionary<ushort,LocalBlackExileRewardPlan> rewards,bool claimed,Guid expectedChallenge,CancellationToken token,string? deathNotice=null,byte[]? dungeonTimer110=null)
    {
        var targets=members.Select(member=>member.Identity).Concat(roster?.Members.Select(member=>member.Identity)??[])
            .Distinct().ToArray();
        if(targets.Length==0)
        {
            if(request is not null)
            {
                if(request.Opcode is 1816 or 1851 or 1735)
                    await source.SendAsync(Frame(1,request.Opcode,request.Sequence,LocalExilePackets.CommandRejected()),token);
                await Failure(source,request,token);
            }
            return;
        }
        foreach(var identity in targets)
        {
            var recipient=Find(source,identity);if(recipient is null)continue;
            bool requester=recipient.Session==source.Session;
            ushort sequence=requester?request?.Sequence??0:(ushort)0;
            var frames=new List<byte[]>();
            (LocalDungeonState Run,byte[] Frame)? peerLife=null;
            var capture=recipient with {SendAsync=(bytes,_)=>{frames.Add(bytes);return ValueTask.CompletedTask;},RecordResultAsync=(_,_)=>ValueTask.CompletedTask};
            if(accepted&&requester&&request?.Opcode==72)
                frames.Add(Frame(1,72,sequence,LocalDungeonSettlementPackets.Exit(status=="ChoicePreview"?(byte)2:(byte)1,2)));
            if(requester&&request?.Opcode is 1816 or 1851 or 1735)
                frames.Add(Frame(1,request.Opcode,sequence,accepted?LocalExilePackets.CommandAccepted():LocalExilePackets.CommandRejected()));
            if(!accepted)
            {
                if(requester&&request is not null)await Failure(capture,request,token);
            }
            else
            {
                bool rewardMovie=claimed&&request?.Opcode==1645;
                var member=members.FirstOrDefault(item=>item.Identity==identity);
                if(status=="Closed"&&member is null)continue;
                if(member is not null)
                {
                    switch(member.Outcome)
                    {
                        case LocalDungeonOutcome dungeon:
                            if(dungeon.Result is LocalDungeonStatus.EntryStarted or LocalDungeonStatus.EntryResumed)
                            {
                                if(capture.Client110Bridge)
                                {
                                    if(roster is {Members.Length:>=2})
                                    {
                                        foreach(var entry in roster.Members)
                                        {
                                            var peer=Find(source,entry.Identity);
                                            var peerCharacter=peer?.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
                                            if(peer is null||peerCharacter is null||peer.Session==capture.Session)continue;
                                            var peerView=LocalEntryModule.View(peerCharacter);
                                            frames.Add(Frame(0,2,sequence,LocalActorProjection.Client110Mode0(capture,peer.Session.Snapshot,peerView)));
                                            frames.Add(Frame(0,2,sequence,LocalActorProjection.Client110PeerMode1(capture,peer.Session.Snapshot,peer.Session.Id,peerView)));
                                        }
                                        foreach(var entry in roster.Members)
                                            frames.Add(Frame(0,3,sequence,LocalDungeonPackets.State(entry.Identity.Character)));
                                    }
                                    if(roster is not null)
                                    {
                                        byte hostSlot=roster.Members.Single(m=>m.Identity.Session.Id==roster.Leader).Slot;
                                        frames.Add(Frame(0,26,sequence,LocalPartyP2pPackets.Host(hostSlot)));
                                    }
                                    frames.Add(Frame(0,27,sequence,Client110DungeonPackets.EmptyN27()));
                                    await Client110DungeonModule.SendEntryCoreAsync(dungeon,capture,sequence,requester&&request?.Opcode==16,token,recipientSlot:null);
                                    if(roster is {Members.Length:>=2})
                                    {
                                        foreach(var entry in roster.Members)
                                            frames.Add(Frame(0,3,sequence,LocalDungeonPackets.State(entry.Identity.Character)));
                                    }
                                    if(dungeonTimer110 is not null)
                                        frames.Add(Frame(0,Client110LegionPreBakalPackets.LegionTimerNoticeOpcode,sequence,dungeonTimer110));
                                }
                                else
                                {
                                    frames.Add(Frame(0,27,sequence,LocalDungeonPackets.SelectorPreparation47()));
                                    await LocalDungeonFlow.SendSharedEntryAsync(dungeon,capture,sequence,requester&&request?.Opcode==16,token);
                                }
                            }
                            else if(request is not null&&(requester||dungeon.Result is not (LocalDungeonStatus.EntryReplay or LocalDungeonStatus.SelectorAcknowledged or LocalDungeonStatus.LoadReplay)))
                            {
                                if(capture.Client110Bridge)
                                {
                                    await SendDungeonFlow110Async(request with {Sequence=sequence},dungeon,capture,requester,roster,source,token);
                                    if(dungeon.Result==LocalDungeonStatus.Loaded&&dungeonTimer110 is not null)
                                        frames.Add(Frame(0,Client110LegionPreBakalPackets.LegionTimerNoticeOpcode,sequence,dungeonTimer110));
                                }
                                else
                                    await LocalDungeonFlow.SendAsync(request with {Sequence=sequence},dungeon,capture,token);
                            }
                            if(dungeon.Result==LocalDungeonStatus.Loaded&&dungeon.Run.BlackPurgatoryEntry is not null)
                            {
                                // A retreat returns to town and native N29 rebuilds the room on
                                // continuation. Restore committed removals after C37, without
                                // replaying deaths, experience or drops through their owners.
                                var run=dungeon.Run;var room=run.Room??throw new ProtocolException("Loaded Black Purgatory room is absent");
                                int first=LocalDungeonNavigation.ActorBase(run);
                                var dead=run.DeadActors.Where(actor=>actor>=first&&actor<first+room.Monsters.Length).Order().ToArray();
                                if(dead.Length>0)
                                {
                                    var restoredAssets=recipient.Session.Snapshot.Get<LocalAssetsSnapshot>()
                                        ??throw new ProtocolException("Black Purgatory death restore has no committed assets");
                                    foreach(ushort actor in dead)
                                        _=LocalDungeonCombatRules.ReadCommittedDeath(dungeon.Account,restoredAssets,run,room,actor);
                                    foreach(ushort actor in dead)
                                        frames.Add(Frame(0,38,sequence,
                                            capture.Client110Bridge?Client110DungeonPackets.DropsN38(actor):LocalDungeonPackets.DeathNotice(actor)));
                                }
                            }
                            break;
                        case LocalDungeonCombatOutcome combat:
                            if(capture.Client110Bridge)
                                await ProjectDeath110Async(combat,quests,capture,sequence,token);
                            else
                                await LocalDungeonCombatModule.ProjectDeathAsync(combat,quests,capture,sequence,token,drainPending:false);
                            break;
                        case LocalRevivalOutcome revival:
                            if(capture.Client110Bridge)
                                await SendRevival110Async(revival,capture,sequence,requester?request?.Opcode??0:(ushort)0,token);
                            else
                                await LocalRevivalModule.SendAsync(revival,capture,sequence,requester?request?.Opcode??0:(ushort)0,token);
                            break;
                        case LocalExileMemberOutcome lobby:
                            if(lobby.Channel is not null)await Lobby(capture,lobby.Account,lobby.Channel,sequence,token);
                            if(!rewardMovie&&lobby.Assets is not null)await Assets(capture,lobby.Account,lobby.Assets,sequence,token);break;
                        case LocalBlackPurgatoryOutcome lobby:
                            if(lobby.Channel is not null)await Lobby(capture,lobby.Account,lobby.Channel,sequence,token);
                            if(!rewardMovie&&lobby.Assets is not null)await Assets(capture,lobby.Account,lobby.Assets,sequence,token);break;
                    }
                    if(member.Followup is {} followup)
                    {
                        if(capture.Client110Bridge)
                            await SendRevival110Async(followup,capture,sequence,0,token);
                        else
                            await LocalRevivalModule.SendAsync(followup,capture,sequence,0,token);
                    }
                }
                // The life transition belongs to one member, but every client
                // in the same loaded room needs that actor's targeting state.
                foreach(var peer in members)
                {
                    if(peer.Identity==identity||peer.Outcome is not LocalRevivalOutcome life
                        ||LocalRevivalModule.PlayerState(life) is not {} lifeBody
                        ||!LocalRevivalModule.SeesPlayerState(identity,life.Run))continue;
                    peerLife=(life.Run,Frame(0,32,sequence,lifeBody));
                }
                if(requester&&request?.Opcode==37&&!frames.Any(frame=>PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient) is {Class:1,Opcode:37}))
                    frames.Add(Frame(1,37,sequence,LocalEntryPackets.Ack()));
                if(requester&&request?.Opcode==117)
                {
                    var confirmation=LocalDungeonSettlementPackets.ReadBossConfirmation(request.Body);
                    frames.Add(Frame(0,115,sequence,LocalDungeonSettlementPackets.BossConfirmed(confirmation.Actor)));
                }
                if(status!="ChoicePreview"&&state(recipient) is {} snapshot)
                {
                    if(requester&&deathNotice is not null)
                        frames.Add(Frame(0,LocalChatPackets.PrivateOpcode,sequence,LocalChatPackets.Private(1,0,"[系统 黑鸦之境]",deathNotice)));
                    var progress=Frame(0,snapshot.Opcode,sequence,snapshot.Body);
                    if(snapshot.Opcode==LocalExilePackets.StateOpcode&&roster is not null
                        &&member?.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.SelectorOpened})
                    {
                        // N27 opens the selector using the current Exile rows and party selection state.
                        int at=frames.FindIndex(frame=>PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient)
                            is {Class:0,Opcode:27});
                        if(at<0)throw new ProtocolException("Exile selector is missing its scene preparation");
                        var leader=roster.Members.Single(player=>player.Identity.Session.Id==roster.Leader);
                        var selection=roster.Members.Select(player=>Frame(0,3,sequence,LocalDungeonPackets.State(player.Identity.Character)));
                        frames.InsertRange(at,selection.Append(Frame(0,26,sequence,LocalPartyP2pPackets.Host(leader.Slot))).Append(progress));
                    }
                    else frames.Add(progress);
                }
                // Complete committed inventory is sent independently of the
                // presentation window. A lost window cannot recreate rewards.
                if(claimed&&(request?.Opcode==1645||status=="Cleared")&&recipient.Session.Snapshot.Get<LocalAccountSnapshot>() is {} account
                    &&recipient.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} rewardAssets)
                {
                    await Assets(capture,account,rewardAssets,sequence,token,expectedChallenge);
                    if(request?.Opcode==1645&&roster is not null&&rewards.Count!=0)
                    {
                        var views=roster.Members.OrderBy(member=>member.Slot).Select(member=>
                        {
                            var saved=member.Identity.Session.Snapshot.Get<LocalAssetsSnapshot>();
                            if(saved is null||!saved.Receipts.TryGetValue(LocalBlackExileRewardRules.ClaimKey(expectedChallenge),out var receipt))
                                return new LocalBlackExileRewardMemberView(member.Slot,Array.Empty<LocalBlackExileRewardItemView>());
                            var display=receipt.Grants.Select(grant=>(Id:grant.TemplateId,Count:grant.Granted))
                                .Concat((receipt.SpecialGrants.IsDefault?[]:receipt.SpecialGrants).Select(grant=>(Id:grant.Template.TemplateId,Count:1U)))
                                .GroupBy(item=>item.Id).Select(group=>new LocalBlackExileRewardItemView(0,group.Key,
                                    checked((uint)group.Sum(item=>(long)item.Count)),0)).ToArray();
                            return new LocalBlackExileRewardMemberView(member.Slot,display);
                        }).ToArray();
                        uint elapsed=recipient.Session.Snapshot.Get<LocalDungeonState>()?.ClearElapsedMilliseconds??0;
                        byte[] rewardBody=recipient.Client110Bridge
                            ?LocalBlackExileRewardPackets.Build110(elapsed,views)
                            :LocalBlackExileRewardPackets.Rewards(elapsed,views);
                        frames.Add(Frame(0,1661,sequence,rewardBody));
                    }
                }
                if(identity.RaidChannel==72&&recipient.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets
                    &&exileCatalog.Get(roster!.Settings.SemiRaidMode) is {} mode)
                {
                    var counts=LocalExileEntryRules.Read(assets,mode.Rules.EntryCountDungeonId,_time.GetUtcNow());
                    frames.Add(Frame(0,1947,sequence,LocalExilePackets.Counters(mode.Rules.UnlimitedChallenges?(byte)0:counts.DailyUsed,mode.Rules.UnlimitedChallenges?(byte)0:counts.WeeklyUsed,0)));
                }
            }
            if(!requester)frames.RemoveAll(frame=>PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient).Class==1);
            if(frames.Count==0&&peerLife is null)continue;
            bool Current()
            {
                if(!identity.IsCurrent(false))return false;
                if(roster is not null&&world.For(identity) is {} actual&&actual.Generation!=roster.Generation)return false;
                if(expectedChallenge==Guid.Empty)return true;
                return identity.RaidChannel==72?(exile.For(identity) is not {} ex||ex.Challenge==expectedChallenge)
                    :(purgatory.For(identity) is not {} black||black.ChallengeId==expectedChallenge);
            }
            if(recipient.TrySendBatch is {} queue)
            {
                if(peerLife is {} life&&RoomGeneration() is {} generation)
                    queue([life.Frame],()=>Current()&&RoomGeneration()==generation&&LocalRevivalModule.SeesPlayerState(identity,life.Run));
                if(frames.Count!=0)recipient.TrySendBatchChunked(frames,Current);
            }
            else if(requester)foreach(byte[] frame in frames)await recipient.SendAsync(frame,token);
            else throw new InvalidOperationException("Raid peers require the existing bounded transport projection pump");

            long? RoomGeneration()=>identity.RaidChannel==72
                ?exile.For(identity) is {} ex&&ex.Challenge==expectedChallenge?ex.RoomGeneration:null
                :purgatory.For(identity) is {} black&&black.ChallengeId==expectedChallenge?black.RoomGeneration:null;
        }
    }

    private (ushort,byte[]) ExileState(LocalExileState state,LocalExileModeDefinition mode)
    {
        byte phase=state.Phase switch {LocalExilePhase.Armed=>1,LocalExilePhase.Running=>2,
            LocalExilePhase.Cleared=>3,LocalExilePhase.Failed=>5,LocalExilePhase.Closed=>4,
            _=>throw new ProtocolException("Unsupported Exile phase")};
        int remaining=state.Phase==LocalExilePhase.Armed
            ?Math.Clamp((int)Math.Ceiling(_time.GetElapsedTime(_time.GetTimestamp(),state.StartedAtTimestamp).TotalSeconds),0,LocalExileCoordinator.CountdownSeconds)
            :Math.Min(mode.Rules.PlayTimeSeconds,Remaining(state.StartedAtTimestamp,mode.Rules.PlayTimeSeconds));
        var rows=mode.Dungeons.Select(row=>new LocalExileDungeonView(checked((int)row.Dungeon.Id),row.Kind,row.Slot,
            state.ClearedDungeons.Contains(row.Dungeon.Id)?(byte)2:state.Run.Definition?.Id==row.Dungeon.Id&&state.Run.Phase!=LocalDungeonPhase.Idle?(byte)1:(byte)0)).ToArray();
        return(1948,LocalExilePackets.State(new(phase,phase==3?(byte)1:phase==5?(byte)2:(byte)0,remaining,0,rows)));
    }
    private (ushort,byte[]) BlackState(LocalBlackPurgatoryCohort state,LocalBlackPurgatoryModeDefinition mode)
    {
        byte phase=state.Phase switch {LocalBlackPurgatoryPhase.Starting=>1,LocalBlackPurgatoryPhase.Cleared=>3,
            LocalBlackPurgatoryPhase.Failed=>5,LocalBlackPurgatoryPhase.Closed=>4,_=>2};
        int remaining=state.Phase==LocalBlackPurgatoryPhase.Starting
            ?Remaining(state.ArmedAtTimestamp,mode.Rules.EnterTime)
            :state.StartedAtTimestamp==0?mode.Rules.PlayTimeSeconds:Remaining(state.StartedAtTimestamp,mode.Rules.PlayTimeSeconds);
        return(2002,LocalBlackPurgatoryPackets.State(new(phase,phase==3?(byte)1:phase==5?(byte)2:(byte)0,
            0,remaining,0,state.Stage,0,mode.Rules.SourceCoinLimit,state.CoinsUsed,0,0,0)));
    }
    private int Remaining(long started,int total)=>Math.Max(0,total-(int)_time.GetElapsedTime(started,_time.GetTimestamp()).TotalSeconds);
    private byte[]? BuildDungeonTimer110(int durationSeconds,long startedAtTimestamp)
    {
        if(durationSeconds<=0)return null;
        long nowUnix=_time.GetUtcNow().ToUnixTimeSeconds();
        long elapsed=startedAtTimestamp>0
            ?Math.Max(0L,(long)_time.GetElapsedTime(startedAtTimestamp,_time.GetTimestamp()).TotalSeconds)
            :0L;
        uint startUnix=checked((uint)Math.Max(0L,nowUnix-elapsed));
        return Client110LegionPreBakalPackets.Notice1474(checked((uint)durationSeconds),startUnix);
    }
    private static async ValueTask Assets(RouteContext context,LocalAccountSnapshot account,LocalAssetsSnapshot assets,ushort sequence,CancellationToken token,Guid expectedChallenge=default)
    {
        if(context.Client110Bridge)
        {
            LocalBagItemView[] updates=[];
            if(expectedChallenge!=Guid.Empty
                &&assets.Receipts.TryGetValue(LocalBlackExileRewardRules.ClaimKey(expectedChallenge),out var receipt))
            {
                var grantIds=receipt.Grants.Select(grant=>grant.InstanceId).ToHashSet();
                updates=LocalItemRules.All(assets)
                    .Where(row=>row.Location==0&&grantIds.Contains(row.InstanceId))
                    .OrderBy(row=>row.Slot)
                    .Select(LocalAssetsModule.ItemView)
                    .ToArray();
            }
            await context.SendAsync(Frame(0,14,sequence,
                Client110DungeonModule.BuildBagUpdateN14(checked((uint)assets.Gold),updates,coin:checked((uint)assets.Coin))),token);
            await context.SendAsync(Frame(0,13,sequence,Client110DungeonModule.BuildBagN13(assets)),token);
            var worn=assets.Worn;
            if(!worn.IsDefaultOrEmpty)
                await context.SendAsync(Frame(0,14,sequence,
                    Client110AssetsPackets.OrdinaryWornDelta(worn.Select(LocalAssetsModule.ItemView).ToArray())),token);
            await context.SendAsync(Frame(0,53,sequence,LocalEntryPackets.AccountWallet(assets.Cera)),token);
            return;
        }
        foreach(var packet in LocalAssetsModule.GameplayPackets(assets,character:account.Selected,context:context))
            await context.SendAsync(Frame(0,packet.Opcode,sequence,packet.Body),token);
    }
    private static async ValueTask Lobby(RouteContext context,LocalAccountSnapshot account,LocalChannelState channel,ushort sequence,CancellationToken token)
    {
        foreach(var frame in LobbyFrames(account,channel,sequence,context.Client110Bridge))await context.SendAsync(frame,token);
    }
    private static byte[][] LobbyFrames(LocalAccountSnapshot account,LocalChannelState channel,ushort sequence,bool client110Bridge)
    {
        if(channel.Position is not {} point||account.Selected is null)throw new ProtocolException("Raid lobby lacks its committed transient point");
        var actor=LocalEntryModule.View(account.Selected) with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),X=point.X,Y=point.Y,Direction=point.Direction,AreaState=0};
        byte[] area=client110Bridge?Client110EntryPackets.Area(actor):LocalEntryPackets.Area(actor);
        byte[] town=client110Bridge?Client110EntryPackets.Town(actor):LocalEntryPackets.Town(actor);
        return [Frame(0,23,sequence,area),Frame(0,24,sequence,town)];
    }
    private static async ValueTask Failure(RouteContext context,WirePacket packet,CancellationToken token)
    {
        byte[]? body;
        if(context.Client110Bridge)
        {
            body=packet.Opcode switch
            {
                15=>Client110DungeonPackets.SelectRejected(4),
                16=>Client110DungeonPackets.EnterRejected(4),
                37 or 45=>[0,4,0],
                39=>BuildMonsterDeathRejected110(packet.Body),
                41=>Client110DungeonPackets.ReviveRejected(),
                72=>Client110DungeonPackets.ExitRejected110(Client110DungeonPackets.ReadExit110(packet.Body).Option),
                _=>null
            };
        }
        else
        {
            body=packet.Opcode switch {15=>LocalEntryPackets.Failure(4),16=>LocalDungeonPackets.EntryRejected(),
                37 or 45=>[0,4,0],39=>LocalDungeonPackets.DeathRejected(LocalDungeonPackets.ReadDeathReport(packet.Body).ActorKey),
                41=>LocalRevivalPackets.Rejected(),72=>LocalDungeonSettlementPackets.ExitRejected(LocalDungeonSettlementPackets.ReadExit(packet.Body).Option),_=>null};
        }
        if(body is not null)await context.SendAsync(Frame(1,packet.Opcode,packet.Sequence,body),token);
        if(packet.Opcode==117)await context.SendAsync(Frame(0,115,packet.Sequence,LocalDungeonSettlementPackets.ConfirmationRejected()),token);
        await context.SendAsync(Frame(0,488,packet.Sequence,LocalServerNoticePackets.Announcement("当前无法执行副本操作，请检查队长权限、模式、人数、疲劳、剩余次数及关卡进度。")),token);
    }
    private static byte[] BuildMonsterDeathRejected110(ReadOnlySpan<byte> body)
    {
        uint actorKey=Client110DungeonPackets.ReadMonsterDeath(body).ActorKey;
        ushort clamped=actorKey<=ushort.MaxValue?(ushort)actorKey:ushort.MaxValue;
        return Client110DungeonPackets.MonsterDeathRejected(4,clamped);
    }
    private static async ValueTask SendDungeonFlow110Async(WirePacket packet,LocalDungeonOutcome outcome,RouteContext context,
        bool isRequester,LocalPartyRoster? roster,RouteContext source,CancellationToken token)
    {
        var selected=outcome.Account.Selected??throw new ProtocolException("110CN raid dungeon result has no character");
        var actor=LocalDungeonFlow.ActorView(selected,outcome.Result);
        if(outcome.Result==LocalDungeonStatus.Rejected)
        {
            await Failure(context,packet,token);
            return;
        }
        switch(outcome.Result)
        {
            case LocalDungeonStatus.SceneControl:
                await context.SendAsync(Frame(0,170,packet.Sequence,
                    LocalDungeonPackets.SceneControl(actor.Id,outcome.SceneControlState,outcome.SceneControlKind)),token);
                break;
            case LocalDungeonStatus.SelectorAcknowledged:
                await context.SendAsync(Frame(1,15,packet.Sequence,Client110DungeonPackets.SelectAccepted()),token);
                break;
            case LocalDungeonStatus.SelectorOpened:
                if(roster is not null)
                {
                    foreach(var entry in roster.Members)
                    {
                        var peer=Find(source,entry.Identity);
                        var peerCharacter=peer?.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
                        if(peer is null||peerCharacter is null)continue;
                        var peerView=LocalEntryModule.View(peerCharacter);
                        await context.SendAsync(Frame(0,2,packet.Sequence,LocalActorProjection.Client110Mode0(context,peer.Session.Snapshot,peerView)),token);
                        if(peer.Session!=context.Session)
                            await context.SendAsync(Frame(0,2,packet.Sequence,LocalActorProjection.Client110PeerMode1(context,peer.Session.Snapshot,peer.Session.Id,peerView)),token);
                    }
                }
                await context.SendAsync(Frame(1,15,packet.Sequence,Client110DungeonPackets.SelectAccepted()),token);
                await context.SendAsync(Frame(0,36,packet.Sequence,Client110EntryPackets.Fatigue(actor)),token);
                await context.SendAsync(Frame(0,5,packet.Sequence,LocalDungeonPackets.Permissions(outcome.Run.Permissions)),token);
                await context.SendAsync(Frame(0,27,packet.Sequence,Client110DungeonPackets.EmptyN27()),token);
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
                await Client110DungeonModule.SendRoomAsync(outcome,context,packet.Sequence,token,
                    recipientSlot:roster?.Members.FirstOrDefault(m=>m.Identity.Session.Id==context.Session.Id)?.Slot,
                    roomExtension:roomExtension,
                    acknowledgeMove:isRequester);
                break;
            }
            case LocalDungeonStatus.RoomReplay:
                await context.SendAsync(Frame(1,45,packet.Sequence,LocalEntryPackets.Ack()),token);
                break;
            case LocalDungeonStatus.Loaded:
                if(isRequester)
                    await context.SendAsync(Frame(1,37,packet.Sequence,LocalEntryPackets.Ack()),token);
                await context.SendAsync(Frame(0,37,packet.Sequence,LocalEntryModule.CharacterState(selected)),token);
                await context.SendAsync(Frame(0,30,packet.Sequence,new byte[5]),token);
                await context.SendAsync(Frame(0,120,packet.Sequence,LocalEntryPackets.TownScene()),token);
                await context.SendAsync(Frame(0,36,packet.Sequence,Client110EntryPackets.Fatigue(actor)),token);
                if(roster is {Members.Length:>=2})
                {
                    foreach(var member in roster.Members)
                    {
                        await context.SendAsync(Frame(0,3,packet.Sequence,LocalDungeonPackets.State(member.Identity.Character)),token);
                        if(member.Identity.Session!=context.Session
                            &&member.Identity.Session.Snapshot.Get<LocalDungeonState>() is {Death:not null} deadPeerRun
                            &&deadPeerRun.RunId==outcome.Run.RunId)
                        {
                            await context.SendAsync(Frame(0,32,0,LocalRevivalPackets.State(member.Identity.Character,alive:false)),token);
                        }
                    }
                }
                else
                {
                    await context.SendAsync(Frame(0,3,packet.Sequence,LocalDungeonPackets.State(actor.Id)),token);
                }
                break;
            case LocalDungeonStatus.EntryReplay:
                await context.SendAsync(Frame(1,16,packet.Sequence,Client110DungeonPackets.EnterAccepted()),token);
                break;
            case LocalDungeonStatus.LoadReplay:
                await context.SendAsync(Frame(1,37,packet.Sequence,LocalEntryPackets.Ack()),token);
                break;
            case LocalDungeonStatus.Sync:
                await context.SendAsync(Frame(1,packet.Opcode,packet.Sequence,
                    packet.Opcode==143?LocalEntryPackets.BootstrapAccepted():Client110EntryPackets.SyncAccepted()),token);
                break;
        }
    }
    private static async ValueTask ProjectDeath110Async(LocalDungeonCombatOutcome outcome,ILocalQuestCatalog quests,
        RouteContext context,ushort sequence,CancellationToken token)
    {
        if(outcome.Result is not (LocalDungeonCombatStatus.Accepted or LocalDungeonCombatStatus.Replay))return;
        bool widePassive=outcome.Actor==0||LocalDungeonCombatRules.IsWidePassiveWire(outcome);
        var notices=new List<(ushort Opcode,byte[] Body)>();
        if(!widePassive)
        {
            var drops=outcome.Result==LocalDungeonCombatStatus.Accepted
                ?outcome.Drops.Select(Client110DungeonModule.WireDrop110).ToArray()
                :[];
            notices.Add((38,Client110DungeonPackets.DropsN38(outcome.Actor,drops,outcome.Account.Selected!.Id)));
        }
        else if(outcome.Result==LocalDungeonCombatStatus.Replay&&outcome.Assets is {} replayAssets)
        {
            notices.Add((Client110QuestPackets.ActiveQuestsOpcode,
                Client110DungeonModule.BuildActiveQuestsN561(outcome.Account.Selected!,replayAssets,quests,inDungeon:true)));
        }
        if(outcome.Result==LocalDungeonCombatStatus.Accepted)
        {
            var character=outcome.Account.Selected!;
            if(outcome.ExperienceAward>0||outcome.LeveledUp)
                notices.Add((37,LocalEntryModule.CharacterState(character)));
            if(outcome.QuestChanged&&outcome.Assets is {} questAssets)
                notices.Add((Client110QuestPackets.ActiveQuestsOpcode,
                    Client110DungeonModule.BuildActiveQuestsN561(character,questAssets,quests,inDungeon:true)));
        }
        if(outcome.QuestItemsChanged&&outcome.Assets is {} itemAssets)
        {
            notices.Add((13,Client110DungeonModule.BuildBagN13(itemAssets)));
            if(outcome.Result==LocalDungeonCombatStatus.Replay)
                notices.Add((Client110QuestPackets.ActiveQuestsOpcode,
                    Client110DungeonModule.BuildActiveQuestsN561(outcome.Account.Selected!,itemAssets,quests,inDungeon:true)));
        }
        foreach(var notice in notices)
            await context.SendAsync(Frame(0,notice.Opcode,sequence,notice.Body),token);
    }
    private static async ValueTask SendRevival110Async(LocalRevivalOutcome outcome,RouteContext context,ushort sequence,ushort opcode,CancellationToken token)
    {
        if(outcome.Result==LocalRevivalStatus.Rejected)
        {
            if(opcode==41)await context.SendAsync(Frame(1,41,sequence,Client110DungeonPackets.ReviveRejected()),token);
            else throw new ProtocolException(outcome.Reason??"110CN raid revival action rejected");
            return;
        }
        if(outcome.Result==LocalRevivalStatus.Ignored)return;
        if(outcome.Result==LocalRevivalStatus.Replay&&opcode==41)
        {
            await context.SendAsync(Frame(1,41,sequence,Client110DungeonPackets.ReviveRejected()),token);
            return;
        }
        var character=outcome.Account.Selected??throw new ProtocolException("110CN raid revival outcome has no character");
        if(outcome.Result==LocalRevivalStatus.Dead)
        {
            await context.SendAsync(Frame(0,32,sequence,LocalRevivalModule.PlayerState(outcome)!),token);
            if(LocalRevivalModule.FormatDeathAllowance(outcome) is {} deathAllowance)
                await context.SendAsync(Frame(0,LocalChatPackets.PrivateOpcode,sequence,LocalChatPackets.Private(1,0,"[系统]",deathAllowance)),token);
        }
        else if(outcome.Result==LocalRevivalStatus.Revived)
        {
            if(opcode==41)await context.SendAsync(Frame(1,41,sequence,Client110DungeonPackets.ReviveAccepted(character.Id)),token);
            await context.SendAsync(Frame(0,32,sequence,LocalRevivalModule.PlayerState(outcome)!),token);
            await context.SendAsync(Frame(0,14,sequence,Client110DungeonPackets.ReviveCoinUpdate(checked((uint)outcome.Assets!.Coin))),token);
        }
        else if(outcome.Result==LocalRevivalStatus.Returned)
        {
            if(outcome.AbandonedHopeMission!=0)await context.SendAsync(Frame(1,32,sequence,LocalQuestsPackets.Abandoned(outcome.AbandonedHopeMission)),token);
            if(opcode==41)await context.SendAsync(Frame(1,41,sequence,Client110DungeonPackets.ReviveRejected()),token);
            var actor=LocalEntryModule.View(character);
            var point=outcome.Channel?.Position??context.Session.Snapshot.Get<LocalChannelState>()?.Position;
            if(point is not null)
                actor=actor with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),X=point.X,Y=point.Y,Direction=point.Direction,AreaState=0};
            await context.SendAsync(Frame(0,23,sequence,Client110EntryPackets.Area(actor)),token);
            await context.SendAsync(Frame(0,24,sequence,Client110EntryPackets.Town(actor)),token);
        }
    }
    private static SessionCommand Decode(WirePacket packet,ushort channel,bool client110Bridge)
    {
        switch(packet.Opcode)
        {
            case 1816:LocalExilePackets.ReadStart(packet.Body);return new LocalExileStartCommand();
            case 1851:LocalBlackPurgatoryPackets.ReadStart(packet.Body);return new LocalBlackPurgatoryStartCommand();
            case 1735:LocalExilePackets.ReadFail(packet.Body);return channel==72?new LocalExileFailCommand():new LocalBlackPurgatoryFailCommand();
            case 15:return new LocalDungeonSelectCommand(LocalDungeonPackets.ReadSelector(packet.Body));
            case 16:var enter=RequestParser.Enter(packet.Body);return new LocalDungeonEnterCommand(enter.Dungeon,client110Bridge?Client110DungeonModule.SupportedOptions110(enter):LocalDungeonPackets.SupportedOptions(enter),enter.QuestHint){Difficulty=enter.Difficulty,ChallengeStage=enter.Field5};
            case 37:LocalDungeonPackets.ReadLoaded(packet.Body);return new LocalDungeonLoadedCommand();
            case 45:
                if(client110Bridge)
                {
                    var move110=Client110DungeonPackets.ReadMoveRoom(packet.Body);
                    return new LocalDungeonMoveCommand(move110.X,move110.Y){Layer=move110.Layer,Sequence=packet.Sequence};
                }
                var move=LocalDungeonPackets.ReadMove(packet.Body);return new LocalDungeonMoveCommand(move.X,move.Y){Layer=move.Layer,Sequence=packet.Sequence};
            case 39:
                if(client110Bridge)
                {
                    var death110=Client110DungeonPackets.ReadMonsterDeath(packet.Body);
                    ImmutableArray<byte> canonicalBody;
                    if(!death110.OpaqueTrailer.IsEmpty)
                        canonicalBody=death110.CompleteBody;
                    else
                    {
                        byte[] extended=new byte[death110.CompleteBody.Length+4];
                        death110.CompleteBody.CopyTo(extended);
                        canonicalBody=extended.ToImmutableArray();
                    }
                    return new LocalDungeonDeathCommand(death110.ActorKey,death110.ReportedOwnerKey,canonicalBody);
                }
                var death=LocalDungeonPackets.ReadDeathReport(packet.Body);return new LocalDungeonDeathCommand(death.ActorKey,death.ReportedOwnerKey,death.CompleteBody);
            case 40:
                var player=client110Bridge?Client110DungeonPackets.ReadPlayerDeath(packet.Body):LocalRevivalPackets.ReadDeath(packet.Body);
                return new LocalPlayerDeathCommand(player.X,player.Y,player.Related);
            case 41:return new LocalCoinRevivalCommand(LocalRevivalPackets.ReadRevive(packet.Body));
            case 42:LocalEntryPackets.ReadEmptyRequest(packet.Body);return new LocalDungeonReturnCommand();
            case 132:LocalEntryPackets.ReadEmptyRequest(packet.Body);return new LocalDungeonSelectionReturnCommand();
            case 191:var control=LocalDungeonPackets.ReadSceneControl(packet.Body);return new LocalDungeonSceneControlCommand(control.State,control.Kind);
            case 72:var exit=client110Bridge?Client110DungeonPackets.ReadExit110(packet.Body):LocalDungeonSettlementPackets.ReadExit(packet.Body);return new LocalDungeonSettlementExitCommand(exit.Action,exit.Option,exit.CompleteBody);
            case 117:var boss=LocalDungeonSettlementPackets.ReadBossConfirmation(packet.Body);return new LocalDungeonBossConfirmationCommand(boss.Actor,boss.ReportedOwnerKey,boss.CompleteBody){Sequence=packet.Sequence};
            case 1645:LocalOculusPackets.ReadMovieCompleted(packet.Body);return new LocalOculusMovieCompletedCommand();
            default:throw new ProtocolException("Unregistered raid request");
        }
    }
    private static RouteContext? Find(RouteContext source,LocalPartyIdentity identity)=>source.Session==identity.Session?source:
        (source.OnlinePeers?.Invoke()??[]).FirstOrDefault(peer=>peer.Session==identity.Session&&peer.ChannelId==identity.Channel);
    private static byte[] Frame(byte packetClass,ushort opcode,ushort sequence,byte[] body)
        =>PacketCodec.EncodeGame(PacketDirection.ServerToClient,packetClass,opcode,sequence,body);
}
