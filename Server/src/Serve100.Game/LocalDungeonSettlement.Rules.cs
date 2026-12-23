using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public static class LocalDungeonSettlementRules
{
    // Other dungeons may report zero here because a separate admission owner charges fatigue.
    internal static bool RetryWithoutFatigue(LocalDungeonDefinition? definition)
        =>definition?.Abaddon==true||LocalGuildDungeonRules.Supported(definition?.Id??0)
            ||definition is {Id:LocalDungeonCommerceRules.LostLandDungeonId,EntryFatigueCost:0,RoomFatigueCost:0,MaterialEntryCost:null};

    public static LocalDungeonRechallengeStatus? Rechallenge(LocalCharacter character,LocalAssetsSnapshot assets,
        LocalDungeonDefinition? definition,DateTimeOffset when,bool client110Bridge=false)
    {
        if(definition is not null&&Client110AdvancedClearCards.UsesPvfEplpButtonMap(definition.Id))
            return LocalDungeonRechallengeStatus.Allowed;
        if(definition is not null&&Client110AdvancedClearCards.SupportsReturnToTownOnlyRechallenge(definition.Id))
            return LocalDungeonRechallengeStatus.EntryCostUnavailable;
        if(definition is null)return null;
        bool knownRechallenge=definition.Id is LocalWisdomRules.Dungeon or LocalWatcherRules.Dungeon or LocalWatcherRules.EndGuide
            or LocalDungeonCombatRules.ArbitratorDungeonId or >=100003295u and <=100003297u
            or 400002192u or 400002193u;
        if(!knownRechallenge&&!client110Bridge)return null;
        ushort fatigue=LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression,when).Fatigue;
        if(definition.Id==LocalOperationHopeAdmission.Dungeon)
            return OperationHopeRetry(character.Gameplay,definition,fatigue,when);
        bool fatigueAvailable=fatigue>0;
        if(definition.MaterialEntryCost is {} matCost)
        {
            if(matCost.TryPlanAdmission(assets,when,fatigueAvailable,out _,out _,out _))
                return LocalDungeonRechallengeStatus.Allowed;
            return !fatigueAvailable
                ?LocalDungeonRechallengeStatus.FatigueUnavailable
                :LocalDungeonRechallengeStatus.EntryCostUnavailable;
        }
        if(RetryWithoutFatigue(definition))
            return LocalDungeonRechallengeStatus.Allowed;
        if(!fatigueAvailable)
            return LocalDungeonRechallengeStatus.FatigueUnavailable;
        if(definition.Id==LocalWisdomRules.Dungeon)
            return LocalWisdomRules.TryEntryDebitsAt(assets,definition.EntryTicketCount,definition.WisdomPasses,out _,definition.WisdomMaterials,definition.ExtraWisdomMaterialIds,when)
                ?LocalDungeonRechallengeStatus.Allowed:LocalDungeonRechallengeStatus.EntryCostUnavailable;
        if(definition.Id is LocalWatcherRules.Dungeon or LocalWatcherRules.EndGuide)
        {
            var watcher=definition.Watcher??throw new InvalidDataException("Rechallenge requires the prepared Watcher admission policy");
            if(watcher.EndGuide&&LocalWatcherGaugeRules.Read(character.Gameplay)<watcher.RequiredGauge)
                return LocalDungeonRechallengeStatus.EntryCostUnavailable;
            return LocalWatcherTicketRules.TrySelect(assets,watcher.Tickets,when,out _)
                ?LocalDungeonRechallengeStatus.Allowed:LocalDungeonRechallengeStatus.EntryCostUnavailable;
        }
        return LocalDungeonRechallengeStatus.Allowed;
    }
    internal static LocalDungeonRechallengeStatus OperationHopeRetry(LocalGameplayProfile profile,
        LocalDungeonDefinition definition,ushort fatigue,DateTimeOffset when)
    {
        if(fatigue==0||definition.OperationHope is {} layout&&fatigue<layout.MinimumFatigue)
            return LocalDungeonRechallengeStatus.FatigueUnavailable;
        if(definition.OperationHopeQuota is not {} quota)
            return LocalDungeonRechallengeStatus.EntryCostUnavailable;
        // A retry hint must never spend a visit or invalidate a completed card claim.
        try
        {
            var remaining=LocalOperationHopeAdmission.Remaining(profile,quota,when);
            return remaining.Daily>0&&remaining.Weekly>0
                ?LocalDungeonRechallengeStatus.Allowed:LocalDungeonRechallengeStatus.EntryCostUnavailable;
        }
        catch(InvalidDataException){return LocalDungeonRechallengeStatus.EntryCostUnavailable;}
    }
    public const string SpecificPaidPolicy="PVFSpecificPaidCard/v1";
    public const string ChallengePremiumPolicyPrefix="LocalFarmingChallengeResourcePremium/v1";
    // The matched native phase4 displays four seconds (04D32391..04D323C7).
    // The local single-player server owns timeout selection; this clock starts
    // at the first C70, after Oculus movie completion, never at boss death.
    public static readonly TimeSpan FreeCardSelectionTime=TimeSpan.FromSeconds(4);
    public static bool CardTimeoutDue(LocalDungeonSettlementState? state,LocalDungeonState? run,TimeProvider time)
        =>state is {ResultSent:true,LayoutSent:true,EmptyCardRevealed:false,FreeCardTimeoutBlocked:false,ExitOption:null,FreeCardOpenedAt:{} opened}
            && run is {DungeonCleared:true,Phase:LocalDungeonPhase.Ready} && state.RunId==run.RunId
            && time.GetTimestamp()>=opened && time.GetElapsedTime(opened,time.GetTimestamp())>=FreeCardSelectionTime;
    public const string Version="local100-settlement-v1-no-generated-card-awards";
    public static string EntryKey(LocalDungeonState run)=>EntryKey(run.FactOwner,run.FactEpoch,run.CharacterId,run.RunId);
    internal static string EntryKey(Guid owner,long epoch,ushort character,Guid runId)
        =>$"dungeon-settlement:v1:{owner:N}:{epoch}:{character}:{runId:N}:entry";
    public static string ResultKey(LocalDungeonState run)=>$"dungeon-settlement:v1:{run.FactOwner:N}:{run.FactEpoch}:{run.CharacterId}:{run.RunId:N}:result";
    public static string FreeCardKey(LocalDungeonState run)=>$"dungeon-free-card:v1:{run.FactOwner:N}:{run.FactEpoch}:{run.CharacterId}:{run.RunId:N}";
    public static string PaidCardKey(LocalDungeonState run)=>$"dungeon-empty-paid-card:v1:{run.FactOwner:N}:{run.FactEpoch}:{run.CharacterId}:{run.RunId:N}";
    public static LocalDungeonMonster ConfirmationTarget(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalDungeonState run,LocalDungeonBossConfirmationCommand command)
    {
        var body=command.CompleteBody;
        if(body.IsDefault || body.Length!=39 || BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan())!=command.ReportedOwnerKey
            || BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan()[2..])!=command.Actor
            || BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan()[4..])!=0 || body[12]!=0)
            throw new InvalidDataException("Object confirmation differs from its complete native input");
        bool partyBoss=run.Death is not null&&LocalOperationHopeAdmission.IsWeiyangPartyRun(run)
            &&LocalWeiyangCompletion.IsFinalBoss(run,command.Actor)&&(run.DungeonCleared||command.PartyMirror);
        if(!run.Current(account) || run.RunId==Guid.Empty || run.Phase!=LocalDungeonPhase.Ready
            || account.Selected is not {Gameplay.Initialized:true} selected || (run.Death is not null||selected.Gameplay.Progression.Hp==0)
                &&!partyBoss&&!(run.DungeonCleared&&LocalGuildPartyDungeonCombatRules.DefeatedMember(account,assets,run))
            || !assets.Current(account) || run.Definition is not {} definition
            || definition.ResourceHash is not {Length:64} || !definition.ResourceHash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Object confirmation requires a living player in a current loaded run");
        var currentSceneRoom=LocalDungeonCinematicClear.SettlementRoom(run);
        var room=EffectiveSettlementRoom(run);
        bool loadedRoom=room is not null&&(run.InitializedRooms.Contains((room.X,room.Y))
            ||LocalDungeonCombatRules.IsGaeBolgPhase4Dungeon(definition)&&currentSceneRoom is not null&&run.InitializedRooms.Contains((currentSceneRoom.X,currentSceneRoom.Y)));
        bool noblesseScriptedOwner=definition.Id is (>=400001974u and <=400002065u) or 100003315u
            && command.ReportedOwnerKey is 0 or ushort.MaxValue;
        if(room is null || room.Monsters.IsDefault
            || !loadedRoom
            || (!noblesseScriptedOwner
                && (command.ReportedOwnerKey is 0 or ushort.MaxValue
                    || command.ReportedOwnerKey!=selected.Id&&!LocalGuildPartyDungeonCombatRules.Member(run,command.ReportedOwnerKey))))
            throw new InvalidDataException("Object confirmation attribution or loaded room is invalid");
        // 剧本/剧情 Boss 房没有可确认的生成物（空房或全非阻塞 spawn，如 3260 黄金矿洞
        // map70107 只有友方 NPC）：权威确认目标是 actor 0，只要求本房没有任何阻塞 spawn。
        if(command.Actor==0)
        {
            if(room.Monsters.Any(m=>m.BlocksRoom))
                throw new InvalidDataException("Object confirmation is outside this room's generated spawn");
            return new LocalDungeonMonster(0,1,3,false);
        }
        int index=command.Actor-LocalDungeonNavigation.ActorBase(run with {Room=room});
        if(command.Actor is 0 or ushort.MaxValue || index<0 || index>=room.Monsters.Length || room.Monsters[index].Type>3)
            throw new InvalidDataException("Object confirmation is outside this room's generated spawn");
        if(run.DeadActors.Contains(command.Actor))
        {
            // 剧情电影层与基础房共享 actor 空间，但死亡收据冻结在基础房的 map 上
            // （诺伊佩拉 70168 与电影层 70171）。未央/阿文图斯/智慧及 110CN 独立剧情层
            // 各自拥有独立 actor 编号与层 MapId 收据，校验必须留在当前剧情层。
            var receiptRoom=run.InCinematicLayer&&!LocalWeiyangStory.Loaded(run)&&!LocalAventusStory.Loaded(run)&&!LocalWisdomStory.Loaded(run)
                ?LocalDungeonNavigation.OrderedRooms(definition).FirstOrDefault(r=>r.X==room.X&&r.Y==room.Y)??room
                :room;
            LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,receiptRoom,command.Actor);
        }
        return room.Monsters[index];
    }
    public static void ValidateConfirmationDeaths(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        // 100000xxx 新副本及 110CN 剧情连接迷宫的层内/ACT 收尾死亡收据与普通房 actor 空间重叠，逐条回放会误判；
        // 收据在提交时已校验，这里直接信任，避免结算被误拒。
        if((run.Definition?.Id>=100000000||run.Definition?.Client110RelaxedStory==true)&&run.Definition.Id!=400000186&&run.Definition.Id!=LocalAventusStory.Dungeon)return;
        var known=new HashSet<ushort>();
        foreach(var room in LocalDungeonStoryLayers.CombatRooms(run.Definition!))
        {
            int offset=LocalDungeonNavigation.ActorBase(run with {Room=room});
            for(int i=0;i<room.Monsters.Length;i++)
            {
                ushort actor=checked((ushort)(offset+i));known.Add(actor);
                if(!run.DeadActors.Contains(actor))continue;
                if(room.Monsters[i].Type>3)throw new InvalidDataException("Unknown category in the committed spawn");
                LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);
            }
        }
        if(run.DeadActors.Any(actor=>!known.Contains(actor)))
            throw new InvalidDataException("Committed deaths contain an unknown generated actor");
    }
    public static uint RewardWeight(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        uint weight=0;
        foreach(var room in LocalDungeonStoryLayers.CombatRooms(run.Definition!))
        {
            int offset=LocalDungeonNavigation.ActorBase(run with {Room=room});
            var layer=LocalDungeonNavigation.SkyTowerCombatLayer(run.Definition!,room);
            bool loadedLayer=layer is not null&&run.Room==layer&&run.Phase==LocalDungeonPhase.Ready
                &&run.InitializedRooms.Contains((room.X,room.Y))&&!run.InCinematicLayer;
            int count=loadedLayer?Math.Max(room.Monsters.Length,layer!.Monsters.Length):room.Monsters.Length;
            for(int i=0;i<count;i++)
            {
                ushort actor=checked((ushort)(offset+i));
                if(!run.DeadActors.Contains(actor))continue;
                var origin=room;
                if(loadedLayer)
                {
                    if(!assets.Receipts.TryGetValue(LocalDungeonCombatRules.DeathKey(run,room,actor),out var receipt))
                        throw new InvalidDataException("Shared battle actor has no permanent death receipt");
                    LocalDungeonDeathReceiptInput input;
                    try{input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)
                        ??throw new InvalidDataException("Shared battle death input is absent");}
                    catch(JsonException error){throw new InvalidDataException("Shared battle death input is malformed",error);}
                    // The persisted map selects only a registered source context.
                    // ReadCommittedDeath still verifies its actor, original C39 and boss dependency.
                    origin=input.MapId==room.MapId?room:input.MapId==layer!.MapId?layer
                        :throw new InvalidDataException("Shared battle death names an unregistered map");
                    if(i>=origin.Monsters.Length)throw new InvalidDataException("Shared battle death is outside its original spawn list");
                }
                var death=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,origin,actor);
                if(death.CleanupBossActor!=0||death.ScriptedRemoval||death.UnattributedDeath)continue;
                weight=checked(weight+(origin.Monsters[i].Type==3?4U:origin.Monsters[i].Type is 1 or 2?2U:1U));
            }
        }
        return weight;
    }
    public static bool IsGraveyardTerminal(LocalDungeonState run)
        =>run.Definition is {Id:35,MazeIndex:1,BossX:5,BossY:0} graveyard
            &&graveyard.QuestConnections.SetEquals([3243])
            &&run.Room is {MapId:91428,X:5,Y:0,Monsters.Length:2} terminal
            &&terminal.Monsters[0] is {Code:50077,Level:36,Type:0,BlocksRoom:false}
            &&terminal.Monsters[1] is {Code:70216,Level:36,Type:3,Dummy:true,BlocksRoom:true}
            &&terminal.CinematicDestroys.Length==1
            &&terminal.CinematicDestroys[0] is {Index:1,Movie:314,TriggerIndex:null};
    public static bool CinematicClearSupported(LocalDungeonState run)
    {
        if(LocalDungeonCombatRules.PassiveQuestTerminal(run))return true;
        if(IsGraveyardTerminal(run))return true;
        if(run.Definition is not {} definition||run.Room is not {Monsters.Length:1} room
            ||room.Monsters[0] is not {Code:260,Type:3,Dummy:true}
            ||room.CinematicDestroys.Length!=1||room.CinematicDestroys[0] is not {Index:0,TriggerIndex:null})return false;
        return (definition.Id,definition.MazeIndex,room.MapId,room.CinematicDestroys[0].Movie) switch
        {
            (24,2,53486,227)=>definition.QuestConnections.SetEquals([3204]),
            (25,3,53500,217)=>definition.QuestConnections.SetEquals([3206]),
            _=>false
        };
    }
    // 空/全非阻塞 Boss 房的 actor0 确认只要求"本房间没有任何已提交死亡"；整局
    // DeadActors 会累积前面房间的正常击杀（如王的书库195 maze5：打完前八间后进入
    // 空舞台 Boss 房），不能按全局为空判断，否则空房永远不合成结算（I-0125）。
    public static bool ScriptedRoomUndamaged(LocalDungeonState run,LocalDungeonRoom room)
    {
        int first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        int count=room.Monsters.Length+room.Companions.Length;
        for(int index=0;index<count;index++)
            if(run.DeadActors.Contains(checked((ushort)(first+index))))return false;
        return true;
    }
    // 剧本清场 Boss 房：房间里没有任何阻塞 spawn（空房，或只有一个友方 NPC），进入即
    // 已清房通关。客户端不把它当 Boss、也永远不发 C117，服务端必须自己合成一条原生
    // 确认才能进结算（3260 黄金矿洞 map70107 只有友方 NPC 66417）。
    public static bool ScriptedClearSupported(LocalDungeonState run)=>run.DungeonCleared
        &&run.Definition is {} definition&&run.Room is {} room
        &&room.X==definition.BossX&&room.Y==definition.BossY
        &&room.Monsters.All(m=>!m.BlocksRoom)&&ScriptedRoomUndamaged(run,room);
    // 到底该用谁做结算确认目标：
    // 1) 全非阻塞 spawn 的空房 → actor 0；
    // 2) 电影销毁的剧本 Boss 房（格兰迪 104 map76617 唯一阻塞怪是 Type0 61273 + movie2521）
    //    → 那只怪自己（它的电影销毁收据 `DungeonCleared` 就是通关事实）；
    // 3) 通关用假 Boss(75100)独自占据 Boss 房（Type0 占位怪，客户端不把它当 Boss、
    //    击杀后不发 C117，倒悬的瞭望台 190 map70355、疑惑之村 53/maze2 map76387）
    //    → 假 Boss 自己（普通击杀收据就是通关事实）；
    // 4) 有真 Type3 Boss → null，交回客户端 C117。
    public static ushort? ScriptedSettlementActor(LocalDungeonState run)
    {
        if(LocalWeiyangStory.TerminalRoom(run)&&run.DungeonCleared)
        {
            ushort terminal=LocalDungeonNavigation.ActorBase(run with {Room=LocalWeiyangStory.Room(run)});
            return run.DeadActors.Contains(terminal)?terminal:null;
        }
        if(!run.DungeonCleared||run.Definition is not {} definition||run.Room is null
            ||EffectiveSettlementRoom(run) is not {} room)return null;
        if(room.X!=definition.BossX||room.Y!=definition.BossY)return null;
        if(room.Monsters.All(m=>!m.BlocksRoom)&&ScriptedRoomUndamaged(run,room))return 0;
        // A late, committed non-blocking story boss may not prompt native C117.
        // Fold it into the normal settlement entry, not a parallel reward path.
        if(LocalDungeonCombatRules.MixedStoryTerminalActor(run,room) is ushort mixedTerminal
            &&run.ClearedRooms.Contains((room.X,room.Y))&&run.DeadActors.Contains(mixedTerminal))
            return mixedTerminal;
        int first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        if(LocalDungeonCinematicClear.Mapped(room)&&room.Monsters.All(m=>m.Type!=3)
            &&LocalDungeonCombatRules.RoomCleared(run,room))
            for(int i=0;i<room.Monsters.Length;i++)
                if(room.Monsters[i].BlocksRoom&&run.DeadActors.Contains(checked((ushort)(first+i))))return checked((ushort)(first+i));
        // 三觉/剧情脚本终端占位 Boss（如 100000194 任务 6422 的 107009972 dummy Type3）：
        // 电影层销毁提交 DungeonCleared 后，110CN 客户端直接发 C46 不发 C117，需以该已提交死亡收据合成结算入口。
        if(room.Monsters.Length>0&&room.Monsters[0] is {Type:3,Dummy:true,BlocksRoom:true} terminalMonster
            &&LocalDungeonScriptTerminal.IsTarget(run,room,terminalMonster))
        {
            ushort terminalActor=checked((ushort)first);
            if(run.DeadActors.Contains(terminalActor))return terminalActor;
        }
        // 110CN 核心 Boss / 隐藏占位怪任务格 / 盖波加 F4 4 阶段（无 Type3 或部分客户端不发 C117）：
        // 以房间内已死亡核心怪或最后一只已死亡阻塞怪合成结算入口。
        if(LocalDungeonCombatRules.Client110CoreBossCleared(run,room)
            &&(definition.Id is 100003325u
                or 400001974u or 400001978u or 400001985u or 400001986u
                or 400002003u or 400002004u or 400002005u or 400002006u or 400002008u or 400002009u
                or 400002011u or 400002012u or 400002013u or 400002014u or 400002065u))
        {
            for(int i=room.Monsters.Length-1;i>=0;i--)
            {
                ushort actor=checked((ushort)(first+i));
                if(run.DeadActors.Contains(actor))return actor;
            }
        }
        // 110CN 全阻塞普通怪清场 Boss 房（贵族机要 12 张普通格 / 均衡仲裁者 / 盖波加 F4）：
        // 房间内无 Type3 Boss，客户端清完怪后不发 C117，使用该房最后一只已死亡阻塞怪合成结算入口。
        if(LocalDungeonCombatRules.AllClearNonBossRoom(definition,room)
            &&LocalDungeonCombatRules.RoomCleared(run,room))
        {
            for(int i=room.Monsters.Length-1;i>=0;i--)
            {
                if(!room.Monsters[i].BlocksRoom)continue;
                ushort actor=checked((ushort)(first+i));
                if(run.DeadActors.Contains(actor))return actor;
            }
            return null;
        }
        // 通关占位怪 Boss 房（阻塞生成物全是 [dummy][boss]，模板 Type0/Type3 都可能）：
        // 客户端不把它们当 Boss、击杀后不发 C117；用其中一条已提交的普通击杀收据做确认目标。
        if(LocalDungeonCombatRules.DungeonClearPlaceholderRoom(definition,room))
        {
            for(int i=0;i<room.Monsters.Length;i++)
            {
                if(!room.Monsters[i].BlocksRoom||!room.Monsters[i].Dummy)continue;
                ushort placeholder=checked((ushort)(first+i));
                if(run.DeadActors.Contains(placeholder))return placeholder;
            }
            return null;
        }
        // 全非阻塞占位 Boss 房（[monster team] 0，夜之摩天楼中心 291100374 map292106200）：
        // 任务目标 dummy Type3 死亡/被剧本移除后房间通关，客户端不发 C117（没有可当 Boss
        // 的阻塞 spawn）。用它自己的已提交死亡收据作为确认目标补结算。
        if(room.Monsters.Length>0&&room.Monsters.All(m=>!m.BlocksRoom))
        {
            for(int i=0;i<room.Monsters.Length;i++)
            {
                if(room.Monsters[i] is not {Type:3,Dummy:true})continue;
                ushort actor=checked((ushort)(first+i));
                if(run.DeadActors.Contains(actor))return actor;
            }
        }
        // 没有 Type3 Boss 的 Boss 房只靠单只脚本标记怪（Type0，如诞生之圣所5109
        // map312116 的 74669）触发通关：只对白名单副本放行（与 DungeonClearEvidence 一致）。
        if(LocalDungeonCombatRules.MarkerRoomClear(definition,room,
            i=>run.DeadActors.Contains(checked((ushort)(first+i)))))
        {
            for(int i=0;i<room.Monsters.Length;i++)
                if(room.Monsters[i].BlocksRoom)return checked((ushort)(first+i));
        }
        for(int i=0;i<room.Monsters.Length;i++)
        {
            if(!room.Monsters[i].BlocksRoom)continue;
            // 有真正的 Type3 Boss 时不能用这条：那是客户端发 C117 的正常房。
            if(room.Monsters[i].Type>=3)return null;
            if(LocalDungeonCinematicDestroy.Rule(room,i) is null)return null;
            ushort actor=checked((ushort)(first+i));
            return run.DeadActors.Contains(actor)?actor:null;
        }
        return null;
    }
    public static ushort CinematicClearActor(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(!CinematicClearSupported(run))throw new InvalidDataException("No supported hidden cinematic terminal");
        if(LocalDungeonCombatRules.PassiveQuestTerminal(run))
        {
            RequirePassiveTerminalClear(account,assets,run);
            return 0; // No generated boss exists in this resource room.
        }
        ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(run)+run.Room!.CinematicDestroys.Single().Index));
        var death=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,run.Room!,actor);
        if(!death.ScriptedRemoval||!death.DungeonCleared||death.ExperienceAward!=0)
            throw new InvalidDataException("Cinematic terminal lacks committed zero-credit clear proof");
        return actor;
    }
    private static void RequirePassiveTerminalClear(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(!LocalDungeonCombatRules.PassiveQuestTerminal(run)||!run.DungeonCleared
            ||LocalDungeonCombatRules.ReadCommittedPassiveDeath(account,assets,run,run.Room!,LocalDungeonCombatRules.PassiveTerminalCode(run)) is null)
            throw new InvalidDataException("Passive terminal lacks its committed terminal object");
        var receipt=assets.Receipts[LocalDungeonCombatRules.PassiveKey(run,run.Room!,LocalDungeonCombatRules.PassiveTerminalCode(run))];
        var result=JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptResult>(receipt.Result)!;
        if(!result.QuestChanged||result.ClearElapsedMilliseconds is null
            ||result.ClearElapsedMilliseconds!=run.ClearElapsedMilliseconds||result.ExperienceAward!=0
            ||!result.Drops.IsEmpty||!receipt.Grants.IsEmpty)
            throw new InvalidDataException("Passive terminal lacks its zero-reward clear receipt");
    }
    // 机械崛起：开战（100003219）的 [boss map] 指向空占位房 (6,6)，真实三龙位于 (2,1)/(5,3)/(2,5)，
    // 玩家击杀第 3 条龙时处于任一龙房内，结算校验需认可三龙房为合法终结房间。
    public static bool IsPreBakalDragonRoom(LocalDungeonDefinition definition,LocalDungeonRoom room)
        =>definition.Id==100003219u&&((room.X==2&&room.Y==1)||(room.X==5&&room.Y==3)||(room.X==2&&room.Y==5));
    /// <summary>
    /// 解析用于结算确认与 Proof 校验的权威终结房：
    /// 代号：盖波加 F4 3/4 阶段 (100003325 Maze 1) 四面绕身战斗允许玩家在 (1,0)/(2,0)/(3,0) 任意一面击杀
    /// 属于 Boss 房 (0,0) 的 109015730/109015736，统一解析回 Boss 房 (0,0) 以匹配死亡收据。
    /// </summary>
    public static LocalDungeonRoom? EffectiveSettlementRoom(LocalDungeonState run)
    {
        var baseRoom=LocalDungeonCinematicClear.SettlementRoom(run);
        if(LocalDungeonCombatRules.IsGaeBolgPhase4Dungeon(run.Definition)
            &&run.Definition!.Rooms.FirstOrDefault(r=>r.X==run.Definition.BossX&&r.Y==run.Definition.BossY) is {} bossRoom)
            return bossRoom;
        return baseRoom;
    }
    public static LocalDungeonSettlementReceiptInput Proof(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalDungeonState run,ushort bossActor,ImmutableArray<byte> body,LocalOculusClearQualification? oculus=null)
    {
        var currentSceneRoom=LocalDungeonCinematicClear.SettlementRoom(run);
        var room=EffectiveSettlementRoom(run);
        bool loadedRoom=room is not null&&(run.InitializedRooms.Contains((room.X,room.Y))
            ||LocalDungeonCombatRules.IsGaeBolgPhase4Dungeon(run.Definition)&&currentSceneRoom is not null&&run.InitializedRooms.Contains((currentSceneRoom.X,currentSceneRoom.Y)));
        if(!run.Current(account) || run.RunId==Guid.Empty || run.Phase!=LocalDungeonPhase.Ready
            || account.Selected is not {Gameplay.Initialized:true} selected || (run.Death is not null||selected.Gameplay.Progression.Hp==0)
                &&!LocalGuildPartyDungeonCombatRules.DefeatedMember(account,assets,run)
            || !assets.Current(account) || run.Definition is not {} definition || room is null
            || !loadedRoom
            || !(room.X==definition.BossX && room.Y==definition.BossY || IsPreBakalDragonRoom(definition,room))
            || !run.DungeonCleared || !(LocalDungeonCombatRules.RoomCleared(run,room)
                ||LocalDungeonCombatRules.CityLordBossesDefeated(run,room)
                ||LocalDungeonCombatRules.Client110CoreBossCleared(run,room))
            || run.MonsterExperienceTotals.IsDefault || run.MonsterExperienceTotals.Length!=4 || body.IsDefaultOrEmpty || body.Length>4096)
            throw new InvalidDataException("No living loaded player with committed boss-room completion");
        if(LocalOculusRewardRules.Supported(definition.Id))
            LocalOculusClearRules.Validate(oculus??throw new InvalidDataException("Oculus clear lacks its retained challenge proof"),run);
        else if(oculus is not null)throw new InvalidDataException("Ordinary settlement received an Oculus clear proof");
        // 100000xxx 新副本（奥兹玛/剧情线）的 Boss 房常用假 Boss/剧情收尾，死亡收据里
        // 带 ACT 清场与层内 actor 重叠，逐条回放会误判而卡结算（100000326/100000618 等）。
        // 本地服务端的击杀事实已由 C117 清场确认，这里直接生成结算证明。
        if(oculus is null&&definition.Id>=100000000&&definition.Id!=400000186)
            return new(Version,run.FactOwner,run.FactEpoch,run.CharacterId,run.RunId,definition.Id,definition.MazeIndex,room.MapId,
                bossActor,definition.ResourceHash,run.ClearElapsedMilliseconds,run.MonsterExperienceTotals,Convert.ToBase64String(body.AsSpan()));
        // 剧本/剧情 Boss 房没有 Type3 生成物：无阻塞 spawn、进入即清场，权威 boss actor 为 0。
        // 此时跳过 Type3 生成物校验，但仍校验已清房、资源 hash、总数与"没有别的死亡"。
        bool passiveTerminal=LocalDungeonCombatRules.PassiveQuestTerminal(run)&&bossActor==0;
        if(passiveTerminal)RequirePassiveTerminalClear(account,assets,run);
        bool scriptedClear=bossActor==0&&room.Monsters.All(m=>!m.BlocksRoom)&&ScriptedRoomUndamaged(run,room);
        // 遗忘之森(7157)：4 只 Type0 脚本怪全死、其中一只带 DungeonCleared 收据，且在
        // 剧情层里——它没有 Type3 Boss，但确实是一整间脚本场的通关。
        bool forgottenForestClear=LocalDungeonCombatRules.ForgottenForestRoom(definition,room)
            &&run.InCinematicLayer&&run.InitializedLayers.Contains((room.X,room.Y))
            &&LocalDungeonCombatRules.ForgottenForestClearVictim(account,assets,run)==bossActor;
        if(!scriptedClear&&!passiveTerminal)
        {
            int bossIndex=bossActor-LocalDungeonNavigation.ActorBase(run with {Room=room});
            // 通关占位怪（dummy Boss）独自占据 Boss 房时客户端不发 C117，普通击杀收据
            // 就是通关事实（倒悬的瞭望台 190、钢铁之臂 192、能源熔炉 193 等新副本迷宫）。
            bool placeholderClear=bossIndex>=0&&bossIndex<room.Monsters.Length
                &&room.Monsters[bossIndex].BlocksRoom
                &&(room.Monsters[bossIndex].Dummy||room.Monsters[bossIndex].Code==LocalDungeonCombatRules.DungeonClearFakeBossCode)
                &&run.DeadActors.Contains(bossActor)
                &&LocalDungeonCombatRules.DungeonClearPlaceholderRoom(definition,room);
            if(!placeholderClear&&(bossIndex<0 || bossIndex>=room.Monsters.Length || !run.DeadActors.Contains(bossActor)))
                throw new InvalidDataException("Boss confirmation is outside this run's committed spawn");
            // 单只 Type0 脚本标记 Boss（诞生之圣所5109 map312116 的74669）：只对白名单副本放行，
            // 与 DungeonClearEvidence 同一约束。
            bool markerClear=bossIndex>=0&&bossIndex<room.Monsters.Length
                &&room.Monsters[bossIndex] is {Type:0,BlocksRoom:true,Dummy:false}
                &&run.DeadActors.Contains(bossActor)
                &&LocalDungeonCombatRules.MarkerRoomClear(definition,room,
                    n=>run.DeadActors.Contains(checked((ushort)(LocalDungeonNavigation.ActorBase(run)+n))));
            // 电影销毁的剧本 Boss 房里唯一阻塞怪可能不是 Type3（格兰迪 104 map76617 的
            // Type0 61273 + movie2521）：它的电影销毁收据就是通关事实，允许它作确认目标。
            // 没有电影销毁规则的 Type3 之外生成物仍然拒绝。
            if(!placeholderClear&&!markerClear&&!forgottenForestClear&&!LocalDungeonCinematicClear.Mapped(room)
                &&!(definition.Client110RelaxedStory&&run.DungeonCleared&&run.DeadActors.Contains(bossActor))
                &&room.Monsters[bossIndex].Type!=3&&LocalDungeonCinematicDestroy.Rule(room,bossIndex) is null)
                throw new InvalidDataException("Boss confirmation is outside this run's committed spawn");
        }
        var totals=new ulong[4];bool clearReceipt=passiveTerminal;var known=ImmutableHashSet.CreateBuilder<ushort>();
        var named=new SortedDictionary<uint,ulong>();
        foreach(var candidate in LocalDungeonStoryLayers.CombatRooms(definition))
        {
            int offset=LocalDungeonNavigation.ActorBase(run with {Room=candidate});
            for(int i=0;i<candidate.Monsters.Length;i++)
            {
                ushort actor=checked((ushort)(offset+i));known.Add(actor);
                if(!run.DeadActors.Contains(actor))continue;
                LocalDungeonDeathReceiptResult death;
                try{death=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,candidate,actor);}
                catch(InvalidDataException ex){throw new InvalidDataException($"Settlement death proof map={candidate.MapId} actor={actor}: {ex.Message}",ex);}
                byte type=candidate.Monsters[i].Type;
                if(type>3)throw new InvalidDataException("Unknown experience category in committed spawn");
                totals[type]+=death.ExperienceAward;
                if(death.ExperienceAward>0&&LocalDungeonNamedExperienceRules.IsNamed(definition,candidate.Monsters[i]))
                {
                    uint code=candidate.Monsters[i].Code;named[code]=named.GetValueOrDefault(code)+death.ExperienceAward;
                }
                if(death.DungeonCleared)
                {
                    if(death.ClearElapsedMilliseconds!=run.ClearElapsedMilliseconds
                        || !death.Totals.SequenceEqual(run.MonsterExperienceTotals))
                        throw new InvalidDataException("Clear receipt differs from the current committed result");
                    clearReceipt=true;
                }
            }
        }
        if(named.Count>256)throw new InvalidDataException("Named experience exceeds native projection budget");
        if(!scriptedClear&&!clearReceipt || run.DeadActors.Any(actor=>!known.Contains(actor))
            || oculus is null&&!totals.Select(n=>(uint)Math.Min(uint.MaxValue,n)).SequenceEqual(run.MonsterExperienceTotals))
            throw new InvalidDataException("Settlement totals or clear qualification lack matching permanent death receipts");
        return new(oculus is null?Version:LocalOculusClearRules.Policy,run.FactOwner,run.FactEpoch,run.CharacterId,run.RunId,definition.Id,definition.MazeIndex,room.MapId,
            bossActor,definition.ResourceHash,run.ClearElapsedMilliseconds,run.MonsterExperienceTotals,Convert.ToBase64String(body.AsSpan()))
            {Oculus=oculus,NamedExperience=named.Count==0?null:named.Select(p=>new LocalDungeonNamedExperience(p.Key,(uint)Math.Min(uint.MaxValue,p.Value))).ToImmutableArray()};
    }
    public static LocalDungeonSettlementReceiptInput ReadEntry(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalOculusClearQualification? oculus=null)
    {
        if(!assets.Receipts.TryGetValue(EntryKey(run),out var entry) || entry.Revision<=0 || entry.Revision>assets.Revision
            || entry.Key!=EntryKey(run) || !entry.Grants.IsEmpty)
            throw new InvalidDataException("Play result has no permanent settlement entry receipt");
        LocalDungeonSettlementReceiptInput input;
        try{input=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptInput>(entry.Input)??throw new InvalidDataException("Missing settlement entry");}
        catch(JsonException ex){throw new InvalidDataException("Invalid settlement entry receipt",ex);}
        ImmutableArray<byte> body;
        try{body=Convert.FromBase64String(input.Body).ToImmutableArray();}catch(FormatException ex){throw new InvalidDataException("Invalid settlement body",ex);}
        var proof=Proof(account,assets,run,input.BossActor,body,oculus);
        if(entry.Input!=JsonSerializer.Serialize(proof) || entry.Result!=JsonSerializer.Serialize(new LocalDungeonSettlementReceiptResult(proof.ElapsedMilliseconds,0,proof.MonsterExperienceTotals)))
            throw new InvalidDataException("Settlement entry differs from its frozen committed proof");
        return input;
    }
    public static LocalDungeonSettlementReceiptResult ReadResult(LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonSettlementReceiptInput entry)
    {
        string key=ResultKey(run);
        if(!assets.Receipts.TryGetValue(key,out var receipt) || receipt.Key!=key || receipt.Revision<=0
            || receipt.Revision>assets.Revision)
            throw new InvalidDataException("Settlement result has no matching permanent receipt");
        try
        {
            var input=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptInput>(receipt.Input)
                ??throw new InvalidDataException("Settlement result input is absent");
            var result=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(receipt.Result)
                ??throw new InvalidDataException("Settlement result is absent");
            if(!receipt.Grants.IsEmpty)
            {
                if(result.GuildReward is {} guildReward)
                    LocalGuildDungeonProgressRules.ValidateSettlementGrants(guildReward,result.FreeCardReward is null?result.CompletionReward:null,receipt.Grants,run);
                else if(result.FreeCardReward is not null||result.CompletionReward is null||result.SpecialReward is not null)
                    throw new InvalidDataException("Settlement result carries an unexpected immediate grant");
                else LocalDungeonCompletionRewardRules.ValidateCombinedGrants(null,result.CompletionReward,receipt.Grants);
            }
            if(result.GuildReward is {} guild)LocalGuildDungeonProgressRules.ValidateReward(guild,run);
            byte[] body=Convert.FromBase64String(input.Body);
            bool compact=body.Length>=42 && (body.Length-42)%7==0;
            bool optional=body.Length>=46 && (body.Length-46)%7==0;
            if(body.Length>46+7*byte.MaxValue || !compact&&!optional
                || input.Body!=Convert.ToBase64String(body)
                || receipt.Input!=JsonSerializer.Serialize(entry with {Body=input.Body})
                || !MatchesCardJson(result,receipt.Result) || result.RankPoint!=body[10]
                || result.ElapsedMilliseconds!=entry.ElapsedMilliseconds
                || result.MonsterExperienceTotals.IsDefault
                || !result.MonsterExperienceTotals.SequenceEqual(entry.MonsterExperienceTotals)
                || !LocalDungeonNamedExperienceRules.Same(result.NamedExperience,entry.NamedExperience))
                throw new InvalidDataException("Settlement result differs from its complete frozen entry and report");
            if(result.FreeCardReward is {} reward)ValidateFreePlan(reward);
            if(result.PaidCardReward is {} paid)
            {
                ValidatePaidPlan(paid);
                if(paid.Surprise&&(run.Definition is null||!PremiumDungeonMatches(run.Definition.Id,paid)))
                    throw new InvalidDataException("Ghent surprise card belongs to a different dungeon");
            }
            if(result.SpecialReward is {} special)
            {
                LocalDungeonSpecialRewardRules.Validate(special);
                if(run.Definition?.Id!=LocalDungeonSpecialRewardRules.Dungeon(special)||result.FreeCardReward is null)
                    throw new InvalidDataException("Special-card qualification belongs to a different dungeon");
            }
            if(result.CompletionReward is {} completion)
            {
                LocalDungeonCompletionRewardRules.Validate(completion);
                if(run.Definition?.Id!=completion.DungeonId||run.Definition.MazeIndex!=completion.Maze
                    ||result.OculusReward is not null)
                    throw new InvalidDataException("Completion reward belongs to a different settlement");
            }
            if(result.OculusReward is {} oculus)
            {
                LocalOculusRewardEntitlements.Validate(oculus);
                if(entry.Oculus is null||oculus.DungeonId!=run.Definition?.Id||result.FreeCardReward is not null
                    ||result.PaidCardReward is not null||result.SpecialReward is not null||result.CompletionReward is not null)
                    throw new InvalidDataException("Oculus reward does not belong to its qualified clear");
            }
            else if(entry.Oculus is not null)throw new InvalidDataException("Oculus result omitted its frozen reward eligibility");
            bool hopeCard=LocalOperationHopeMission.IsResult(run,result);
            if(!hopeCard&&(run.Definition is not {} definition||definition.DisableClearReward||!definition.UsesOrdinaryRewards)
                &&(result.FreeCardReward is not null||result.PaidCardReward is not null||result.SpecialReward is not null
                    ||result.CompletionReward is not null))
                throw new InvalidDataException("Restricted dungeon has a forbidden frozen card reward");
            if(result.AbaddonReward is {} abaddonReward)
            {
                if(run.Definition?.Abaddon!=true)throw new InvalidDataException("Abaddon material belongs to another dungeon");
                LocalAbaddonRules.RequireReward(assets,run,abaddonReward);
            }
            if(result.AbaddonMail is {} mail&&(result.AbaddonReward is null||mail.DeliveryKey!=LocalAbaddonMailRules.FinalKey(run.AbaddonEntry!.Day)
                ||mail.Reward.Floor!=0||JsonSerializer.Serialize(mail.Reward.Reward)!=JsonSerializer.Serialize(result.AbaddonReward)))
                throw new InvalidDataException("Abaddon settlement mail differs from its fixed entitlement");
            if(result.AbaddonTimes is {} times&&(run.Definition?.Abaddon!=true||times.Dungeon!=run.Definition.Id
                ||times.Elapsed!=result.ElapsedMilliseconds||times.Best>times.Elapsed))throw new InvalidDataException("Abaddon result time differs from its committed clear");
            return result;
        }
        catch(Exception error) when(error is JsonException or FormatException)
        {throw new InvalidDataException("Settlement result receipt is malformed",error);}
    }
    public static LocalRewardReceipt FreeCardReceipt(LocalDungeonState run,LocalDungeonCardRewardPlan reward,
        LocalDungeonSpecialRewardPlan? special=null,LocalDungeonCompletionRewardPlan? completion=null,LocalDungeonCardLuckClaim? luck=null,long? overflowMailId=null)
    {
        var input=FreeCardInput(run,reward,special,completion);
        return new(FreeCardKey(run),JsonSerializer.Serialize(input),JsonSerializer.Serialize(new LocalDungeonFreeCardReceiptResult(reward.Gold)
            {Luck=luck,OverflowMailId=overflowMailId}));
    }
    internal static string FreeCardOverflowMailKey(LocalDungeonState run)=>FreeCardKey(run)+":overflow";
    public static long? FreeCardOverflowMailId(LocalAssetsSnapshot assets,LocalDungeonState run)
        =>assets.Receipts.TryGetValue(FreeCardKey(run),out var receipt)
            ? JsonSerializer.Deserialize<LocalDungeonFreeCardReceiptResult>(receipt.Result)?.OverflowMailId : null;
    internal static LocalDungeonFreeCardReceiptInput FreeCardInput(LocalDungeonState run,LocalDungeonCardRewardPlan reward,
        LocalDungeonSpecialRewardPlan? special,LocalDungeonCompletionRewardPlan? completion)
    {
        var version=reward.Artifact is not null?"local100-free-artifact-v1":special is not null?LocalDungeonSpecialRewardRules.FreeVersion:
            completion is not null?LocalDungeonCompletionRewardRules.CompletionVersion:
                reward.Items.IsDefaultOrEmpty?"local100-free-gold-v1":"local100-free-card-v2";
        return new LocalDungeonFreeCardReceiptInput(version,run.FactOwner,run.FactEpoch,run.CharacterId,run.RunId,
            ResultKey(run),0,reward){SpecialReward=special,CompletionReward=completion};
    }
    // Both complete serializer shapes were written by released servers. No other field may differ.
    internal static bool MatchesCardJson<T>(T expected,string stored)=>JsonSerializer.Serialize(expected)==stored
        ||JsonSerializer.Serialize(expected,LocalOculusRewardJson.BeforeRentalWeapon)==stored;
    public static bool HasFreeCardClaim(LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonSettlementReceiptResult result)
    {
        if(result.OculusReward is {} oculus)return LocalOculusRewardEntitlements.HasClaim(assets,run,oculus);
        if(!assets.Receipts.TryGetValue(FreeCardKey(run),out var previous))return false;
        if(result.FreeCardReward is not {} reward)throw new InvalidDataException("Free-card claim has no frozen reward");
        var expectedInput=FreeCardInput(run,reward,result.SpecialReward,result.CompletionReward);
        if(previous.Key!=FreeCardKey(run) || previous.Revision<=0 || previous.Revision>assets.Revision
            || !MatchesCardJson(expectedInput,previous.Input))
            throw new InvalidDataException("Free-card claim conflicts with its original committed reward");
        ValidateFreeDelivery(run,expectedInput,previous);
        if(result.SpecialReward is {Ordinal:>0} special
            &&(!assets.Receipts.TryGetValue(LocalDungeonSpecialRewardRules.Key(special.Day,special.Ordinal,LocalDungeonSpecialRewardRules.Dungeon(special)),out var counter)
                ||!LocalItemRules.SameReceipt(previous with {Key=counter.Key},counter)))
            throw new InvalidDataException("Free-card special rewards lack their jointly committed daily ordinal");
        return true;
    }
    // The daily counter outlives the mail. Recheck the committed destination, not the current inbox.
    internal static void ValidateFreeDelivery(LocalDungeonState run,LocalDungeonFreeCardReceiptInput input,LocalRewardReceipt receipt)
    {
        LocalDungeonFreeCardReceiptResult claim;
        try{claim=JsonSerializer.Deserialize<LocalDungeonFreeCardReceiptResult>(receipt.Result)
            ??throw new InvalidDataException("Free-card claim result is absent");}
        catch(JsonException error){throw new InvalidDataException("Free-card claim result is malformed",error);}
        var reward=input.Reward;
        LocalDungeonCardLuckRules.ValidateClaim(reward.Luck,claim.Luck);
        if(claim.Gold!=reward.Gold||receipt.Result!=JsonSerializer.Serialize(claim))
            throw new InvalidDataException("Free-card claim conflicts with its original committed reward");
        if(claim.OverflowMailId is {} mailId)
        {
            ValidateFreePlan(reward);
            if(input.SpecialReward is {} special)LocalDungeonSpecialRewardRules.Validate(special);
            if(input.CompletionReward is {} completion)LocalDungeonCompletionRewardRules.Validate(completion);
            if(mailId!=LocalMailboxRules.StableId($"mail:{run.CharacterId}:{FreeCardOverflowMailKey(run)}")
                || !receipt.Grants.IsDefaultOrEmpty
                || reward.Items.IsDefaultOrEmpty && input.SpecialReward is not {Items.Length:>0} && input.CompletionReward is not {Items.Length:>0})
                throw new InvalidDataException("Free-card mailed claim conflicts with its stable destination");
        }
        else ValidateFreeGrants(reward,input.SpecialReward,input.CompletionReward,receipt.Grants);
        LocalDungeonCardArtifactRules.ValidateReceipt(reward,receipt.SpecialGrants);
    }
    public const string ZeroGoldFreePolicy="PVFFreeZeroGold/v1";
    public const string RandomPaidStackablePolicy="PVFNormalPaidStackableCard/v1";
    public const string GroupPaidPolicy="PVFNormalPaidGroupCard/v1";

    public static void ValidateFreePlan(LocalDungeonCardRewardPlan reward)
    {
        if(reward is null||reward.Gold==0&&reward.Policy is not (ZeroGoldFreePolicy or LocalOperationHopeMission.CardPolicy)
            ||reward.Policy==LocalOperationHopeMission.CardPolicy&&(reward.Gold!=0||reward.Items.IsDefaultOrEmpty||reward.Items.Length<2||reward.Items.Length>4)
            ||reward is {Policy:ZeroGoldFreePolicy,Gold:>0}||string.IsNullOrWhiteSpace(reward.Policy)||reward.Policy.Length>512
            ||reward.ResourceHash is not {Length:64}||reward.ResourceHash.Any(c=>!Uri.IsHexDigit(c)))
            throw new InvalidDataException("Frozen free-card reward is invalid");
        LocalDungeonCardLuckRules.Validate(reward.Luck,reward.Items);
        LocalDungeonCardArtifactRules.Validate(reward);
        if(reward.Items.IsDefaultOrEmpty)
        {
            if(reward.Policy=="PVFFreeCard/v2")
                throw new InvalidDataException("Native free-card plan lost its equipment result");
            return;
        }
        if(reward.Items.Length>126)throw new InvalidDataException("Free-card item count exceeds native capacity");
        foreach(var item in reward.Items)
        {
            if(item is null||item.Template is null||!LocalItemRules.ValidTemplate(item.Template)
                ||item.Raw119.IsDefault||item.Raw119.Length!=119||item.Detail.IsDefault||!item.Detail.IsEmpty
                ||item.Attributes.Durability>item.Template.MaximumDurability)
                throw new InvalidDataException("Free-card item qualification is invalid");
            if(item.Template.Kind==LocalItemKind.Stackable)
            {
                if(item.StackCount is not uint count||count==0||count>item.Template.StackLimit
                    ||item.Attributes.QualitySeed!=0||item.Attributes.Durability!=0
                    ||!LocalItemRules.OrdinaryNew(new(Guid.Empty,item.Template,count,0,item.Template.FirstBagSlot,item.Attributes,item.Raw119,item.Detail)))
                    throw new InvalidDataException("Free-card blank item qualification is invalid");
                continue;
            }
            if(item.StackCount is not null||item.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)
                ||item.Attributes.QualitySeed is 0 or >=999999999
                ||!LocalItemRules.OrdinaryNew(new(Guid.Empty,item.Template,1,0,item.Template.FirstBagSlot,item.Attributes,item.Raw119,item.Detail)))
                throw new InvalidDataException("Free-card equipment qualification is invalid");
        }
    }
    internal static void ValidateFreeGrants(LocalDungeonCardRewardPlan free,LocalDungeonSpecialRewardPlan? special,
        LocalDungeonCompletionRewardPlan? completion,ImmutableArray<LocalAssetGrantResult> grants)
    {
        ValidateFreePlan(free);if(grants.IsDefault)throw new InvalidDataException("Free-card actual grants are absent");
        var expected=new Dictionary<uint,long>();var templates=new Dictionary<uint,LocalItemTemplate>();
        if(!free.Items.IsDefaultOrEmpty)
            foreach(var item in free.Items)
            {expected[item.Template.TemplateId]=expected.GetValueOrDefault(item.Template.TemplateId)+item.Count;templates[item.Template.TemplateId]=item.Template;}
        if(special is not null)
        {
            LocalDungeonSpecialRewardRules.Validate(special);
            foreach(var item in special.Items){expected[item.Template.TemplateId]=expected.GetValueOrDefault(item.Template.TemplateId)+item.Count;templates[item.Template.TemplateId]=item.Template;}
        }
        if(completion is not null)
        {
            LocalDungeonCompletionRewardRules.Validate(completion);
            foreach(var item in completion.Items){expected[item.Template.TemplateId]=expected.GetValueOrDefault(item.Template.TemplateId)+item.Count;templates[item.Template.TemplateId]=item.Template;}
        }
        if(expected.Count==0){if(!grants.IsEmpty)throw new InvalidDataException("Free-card acquired an unexpected item");return;}
        if(grants.Any(grant=>grant.InstanceId==Guid.Empty||grant.Granted==0||!expected.ContainsKey(grant.TemplateId)
                ||!LocalDungeonCompletionRewardRules.GrantSlot(templates[grant.TemplateId],grant.Location,grant.Slot))
            ||grants.Select(grant=>grant.InstanceId).Distinct().Count()!=grants.Length
            ||grants.Select(grant=>grant.TemplateId).Distinct().Count()!=expected.Count
            ||grants.GroupBy(grant=>grant.TemplateId).Any(group=>group.Sum(row=>(long)row.Granted)!=expected[group.Key]))
            throw new InvalidDataException("Free-card actual grants differ from its frozen item plan");
    }
    public static uint PremiumDungeon(LocalDungeonPaidCardRewardPlan reward)=>reward.Policy switch
    {
        "LocalGhentResourcePremium/v1"=>LocalDungeonSpecialRewardRules.Ghent,
        "LocalMineOfAbyssResourcePremium/v1"=>LocalDungeonSpecialRewardRules.MineOfAbyss,
        "LocalMemoryLandResourcePremium/v1"=>LocalDungeonSpecialRewardRules.MemoryLand,
        "LocalCryptOfPainResourcePremium/v1"=>LocalDungeonSpecialRewardRules.CryptOfPain,
        "LocalDarkTempleResourcePremium/v1"=>LocalDungeonSpecialRewardRules.DarkTemple,
        _ when reward.Policy.StartsWith(ChallengePremiumPolicyPrefix+"/",StringComparison.Ordinal)
            &&uint.TryParse(reward.Policy[(ChallengePremiumPolicyPrefix.Length+1)..].Split('/')[0],out uint challenge)=>challenge,
        _=>0
    };
    public static bool PremiumDungeonMatches(uint dungeon,LocalDungeonPaidCardRewardPlan reward)
        =>LocalFarmingDungeonRules.Challenge(dungeon)?PremiumDungeon(reward)==dungeon:
            LocalDungeonSpecialRewardRules.CounterDungeon(dungeon)==PremiumDungeon(reward);
    private static bool SpecificPaidSource(string policy)=>OrdinaryPaidSource(policy,SpecificPaidPolicy);
    internal static bool OrdinaryPaidSource(string policy,string expectedInner)
    {
        const string marker=";ordinary=";
        // Preserve the full frozen policy/hash. Only the decorators emitted
        // by our prepared premium owners may retain an inner [item] source.
        // Every iteration shortens the already bounded (512-character) policy.
        while(true)
        {
            int at=policy.IndexOf(marker,StringComparison.Ordinal);
            if(at<0)return policy==expectedInner;
            string outer=policy[..at];
            bool known=outer is "LocalGhentResourcePremium/v1" or "LocalMemoryLandResourcePremium/v1"
                or "LocalMineOfAbyssResourcePremium/v1" or "LocalCryptOfPainResourcePremium/v1" or "LocalDarkTempleResourcePremium/v1";
            if(!known&&outer.StartsWith(ChallengePremiumPolicyPrefix+"/",StringComparison.Ordinal))
            {
                var parts=outer[(ChallengePremiumPolicyPrefix.Length+1)..].Split('/');
                known=parts.Length==2&&uint.TryParse(parts[0],out uint dungeon)&&LocalFarmingDungeonRules.Challenge(dungeon)
                    &&parts[0]==dungeon.ToString(System.Globalization.CultureInfo.InvariantCulture)&&parts[1] is "1" or "2" or "3" or "4" or "5";
            }
            if(!known)return false;
            policy=policy[(at+marker.Length)..];
        }
    }
    public static void ValidatePaidPlan(LocalDungeonPaidCardRewardPlan reward)
    {
        if(string.IsNullOrWhiteSpace(reward.Policy) || reward.Policy.Length>512 || reward.ResourceHash is not {Length:64}
            || reward.ResourceHash.Any(c=>!Uri.IsHexDigit(c)) || reward.Items.IsDefault || reward.Items.Length>126
            || reward.UnavailableReason is {} reason && (string.IsNullOrWhiteSpace(reason) || reason.Length>512
                || reward.Cost!=0 || reward.Gold!=0 || !reward.Items.IsEmpty || reward.Artifact is not null || reward.BlackDiamondFree)
            || reward.UnavailableReason is null && ((!reward.BlackDiamondFree && reward.Cost==0) || (reward.BlackDiamondFree && reward.Cost!=0) || reward.Gold==0 && reward.Items.IsEmpty&&reward.Artifact is null))
            throw new InvalidDataException("Frozen paid-card reward or no-charge unsupported plan is invalid");
        if(reward.Items.Any(item=>item is null||item.Template is null))
            throw new InvalidDataException("Paid-card item qualification is absent");
        LocalDungeonCardLuckRules.Validate(reward.Luck,reward.Items);
        LocalDungeonCardArtifactRules.Validate(reward);
        bool specific=SpecificPaidSource(reward.Policy);
        bool groupSource=OrdinaryPaidSource(reward.Policy,GroupPaidPolicy);
        if(groupSource&&(reward.Surprise||reward.UnavailableReason is not null||reward.Gold!=0||reward.Items.Length!=1
            ||reward.Items[0].Count is 0 or >1000000||LocalDungeonDropRules.HasLifetime(reward.Items[0].Template)
            ||reward.Items[0].Template.Kind is not (LocalItemKind.Stackable or LocalItemKind.Weapon or LocalItemKind.Equipment)
            ||reward.Items[0].Template.Kind!=LocalItemKind.Stackable&&reward.Items[0].Count!=1))
            throw new InvalidDataException("Paid group card requires one complete static weighted outcome");
        bool stackableSource=OrdinaryPaidSource(reward.Policy,RandomPaidStackablePolicy);
        if(stackableSource&&(reward.Surprise||reward.UnavailableReason is not null||reward.Gold!=0||reward.Items.Length!=1
            ||reward.Items[0].Count!=1||reward.Items[0].Template.Kind!=LocalItemKind.Stackable
            ||LocalDungeonDropRules.HasLifetime(reward.Items[0].Template)))
            throw new InvalidDataException("Random paid stackable card requires one complete static source item");
        if(specific&&(reward.Surprise||reward.UnavailableReason is not null||reward.Gold!=0||reward.Items.Length!=1
            ||reward.Items[0].Count!=1||reward.Items[0].Template.Kind is not (LocalItemKind.Stackable or LocalItemKind.Weapon or LocalItemKind.Equipment)
            ||LocalDungeonDropRules.HasLifetime(reward.Items[0].Template)))
            throw new InvalidDataException("Specific paid card requires one complete dungeon-source item");
        bool challengeSurprise=reward.Policy.StartsWith(LocalDungeonSettlementRules.ChallengePremiumPolicyPrefix+"/",StringComparison.Ordinal);
        if(reward.Surprise&&(PremiumDungeon(reward)==0||reward.UnavailableReason is not null
            ||reward.Gold!=0||reward.Items.Length!=1
            ||!challengeSurprise&&reward.Items[0].Template.Kind!=LocalItemKind.Stackable
            ||challengeSurprise&&reward.Items[0].Template.Kind is not (LocalItemKind.Stackable or LocalItemKind.Equipment)))
            throw new InvalidDataException("Premium surprise card requires one complete reward");
        foreach(var item in reward.Items)
        {
            bool material=item.Template.Kind==LocalItemKind.Stackable;
            bool challengeItem=challengeSurprise&&item.Template.Kind==LocalItemKind.Equipment;
            if(!LocalItemRules.ValidTemplate(item.Template)
                ||!reward.Surprise&&!specific&&!stackableSource&&!groupSource&&material
                ||reward.Surprise&&!challengeSurprise&& !material
                ||challengeItem&&item.StackCount is not null
                ||material&&(reward.Surprise||specific||stackableSource||groupSource)&&(item.StackCount is null||item.Count is 0 or >1000000
                    ||item.Attributes.QualitySeed!=0||item.Attributes.Durability!=0)
                ||!material&&(item.StackCount is not null||item.Attributes.QualitySeed is 0 or >=999999999)
                || item.Raw119.IsDefault || item.Raw119.Length!=119 || item.Detail.IsDefault || !item.Detail.IsEmpty
                || item.Attributes.Durability>item.Template.MaximumDurability
                || !LocalItemRules.OrdinaryNew(new(Guid.Empty,item.Template,item.Count,0,item.Template.FirstBagSlot,item.Attributes,item.Raw119,item.Detail)))
                throw new InvalidDataException("Paid-card plan contains an unsupported ordinary item core or detail");
        }
    }
    private static LocalDungeonPaidRewardReceiptInput PaidCardInput(LocalDungeonState run,LocalDungeonPaidCardRewardPlan reward)
        =>new(reward.Artifact is null?"local100-paid-card-v2":"local100-paid-artifact-v1",run.FactOwner,run.FactEpoch,run.CharacterId,
            run.RunId,ResultKey(run),0,Convert.ToBase64String(new byte[]{1,0}),reward);
    public static LocalRewardReceipt PaidCardReceipt(LocalDungeonState run,LocalDungeonSettlementReceiptResult? result=null,LocalDungeonCardLuckClaim? luck=null)
    {
        if(result?.PaidCardReward is {} reward)
        {
            ValidatePaidPlan(reward);
            var paidInput=PaidCardInput(run,reward);
            return new(PaidCardKey(run),JsonSerializer.Serialize(paidInput),JsonSerializer.Serialize(
                new LocalDungeonPaidCardReceiptResult(reward.Cost,reward.Gold,checked((uint)reward.Items.Length+(reward.Artifact is null?0U:1U))){Luck=luck}));
        }
        var input=new LocalDungeonPaidCardReceiptInput("local100-zero-price-empty-paid-v1",run.FactOwner,run.FactEpoch,run.CharacterId,
            run.RunId,ResultKey(run),0,Convert.ToBase64String(new byte[]{1,0}));
        return new(PaidCardKey(run),JsonSerializer.Serialize(input),JsonSerializer.Serialize(new LocalDungeonPaidCardReceiptResult(0,0,0)));
    }
    public static bool HasPaidCardClaim(LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonSettlementReceiptResult? result=null)
    {
        if(!assets.Receipts.TryGetValue(PaidCardKey(run),out var previous))return false;
        var claim=JsonSerializer.Deserialize<LocalDungeonPaidCardReceiptResult>(previous.Result)
            ??throw new InvalidDataException("Paid-card claim result is absent");
        LocalDungeonCardLuckRules.ValidateClaim(result?.PaidCardReward?.Luck,claim.Luck);
        var expected=PaidCardReceipt(run,result,claim.Luck);
        if(previous.Key!=expected.Key || previous.Revision<=0 || previous.Revision>assets.Revision
            || previous.Input!=expected.Input && (result?.PaidCardReward is not {} frozen || !MatchesCardJson(PaidCardInput(run,frozen),previous.Input))
            || previous.Result!=expected.Result || previous.Grants.IsDefault)
            throw new InvalidDataException("Paid-card claim conflicts with its original frozen entitlement");
        LocalDungeonCardArtifactRules.ValidatePaidReceipt(result?.PaidCardReward,previous.SpecialGrants);
        var items=result?.PaidCardReward?.Items??ImmutableArray<LocalDungeonPaidCardItemReward>.Empty;
        // Paid grants use the same placement as free cards. A stack can land in
        // a quick slot or a fixed shared-material slot outside its bag range.
        if(result?.PaidCardReward is {} surprise&&(surprise.Surprise||OrdinaryPaidSource(surprise.Policy,GroupPaidPolicy)))
        {
            ValidatePaidPlan(surprise);var item=items.Single();
            if(previous.Grants.IsEmpty||previous.Grants.Any(grant=>grant.InstanceId==Guid.Empty
                    ||grant.TemplateId!=item.Template.TemplateId||grant.Granted==0||grant.Granted>LocalItemRules.StackCapacity(item.Template)
                    ||!LocalDungeonCompletionRewardRules.GrantSlot(item.Template,grant.Location,grant.Slot))
                ||previous.Grants.Select(grant=>grant.InstanceId).Distinct().Count()!=previous.Grants.Length
                ||previous.Grants.Select(grant=>(grant.Location,grant.Slot)).Distinct().Count()!=previous.Grants.Length
                ||previous.Grants.Sum(grant=>(long)grant.Granted)!=item.Count)
                throw new InvalidDataException("Paid weighted-card actual grants differ from their frozen quantity");
            return true;
        }
        if(previous.Grants.Length!=items.Length || previous.Grants.Any(g=>g.InstanceId==Guid.Empty || g.Granted!=1)
            || previous.Grants.Select(g=>g.InstanceId).Distinct().Count()!=items.Length)
            throw new InvalidDataException("Paid-card committed grant identities are invalid");
        for(int index=0;index<items.Length;index++)
        {
            var grant=previous.Grants[index];var template=items[index].Template;
            if(grant.TemplateId!=template.TemplateId || !LocalDungeonCompletionRewardRules.GrantSlot(template,grant.Location,grant.Slot))
                throw new InvalidDataException("Paid-card committed grant differs from its frozen item plan");
        }
        return true;
    }
}
