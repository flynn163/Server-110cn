using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

/// <summary>The explicitly delegated local combat policy. The client computes
/// HP and reports death; this owner validates generated identities and commits
/// permanent full-input receipts, progression and clear facts together.</summary>
public sealed partial class LocalDungeonCombatExecutor(ILocalAssetsStore store,ILocalQuestCatalog quests,
    ILocalProgressionCatalog progression,ILocalDungeonExperienceCatalog experience,ICommandExecutor inner,
    bool enabled=false,ILocalDungeonDropCatalog? drops=null,ILocalSkillCatalog? skills=null,Func<uint,LocalItemTemplate?>? questItems=null,
    ILocalAwakeningMaterialDropCatalog? materialDrops=null,ILocalOculusCatalog? oculus=null,
    TimeProvider? timeProvider=null,Func<uint,uint>? oculusRandom=null,ILocalOculusBossEquipmentCatalog? oculusEquipment=null,Func<long>? clock=null,
    bool legacyOculusRewards=true,bool enableServerQuestDropRolls=true,bool nativeDropOnly=false,
    ILocalDungeonObjectDropCatalog? objectDrops=null,ILocalPetGrowthCatalog? petGrowth=null,
    ILocalRaidStageCatalog? raidStages=null,ILocalRaidDungeonCatalog? raidDungeons=null,SirocoBossFormSourceBindings? raidSirocoForms=null,
    ILocalOperationHopeRewardCatalog? operationHopeRewards=null,ILocalClient110GrowthCatalog? growth110=null) : ICommandExecutor
{
    private readonly TimeProvider _time=timeProvider??TimeProvider.System;
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalDungeonDeathBatchCommand batch)return await ExecuteBatchAsync(batch.Items,context,token);
        if(command is not (LocalDungeonDeathCommand or LocalDungeonDrainCleanupCommand))return await inner.ExecuteAsync(command,context,token);
        return await ExecuteSingleAsync(command,context,token);
    }
    private async ValueTask<CommandEffect> ExecuteSingleAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalDungeonCombatStatus status,ushort actor=0,string? reason=null)=>new("LocalDungeonCombat",
            new LocalDungeonCombatOutcome(status,account,assets,run,actor,Reason:reason));
        LocalDungeonDeathCommand report;
        if(command is LocalDungeonDrainCleanupCommand drain)
        {
            // Pending cleanup was bound to the effective combat map, not the base room.
            var current=run.Room is null?null:LocalDungeonStoryLayers.Room(run);
            if(drain.RunId!=run.RunId||current is null||!run.PendingBossCleanup.TryGetValue(drain.Actor,out var pending)
                ||pending.X!=current.X||pending.Y!=current.Y||pending.MapId!=current.MapId||pending.CompleteBody.Length<6)
                return Result(LocalDungeonCombatStatus.Rejected,drain.Actor,"Deferred cleanup no longer belongs to the current run and room");
            report=new(drain.Actor,BinaryPrimitives.ReadUInt16LittleEndian(pending.CompleteBody.AsSpan()[4..]),pending.CompleteBody);
        }
        else report=(LocalDungeonDeathCommand)command;
        // 过场脚本移除（actor0 + ownerFFFF）不携带任何真实生成物/奖励，客户端只希望
        // 服务端不回拒绝包。直接按无副作用 Accepted 接受，先于存活/结算校验。
        if(report.ActorKey==0&&report.ReportedOwnerKey==ushort.MaxValue)
            return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted,account,assets,run));
        if(!enabled&&!report.GmAuthorized)return Result(LocalDungeonCombatStatus.Rejected,reason:"Local client combat delegation is disabled");
        if(LocalAbaddonMechanicsRules.Failed(run))return Result(LocalDungeonCombatStatus.Rejected,reason:"Abaddon attempt has failed");
        // 剧情过场里客户端会以 actor0 + ownerFFFF + 零行 body 上报"移除脚本演员"，
        // 此时玩家可能处于剧本死亡/HP0 状态，普通存活校验会拒掉，导致过场不结束、
        // 一直播放动画。这里把它当无副作用脚本移除接受，不写死亡/奖励/清房事实。

        bool evildomCohort=false;
        if(report.EvildomParty is {} cohort)
        {
            if(!LocalEntryRules.Owns(account,context.SessionId)||!run.Current(account)||run.Phase!=LocalDungeonPhase.Ready
                ||account.Selected is not {Gameplay.Initialized:true})
                return Result(LocalDungeonCombatStatus.Rejected,reason:"Evildom combat requires its actual selected scene owner");
            try
            {
                cohort.Validate(account,await store.ReadAssetsAsync(account,assets,token),run,report);
                evildomCohort=true;
            }
            catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,reason:error.Message);}
        }
        // Movie12974 already removed this noncombat proxy. A late reason7
        // during its authorized layer transition must not abort the movie or
        // fabricate another death; final completion still waits for four NPCs.
        if(LocalEntryRules.Owns(account,context.SessionId)&&assets is {} proxyAssets&&LocalAventusStory.LateProxyRemoval(account,proxyAssets,run,report))
            return Result(LocalDungeonCombatStatus.Accepted,0,"Aventus noncombat proxy removal after committed base boss");
        // 3215 的镜像层没有普通战斗结算。客户端须收到 70160 对应的空掉落 N38，
        // 才能由 14948.act 触发 14949 返回基础房。重复移除只重发同一 actor，不改变任何通关事实。
        if(run is {InCinematicLayer:true,InCinematicInterlude:false,Phase:LocalDungeonPhase.Ready,
                Death:null,DungeonCleared:false,Room:{} lotus}
            &&LocalWisdomStory.LotusMirrorSequence(run.Definition,lotus)
            &&run.RunId!=Guid.Empty&&run.Current(account)&&LocalEntryRules.Owns(account,context.SessionId)
            &&account.Selected is {Gameplay.Initialized:true,Gameplay.Progression.Hp:>0} player
            &&run.InitializedRooms.Contains((lotus.X,lotus.Y))&&run.InitializedLayers.Contains((lotus.X,lotus.Y))
            &&run.Scene is {MapId:100008697,Monsters:[{Code:70160,Type:3,Dummy:true,BlocksRoom:false},..]}
            &&LocalDungeonCombatRules.BodyMatches(report)
            &&(report.ReportedOwnerKey==player.Id||report.ReportedOwnerKey==ushort.MaxValue)
            &&report.ActorKey==LocalDungeonNavigation.SceneActorBase(run))
            return Result(LocalDungeonCombatStatus.Accepted,checked((ushort)report.ActorKey));
        if(!LocalEntryRules.Owns(account,context.SessionId)||!run.Current(account)||run.Phase!=LocalDungeonPhase.Ready
            ||run.InCinematicLayer&&!LocalDungeonScriptTerminal.AwakeningLayerLoaded(run)&&!LocalNoireCinematic.Loaded(run)&&!LocalWisdomStory.Loaded(run)&&!LocalWeiyangStory.Loaded(run)&&!LocalAventusStory.Loaded(run)||run.RunId==Guid.Empty||account.Selected is not {Gameplay.Initialized:true} character
            ||(run.Death is not null||character.Gameplay.Progression.Hp==0)
                &&!evildomCohort&&!LocalExileCombatRules.PeerCombat(run,report,character)&&!LocalBlackPurgatoryCombatRules.PeerCombat(run,report,character)
                &&!LocalGuildPartyDungeonCombatRules.PeerCombat(run,report,character)&&!LocalWisdomRules.IsPartyPillarCleanup(run,report))
        {
            // 智慧剧情(12176, dungeon 100000197)：层未加载/未准备好前必须拒绝，等客户端在
            // 层内提交终端击杀，不能按本地过场 no-op 接受（上游 PR#166 语义）。
            if(run.Definition is {Id:100000196 or 100000197 or 400000186 or LocalAventusStory.Dungeon}
                ||run.Definition is {Id:26,MazeIndex:2} spice&&spice.QuestConnections.Contains(3213))
                return Result(LocalDungeonCombatStatus.Rejected,reason:"No living player in a current loaded run");
            // 过场脚本/玩家剧本死亡期间客户端仍会上报移除包；拒绝会回 op39 拒绝包并打断
            // 过场（安息之墓 100002476 卡动画）。这类包不再推进任何进度，按无副作用接受，
            // 只把状态写进 Reason 供日志定位。
            return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted,account,assets,run)
                {Reason=$"scripted/no-living op39 accepted as no-op [actor={report.ActorKey},owner={report.ReportedOwnerKey},body={report.CompleteBody.Length},run={run.RunId:N},phase={(int)run.Phase},layer={run.InCinematicLayer},death={run.Death is not null},hp={account.Selected?.Gameplay.Progression.Hp},current={run.Current(account)},phaseAcct={(int)account.Phase}]"});
        }
        if(!LocalDungeonCombatRules.BodyMatches(report)||report.ActorKey==0)
            return Result(LocalDungeonCombatStatus.Rejected,reason:"Report identity or complete body is invalid");
        if(run.InCinematicLayer&&run.Room is {} oculusBase
            &&(LocalWisdomStory.OculusSequence(run.Definition,oculusBase)||LocalWisdomStory.OculusFinale(run.Definition,oculusBase))
            &&!LocalWisdomStory.OculusTerminalBound(oculusBase))
            return Result(LocalDungeonCombatStatus.Rejected,reason:"Oculus final cinematic source is not bound");
        var room=LocalDungeonStoryLayers.Room(run);
        if(!run.InitializedRooms.Contains((room.X,room.Y)))return Result(LocalDungeonCombatStatus.Rejected,reason:"The current room was not confirmed loaded");
        if(context.Snapshot.Get<LocalDungeonSettlementState>() is {} settlement&&settlement.Current(account,run))
        {
            // Native clients can finish a death/cleanup report after the result UI
            // has already frozen the settlement. A report for an actor this run
            // already committed to DeadActors cannot create another reward or
            // death fact, so accept it as a no-op instead of rejecting.
            if(report.ActorKey is >0 and <=ushort.MaxValue&&run.DeadActors.Contains((ushort)report.ActorKey)
                ||LocalDungeonCombatRules.IsLateSettlementSpawnCleanup(run,room,report))
                return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted,account,assets,run)
                    {Reason=$"late settlement death ignored [actor={report.ActorKey},run={run.RunId:N}]"});
            if(settlement.ExitOption is not null||!run.DungeonCleared||!LocalDungeonCombatRules.IsSettlementPassive(run,room,report.ActorKey))
                return Result(LocalDungeonCombatStatus.Rejected,reason:"The run is already in settlement");
        }
        // 剧情同伴/演员的过场移除：actor 属于 companions 段，不属于怪物生成行；
        // 不阻塞房间、不参与掉落，直接接受为空操作。
        if(LocalDungeonCombatRules.IsStoryCompanionRemoval(run,room,report))
            return Result(LocalDungeonCombatStatus.Accepted,0);
        if(!run.InCinematicLayer&&room.PassiveObjectCodes.Contains(report.ActorKey))
            return await LocalDungeonPassiveCombat.ExecuteAsync(store,quests,report,account,assets,run,room,token,questItems,
                nativeDropOnly?false:enableServerQuestDropRolls,objectDrops,growth110);
        if(report.ActorKey>=ushort.MaxValue)return Result(LocalDungeonCombatStatus.Rejected,reason:"Generated actor exceeds its native identity range");
        ushort actor=checked((ushort)report.ActorKey);
        if(run.InCinematicLayer&&!LocalWisdomStory.Loaded(run)&&actor!=LocalDungeonNavigation.ActorBase(run with {Room=room}))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Only the shared script terminal belongs to this layer");
        if(LocalClassicHellRules.HasLivingEarlierPhase(run,room,actor))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Classic hell pillar still has a living earlier phase");
        if(run.Definition?.Id==LocalDungeonCombatRules.ArbitratorDungeonId
            ||run.Definition?.ActiveHarlemHellMode is LocalHarlemHellRules.ModeOrdinaryHell or LocalHarlemHellRules.ModeCelestialRift)
        {
            int arbIndex=actor-LocalDungeonNavigation.ActorBase(run);
            // In a party the host may report the native phase-2 cleanup before
            // a peer's phase-1 kill. Only this exact cleanup can take the existing
            // deferred path below. CommittedCleanupBoss still requires every receipt.
            if(arbIndex>=0&&arbIndex<room.Monsters.Length&&room.Monsters[arbIndex].HellPhase>1
                &&!(LocalOperationHopeAdmission.IsOrdinaryPartyRun(run)
                    &&LocalDungeonCombatRules.IsArbitratorPillarCleanup(run,room,room.Monsters[arbIndex],report)))
            {
                ushort phase=room.Monsters[arbIndex].HellPhase;
                if(room.Monsters.Select((m,i)=>(m,i)).Any(row=>row.m.HellPhase>0&&row.m.HellPhase<phase
                    &&!run.DeadActors.Contains(checked((ushort)(LocalDungeonNavigation.ActorBase(run)+row.i)))))
                    return Result(LocalDungeonCombatStatus.Rejected,actor,"Hell pillar still has a living earlier phase");
            }
        }
        if(run.Definition?.Id==LocalWisdomRules.Dungeon)
        {
            int wisdomIndex=actor-LocalDungeonNavigation.ActorBase(run);
            if(run.Definition.WisdomReward is {PillarRewards:true}&&wisdomIndex>=0&&wisdomIndex<room.Monsters.Length
                &&room.Monsters[wisdomIndex].HellPhase>0&&room.Monsters.Select((monster,index)=>(monster,index))
                    .Any(row=>row.monster.HellPhase==0&&row.monster.BlocksRoom
                        &&!run.DeadActors.Contains(checked((ushort)(LocalDungeonNavigation.ActorBase(run)+row.index)))))
                return Result(LocalDungeonCombatStatus.Rejected,actor,"Wisdom pillar still has a living ordinary blocker");
            if(wisdomIndex>=0&&wisdomIndex<room.Monsters.Length&&room.Monsters[wisdomIndex].HellPhase>1
                &&!(room.Monsters[wisdomIndex].HellPhase==8&&LocalDungeonCombatRules.IsBossCleanupReport(report,room.Monsters[wisdomIndex])))
            {
                ushort phase=room.Monsters[wisdomIndex].HellPhase;
                if(room.Monsters.Select((monster,index)=>(monster,index)).Any(row=>row.monster.HellPhase>0&&row.monster.HellPhase<phase
                    &&!run.DeadActors.Contains(checked((ushort)(LocalDungeonNavigation.ActorBase(run)+row.index)))))
                    return Result(LocalDungeonCombatStatus.Rejected,actor,"Wisdom pillar still has a living earlier phase");
            }
        }
        if(run.GmApcs.Any(a=>a.Actor==actor&&LocalGmApcRules.InRoom(a,run)))
        {
            // Administrative temporary actors never generate monster loot, EXP,
            // quest counters or clear eligibility. A repeated death is a no-op.
            assets=await store.ReadAssetsAsync(account,assets,token);LocalAssetsRules.Validate(assets,account);
            bool replay=run.DeadActors.Contains(actor);
            return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(replay?LocalDungeonCombatStatus.Replay:LocalDungeonCombatStatus.Accepted,
                account,assets,run with {DeadActors=run.DeadActors.Add(actor)},actor,Apply:!replay){ProvenanceVersion="LocalGmApc/v1"});
        }
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        int index=actor-first;
        // 代号：盖波加 F4 3/4 阶段 (100003325 Maze 1)：4 面绕身战斗共享 Boss 房 (0,0) 的 109015730/109015736/109015883，
        // 以及巴卡尔攻坚战三龙/守门将跨房击杀（如冰龙 100003150 队友在 (0,1) 上报 Boss 房 (1,1) 的领主 actorKey）：
        // 自动解析回 Boss 房提交，避免被拒导致漏记击破与大地图锁血未解；
        // 正殿的两阶段有各自的战斗房间，禁止以一个房间的上报完成另一阶段。
        if((index<0||index>=room.Monsters.Length)&&!run.InCinematicLayer
            &&(LocalDungeonCombatRules.IsGaeBolgPhase4Dungeon(run.Definition)
                ||run.Definition is {Id:>100003149u and <=100003165u})
            &&run.Definition!.Rooms.FirstOrDefault(r=>r.X==run.Definition.BossX&&r.Y==run.Definition.BossY) is {} sharedBossRoom)
        {
            ushort bossFirst=LocalDungeonNavigation.ActorBase(run with {Room=sharedBossRoom});
            int bossIndex=actor-bossFirst;
            if(bossIndex>=0&&bossIndex<sharedBossRoom.Monsters.Length)
            {
                room=sharedBossRoom;
                first=bossFirst;
                index=bossIndex;
            }
        }
        if(index<0||index>=room.Monsters.Length)
        {
            // 110CN 剧情副本动态脚本场景物（如 3737 普鲁兹发电站客户端自生成的 16111/16112）：
            // 不在服务端静态生成表内，客户端以 owner=FFFF、零参与者完整 74B C39 上报移除时，
            // 按零副作用观测吸收，避免被拒刷屏或卡住剧情。
            if(run.Definition is {Client110RelaxedStory:true}&&!report.GmAuthorized
                &&report.ReportedOwnerKey==ushort.MaxValue&&actor>=1000
                &&LocalDungeonCombatRules.BodyMatches(report)&&report.CompleteBody.Length==74&&report.CompleteBody[30]==0)
            {
                return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Replay,
                    account,assets,run,actor,Apply:false,Reason:"Client110 story dynamic scenery cleanup observed")
                    {ProvenanceVersion="Client110StoryDynamicScenery/v1"});
            }
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Object is not a generated spawn in this room");
        }
        var monster=room.Monsters[index];
        if(run.Definition!.Id==100000177&&monster.Code==0)
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Memory Land reserved spawn is not a generated monster");
        if(run.WeiyangEntry is not null)
        {
            try
            {
                if(assets is null||!assets.Current(account))assets=await store.ReadAssetsAsync(account,assets?.BelongsTo(account)==true?assets:null,token);
                LocalWeiyangEntryRules.RequireCommitted(account,assets,run);
                if(run.WeiyangEntry.RunPlan.DynamicSpawns.Any(s=>s.Room.X==room.X&&s.Room.Y==room.Y&&s.RoomIndex==index&&s.DeferredByAltar))
                {
                    LocalWeiyangAltarObservation observed;
                    if(run.DeadActors.Contains(actor))
                    {
                        // A committed duplicate is no new observation. Restore
                        // only the proof validated from this actor's own receipt.
                        LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);
                        var saved=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(assets.Receipts[LocalDungeonCombatRules.DeathKey(run,room,actor)].Input)
                            ??throw new InvalidDataException("Weiyang altar death input is absent");
                        observed=saved.WeiyangAltar??throw new InvalidDataException("Weiyang altar death lacks its committed observation");
                        LocalWeiyangAltarRules.ValidateCommitted(run,room,actor,monster,saved,observed);
                        ushort observedOwner=BinaryPrimitives.ReadUInt16LittleEndian(Convert.FromHexString(observed.BodyHex).AsSpan(4));
                        if(report.ActorKey!=actor||report.ReportedOwnerKey!=observedOwner
                            &&!(LocalOperationHopeAdmission.IsWeiyangPartyRun(run)&&LocalGuildPartyDungeonCombatRules.SharedOwner(run,report)))
                            throw new InvalidDataException("Weiyang altar replay differs from its committed attribution");
                    }
                    else observed=LocalWeiyangAltarRules.Capture(account,run,room,actor,monster,report);
                    if(run.WeiyangAltarObservations.TryGetValue(actor,out var priorObservation)&&priorObservation!=observed)
                        throw new InvalidDataException("Weiyang altar combat conflicts with its previously published observation");
                    if(!run.WeiyangAltarObservations.ContainsKey(actor)&&run.WeiyangAltarObservations.Count>=run.WeiyangEntry.RunPlan.DynamicSpawns.Length)
                        throw new InvalidDataException("Weiyang altar observation collection exceeds the frozen actor count");
                    // A local proposal only. Success carries it into nextRun;
                    // rejected preparation and rollback publish no activation.
                    run=run with {WeiyangAltarObservations=run.WeiyangAltarObservations.SetItem(actor,observed)};
                }
                LocalWeiyangGroundRewards.GetDomain(run,room,actor,monster);
            }
            catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        }
        bool stormCleanup=LocalStormLaneRules.Supported(run.Definition!.Id)&&room.StormCleanup?.Index==index
            ||LocalStormLaneRules.IsArrival(run,room,index,report);
        if(stormCleanup&&!(room.StormCleanup?.Index==index?LocalStormLaneRules.MatchesCleanup(report,run):LocalStormLaneRules.Matches(report)))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Storm Lane dummy requires its bound zero-reward cleanup report");
        if(index==0&&LocalDungeonSettlementRules.IsGraveyardTerminal(run))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"The graveyard NPC survives the terminal movie");
        bool cinematic=LocalDungeonCinematicDestroy.Matches(report,run.Definition!,room,index,character.Id);
        if(run.Definition?.Id==LocalAventusStory.Dungeon&&room.MapId==100003323&&index is 1 or 2 or 3 or 4 or 6&&!cinematic)
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Aventus companions require their zero-reward final movie destruction");
        if(run.Definition?.Id==400000186&&room.MapId==400000708&&!cinematic)
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Weiyang story actor requires its zero-reward cinematic destruction");
        // A cinematic control dummy may only be removed by its frozen DESTROY,
        // never by an ordinary attributed kill (including a testing plugin).
        if(monster.Dummy&&LocalDungeonCinematicDestroy.Rule(room,index) is not null&&!cinematic)
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Cinematic control dummy requires its native destruction report");
        bool terminal=cinematic||LocalDungeonScriptTerminal.IsTarget(run,room,monster);
        if(terminal&&!cinematic&&!LocalDungeonScriptTerminal.ReportMatches(report,run))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Script terminal report differs from its bound native source");
        ushort companion=terminal||stormCleanup?(ushort)0:LocalDungeonCombatRules.ReportedCompanion(run,report);
        // 自爆/自伤死亡（如堕落者的盗贼 1082 石像被自己投掷的手雷炸死）：
        // 客户端以 owner=FFFF 上报且唯一参与者是死者自身。只有已知会自伤的
        // 怪物代码允许走这条无归属免奖励清房路径，避免任意怪物伪造自伤。
        bool selfOnly=LocalDungeonCombatRules.SelfParticipantDeath(report);
        bool selfDestruct=selfOnly&&LocalDungeonCombatRules.AllowsSelfInflictedDeath(monster,run.Definition);
        bool scriptedBoss=!terminal&&!stormCleanup&&!cinematic&&(run.Definition!.Id is 312 or 291100308 or 291100317&&monster.Type>=3
            &&LocalDungeonCombatRules.IsScriptedBossDeath(report,monster.Type,run.Definition.Id)
            ||LocalDungeonCombatRules.IsChaosThroneBossDeath(report,room,index,run.Definition.Id));
        bool transformedBoss=!terminal&&!stormCleanup&&!cinematic&&run.Definition!.Id==5114&&room.MapId==312205&&index==0
            &&LocalDungeonCombatRules.IsTransformedBossRemoval(report,monster.Code,run.Definition.Id);
        // 剧情终层的销毁也能匹配无归属 Boss 帧。已绑定电影证明时只保留剧情来源。
        bool aicBoss=!terminal&&LocalDungeonCombatRules.IsScriptedStoryBossDeath(report,room,index,run.Definition!);
        bool gaeBolgPhase4Scripted=report.ReportedOwnerKey!=character.Id
            &&!LocalGuildPartyDungeonCombatRules.SharedOwner(run,report)
            &&LocalDungeonCombatRules.IsGaeBolgPhase4ScriptedKill(report,monster,run.Definition!.Id,room.MapId);
        bool noblesseScripted=LocalDungeonCombatRules.IsNoblesseScriptedKill(report,monster,run.Definition!.Id,room.MapId);
        bool hopeMarker=LocalOperationHopeMarker.Known(run,monster.Code);
        if(hopeMarker&&!LocalOperationHopeMarker.Released(run,room,monster.Code,report))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Operation Hope marker requires its zero-reward ACT exit after the bound enemies die");
        bool nonBlockingRemoval=companion==0&&!terminal&&!stormCleanup&&LocalDungeonCinematicDestroy.Rule(room,index) is null
            &&!LocalDungeonScriptTerminal.IsTarget(run,room,monster)&&LocalDungeonCombatRules.IsNonBlockingCinematicRemoval(report,monster,run.Definition,room);
        bool suddenMissionClear=LocalSuddenDungeonMissionRules.IsClearDummy(run.Definition,room,monster);
        bool unattributed=hopeMarker||scriptedBoss||transformedBoss||aicBoss||gaeBolgPhase4Scripted||noblesseScripted||nonBlockingRemoval||suddenMissionClear||companion==0&&!terminal&&!stormCleanup&&LocalDungeonCinematicDestroy.Rule(room,index) is null
            &&(room.X!=run.Definition!.BossX||room.Y!=run.Definition!.BossY||selfDestruct)&&LocalDungeonCombatRules.IsUnattributedDeath(report,monster)
            &&(LocalDungeonCombatRules.UnattributedParticipantsInRoom(run,room,report)
                ||LocalDungeonCombatRules.UnattributedParticipantsInOtherRooms(run,room,report))
            &&(!selfOnly||selfDestruct);
        bool treantCleanup=!terminal&&!stormCleanup&&!unattributed
            &&run.Definition?.Id==164&&LocalDungeonCombatRules.IsTreantBreedingCleanup(room,index,run.Definition.Id)
            &&LocalDungeonCombatRules.IsTreantBreedingRemoval(report);
        // 结尾电影销毁的 Type3 Boss（92 雾都赫伊斯）不是普通清理：房间内必须另有
        // 已正常死亡的战斗 Boss，CommittedCleanupBoss 会强制这条依赖。
        bool cinematicBossCleanup=!terminal&&!stormCleanup&&!unattributed
            &&LocalDungeonCombatRules.IsCinematicBossCleanup(report,room,index,run.Definition!.Id,run.Definition);
        bool arbitratorPillar=!terminal&&!stormCleanup&&!unattributed
            &&LocalDungeonCombatRules.IsArbitratorPillarCleanup(run,room,monster,report);
        bool cleanup=!terminal&&!stormCleanup&&!unattributed
            &&(LocalDungeonCombatRules.IsBossCleanupReport(report,monster)||treantCleanup||cinematicBossCleanup||arbitratorPillar);
        bool removal=terminal||stormCleanup||cleanup||unattributed;
        string key=LocalDungeonCombatRules.DeathKey(run,room,actor);
        if(removal || assets is null || !assets.Current(account) || assets.Receipts.ContainsKey(key))
            assets=await store.ReadAssetsAsync(account,assets,token);
        if(hopeMarker&&monster.Code==LocalOperationHopeMarker.HiddenBossTracker)
        {
            try{LocalOperationHopeMarker.RequireHiddenBossDeath(account,assets,run,room);}
            catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        }
        if(run.Definition?.Id==LocalWisdomRules.Dungeon)
        {
            try{LocalWisdomRules.RequireEntry(assets,run);}
            catch(Exception error) when(error is InvalidDataException or JsonException)
            {return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        }
        if(run.Definition?.Abaddon==true)
        {
            try{LocalAbaddonRules.RequireEntry(assets,run);}
            catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        }
        if(LocalStormLaneRules.Supported(run.Definition!.Id))
        {
            try{LocalStormLaneRules.RequireEntry(assets,run);}
            catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        }
        if(LocalRubyCurse.Supported(run.Definition!.Id))
        {
            try{LocalRubyCurse.RequireEntry(assets,run);}
            catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        }
        if(LocalWatcherRules.Supported(run.Definition.Id))
        {
            try{LocalWatcherRules.RequireEntry(assets,run);LocalWatcherRules.RequireIntruderReady(account,assets,run,room,monster);}
            catch(Exception error) when(error is InvalidDataException or JsonException)
            {return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        }
        LocalDungeonSummonKill? summoned=null;
        if(!removal&&companion==0&&report.ReportedOwnerKey==ushort.MaxValue&&!report.GmAuthorized)
        {
            try
            {
                if(assets.Receipts.TryGetValue(key,out var recorded))
                {
                    var original=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(recorded.Input);
                    if(original?.SummonedActor is not null)
                    {
                        LocalDungeonSummonRules.ValidateCommitted(original,assets,recorded.Revision);
                        summoned=original.SummonedActor;
                    }
                }
                else summoned=LocalDungeonSummonRules.Qualify(account,assets,run,report,
                    (clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))());
            }
            catch(Exception error) when(error is InvalidDataException or JsonException or FormatException)
            {return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        }
        // 客户端本地助手（宠物/召唤/APC）补尾刀时原生 owner=FFFF，但玩家统计行仍在；
        // 若不放行，最后一只怪永远不提交，房间清不掉。
        bool assisted=!removal&&companion==0&&summoned is null
            &&LocalDungeonCombatRules.PlayerAssistedKill(report,monster,character.Id);
        if(!removal&&companion==0&&summoned is null&&!assisted&&(report.ReportedOwnerKey!=character.Id||report.ReportedOwnerKey is 0 or ushort.MaxValue)
            &&!evildomCohort&&!LocalExileCombatRules.SharedOwner(run,report)&&!LocalBlackPurgatoryCombatRules.SharedOwner(run,report)
            &&!LocalGuildPartyDungeonCombatRules.SharedOwner(run,report))
        {
            int diagKind=report.CompleteBody.Length>=33?BinaryPrimitives.ReadUInt16LittleEndian(report.CompleteBody.AsSpan()[31..]):0;
            int diagTail=report.CompleteBody[68+14*report.CompleteBody[30]];
            return Result(LocalDungeonCombatStatus.Rejected,actor,
                $"Report attribution does not match the current player [rows={report.CompleteBody[30]},kind={diagKind:X4},tail={diagTail},type={monster.Type},dummy={monster.Dummy},aic={monster.AiScriptIndex?.ToString()??"null"},player={character.Id},owner={report.ReportedOwnerKey},first={first},idx={index}]");
        }
        if(run.Definition!.ResourceHash.Length!=64||experience.Hash.Length!=64||run.MonsterExperienceTotals.Length!=4)
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Frozen resource provenance is unavailable");
        // New deaths plan from the current owner snapshot; the prepared write
        // rechecks all durable owner/epoch/revision and asset facts in its own
        // transaction. Replays and uncredited cleanup read their durable
        // dependency facts before responding or planning another death.
        LocalScriptTerminalProof? scriptProof=null;
        LocalStormLaneCleanupProof? stormProof=null;
        if(terminal||stormCleanup)
        {
            try
            {
                if(stormCleanup)
                    stormProof=assets.Receipts.TryGetValue(key,out var stormRecorded)
                        ?JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(stormRecorded.Input)?.StormCleanup
                            ??throw new InvalidDataException("Storm Lane cleanup replay lacks its committed qualification")
                        :LocalStormLaneRules.Prepare(account,assets,run,room,actor,report);
                else scriptProof=assets.Receipts.TryGetValue(key,out var recorded)
                    ?JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(recorded.Input)?.ScriptTerminal
                        ??throw new InvalidDataException("Script terminal replay lacks its committed qualification")
                    :cinematic?LocalDungeonCinematicDestroy.Prepare(account,assets,run,room,actor,report,quests)
                    :LocalDungeonScriptTerminal.Prepare(account,assets,run,room,actor,monster,report,quests);
            }
            catch(LocalCinematicAwaitingBossException)
            {
                if(command is not LocalDungeonDeathCommand)return Result(LocalDungeonCombatStatus.Rejected,actor,"Cinematic is awaiting its committed trigger boss");
                if(run.PendingBossCleanup.TryGetValue(actor,out var pending))
                {
                    if(pending.X!=room.X||pending.Y!=room.Y||pending.MapId!=room.MapId
                        ||!LocalDungeonCombatRules.SameDeferredReportShape(pending.CompleteBody.AsSpan(),report.CompleteBody.AsSpan()))
                        return Result(LocalDungeonCombatStatus.Rejected,actor,"Cinematic destruction conflicts with its frozen original report");
                    return Result(LocalDungeonCombatStatus.Deferred,actor,"Cinematic is awaiting its committed trigger boss");
                }
                if(run.PendingBossCleanup.Count>=Math.Min(256,room.Monsters.Length))return Result(LocalDungeonCombatStatus.Rejected,actor,"Deferred cleanup capacity exceeded");
                return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Deferred,account,assets,
                    run with {PendingBossCleanup=run.PendingBossCleanup.Add(actor,new(room.X,room.Y,room.MapId,report.CompleteBody))},actor,Apply:true,
                    Reason:"Cinematic is awaiting its committed trigger boss"));
            }
            catch(Exception error) when(error is InvalidDataException or JsonException)
            {return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        }
        ushort cleanupBoss=0;
        if(cleanup)
        {
            try{cleanupBoss=LocalDungeonCombatRules.CommittedCleanupBoss(account,assets,run,room,cleanupActor:actor,endingReport:report);}
            catch(InvalidDataException error)
            {
                // Native boss cleanup C39 may precede the attributed boss C39 on the
                // same connection. Preserve the report, but award and clear nothing.
                bool waiting=false;
                if(command is LocalDungeonDeathCommand&&room.X==run.Definition.BossX&&room.Y==run.Definition.BossY
                    &&!run.DeadActors.Contains(actor)&&!assets.Receipts.ContainsKey(key))
                {
                    try
                    {
                        for(int n=0;n<room.Monsters.Length;n++)
                            if(LocalDungeonCombatRules.RequiresCleanupBoss(run.Definition,room,n,index))
                            {
                                ushort boss=checked((ushort)(first+n));
                                if(run.DeadActors.Contains(boss))LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,boss);
                                else waiting=true;
                            }
                    }
                    catch(InvalidDataException){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
                }
                if(!waiting)return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);
                if(run.PendingBossCleanup.TryGetValue(actor,out var existing))
                {
                    if(existing.X!=room.X||existing.Y!=room.Y||existing.MapId!=room.MapId
                        ||!LocalDungeonCombatRules.SameDeferredReportShape(existing.CompleteBody.AsSpan(),report.CompleteBody.AsSpan()))
                        return Result(LocalDungeonCombatStatus.Rejected,actor,"Deferred cleanup conflicts with its frozen original report");
                    return Result(LocalDungeonCombatStatus.Deferred,actor,"Waiting for committed boss death");
                }
                if(run.PendingBossCleanup.Count>=Math.Min(256,room.Monsters.Length))return Result(LocalDungeonCombatStatus.Rejected,actor,"Deferred cleanup capacity exceeded");
                var pendingRun=run with {PendingBossCleanup=run.PendingBossCleanup.Add(actor,new(room.X,room.Y,room.MapId,report.CompleteBody))};
                return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Deferred,account,assets,pendingRun,actor,
                    Apply:true,Reason:"Waiting for committed boss death"));
            }
        }
        uint baseAward=removal||run.Definition.DisableExperience||monster.AiScriptIndex is not null||monster.HellPhase==8?0:experience.Reward(run.Definition,monster,run.RewardLevel);
        bool growthBonus=baseAward>0&&LocalDungeonCombatRules.HasGrowthContractBonus(account,context.Snapshot.Get<LocalChannelState>(),_time.GetUtcNow());
        uint award=growthBonus?LocalDungeonCombatRules.ApplyGrowthContractBonus(baseAward):baseAward;
        string input=LocalDungeonCombatRules.Input(account,run,room,actor,monster,report,experience.Hash,award,cleanupBoss,scriptProof,unattributed,summoned,stormProof);
        if(assets.Receipts.TryGetValue(key,out var prior))
        {
            CommandEffect Conflict()=>new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Rejected,
                account,assets,run,actor,Reason:"Death qualification conflicts with its permanent receipt")
                {DeathConflict=new(key,prior.Input,input,run.DeadActors.Contains(actor))});
            if(!run.DeadActors.Contains(actor))
            {
                // 110CN 组队共享副本（未央/普通/智慧/希望/风暴/公会）的死亡事实是整队共享
                // 位图，但收据按角色独立持久化。组队投影与并发提交都可能让某个成员
                // session 的 DeadActors 落后于它自己已经提交的收据，此后再报到同一
                // actor 就会撞上自己的永久收据并被无限拒绝（历史上的打完 Boss 闪退）。
                // 只有收据与本次输入完全一致（即这只怪确实已被正式击杀）才回放并补
                // 回位图；输入不一致仍然是真冲突。单人 run 不走这里，保持原有严格语义。
                if((run.GuildParty is not null||LocalOperationHopeAdmission.IsSharedCombatRun(run))&&prior.Input==input)
                {
                    var repaired=run with {DeadActors=run.DeadActors.Add(actor)};
                    LocalDungeonDeathReceiptResult restored;
                    try{restored=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,repaired,room,actor);}
                    catch(InvalidDataException){return Conflict();}
                    string restoredVersion;
                    try
                    {
                        restoredVersion=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(prior.Input)?.Version
                            ??LocalDungeonCombatRules.Version;
                    }
                    catch(JsonException){restoredVersion=LocalDungeonCombatRules.Version;}
                    return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Replay,
                        account,assets,repaired,actor,Apply:true,Reason:"Shared party death receipt restored its roster bit")
                        {Drops=restored.Drops.Where(d=>run.GroundDrops.ContainsKey(d.ObjectKey)).ToImmutableArray(),
                            DropRuleHash=restored.DropRuleHash,QuestItemsChanged=!prior.Grants.IsDefaultOrEmpty,
                            ProvenanceVersion=restoredVersion});
                }
                return Conflict();
            }
            uint alternateAward=growthBonus?baseAward:LocalDungeonCombatRules.ApplyGrowthContractBonus(baseAward);
            string? alternateInput=baseAward>0&&alternateAward!=award
                ?LocalDungeonCombatRules.Input(account,run,room,actor,monster,report,experience.Hash,alternateAward,cleanupBoss,scriptProof,unattributed,summoned,stormProof)
                :null;
            if(prior.Input!=input&&prior.Input!=alternateInput)
            {
                // NOTI38 may make the native client report its own complete C39
                // after this spawn's GM death was already committed. It cannot
                // create another event, reward, drop projection or audit input.
                if(!report.GmAuthorized&&(!removal||cleanup&&LocalWisdomRules.IsPillarRewardActor(run,monster)))
                {
                    LocalDungeonDeathReceiptInput? original;
                    try{original=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(prior.Input);}
                    catch(JsonException){return Result(LocalDungeonCombatStatus.Rejected,actor,"Committed death source is malformed");}
                    // Native clients can report an already dead spawn again with
                    // updated combat statistics. Wisdom pillars keep exact replay;
                    // ordinary/Weiyang/Black Purgatory kills retain their first receipt.
                    string statsInput=original is not null
                        ?JsonSerializer.Serialize(original with {Body=Convert.ToBase64String(report.CompleteBody.AsSpan())}):"";
                    if(original is {Source:LocalDungeonCombatRules.Source,Version:LocalDungeonCombatRules.Version}
                        &&(statsInput==input||alternateInput is not null&&statsInput==alternateInput))
                    {
                        byte[] originalBody;
                        try
                        {
                            LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);
                            originalBody=Convert.FromBase64String(original.Body);
                        }
                        catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
                        if(LocalDungeonCombatRules.IsNativeStatisticsReplay(run,monster,report,originalBody))
                        {
                            string replayReason=run.BlackPurgatoryEntry?.Matches(run)==true?"BlackPurgatoryCommittedDeathStatistics"
                                :run.Definition?.Id==LocalWisdomRules.Dungeon?"WisdomCommittedOrdinaryDeathStatistics"
                                :run.WeiyangEntry is not null?"WeiyangCommittedDeathStatistics":"CommittedDeathStatistics";
                            return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Replay,
                                account,assets,run,actor,Reason:replayReason));
                        }
                    }
                    if(original is {Source:LocalDungeonCombatRules.GmSource,Version:LocalDungeonCombatRules.GmVersion})
                    {
                        try{LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);}
                        catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
                        return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Replay,
                            account,assets,run,actor,Reason:"NativeClientAfterGm")
                            {ProvenanceVersion=LocalDungeonCombatRules.GmVersion});
                    }
                }
                // Native party members can each report the same monster death or
                // boss-room cleanup with their own complete C39 body/owner. The
                // first qualified report owns the permanent receipt; expose only
                // its remaining ground objects and never create a second write.
                if((run.GuildParty is not null||LocalOperationHopeAdmission.IsSharedCombatRun(run))
                    &&!report.GmAuthorized&&!terminal&&!stormCleanup&&summoned is null&&companion==0
                    &&(!removal||cleanup||unattributed))
                {
                    LocalDungeonDeathReceiptInput? originalParty;
                    try{originalParty=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(prior.Input);}
                    catch(JsonException){return Result(LocalDungeonCombatStatus.Rejected,actor,"Committed death source is malformed");}
                    string expectedPartyVersion=cleanup?LocalDungeonCombatRules.BossCleanupVersion
                        :unattributed?LocalDungeonCombatRules.UnattributedVersion:LocalDungeonCombatRules.Version;
                    if(originalParty?.Source!=LocalDungeonCombatRules.Source||originalParty.Version!=expectedPartyVersion)
                        return Conflict();
                    LocalDungeonDeathReceiptResult replayed;
                    try{replayed=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);}
                    catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
                    var remainingDrops=removal?ImmutableArray<LocalDungeonGroundDrop>.Empty
                        :replayed.Drops.Where(d=>run.GroundDrops.ContainsKey(d.ObjectKey)).ToImmutableArray();
                    return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Replay,
                        account,assets,run,actor){Drops=remainingDrops,DropRuleHash=removal?"":replayed.DropRuleHash,
                            QuestItemsChanged=!removal&&!prior.Grants.IsDefaultOrEmpty,ProvenanceVersion=expectedPartyVersion});
                }
                return Conflict();
            }
            var committed=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);
            // Replay exposes only objects still on this room's ground, never
            // recreates an already consumed object or re-runs random selection.
            var remaining=committed.Drops.Where(d=>run.GroundDrops.ContainsKey(d.ObjectKey)).ToImmutableArray();
            return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Replay,
                account,assets,run,actor){Drops=remaining,DropRuleHash=committed.DropRuleHash,QuestItemsChanged=!prior.Grants.IsDefaultOrEmpty,
                    ProvenanceVersion=stormCleanup?LocalStormLaneRules.SourceVersion(stormProof!):summoned is not null?LocalDungeonSummonRules.Version:unattributed?LocalDungeonCombatRules.UnattributedVersion:terminal?LocalDungeonScriptTerminal.SourceVersion(scriptProof!):report.GmAuthorized?LocalDungeonCombatRules.GmVersion:cleanup?LocalDungeonCombatRules.BossCleanupVersion:companion!=0?LocalDungeonCombatRules.CompanionVersion:LocalDungeonCombatRules.Version});
        }
        if(run.DungeonCleared&&!(command is LocalDungeonDrainCleanupCommand&&removal))
        {
            try
            {
                if(!report.GmAuthorized&&command is LocalDungeonDeathCommand
                    &&LocalDungeonCombatRules.IsBakalDragonLadyPassageCleanup(account,assets,run,room,monster))
                {
                    if(run.DeadActors.Contains(actor))return Result(LocalDungeonCombatStatus.Replay,actor);
                    var cleaned=run with {DeadActors=run.DeadActors.Add(actor),PendingBossCleanup=run.PendingBossCleanup.Remove(actor)};
                    return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted,
                        account,assets,cleaned,actor,Apply:true){ProvenanceVersion="BakalDragonLadyPassageCleanup/v1"});
                }
            }
            catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
            if(LocalDungeonCombatRules.IsLateSettlementSpawnCleanup(run,room,report))
                return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted,account,assets,run)
                    {Reason=$"late clear cleanup ignored [actor={report.ActorKey},run={run.RunId:N}]"});
            return Result(LocalDungeonCombatStatus.Rejected,actor,"The completed run's death and experience facts are frozen");
        }
        if(run.DeadActors.Contains(actor))return Result(LocalDungeonCombatStatus.Rejected,actor,"Death qualification was already consumed");
        if(run.Definition.Tournament is not null)
        {
            try{LocalTournamentRules.RequireNextDeath(run,actor);}
            catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        }
        if(LocalStormWrathWeeklyRules.Supports(run.Definition!.Id))
        {
            try{LocalStormWrathWeeklyRules.RequireAdmission(account,run);}
            catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        }
        LocalQuestDropPlan questDrop;
        try{questDrop=removal||!enableServerQuestDropRolls
                ||run.Definition!.Difficulty<=4&&(!run.Definition.AllowsOrdinaryMonsterDrops
                    ||!LocalQuestDrops.HasSource(character,quests,run.Definition.Id,monster.Code,monster.AiScriptIndex is null?(byte)1:(byte)2,run.Definition.Difficulty))
            ?new([],null):LocalQuestDrops.Plan(account,assets,run,key,monster.Code,
                monster.AiScriptIndex is null?(byte)1:(byte)2,quests,questItems);}
        catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        bool apcIndependent=!removal&&drops is ILocalDungeonApcDropCatalog apcSource&&apcSource.SupportsApcIndependent(run,monster);
        bool wisdomPillarReward=LocalWisdomRules.IsPillarRewardActor(run,monster);
        bool pillarReward=wisdomPillarReward||LocalDungeonCombatRules.IsArbitratorDropDummy(run.Definition,monster)||LocalMistHellpartyRules.IsMistAnomalyDropDummy(run.Definition,monster);
        bool weiyangReward=run.WeiyangEntry is not null&&LocalWeiyangGroundRewards.GetDomain(run,room,actor,monster).Role!="static";
        bool weiyangStatic=run.WeiyangEntry is not null&&drops is ILocalWeiyangStaticChestDropCatalog chestSource&&chestSource.SupportsStaticChest(run,actor,monster);
        bool noDrops=run.Definition.DisableDrops||!pillarReward&&(removal||!weiyangReward&&!weiyangStatic&&!run.Definition.AllowsOrdinaryMonsterDrops||monster.AiScriptIndex is not null&&!apcIndependent||monster.HellPhase==8);
        bool hopeDrop=!removal&&!run.Definition.DisableDrops&&LocalOperationHopeMission.GroundEligible(run,monster);
        string dropHash=hopeDrop?operationHopeRewards?.Hash??"":noDrops?"":drops?.Hash??"";
        if(!noDrops&&drops is not null&&(dropHash.Length!=64||!dropHash.All(Uri.IsHexDigit)))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Prepared ground reward provenance is unavailable");
        bool itemsRestricted=drops is ILocalDungeonItemDropRestrictionCatalog restrictionSource&&restrictionSource.RestrictsItems(monster);
        bool materialEligible=run.Definition.OperationHope is null&&run.WeiyangEntry is null&&!itemsRestricted&&!nativeDropOnly&&!removal&&!report.GmAuthorized&&companion==0&&report.ReportedOwnerKey==character.Id
            &&materialDrops is not null&&LocalAwakeningMaterialDropRules.Eligible(run,monster);
        if(materialEligible&&(materialDrops!.Hash.Length!=64||!materialDrops.Hash.All(Uri.IsHexDigit)))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Prepared awakening material provenance is unavailable");
        // Drop sources resolve actor IDs against Room. The navigation state keeps the base room
        // so that the movie can return to it after the inner battle.
        var rewardRun=ReferenceEquals(room,run.Room??run.Definition.Start)?run:run with {Room=room};
        LocalDungeonDropPlan dropPlan;LocalDungeonFirstHuntProof? firstHunt;
        try
        {
            if(wisdomPillarReward)
            {
                LocalWisdomRules.RequirePillarPrerequisites(account,assets,run,room);
                if(drops is null)throw new InvalidDataException("Wisdom pillar reward catalog is unavailable");
            }
            firstHunt=LocalDungeonFirstHuntRules.Plan(account,assets,run,room,actor,monster,!removal,drops?.FirstHuntPolicy);
            dropPlan=hopeDrop?new((operationHopeRewards??throw new InvalidDataException("Operation Hope drops are unavailable")).PlanGround(run,actor,monster,character))
                :noDrops||drops is null?new([]):drops.Plan(rewardRun,actor,monster,character,firstHunt);
            LocalDungeonLuckRules.ValidateProof(dropPlan.Luck);
        }
        catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        if(dropPlan.Luck is {} luckProof&&(luckProof.Before!=character.Gameplay.Progression.LuckPoints||luckProof.CharacterLevel!=character.Level))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Luck plan differs from the current character");
        ImmutableArray<LocalDungeonDropReward> rewards=dropPlan.Rewards;
        LocalAwakeningMaterialDropProof? materialProof=null;
        if(materialEligible)
        {
            if(rewards.Any(LocalAwakeningMaterialDropRules.IsSealReward))
                return Result(LocalDungeonCombatStatus.Rejected,actor,"Ordinary drop prefix cannot contain an awakening seal");
            ImmutableArray<LocalDungeonDropReward> seals;
            try
            {
                seals=LocalOculusRewardRules.Supported(run.Definition.Id)
                    ?materialDrops!.RollOculus(account,assets,context.Snapshot.Get<LocalOculusState>()
                        ??throw new InvalidDataException("Oculus material drops require the current party"),run,actor,monster)
                    :materialDrops!.Roll(rewardRun,actor,monster);
            }
            catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
            try{LocalAwakeningMaterialDropRules.ValidateSelection(seals);}
            catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
            materialProof=LocalAwakeningMaterialDropRules.CreateProof(dropHash,materialDrops.Hash,rewards.Length,seals);
            rewards=rewards.AddRange(seals);dropHash=LocalAwakeningMaterialDropRules.CombineHash(dropHash,materialDrops.Hash);
        }
        LocalOculusBossDropPlan? bossDrop=null;
        if(!itemsRestricted&&!removal&&companion==0&&monster.AiScriptIndex is null&&oculus is not null
            &&LocalOculusRewardRules.Supported(run.Definition.Id))
        {
            try
            {
                bossDrop=!nativeDropOnly&&legacyOculusRewards
                    ?LocalOculusBossDropRules.Plan(account,assets,context.Snapshot.Get<LocalChannelState>(),
                        context.Snapshot.Get<LocalOculusState>(),oculus,run,room,actor,monster,
                        questItems??(_=>null),_time.GetUtcNow(),dropHash,rewards.Length,oculusRandom,oculusEquipment)
                    :null;
            }
            catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
            if(bossDrop is not null){rewards=rewards.AddRange(bossDrop.Rewards);dropHash=bossDrop.Hash;}
        }
        ImmutableArray<LocalDungeonGroundDrop> ground;
        bool arbitratorPity=LocalDungeonCombatRules.IsArbitratorDropDummy(run.Definition,monster)&&LocalArbitratorGaugeRules.IsFull(character.Gameplay);
        try{ground=removal&&!pillarReward?ImmutableArray<LocalDungeonGroundDrop>.Empty:LocalDungeonDropRules.Freeze(run,room,actor,character.Id,rewards,_time.GetUtcNow(),growth110:growth110,monsterId:(int)monster.Code,arbitratorBalancePity:arbitratorPity);}
        catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        // 非阻塞占位房（[monster team] 0）若还有活动 [hunt monster] 目标在本房间，
        // 不能由占位清理/提前清房触发 DungeonCleared，必须等目标击杀收据（任务6210）。
        // 任务要求的 [hunt monster] 目标即使由 ACT 以零行 owner=FFFF reason7 移除，也按
        // 击杀事实记入任务（零奖励/零掉落），并可放行本房间通关。
        // 智慧剧情层(PR#166)复用同一房间的多段层内收尾，按 DungeonCleared 判断一次性清房；
        // 其它房间仍按 ClearedRooms 去重。
        bool questTargetRemoval=removal&&monster.Type==3
            &&LocalQuestsRules.IsPendingMonsterKillTarget(character,quests,run,monster.Code);
        var (nextRun,clear,dungeonClear)=AdvanceDeath(run,character,ground,
            summoned is null?run.NativeSummon:new(summoned.AuthorizationKey,summoned.Actor),room,monster,actor,removal,
            cinematic,report,report.EvildomParty?.ElapsedMilliseconds);
        nextRun=nextRun with { Damage=removal?run.Damage:LocalDungeonDamage.AfterKill(run,report) };
        nextRun=LocalAbaddonMechanicsRules.Killed(run,nextRun,monster,clear,_time.GetTimestamp(),_time.TimestampFrequency);
        var change=removal?new LocalProgressionChange(character.Level,character.Stats,character.Gameplay.Progression)
            :LocalProgressionRules.AddExperience(character.Job,character.Level,character.Stats,character.Gameplay.Progression,award,progression);
        uint actual=checked((uint)(change.Progression.Experience-character.Gameplay.Progression.Experience));
        if(dropPlan.Luck is {} luck)change=change with {Progression=change.Progression with {LuckPoints=luck.After}};
        var totals=nextRun.MonsterExperienceTotals.ToArray();
        int kind=Math.Min(monster.Type,(byte)3);totals[kind]=(uint)Math.Min(uint.MaxValue,(ulong)totals[kind]+actual);
        nextRun=nextRun with {MonsterExperienceTotals=totals.ToImmutableArray()};
        var nextCharacter=character with {Level=change.Level,Stats=change.Stats,Gameplay=LocalSkillBuilds.ApplyProgression(character.Gameplay,change.Progression)};
        if(change.Level!=character.Level&&(change.Progression.GrowType&15)!=0&&skills is not null)
            nextCharacter=nextCharacter with {Gameplay=LocalSkillsRules.Advance(character.Job,change.Level,
                nextCharacter.Gameplay,change.Progression.GrowType,skills)};
        LocalWatcherGaugeProof? watcherGauge=null;
        if(run.Definition.Watcher is {} watcherSource&&!removal&&!monster.Dummy&&monster.BlocksRoom
            &&watcherSource.GaugeAwards.TryGetValue(monster.Code,out int gaugeAward)&&gaugeAward>0)
        {
            int beforeGauge=LocalWatcherGaugeRules.Read(nextCharacter.Gameplay);
            nextCharacter=LocalWatcherGaugeRules.Earn(nextCharacter,gaugeAward);
            watcherGauge=new(watcherSource.Hash,beforeGauge,gaugeAward,LocalWatcherGaugeRules.Read(nextCharacter.Gameplay));
        }
        if(dungeonClear&&run.Definition.Id==LocalDungeonCombatRules.ArbitratorDungeonId)
            nextCharacter=LocalArbitratorGaugeRules.AdvanceOnClear(nextCharacter,run.Seed);
        // 结尾电影销毁的Boss(如93阿登高地 75043 黎明之眼安祖·赛弗)本身就是该副本的
        // 击杀目标：客户端以冻结电影DESTROY上报(零奖励/零经验)，若目标正是进行中的
        // hunt enemy 任务目标，也要在击杀owner里推进计数，否则任务永远0/1、回调被拒。
        // Noire(3275)有独立电影任务路径，避免重复推进。
        if(!removal||questTargetRemoval||cinematic&&monster.Type==3&&!LocalNoireCinematic.Loaded(run))
            nextCharacter=LocalQuestsRules.AdvanceDungeon(nextCharacter,assets,
                new(key,checked((int)run.Definition.Id),LocalQuestDungeonEventKind.MonsterKilled,checked((int)monster.Code),MonsterKind:monster.AiScriptIndex is null?1:2,MapId:room.MapId,Difficulty:run.Definition.Difficulty){MonsterType=monster.Type},quests);
        if(cinematic&&LocalNoireCinematic.Loaded(run))nextCharacter=LocalNoireCinematic.Advance(nextCharacter,scriptProof!,key,quests);
        if(clear)nextCharacter=LocalDungeonCombatRules.AdvanceRoom(nextCharacter,assets,nextRun,room,quests);
        if(dungeonClear)nextCharacter=LocalQuestsRules.AdvanceDungeon(nextCharacter,assets,
            LocalQuestDungeonEvent.Cleared(run,room.MapId),quests);
        var deathResult=new LocalDungeonDeathReceiptResult(actor,actual,clear||dungeonClear,dungeonClear,
            LocalDungeonCombatRules.RoomMaps(room),nextRun.ClearElapsedMilliseconds,nextRun.MonsterExperienceTotals)
            {AdventureCredit=report.GmAuthorized||removal?null:LocalAdventureExperienceCredit.For(account,character.Level,award),Drops=ground,DropRuleHash=dropHash,QuestDrop=questDrop.Receipt,MaterialPolicy=materialProof,OculusBossPolicy=bossDrop?.Proof,Luck=dropPlan.Luck,FirstHunt=firstHunt,WatcherGauge=watcherGauge,ApcIndependentPolicy=apcIndependent?LocalDungeonApcDropRules.Create(run,monster,dropHash,rewards):null,WeiyangStaticChest=dropPlan.WeiyangStaticChest};
        try
        {
            LocalWeiyangGroundRewards.RequireDeathRewards(account,assets,run,room,actor,ground,deathResult.WeiyangStaticChest);
            if(run.Definition.WisdomReward is {PillarRewards:true})
                LocalWisdomRules.RequirePillarDeathRewards(account,assets,run,room,
                    JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(input)!,deathResult,checked(assets.Revision+1));
        }
        catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        string result=JsonSerializer.Serialize(deathResult);
        LocalAssetsSnapshot nextAssets;long abaddonMailId=0;LocalSuddenDungeonMissionRewardOutcome? suddenMissionReward=null;
        try
        {
            nextAssets=LocalAssetMutations.PlanChange(account,assets,[],questDrop.Grants,new(),new(key,input,result),nextCharacter);
            if(dungeonClear&&LocalStormWrathWeeklyRules.Supports(run.Definition.Id))
                nextAssets=LocalStormWrathWeeklyRules.Attach(nextAssets,nextRun,key);
            if(dungeonClear&&LocalRubyCurse.Supported(run.Definition.Id))nextAssets=LocalRubyCurse.AttachClear(nextAssets,nextRun,key);
            if(clear&&run.Definition.Abaddon)nextAssets=LocalAbaddonRules.AttachRoom(nextAssets,nextRun,key);
            if(clear&&run.Definition.Abaddon)
                (nextCharacter,nextAssets,abaddonMailId)=LocalAbaddonMailRules.Floor(nextCharacter,nextAssets,nextRun,key,_time.GetUtcNow());
            if(suddenMissionClear)
                (nextCharacter,nextAssets,suddenMissionReward)=LocalSuddenDungeonMissionRules.TryGrantCompletionRewards(
                    account,nextCharacter,nextAssets,nextRun,questItems,_time.GetUtcNow());
            nextAssets=LocalOculusBossDropRules.Attach(nextAssets,key,bossDrop?.Proof);
            nextAssets=LocalDungeonFirstHuntRules.Attach(nextAssets,key,firstHunt);
        }
        catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        LocalRaidPreyBattleClear? preyClear=null;LocalRaidStageBattleClear? stageClear=null;
        StageProgram? clearProgram=null;LocalRaidDungeonDefinition? clearPrepared=null;
        if(dungeonClear&&run.Gate==LocalRaidDungeonExecutor.Gate(3))
        {
            try
            {
                var execution=context.Snapshot.Get<LocalRaidExecutionState>();
                if(execution is null||raidStages is null||raidDungeons is null
                    ||!raidStages.TryGetOrdinary(3,out clearProgram)
                    ||!raidDungeons.TryGetOrdinary(3,execution.Stage.Scope.StageIndex,run.Definition.Id,out clearPrepared))
                    throw new InvalidDataException("Prey clear requires its registered exact source and prepared dungeon consumers");
                preyClear=LocalRaidPreyBattleClear.Prepare(context,clearProgram,clearPrepared,assets,nextAssets,
                    run,nextRun,room,actor,report,_time.GetTimestamp(),_time.GetUtcNow(),_time.TimestampFrequency,token);
                nextAssets=preyClear.Attach(nextAssets);
            }
            catch(Exception error) when(error is InvalidDataException or StageRuntimeException)
            {return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        }
        if(dungeonClear&&(run.Gate==LocalRaidDungeonExecutor.Gate(6)||run.Gate==LocalRaidDungeonExecutor.Gate(7)))
        {
            try
            {
                byte type=run.Gate==LocalRaidDungeonExecutor.Gate(6)?(byte)6:(byte)7;
                var execution=context.Snapshot.Get<LocalRaidExecutionState>();
                if(execution is null||raidStages is null||raidDungeons is null
                    ||!raidStages.TryGetOrdinary(type,out clearProgram)
                    ||!raidDungeons.TryGetOrdinary(type,execution.Stage.Scope.StageIndex,run.Definition.Id,out clearPrepared))
                    throw new InvalidDataException("Raid clear requires its exact registered source and prepared dungeon consumers");
                stageClear=LocalRaidStageBattleClear.Prepare(context,clearProgram,clearPrepared,assets,nextAssets,
                    run,nextRun,room,actor,report,_time.GetTimestamp(),_time.GetUtcNow(),_time.TimestampFrequency,raidSirocoForms,token);
                nextAssets=stageClear.Attach(nextAssets);
            }
            catch(Exception error) when(error is InvalidDataException or StageRuntimeException)
            {return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        }
        IPreparedLocalAssetsWrite write;
        LocalPetGrowthPlan? growth=null;
        if(clear&&petGrowth is not null&&run.Room is {} currentRoom&&currentRoom.X==room.X&&currentRoom.Y==room.Y)
        {
            ImmutableDictionary<Guid,LocalPetSatietyClock>? runtimeClocks=null;
            if(petGrowth.IsClient110&&context.Snapshot.Get<LocalPetRuntimeClockState>() is {} runtime
                &&runtime.Owner==account.OwnerGuid&&runtime.Epoch==account.Epoch&&runtime.CharacterId==character.Id)
            {
                var valid=ImmutableDictionary.CreateBuilder<Guid,LocalPetSatietyClock>();
                foreach(var row in character.Gameplay.SpecialAssets.Items)
                    if(row.Pet is {} pet&&petGrowth.Get(row.Template.TemplateId) is {Pet:var rule}
                        &&runtime.Clocks.TryGetValue(row.InstanceId,out var entry)
                        &&entry.PersistedSatiety==pet.Satiety&&Equals(entry.PersistedClock,pet.SatietyClock)
                        &&entry.Clock.ResourceHash==rule.CommonHash&&entry.Clock.SpendSeconds==rule.SpendSeconds
                        &&entry.Clock.RecoverSeconds==rule.RecoverSeconds&&entry.Clock.Maximum==rule.MaximumSatiety)
                        valid[row.InstanceId]=entry.Clock;
                if(valid.Count>0)runtimeClocks=valid.ToImmutable();
            }
            try
            {
                growth=LocalPetGrowthRules.Plan(account,assets,nextCharacter,nextAssets,run,actor,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),petGrowth,runtimeClocks);
                if(growth is not null){nextCharacter=growth.Character;nextAssets=growth.Assets;}
            }
            catch(InvalidDataException)
            {
                // Pet experience gain is an auxiliary room-clear bonus; never fault monster death / disconnect the player
                // when historical death/first-hunt receipt proofs are absent or compacted.
                growth=null;
            }
        }
        var battlePassCombat=!removal&&!assisted&&!report.GmAuthorized&&companion==0&&summoned is null&&!monster.Dummy&&monster.AiScriptIndex is null
            ?new LocalBattlePassCombatProof(run,nextRun,room,actor,quests):null;
        preyClear?.Revalidate(context,clearProgram!,clearPrepared!,assets,run,nextRun,token);
        stageClear?.Revalidate(context,clearProgram!,clearPrepared!,assets,run,nextRun,token);
        nextCharacter=LocalDungeonCheckpoint.Capture(nextCharacter,nextRun);
        if(growth is not null)growth=growth with {Character=nextCharacter};
        try
        {
            if(battlePassCombat is not null)
            {
                try
                {
                    write=await store.PrepareBattlePassCombatAsync(account,assets,nextCharacter,nextAssets,battlePassCombat,growth,token);
                }
                catch(InvalidDataException)
                {
                    // Battle Pass / main-mission proof is auxiliary progression; never fault monster death or disconnect the player.
                    battlePassCombat=null;
                    write=growth is null?preyClear is not null||stageClear is not null||suddenMissionReward is not null
                        ?await store.PrepareGameplayChangeAsync(account,assets,nextCharacter,nextAssets,token)
                        :await store.PrepareDungeonDeathAsync(account,assets,nextCharacter,nextAssets,token)
                        :await store.PreparePetGrowthAsync(account,assets,growth,token);
                }
            }
            else
            {
                write=growth is null?preyClear is not null||stageClear is not null||suddenMissionReward is not null
                    ?await store.PrepareGameplayChangeAsync(account,assets,nextCharacter,nextAssets,token)
                    :await store.PrepareDungeonDeathAsync(account,assets,nextCharacter,nextAssets,token)
                    :await store.PreparePetGrowthAsync(account,assets,growth,token);
            }
        }
        catch(LocalEntryPersistenceException){return Result(LocalDungeonCombatStatus.Rejected,actor,"Preparation rolled back");}
        catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        try
        {
            if(abaddonMailId==0&&(suddenMissionReward is null||suddenMissionReward.MailId==0))LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,nextAssets);
            else LocalCommerceExecutor.ValidatePrepared(account,assets,nextCharacter,
                LocalBattlePassGameplayProgress.Normalize(write,account,assets,nextCharacter,nextAssets),write.ProposedAccount,write.ProposedAssets);
            bool questChanged=!questDrop.Grants.IsEmpty||!LocalItemRules.SameProfile(character.Gameplay with {Progression=nextCharacter.Gameplay.Progression,DungeonCheckpoint=nextCharacter.Gameplay.DungeonCheckpoint,ArbitratorGauge=nextCharacter.Gameplay.ArbitratorGauge},nextCharacter.Gameplay);
            var accepted=new CommandEffect("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted,
                write.ProposedAccount,write.ProposedAssets,nextRun,actor,actual,questChanged,change.Level!=character.Level,true)
                {Drops=ground,DropRuleHash=dropHash,QuestItemsChanged=!questDrop.Grants.IsEmpty,DungeonClearCommitted=dungeonClear,
                    RaidExecution=preyClear?.Execution??stageClear?.Execution,RaidPlans=preyClear?.Plans??stageClear?.Plans??[],
                    RaidDungeon=preyClear?.BindCommitted(write.ProposedAssets)??stageClear?.BindCommitted(write.ProposedAssets),
                    PetGrowth=growth?.Notification,
                    SuddenMissionReward=suddenMissionReward,
                    ProvenanceVersion=stormCleanup?LocalStormLaneRules.SourceVersion(stormProof!):summoned is not null?LocalDungeonSummonRules.Version:unattributed?LocalDungeonCombatRules.UnattributedVersion:terminal?LocalDungeonScriptTerminal.SourceVersion(scriptProof!):report.GmAuthorized?LocalDungeonCombatRules.GmVersion:cleanup?LocalDungeonCombatRules.BossCleanupVersion:companion!=0?LocalDungeonCombatRules.CompanionVersion:LocalDungeonCombatRules.Version});
            return new("LocalDungeonCombat",Prepared:new LocalDungeonPreparedEffect(write,accepted,
                Result(LocalDungeonCombatStatus.Rejected,actor,"Commit rolled back")));
        }
        catch(InvalidDataException error){write.Dispose();return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        catch{write.Dispose();throw;}
    }
    private static uint Elapsed(long started)
    {
        long now=Stopwatch.GetTimestamp();
        return started<=0||now<started?0:(uint)Math.Min(uint.MaxValue,(now-started)*1000d/Stopwatch.Frequency);
    }
}
