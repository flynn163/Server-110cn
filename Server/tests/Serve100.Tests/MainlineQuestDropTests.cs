using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Data;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class MainlineQuestDropTests
{
    private const uint Item=10164820,Code=900;
    private static readonly ushort[] Supported=[3229,3233,3284,3291,3293,3297,3453,3459,3481,3489,3524,3545,3594,3597,3632,3635,3661,3668,3669,3710,3735,3747,6925];
    private static LocalItemTemplate Template(uint id=Item,uint stack=100)=>new(id,LocalItemKind.Stackable,177,232,ushort.MaxValue,stack,0,1,ushort.MaxValue,new('C',64));
    private static string Text(byte kind=1,byte rate=100,uint count=2,int cap=2)=>LocalGameplayRulesTests.MeetNpc.Replace("normal","epic")
        .Replace("meet npc","seeking").Replace("100\n[/int data]",$"{Item} 2\n[/int data]")
        +(kind==1?$"[monster reward item]\n{Code} 14 -1 {Item} {count} {rate} {cap}\n[/monster reward item]\n"
        :$"[enemy reward item]\n{Code} {kind} 14 -1 {Item} {count} {rate} {cap}\n[/enemy reward item]\n");
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN B13 quest difficulty 5 replays the planned collection grants and validates their source",()=>HighDifficultyReplay(5,false));
        yield return("110CN B13 quest difficulty 9 replays a capped collection roll without new grants",()=>HighDifficultyReplay(9,true));
        yield return("110CN B13 quest legacy collection replay retains its difficulty and source limits",LegacyReplay);
        yield return("Mainline quest drops parse complete bounded source rows and retain source kinds for all supported mainline collections",Grammar);
    }
    private sealed class Client110Catalog(LocalQuestDefinition quest):ILocalQuestCatalog
    {
        public bool TolerateCrossVersionActive=>true;
        public LocalQuestDefinition? Get(ushort id)=>id==quest.Id?quest:null;
        public ImmutableArray<LocalQuestDefinition> All=>[quest];
        public uint ExperienceReward(LocalQuestDefinition definition,byte level)=>0;
    }
    private static async Task HighDifficultyReplay(byte difficulty,bool capped)
    {
        const string key="quest-drop-replay";
        var quest=LocalQuestCatalog.Parse(3229,Text().Replace("14 -1",$"14 {difficulty}"),retainUnsupportedEligibility:true,isClient110:true);
        Check.True(quest.Client110Verified);
        var catalog=new Client110Catalog(quest);
        await using var f=await QuestCinematicTests.Fixture.Create("drop-replay",catalog:catalog);
        await f.Apply(new LocalQuestAcceptCommand(quest.Id),LocalGameplayStatus.Accepted);
        var room=new LocalDungeonRoom(0,0,100,[new(Code,1,3)]);
        var definition=new LocalDungeonDefinition(14,1,1,0,0,room){Difficulty=difficulty};
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,20,[14U],definition)
            {RunId=Guid.NewGuid(),Room=room};
        var assets=capped?f.Assets with {Items=[new(Guid.NewGuid(),Template(),2,0,177,new(0,0),new byte[119].ToImmutableArray(),[])]}:f.Assets;
        LocalQuestDropPlan Plan(ILocalQuestCatalog source)=>LocalQuestDrops.Plan(f.Account,assets,run,key,Code,1,source,_=>Template());
        Check.Throws<InvalidDataException>(()=>Plan(new LocalGameplayRulesTests.QuestCatalog(quest)));
        Check.True(Plan(new Client110Catalog(quest with {Client110Verified=false})).Receipt is null);
        var plan=Plan(catalog);
        var drops=plan.Receipt!;
        Check.Equal(capped?0u:2u,drops.Rolls.Single().Granted);
        var receipt=new LocalRewardReceipt(key,"","")
            {Grants=plan.Grants.Select(g=>new LocalAssetGrantResult(Guid.NewGuid(),g.Template.TemplateId,0,177,g.Count)).ToImmutableArray()};
        void Replay(LocalDungeonDefinition dungeon,uint code=Code)
            =>LocalQuestDrops.ValidateReceipt(drops,receipt,run with {Definition=dungeon},key,code,1);
        Replay(definition);
        Check.Throws<InvalidDataException>(()=>Replay(definition with {Difficulty=(byte)(difficulty-1)}));
        Check.Throws<InvalidDataException>(()=>Replay(definition with {Difficulty=10}));
        Check.Throws<InvalidDataException>(()=>Replay(definition with {DisableDrops=true}));
        Check.Throws<InvalidDataException>(()=>Replay(definition,Code+1));
    }
    private static Task LegacyReplay()
    {
        var rule=new LocalQuestDropRule(Code,1,14,-1,Item,2,100,2);
        var roll=new LocalQuestDropRoll(3229,new('A',64),0,rule,0,2,2,2);
        var receipt=new LocalRewardReceipt("legacy","",""){Grants=[new(Guid.NewGuid(),Item,0,177,2)]};
        void Replay(byte difficulty,int required)
        {
            var run=LocalDungeonState.Empty with {Definition=new(14,1,1,0,0,new(0,0,100,[])){Difficulty=difficulty}};
            var drops=new LocalQuestDropReceipt(LocalQuestDrops.LegacyVersion,[roll with {Rule=rule with {Difficulty=required}}]);
            LocalQuestDrops.ValidateReceipt(drops,receipt,run,receipt.Key,Code,1);
        }
        Replay(0,0);
        Replay(4,-1);
        Check.Throws<InvalidDataException>(()=>Replay(4,0));
        Check.Throws<InvalidDataException>(()=>Replay(5,-1));
        Check.Throws<InvalidDataException>(()=>Replay(9,-1));
        return Task.CompletedTask;
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Mainline quest drops preserve deterministic trials caps active hash and source kind",Planning);
        yield return("Storm Lane repeated breakable pot reports are silent and preserve quest and combat state",StormPots);
        foreach(byte kind in new byte[]{1,2,3})
        {
            byte source=kind;
            yield return($"Mainline quest drops kind{kind} commit item death and completion once with rollback and permanent replay",()=>Transaction(source));
        }
        yield return("Mainline quest drops repeated passive template v2 preserves hunt counts and once-per-room receipts",()=>Transaction(3,true));
        yield return("Mainline quest drops repeated passive full bag does not consume the room template opportunity",()=>FullBag(true));
        yield return("Mainline quest drops Host projects committed absolute inventory and idempotent replay",Projection);
        yield return("Mainline quest drops full quest bag rejects death atomically and retry retains original trials",()=>FullBag());
        yield return("Mainline dungeon collection claim debits materials atomically and rejects wrong sources missing items and stale runs",DungeonClaim);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual3229 collection25 belongs to dungeon31 and permits its completed dungeon claim qualification",()=>ActualCollection(3229,25,31));
        yield return("Actual3233 spider legs30 belong to dungeon32 and permit its completed dungeon claim qualification",()=>ActualCollection(3233,30,32));
    }
    private static Task ActualCollection(ushort id,uint count,uint dungeon)
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        string path=provider.ReadIndex("quest",1024*1024).Entries[id];
        var quest=LocalQuestCatalog.Parse(id,provider.ReadText(path,1024*1024));
        Check.Equal(LocalQuestKind.Seeking,quest.Kind);Check.Equal(count,quest.Materials.Single().Count);
        if(id==3229)Check.Equal(Item,quest.Materials.Single().Template);
        Check.True(quest.UnsupportedReason is null);
        var room=new LocalDungeonRoom(0,0,1,[]);
        var run=LocalDungeonState.Empty with {Definition=new(dungeon,1,0,0,0,room)};
        LocalQuestsRules.RequireDungeonObjective(quest,run);
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonObjective(quest,run with {Definition=run.Definition! with {Id=3}}));
        return Task.CompletedTask;
    }
    private static async Task DungeonClaim()
    {
        await using var f=await Fixture.Create();
        LocalQuestsExecutor Executor(LocalQuestDefinition? q=null,ILocalAssetsStore? store=null)=>new(store??f.Store,q is null?f.Quests:new LocalGameplayRulesTests.QuestCatalog(q),
            new LocalGameplayRulesTests.ProgressionCatalog(),id=>id==Item?Template():null,new FoundationExecutor());
        var request=new LocalQuestCompleteCommand(f.Quest.Id);
        var missing=await Executor().ExecuteAsync(request,f.Context(),default);
        Check.True(missing.Prepared is null);Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)missing.Outcome!).Result);
        await f.Kill();var account=f.Account;var assets=f.Assets;var run=f.Run;
        Check.True(!assets.Receipts.ContainsKey("quest:"+f.Quest.Id));
        var callback=await Executor().ExecuteAsync(new LocalQuestTriggerCommand(f.Quest.Id,0,0),f.Context(),default);
        Check.True(callback.Prepared is null);Check.Equal(LocalGameplayStatus.Progressed,((LocalGameplayOutcome)callback.Outcome!).Result);
        Check.Equal(account.Selected!.Revision,((LocalGameplayOutcome)callback.Outcome!).Account.Selected!.Revision);
        foreach(var q in new[]{f.Quest with {Kind=LocalQuestKind.SeekAndMeetNpc},f.Quest with {Grade="normal"},
            f.Quest with {DropRules=[]},f.Quest with {Materials=f.Quest.Materials.Add(new(Item+1,1))},
            f.Quest with {DropRules=f.Quest.DropRules.Select(r=>r with {Dungeon=99}).ToImmutableArray()},
            f.Quest with {DropRules=f.Quest.DropRules.Select(r=>r with {Difficulty=2}).ToImmutableArray()}})
        {
            var rejected=await Executor(q).ExecuteAsync(request,f.Context(),default);
            Check.True(rejected.Prepared is null);Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)rejected.Outcome!).Result);
        }
        string unclaimed=await f.ReadFactsAsync();
        var preview=await Executor().ExecuteAsync(request,f.Context(),default);Check.True(preview.Prepared is not null);preview.Prepared!.Dispose();
        Check.True(LocalItemRules.SameAssets(assets,await f.Store.ReadAssetsAsync(account,default)));
        Check.Equal(unclaimed,await f.ReadFactsAsync());
        // Fault after the receipt update, while its new claim is still uncommitted.
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_collection_claim BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            BEGIN
                IF NEW.gameplay_json<>OLD.gameplay_json AND EXISTS(
                    SELECT 1 FROM local_character_receipt_appends WHERE character_id=OLD.id
                    AND JSON_CONTAINS_PATH(CONVERT(receipts_json USING utf8mb4),'one','$."quest:3229"')
                ) THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='collection rollback';
                END IF;
            END
            """);
        try
        {
            var failed=await Executor().ExecuteAsync(request,f.Context(),default);Check.True(failed.Prepared is null);
            var fault=(LocalGameplayOutcome)failed.Outcome!;
            Check.Equal(LocalGameplayStatus.PersistenceFailure,fault.Result);Check.Equal("AssetsPrepare",fault.Reason);
            Check.True(LocalItemRules.SameAssets(assets,await f.Store.ReadAssetsAsync(account,default)));
            Check.Equal(unclaimed,await f.ReadFactsAsync());
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_collection_claim");}
        var effect=await Executor().ExecuteAsync(request,f.Context(),default);Check.True(effect.Prepared is not null);
        using(effect.Prepared!)
        {
            Check.True(effect.Prepared!.Commit() is null);var result=(LocalGameplayOutcome)effect.Prepared.Success.Outcome!;
            Check.Equal(LocalGameplayStatus.Completed,result.Result);f.Account=result.Account;f.Assets=result.Assets!;
        }
        Check.True(f.Assets.Items.IsEmpty);Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[f.Quest.Id]);
        var receipt=f.Assets.Receipts["quest:"+f.Quest.Id];
        Check.Equal(run.RunId,JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(receipt.Result)!.DungeonRunId);
        var replay=await Executor().ExecuteAsync(request,f.Context(),default);Check.True(replay.Prepared is null);
        Check.Equal(LocalGameplayStatus.Completed,((LocalGameplayOutcome)replay.Outcome!).Result);
        f.Run=f.Run with {RunId=Guid.NewGuid()};var stale=await Executor().ExecuteAsync(request,f.Context(),default);
        Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)stale.Outcome!).Result);
        // Reopening durable state in town preserves the one permanent claim.
        string claimed=await f.ReadFactsAsync();
        var cold=await f.ColdStoreAsync();
        f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        replay=await Executor(store:cold).ExecuteAsync(request,f.Context(false),default);Check.True(replay.Prepared is null);
        Check.Equal(LocalGameplayStatus.Completed,((LocalGameplayOutcome)replay.Outcome!).Result);
        Check.Equal(receipt.Result,f.Assets.Receipts[receipt.Key].Result);
        Check.Equal(claimed,await f.ReadFactsAsync());
    }
    public static void ActualResources(ILocalQuestCatalog quests,ILocalItemTemplates items)
    {
        foreach(ushort id in Supported)
        {
            var q=quests.Get(id)!;Check.True(q is {UnsupportedReason:null,Kind:LocalQuestKind.Seeking,Grade:"epic"},$"mainline drop quest{id}");
            Check.True(!q.DropRules.IsDefaultOrEmpty&&(id==3735?q.DropRules.All(r=>r.EnemyKind==3):q.DropRules.Any(r=>r.EnemyKind==1)));
            foreach(var row in q.DropRules)
            {
                var item=items.Get(row.Template)!;
                Check.True(item is {Kind:LocalItemKind.Stackable,FirstBagSlot:177,LastBagSlot:232,ResourceExpiration:null}&&LocalItemRules.ValidTemplate(item));
                Check.True(q.Materials.Any(m=>m.Template==row.Template));
            }
        }
        Check.True(quests.Get(3735)!.DropRules.Select(r=>r.Code).ToHashSet().SetEquals(new uint[]{16111,16112}));
        Check.True(quests.Get(3545)!.DropRules.Any(r=>r.EnemyKind==3));
        Check.True(quests.Get(3291)!.DropRules.Select(r=>r.Rate).ToHashSet().SetEquals(new byte[]{70,80,100}));
        Check.True(quests.Get(3481)!.DropRules.Any(r=>r.Count==2));
        Check.True(quests.Get(3747)!.DropRules.Any(r=>r.Rate==50));
    }
    private static Task Grammar()
    {
        foreach(ushort id in Supported)Check.Equal(1,LocalQuestCatalog.Parse(id,Text()).DropRules.Length);
        foreach(byte kind in new byte[]{1,2,3})Check.Equal(kind,LocalQuestCatalog.Parse(3545,Text(kind)).DropRules.Single().EnemyKind);
        var q=LocalQuestCatalog.Parse(3229,Text(rate:50,count:3,cap:-1));
        Check.Equal((byte)50,q.DropRules[0].Rate);Check.Equal(3U,q.DropRules[0].Count);Check.Equal(-1,q.DropRules[0].MaximumHeld);
        Check.Equal(1,LocalQuestCatalog.Parse(3229,Text().Replace("14 -1","14 1")).DropRules.Single().Difficulty);
        foreach(string invalid in new[]{Text(rate:101),Text(count:0),Text(cap:-2),Text(4),Text().Replace("900 14","0 14"),
            Text().Replace("14 -1","14 5"),Text().Replace("2 100 2","2 100"),Text().Replace("[/monster reward item]",""),
            Text()+"[monster reward item]\n900 14 -1 10164820 1 100 2\n[/monster reward item]\n"})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(3229,invalid));
        Check.Equal((byte)3,LocalQuestCatalog.Parse(3735,Text(3)).DropRules.Single().EnemyKind);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(100,Text()));
        return Task.CompletedTask;
    }
    private sealed class Experience:ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint monster,uint player,uint type,decimal multiplier)=>25;}
    private sealed class Fixture(MySqlTestDatabase database,MySqlWriteLease lease) : IAsyncDisposable
    {
        public MySqlStateStore Store {get;}=new(lease);
        public LocalAccountSnapshot Account=null!;public LocalAssetsSnapshot Assets=null!;
        public LocalDungeonState Run=null!;public LocalQuestDefinition Quest=null!;public LocalGameplayRulesTests.QuestCatalog Quests=null!;
        public bool Repeated;public LocalDungeonDeathCommand Report=null!;public LocalDungeonCombatExecutor Combat=null!;
        public string Key=>Repeated?LocalDungeonCombatRules.PassiveQuestDropKey(Run,Run.Room!,Code):Report.ActorKey==Code?LocalDungeonCombatRules.PassiveKey(Run,Run.Room!,Code):LocalDungeonCombatRules.DeathKey(Run,Run.Room!,402);
        public CommandContext Context(bool inDungeon=true)=>new(Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),Account).Add(typeof(LocalAssetsSnapshot),Assets)
            .Add(typeof(LocalDungeonState),inDungeon?Run:LocalDungeonState.Empty)));
        public async Task Save(LocalCharacter c,LocalAssetsSnapshot assets)
        {using var write=await Store.PrepareGameplayChangeAsync(Account,Assets,c,assets,default);write.Commit();Account=write.ProposedAccount;Assets=write.ProposedAssets;}
        public async Task ExecuteMySqlAsync(string text)
        {
            await using var db=await database.Factory.OpenAsync(default,dedicated:true);
            using var cmd=db.CreateCommand();cmd.CommandText=text;await cmd.ExecuteNonQueryAsync();
        }
        public async Task<MySqlStateStore> ColdStoreAsync()
        {
            await database.Factory.ClearPoolAsync();
            return new MySqlStateStore(lease);
        }
        public async Task<string> ReadFactsAsync()
        {
            await using var db=await database.Factory.OpenAsync(default,dedicated:true);
            await using var transaction=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,default);
            using var cmd=db.CreateCommand();
            cmd.Transaction=transaction;
            cmd.CommandText="""
                SELECT a.owner,a.epoch,a.selected_id,a.asset_revision,a.cera,c.id,c.revision,c.level,c.stats_json,
                    c.gameplay_json,c.gold,c.coin,r.receipts_json
                FROM local_entry_accounts a JOIN local_entry_characters c ON c.account=a.account
                    JOIN local_character_receipts r ON r.character_id=c.id WHERE c.id=@id;
                SELECT i.character_id,i.instance_id,i.location,i.slot,i.`count`,i.template_json,i.attributes_json,i.raw119,i.detail,
                    EXISTS(SELECT 1 FROM local_asset_uid_registry u WHERE u.uid=UNHEX(i.instance_id))
                FROM local_item_assets i WHERE i.character_id=@id ORDER BY i.instance_id;
                SELECT uid FROM local_asset_uid_registry ORDER BY uid;
                """;
            ushort characterId=Account.Selected!.Id;
            cmd.Parameters.AddWithValue("@id",characterId);
            var facts=new List<object[][]>();
            await using(var reader=await cmd.ExecuteReaderAsync())
            {
                do
                {
                    var rows=new List<object[]>();
                    while(await reader.ReadAsync())
                    {
                        var row=new object[reader.FieldCount];
                        reader.GetValues(row);rows.Add(row);
                    }
                    facts.Add(rows.ToArray());
                }while(await reader.NextResultAsync());
            }
            await transaction.CommitAsync();
            Check.Equal(3,facts.Count);Check.Equal(1,facts[0].Length);
            Check.Bytes(Encoding.ASCII.GetBytes(Account.OwnerGuid.ToString("N")),(byte[])facts[0][0][0]);
            Check.Equal(Account.Epoch,(long)facts[0][0][1]);
            Check.Equal((long)characterId,(long)facts[0][0][2]);
            Check.True(facts[1].All(row=>Convert.ToBoolean(row[9])));
            return JsonSerializer.Serialize(facts);
        }
        public async Task<LocalDungeonCombatOutcome> Kill()
        {
            var effect=await Combat.ExecuteAsync(Report,Context(),default);Check.True(effect.Prepared is not null);
            using(effect.Prepared!){Check.True(effect.Prepared!.Commit() is null);var result=(LocalDungeonCombatOutcome)effect.Prepared.Success.Outcome!;
                Account=result.Account;Assets=result.Assets!;Run=result.Run;return result;}
        }
        public static async Task<Fixture> Create(byte kind=1,byte rate=100,int cap=2,bool repeated=false)
        {
            var database=await MySqlTestDatabase.CreateAsync();
            MySqlWriteLease? lease=null;
            try
            {
                lease=await MySqlLocalEntryTests.Activate(database);
                var f=new Fixture(database,lease){Repeated=repeated};
                await f.Store.InitializeLocalEntryAsync(default);
                f.Account=await MySqlLocalEntryTests.Roster(f.Store,Guid.NewGuid());
                var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
                f.Account=MySqlLocalEntryTests.Commit(await f.Store.PrepareCreateAsync(f.Account,"QUESTDROP",template,1,default));
                f.Account=MySqlLocalEntryTests.Commit(await f.Store.PrepareSaveAsync(f.Account,
                    f.Account with {Phase=LocalEntryPhase.Selected,Selected=f.Account.Characters.Single()},false,default));
                f.Account=MySqlLocalEntryTests.Commit(await f.Store.PrepareSaveAsync(f.Account,
                    f.Account with {Phase=LocalEntryPhase.TownReady},false,default));
                f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);f.Quest=LocalQuestCatalog.Parse(repeated?(ushort)3735:kind==3?(ushort)3545:(ushort)3229,Text(kind,rate,cap:cap));
                var hunt=LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc.Replace("meet npc","hunt enemy").Replace("100\n[/int data]","14 -1 900 3 1\n[/int data]"));
                f.Quests=new(repeated?[f.Quest,hunt]:[f.Quest]){Award=0};var accepted=LocalQuestsRules.Accept(f.Account.Selected!,f.Assets,f.Quest,f.Quests);
                if(repeated)accepted=LocalQuestsRules.Accept(accepted,f.Assets,hunt,f.Quests);
                await f.Save(accepted,f.Assets);
                var room=new LocalDungeonRoom(0,0,100,[new(kind==3?901U:Code,1,3){AiScriptIndex=kind==2?(byte)0:null}])
                    {PassiveObjectCodes=repeated?[Code,901,Code]:kind==3?[Code]:[]};
                var definition=new LocalDungeonDefinition(14,1,1,0,0,room){Rooms=[room],ResourceHash=new('A',64)};
                f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,20,[14U],definition)
                    {RunId=Guid.NewGuid(),Room=room,RewardLevel=1,StartedAtTimestamp=Stopwatch.GetTimestamp(),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
                ushort actor=kind==3?(ushort)Code:(ushort)402,owner=kind==3?ushort.MaxValue:f.Account.Selected.Id;
                byte[] body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);
                f.Report=new(actor,owner,body.ToImmutableArray());f.Combat=new(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true,questItems:id=>id==Item?Template():null);
                return f;
            }
            catch
            {
                try { if(lease is not null)await lease.DisposeAsync(); }
                finally { await database.DisposeAsync(); }
                throw;
            }
        }
        public async ValueTask DisposeAsync()
        {
            try { await lease.DisposeAsync(); }
            finally { await database.DisposeAsync(); }
        }
    }
    // Raw119/Detail may intentionally be default in a grant plan. Compare the
    // frozen draw and grant policy fields; assigned asset identities are verified after COMMIT.
    private static string PlanProof(LocalQuestDropPlan plan)=>JsonSerializer.Serialize(new
        {plan.Receipt,Grants=plan.Grants.Select(g=>new {g.Template,g.Count,g.Attributes})});
    private static async Task Planning()
    {
        await using var f=await Fixture.Create(rate:50);var plan=LocalQuestDrops.Plan(f.Account,f.Assets,f.Run,f.Key,Code,1,f.Quests,_=>Template());
        Check.Equal(PlanProof(plan),PlanProof(LocalQuestDrops.Plan(f.Account,f.Assets,f.Run,f.Key,Code,1,f.Quests,_=>Template())));
        foreach(var source in new (uint Code,byte Kind)[]{(Code,2),(Code,3),(Code+1,1)})
            Check.True(LocalQuestDrops.Plan(f.Account,f.Assets,f.Run,f.Key,source.Code,source.Kind,f.Quests,_=>Template()).Receipt is null);
        Check.True(LocalQuestDrops.Plan(f.Account,f.Assets,f.Run with {Definition=f.Run.Definition! with {Id=15}},f.Key,Code,1,f.Quests,_=>Template()).Receipt is null);
        foreach(var definition in new[]{f.Run.Definition! with {DisableDrops=true},f.Run.Definition! with {UsesOrdinaryRewards=false}})
        {
            var restricted=f.Run with {Definition=definition};
            var blocked=LocalQuestDrops.Plan(f.Account,f.Assets,restricted,f.Key,Code,1,f.Quests,_=>Template());
            Check.True(blocked.Grants.IsEmpty&&blocked.Receipt is null);
            var original=f.Run;f.Run=restricted;
            try
            {
                var combat=await f.Combat.ExecuteAsync(f.Report,f.Context(),default);
                using(combat.Prepared)
                {
                    Check.True(combat.Prepared is not null,((LocalDungeonCombatOutcome?)combat.Outcome)?.Reason??"Restricted drops must still accept a valid death.");
                    var outcome=(LocalDungeonCombatOutcome)combat.Prepared!.Success.Outcome!;
                    Check.True(!outcome.QuestItemsChanged&&outcome.Assets!.Items.IsEmpty);
                }
            }
            finally{f.Run=original;}
        }
        var validRun=f.Run;f.Run=f.Run with {Definition=f.Run.Definition! with {Difficulty=5}};
        try
        {
            var invalid=await f.Combat.ExecuteAsync(f.Report,f.Context(),default);
            using(invalid.Prepared)Check.True(invalid.Prepared is null);
            Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)invalid.Outcome!).Result);
        }
        finally{f.Run=validRun;}
        var changed=new LocalGameplayRulesTests.QuestCatalog(f.Quest with {Hash=new('D',64)});
        Check.True(LocalQuestDrops.Plan(f.Account,f.Assets,f.Run,f.Key,Code,1,changed,_=>Template()).Receipt is null);
        Check.True(LocalQuestDrops.Plan(f.Account,f.Assets,f.Run,f.Key,Code,1,f.Quests,_=>Template(),repeatedPassive:true).Receipt is null);
        await using var noQuest=await Fixture.Create(3,repeated:true);
        await noQuest.Save(noQuest.Account.Selected! with {Gameplay=noQuest.Account.Selected.Gameplay with {Quests=noQuest.Account.Selected.Gameplay.Quests with {Active=noQuest.Account.Selected.Gameplay.Quests.Active.Remove(noQuest.Quest.Id)}}},noQuest.Assets);
        var denied=await noQuest.Combat.ExecuteAsync(noQuest.Report,noQuest.Context(),default);
        Check.True(denied.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)denied.Outcome!).Result);
        Check.True(noQuest.Assets.Receipts.IsEmpty&&noQuest.Run.DeadPassiveObjects.IsEmpty);
        await using var sure=await Fixture.Create();Check.Throws<InvalidDataException>(()=>LocalQuestDrops.Plan(sure.Account,sure.Assets,sure.Run,sure.Key,Code,1,sure.Quests,null));
        Check.Throws<InvalidDataException>(()=>LocalQuestDrops.Plan(sure.Account,sure.Assets,sure.Run,sure.Key,Code,1,sure.Quests,_=>Template(Item+1)));
        await using var cap=await Fixture.Create(cap:1);var limited=LocalQuestDrops.Plan(cap.Account,cap.Assets,cap.Run,cap.Key,Code,1,cap.Quests,_=>Template());
        Check.Equal(1U,limited.Grants.Single().Count);Check.Equal(2U,limited.Receipt!.Rolls.Single().Rolled);
        await cap.Save(cap.Account.Selected!,LocalAssetsRules.PlanChange(cap.Account,cap.Assets,[],limited.Grants,new()));
        var cold=await cap.ColdStoreAsync();
        var saved=await cold.ReadAssetsAsync(cap.Account,default);
        Check.True(LocalItemRules.SameAssets(cap.Assets,saved));
        Check.True(LocalQuestDrops.Plan(cap.Account,saved,cap.Run,cap.Key,Code,1,cap.Quests,_=>Template()).Grants.IsEmpty);
    }
    private static async Task StormPots()
    {
        await using var f=await Fixture.Create(3,repeated:true);
        var room=f.Run.Room! with {X=1,Y=1,MapId=100000123,PassiveObjectCodes=[779,779,779]};
        f.Run=f.Run with {Room=room,Definition=f.Run.Definition! with {Id=100000083,Start=room,Rooms=[room]},
            InitializedRooms=ImmutableHashSet.Create(((byte)1,(byte)1))};
        var body=f.Report.CompleteBody.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(body,779);
        string before=await f.ReadFactsAsync();
        await using var owner=new GameSession(8,new FoundationExecutor());
        var route=new RouteContext(owner,(_,_)=>throw new InvalidOperationException("Scenery report sent a death or reward packet"),(_,_)=>ValueTask.CompletedTask);
        foreach(byte tail in new byte[]{1,2,3,3})
        {
            body[^1]=tail;var report=f.Report with {ActorKey=779,CompleteBody=body.ToImmutableArray()};
            var effect=await f.Combat.ExecuteAsync(report,f.Context(),default);
            var outcome=(LocalDungeonCombatOutcome)effect.Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Observed,outcome.Result);Check.True(effect.Prepared is null && outcome.StateChanges.IsEmpty);
            Check.Equal((uint?)779,outcome.PassiveObjectCode);
            await LocalDungeonCombatModule.ProjectDeathAsync(outcome,f.Quests,route,495,default);
            Check.True(outcome.Run==f.Run && outcome.Drops.IsEmpty && !outcome.QuestChanged && outcome.ExperienceAward==0);
        }
        Check.Equal(before,await f.ReadFactsAsync());
        body[6]=1;
        var malformed=await f.Combat.ExecuteAsync(f.Report with {ActorKey=779,CompleteBody=body.ToImmutableArray()},f.Context(),default);
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)malformed.Outcome!).Result);
    }
    private static async Task Transaction(byte kind,bool repeated=false)
    {
        await using var f=await Fixture.Create(kind,repeated:repeated);long before=f.Assets.Revision;
        string original=await f.ReadFactsAsync();
        if(kind==3)
        {
            var duplicateRoom=f.Run.Room! with {PassiveObjectCodes=[Code,Code]};
            Check.True(!LocalDungeonCombatRules.UniquePassive(f.Run with {Room=duplicateRoom,Definition=f.Run.Definition! with {Start=duplicateRoom,Rooms=[duplicateRoom]}},duplicateRoom,Code));
            ushort owner=f.Account.Selected!.Id;
            byte[] body=f.Report.CompleteBody.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);
            var forged=f.Report with {ReportedOwnerKey=owner,CompleteBody=body.ToImmutableArray()};
            var rejected=await f.Combat.ExecuteAsync(forged,f.Context(),default);
            using(rejected.Prepared)Check.True(rejected.Prepared is null);
            Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)rejected.Outcome!).Result);
            Check.Equal(original,await f.ReadFactsAsync());
        }
        // A changed receipt must reach this trigger after the grant UID is reserved.
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_quest_drop BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW
            BEGIN
                IF OCTET_LENGTH(NEW.receipts_json)>2 AND (SELECT COUNT(*) FROM local_asset_uid_registry)=1 THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='quest drop rollback';
                END IF;
            END
            """);
        try
        {
            var failed=await f.Combat.ExecuteAsync(f.Report,f.Context(),default);
            using(failed.Prepared)Check.True(failed.Prepared is null);
            var failure=(LocalDungeonCombatOutcome)failed.Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Rejected,failure.Result);
            Check.Equal(repeated?"Repeated passive quest drop preparation rolled back":kind==3?"Passive preparation rolled back":"Preparation rolled back",failure.Reason);
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_quest_drop");}
        var after=await f.Store.ReadAssetsAsync(f.Account,default);Check.Equal(before,after.Revision);Check.True(after.Items.IsEmpty&&after.Receipts.IsEmpty);
        Check.Equal(0UL,(await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Selected!.Gameplay.Progression.Experience);
        Check.True(f.Run.DeadActors.IsEmpty&&f.Run.DeadPassiveObjects.IsEmpty);
        Check.Equal(original,await f.ReadFactsAsync());
        // Disposing a valid preparation must not publish either item or death fact.
        var preview=await f.Combat.ExecuteAsync(f.Report,f.Context(),default);Check.True(preview.Prepared is not null);preview.Prepared!.Dispose();
        Check.Equal(before,(await f.Store.ReadAssetsAsync(f.Account,default)).Revision);
        Check.Equal(original,await f.ReadFactsAsync());
        var outcome=await f.Kill();Check.True(outcome.QuestItemsChanged&&outcome.QuestChanged);Check.Equal(kind!=3,f.Run.DungeonCleared);
        var item=f.Assets.Items.Single();Check.Equal(2U,item.Count);Check.True(item.InstanceId!=Guid.Empty&&item.Slot==177);
        Check.Equal(0U,LocalQuestsRules.Remaining(f.Account.Selected!,f.Assets,f.Quest,f.Quests));
        Check.Equal(1,f.Assets.Receipts.Count);var receipt=f.Assets.Receipts[f.Key];Check.Equal(item.InstanceId,receipt.Grants.Single().InstanceId);
        string committed=await f.ReadFactsAsync();
        if(repeated)
        {
            Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[100].Remaining[0]);
            var source=JsonSerializer.Deserialize<LocalDungeonPassiveQuestDropInput>(receipt.Input)!;Check.True(source.Ordinals.SequenceEqual(new[]{0,2}));
            Check.Equal(LocalDungeonCombatRules.PassiveQuestDropVersion,source.Event.Version);
            Check.Equal(LocalDungeonCombatStatus.Replay,LocalDungeonCombatRules.ReadCommittedPassiveQuestDrop(f.Account,f.Assets,f.Run,f.Run.Room!,Code).Result);
            var changedRoom=f.Run.Room! with {PassiveObjectCodes=[Code,Code]};
            var changedRun=f.Run with {Room=changedRoom,Definition=f.Run.Definition! with {Start=changedRoom,Rooms=[changedRoom]}};
            Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedPassiveQuestDrop(f.Account,f.Assets,changedRun,changedRoom,Code));
        }
        else if(kind==3)Check.Equal(LocalDungeonCombatStatus.Replay,LocalDungeonCombatRules.ReadCommittedPassiveDeath(f.Account,f.Assets,f.Run,f.Run.Room!,Code)!.Result);
        var replay=await f.Combat.ExecuteAsync(f.Report,f.Context(),default);Check.True(replay.Prepared is null);
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)replay.Outcome!).Result);Check.True(((LocalDungeonCombatOutcome)replay.Outcome!).QuestItemsChanged);
        Check.Equal(f.Assets.Revision,(await f.Store.ReadAssetsAsync(f.Account,default)).Revision);
        byte[] changed=f.Report.CompleteBody.ToArray();changed[^1]=1;
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)(await f.Combat.ExecuteAsync(f.Report with {CompleteBody=changed.ToImmutableArray()},f.Context(),default)).Outcome!).Result);
        Check.Equal(committed,await f.ReadFactsAsync());
        LocalQuestDropReceipt drops=kind==3?JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptResult>(receipt.Result)!.QuestDrop!
            :LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,f.Run.Room!,402).QuestDrop!;
        LocalQuestDrops.ValidateReceipt(drops,receipt,f.Run,f.Key,Code,kind);
        foreach(var definition in new[]{f.Run.Definition! with {DisableDrops=true},f.Run.Definition! with {UsesOrdinaryRewards=false}})
            Check.Throws<InvalidDataException>(()=>LocalQuestDrops.ValidateReceipt(drops,receipt,f.Run with {Definition=definition},f.Key,Code,kind));
        Check.Throws<InvalidDataException>(()=>LocalQuestDrops.ValidateReceipt(drops with {Rolls=drops.Rolls.SetItem(0,drops.Rolls[0] with {Granted=1})},receipt,f.Run,f.Key,Code,kind));
        var reopen=await f.ColdStoreAsync();var saved=await reopen.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);var savedItems=await reopen.ReadAssetsAsync(saved,default);
        Check.Equal(item.InstanceId,savedItems.Items.Single().InstanceId);Check.Equal(receipt.Result,savedItems.Receipts[f.Key].Result);
        Check.True(LocalItemRules.SameAssets(f.Assets,savedItems));
        f.Account=saved;f.Assets=savedItems;
        var quests=new LocalQuestsExecutor(reopen,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),id=>id==Item?Template():null,new FoundationExecutor());
        var complete=await quests.ExecuteAsync(new LocalQuestCompleteCommand(f.Quest.Id),f.Context(false),default);Check.True(complete.Prepared is not null);
        using(complete.Prepared!){Check.True(complete.Prepared!.Commit() is null);var result=(LocalGameplayOutcome)complete.Prepared.Success.Outcome!;
            Check.Equal(LocalGameplayStatus.Completed,result.Result);f.Account=result.Account;f.Assets=result.Assets!;}
        Check.True(f.Assets.Items.IsEmpty);Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[f.Quest.Id]);
        var repeat=await quests.ExecuteAsync(new LocalQuestCompleteCommand(f.Quest.Id),f.Context(false),default);Check.True(repeat.Prepared is null);Check.True(((LocalGameplayOutcome)repeat.Outcome!).Assets!.Items.IsEmpty);
        // The permanent death receipt remains valid after its required items are consumed.
        LocalQuestDrops.ValidateReceipt(drops,f.Assets.Receipts[f.Key],f.Run,f.Key,Code,kind);
    }
    private static async Task Projection()
    {
        await using var f=await Fixture.Create();var accepted=await f.Kill();long revision=f.Assets.Revision;
        string committed=await f.ReadFactsAsync();
        await using var owner=new GameSession(8,new FoundationExecutor());var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(frame,_)=>{frames.Add(PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        await LocalDungeonCombatModule.ProjectDeathAsync(accepted,f.Quests,context,91,default);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{38,37,561,21,356,13}));
        byte[] bag=frames[^1].Body;Check.Equal(464,bag.Length);Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3)));
        Check.Equal((ushort)177,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(311)));
        Check.Equal(Item,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(313)));Check.Equal(2U,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(317)));
        var replay=(LocalDungeonCombatOutcome)(await f.Combat.ExecuteAsync(f.Report,f.Context(),default)).Outcome!;frames.Clear();
        await LocalDungeonCombatModule.ProjectDeathAsync(replay,f.Quests,context,92,default);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{38,13,561,21,356}));Check.Bytes(bag,frames[1].Body);
        Check.Equal(revision,(await f.Store.ReadAssetsAsync(f.Account,default)).Revision);
        var fault=new IOException("quest-drop projection failed after commit");
        var failing=new RouteContext(owner,(_,_)=>ValueTask.FromException(fault),(_,_)=>ValueTask.CompletedTask);
        await Check.ThrowsAsync<IOException>(async()=>await LocalDungeonCombatModule.ProjectDeathAsync(accepted,f.Quests,failing,93,default));
        var cold=await f.ColdStoreAsync();
        var persisted=await cold.ReadAssetsAsync(f.Account,default);Check.Equal(revision,persisted.Revision);Check.Equal(2U,persisted.Items.Single().Count);
        Check.Equal(committed,await f.ReadFactsAsync());
    }
    private static async Task FullBag(bool repeated=false)
    {
        await using var f=await Fixture.Create(repeated?(byte)3:(byte)1,repeated:repeated);byte kind=repeated?(byte)3:(byte)1;var filler=Template(Item+1,1);
        uint capacity=checked((uint)(LocalItemRules.BagLastSlot(filler,f.Assets)-filler.FirstBagSlot+1));
        await f.Save(f.Account.Selected!,LocalAssetsRules.PlanChange(f.Account,f.Assets,[],[new(filler,capacity,new(0,0))],new()));
        Check.Equal((int)capacity,f.Assets.Items.Length);long revision=f.Assets.Revision;
        string durable=await f.ReadFactsAsync();
        string original=PlanProof(LocalQuestDrops.Plan(f.Account,f.Assets,f.Run,f.Key,Code,kind,f.Quests,_=>Template(),repeatedPassive:repeated));
        var failure=await f.Combat.ExecuteAsync(f.Report,f.Context(),default);Check.True(failure.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)failure.Outcome!).Result);
        Check.Equal(revision,(await f.Store.ReadAssetsAsync(f.Account,default)).Revision);Check.True(f.Run.DeadActors.IsEmpty&&f.Run.DeadPassiveObjects.IsEmpty&&f.Assets.Receipts.IsEmpty);
        Check.Equal(durable,await f.ReadFactsAsync());
        await f.Save(f.Account.Selected!,LocalAssetsRules.PlanChange(f.Account,f.Assets,[new(f.Assets.Items[0].InstanceId,1)],[],new()));
        Check.Equal(original,PlanProof(LocalQuestDrops.Plan(f.Account,f.Assets,f.Run,f.Key,Code,kind,f.Quests,_=>Template(),repeatedPassive:repeated)));
        await f.Kill();Check.Equal(2U,f.Assets.Items.Single(i=>i.Template.TemplateId==Item).Count);Check.Equal((int)capacity,f.Assets.Items.Length);
    }
}
