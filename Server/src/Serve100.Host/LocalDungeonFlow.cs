using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal static class LocalDungeonFlow
{
    internal static LocalCharacterView ActorView(LocalCharacter character, LocalDungeonStatus status)
        => status == LocalDungeonStatus.SelectorOpened
            ? LocalEntryModule.View(character, LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression, DateTimeOffset.UtcNow).Fatigue)
            : LocalEntryModule.View(character);

    private static byte WisdomDropType(LocalDungeonDefinition definition)=>definition.WisdomReward?.Pool switch
    {3=>6,2=>3,0 or 1=>0,_=>throw new ProtocolException("Wisdom presentation has no frozen reward")};
    internal static byte[] WisdomTicketNotice(uint required)=>LocalServerNoticePackets.Announcement(
        $"时间引导石不足，进入智慧的引导需要{required}个，请补足材料或使用有效通行证。");
    public static async ValueTask<RouteResult> SendAsync(WirePacket packet,LocalDungeonOutcome outcome,RouteContext context,CancellationToken token)
    {
        var selected=outcome.Account.Selected ?? throw new ProtocolException("Dungeon result has no character");
        var actor=ActorView(selected,outcome.Result);
        if(outcome.OperationHopeRemaining is {} hopeCounts)
            await HopeCounters(hopeCounts);
        if(outcome.Run.Gate==LocalRubyCurse.Gate&&outcome.Assets is {} rubyAssets
            &&outcome.Result is LocalDungeonStatus.SelectorOpened or LocalDungeonStatus.EntryStarted)
            foreach(var projection in LocalRubyProjection.Packets(rubyAssets,outcome.Run))
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,projection.Opcode,packet.Sequence,projection.Body),token);
        await context.RecordResultAsync("LocalDungeon"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
        {outcome.Reason,outcome.Rejection,outcome.RequiredEntryLevel,outcome.Run.Phase,outcome.Run.Gate,Character=selected.Id,Dungeon=outcome.Run.Definition?.Id,
            Map=outcome.Run.Scene?.MapId,outcome.Run.InCinematicLayer,outcome.Run.TransitionMode,
            Monsters=outcome.Run.Scene?.Monsters.Length,UI="NOT_OBSERVED"}));
        if(outcome.Result==LocalDungeonStatus.Rejected)
        {
            if(packet.Opcode==16)
            {
                await Reply(16,outcome.Rejection switch
                {
                    LocalDungeonRejection.FatigueUnavailable=>LocalDungeonPackets.EntryFatigueRejected(),
                    LocalDungeonRejection.LevelTooLow=>LocalDungeonPackets.EntryLevelRejected(),
                    _=>LocalDungeonPackets.EntryRejected()
                });
                if(outcome.Rejection==LocalDungeonRejection.ChallengeFameUnavailable)
                    await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(
                        $"名望不足，挑战模式需要名望{LocalFarmingDungeonRules.ChallengeFameRequirement}。"));
                if(outcome.Rejection==LocalDungeonRejection.WisdomTicketUnavailable)await MissingWisdomTickets();
                if(outcome.Rejection is LocalDungeonRejection.WatcherTicketUnavailable or LocalDungeonRejection.WatcherGaugeUnavailable or LocalDungeonRejection.OperationHopeCountUnavailable or LocalDungeonRejection.ContentPhaseLocked)
                    await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(outcome.Reason!));
                if(outcome.Rejection==LocalDungeonRejection.OperationHopeCountInvalid)
                    await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement("代号：希望的入场记录暂时无法校验。"));
            }
            else if(packet.Opcode==15)await Reply(15,LocalEntryPackets.Failure(4));
            else if(packet.Opcode==LocalDungeonPackets.OperationHopeSelectOpcode)await Reply(packet.Opcode,LocalDungeonPackets.OperationHopeSelection(false));
            else if(packet.Opcode==45)await Reply(45,[0,4,0]);
            else if(packet.Opcode!=191)throw new ProtocolException("Loading completion rejected: "+outcome.Reason);
            return new("LocalDungeonRejected",outcome.Reason);
        }
        switch(outcome.Result)
        {
            case LocalDungeonStatus.OperationHopeSelected:
                await Reply(LocalDungeonPackets.OperationHopeSelectOpcode,LocalDungeonPackets.OperationHopeSelection(true));break;
            case LocalDungeonStatus.SceneControl:
                await Notice(170,LocalDungeonPackets.SceneControl(actor.Id,outcome.SceneControlState,outcome.SceneControlKind));break;
            case LocalDungeonStatus.SelectorAcknowledged:
                await Reply(15,LocalEntryPackets.Ack());
                if(outcome.RequiredEntryTickets>0)await MissingWisdomTickets();break;
            case LocalDungeonStatus.SelectorOpened:
                await Reply(15,LocalEntryPackets.Ack());
                // The native solo manager keeps self in slot0 with leader0
                // (03F98595..03F985B1). Entry does not require a synthetic N9 party.
                if(outcome.Run.Gate==LocalAbaddonRules.Gate)await AbaddonAsync(context,packet.Sequence,token);
                await Notice(36,LocalEntryPackets.Fatigue(actor));
                // Keep the PVF challenge row native-selectable. The client
                // must receive the ordinary permission bit so its native
                // anti-evil/fame check can run when the row is clicked.
                // C16 remains the authoritative server rejection path below;
                // a zero permission bit only changes selector visibility and
                // does not represent the 9885 warning.
                await Notice(5,LocalDungeonPackets.Permissions(outcome.Run.Permissions));
                if(outcome.Run.Gate==LocalWatcherRules.Gate)
                    await Notice(2086,LocalWatcherPackets.Gauge(LocalWatcherGaugeRules.Read(selected.Gameplay)));
                await Notice(27,LocalDungeonPackets.SelectorPreparation47());
                if(outcome.RequiredEntryTickets>0)await MissingWisdomTickets();break;
            case LocalDungeonStatus.EntryStarted:
                await SendEntryAsync(outcome,context,packet.Sequence,true,token);
                break;
            case LocalDungeonStatus.EntryResumed:
                // NPC continuation sends C15/C16 directly from the town scene;
                // unlike the normal selector, it has not activated scene2.
                // Reset the loader before the resumed N28/N29, once only after
                // a real resume. EntryReplay must remain ACK16-only.
                if(outcome.Oculus is not null)
                    await Notice(27,LocalDungeonPackets.SelectorPreparation47());
                await SendEntryAsync(outcome,context,packet.Sequence,true,token);break;
            case LocalDungeonStatus.RoomStarted:
                await SendRoomAsync(outcome,context,packet.Sequence,token);break;
            case LocalDungeonStatus.RoomReplay:await Reply(45,LocalEntryPackets.Ack());break;
            case LocalDungeonStatus.Loaded:
                await Reply(37,LocalEntryPackets.Ack());
                await Notice(37,LocalEntryModule.CharacterState(selected));
                await Notice(30,new byte[5]);
                await Notice(120,LocalEntryPackets.TownScene());
                await Notice(36,LocalEntryPackets.Fatigue(actor));
                if(outcome.Run.ReceiptOwner!=Guid.Empty)
                {
                    var scene=outcome.Run.Scene!;
                    ushort first=LocalDungeonNavigation.SceneActorBase(outcome.Run);
                    foreach(var dead in outcome.Run.DeadActors.Where(id=>id>=first&&id<first+scene.Monsters.Length).Order())
                        await Notice(38,LocalDungeonDropPackets.DeathNotice(dead,
                            outcome.Run.GroundDrops.Values.Where(drop=>drop.MonsterActor==dead&&drop.RoomX==scene.X&&drop.RoomY==scene.Y)
                                .OrderBy(drop=>drop.SceneSlot).Select(LocalDungeonDropsModule.Wire).ToArray(),selected.Id));
                    foreach(var dead in outcome.Run.DeadPassiveObjects.Where(row=>row.X==scene.X&&row.Y==scene.Y).OrderBy(row=>row.Code))
                        await Notice(38,LocalDungeonDropPackets.DeathNotice(checked((ushort)dead.Code),
                            outcome.Run.GroundDrops.Values.Where(drop=>drop.MonsterActor==dead.Code&&drop.RoomX==scene.X&&drop.RoomY==scene.Y)
                                .OrderBy(drop=>drop.SceneSlot).Select(LocalDungeonDropsModule.Wire).ToArray(),selected.Id));
                }
                // Opening loads directly from the roster, without town scene1.
                // Native N3/state1 removes self via that scene's container
                // (03434B7D..03434B9A), with no null check before 03E76125.
                // Ordinary dungeon transitions still require their town cleanup.
                if(outcome.Run.Gate!=LocalTutorialRules.Gate||!LocalTutorialRules.Pending(selected))
                    await Notice(3,LocalDungeonPackets.State(actor.Id));
                if(outcome.Run.Visited.Count==1&&LocalOperationHopeMission.Select(outcome.Run) is >0 and var mission)
                    await Reply(31,LocalQuestsPackets.Accepted(mission,1));
                if(outcome.Run.Definition?.WatcherReward?.Intruder is {} intrusion&&outcome.Run.Room is {} loaded)
                {
                    int index=Enumerable.Range(0,loaded.Monsters.Length).FirstOrDefault(i=>loaded.Monsters[i].WatcherIntruder,-1);
                    if(index>=0)await Notice(2088,LocalWatcherPackets.Invaders([new(intrusion.Code,
                        checked((uint)(LocalDungeonNavigation.ActorBase(outcome.Run)+index)),intrusion.Kind)]));
                }
                break;
            case LocalDungeonStatus.EntryReplay:await Reply(16,LocalDungeonPackets.EntryAccepted(actor.Id));break;
            case LocalDungeonStatus.LoadReplay:await Reply(37,LocalEntryPackets.Ack());break;
            case LocalDungeonStatus.Sync:
                await Reply(packet.Opcode,packet.Opcode==143?LocalEntryPackets.BootstrapAccepted():LocalEntryPackets.SyncAccepted());break;
        }
        if(outcome.Result is LocalDungeonStatus.Loaded or LocalDungeonStatus.LoadReplay)
            foreach(var apc in LocalGmApcRules.Followers(outcome.Run))
                await Notice(0x7F42,LocalGmPackets.Apc(apc.Actor,apc.Code,apc.Level,(byte)apc.Faction,outcome.Run.Room!.X,outcome.Run.Room.Y));
        return new("LocalDungeon"+outcome.Result);
        ValueTask Reply(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,op,packet.Sequence,body),token);
        ValueTask HopeCounters(LocalOperationHopeRemaining counts)=>Notice(537,
            LocalEvildomWarPackets.Counters(LocalOperationHopeLayout.Dungeon,counts.Daily,counts.Weekly));
        ValueTask Notice(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,packet.Sequence,body),token);
        ValueTask MissingWisdomTickets()=>Notice(LocalServerNoticePackets.Opcode,WisdomTicketNotice(outcome.RequiredEntryTickets));
    }

    internal static async ValueTask SendRoomAsync(LocalDungeonOutcome outcome,RouteContext context,ushort sequence,CancellationToken token)
    {
        var next=outcome.Run.Scene!;var dungeon=outcome.Run.Definition!;
        var actor=LocalEntryModule.View(outcome.Account.Selected!);
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,45,sequence,LocalEntryPackets.Ack()),token);
        if(outcome.Oculus is {Layout:not null} roomParty)
            await Notice(1770,LocalOculusModule.Rooms(roomParty,outcome.Run));
        if(dungeon.Id==LocalWisdomRules.Dungeon&&outcome.Run.CreateCurrentRoom)
            await Notice(1774,LocalDungeonPackets.WisdomPreparedDrop(WisdomDropType(dungeon)));
        await Notice(29,LocalDungeonPackets.Start(new(dungeon.Id,dungeon.MazeIndex,dungeon.BossX,dungeon.BossY,next.X,next.Y,next.MapId,outcome.Run.Seed,
            next.Monsters.Where(m=>!m.WatcherIntruder).Select(m=>new LocalDungeonWireMonster(m.Code,m.Level,m.Type){AiScriptIndex=m.AiScriptIndex,NativeSpawnIndex=m.NativeSpawnIndex,HellPhase=m.HellPhase}).ToArray(),LocalDungeonNavigation.SceneActorBase(outcome.Run),outcome.Run.CreateCurrentRoom)
            {Companions=next.Companions.Select(c=>new LocalDungeonWireCompanion(c.Code,c.Level,c.Type,c.ScriptIndex)).ToArray(),TransitionMode=outcome.Run.TransitionMode}));
        await Notice(36,LocalEntryPackets.Fatigue(actor));
        ValueTask Notice(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,sequence,body),token);
    }

    internal static async ValueTask SendAutomaticEntryAsync(LocalDungeonOutcome outcome,RouteContext context,CancellationToken token)
    {
        if(outcome is not {Result:LocalDungeonStatus.EntryStarted,Apply:true,Oculus.Phase:LocalOculusPhase.Running}
            ||outcome.Run.Phase!=LocalDungeonPhase.Loading||outcome.Run.RunId!=outcome.Oculus.PartyId)
            throw new ProtocolException("Automatic entry requires the jointly committed Oculus first admission");
        await context.RecordResultAsync("LocalOculusAutomaticEntry",System.Text.Json.JsonSerializer.Serialize(new
            {outcome.Run.RunId,outcome.Oculus.Mode,Dungeon=outcome.Run.Definition!.Id,UI="NOT_OBSERVED"}));
        // Native N27 enters loader scene2 before consuming its empty context.
        // A countdown has no client C16 entry helper to activate that scene;
        // N29 alone can set target34 while the town scene remains active.
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,27,0,
            LocalDungeonPackets.SelectorPreparation47()),token);
        await SendSharedEntryAsync(outcome,context,0,false,token);
    }

    internal static ValueTask SendSharedEntryAsync(LocalDungeonOutcome outcome,RouteContext context,ushort sequence,
        bool acknowledgeEntry,CancellationToken token)=>SendEntryAsync(outcome,context,sequence,acknowledgeEntry,token,restoreBuffEquipment:true);

    internal static async ValueTask SendRecoveredEntryAsync(LocalDungeonOutcome outcome,RouteContext context,ushort sequence,CancellationToken token)
    {
        if(outcome.Result!=LocalDungeonStatus.EntryResumed||outcome.Run.ReceiptOwner==Guid.Empty||!outcome.Run.Current(outcome.Account))
            throw new ProtocolException("Ordinary recovery requires its current committed checkpoint");
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,27,sequence,LocalDungeonPackets.SelectorPreparation47()),token);
        await SendEntryAsync(outcome,context,sequence,false,token,restoreBuffEquipment:true);
    }

    internal static async ValueTask SendWeiyangEntryAsync(LocalDungeonOutcome outcome,LocalWeiyangDungeonInfo info,
        RouteContext context,ushort sequence,CancellationToken token)
    {
        if(outcome is not {Result:LocalDungeonStatus.EntryStarted,Apply:true,Run.WeiyangEntry:not null}
            ||outcome.Run.Phase!=LocalDungeonPhase.Loading||!outcome.Run.Current(outcome.Account))
            throw new ProtocolException("Weiyang entry requires its committed current loading run");
        byte[] dungeonInfo=LocalWeiyangPackets.DungeonInfo(info);
        // C1782 ACK only closes its selector. Reuse the existing native loader preparation,
        // then establish the MDP manager before N28/N29 initialize and populate the map.
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,27,sequence,LocalDungeonPackets.SelectorPreparation47()),token);
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1926,sequence,dungeonInfo),token);
        await SendEntryAsync(outcome,context,sequence,false,token,restoreBuffEquipment:outcome.Run.SharedPartyGeneration!=Guid.Empty);
    }

    private static async ValueTask SendEntryAsync(LocalDungeonOutcome outcome,RouteContext context,ushort sequence,
        bool acknowledgeEntry,CancellationToken token,bool restoreBuffEquipment=false)
    {
        var selected=outcome.Account.Selected??throw new ProtocolException("Dungeon entry has no committed character");
        var actor=LocalEntryModule.View(selected);var definition=outcome.Run.Definition!;
        if(definition.OperationHopeQuota is {} quota)
        {
            var hopeCounts=LocalOperationHopeAdmission.Remaining(selected.Gameplay,quota,DateTimeOffset.UtcNow);
            await Notice(537,LocalEvildomWarPackets.Counters(definition.Id,hopeCounts.Daily,hopeCounts.Weekly));
        }
        var room=outcome.Run.Room??definition.Start;
        var run=new LocalDungeonWireRun(definition.Id,definition.MazeIndex,definition.BossX,definition.BossY,
            room.X,room.Y,room.MapId,outcome.Run.Seed,room.Monsters.Where(m=>!m.WatcherIntruder).Select(m=>new LocalDungeonWireMonster(m.Code,m.Level,m.Type){AiScriptIndex=m.AiScriptIndex,NativeSpawnIndex=m.NativeSpawnIndex,HellPhase=m.HellPhase}).ToArray(),LocalDungeonNavigation.ActorBase(outcome.Run))
            {Companions=room.Companions.Select(c=>new LocalDungeonWireCompanion(c.Code,c.Level,c.Type,c.ScriptIndex)).ToArray(),
                Difficulty=definition.Difficulty,ChallengeStage=definition.ChallengeStage,
                Wisdom=definition.Id is LocalWisdomRules.Dungeon or LocalWatcherRules.Dungeon or LocalWatcherRules.EndGuide,HellType=definition.WisdomReward?.Pool switch {3=>6,2=>3,_=>(byte)0}};
        // Native solo and Oculus identities survive loading. Only legacy scene
        // display compatibility needs the remove/rebind pair.
        if(outcome.Oculus is null&&!context.NativePartyNotices)
            await Notice(9,LocalActorProjection.ActorDisplayRemove(context,actor,false));
        if(acknowledgeEntry)await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,16,sequence,
            LocalDungeonPackets.EntryAccepted(actor.Id)),token);
        // N124's opening helper sends C15/C16 from the roster scene. Neither
        // that helper nor successful ACK16 activates loader scene2. Start it
        // only after real admission, before N28/N29; never during bootstrap or
        // an EntryReplay, which would reset an already active opening.
        if(outcome.Result==LocalDungeonStatus.EntryStarted&&outcome.Run.Gate==LocalTutorialRules.Gate
            &&LocalTutorialRules.Pending(selected))
            await Notice(27,LocalDungeonPackets.SelectorPreparation47());
        if((definition.Id is LocalWisdomRules.Dungeon or LocalWatcherRules.Dungeon or LocalWatcherRules.EndGuide)&&outcome.Assets is {} assets)await Notice(13,LocalAssetsModule.BagPacket(assets));
        if(LocalWatcherRules.Supported(definition.Id))
            await Notice(2086,LocalWatcherPackets.Gauge(LocalWatcherGaugeRules.Read(selected.Gameplay)));
        if(definition.Abaddon)await AbaddonAsync(context,sequence,token);
        await Notice(5,LocalDungeonPackets.Permissions([definition.Id]));
        await Notice(2,LocalActorProjection.Mode0(context,actor));
        await Notice(2,LocalActorProjection.Mode1(context,actor));
        if(definition.Tournament is not null)
        {
            await Notice(372,LocalTournamentModule.Information(outcome.Run));
            await Notice(373,LocalTournamentPackets.Map(definition.Tournament.ArenaMapId,outcome.Run.Seed));
        }
        else
        {
            // Full snapshots precede a real scene transition. They are never
            // sent as a sparse/full-zero refresh after a committed death.
            // Native Oculus scene entry rebuilds its start/final defaults.
            if(outcome.Oculus is {Layout:not null} layoutParty)
                await Notice(1770,LocalOculusModule.Rooms(layoutParty,outcome.Run));
            await Notice(28,LocalDungeonPackets.Info(run));
            if(definition.Id==LocalWisdomRules.Dungeon)
                await Notice(1774,LocalDungeonPackets.WisdomPreparedDrop(WisdomDropType(definition)));
            await Notice(29,LocalDungeonPackets.Start(run));
        }
        await Notice(36,LocalEntryPackets.Fatigue(actor));
        await Notice(2,LocalActorProjection.Mode1(context,actor,full:true));
        // Timer and party deliveries rebuild each recipient's actor outside their request wrapper.
        // Mode1 retains the buff skill but clears its equipment bindings.
        if(restoreBuffEquipment&&LocalBuffRegistrationModule.EntryEquipment(outcome.Account,context.Session,outcome.Assets,context.Client110Bridge) is {} equipment)
            await Notice(1360,equipment);
        foreach(var row in LocalSpecialAssetsModule.RuneRefresh(selected))await Notice(row.Opcode,row.Body);
        if(outcome.Oculus is null&&!context.NativePartyNotices)await Notice(9,LocalActorProjection.ActorDisplayAdd(context,actor,false));
        await Notice(120,LocalEntryPackets.TownScene());
        if(outcome.Oculus is {} party)await Notice(1771,LocalOculusModule.RunningState(party));
        if(outcome.OculusEntryCounts is {} counts)await Notice(1769,LocalOculusModule.EntryCounters(counts));
        ValueTask Notice(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
    }
    private static async ValueTask AbaddonAsync(RouteContext context,ushort sequence,CancellationToken token)
    {
        var result=await context.Session.SubmitAsync(new LocalAbaddonViewCommand(),token);
        var view=result.Outcome as LocalAbaddonViewOutcome??throw new ProtocolException("Abaddon account view is absent");
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var rows=view.Characters.Select(row=>new LocalAbaddonWireCharacter(account.Characters.Single(c=>c.Id==row.Character).StorageSlot,
            row.Name,row.Floors,row.Registered,row.Charged,row.Rewarded)).ToArray();
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1722,sequence,LocalAbaddonPackets.First(rows)),token);
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1772,sequence,LocalAbaddonPackets.Second(rows)),token);
    }
}
