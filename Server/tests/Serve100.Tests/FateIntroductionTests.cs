using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class FateIntroductionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Fate introduction source shapes retain exact NPC prerequisite and gold restrictions",SourceShapes);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Fate introduction real quest transactions complete both NPC objectives once at level100",Completion);
        yield return("Fate introduction capped gold discards only overflow and never refills on replay or reconnect",GoldOverflow);
        yield return("Fate introduction MySQL prepare failure and known COMMIT rollback preserve objective wallet and receipt",Rollback);
    }
    // Independent minimal structural fixtures. Source probe contains
    // decisionsuntodestiny2_1/2.qst; dialogue, names and presentation are omitted.
    internal static string Source(ushort id)=>"[grade]\n`[special]`\n[difficulty]\n`M`\n"+
        "[npc index]\n400001285\n[complete npc index]\n"+(id==8884?"400001285":"400001287")+"\n"+
        "[event]\n1\n[synchronization account quest]\n1\n"+
        (id==8885?"[pre required quest]\n8884\n[/pre required quest]\n":"")+
        "[sub type]\n-1\n[level]\n100 10000\n[type]\n`[meet npc]`\n[int data]\n"+
        (id==8884?"400001285":"400001287")+"\n[/int data]\n"+
        "[reward type]\n`[item]`\n[reward int data]\n0 100\n[/reward int data]\n[show quest on event]\n4171\n";
    private static Task SourceShapes()
    {
        foreach(ushort id in new ushort[]{8884,8885})
        {
            var q=LocalQuestCatalog.Parse(id,Source(id));Check.True(q.FateIntroduction);Check.Equal(100U,q.GoldAward);
            Check.Equal(LocalQuestKind.MeetNpc,q.Kind);Check.Equal(-1,q.Subtype);Check.Equal("special",q.Grade);
            Check.Equal((byte)100,q.MinimumLevel);Check.Equal(byte.MaxValue,q.MaximumLevel);
            Check.Equal(id==8884?400001285:400001287,q.Data.Single());
            Check.True(q.Materials.IsEmpty&&q.Rewards.IsEmpty&&q.RewardRows.IsEmpty);Check.True(q.UnsupportedReason is null);
            Check.Equal(64,q.Hash.Length);
            if(id==8884)Check.True(q.Required.IsEmpty);
            else Check.Equal((ushort)8884,q.Required.Single().Single());
            // The early activity policy needs no fabricated level100 EXP table.
            Check.Equal(0U,new LocalQuestCatalog(null!).ExperienceReward(q,100));
            string source=Source(id);
            foreach(string invalid in new[]{source.Replace("[event]\n1\n","[event]\n2\n"),
                source.Replace("[show quest on event]\n4171\n","[show quest on event]\n4172\n"),
                source.Replace("[synchronization account quest]\n1\n","[synchronization account quest]\n0\n"),
                source.Replace("[npc index]\n400001285\n","[npc index]\n400001286\n"),
                source.Replace("[complete npc index]\n"+(id==8884?"400001285":"400001287"),"[complete npc index]\n400001286"),
                source.Replace("[int data]\n"+(id==8884?"400001285":"400001287"),"[int data]\n400001286"),
                source.Replace("[level]\n100 10000\n","[level]\n99 10000\n"),
                source.Replace("`[special]`","`[normal]`"),source.Replace("`[meet npc]`","`[clear map]`"),
                source.Replace("0 100\n[/reward int data]","0 99\n[/reward int data]"),
                source.Replace("[reward type]\n`[item]`\n[reward int data]\n0 100\n[/reward int data]\n","")})
                Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(id,invalid));
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(8886,source));
        }
        string second=Source(8885);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(8885,second.Replace("[pre required quest]\n8884\n[/pre required quest]\n","")));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(8885,second.Replace("[pre required quest]\n8884\n","[pre required quest]\n8883\n")));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(8884,Source(8884)+"[pre required quest]\n8883\n[/pre required quest]\n"));
        return Task.CompletedTask;
    }
    private sealed class Catalog : ILocalQuestCatalog
    {
        public ImmutableArray<LocalQuestDefinition> All {get;}=[LocalQuestCatalog.Parse(8884,Source(8884)),LocalQuestCatalog.Parse(8885,Source(8885))];
        public LocalQuestDefinition? Get(ushort id)=>All.SingleOrDefault(q=>q.Id==id);
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)
        {Check.True(quest.FateIntroduction&&level==100);return 0;}
    }
    private static async Task Completion()
    {
        await using var f=await Fixture.Create();var before=f.Account.Selected!;var original=await f.Assets();
        await f.Rejected(new LocalQuestAcceptCommand(8885));
        await f.Character(c=>c with {Level=99});await f.Rejected(new LocalQuestAcceptCommand(8884));
        await f.Character(c=>c with {Level=100,Town=82,Area=0});
        var accept=await f.Apply(new LocalQuestAcceptCommand(8884));Check.Equal(LocalGameplayStatus.Accepted,accept.Result);Check.Equal(1U,accept.Remaining);
        Check.True(f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(8884));Check.Equal(original.Gold,(await f.Assets()).Gold);
        await f.Rejected(new LocalQuestAcceptCommand(8885));await f.Rejected(new LocalQuestCompleteCommand(8884));
        await f.Rejected(new LocalQuestTriggerCommand(8884,0,0));
        await f.Character(c=>c with {Town=135,Area=0});await f.Rejected(new LocalQuestTriggerCommand(8884,0,0));
        await f.Character(c=>c with {Town=38,Area=0});await f.Rejected(new LocalQuestTriggerCommand(8884,0,0));
        await f.Character(c=>c with {Town=38,Area=1});
        await f.Rejected(new LocalQuestTriggerCommand(8884,1,0));await f.Rejected(new LocalQuestTriggerCommand(8884,0,1));
        var ready=await f.Apply(new LocalQuestTriggerCommand(8884,0,0));Check.Equal(LocalGameplayStatus.Progressed,ready.Result);Check.Equal(0U,ready.Remaining);
        var prepared=await f.Execute(new LocalQuestCompleteCommand(8884));Check.True(prepared.Prepared is not null);
        using(prepared.Prepared!)
        {
            var preview=(LocalGameplayOutcome)prepared.Prepared!.Success.Outcome!;
            Check.Equal(original.Gold+100,preview.Assets!.Gold);Check.Equal((byte)100,preview.Account.Selected!.Level);
        }
        Check.Equal(original.Gold,(await f.Assets()).Gold);Check.True(f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(8884));
        Check.Equal(0,(await f.Assets()).Receipts.Count);
        var first=await f.Apply(new LocalQuestCompleteCommand(8884));AssertClaim(first,8884,original.Gold+100,before);
        await f.Replay(8884,first);
        // A stale accept must not re-register a cleared quest via ACK31.
        await f.Rejected(new LocalQuestAcceptCommand(8884));
        Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[8884]);
        Check.True(!f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(8884));Check.Equal(original.Gold+100,(await f.Assets()).Gold);
        var secondAccept=await f.Apply(new LocalQuestAcceptCommand(8885));Check.Equal(LocalGameplayStatus.Accepted,secondAccept.Result);
        await f.Rejected(new LocalQuestTriggerCommand(8885,0,0));
        await f.Character(c=>c with {Town=135,Area=1});await f.Rejected(new LocalQuestTriggerCommand(8885,0,0));
        await f.Character(c=>c with {Town=135,Area=0});
        var secondReady=await f.Apply(new LocalQuestTriggerCommand(8885,0,0));Check.Equal(0U,secondReady.Remaining);
        var second=await f.Apply(new LocalQuestCompleteCommand(8885));AssertClaim(second,8885,original.Gold+200,before);
        Check.Equal(2,second.Assets!.Receipts.Count);Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[8884]);
        Check.Equal((byte)1,f.Account.Selected.Gameplay.Quests.Cleared[8885]);Check.True(f.Account.Selected.Gameplay.Quests.Active.IsEmpty);
        await f.Replay(8885,second);
        await f.Reconnect();var restored=await f.Assets();Check.Equal(original.Gold+200,restored.Gold);Check.Equal(2,restored.Receipts.Count);
        Check.Equal((byte)100,f.Account.Selected!.Level);Check.Equal(before.Gameplay.Progression.Experience,f.Account.Selected.Gameplay.Progression.Experience);
        await f.Replay(8884);await f.Replay(8885);Check.Equal(original.Gold+200,(await f.Assets()).Gold);
    }
    private static void AssertClaim(LocalGameplayOutcome outcome,ushort id,long gold,LocalCharacter before,uint awarded=100)
    {
        Check.Equal(LocalGameplayStatus.Completed,outcome.Result);Check.Equal(0U,outcome.ExperienceAward);Check.Equal(gold,outcome.Assets!.Gold);
        var selected=outcome.Account.Selected!;Check.Equal((byte)100,selected.Level);
        Check.Equal(before.Gameplay.Progression,selected.Gameplay.Progression);
        Check.True(before.Stats.Values.Count==selected.Stats.Values.Count&&before.Stats.Values.All(row=>selected.Stats.Get(row.Key)==row.Value));
        Check.Equal((byte)1,selected.Gameplay.Quests.Cleared[id]);Check.True(!selected.Gameplay.Quests.Active.ContainsKey(id));
        Check.True(outcome.Assets.Items.IsEmpty&&outcome.Assets.Weapons.IsEmpty);Check.Equal(0L,outcome.Assets.Coin);Check.Equal(0L,outcome.Assets.Cera);
        var receipt=outcome.Assets.Receipts["quest:"+id];Check.Equal(selected.Revision,receipt.Revision);
        var frozen=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(receipt.Result)!;
        Check.Equal(id,frozen.QuestId);Check.Equal(awarded,frozen.GoldAward);Check.Equal(100U-awarded,frozen.DiscardedGoldAward);Check.Equal(0U,frozen.ExperienceAward);
        Check.Equal((byte)100,frozen.Level);Check.Equal(before.Gameplay.Progression.Sp,frozen.Sp);Check.True(frozen.Rewards.IsEmpty);
    }
    private sealed class CarryPolicy : ILocalAssetCarryPolicy
    {
        public long GoldCarryLimit(byte level)=>level==100?400_000_000:300_000_000;
        public long ItemWeight(uint id)=>0;
    }
    private static async Task GoldOverflow()
    {
        foreach(var (balance,awarded) in new (long,uint)[]{(399_999_800,100),(399_999_900,100),(399_999_950,50),
            (400_000_000,0),(2_100_000_000,0),(uint.MaxValue,0)})
        {
            await using var f=await Fixture.Create(balance,new CarryPolicy());
            await f.Apply(new LocalQuestAcceptCommand(8884));await f.Apply(new LocalQuestTriggerCommand(8884,0,0));
            var before=f.Account.Selected!;var assets=await f.Assets();
            // The completed character's level determines the cap, including a quest that levels up.
            Check.Equal(0U,LocalQuestsRules.GoldReward(before with {Level=99},assets,100));
            Check.Equal(awarded,LocalQuestsRules.GoldReward(before,assets,100));
            var effect=await f.Execute(new LocalQuestCompleteCommand(8884));Check.True(effect.Prepared is not null);
            using(effect.Prepared!)AssertClaim((LocalGameplayOutcome)effect.Prepared!.Success.Outcome!,8884,balance+awarded,before,awarded);
            Check.True(LocalItemRules.SameAssets(assets,await f.Assets()));
            var claimed=await f.Apply(new LocalQuestCompleteCommand(8884));AssertClaim(claimed,8884,balance+awarded,before,awarded);
            await f.Replay(8884,claimed);
            // Free space after claiming: the discarded portion must never become claimable later.
            await f.Spend(balance+awarded-200_000_000);
            await f.Replay(8884,claimed);await f.Reconnect();await f.Replay(8884,claimed);
            Check.Equal(200_000_000L,(await f.Assets()).Gold);
            Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[8884]);
        }
    }
    private static async Task Rollback()
    {
        foreach(bool commit in new[]{false,true})
        foreach(long balance in new[]{0L,399_999_950L,2_100_000_000L})
        {
            uint awarded=balance==0?100U:balance==399_999_950?50U:0U;
            await using var f=await Fixture.Create(balance,new CarryPolicy());await f.Apply(new LocalQuestAcceptCommand(8884));await f.Apply(new LocalQuestTriggerCommand(8884,0,0));
            var account=f.Account;var assets=await f.Assets();
            if(commit)
            {
                await Sql(f.Database,"""
                    CREATE TABLE intro_fault_marker(id INT PRIMARY KEY) ENGINE=InnoDB;
                    CREATE TRIGGER intro_fault AFTER INSERT ON local_character_receipt_appends FOR EACH ROW
                    BEGIN IF OCTET_LENGTH(NEW.receipts_json)>2 THEN INSERT INTO intro_fault_marker VALUES(999); END IF; END
                    """);
                f.Faults.RollbackNext=true;
            }
            else await Sql(f.Database,"""
                CREATE TRIGGER intro_fault BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW
                BEGIN IF OCTET_LENGTH(NEW.receipts_json)>2 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='intro prepare rollback'; END IF; END
                """);
            var effect=await f.Execute(new LocalQuestCompleteCommand(8884));LocalGameplayOutcome failed;
            if(commit)
            {
                Check.True(effect.Prepared is not null);
                using(effect.Prepared!)
                {
                    var preview=(LocalGameplayOutcome)effect.Prepared!.Success.Outcome!;Check.Equal(assets.Gold+awarded,preview.Assets!.Gold);
                    var failure=effect.Prepared.Commit();Check.True(failure is not null);failed=(LocalGameplayOutcome)failure!.Outcome!;
                }
            }
            else{Check.True(effect.Prepared is null);failed=(LocalGameplayOutcome)effect.Outcome!;}
            Check.Equal(LocalGameplayStatus.PersistenceFailure,failed.Result);Check.Equal(commit?"Commit":"AssetsPrepare",failed.Reason);
            Check.True(failed.StateChanges.IsEmpty);Check.True(LocalAssetsRules.SameAccountFacts(account,f.Account));
            var durable=await f.Store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
            Check.Equal(account.Selected!.Revision,durable.Selected!.Revision);Check.True(LocalItemRules.SameProfile(account.Selected.Gameplay,durable.Selected.Gameplay));
            Check.True(durable.Selected.Gameplay.Quests.Active.ContainsKey(8884));Check.Equal(0U,durable.Selected.Gameplay.Quests.Active[8884].Remaining.Single());
            Check.True(!durable.Selected.Gameplay.Quests.Cleared.ContainsKey(8884));Check.True(LocalItemRules.SameAssets(assets,await f.Assets()));
            Check.Equal(0,(await f.Assets()).Receipts.Count);Check.Equal(assets.Gold,(await f.Assets()).Gold);
            if(commit)
            {
                Check.Equal(1,f.Faults.KnownRollbacks);
                Check.Equal(0L,await Scalar(f.Database,"SELECT COUNT(*) FROM intro_fault_marker"));
            }
            await Sql(f.Database,"DROP TRIGGER intro_fault");var retried=await f.Apply(new LocalQuestCompleteCommand(8884));AssertClaim(retried,8884,assets.Gold+awarded,account.Selected,awarded);
            await f.Replay(8884,retried);
        }
    }
    private static async Task Sql(MySqlTestDatabase database,string command)
    {
        await using var db=await database.Factory.OpenAsync(default);
        using var sql=db.CreateCommand();sql.CommandText=command;await sql.ExecuteNonQueryAsync();
    }
    private static async Task<long> Scalar(MySqlTestDatabase database,string command)
    {
        await using var db=await database.Factory.OpenAsync(default);
        using var sql=db.CreateCommand();sql.CommandText=command;return Convert.ToInt64(await sql.ExecuteScalarAsync());
    }
    private sealed class CommitFaultStore(MySqlStateStore store) : ILocalAssetsStore
    {
        public bool RollbackNext {get;set;}
        public int KnownRollbacks {get;private set;}
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
            =>store.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>store.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {
            var write=await store.PrepareGameplayChangeAsync(expected,before,character,next,token);
            if(!RollbackNext)return write;
            RollbackNext=false;
            return new KnownRollbackWrite(this,write);
        }
        private sealed class KnownRollbackWrite(CommitFaultStore owner,IPreparedLocalAssetsWrite write) : IPreparedLocalAssetsWrite
        {
            private bool _disposed;
            public LocalAccountSnapshot ProposedAccount=>write.ProposedAccount;
            public LocalAssetsSnapshot ProposedAssets=>write.ProposedAssets;
            public void Commit()
            {
                Dispose();
                owner.KnownRollbacks++;
                throw new LocalEntryPersistenceException("Commit",new IOException("Known introduction rollback after disposing the MySQL write"));
            }
            public void Dispose()
            {
                if(_disposed)return;
                _disposed=true;write.Dispose();
            }
        }
    }
    private sealed class Fixture : IAsyncDisposable
    {
        public MySqlStateStore Store {get;}
        public LocalAccountSnapshot Account {get;private set;}
        public MySqlTestDatabase Database {get;}
        public CommitFaultStore Faults {get;}
        private readonly MySqlWriteLease _lease;
        private readonly LocalQuestsExecutor _executor;
        private LocalQuestAcceptReplay _replay=LocalQuestAcceptReplay.Empty;
        private Fixture(MySqlTestDatabase database,MySqlWriteLease lease,MySqlStateStore store,LocalAccountSnapshot account)
        {
            Database=database;_lease=lease;Store=store;Account=account;
            Faults=new(store);
            _executor=new(Faults,new Catalog(),new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor());
        }
        public static async Task<Fixture> Create(long gold=0,ILocalAssetCarryPolicy? policy=null)
        {
            var database=await MySqlTestDatabase.CreateAsync();
            MySqlWriteLease? lease=null;
            Fixture? fixture=null;
            try
            {
                lease=await MySqlLocalEntryTests.Activate(database);
                var store=new MySqlStateStore(lease);
                if(policy is not null)store.BindAssetCarryPolicy(policy);
                LocalAccountSnapshot account;
                using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
                using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
                var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
                var profile=LocalGameplayInitialization.Initialize(0,template.Stats,template.Gameplay,new LocalGameplayRulesTests.SkillsCatalog(),
                    new LocalGameplayRulesTests.ProgressionCatalog(),new DateTimeOffset(2026,10,13,0,0,0,TimeSpan.Zero));
                template=template with {Gameplay=profile with {Progression=profile.Progression with {Experience=1234,Sp=321}}};
                using(var write=await store.PrepareCreateAsync(account,"INTRO",template,1,default)){write.Commit();account=write.Proposed;}
                var selected=account.Characters.Single();
                using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=selected,Characters=[selected]},false,default)){write.Commit();account=write.Proposed;}
                fixture=new Fixture(database,lease,store,account);await fixture.Character(c=>c with {Level=100,Town=38,Area=1,X=450,Y=234,Direction=5});
                // Isolated fixture setup includes its own initial wallet and legacy excess balances; no player database is used.
                await using(var db=await database.Factory.OpenAsync(default))
                {
                    using var wallet=db.CreateCommand();
                    wallet.CommandText="UPDATE local_entry_characters SET coin=0,gold=@gold WHERE id=@id";
                    wallet.Parameters.AddWithValue("@gold",gold);wallet.Parameters.AddWithValue("@id",selected.Id);
                    await wallet.ExecuteNonQueryAsync();
                }
                var durable=await store.ReadLocalEntryAsync(fixture.Account.OwnerGuid,fixture.Account.Epoch,default);
                Check.Equal((byte)100,durable.Selected!.Level);Check.Equal((byte)1,durable.Selected.Area);return fixture;
            }
            catch
            {
                if(fixture is not null)await fixture.DisposeAsync();
                else
                {
                    try{if(lease is not null)await lease.DisposeAsync();}
                    finally{await database.DisposeAsync();}
                }
                throw;
            }
        }
        public Task<LocalAssetsSnapshot> Assets()=>Store.ReadAssetsAsync(Account,default);
        public async Task Spend(long gold)
        {
            var assets=await Assets();var next=LocalAssetMutations.PlanChange(Account,assets,[],[],new(Gold:-gold));
            using var write=await Store.PrepareGameplayChangeAsync(Account,assets,Account.Selected!,next,default);
            write.Commit();Account=write.ProposedAccount;
        }
        public async Task<CommandEffect> Execute(SessionCommand command)
        {
            var assets=await Assets();var context=new CommandContext(Account.OwnerGuid,new(true,0,null,
                ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),Account).Add(typeof(LocalAssetsSnapshot),assets)
                    .Add(typeof(LocalQuestAcceptReplay),_replay)));
            return await _executor.ExecuteAsync(command,context,default);
        }
        public async Task<LocalGameplayOutcome> Apply(SessionCommand command)
        {
            var effect=await Execute(command);using var prepared=effect.Prepared;var publication=prepared?.Success??effect;
            Check.True(prepared?.Commit() is null);var outcome=(LocalGameplayOutcome)publication.Outcome!;
            Check.True(outcome.Apply,"Quest command "+command+" returned "+outcome.Result+": "+outcome.Reason);Account=outcome.Account;_replay=outcome.QuestReplay??_replay;return outcome;
        }
        public async Task Rejected(SessionCommand command)
        {
            var account=Account;var assets=await Assets();var effect=await Execute(command);Check.True(effect.Prepared is null);
            var outcome=(LocalGameplayOutcome)effect.Outcome!;Check.Equal(LocalGameplayStatus.Rejected,outcome.Result);Check.True(outcome.StateChanges.IsEmpty);
            Check.True(LocalAssetsRules.SameAccountFacts(account,Account));Check.True(LocalItemRules.SameAssets(assets,await Assets()));
        }
        public async Task Replay(ushort id,LocalGameplayOutcome? first=null)
        {
            var before=await Assets();long revision=Account.Selected!.Revision;var effect=await Execute(new LocalQuestCompleteCommand(id));Check.True(effect.Prepared is null);
            var outcome=(LocalGameplayOutcome)effect.Outcome!;Check.Equal(LocalGameplayStatus.Completed,outcome.Result);Check.Equal(0U,outcome.ExperienceAward);
            Check.Equal(revision,outcome.Account.Selected!.Revision);Check.Equal(before.Gold,outcome.Assets!.Gold);Check.True(LocalItemRules.SameAssets(before,outcome.Assets));
            if(first is not null)Check.Equal(JsonSerializer.Serialize(first.Assets!.Receipts["quest:"+id]),
                JsonSerializer.Serialize(outcome.Assets.Receipts["quest:"+id]));
            Check.True(LocalItemRules.SameAssets(before,await Assets()));
        }
        public async Task Character(Func<LocalCharacter,LocalCharacter> change)
        {
            var selected=change(Account.Selected!);
            // Entry saves own positions, while gameplay prepared writes own
            // level/profile. Neither helper silently substitutes an in-memory level.
            if(selected.Level!=Account.Selected!.Level)
            {
                var assets=await Assets();using var gameplay=await Store.PrepareGameplayChangeAsync(Account,assets,
                    Account.Selected with {Level=selected.Level},assets,default);gameplay.Commit();Account=gameplay.ProposedAccount;
                selected=change(Account.Selected!);
            }
            if(selected.Town==Account.Selected!.Town&&selected.Area==Account.Selected.Area&&selected.X==Account.Selected.X
                &&selected.Y==Account.Selected.Y&&selected.Direction==Account.Selected.Direction)return;
            selected=selected with {Revision=checked(Account.Selected.Revision+1)};
            using var write=await Store.PrepareSaveAsync(Account,Account with {Selected=selected,Characters=Account.Characters.Select(c=>c.Id==selected.Id?selected:c).ToImmutableArray()},false,default);
            write.Commit();Account=write.Proposed;
        }
        public async Task Reconnect()
        {
            ushort id=Account.Selected!.Id;await Store.ReleaseOwnerAsync(Account.OwnerGuid,default);
            using(var login=await Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();Account=login.Proposed;}
            var selected=Account.Characters.Single(c=>c.Id==id);
            using var write=await Store.PrepareSaveAsync(Account,Account with {Phase=LocalEntryPhase.TownReady,Selected=selected},false,default);write.Commit();Account=write.Proposed;
            _replay=LocalQuestAcceptReplay.Empty;
        }
        public async ValueTask DisposeAsync()
        {
            try{await Store.ReleaseOwnerAsync(Account.OwnerGuid,default);}
            finally
            {
                try{await _lease.DisposeAsync();}
                finally{await Database.DisposeAsync();}
            }
        }
    }
}
