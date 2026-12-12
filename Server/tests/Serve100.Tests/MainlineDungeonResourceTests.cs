using System.Collections.Immutable;
using System.Buffers.Binary;
using Serve100.Infrastructure.Resources.NativePvf100;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    private sealed class Quests:ILocalQuestCatalog
    {
        internal Dictionary<ushort,LocalQuestDefinition> Rows=new()
        {
            [100]=LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc),
            [101]=LocalQuestCatalog.Parse(101,LocalGameplayRulesTests.MeetNpc.Replace("normal","epic",StringComparison.Ordinal)
                .Replace("meet npc","clear map",StringComparison.Ordinal).Replace("100\n[/int data]","201\n[/int data]",StringComparison.Ordinal)
                +"[dungeon info]\n14 -1\n[/dungeon info]\n[pre required quest]\n100\n[/pre required quest]\n")
        };
        public LocalQuestDefinition? Get(ushort id)=>Rows.GetValueOrDefault(id);
        public ImmutableArray<LocalQuestDefinition> All=>Rows.Values.ToImmutableArray();
        public uint ExperienceReward(LocalQuestDefinition q,byte level)=>0;
    }
    private const string World="[dungeon]\n14 [is clear quest] 100 15 [in progress] 101\n[/dungeon]\n[extra map]\n`other`\n[dungeon]\n16 -1\n[/dungeon]\n";
    private const string Room="[monster]\n51 1 0 100 200 0 1 1 `[fixed]` `[boss]`\n[/monster]\n";
    private static string Maze(int map,ushort quest=0)=>"[maze info]\n"+(quest==0?"":"[quest connection]\n0 "+quest+" -1\n")
        +"[size]\n2 1\n[greed]\n`BBEE`\n[map specification]\n`map` 0 0 "+map+" `boss` 1 0 "+(map+1)
        +"\n[/map specification]\n[start map]\n0 0\n[/start map]\n[boss map]\n1 0\n[/boss map]\n";
    private static string Dungeon=>"[minimum required level]\n21\n[basis level]\n23\n"+Maze(100)+Maze(200,101);
    private static LocalMainlineDungeonCatalog Catalog(Quests quests,string? dungeon=null,Func<uint,string>? readMap=null)=>
        LocalMainlineDungeonCatalog.Parse(new Dictionary<int,string>{{20,World},{21,"[dungeon]\n[/dungeon]\n"}},[14U,15U,16U],new HashSet<ushort>{101},quests,
            _=>dungeon??Dungeon,readMap??(_=>Room),code=>code==51,code=>code is 1 or 27011 or 27012);
    private static LocalCharacter Character(Quests quests,bool active=true)=>TownRouteCatalogTests.Character(25,[100]) with
    {
        Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Quests=LocalQuestState.Empty with
        {
            Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(100,1),
            Active=active?ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(101,new(quests.Get(101)!.Hash,[1],ImmutableHashSet<string>.Empty))
                :ImmutableDictionary<ushort,LocalActiveQuest>.Empty
        }}
    };
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Storm introduction episode binds accepted quest native maze and independent battle layer actors",StormIntroduction);
        yield return ("PVF preparation cache restores mainline dungeon rooms and quest gates without reusing owners",PreparationCache);
        yield return ("Wisdom introduction episode requires its accepted quest and keeps unrelated high level mazes closed",WisdomIntroduction);
        yield return ("Wisdom and ordinary episode objectives retain owner and objective refusals",WisdomEpisodeOwnership);
        yield return ("Los Chest farming admission preserves Mine Pain Dark aliases quests difficulty fatigue and maze qualification",LosChestFarmingAdmission);
        yield return ("Ghent farming admission binds both difficulties completed quest entry-only fatigue and every maze",GhentAdmission);
        yield return ("Memory Land farming admission preserves gate184 completed quest98 level and native difficulty1 and2",MemoryLandAdmission);
        yield return ("Known incomplete ordinary mainline resources remain explicit and cannot replace quest admission", IncompleteOrdinary);
        yield return ("Mainline frozen task-only placeholders preserve accepted branches and ordinary or changed declaration failures", QuestOnlyPlaceholders);
        yield return ("Mainline task-only placeholder coverage survives cold and warm prepared snapshots", QuestOnlyPreparationCache);
        yield return ("Mainline map display names retain raw references while gameplay strings remain strict",MapNames);
        yield return ("Mainline admission preserves gate level completed and active quest qualifications and frozen hashes",Admission);
        yield return ("Mainline parent hint selects only its accepted qualified child maze and retains blocked failures",ParentHint);
        yield return ("Mainline resources reject disconnected conditional and unavailable quest mazes without ordinary fallback",Failures);
        yield return ("Mainline deterministic placement and resource companions retain native row identities",Placements);
        yield return ("Mainline designated nonzero difficulty retains admission and isolates ordinary reward pools",Difficulty);
        yield return ("Brazier cinematic layer70487 is the only stage for quest3858 and stays a scene rather than an alias",BrazierCinematicLayer);
        yield return ("110CN bare quest selector unlocks linked quest maze in progress without relaxing explicit clear or 100-cap",Client110BareQuestSelector);
        yield return ("110CN Lotus mirror double-layer sequence, C191 kind2 and legacy single layered cutscene",Client110LotusMirrorSequenceAndSceneControlKind2);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Party Operation Hope two and four members enter and receive personal mission and result cards",OperationHopePartyTests.Admission);
        yield return ("Actual Operation Hope introduction6170 meets the Black Market NPC and unlocks gate77",OperationHopeIntroduction);
        yield return ("Actual Operation Hope clear and mission card uses native reward pools",LocalDungeonSettlementTests.OperationHopeRewardSource);
        yield return ("Actual Operation Hope gate branches terminal rooms and hidden mazes follow matched PVF",OperationHopeRoutes);
        yield return ("Operation Hope hidden Death Forest checker permits the PVF exit after the final ordinary kill in MySQL",LocalDungeonSettlementTests.OperationHopeHiddenForestExit);
        yield return ("Actual Operation Hope solo MySQL accepts selected route, charges region fatigue and grants its result once",LocalDungeonSettlementTests.OperationHopeSoloTransactions);
        yield return ("Actual story gate selections require the current Abaddon Revelation or Ozma quest",StoryGateSelections);
        yield return ("Actual Storm introduction episode preserves quest chain layered battle and ordinary route unlock",StormIntroductionResources);
        yield return ("Actual Weiyang introduction8720 admits only its accepted story quest and completes its target layer",WeiyangIntroductionResources);
        yield return ("Actual Wisdom introduction episode prepares native route experience rewards and target room progress",WisdomIntroductionResources);
        yield return ("Actual Wisdom series validates all five quests story layer settlement and repeatable dungeon unlock",WisdomSeriesResources);
        yield return("Actual farming special rewards Ghent Memory Land daily pools epic branches premium materials and frozen replay",GhentSpecialSource);
        yield return ("Actual mainline resources prepare all qualified gates mazes and level100 rewards with explicit coverage gaps",Actual);
    }
    private static async Task Client110LotusMirrorSequenceAndSceneControlKind2()
    {
        var quests=new Quests();
        var q3215=LocalQuestCatalog.Parse(3215,LocalGameplayRulesTests.MeetNpc
            .Replace("normal","epic",StringComparison.Ordinal)
            .Replace("meet npc","clear map",StringComparison.Ordinal)
            .Replace("100\n[/int data]","53543\n[/int data]",StringComparison.Ordinal)
            +"[dungeon info]\n26 -1\n[/dungeon info]\n");
        var q3211=LocalQuestCatalog.Parse(3211,LocalGameplayRulesTests.MeetNpc
            .Replace("normal","epic",StringComparison.Ordinal)
            .Replace("meet npc","clear map",StringComparison.Ordinal)
            .Replace("100\n[/int data]","53490\n[/int data]",StringComparison.Ordinal)
            +"[dungeon info]\n27 -1\n[/dungeon info]\n");
        quests.Rows[3215]=q3215;
        quests.Rows[3211]=q3211;

        string dgn26="[minimum required level]\n28\n[basis level]\n28\n"
            +Maze(58707)+Maze(53523)+Maze(53530)
            +"[maze info]\n[quest connection]\n0 3215 -1\n[size]\n4 1\n[greed]\n`BBFFFFEE`\n"
            +"[map specification]\n`map` 0 0 53537 `map` 1 0 53538 `map` 2 0 53539 `boss` 3 0 53543 `layered` 3 0 100008786 100008697\n[/map specification]\n"
            +"[start map]\n0 0\n[/start map]\n[boss map]\n3 0\n[/boss map]\n";
        string dgn27="[minimum required level]\n27\n[basis level]\n27\n"
            +"[maze info]\n[quest connection]\n0 3211 -1\n[size]\n2 1\n[greed]\n`BBEE`\n"
            +"[map specification]\n`map` 0 0 53490 `layered` 0 0 53510 `boss` 1 0 53491\n[/map specification]\n"
            +"[start map]\n0 0\n[/start map]\n[boss map]\n1 0\n[/boss map]\n";

        const string map53543="[monster]\n"
            +"107004987 1 0 970 240 0 2 1 `[fixed]` `[cinematic]` `[displayhuntdummy]` `[boss]` "
            +"109015474 1 0 495 184 0 1 1 `[fixed]` `[cinematic]` `[normal]` "
            +"75099 1 0 2405 -393 0 1 1 `[fixed]` `[cinematic]` `[displayhuntdummy]` `[boss]` "
            +"109015474 1 0 -254 949 0 1 1 `[fixed]` `[cinematic]` `[normal]` "
            +"109015585 1 0 -64 959 0 1 1 `[fixed]` `[cinematic]` `[normal]` "
            +"109015797 1 0 2337 -101 0 1 1 `[fixed]` `[cinematic]` `[displayhuntdummy]` `[boss]` "
            +"109015886 1 0 2428 -256 0 1 1 `[fixed]` `[boss]`\n[/monster]\n"
            +"[monster team]\n100 0 100 0 0 100 100\n[/monster team]\n";
        const string map100008786="[passive object]\n109109799 84 506 0\n[/passive object]\n";
        const string map100008697="[monster]\n"
            +"70160 1 0 2039 268 0 1 1 `[fixed]` `[cinematic]` `[displayhuntdummy]` `[boss]` "
            +"109015585 1 0 1397 911 0 1 1 `[fixed]` `[cinematic]` `[normal]` "
            +"109015474 1 0 49 993 0 1 1 `[fixed]` `[cinematic]` `[normal]` "
            +"75099 1 0 2642 1607 0 1 1 `[fixed]` `[cinematic]` `[displayhuntdummy]` `[boss]`\n[/monster]\n"
            +"[monster team]\n100 0 0 100\n[/monster team]\n";

        var catalog=LocalMainlineDungeonCatalog.Parse(
            new Dictionary<int,string>{{4,"[dungeon]\n26 -1 27 -1\n[/dungeon]\n"}},
            [26U,27U],new HashSet<ushort>{3215,3211},quests,
            id=>id==26U?dgn26:dgn27,
            map=>map switch{53543=>map53543,100008786=>map100008786,100008697=>map100008697,_=>Room},
            _=>true,isClient110:true);

        var ch=TownRouteCatalogTests.Character(29,[]) with
        {
            Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100},Quests=LocalQuestState.Empty with
            {
                Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty
                    .Add(3215,new(q3215.Hash,[1],ImmutableHashSet<string>.Empty))
                    .Add(3211,new(q3211.Hash,[1],ImmutableHashSet<string>.Empty))
            }}
        };

        // 1. 验证第二脊椎 53543 双层绑定与天帷禁地 53490 单层过场兜底
        var def26=catalog.Get(4,26U,ch,3215,[3215],0)??throw new InvalidOperationException("Missing 26/3215");
        var bossRoom=def26.Rooms.Single(r=>r.MapId==53543U);
        Check.True(LocalWisdomStory.LotusMirrorSequence(def26,bossRoom),"53543 must match LotusMirrorSequence");
        Check.Equal(100008786U,bossRoom.CinematicInterlude!.MapId);
        Check.Equal(0,bossRoom.CinematicInterlude.Monsters.Length);
        Check.Equal(100008697U,bossRoom.CinematicLayer!.MapId);
        Check.Equal(4,bossRoom.CinematicLayer.Monsters.Length);
        Check.Equal(70160U,bossRoom.CinematicLayer.Monsters[0].Code);

        var def27=catalog.Get(4,27U,ch,3211,[3211],0)??throw new InvalidOperationException("Missing 27/3211");
        var start27=def27.Rooms.Single(r=>r.MapId==53490U);
        Check.Equal(53510U,start27.CinematicLayer!.MapId);
        Check.Equal(0,start27.CinematicLayer.Monsters.Length);

        // 2. 验证三段式双层切换 (53543 -> 100008786 -> 100008697 -> 53543) 与 C191 kind=2
        string db=Path.Combine(Program.Work,"LOTUS-MIRROR-"+Guid.NewGuid().ToString("N")+".db");
        var store=new SqliteStateStore(db);
        await store.InitializeLocalEntryAsync(default);
        LocalAccountSnapshot account;
        using(var w=await store.PrepareLoginAsync(Guid.NewGuid(),default)){w.Commit();account=w.Proposed;}
        using(var w=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){w.Commit();account=w.Proposed;}
        var tpl=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Gameplay=ch.Gameplay};
        using(var w=await store.PrepareCreateAsync(account,"LOTUS",tpl,1,default)){w.Commit();account=w.Proposed;}
        using(var w=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.Selected,Selected=account.Characters.Single()},false,default)){w.Commit();account=w.Proposed;}
        using(var w=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default)){w.Commit();account=w.Proposed;}
        ch=account.Selected!;
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,ch.Id,LocalDungeonPhase.Ready,4,[26U],def26)
        {
            RunId=Guid.NewGuid(),Room=bossRoom,ActorFirst=402,
            InitializedRooms=ImmutableHashSet.Create<(byte,byte)>((3,0))
        };
        var exec=new LocalDungeonExecutor(store,null!,null!,new FoundationExecutor());
        CommandContext Ctx(LocalDungeonState s)=>new(account.OwnerGuid,new(true,0,null,
            ImmutableDictionary<Type,IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot),account)
                .Add(typeof(LocalDungeonState),s)));

        // C191 kind=2 在 110CN 剧情图必须放行，且 N170 编码合法；非 110CN 剧情图仍拒绝
        var ctrl2=(LocalDungeonOutcome)(await exec.ExecuteAsync(new LocalDungeonSceneControlCommand(0,2),Ctx(run),default)).Outcome!;
        Check.Equal(LocalDungeonStatus.SceneControl,ctrl2.Result);
        Check.Equal((byte)2,ctrl2.SceneControlKind);
        Check.Bytes([(byte)ch.Id,(byte)(ch.Id>>8),0,2],LocalDungeonPackets.SceneControl(ch.Id,0,2));
        var nonRelaxedRun=run with {Definition=def26 with {Client110RelaxedStory=false}};
        var ctrl2Rejected=(LocalDungeonOutcome)(await exec.ExecuteAsync(new LocalDungeonSceneControlCommand(0,2),Ctx(nonRelaxedRun),default)).Outcome!;
        Check.Equal(LocalDungeonStatus.Rejected,ctrl2Rejected.Result);

        // 切层 1: 53543 -> 100008786 (Interlude)
        var step1=(LocalDungeonOutcome)(await exec.ExecuteAsync(new LocalDungeonMoveCommand(3,0){Layer=true,Sequence=10},Ctx(run),default)).Outcome!;
        Check.Equal(LocalDungeonStatus.RoomStarted,step1.Result);
        Check.True(step1.Run.InCinematicLayer&&step1.Run.InCinematicInterlude);
        Check.Equal((byte)1,step1.Run.TransitionMode);
        Check.Equal(100008786U,step1.Run.Scene!.MapId);
        Check.True(step1.Run.CreateCurrentRoom);
        var load1=(LocalDungeonOutcome)(await exec.ExecuteAsync(new LocalDungeonLoadedCommand(),Ctx(step1.Run),default)).Outcome!;
        Check.Equal(LocalDungeonStatus.Loaded,load1.Result);
        Check.Equal(LocalDungeonPhase.Ready,load1.Run.Phase);

        // 切层 2: 100008786 -> 100008697 (Mirror Lotus)
        var step2=(LocalDungeonOutcome)(await exec.ExecuteAsync(new LocalDungeonMoveCommand(3,0){Layer=true,Sequence=11},Ctx(load1.Run),default)).Outcome!;
        Check.Equal(LocalDungeonStatus.RoomStarted,step2.Result);
        Check.True(step2.Run.InCinematicLayer&&!step2.Run.InCinematicInterlude);
        Check.Equal((byte)1,step2.Run.TransitionMode);
        Check.Equal(100008697U,step2.Run.Scene!.MapId);
        Check.Equal(4,step2.Run.Scene.Monsters.Length);
        Check.True(step2.Run.CreateCurrentRoom);
        var load2=(LocalDungeonOutcome)(await exec.ExecuteAsync(new LocalDungeonLoadedCommand(),Ctx(step2.Run),default)).Outcome!;
        Check.Equal(LocalDungeonStatus.Loaded,load2.Result);
        Check.Equal(LocalDungeonPhase.Ready,load2.Run.Phase);

        // 14948.act 在 70160 移除后触发 14949。必须按镜像层的 actor 回 N38，不能结算基础房。
        var combat=new LocalDungeonCombatExecutor(store,quests,null!,null!,new FoundationExecutor(),enabled:true);
        ushort mirrorActor=LocalDungeonNavigation.SceneActorBase(load2.Run);
        var mirrorDeath=LocalDungeonSettlementTests.StormAttributedDeath(mirrorActor,ch.Id);
        async Task<LocalDungeonCombatOutcome> Report(LocalDungeonState state,LocalDungeonDeathCommand death)
            =>(LocalDungeonCombatOutcome)(await combat.ExecuteAsync(death,Ctx(state),default)).Outcome!;
        var mirror=await Report(load2.Run,mirrorDeath);
        Check.Equal(LocalDungeonCombatStatus.Accepted,mirror.Result);
        Check.Equal(mirrorActor,mirror.Actor);
        Check.True(!mirror.Run.DungeonCleared&&!mirror.DungeonClearCommitted&&!mirror.QuestChanged&&mirror.Drops.IsEmpty&&mirror.ExperienceAward==0);
        Check.True(mirror.Run.ClearedRooms.IsEmpty&&mirror.Run.DeadActors.IsEmpty);
        Check.Equal(mirrorActor,(await Report(load2.Run,mirrorDeath)).Actor);
        Check.Equal((ushort)0,(await Report(load1.Run,mirrorDeath)).Actor);
        Check.Equal((ushort)0,(await Report(step2.Run,mirrorDeath)).Actor);
        Check.Equal((ushort)0,(await Report(load2.Run,mirrorDeath with {CompleteBody=[]})).Actor);
        Check.Equal((ushort)0,(await Report(load2.Run with {InitializedLayers=[]},mirrorDeath)).Actor);
        Check.Equal((ushort)0,(await Report(load2.Run,LocalDungeonSettlementTests.StormAttributedDeath((uint)(mirrorActor+3),ch.Id))).Actor);

        // 切层 3: 100008697 -> 53543 (回到基础房缓存场景)
        var step3=(LocalDungeonOutcome)(await exec.ExecuteAsync(new LocalDungeonMoveCommand(3,0){Layer=true,Sequence=12},Ctx(load2.Run),default)).Outcome!;
        Check.Equal(LocalDungeonStatus.RoomStarted,step3.Result);
        Check.True(!step3.Run.InCinematicLayer&&!step3.Run.InCinematicInterlude);
        Check.Equal((byte)2,step3.Run.TransitionMode);
        Check.Equal(53543U,step3.Run.Scene!.MapId);
        Check.True(!step3.Run.CreateCurrentRoom);
        var load3=(LocalDungeonOutcome)(await exec.ExecuteAsync(new LocalDungeonLoadedCommand(),Ctx(step3.Run),default)).Outcome!;
        Check.Equal(LocalDungeonStatus.Loaded,load3.Result);

        // 3. 验证 DungeonClearEvidence：杀一阶段假 Boss 107004987 (idx0, BlocksRoom=false) 不提前通关，
        //    杀真 Boss 109015886 (idx6, BlocksRoom=true) 才通关
        ushort bossBase=LocalDungeonNavigation.ActorBase(load3.Run);
        Check.True(!LocalDungeonCombatRules.DungeonClearEvidence(load3.Run with {DeadActors=[bossBase]},bossRoom,false),
            "Non-blocking phase-1 Lotus 107004987 must not clear dungeon early");
        Check.True(LocalDungeonCombatRules.DungeonClearEvidence(load3.Run with {DeadActors=[(ushort)(bossBase+6)]},bossRoom,false),
            "Blocking final Lotus 109015886 must satisfy DungeonClearEvidence");
    }

    private static Task Client110BareQuestSelector()
    {
        // 实机回归：天帷巨兽 worldmap4 采用裸写法 `100003313 3201`（美神维纳斯，无 [in progress] / [is clear quest]）。
        var quests=new Quests();
        var q3199=LocalQuestCatalog.Parse(3199,LocalGameplayRulesTests.MeetNpc);
        var q3201=LocalQuestCatalog.Parse(3201,LocalGameplayRulesTests.MeetNpc
            .Replace("normal","epic",StringComparison.Ordinal)
            .Replace("meet npc","clear map",StringComparison.Ordinal)
            .Replace("100\n[/int data]","100008782\n[/int data]",StringComparison.Ordinal)
            +"[dungeon info]\n100003313 -1\n[/dungeon info]\n[pre required quest]\n3199\n[/pre required quest]\n");
        quests.Rows[3199]=q3199;
        quests.Rows[3201]=q3201;

        string dgn="[minimum required level]\n24\n[basis level]\n24\n[difficulty level]\n1 0 0 0 0\n"
            +Maze(95079)+Maze(100008781,3201);
        const string bareWorld="[dungeon]\n21 -1 100003313 3201\n[/dungeon]\n";
        const string explicitClearWorld="[dungeon]\n100003313 [is clear quest] 3201\n[/dungeon]\n";

        var catalog110=LocalMainlineDungeonCatalog.Parse(
            new Dictionary<int,string>{{4,bareWorld}},[100003313U],new HashSet<ushort>{3201},quests,
            _=>dgn,_=>Room,code=>code==51,isClient110:true);

        var idleChar=TownRouteCatalogTests.Character(25,[3199]) with
        {
            Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Quests=LocalQuestState.Empty with
            {
                Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3199,1)
            }}
        };
        var activeChar=idleChar with
        {
            Gameplay=idleChar.Gameplay with {Quests=idleChar.Gameplay.Quests with
            {
                Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(3201,new(q3201.Hash,[1],ImmutableHashSet<string>.Empty))
            }}
        };
        var clearedChar=idleChar with
        {
            Gameplay=idleChar.Gameplay with {Quests=idleChar.Gameplay.Quests with
            {
                Cleared=idleChar.Gameplay.Quests.Cleared.Add(3201,1)
            }}
        };

        // 未接且未完成 3201 -> 不可进入 100003313
        Check.True(catalog110.Available(4,idleChar).IsEmpty);
        Check.True(catalog110.Get(4,100003313U,idleChar,0,[],0) is null);

        // 进行中 3201（美神维纳斯）-> Gate 4 放行 100003313 且进入剧情 Maze 1
        Check.True(catalog110.Available(4,activeChar).SequenceEqual(new uint[]{100003313U}));
        var activeMaze=catalog110.Get(4,100003313U,activeChar,3201,[3201],0);
        Check.True(activeMaze is not null,"Active quest 3201 must enter 100003313");
        Check.Equal((byte)1,activeMaze!.MazeIndex);

        // 完成 3201 后 -> 仍可进入普通 Maze 0
        Check.True(catalog110.Available(4,clearedChar).SequenceEqual(new uint[]{100003313U}));
        var ordinaryMaze=catalog110.Get(4,100003313U,clearedChar,0,[],0);
        Check.True(ordinaryMaze is not null,"Cleared quest 3201 must retain ordinary maze0 entry");
        Check.Equal((byte)0,ordinaryMaze!.MazeIndex);

        // 负例 1：显式 [is clear quest] 3201 在进行中绝不放行
        var explicitClearCatalog=LocalMainlineDungeonCatalog.Parse(
            new Dictionary<int,string>{{4,explicitClearWorld}},[100003313U],new HashSet<ushort>{3201},quests,
            _=>dgn,_=>Room,code=>code==51,isClient110:true);
        Check.True(explicitClearCatalog.Available(4,activeChar).IsEmpty);
        Check.True(explicitClearCatalog.Available(4,clearedChar).SequenceEqual(new uint[]{100003313U}));

        // 负例 2：100 级模式 (isClient110=false) 保持原严格语义
        var catalog100=LocalMainlineDungeonCatalog.Parse(
            new Dictionary<int,string>{{4,bareWorld}},[100003313U],new HashSet<ushort>{3201},quests,
            _=>dgn,_=>Room,code=>code==51,isClient110:false);
        Check.True(catalog100.Available(4,activeChar).IsEmpty);
        Check.True(catalog100.Available(4,clearedChar).SequenceEqual(new uint[]{100003313U}));
        return Task.CompletedTask;
    }

    private static Task IncompleteOrdinary()
    {
        // Independent fragments of the matched 638F PVF: these ordinary mazes
        // cannot be reconstructed from their declarations. Quest maze1 is complete.
        var q=new Quests();var character=Character(q);
        foreach(var (id,ordinary,reason) in new (uint,string,string)[]{
            (45,"[size]\n3 4\n[greed]\n`BBFFMMAAAAKKJJNNOOCCCCCC`\n[map specification]\n`boss` 0 0 9310\n[/map specification]\n[start map]\n1 3 0 3\n[/start map]\n[boss map]\n0 0\n[/boss map]\n","start coordinates (1,3) and (0,3) have no map specification"),
            (517,"[size]\n4 2\n[greed]\n`BBMMAAAAAADDFFEE`\n[map specification]\n`map` 1 0 15347 `map` 1 1 15348 `map` 2 1 15350 `boss` 3 1 15351\n[/map specification]\n[start map]\n0 0\n[/start map]\n[boss map]\n3 1\n[/boss map]\n","start coordinate (0,0) has no map specification"),
            (233,Maze(17244).Replace("[maze info]\n","",StringComparison.Ordinal),"map index entry 17244 is absent; ordinary branch also references 17245")})
        {
            var world=$"[dungeon]\n{id} -1\n[/dungeon]\n";
            var script="[minimum required level]\n21\n[basis level]\n23\n[maze info]\n"+ordinary+Maze(200,101);
            var catalog=LocalMainlineDungeonCatalog.Parse(new Dictionary<int,string>{{20,world}},[id],new HashSet<ushort>{101},q,
                _=>script,map=>map is 17244 or 17245?throw new InvalidDataException("Mainline map index entry is missing: "+map):Room,_=>true);
            var issue=catalog.Issues.Single();Check.Equal(0,issue.Maze);
            Check.True(issue.Reason.Contains(reason,StringComparison.Ordinal),issue.Reason);
            Check.True(catalog.Get(20,id,Character(q,false),0,[]) is null,"Incomplete ordinary maze grants no admission");
            Check.Equal((byte)1,catalog.Get(20,id,character,101,[101])!.MazeIndex);
        }
        return Task.CompletedTask;
    }
    private static Task MapNames()
    {
        byte[] raw=new byte[20];raw[0]=3;raw[5]=8;raw[10]=3;raw[15]=6;
        for(int i=0;i<4;i++)BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(i*5+1),i);
        string Original(int value)=>value switch {0=>"[map name]",1=>"<missing::name>",2=>"[monster]",_=>"[boss]"};
        string Display(int value)=>value==1?throw new InvalidDataException("missing display registry"):Original(value);
        string text=PvfArchive.DecodeDungeonMapScriptBounded(raw,Original,Display,true,1000);
        Check.True(text.Contains("<missing::name>")&&text.Contains("[boss]"));
        Check.Throws<InvalidDataException>(()=>PvfArchive.DecodeDungeonMapScriptBounded(raw,Original,Display,true,10));
        Check.Throws<InvalidDataException>(()=>PvfArchive.DecodeDungeonMapScriptBounded(raw[..19],Original,Display,true,1000));
        raw[6]=3; // Missing text moved into gameplay field must still fail.
        raw[16]=1;
        Check.Throws<InvalidDataException>(()=>PvfArchive.DecodeDungeonMapScriptBounded(raw,Original,Display,true,1000));
        return Task.CompletedTask;
    }
    private static Task Admission()
    {
        var quests=new Quests();var catalog=Catalog(quests);var c=Character(quests);
        Check.True(catalog.Available(20,c).SequenceEqual(new uint[]{14,15}));
        Check.True(catalog.Available(21,c).IsEmpty);Check.True(!catalog.Issues.Any(i=>i.Dungeon==0));Check.True(catalog.Available(20,c with {Level=20}).IsEmpty);
        Check.Equal((byte?)21,catalog.MinimumEntryLevel(20,14,c with {Level=20}));
        Check.True(catalog.MinimumEntryLevel(21,14,c) is null);
        Check.True(catalog.MinimumEntryLevel(20,15,Character(quests,false)) is null);
        Check.Equal((byte)1,catalog.Get(20,14,c,101,[101])!.MazeIndex);
        Check.Equal((byte)0,catalog.Get(20,14,Character(quests,false),0,[])!.MazeIndex);
        Check.True(catalog.Available(20,Character(quests,false)).SequenceEqual(new uint[]{14}));
        var lost=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=ImmutableDictionary<ushort,byte>.Empty}}};
        Check.True(catalog.MinimumEntryLevel(20,14,lost) is null);
        Check.True(catalog.Available(20,lost).IsEmpty);Check.True(catalog.Get(20,14,lost,0,[]) is null);
        Check.Throws<InvalidDataException>(()=>catalog.Get(20,14,c,101,[]));
        quests.Rows[101]=quests.Rows[101] with {Hash=new string('E',64)};
        Check.Equal((byte)0,catalog.Get(20,14,c,0,[101])!.MazeIndex);
        Check.True(catalog.Issues.Any(i=>i.Dungeon==16&&i.Reason.Contains("selector",StringComparison.Ordinal)));
        return Task.CompletedTask;
    }
    private static Task ParentHint()
    {
        var quests=new Quests();var child=quests.Rows[101];
        var parent=child with {Id=102,Kind=LocalQuestKind.QuestClear,Subtype=2,Data=[103,101],Children=[103,101],Hash=new('B',64)};
        quests.Rows[102]=parent;quests.Rows[103]=child with {Id=103,Parent=102,Hash=new('C',64)};
        quests.Rows[101]=child with {Parent=102};
        var c=Character(quests);c=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
            {Active=c.Gameplay.Quests.Active.Add(102,new(parent.Hash,[1],ImmutableHashSet<string>.Empty)),
             Cleared=c.Gameplay.Quests.Cleared.Add(103,1)}}};
        var catalog=Catalog(quests,"[minimum required level]\n21\n[basis level]\n23\n"+Maze(200,101));
        Check.Equal((byte)0,catalog.Get(20,14,c,102,[101,102])!.MazeIndex);
        Check.True(catalog.Get(20,14,c,102,[102]) is null,"A parent hint cannot accept its child");
        var absent=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.Remove(101)}}};
        Check.True(catalog.Get(20,14,absent,102,[101,102]) is null);
        var unordered=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Remove(103)}}};
        Check.True(catalog.Get(20,14,unordered,102,[101,102]) is null);
        var stale=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.SetItem(101,
            c.Gameplay.Quests.Active[101] with {ObjectiveHash=new('D',64)})}}};
        Check.True(catalog.Get(20,14,stale,102,[101,102]) is null);
        quests.Rows[101]=child;
        Check.True(Catalog(quests,"[minimum required level]\n21\n[basis level]\n23\n"+Maze(200,101)).Get(20,14,c,102,[101,102]) is null,
            "A parent hint does not fall back to an unrelated accepted quest");
        quests.Rows[101]=child with {Parent=102};
        var blocked=Catalog(quests,readMap:id=>id==201?throw new InvalidDataException("missing child room"):Room);
        Check.Throws<InvalidDataException>(()=>blocked.Get(20,14,c,102,[101,102]));
        return Task.CompletedTask;
    }
    private static Task Failures()
    {
        var entryOnly=LocalDungeonCatalog.ParseDefinition(14,Dungeon+"[use fatigue only start dungeon]\n8\n[/use fatigue only start dungeon]\n",_=>Room,_=>true,0,true)!;
        Check.Equal((ushort)8,entryOnly.EntryFatigueCost);Check.Equal((ushort)0,entryOnly.RoomFatigueCost);
        foreach(string invalid in new[]{"-1","65536","8 1"})
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseDefinition(14,Dungeon+"[use fatigue only start dungeon]\n"+invalid+"\n[/use fatigue only start dungeon]\n",_=>Room,_=>true,0,true));
        var q=new Quests();var c=Character(q);
        var catalog=Catalog(q,readMap:id=>id==201?Room+"[ai character]\n1 0 0 0 `[character]` `[normal]` 0 256\n[/ai character]\n":Room);
        Check.True(catalog.Issues.Any(i=>i.Dungeon==14&&i.Maze==1));
        Check.Throws<InvalidDataException>(()=>catalog.Get(20,14,c,101,[101]));
        Check.True(catalog.Get(20,14,Character(q,false),0,[]) is not null);
        var disconnected=Catalog(q,Dungeon.Replace("`BBEE`","`AAAA`",StringComparison.Ordinal));
        Check.True(disconnected.Definitions.IsEmpty&&disconnected.Available(20,c).IsEmpty);
        return Task.CompletedTask;
    }
    private static Task Placements()
    {
        var q=new Quests();var catalog=Catalog(q,Dungeon.Replace("[start map]\n0 0","[start map]\n0 0 1 0",StringComparison.Ordinal),
            _=>Room+"[ai character]\n27011 1 2 0 `[character]` `[normal]` 0 0 27012 3 4 0 `[character]` `[normal]` 0 0\n[/ai character]\n");
        Check.Equal(4,catalog.Definitions.Length);
        foreach(var d in catalog.Definitions)
        {
            Check.Equal((byte)0,d.Start.X);Check.Equal(2,d.Start.Companions.Length);
            Check.Equal((byte)1,d.Start.Companions[1].ScriptIndex);Check.True(d.Start.Companions.All(c=>c.CreditsPlayerKills&&c.Level==23&&c.Type==5));
        }
        var scripted=Catalog(q,readMap:_=>Room.Replace("`[boss]`","`[dummy]` `[boss]`",StringComparison.Ordinal)
            +"[passive object]\n0 1 2 0 77 3 4 0\n[/passive object]\n");
        Check.True(scripted.Definitions.Length>0);
        Check.True(scripted.Definitions.All(d=>d.Start.Monsters.Single().Type==3
            &&d.Start.PassiveObjectCodes.SequenceEqual(new uint[]{0,77})));
        Check.True(Catalog(q,readMap:_=>Room.Replace("`[boss]`","`[unknown]` `[boss]`",StringComparison.Ordinal)).Definitions.IsEmpty);
        foreach(var (tag,type) in new (string,byte)[]{("`[NPC]` 1069 `[boss]`",3),
            ("`[displayhuntdummy]` `[boss]`",3),("`[champion]` 0",1),("`[super champion]` 0",2)})
        {
            var modified=Catalog(q,readMap:_=>Room.Replace("`[boss]`",tag,StringComparison.Ordinal));
            Check.True(modified.Definitions.Length>0&&modified.Definitions.All(d=>d.Start.Monsters.Single().Type==type));
        }
        foreach(string bad in new[]{"`[champion]` 1 123","`[champion]`","`[NPC]` `[boss]`","`[unknown]`"})
            Check.True(Catalog(q,readMap:_=>Room.Replace("`[boss]`",bad,StringComparison.Ordinal)).Definitions.IsEmpty);
        byte[] zeroBody=new byte[74];zeroBody[4]=255;zeroBody[5]=255;
        Check.True(!LocalDungeonCombatRules.PassiveBodyMatches(new(0,ushort.MaxValue,zeroBody.ToImmutableArray())));
        return Task.CompletedTask;
    }
    private static Task Difficulty()
    {
        var quests=new Quests();var c=Character(quests);
        foreach(int difficulty in new[]{1,2,3,4})
        {
            var catalog=Catalog(quests,"[designate dungeon difficulty]\n"+difficulty+"\n"+Dungeon);
            Check.True(catalog.Definitions.Length>0&&catalog.Definitions.All(d=>d.Difficulty==difficulty&&!d.UsesOrdinaryRewards));
            var definition=catalog.Get(20,14,c,101,[101])!;
            Check.True(!definition.DisableExperience&&!definition.DisableDrops&&!definition.DisableClearReward,
                "Reward-pool eligibility does not rewrite native flags or the local monster EXP policy");
            var room=definition.Rooms.Single(r=>r.MapId==201);
            var run=new LocalDungeonState(Guid.NewGuid(),1,c.Id,LocalDungeonPhase.Ready,20,[14],definition){Room=room};
            var changed=LocalDungeonCombatRules.AdvanceRoom(c,new(run.Owner,1,c.Id,0,[]),run,room,quests);
            Check.Equal(0U,changed.Gameplay.Quests.Active[101].Remaining[0]);
        }
        Check.True(Catalog(quests,"[designate dungeon difficulty]\n5\n"+Dungeon).Definitions.IsEmpty);
        return Task.CompletedTask;
    }

    private static Task BrazierCinematicLayer()
    {
        const string maze="[maze info]\n[quest connection]\n0 3858 -1\n[clear condition]\n[destroy object]\n69292 1\n[/clear condition]\n"
            +"[size]\n4 2\n[greed]\n`BBBBBBBB`\n[map specification]\n`map` 0 1 70475 `boss` 3 1 70484 `layered` 3 1 70487\n[/map specification]\n"
            +"[start map]\n0 1\n[/start map]\n[boss map]\n3 1\n[/boss map]\n";
        // 目标迷宫是第4段（index3），前面保留空段只为对齐原生 maze 序号。
        string dungeon="[basis level]\n89\n[maze info]\n[maze info]\n[maze info]\n"+maze;
        const string boss="[monster]\n70201 1 0 543 228 0 1 1 `[fixed]` `[boss]`\n[/monster]\n"
            +"[ai character]\n56501 146 143 0 `[character]` `[normal]` 0 0\n[/ai character]\n";
        const string stage="[passive object]\n69292 279 274 0\n[/passive object]\n";
        LocalDungeonDefinition Parse(string layer,string connection="0 3858 -1")=>LocalDungeonCatalog.ParseDefinition(193,
            dungeon.Replace("0 3858 -1",connection, StringComparison.Ordinal),
            id=>id==70484?boss:id==70487?layer:"",code=>code==70201,3,true,code=>code==56501)!;
        var definition=Parse(stage);var room=definition.Rooms.Single(r=>r.X==3&&r.Y==1);
        Check.Equal(70484U,room.MapId);Check.Equal(70487U,room.CinematicLayer!.MapId);
        Check.True(room.CinematicLayer.Monsters.IsEmpty&&room.CinematicLayer.PassiveObjectCodes.Contains(69292));
        Check.True(!room.MapAliases.Contains(70487U));
        Check.True(room.Monsters.Single() is {Code:70201,Type:3,Dummy:false,BlocksRoom:true});
        Check.Throws<InvalidDataException>(()=>Parse(stage,"0 3857 -1"));
        Check.Throws<InvalidDataException>(()=>Parse(stage+"[monster]\n70202 1 0 0 0 0 1 1 `[fixed]` `[normal]`\n[/monster]\n"));
        Check.Throws<InvalidDataException>(()=>Parse(stage.Replace("69292","69293",StringComparison.Ordinal)));
        return Task.CompletedTask;
    }

    private static Task Actual()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();MainlineQuestResourceTests.ActualResources(quests);MainlineQuestionTests.ActualResources(quests);MainlineHuntSelectorTests.ActualResources(quests);
        var towns=new LocalTownRoutes(resources);MainlineNpcRangeTests.ActualResources(quests,towns);
        MainlineChildNpcRangeTests.ActualResources(quests,towns);
        var catalog=new LocalDungeonCatalog(resources,quests);var definitions=catalog.PreparedDefinitions();
        var noire=definitions.Single(d=>d.Id==239&&d.MazeIndex==2);
        var noireRoom=noire.Rooms.Single(r=>r.MapId==70168);
        Check.True(LocalNoireCinematic.SharedLayer(noire,noireRoom));Check.True(LocalNoireCinematic.Quest(quests.Get(3275)!));
        Check.Equal(1,noireRoom.CinematicDestroys.Length);Check.Equal(426U,noireRoom.CinematicDestroys[0].Movie);
        Check.Equal((byte)0,noireRoom.CinematicDestroys[0].Index);Check.True(noireRoom.CinematicDestroys[0].TriggerIndex is null);
        var treant=definitions.Single(d=>d.Id==164&&d.MazeIndex==4&&d.QuestConnections.SetEquals([3498]));
        var treantRoom=treant.Rooms.Single(r=>r.MapId==91638);
        Check.True(LocalDungeonCombatRules.TreantBreedingRoom(treantRoom));
        Check.Equal(8,treantRoom.Monsters.Length);
        var guardQuest=quests.Get(3265)!;
        Check.Equal(LocalQuestKind.ClearMap,guardQuest.Kind);Check.True(guardQuest.Data.SequenceEqual(new[]{70174}));
        var guardDungeon=definitions.Single(d=>d.Id==154&&d.QuestConnections.Contains(3265));
        var guardRoom=guardDungeon.Rooms.Single(r=>r.X==1&&r.Y==0);
        Check.Equal(70138U,guardRoom.MapId);Check.True(guardRoom.MapAliases.SetEquals(new uint[]{70172,70173,70174}));
        var guardActor=TownRouteCatalogTests.Character(49,3264);
        guardActor=guardActor with {Gameplay=guardActor.Gameplay with {Initialized=true,Quests=guardActor.Gameplay.Quests with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(3265,new(guardQuest.Hash,[1],ImmutableHashSet<string>.Empty))}}};
        var guardOwner=Guid.NewGuid();var guardAssets=new LocalAssetsSnapshot(guardOwner,1,guardActor.Id,guardActor.Revision,[]);
        var guardRun=new LocalDungeonState(guardOwner,1,guardActor.Id,LocalDungeonPhase.Ready,5,[154],guardDungeon){Room=guardRoom,RunId=Guid.NewGuid()};
        Check.Equal(1U,LocalDungeonCombatRules.AdvanceRoom(guardActor,guardAssets,guardRun,guardDungeon.Start,quests).Gameplay.Quests.Active[3265].Remaining[0]);
        var guardCleared=LocalDungeonCombatRules.AdvanceRoom(guardActor,guardAssets,guardRun,guardRoom,quests);
        Check.Equal(0U,guardCleared.Gameplay.Quests.Active[3265].Remaining[0]);
        Check.Equal(1,guardCleared.Gameplay.Quests.Active[3265].Receipts.Count);
        Check.Equal(1,LocalDungeonCombatRules.AdvanceRoom(guardCleared,guardAssets,guardRun,guardRoom,quests).Gameplay.Quests.Active[3265].Receipts.Count);
        // 674/675 pin 勇士(2) in the hunt row and in [dungeon info]; the row is a minimum,
        // so 王者(3) also counts while 普通/冒险 stay rejected.
        foreach(var (id,data) in new (ushort,int[])[]{
            (674,[163,2,63021,1,163,2,59018,1,163,2,59046,1]),(675,[82,2,61710,1,82,2,56503,1,82,2,56502,1])})
        {
            var difficultyQuest=quests.Get(id)!;
            Check.True(difficultyQuest.UnsupportedReason is null,id+": "+(difficultyQuest.UnsupportedReason??"null"));
            Check.Equal(LocalQuestKind.HuntMonster,difficultyQuest.Kind);
            Check.True(difficultyQuest.Data.SequenceEqual(data),string.Join(",",difficultyQuest.Data));
            Check.Equal(data[0],difficultyQuest.DestinationDungeons.Single());
            var difficultyActor=TownRouteCatalogTests.Character(100) with {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,
                Quests=LocalQuestState.Empty with {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(id,
                    new(difficultyQuest.Hash,ImmutableArray.Create(1U,1U,1U),ImmutableHashSet<string>.Empty))}}};
            var difficultyAssets=new LocalAssetsSnapshot(Guid.NewGuid(),1,difficultyActor.Id,difficultyActor.Revision,[]);
            foreach(int difficulty in new[]{2,3})
                Check.Equal(0U,LocalQuestsRules.AdvanceDungeon(difficultyActor,difficultyAssets,
                    new($"difficulty-{id}-{difficulty}",data[0],LocalQuestDungeonEventKind.MonsterKilled,data[2],Difficulty:difficulty),quests)
                    .Gameplay.Quests.Active[id].Remaining[0]);
            foreach(int difficulty in new[]{0,1})
                Check.True(ReferenceEquals(difficultyActor,LocalQuestsRules.AdvanceDungeon(difficultyActor,difficultyAssets,
                    new($"below-{id}-{difficulty}",data[0],LocalQuestDungeonEventKind.MonsterKilled,data[2],Difficulty:difficulty),quests)));
        }
        QuestDungeonCompletionTests.MixedActualResources(quests,catalog);
        Check.True(definitions.Select(d=>d.Id).Distinct().Count()>100);Check.True(definitions.Length>300&&definitions.Length<=4096);
        foreach(uint id in new uint[]{14,15,17,21,31,80,310,291100268,100000325})Check.True(definitions.Any(d=>d.Id==id));
        Check.True(definitions.Any(d=>d.Id==190&&d.QuestConnections.Contains(3838)));
        // I-0122：能源熔炉(193) maze3 Boss 房(3,1) 的剧情舞台层70487：钢铁意志-耐梅盖特
        // 死亡后客户端切层播放电影2710（quest3858 [look cinematic]）。
        var brazier=definitions.Single(d=>d.Id==193&&d.MazeIndex==3);
        var brazierRoom=brazier.Rooms.Single(r=>r.X==3&&r.Y==1);
        Check.Equal(70484U,brazierRoom.MapId);
        Check.Equal(70487U,brazierRoom.CinematicLayer!.MapId);
        Check.True(brazierRoom.CinematicLayer.Monsters.IsEmpty);
        Check.True(!brazierRoom.MapAliases.Contains(70487U));
        Check.True(brazierRoom.Monsters.Any(m=>m is {Code:70201,Type:3,Dummy:false,BlocksRoom:true}));
        var brazierMovie=quests.Get(3858)!;
        Check.True(brazierMovie.DungeonCinematicTarget is {Movie:2710,Map:70487});
        Check.True(LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(brazier)).Any(r=>r.MapId==70487U));
        Check.True(definitions.SelectMany(d=>d.Rooms).SelectMany(r=>r.Monsters).Any(m=>m.Level==100));
        var ordinary=definitions.Where(d=>d.UsesOrdinaryRewards).ToArray();
        var destructionSong=definitions.Single(d=>d.Id==100002476);
        var cinematicRoom=destructionSong.Rooms.Single(room=>room.MapId==100003288);
        Check.True(cinematicRoom.Monsters.Single().Code==109013068&&!cinematicRoom.Monsters[0].BlocksRoom);
        var anton=definitions.Single(d=>d.Id==233);
        Check.Equal((byte)1,anton.MazeIndex);Check.True(anton.QuestConnections.SetEquals([3778]));
        Check.True(anton.Rooms.Select(room=>room.MapId).ToHashSet().SetEquals(new uint[]{310064,310065}));
        Check.Equal((byte)2,anton.Difficulty);Check.True(!anton.UsesOrdinaryRewards&&!anton.DisableExperience);
        var antonQuest=quests.Get(3778)!;Check.Equal(LocalQuestKind.ClearMap,antonQuest.Kind);
        var actor=TownRouteCatalogTests.Character(84,3777);
        actor=actor with {Gameplay=actor.Gameplay with {Initialized=true,Quests=actor.Gameplay.Quests with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(3778,new(antonQuest.Hash,[1],ImmutableHashSet<string>.Empty))}}};
        Check.Equal(anton,catalog.GetForCharacter(28,233,actor,3778,[3778],0));
        // 客户端剧情入场包发送 difficulty=0；固定难度2的任务迷宫按 hint 命中固定难度进入。
        Check.Equal(anton,anton.SelectEnterDifficulty(3778,0));
        Check.Equal(anton,anton.SelectEnterDifficulty(3778,2));
        Check.True(anton.SelectEnterDifficulty(9999,0) is null);
        Check.True(anton.SelectEnterDifficulty(3778,1) is null);
        var target=anton.Rooms.Single(room=>LocalDungeonCombatRules.RoomMaps(room).Contains(310065U));
        var owner=Guid.NewGuid();var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[actor],actor);
        var assets=new LocalAssetsSnapshot(owner,1,actor.Id,actor.Revision,[]);
        var antonRun=new LocalDungeonState(owner,1,actor.Id,LocalDungeonPhase.Ready,20,[233],anton){Room=target,RunId=Guid.NewGuid()};
        Check.Equal(0U,LocalDungeonCombatRules.AdvanceRoom(actor,assets,antonRun,target,quests).Gameplay.Quests.Active[3778].Remaining[0]);
        var noItems=LocalQuestDrops.Plan(account,assets,antonRun,"difficulty2",target.Monsters[0].Code,1,quests,null);
        Check.True(noItems.Grants.IsEmpty&&noItems.Receipt is null);

        Check.Equal(ordinary.Length,ordinary.Select(d=>(d.Id,d.MazeIndex)).Distinct().Count());
        // Ruby Curse 按 ResourceVariant 区分同一迷宫的不同资源；共享迷宫约束只看同一变体。
        foreach(var shared in definitions.GroupBy(d=>(d.Id,d.MazeIndex,d.ResourceVariant)).Where(g=>g.Count()>1))
            Check.True(shared.All(d=>!d.UsesOrdinaryRewards)&&shared.Select(d=>d.ResourceHash).Distinct().Count()==1,
                "Only advancement quest qualifications may share an identical frozen maze: "+
                string.Join(" | ",shared.Select(d=>$"id={d.Id} maze={d.MazeIndex} diff={d.Difficulty} ord={d.UsesOrdinaryRewards} quests=[{string.Join(",",d.QuestConnections)}] hash={d.ResourceHash[..Math.Min(8,d.ResourceHash.Length)]}")));
        Check.True(catalog.UnavailableMainlineMazes.IsEmpty,"Matched PVF introduced an unexpected mainline resource gap");
        var questOnly=catalog.QuestOnlyMainlineMazes.OrderBy(row=>row.Dungeon).ToArray();
        Check.True(questOnly.Select(row=>(row.Dungeon,row.Maze)).SequenceEqual(new (uint,int)[]{(45,0),(233,0),(517,0)}));
        Check.True(questOnly.All(row=>row.DeclarationHash.Length==64&&!row.SelectorQuests.IsEmpty));
        Check.True(definitions.Where(d=>d.Id is 45 or 233 or 517).All(d=>!d.QuestConnections.IsEmpty),
            "Incomplete ordinary declarations must never replace qualified quest mazes");
        foreach(uint id in new uint[]{45,233,517})
            Check.True(definitions.Any(d=>d.Id==id&&d.MazeIndex>0),"Supported quest branches remain prepared: "+id);
        Check.True(ordinary.Where(d=>d.Id<100000000||d.Id==100000325).All(d=>d.Difficulty==0));
        var items=new LocalPvfItemTemplates(resources);
        items.Prepare(quests.All.SelectMany(q=>q.DropRules).Select(r=>r.Template).Distinct());
        MainlineQuestDropTests.ActualResources(quests,items);
        var drops=new LocalDungeonDropCatalog(resources,items);drops.Prepare(definitions);
        Check.True(drops.PreparedLevels.Contains(100));
        var paid=new LocalDungeonPaidCardRewardCatalog(resources,items);paid.Prepare(definitions);
        GhentActual(resources,catalog,drops,paid);
        MemoryLandActual(resources,catalog,drops,paid);
        File.WriteAllText(Path.Combine(Program.Work,"mainline-coverage.json"),JsonSerializer.Serialize(new
        {
            Dungeons=definitions.Select(d=>d.Id).Distinct().Order(),Mazes=definitions.Select(d=>(d.Id,d.MazeIndex)).Distinct().Count(),QualifiedDefinitions=definitions.Length,
            Rooms=definitions.GroupBy(d=>(d.Id,d.MazeIndex)).Sum(g=>g.First().Rooms.Length),Levels=drops.PreparedLevels,Issues=catalog.UnavailableMainlineMazes,QuestOnly=catalog.QuestOnlyMainlineMazes,
            UnsupportedQuests=quests.All.Where(q=>q.UnsupportedReason is not null).Select(q=>new{q.Id,q.UnsupportedReason}),
            ClientUI="NOT_OBSERVED"
        },new JsonSerializerOptions{WriteIndented=true}));
        return Task.CompletedTask;
    }
}
