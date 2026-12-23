using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class WatcherLifecycleTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Prion Watcher admission commits one effect entry with tickets fatigue and frozen doubled reward and preserves rollback replay",PrionEntry);
        foreach(var test in EndGuideCases())yield return test;
        yield return("Watcher entry atomically debits27 stones and fatigue and fences loading replay and reconnect",StoneEntry);
        yield return("Watcher missing materials rewards or durable owner never publish admission or charge fatigue",AdmissionRefusals);
        yield return("Watcher one-use and reusable passes retain exact persisted source without charging stones",PassEntries);
        yield return("Watcher committed boss dummy gauge and no-card result preserve all exit options and replay",CombatNoResult);
        yield return("Watcher and Terminal Guide rechallenge accepts passes without stones and preserves fatigue gauge and source refusals",RechallengeEligibility);
        yield return("110CN B57 dungeon Wisdom keeps the cleared room after the last 18 guide stones were spent",
            ()=>ConfirmSpecialRetry(LocalWisdomRules.Dungeon));
        yield return("110CN B57 dungeon Watcher keeps the cleared room after the last 27 guide stones were spent",
            ()=>ConfirmSpecialRetry(LocalWatcherRules.Dungeon));
        yield return("110CN B57 dungeon Terminal Guide preserves uncollected gear when another ticket cannot replace gauge",
            ()=>ConfirmSpecialRetry(LocalWatcherRules.EndGuide));
        yield return("110CN B62 dungeon Watcher spends a live timed pass before a retired fixed deadline",
            ()=>WithWatcherExpiry(true,false,WatcherTimedPass));
        yield return("110CN B62 dungeon Terminal Guide orders event stone stacks by slot when all deadlines are disabled",
            ()=>WithWatcherExpiry(true,true,TerminalStoneOrder));
        yield return("110CN B62 dungeon Watcher rejects expired tickets and retains reusable pass priority",
            ()=>WithWatcherExpiry(false,false,WatcherExpiryGuards));
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Prion Watcher MySQL entry rollback replay and reconnect preserve tickets fatigue and one effect debit",()=>PrionEntry(true));
        yield return("MySQL Terminal Guide gauge ticket fatigue admission rollback replay and cold read",()=>TerminalEntry(true));
        yield return("MySQL Watcher admission rolls back ticket fatigue receipt and actor publication before retry",MySqlAdmission);
        yield return("MySQL Watcher boss death gauge and terminal clear roll back together before retry",MySqlCombat);
    }

    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public int? DungeonGate(ushort town,ushort area)=>town==78&&area==0?182:null;
    }
    private sealed class Dungeons(LocalDungeonDefinition definition):ILocalDungeonCatalog
    {
        private static bool Qualified(LocalCharacter character)=>character.Gameplay.Initialized&&character.Level>=100
            &&character.Gameplay.Quests.Cleared.GetValueOrDefault(LocalWatcherRules.Quest)!=0;
        public byte? MinimumEntryLevel(int gate,uint id,LocalCharacter character)
            =>gate==182&&id==definition.Id&&character.Gameplay.Initialized
                &&character.Gameplay.Quests.Cleared.GetValueOrDefault(LocalWatcherRules.Quest)!=0?(byte)100:null;
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==182&&level>=100?[definition.Id]:[];
        public ImmutableArray<uint> AvailableForCharacter(int gate,LocalCharacter character)=>Qualified(character)?Available(gate,character.Level):[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>gate==182&&id==definition.Id&&level>=100?definition:null;
        public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint hint,ImmutableArray<ushort> eligible)
            =>Qualified(character)&&hint==0?Get(gate,id,character.Level):null;
        public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint hint,ImmutableArray<ushort> eligible,byte difficulty,uint seed,ushort stage)
            =>difficulty==0&&stage==0?GetForCharacter(gate,id,character,hint,eligible):null;
    }
    private sealed class Rewards(bool unavailable=false):ILocalWatcherEquipmentCatalog
    {
        public string Hash=>new('A',64);
        public int Calls {get;private set;}
        public LocalWatcherReward Plan(LocalWatcherResources source,uint seed)
        {
            Calls++;
            if(unavailable)throw new InvalidDataException("Synthetic Watcher reward preparation unavailable");
            return source.EndGuide?new(LocalWatcherRules.EndGuidePolicy,Hash,source.Hash,58000,null,null){Guaranteed=IntruderItem(false)}
                :new(LocalWatcherRules.Policy,Hash,source.Hash,155500,null,null);
        }
        public LocalWatcherReward Plan(LocalWatcherResources source,uint seed,bool prionBoost)
        {
            if(!prionBoost)return Plan(source,seed);
            if(source.EndGuide||unavailable)throw new InvalidDataException("Synthetic Prion reward unavailable");
            Calls++;return new(LocalWatcherRules.Policy,Hash,source.Hash,305500,null,null){PrionBoost=true};
        }
    }

    private sealed partial class Harness(QuestCinematicTests.Fixture fixture):IAsyncDisposable
    {
        public QuestCinematicTests.Fixture Fixture {get;}=fixture;
        public LocalAccountSnapshot Account=>Fixture.Account;
        public LocalAssetsSnapshot Assets=>Fixture.Assets;
        public LocalDungeonState Run {get;private set;}=LocalDungeonState.Empty;
        public LocalDungeonActorSpace? Actors {get;private set;}
        public Rewards Equipment {get;}=new();
        public LocalItemTemplate Stone {get;}=Template(LocalWatcherRules.Ticket,'C',999999);
        public LocalItemTemplate Pass {get;}=Template(490023038,'D',999999);
        public LocalItemTemplate Reusable {get;}=Template(490023670,'E',1);
        public LocalDungeonDefinition Definition {get;private set;}=null!;
        private static LocalItemTemplate Template(uint id,char hash,uint limit)
            =>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,limit,0,1,ushort.MaxValue,new(hash,64));
        public static async Task<Harness> Create(bool mysql=false,Guid? owner=null,bool endGuide=false,int gauge=300000)
        {
            var fixture=mysql?await QuestCinematicTests.Fixture.CreateMySql(owner:owner):await QuestCinematicTests.Fixture.Create("WATCHER-LIFECYCLE",owner:owner);
            var h=new Harness(fixture);var c=h.Account.Selected!;
            // Only this qualified character boundary is seeded. Every run, actor,
            // charge, loaded scene and later clear must be produced by commands.
            await fixture.Save(c with {Level=100,Gameplay=c.Gameplay with {Quests=LocalQuestState.Empty with
                {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(LocalWatcherRules.Quest,1)},
                WatcherGauge=endGuide?gauge:0,Progression=LocalProgressionRules.RefreshFatigue(c.Gameplay.Progression,DateTimeOffset.UtcNow)}});
            await fixture.Position(78,0,1100,300);
            h.PrepareWatcherDefinition(endGuide);
            return h;
        }
        private void PrepareWatcherDefinition(bool endGuide)
        {
            var tickets=new LocalWatcherTickets(27,new(Stone.TemplateId,Stone.ResourceHash,false),
                [new(Pass.TemplateId,Pass.ResourceHash,false),new(Reusable.TemplateId,Reusable.ResourceHash,true)],new('F',64));
            var source=new LocalWatcherResources(new('B',64),tickets,100000,300000,
                ImmutableDictionary<uint,int>.Empty.Add(109013264,1800),
                endGuide?LocalWatcherRules.EndGuideIntruders:[new(109013261,0,150000),new(109013271,0,5500)]){EndGuide=endGuide};
            var start=new LocalDungeonRoom(0,0,endGuide?100003454U:100003442U,[]);
            var boss=new LocalDungeonRoom(1,0,endGuide?100003473U:100003443U,[new(endGuide?109013262U:109013264U,135,0),new(endGuide?109013275U:LocalWatcherRules.Terminal,135,3){Dummy=true}]);
            Definition=new(endGuide?LocalWatcherRules.EndGuide:LocalWatcherRules.Dungeon,100,0,1,0,start)
                {BasisLevel=135,Rooms=[start,boss],ResourceHash=new('6',64),EntryFatigueCost=8,RoomFatigueCost=0,
                    HellDungeon=true,DisableClearReward=true,SelectableDifficulties=[0],Watcher=source};
        }
        public LocalDungeonExecutor Entry(ILocalWatcherEquipmentCatalog? equipment=null,bool durable=true,bool useDefaultEquipment=true)
            =>new(Fixture.EntryStore,new Towns(),new Dungeons(Definition),new FoundationExecutor(),durable?Fixture.AssetsStore:null,
                quests:new LocalGameplayRulesTests.QuestCatalog([]),clientDelegatedCombat:true,watcherEquipment:useDefaultEquipment?Equipment:equipment);
        public CommandContext Context(LocalDungeonState? run=null)
        {
            var states=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),Account)
                .Add(typeof(LocalAssetsSnapshot),Assets).Add(typeof(LocalDungeonState),run??Run);
            if(Actors is not null)states=states.Add(typeof(LocalDungeonActorSpace),Actors);
            return new(Account.OwnerGuid,new(true,0,null,states));
        }
        public async Task<LocalDungeonOutcome> Commit(SessionCommand command,LocalDungeonExecutor? executor=null)
        {
            var effect=await (executor??Entry()).ExecuteAsync(command,Context(),default);using var prepared=effect.Prepared;
            var failure=prepared?.Commit();var publication=failure??prepared?.Success??effect;
            var outcome=(LocalDungeonOutcome)publication.Outcome!;
            if(failure is null)
                foreach(var state in outcome.StateChanges)
                    switch(state)
                    {
                        case LocalAccountSnapshot account:Fixture.Account=account;break;
                        case LocalAssetsSnapshot assets:Fixture.Assets=assets;break;
                        case LocalDungeonState run:Run=run;break;
                        case LocalDungeonActorSpace actors:Actors=actors;break;
                    }
            return outcome;
        }
        public async Task Reject(SessionCommand command,LocalDungeonExecutor? executor=null,LocalDungeonState? stale=null)
        {
            string before=await Fixture.ReadFactsAsync(),memory=Memory();
            var effect=await (executor??Entry()).ExecuteAsync(command,Context(stale),default);using var prepared=effect.Prepared;
            var outcome=(LocalDungeonOutcome)effect.Outcome!;
            Check.True(prepared is null);Check.Equal(LocalDungeonStatus.Rejected,outcome.Result);
            Check.True(outcome.StateChanges.IsEmpty);Check.Equal(before,await Fixture.ReadFactsAsync());Check.Equal(memory,Memory());
        }
        private static readonly JsonSerializerOptions Json=new(){IncludeFields=true,MaxDepth=128};
        public string Memory()=>JsonSerializer.Serialize(new {Run,Actors},Json);
        public uint Count(uint id)=>checked((uint)LocalItemRules.All(Assets).Where(item=>item.Template.TemplateId==id).Sum(item=>(long)item.Count));
        public async Task Fund(params (LocalItemTemplate Template,uint Count)[] rows)
        {
            var grants=rows.Select(row=>new LocalAssetGrant(row.Template,row.Count,new(0,0),new byte[119].ToImmutableArray())).ToImmutableArray();
            var next=LocalAssetMutations.PlanChange(Account,Assets,[],grants,new());
            using var write=await Fixture.AssetsStore.PrepareGameplayChangeAsync(Account,Assets,Account.Selected!,next,default);
            write.Commit();Fixture.Account=write.ProposedAccount;Fixture.Assets=write.ProposedAssets;
        }
        public async Task Select()=>Check.Equal(LocalDungeonStatus.SelectorOpened,(await Commit(new LocalDungeonSelectCommand(0))).Result);
        public async Task Reconnect()
        {
            await Fixture.Reconnect(Guid.NewGuid());Run=LocalDungeonState.Empty;Actors=null;
        }
        public ValueTask DisposeAsync()=>Fixture.DisposeAsync();
    }
    private static LocalDungeonEnterCommand Enter(uint id=LocalWatcherRules.Dungeon)=>new(id,true,0);

    private static async Task StoneEntry()
    {
        await using var h=await Harness.Create();await h.Fund((h.Stone,54));await h.Select();
        string before=await h.Fixture.ReadFactsAsync(),memory=h.Memory();
        var effect=await h.Entry().ExecuteAsync(Enter(),h.Context(),default);
        Check.True(effect.Prepared is not null);effect.Prepared!.Dispose();
        Check.Equal(before,await h.Fixture.ReadFactsAsync());Check.Equal(memory,h.Memory());
        ushort fatigue=h.Account.Selected!.Gameplay.Progression.Fatigue;
        Guid uid=LocalItemRules.All(h.Assets).Single().InstanceId;
        Check.Equal(LocalDungeonStatus.EntryStarted,(await h.Commit(Enter())).Result);
        Check.Equal((ushort)(fatigue-8),h.Account.Selected!.Gameplay.Progression.Fatigue);Check.Equal(27u,h.Count(h.Stone.TemplateId));
        Check.Equal(uid,LocalItemRules.All(h.Assets).Single().InstanceId);Check.Equal(LocalDungeonPhase.Loading,h.Run.Phase);
        Check.True(h.Actors is not null&&h.Actors.Owner==h.Account.OwnerGuid);LocalWatcherRules.RequireEntry(h.Assets,h.Run);
        var input=JsonSerializer.Deserialize<LocalWatcherEntryInput>(h.Assets.Receipts[LocalWatcherRules.EntryKey(h.Run.RunId)].Input)!;
        Check.Equal(uid,input.Tickets.Debits.Single().InstanceId);Check.Equal(27u,input.Tickets.Debits.Single().Count);
        int draws=h.Equipment.Calls;Guid run=h.Run.RunId;long revision=h.Assets.Revision;
        string paid=await h.Fixture.ReadFactsAsync();memory=h.Memory();
        Check.Equal(LocalDungeonStatus.EntryReplay,(await h.Commit(Enter())).Result);
        Check.Equal(paid,await h.Fixture.ReadFactsAsync());Check.Equal(memory,h.Memory());Check.Equal(draws,h.Equipment.Calls);
        Check.Equal(revision,h.Assets.Revision);Check.Equal(run,h.Run.RunId);
        Check.Equal(LocalDungeonStatus.Loaded,(await h.Commit(new LocalDungeonLoadedCommand())).Result);
        Check.Equal(LocalDungeonPhase.Ready,h.Run.Phase);Check.Equal(27u,h.Count(h.Stone.TemplateId));
        Check.Equal((ushort)(fatigue-8),h.Account.Selected!.Gameplay.Progression.Fatigue);
        paid=await h.Fixture.ReadFactsAsync();
        Check.Equal(LocalDungeonStatus.LoadReplay,(await h.Commit(new LocalDungeonLoadedCommand())).Result);Check.Equal(paid,await h.Fixture.ReadFactsAsync());
        var stale=h.Run;await h.Reconnect();
        Check.Equal(27u,h.Count(h.Stone.TemplateId));Check.Equal(uid,LocalItemRules.All(h.Assets).Single().InstanceId);
        Check.Equal((ushort)(fatigue-8),h.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.True(h.Assets.Receipts.ContainsKey(LocalWatcherRules.EntryKey(run)));await h.Reject(Enter(),stale:stale);
        await h.Select();Check.Equal(LocalDungeonStatus.EntryStarted,(await h.Commit(Enter())).Result);
        Check.True(h.Run.RunId!=run);Check.Equal(0u,h.Count(h.Stone.TemplateId));Check.Equal((ushort)(fatigue-16),h.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal(2,h.Assets.Receipts.Count(pair=>pair.Key.StartsWith("watcher-entry:",StringComparison.Ordinal)));
    }
    private static async Task AdmissionRefusals()
    {
        await using var h=await Harness.Create();await h.Fund((h.Stone,26));await h.Select();
        await h.Reject(Enter());Check.Equal(26u,h.Count(h.Stone.TemplateId));
        await h.Fund((h.Stone,1));
        await h.Reject(Enter(),h.Entry(useDefaultEquipment:false));
        await h.Reject(Enter(),h.Entry(new Rewards(true),useDefaultEquipment:false));
        await h.Reject(Enter(),h.Entry(durable:false));
        Check.True(!h.Assets.Receipts.Keys.Any(key=>key.StartsWith("watcher-entry:",StringComparison.Ordinal)));
        Check.Equal(LocalDungeonStatus.EntryStarted,(await h.Commit(Enter())).Result);Check.Equal(0u,h.Count(h.Stone.TemplateId));
    }
    private static async Task PassEntries()
    {
        foreach(bool reusable in new[]{false,true})
        {
            await using var h=await Harness.Create();var pass=reusable?h.Reusable:h.Pass;
            await h.Fund((h.Stone,27),(pass,1));await h.Select();ushort fatigue=h.Account.Selected!.Gameplay.Progression.Fatigue;
            Guid uid=LocalItemRules.All(h.Assets).Single(item=>item.Template.TemplateId==pass.TemplateId).InstanceId;
            Check.Equal(LocalDungeonStatus.EntryStarted,(await h.Commit(Enter())).Result);
            Check.Equal(27u,h.Count(h.Stone.TemplateId));Check.Equal(reusable?1u:0u,h.Count(pass.TemplateId));
            Check.Equal((ushort)(fatigue-8),h.Account.Selected!.Gameplay.Progression.Fatigue);
            var input=JsonSerializer.Deserialize<LocalWatcherEntryInput>(h.Assets.Receipts[LocalWatcherRules.EntryKey(h.Run.RunId)].Input)!;
            if(reusable){Check.True(input.Tickets.Debits.IsEmpty);Check.Equal(uid,input.Tickets.ReusablePass!.InstanceId);}
            else {Check.True(input.Tickets.ReusablePass is null);Check.Equal(uid,input.Tickets.Debits.Single().InstanceId);Check.Equal(1u,input.Tickets.Debits.Single().Count);}
            LocalWatcherRules.RequireEntry(h.Assets,h.Run);string paid=await h.Fixture.ReadFactsAsync();
            Check.Equal(LocalDungeonStatus.EntryReplay,(await h.Commit(Enter())).Result);Check.Equal(paid,await h.Fixture.ReadFactsAsync());
            await h.Reconnect();Check.Equal(27u,h.Count(h.Stone.TemplateId));Check.Equal(reusable?1u:0u,h.Count(pass.TemplateId));
        }
    }
    private static async Task MySqlAdmission()
    {
        await using var h=await Harness.Create(true);await h.Fund((h.Stone,54));await h.Select();
        string before=await h.Fixture.ReadFactsAsync(),memory=h.Memory();
        await h.Fixture.ExecuteMySqlAsync("""
            CREATE TRIGGER fail_watcher_entry BEFORE UPDATE ON local_entry_characters FOR EACH ROW
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic Watcher admission rollback'
            """);
        try
        {
            try{Check.Equal(LocalDungeonStatus.Rejected,(await h.Commit(Enter())).Result);}
            catch(LocalEntryPersistenceException){}
        }
        finally{await h.Fixture.ExecuteMySqlAsync("DROP TRIGGER fail_watcher_entry");}
        Check.Equal(before,await h.Fixture.ReadFactsAsync());Check.Equal(memory,h.Memory());
        Check.Equal(54u,h.Count(h.Stone.TemplateId));Check.True(h.Actors is null);
        ushort fatigue=h.Account.Selected!.Gameplay.Progression.Fatigue;
        Check.Equal(LocalDungeonStatus.EntryStarted,(await h.Commit(Enter())).Result);LocalWatcherRules.RequireEntry(h.Assets,h.Run);
        Check.Equal(27u,h.Count(h.Stone.TemplateId));Check.Equal((ushort)(fatigue-8),h.Account.Selected!.Gameplay.Progression.Fatigue);
        var receipt=h.Assets.Receipts[LocalWatcherRules.EntryKey(h.Run.RunId)];
        Check.Equal(h.Assets.Revision,receipt.Revision);Check.Equal(1,h.Assets.Receipts.Count(pair=>pair.Key.StartsWith("watcher-entry:",StringComparison.Ordinal)));
        string paid=await h.Fixture.ReadFactsAsync();
        Check.Equal(LocalDungeonStatus.EntryReplay,(await h.Commit(Enter())).Result);Check.Equal(paid,await h.Fixture.ReadFactsAsync());
        Guid run=h.Run.RunId;await h.Reconnect();
        Check.Equal(27u,h.Count(h.Stone.TemplateId));Check.Equal((ushort)(fatigue-8),h.Account.Selected!.Gameplay.Progression.Fatigue);
        var cold=h.Assets.Receipts[LocalWatcherRules.EntryKey(run)];
        Check.Equal(receipt.Input,cold.Input);Check.Equal(receipt.Result,cold.Result);Check.Equal(receipt.Revision,cold.Revision);
    }
}
