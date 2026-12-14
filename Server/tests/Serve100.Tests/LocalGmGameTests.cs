using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

// GM authorization and audit use independent synthetic resources and isolated stores.
internal static class LocalGmGameTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM strict text grammar and frozen local-account policy",AuthorizationGrammar);
        yield return("GM Memory Land kill plans skip reserved slots without renumbering live actors",MemoryLandKillPlan);
        foreach(var test in LocalGmApcTests.Cases())yield return test;
        foreach(var test in LocalGmAcquisitionTests.Cases())yield return test;
        foreach(var test in GmWebTests.Cases())yield return test;
        foreach(var test in LocalGmWeiyangMailTests.Cases())yield return test;
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        foreach(var test in LocalGmWeiyangMailTests.MySqlCases())yield return test;
        yield return("GM default-disabled account policy scene and durable owner fences on MySQL",Authorization);
        yield return("GM item grant uses shared capacity carrying UID audit exact replay and MySQL rollback",Items);
        yield return("GM forced quest activation and clear flag preserve rewards materials growth and unrelated tasks on MySQL",Quests);
        yield return("GM room kill preserves normal death EXP drop task receipts and rejects stale actor plans on MySQL",Kill);
        yield return("GM unknown COMMIT retires session and cold read recovers one committed MySQL grant",UnknownCommit);
    }
    private static readonly string Hash=new('A',64);
    private static LocalItemTemplate Stack=>new(110,LocalItemKind.Stackable,65,120,ushort.MaxValue,5,0,1,1,Hash);
    private static LocalItemTemplate Weapon=>new(120,LocalItemKind.Weapon,9,64,12,1,45,1,1,Hash);
    private static LocalGmCommand Intent(string text)=>new(text,Guid.NewGuid().ToString("N"));
    private sealed class Carry : ILocalAssetCarryPolicy
    {public long GoldCarryLimit(byte level)=>10000;public long ItemWeight(uint template)=>10;}
    private sealed class Experience : ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>25;}
    internal sealed class Drops : ILocalDungeonDropCatalog
    {public int Rolls;public string Hash=>new('D',64);public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster){Rolls++;return [new(7)];}}
    internal sealed class Fixture : IAsyncDisposable
    {
        private ILocalEntryStore _entryStore=null!;
        public required string Path;
        public ILocalEntryStore EntryStore {get=>_entryStore;init=>_entryStore=value;}
        public ILocalAssetsStore AssetsStore => (ILocalAssetsStore)_entryStore;
        public SqliteStateStore Store {get=>(SqliteStateStore)_entryStore;init=>_entryStore=value;}
        public required LocalAccountSnapshot Account;
        public required LocalAssetsSnapshot Assets;public LocalDungeonState? Run;
        internal MySqlTestDatabase? Database {get;init;}
        internal MySqlWriteLease? Lease {get;init;}
        public CommandContext Context=>new(Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),Account).Add(typeof(LocalAssetsSnapshot),Assets)
            .Add(typeof(LocalDungeonState),Run??LocalDungeonState.Empty)));
        public LocalGmExecutor Executor(ILocalQuestCatalog? quests=null,LocalGmPolicy? policy=null,ILocalAssetsStore? store=null,Drops? drops=null,
            Func<uint,LocalGiftSpecialProduct?>? specialItems=null,Func<uint,LocalGmApcDefinition?>? apcs=null)
        {
            quests??=new LocalGameplayRulesTests.QuestCatalog();store??=AssetsStore;
            var combat=new LocalDungeonCombatExecutor(store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),false,drops);
            return new(store,quests,id=>id==110?Stack:id==120?Weapon:null,policy??new LocalGmPolicy(["local"]),combat,specialItems,apcs,apcs is not null);
        }
        public CommandEffect Apply(CommandEffect effect)
        {
            using var prepared=effect.Prepared;var actual=prepared is null?effect:prepared.Commit()??prepared.Success;
            foreach(var state in actual.Outcome!.StateChanges)
                switch(state){case LocalAccountSnapshot account:Account=account;break;case LocalAssetsSnapshot assets:Assets=assets;break;case LocalDungeonState run:Run=run;break;}
            return actual;
        }
        public async Task<LocalGmOutcome> Gm(LocalGmCommand command,ILocalQuestCatalog? quests=null)
            =>(LocalGmOutcome)Apply(await Executor(quests).ExecuteAsync(command,Context,default)).Outcome!;
        public async Task Save(LocalCharacter character,LocalAssetsSnapshot assets)
        {using var write=await AssetsStore.PrepareGameplayChangeAsync(Account,Assets,character,assets,default);write.Commit();Account=write.ProposedAccount;Assets=write.ProposedAssets;}
        public async Task ColdUnchanged(LocalAssetsSnapshot assets)
        {var cold=await ReadColdAssets(Account);Check.Equal(assets.Revision,cold.Revision);Check.True(LocalItemRules.SameAssets(assets,cold));}
        public async Task<LocalAssetsSnapshot> ReadColdAssets(LocalAccountSnapshot account,CancellationToken token=default)
        {
            if(Lease is null)return await new SqliteStateStore(Path).ReadAssetsAsync(account,token);
            await Database!.Factory.ClearPoolAsync();
            return await new MySqlStateStore(Lease).ReadAssetsAsync(account,token);
        }
        public Task<MySqlConnection> OpenMySqlAsync(CancellationToken token=default) =>
            (Database ?? throw new InvalidOperationException("Expected a disposable MySQL fixture.")).Factory.OpenAsync(token,dedicated:true);
        public async ValueTask DisposeAsync()
        {
            try { if(Lease is not null)await Lease.DisposeAsync(); }
            finally { if(Database is not null)await Database.DisposeAsync(); }
        }
    }
    internal static async Task<Fixture> New(string name,Guid? owner=null,ILocalAssetCarryPolicy? carry=null,long weight=1000)
    {
        string path=System.IO.Path.Combine(Program.Work,"gm-"+name+"-"+Guid.NewGuid().ToString("N")+".sqlite");
        return await CreateCore(new SqliteStateStore(path,carry),path,owner,weight);
    }
    internal static async Task<Fixture> NewMySql(Guid? owner=null,ILocalAssetCarryPolicy? carry=null,long weight=1000,string accountName="local")
    {
        var database=await MySqlTestDatabase.CreateAsync();MySqlWriteLease? lease=null;
        try
        {
            lease=await MySqlLocalEntryTests.Activate(database);
            var store=new MySqlStateStore(lease);
            if(carry is not null)store.BindAssetCarryPolicy(carry);
            return await CreateCore(store,"",owner,weight,database,lease,accountName);
        }
        catch
        {
            try { if(lease is not null)await lease.DisposeAsync(); }
            finally { await database.DisposeAsync(); }
            throw;
        }
    }
    private static async Task<Fixture> CreateCore(ILocalEntryStore store,string path,Guid? owner,long weight,
        MySqlTestDatabase? database=null,MySqlWriteLease? lease=null,string accountName="local")
    {
        var assetsStore=(ILocalAssetsStore)store;
        await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(owner??Guid.NewGuid(),accountName,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        template=template with {Stats=new(template.Stats.Values.SetItem("inventory_limit",weight)),
            Gameplay=new([new(12,1,0)],new(0,13,0,0,144,156,20261014,100,80),LocalQuestState.Empty,true)};
        using(var write=await store.PrepareCreateAsync(account,"GmTest",template,1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,default)){write.Commit();account=write.Proposed;}
        return new(){Path=path,EntryStore=store,Account=account,
            Assets=await assetsStore.ReadAssetsAsync(account,default),Database=database,Lease=lease};
    }
    internal static async Task ExecuteMySql(Fixture f,string text)
    {
        await using var db=await f.OpenMySqlAsync();using var command=db.CreateCommand();
        command.CommandText=text;await command.ExecuteNonQueryAsync();
    }
    private static Task FailReceiptUpdate(Fixture f)=>ExecuteMySql(f,"""
        CREATE TRIGGER gm_receipt_fail BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW
        BEGIN
            IF NEW.receipts_json <> _binary '{}' THEN
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic GM receipt rollback';
            END IF;
        END
        """);
    internal static async Task<LocalAccountSnapshot> ColdAccount(Fixture f)
    {
        await f.Database!.Factory.ClearPoolAsync();
        return await new MySqlStateStore(f.Lease!).ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
    }
    private static Task AuthorizationGrammar()
    {
        foreach(string text in new[]{"//item 110","//item 110 7","//quest 1","//questclear2 29999","//kill"})
            Check.True(LocalGmParser.TryParse(text,out _,out _));
        foreach(string text in new[]{"//item","//item -1","//item +110","//item 0","//item 4294967295","//item 110 0","//item 110 1 extra",
            "//quest 30000","//quest 1 2","//questclear2 65535","//kill 1","//ITEM 110","//item 110\n//kill","//item 110\t1","/item 110"})
            Check.True(!LocalGmParser.TryParse(text,out _,out _),text);
        string[] names=["local"];var frozen=new LocalGmPolicy(names);names[0]="other";Check.True(frozen.CanUse("local"));Check.True(!frozen.CanUse("LOCAL"));
        return Task.CompletedTask;
    }
    private static async Task Authorization()
    {
        await using var f=await NewMySql();var before=f.Assets;var command=Intent("//item 110");
        var disabled=await f.Executor(policy:new LocalGmPolicy([])).ExecuteAsync(command,f.Context,default);
        Check.Equal(LocalGmStatus.Forbidden,((LocalGmOutcome)disabled.Outcome!).Result);Check.True(disabled.Prepared is null);
        Check.Equal(LocalGmStatus.Rejected,(await f.Gm(new("//item 110","sequence:1"))).Result);
        Check.Equal(LocalGmStatus.Rejected,(await f.Gm(Intent("//item 999"))).Result);
        var original=f.Account;f.Account=original with {Phase=LocalEntryPhase.TownLoading};Check.Equal(LocalGmStatus.Rejected,(await f.Gm(command)).Result);f.Account=original;
        var context=f.Context with {SessionId=Guid.NewGuid()};
        Check.Equal(LocalGmStatus.LeaseLost,((LocalGmOutcome)(await f.Executor().ExecuteAsync(command,context,default)).Outcome!).Result);
        await f.ColdUnchanged(before);
        var stale=f.Context;await f.Save(f.Account.Selected!,f.Assets with {Gold=1});
        Check.Equal(LocalGmStatus.LeaseLost,((LocalGmOutcome)(await f.Executor().ExecuteAsync(command,stale,default)).Outcome!).Result);
        using(var takeover=await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),default))takeover.Commit();
        Check.Equal(LocalGmStatus.LeaseLost,(await f.Gm(command)).Result);
    }
    private static async Task Items()
    {
        await using var f=await NewMySql();var command=Intent("//item 110 7");var grant=await f.Gm(command);
        Check.Equal(LocalGmStatus.Granted,grant.Result);Check.Equal(2,grant.Grants.Length);Check.True(grant.Grants.All(g=>g.InstanceId!=Guid.Empty));
        Check.True(f.Assets.Items.Select(i=>i.Count).SequenceEqual(new uint[]{5,2}));var uid=f.Assets.Items[1].InstanceId;
        var receipt=f.Assets.Receipts.Values.Single();var audit=JsonSerializer.Deserialize<LocalGmAuditInput>(receipt.Input)!;
        Check.Equal("GameMaster",audit.Source);Check.Equal("AuthorizedLocalGm/v1",audit.Version);Check.Equal(command.Text,audit.Text);
        Check.Equal(7u,audit.Grant!.Count);Check.True(receipt.Grants.SequenceEqual(grant.Grants));
        var before=f.Assets;Check.Equal(LocalGmStatus.Replay,(await f.Gm(command)).Result);await f.ColdUnchanged(before);
        Check.Equal(LocalGmStatus.Rejected,(await f.Gm(command with {Text="//item 110 8"})).Result);await f.ColdUnchanged(before);
        Check.Equal(LocalGmStatus.Granted,(await f.Gm(Intent("//item 110"))).Result);Check.Equal(uid,f.Assets.Items[1].InstanceId);Check.Equal(3u,f.Assets.Items[1].Count);
        var weapon=await f.Gm(Intent("//item 120"));Check.Equal(LocalGmStatus.Granted,weapon.Result);
        var asset=f.Assets.Weapons.Single();Check.True(asset.Weapon.InstanceId!=Guid.Empty);Check.Equal((ushort)45,asset.Weapon.Durability);Check.Equal(119,asset.Raw119.Length);
        await FailReceiptUpdate(f);
        before=f.Assets;var failed=await f.Gm(Intent("//item 110"));Check.Equal(LocalGmStatus.PersistenceFailure,failed.Result);
        Check.Equal("AssetsPrepare",failed.Reason);Check.True(!failed.Apply);await f.ColdUnchanged(before);
        await ExecuteMySql(f,"DROP TRIGGER gm_receipt_fail");
        var plan=await f.Executor().ExecuteAsync(Intent("//item 110"),f.Context,default);Check.True(plan.Prepared is not null);plan.Prepared!.Dispose();await f.ColdUnchanged(before);
        Check.Equal(LocalGmStatus.Rejected,(await f.Gm(Intent("//item 110 4294967295"))).Result);await f.ColdUnchanged(before);
        await using var full=await NewMySql();await full.Save(full.Account.Selected!,LocalAssetMutations.PlanGrant(full.Account,full.Assets,new LocalAssetGrant(Weapon,32,new(77,45))));
        before=full.Assets;Check.Equal(LocalGmStatus.Rejected,(await full.Gm(Intent("//item 120"))).Result);await full.ColdUnchanged(before);
        await using var heavy=await NewMySql(carry:new Carry(),weight:15);Check.Equal(LocalGmStatus.Rejected,(await heavy.Gm(Intent("//item 110 2"))).Result);await heavy.ColdUnchanged(heavy.Assets);
    }
    private static async Task Quests()
    {
        await using var f=await NewMySql();var q=LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc) with
            {MinimumLevel=50,Required=[[99]],AwakeningAward=new(0,0),Materials=[new(110,2)],Rewards=[new(110,3)]};
        var foreign=q with {Id=101,Job=1};var another=q with {Id=102,Required=[]};
        var catalog=new LocalGameplayRulesTests.QuestCatalog(q,foreign,another);var original=f.Account.Selected!;
        Check.Equal(LocalGmStatus.QuestAccepted,(await f.Gm(Intent("//quest 100"),catalog)).Result);
        Check.Equal(1u,f.Account.Selected!.Gameplay.Quests.Active[100].Remaining.Single());
        var before=f.Assets;Check.Equal(LocalGmStatus.Unchanged,(await f.Gm(Intent("//quest 100"),catalog)).Result);await f.ColdUnchanged(before);
        Check.Equal(LocalGmStatus.Rejected,(await f.Gm(Intent("//quest 101"),catalog)).Result);
        Check.Equal(LocalGmStatus.Rejected,(await f.Gm(Intent("//quest 999"),catalog)).Result);
        await f.Gm(Intent("//quest 102"),catalog);await f.Gm(Intent("//item 110 2"));var held=f.Assets.Items.Single();
        await ExecuteMySql(f,"""
            CREATE TRIGGER gm_quest_fail BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            BEGIN
                IF NEW.gameplay_json <> OLD.gameplay_json THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic GM quest rollback';
                END IF;
            END
            """);
        before=f.Assets;var failed=await f.Gm(Intent("//questclear2 100"),catalog);
        Check.Equal(LocalGmStatus.PersistenceFailure,failed.Result);Check.Equal("AssetsPrepare",failed.Reason);await f.ColdUnchanged(before);
        Check.True(f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(100));
        Check.True(LocalItemRules.SameProfile(f.Account.Selected.Gameplay,(await ColdAccount(f)).Selected!.Gameplay));
        await ExecuteMySql(f,"DROP TRIGGER gm_quest_fail");
        Check.Equal(LocalGmStatus.QuestCleared,(await f.Gm(Intent("//questclear2 100"),catalog)).Result);
        var character=f.Account.Selected!;Check.Equal((byte)1,character.Gameplay.Quests.Cleared[100]);Check.True(!character.Gameplay.Quests.Active.ContainsKey(100));
        Check.True(character.Gameplay.Quests.Active.ContainsKey(102));Check.Equal(original.Gameplay.Progression,character.Gameplay.Progression);
        Check.Equal(original.Level,character.Level);Check.True(character.Gameplay.Skills.SequenceEqual(original.Gameplay.Skills));Check.True(LocalItemRules.Same(held,f.Assets.Items.Single()));
        Check.True(!f.Assets.Receipts.ContainsKey("quest:100"));before=f.Assets;
        Check.Equal(LocalGmStatus.Unchanged,(await f.Gm(Intent("//questclear2 100"),catalog)).Result);await f.ColdUnchanged(before);
        Check.Equal(LocalGmStatus.Rejected,(await f.Gm(Intent("//quest 100"),catalog)).Result);
        var cold=await ColdAccount(f);Check.Equal((byte)1,cold.Selected!.Gameplay.Quests.Cleared[100]);
        var unsupported=q with {Id=103,Kind=LocalQuestKind.Unsupported,UnsupportedReason="unsupported synthetic objective"};
        Check.Equal(LocalGmStatus.Rejected,(await f.Gm(Intent("//quest 103"),new LocalGameplayRulesTests.QuestCatalog(unsupported))).Result);
        Check.Equal(LocalGmStatus.Rejected,(await f.Gm(Intent("//questclear2 103"),new LocalGameplayRulesTests.QuestCatalog(unsupported))).Result);
        var full=character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with {Active=Enumerable.Range(1000,LocalQuestsRules.MaximumActiveWithGrowthGuide).ToImmutableDictionary(i=>(ushort)i,_=>new LocalActiveQuest(Hash,[1],ImmutableHashSet<string>.Empty))}}};
        Check.Throws<InvalidDataException>(()=>LocalGmQuestRules.Accept(full,q with {Id=104}));
    }
    private static async Task MemoryLandKillPlan()
    {
        await using var f=await New("memory-land-kill-plan");
        var hidden=new LocalDungeonMonster(0,1,0,false){Dummy=true};
        var source=new LocalDungeonRoom(4,2,100000393,[hidden,new(107002217,135,0)]);
        var bossRoom=new LocalDungeonRoom(5,0,100000383,[hidden,hidden,new(107002223,135,3)]);
        var definition=new LocalDungeonDefinition(100000177,98,0,5,0,source){Rooms=[source,bossRoom],ResourceHash=Hash};
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,184,[definition.Id],definition)
            {RunId=Guid.NewGuid(),Room=source,InitializedRooms=[(4,2),(5,0)]};
        var executor=f.Executor();
        async Task<LocalGmOutcome> Plan(LocalDungeonState current)
        {
            f.Run=current;
            return (LocalGmOutcome)(await executor.ExecuteAsync(new LocalGmKillPlanCommand(),f.Context,default)).Outcome!;
        }
        ushort sourceFirst=LocalDungeonNavigation.ActorBase(run);
        var sourcePlan=await Plan(run);
        Check.Equal(LocalGmStatus.KillPlanned,sourcePlan.Result);
        Check.Equal(checked((ushort)(sourceFirst+1)),sourcePlan.KillActors.Single());
        var hiddenDeath=await executor.ExecuteAsync(new LocalGmKillActorCommand(run.RunId,sourceFirst),f.Context,default);
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)hiddenDeath.Outcome!).Result);
        var bossRun=run with {Room=bossRoom};
        ushort boss=checked((ushort)(LocalDungeonNavigation.ActorBase(bossRun)+2));
        var bossPlan=await Plan(bossRun);
        Check.Equal(LocalGmStatus.KillPlanned,bossPlan.Result);
        Check.Equal(boss,bossPlan.KillActors.Single());
        var completed=await Plan(bossRun with {DungeonCleared=true,DeadActors=[boss]});
        Check.Equal(LocalGmStatus.KillPlanned,completed.Result);
        Check.True(completed.KillActors.IsEmpty);
    }

    private static async Task Kill()
    {
        await using var f=await NewMySql();var quest=LocalQuestCatalog.Parse(200,LocalGameplayRulesTests.MeetNpc.Replace("meet npc","clear map").Replace("100\n[/int data]","76126\n[/int data]"));
        var catalog=new LocalGameplayRulesTests.QuestCatalog(quest);await f.Gm(Intent("//quest 200"),catalog);
        Check.Equal(LocalGmStatus.Rejected,((LocalGmOutcome)(await f.Executor(catalog).ExecuteAsync(new LocalGmKillPlanCommand(),f.Context,default)).Outcome!).Result);
        var room=new LocalDungeonRoom(0,0,76126,[new(1,5,3),new(2,3,0,false)]);
        var definition=new LocalDungeonDefinition(3,1,0,0,0,room){Rooms=[room],ResourceHash=Hash};
        f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,2,[3u],definition)
            {RunId=Guid.NewGuid(),RewardLevel=1,Room=room,StartedAtTimestamp=Stopwatch.GetTimestamp(),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        var drops=new Drops();var executor=f.Executor(catalog,drops:drops);
        Check.Equal(LocalGmStatus.Rejected,(await f.Gm(Intent("//item 110"))).Result);
        Check.Equal(LocalGmStatus.Rejected,(await f.Gm(Intent("//quest 200"),catalog)).Result);
        var plan=(LocalGmOutcome)(await executor.ExecuteAsync(new LocalGmKillPlanCommand(),f.Context,default)).Outcome!;
        Check.Equal(LocalGmStatus.KillPlanned,plan.Result);Check.True(plan.KillActors.SequenceEqual(new ushort[]{403,402}));var before=f.Assets;
        Check.Equal(LocalGmStatus.Rejected,((LocalGmOutcome)(await executor.ExecuteAsync(new LocalGmKillActorCommand(Guid.NewGuid(),402),f.Context,default)).Outcome!).Result);await f.ColdUnchanged(before);
        Check.Equal(LocalGmStatus.Rejected,((LocalGmOutcome)(await executor.ExecuteAsync(new LocalGmKillActorCommand(plan.KillRunId,999),f.Context,default)).Outcome!).Result);await f.ColdUnchanged(before);
        await FailReceiptUpdate(f);
        var failure=await executor.ExecuteAsync(new LocalGmKillActorCommand(plan.KillRunId,403),f.Context,default);
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)failure.Outcome!).Result);Check.True(failure.Prepared is null);await f.ColdUnchanged(before);Check.True(f.Run.DeadActors.IsEmpty);
        await ExecuteMySql(f,"DROP TRIGGER gm_receipt_fail");
        foreach(ushort actor in plan.KillActors)
        {
            var effect=await executor.ExecuteAsync(new LocalGmKillActorCommand(plan.KillRunId,actor),f.Context,default);Check.True(effect.Prepared is not null);
            var accepted=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;Check.Equal(LocalDungeonCombatStatus.Accepted,accepted.Result);Check.Equal(25u,accepted.ExperienceAward);
            Check.Equal("AuthorizedLocalGmKill/v1",accepted.ProvenanceVersion);Check.Equal(1,accepted.Drops.Length);
        }
        Check.True(f.Run.DungeonCleared);Check.True(f.Run.DeadActors.SetEquals(new ushort[]{402,403}));Check.Equal(2,f.Run.GroundDrops.Count);
        Check.Equal(50u,f.Account.Selected!.Gameplay.Progression.Experience);Check.Equal(0u,f.Account.Selected.Gameplay.Quests.Active[200].Remaining.Single());
        Check.Equal(3,drops.Rolls); // One rolled plan was proved rolled back; only the two later deaths committed.
        foreach(ushort actor in plan.KillActors)
        {
            var receipt=f.Assets.Receipts[LocalDungeonCombatRules.DeathKey(f.Run,room,actor)];var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)!;
            Check.Equal("GameMaster",input.Source);Check.Equal((byte)0,input.Class);Check.Equal((ushort)0,input.Opcode);
            Check.Equal(25u,LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,room,actor).ExperienceAward);
        }
        var native=new LocalDungeonCombatExecutor(f.AssetsStore,catalog,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true,drops);
        byte[] nativeBody=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(nativeBody,402);
        BinaryPrimitives.WriteUInt16LittleEndian(nativeBody.AsSpan(4),f.Account.Selected!.Id);nativeBody[30]=1;nativeBody[^1]=0xA5;
        var nativeDeath=new LocalDungeonDeathCommand(402,f.Account.Selected.Id,nativeBody.ToImmutableArray());before=f.Assets;
        await ExecuteMySql(f,"""
            CREATE TRIGGER gm_native_no_write BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='native replay must not write'
            """);
        foreach(byte tail in new byte[]{0xA5,0x7E})
        {
            nativeBody[^1]=tail;var replay=await native.ExecuteAsync(nativeDeath with {CompleteBody=nativeBody.ToImmutableArray()},f.Context,default);
            var outcome=(LocalDungeonCombatOutcome)replay.Outcome!;Check.Equal(LocalDungeonCombatStatus.Replay,outcome.Result);
            Check.Equal("NativeClientAfterGm",outcome.Reason!);Check.Equal("AuthorizedLocalGmKill/v1",outcome.ProvenanceVersion);
            var diagnostic=JsonSerializer.SerializeToElement(outcome);
            Check.True(!diagnostic.TryGetProperty("DeathConflict",out var conflictEvidence)||conflictEvidence.ValueKind==JsonValueKind.Null);
            Check.Equal(0u,outcome.ExperienceAward);Check.True(outcome.Drops.IsEmpty&&outcome.StateChanges.IsEmpty&&replay.Prepared is null);
            Check.True(ReferenceEquals(f.Run,outcome.Run));await f.ColdUnchanged(before);Check.Equal(3,drops.Rolls);
        }
        foreach(var bad in new[]{nativeDeath with {ReportedOwnerKey=0},nativeDeath with {ReportedOwnerKey=checked((ushort)(f.Account.Selected.Id+1))},
            nativeDeath with {CompleteBody=nativeDeath.CompleteBody.RemoveAt(0)}})
            Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)(await native.ExecuteAsync(bad,f.Context,default)).Outcome!).Result);
        byte[] wrongPlayer=(byte[])nativeBody.Clone();ushort otherPlayer=checked((ushort)(f.Account.Selected.Id+1));
        BinaryPrimitives.WriteUInt16LittleEndian(wrongPlayer.AsSpan(4),otherPlayer);
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)(await native.ExecuteAsync(
            new LocalDungeonDeathCommand(402,otherPlayer,wrongPlayer.ToImmutableArray()),f.Context,default)).Outcome!).Result);
        var currentRun=f.Run;f.Run=currentRun with {RunId=Guid.NewGuid()};
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)(await native.ExecuteAsync(nativeDeath,f.Context,default)).Outcome!).Result);f.Run=currentRun;
        byte[] cleanupBody=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(cleanupBody,403);BinaryPrimitives.WriteUInt16LittleEndian(cleanupBody.AsSpan(4),ushort.MaxValue);
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)(await native.ExecuteAsync(new LocalDungeonDeathCommand(403,ushort.MaxValue,cleanupBody.ToImmutableArray()),f.Context,default)).Outcome!).Result);
        await ExecuteMySql(f,"DROP TRIGGER gm_native_no_write");
        string gmKey=LocalDungeonCombatRules.DeathKey(currentRun,room,402);var originalReceipt=before.Receipts[gmKey];
        var gmInput=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(originalReceipt.Input)!;
        // Independent fixture corruption verifies that a source label alone cannot authorize this replay.
        await SetReceipts(f,before.Receipts.SetItem(gmKey,originalReceipt with {Input=JsonSerializer.Serialize(gmInput with {Class=1})}));
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)(await native.ExecuteAsync(nativeDeath,f.Context,default)).Outcome!).Result);
        await SetReceipts(f,before.Receipts);await f.ColdUnchanged(before);Check.Equal(3,drops.Rolls);
        before=f.Assets;var duplicate=await executor.ExecuteAsync(new LocalGmKillActorCommand(plan.KillRunId,402),f.Context,default);
        Check.Equal(LocalGmStatus.Rejected,((LocalGmOutcome)duplicate.Outcome!).Result);await f.ColdUnchanged(before);Check.Equal(3,drops.Rolls);
        Check.True(((LocalGmOutcome)(await executor.ExecuteAsync(new LocalGmKillPlanCommand(),f.Context,default)).Outcome!).KillActors.IsEmpty);
        f.Run=f.Run with {Phase=LocalDungeonPhase.Loading};Check.Equal(LocalGmStatus.Rejected,((LocalGmOutcome)(await executor.ExecuteAsync(new LocalGmKillPlanCommand(),f.Context,default)).Outcome!).Result);
        // Ordinary client deaths still require the exact original full body.
        await using var ordinary=await NewMySql();var ordinaryRoom=new LocalDungeonRoom(0,0,100,[new(1,5,3)]);
        var ordinaryDefinition=new LocalDungeonDefinition(3,1,0,0,0,ordinaryRoom){Rooms=[ordinaryRoom],ResourceHash=Hash};
        ordinary.Run=new(ordinary.Account.OwnerGuid,ordinary.Account.Epoch,ordinary.Account.Selected!.Id,LocalDungeonPhase.Ready,2,[3u],ordinaryDefinition)
            {RunId=Guid.NewGuid(),RewardLevel=1,Room=ordinaryRoom,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        var strict=new LocalDungeonCombatExecutor(ordinary.AssetsStore,new LocalGameplayRulesTests.QuestCatalog(),new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true);
        BinaryPrimitives.WriteUInt16LittleEndian(nativeBody.AsSpan(4),ordinary.Account.Selected.Id);
        var firstNative=new LocalDungeonDeathCommand(402,ordinary.Account.Selected.Id,nativeBody.ToImmutableArray());
        Check.Equal(LocalDungeonCombatStatus.Accepted,((LocalDungeonCombatOutcome)ordinary.Apply(await strict.ExecuteAsync(firstNative,ordinary.Context,default)).Outcome!).Result);
        var normalBefore=ordinary.Assets;nativeBody[^1]^=1;
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)(await strict.ExecuteAsync(firstNative with {CompleteBody=nativeBody.ToImmutableArray()},ordinary.Context,default)).Outcome!).Result);
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)(await strict.ExecuteAsync(firstNative,ordinary.Context,default)).Outcome!).Result);
        await ordinary.ColdUnchanged(normalBefore);
    }
    private static async Task SetReceipts(Fixture f,ImmutableDictionary<string,LocalRewardReceipt> receipts)
    {
        await using var db=await f.OpenMySqlAsync();
        await ReceiptHistoryTestData.ReplaceAsync(db,f.Account.Selected!.Id,JsonSerializer.SerializeToUtf8Bytes(receipts));
    }
    private sealed record BootstrapCommand : SessionCommand;
    private sealed record BootstrapOutcome(Fixture Fixture) : IModuleOutcome
    {public string Status=>"SyntheticBootstrap";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets];}
    private sealed class Bootstrap : ICommandExecutor
    {
        public Fixture Fixture=null!;public ICommandExecutor Inner=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is BootstrapCommand?ValueTask.FromResult(new CommandEffect("SyntheticGmBootstrap",new BootstrapOutcome(Fixture))):Inner.ExecuteAsync(command,context,token);
    }
    private sealed class UnknownStore(ILocalAssetsStore inner,IOException cause) : ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>inner.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>inner.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
            =>new UnknownWrite(await inner.PrepareGameplayChangeAsync(expected,before,character,next,token),cause);
        private sealed class UnknownWrite(IPreparedLocalAssetsWrite inner,IOException cause) : IPreparedLocalAssetsWrite
        {public LocalAccountSnapshot ProposedAccount=>inner.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>inner.ProposedAssets;public void Commit(){inner.Commit();throw cause;}public void Dispose()=>inner.Dispose();}
    }
    private static async Task UnknownCommit()
    {
        var bootstrap=new Bootstrap();await using var owner=new GameSession(4,bootstrap);await using var f=await NewMySql(owner.Id);
        var cause=new IOException("Synthetic GM committed but response was lost");bootstrap.Fixture=f;bootstrap.Inner=f.Executor(store:new UnknownStore(f.AssetsStore,cause));
        await owner.SubmitAsync(new BootstrapCommand());var command=Intent("//item 110");
        try{await owner.SubmitAsync(command);throw new InvalidOperationException("GM uncertain COMMIT was swallowed");}
        catch(IOException error){Check.True(ReferenceEquals(cause,error));}
        Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(cause,owner.UncertainCommit!.Cause));
        Check.Equal(0,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Length);
        await Check.ThrowsAsync<OperationCanceledException>(()=>owner.SubmitAsync(Intent("//item 110")));
        var account=await ColdAccount(f);var assets=await f.ReadColdAssets(account);
        Check.Equal(1,assets.Items.Length);Check.Equal(1u,assets.Items.Single().Count);Check.Equal(1,assets.Receipts.Count);
        f.Account=account;f.Assets=assets;Check.Equal(LocalGmStatus.Replay,(await f.Gm(command)).Result);await f.ColdUnchanged(assets);
    }
}
