using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalPartyDungeonStoreTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("110CN advanced party MySQL commits weekly use with all ticket and fatigue costs", AdvancedPartyCosts);
        yield return("110CN Noblesse MySQL rolls back secondary mail and commits both recipients, board and reward count once", NoblesseRewardCosts);
        yield return("Ordinary party MySQL shared death rolls back every member and replays committed receipts after cold read",OrdinaryPartyDeath);
        yield return("Ordinary party MySQL formal entry retires old solo checkpoint atomically and rollback preserves it",()=>OrdinaryPartyDeath(checkpoint:true));
        yield return("Party dungeon MySQL checkpoint retirement requires frozen admission and rejects creation replacement and non-entry costs",CheckpointAdmission);
        yield return("Wisdom party MySQL rolls back last member failure and cold reads each admission once",WisdomPartyCosts);
        yield return("Party Operation Hope MySQL two member entry rolls back together and cold reads each quota once",
            ()=>HopeEntry(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"),false));
        if(Environment.GetEnvironmentVariable("DNF110_PVF_PATH") is {Length:>0} pvf
            &&Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH") is {Length:>0} profile)
            yield return("110CN Operation Hope MySQL two member rollback and quota replay on actual resources",
                ()=>HopeEntry(pvf,profile,true));
        yield return("Party dungeon MySQL commits two and four frozen fatigue ticket costs and replays exact proposals",CommitCosts);
        yield return("Party dungeon MySQL last member owner epoch revision and inventory conflicts leave every member unchanged",Conflicts);
        yield return("Party dungeon MySQL late SQL failure abandonment and cancellation roll back the complete group",Rollback);
        yield return("Party dungeon MySQL preserves original uncertain commit exception after the database committed all members",UnknownCommit);
        yield return("Party dungeon MySQL refuses duplicate members grants wallet and unrelated profile changes",InvalidPlans);
        yield return("Party dungeon MySQL keeps fatigue Battle Pass progress in the same prepared group transaction",BattlePass);
    }

    private static async Task HopeEntry(string pvf,string profile,bool client110)
    {
        using var resources=client110
            ? new PvfResourceProvider(pvf,profile,budgetPolicy:ResourceBudgetPolicy.Client110)
            : new PvfResourceProvider(pvf,profile);
        var quests=new LocalQuestCatalog(resources);
        quests.Prepare();
        var catalog=new LocalDungeonCatalog(resources,quests);
        var towns=new LocalTownRoutes(resources);
        await using var first=new GameSession(16,new LocalPartyDungeonCoordinatorTests.Publisher());
        await using var second=new GameSession(16,new LocalPartyDungeonCoordinatorTests.Publisher());
        await using var fixture=await Fixture.Create([first.Id,second.Id]);
        await using var world=new LocalPartyWorld();
        var players=new List<LocalPartyDungeonCoordinatorTests.Player>();
        foreach(var session in new[]{first,second})
        {
            var member=fixture.Members.Single(m=>m.Account.OwnerGuid==session.Id);
            var account=member.Account;
            var atGate=account.Selected! with {Town=54,Area=4,Revision=account.Selected!.Revision+1};
            using(var position=await fixture.Store.PrepareSaveAsync(account,account with {Selected=atGate},false,fixture.Token))
            {position.Commit();account=position.Proposed;}
            var assets=await fixture.Store.ReadAssetsAsync(account,fixture.Token);
            var unlocked=account.Selected! with {Level=100,Gameplay=account.Selected.Gameplay with
                {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(6170,1)},
                    Progression=account.Selected.Gameplay.Progression with {Fatigue=156,FatigueDay=LocalProgressionRules.DayKey(DateTimeOffset.UtcNow)}}};
            using var seed=await fixture.Store.PrepareGameplayChangeAsync(account,assets,unlocked,assets,fixture.Token);
            seed.Commit();
            var player=new LocalPartyDungeonCoordinatorTests.Player(session);
            await player.Publish(seed.ProposedAccount,seed.ProposedAssets,new LocalChannelState(LocalChannelKind.Town){SelectionGeneration=1});
            players.Add(player);
        }
        var leader=players[0].Identity;
        Check.True((await world.InviteAsync(leader,players[1].Identity,1)).Accepted);
        Check.True((await world.AnswerAsync(players[1].Identity,leader.Character,true)).Accepted);
        // The matched 110CN PVF requires 4897 fame at difficulty 2. Exercise the
        // individual member boundary before injecting the storage failure.
        uint followerFame=4896;
        var coordinator=new LocalPartyDungeonCoordinator(world,fixture.Store,fixture.Store,fixture.Store,towns,catalog,quests,
            peerReady:_=>true,guildEventPlannerFactory:(assets,_)=>new LocalDungeonExecutor(fixture.Store,towns,catalog,new FoundationExecutor(),assets,clientDelegatedCombat:true),
            client110Fame:client110?(_,c,_)=>c.Id==leader.Character?4897u:followerFame:null);
        var selection=await coordinator.ExecuteAsync(leader,new LocalDungeonSelectCommand(8523));
        Check.True(selection.Accepted,selection.Reason??"MySQL party selector failed");
        var enter=new LocalDungeonEnterCommand(8523,true,0){Difficulty=2};
        string before=await fixture.Facts();
        if(client110)
        {
            var low=await coordinator.ExecuteAsync(leader,enter);
            Check.True(!low.Accepted);
            var rejection=(LocalDungeonOutcome)low.Members.Single().Outcome;
            Check.Equal(LocalDungeonRejection.Client110FameUnavailable,rejection.Rejection);
            Check.Equal(4897u,rejection.RequiredFame);
            Check.Equal(before,await fixture.Facts());
            followerFame=4897;
        }
        await fixture.Sql($"CREATE TRIGGER fail_hope_member BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF OLD.id={players[1].Identity.Character} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='hope rollback'; END IF; END");
        try
        {
            var failure=await coordinator.ExecuteAsync(leader,enter);
            Check.True(!failure.Accepted);
            Check.Equal(before,await fixture.Facts());
        }
        finally{await fixture.Sql("DROP TRIGGER fail_hope_member");}
        var entry=await coordinator.ExecuteAsync(leader,enter);
        Check.True(entry.Accepted,entry.Reason??"MySQL party admission failed");
        var run=coordinator.For(leader)!.Run;
        Check.True(run.RunId!=Guid.Empty);
        string committed=await fixture.Facts();
        Check.True((await coordinator.ExecuteAsync(leader,enter)).Accepted);
        Check.Equal(committed,await fixture.Facts());
        var cold=fixture.Cold();
        foreach(var player in players)
        {
            var restored=await cold.ReadLocalEntryAsync(player.Session.Id,player.Account.Epoch,fixture.Token);
            var c=restored.Selected!;
            Check.True(c.Gameplay.OperationHopeEntries is {DailyUsed:1,WeeklyUsed:1} usage&&usage.LastRun==run.RunId);
            Check.Equal((ushort)152,c.Gameplay.Progression.Fatigue);
            Check.Equal(player.Account.Selected!.Revision,c.Revision);
        }
    }

    private static async Task CommitCosts()
    {
        await using var fixture=await Fixture.Create();
        foreach(int count in new[]{2,4})
        {
            var members=fixture.Members.Take(count).Reverse().Select(Plan).ToImmutableArray();
            using var write=await fixture.Store.PreparePartyDungeonAsync(members,fixture.Token);
            Check.Equal(count,write.ProposedMembers.Length);
            for(int index=0;index<count;index++)
            {
                var before=members[index];var actual=write.ProposedMembers[index];
                Check.Equal(before.Expected.Account,actual.Account.Account);
                Check.Equal(before.Before.Revision+1,actual.Account.Selected!.Revision);
                Check.Equal(before.Before.AccountRevision,actual.Assets.AccountRevision);
                Check.Equal((ushort)(before.Expected.Selected!.Gameplay.Progression.Fatigue-1),actual.Account.Selected.Gameplay.Progression.Fatigue);
                Check.Equal(before.Before.Items.Single().InstanceId,actual.Assets.Items.Single().InstanceId);
                Check.Equal(before.Before.Items.Single().Count-1,actual.Assets.Items.Single().Count);
                Check.Equal(before.Before.Revision+1,actual.Assets.Receipts[ReceiptKey(before.Expected)].Revision);
                Check.True(actual.Assets.Receipts[ReceiptKey(before.Expected)].Grants.IsEmpty);
                LocalPreparedGameplayProof.Validate(new Proposal(actual),before.Expected,before.Before,before.Character,before.Assets);
            }
            write.Commit();
            foreach(var actual in write.ProposedMembers)
            {
                var restored=await fixture.Store.ReadSocialParticipantAsync(actual.Account,fixture.Token);
                Check.Equal(JsonSerializer.Serialize(actual.Account),JsonSerializer.Serialize(restored.Account));
                Check.True(LocalItemRules.SameAssets(actual.Assets,restored.Assets!));
                fixture.Replace(actual);
            }
            await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
            {using var stale=await fixture.Store.PreparePartyDungeonAsync(members,fixture.Token);});
        }
    }

    private static async Task Conflicts()
    {
        await using var fixture=await Fixture.Create();
        var members=fixture.Members.Select(Plan).ToImmutableArray();
        var last=members[^1];
        foreach(string mutation in new[]{
            $"UPDATE local_entry_accounts SET epoch=epoch+1 WHERE account='{last.Expected.Account}'",
            $"UPDATE local_entry_accounts SET owner='11111111111111111111111111111111' WHERE account='{last.Expected.Account}'",
            $"UPDATE local_entry_characters SET revision=revision+1 WHERE id={last.Character.Id}",
            $"UPDATE local_item_assets SET count=count-1 WHERE character_id={last.Character.Id}"})
        {
            await fixture.Sql(mutation);
            string before=await fixture.Facts();
            await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
            {using var stale=await fixture.Store.PreparePartyDungeonAsync(members,fixture.Token);});
            Check.Equal(before,await fixture.Facts());
            if(mutation.Contains("epoch=epoch+1",StringComparison.Ordinal))
                await fixture.Sql($"UPDATE local_entry_accounts SET epoch={last.Expected.Epoch} WHERE account='{last.Expected.Account}'");
            else if(mutation.Contains("SET owner=",StringComparison.Ordinal))
                await fixture.Sql($"UPDATE local_entry_accounts SET owner='{last.Expected.OwnerGuid:N}' WHERE account='{last.Expected.Account}'");
            else if(mutation.Contains("revision=revision+1",StringComparison.Ordinal))
                await fixture.Sql($"UPDATE local_entry_characters SET revision={last.Character.Revision} WHERE id={last.Character.Id}");
            else await fixture.Sql($"UPDATE local_item_assets SET count=count+1 WHERE character_id={last.Character.Id}");
        }
    }

    private static async Task Rollback()
    {
        await using var fixture=await Fixture.Create();
        var members=fixture.Members.Select(Plan).ToImmutableArray();
        string before=await fixture.Facts();
        using(var abandoned=await fixture.Store.PreparePartyDungeonAsync(members,fixture.Token)) { }
        Check.Equal(before,await fixture.Facts());
        await fixture.Sql($"CREATE TRIGGER fail_party_last BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF OLD.id={members[^1].Character.Id} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='party rollback'; END IF; END");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
            {using var failed=await fixture.Store.PreparePartyDungeonAsync(members,fixture.Token);});
            Check.Equal(before,await fixture.Facts());
        }
        finally {await fixture.Sql("DROP TRIGGER fail_party_last");}
        using(var cancellation=CancellationTokenSource.CreateLinkedTokenSource(fixture.Token))
        using(var canceled=await fixture.Store.PreparePartyDungeonAsync(members,cancellation.Token))
        {cancellation.Cancel();Check.Throws<OperationCanceledException>(()=>canceled.Commit());}
        Check.Equal(before,await fixture.Facts());
        using(var cancellation=CancellationTokenSource.CreateLinkedTokenSource(fixture.Token))
        {
            cancellation.Cancel();
            await Check.ThrowsAsync<OperationCanceledException>(async()=>
            {using var canceled=await fixture.Store.PreparePartyDungeonAsync(members,cancellation.Token);});
        }
        Check.Equal(before,await fixture.Facts());
    }

    private static async Task UnknownCommit()
    {
        await using var fixture=await Fixture.Create();
        var members=fixture.Members.Take(2).Select(Plan).ToImmutableArray();
        using var prepared=await fixture.Store.PreparePartyDungeonAsync(members,fixture.Token);
        // Complete the real database transaction beneath the prepared handle,
        // then observe the failed acknowledgement path. This proves a commit
        // exception cannot be translated into a claimed rollback or replay.
        var transaction=Transaction(prepared);
        transaction.Transaction.Commit();
        Exception? observed=null;
        try {prepared.Commit();}catch(Exception error){observed=error;}
        Check.True(observed is not null&&observed is not LocalEntryPersistenceException);
        var original=typeof(MySqlWriteTransaction).GetField("_commitFailure",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(transaction);
        Check.True(ReferenceEquals(original,observed));
        prepared.Dispose();
        foreach(var member in prepared.ProposedMembers)
        {
            var saved=await fixture.Store.ReadSocialParticipantAsync(member.Account,fixture.Token);
            Check.True(LocalItemRules.SameAssets(member.Assets,saved.Assets!));
            Check.Equal(member.Account.Selected!.Gameplay.Progression.Fatigue,saved.Account.Selected!.Gameplay.Progression.Fatigue);
        }
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
        {using var replay=await fixture.Store.PreparePartyDungeonAsync(members,fixture.Token);});
    }

    private static async Task InvalidPlans()
    {
        await using var fixture=await Fixture.Create();
        var members=fixture.Members.Take(2).Select(Plan).ToImmutableArray();
        var first=members[0];var second=members[1];
        string before=await fixture.Facts();
        foreach(var invalid in new[]{
            ImmutableArray.Create(first),ImmutableArray.Create(first,first),members.Add(first).Add(second).Add(first),
            members.SetItem(1,second with {Expected=second.Expected with {OwnerGuid=first.Expected.OwnerGuid}}),
            members.SetItem(0,first with {Assets=first.Assets with {Gold=first.Assets.Gold+1}}),
            members.SetItem(0,first with {Assets=LocalItemRules.WithItems(first.Assets,[first.Before.Items.Single() with {Count=11}])}),
            members.SetItem(0,first with {Character=first.Character with {Level=6}}),
            members.SetItem(0,first with {Character=first.Character with {Gameplay=first.Character.Gameplay with {Initialized=false}}})})
        {
            await Check.ThrowsAsync<InvalidDataException>(async()=>
            {using var rejected=await fixture.Store.PreparePartyDungeonAsync(invalid,fixture.Token);});
            Check.Equal(before,await fixture.Facts());
        }
    }

    private static async Task BattlePass()
    {
        await using var fixture=await Fixture.Create();
        var now=new DateTimeOffset(2026,10,19,6,0,0,TimeSpan.FromHours(8));
        var definition=BattlePassMissionTests.Definition();
        definition=definition with {Missions=definition.Missions.SetItem(1,new(1,20,200,3,"fatigue",-1))};
        fixture.Store.BindBattlePassDefinition(definition,()=>now);
        foreach(var member in fixture.Members)
        {
            var refresh=LocalBattlePassMissionRules.PlanRefresh(member.Account,member.Assets!,definition,now,random:new Random(7));
            using var write=await fixture.Store.PrepareBattlePassMissionAsync(member.Account,member.Assets!,refresh,fixture.Token);
            write.Commit();fixture.Replace(new(write.ProposedAccount,write.ProposedAssets));
        }
        var plans=fixture.Members.Take(2).Select(Plan).ToImmutableArray();
        string before=await fixture.Facts();
        using(var abandoned=await fixture.Store.PreparePartyDungeonAsync(plans,fixture.Token))
        {
            for(int index=0;index<plans.Length;index++)
            {
                var actual=abandoned.ProposedMembers[index];
                Check.True(actual.BattlePassProgress is not null);
                Check.Equal(1,actual.Account.Premium.BattlePass.MissionState.Daily.Single(row=>row.Id==1).Progress);
                Check.Equal(plans[index].Before.AccountRevision+1,actual.Assets.AccountRevision);
                LocalPreparedGameplayProof.Validate(new Proposal(actual),plans[index].Expected,plans[index].Before,plans[index].Character,plans[index].Assets);
            }
        }
        Check.Equal(before,await fixture.Facts());
        await fixture.Sql($"CREATE TRIGGER fail_party_pass BEFORE UPDATE ON local_account_battle_pass FOR EACH ROW BEGIN IF OLD.account='{plans[^1].Expected.Account}' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='party pass rollback'; END IF; END");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
            {using var failed=await fixture.Store.PreparePartyDungeonAsync(plans,fixture.Token);});
            Check.Equal(before,await fixture.Facts());
        }
        finally {await fixture.Sql("DROP TRIGGER fail_party_pass");}
        using(var write=await fixture.Store.PreparePartyDungeonAsync(plans,fixture.Token))
        {
            write.Commit();
            foreach(var actual in write.ProposedMembers)
            {
                var restored=await fixture.Store.ReadSocialParticipantAsync(actual.Account,fixture.Token);
                Check.Equal(1,restored.Account.Premium.BattlePass.MissionState.Daily.Single(row=>row.Id==1).Progress);
                Check.True(LocalItemRules.SameAssets(actual.Assets,restored.Assets!));
            }
        }
    }

    private static string ReceiptKey(LocalAccountSnapshot account)=>$"party-test-entry:{account.Selected!.Id}:{account.Selected.Revision}";
    private static LocalPartyDungeonMemberCommit Plan(LocalSocialParticipant member)
    {
        var account=member.Account;var before=member.Assets!;var character=account.Selected!;
        character=character with {Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with
            {Fatigue=checked((ushort)(character.Gameplay.Progression.Fatigue-1))}}};
        var next=LocalAssetMutations.PlanChange(account,before,[new(before.Items.Single().InstanceId,1,before.Items.Single())],[],new(),
            new(ReceiptKey(account),"frozen-ticket-entry","admitted"),character);
        return new(account,before,character,next);
    }
    private static MySqlWriteTransaction Transaction(IPreparedLocalPartyDungeonWrite prepared)
        =>(MySqlWriteTransaction)prepared.GetType().GetFields(BindingFlags.Instance|BindingFlags.NonPublic)
            .Single(field=>field.FieldType==typeof(MySqlWriteTransaction)).GetValue(prepared)!;
    private sealed class Proposal(LocalPartyDungeonMemberResult result) : IPreparedLocalAssetsWrite
    {
        public LocalBattlePassGameplayProgress? BattlePassProgress=>result.BattlePassProgress;
        public LocalAccountSnapshot ProposedAccount=>result.Account;
        public LocalAssetsSnapshot ProposedAssets=>result.Assets;
        public void Commit()=>throw new NotSupportedException();
        public void Dispose() { }
    }
    internal sealed class Fixture(MySqlTestDatabase database,MySqlWriteLease lease,MySqlStateStore store,
        CancellationTokenSource deadline,ImmutableArray<LocalSocialParticipant> members) : IAsyncDisposable
    {
        public MySqlStateStore Store=>store;
        public MySqlTestDatabase Database=>database;
        public CancellationToken Token=>deadline.Token;
        public ImmutableArray<LocalSocialParticipant> Members=members;
        public MySqlStateStore Cold()=>new(lease);
        public static async Task<Fixture> Create(Guid[]? owners=null,LocalCharacterTemplate? actorTemplate=null)
        {
            var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
            var database=await MySqlTestDatabase.CreateAsync(token);MySqlWriteLease? lease=null;
            try
            {
                lease=await MySqlLocalEntryTests.Activate(database);var store=new MySqlStateStore(lease);
                var members=ImmutableArray.CreateBuilder<LocalSocialParticipant>();
                for(int index=1;index<=(owners?.Length??4);index++)
                {
                    LocalAccountSnapshot account;
                    using(var login=await store.PrepareLoginAsync(owners?[index-1]??Guid.NewGuid(),$"cloud:{index}",token)){login.Commit();account=login.Proposed;}
                    using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,token)){list.Commit();account=list.Proposed;}
                    var characterTemplate=actorTemplate??new(0,new(ImmutableDictionary<string,long>.Empty.Add("inventory_limit",10000)),new string('A',64));
                    using(var create=await store.PrepareCreateAsync(account,$"PartyMember{index}",characterTemplate,1,token)){create.Commit();account=create.Proposed;}
                    using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,token)){select.Commit();account=select.Proposed;}
                    var assets=await store.ReadAssetsAsync(account,token);
                    var template=new LocalItemTemplate(110,LocalItemKind.Stackable,121,176,ushort.MaxValue,10,0,1,ushort.MaxValue,new string('A',64));
                    var character=account.Selected! with {Level=5,Gameplay=account.Selected.Gameplay with {Initialized=true,Progression=account.Selected.Gameplay.Progression with {Hp=100,Mp=100}}};
                    using var seed=await store.PrepareGameplayChangeAsync(account,assets,character,
                        LocalAssetsRules.PlanChange(account,assets,[],[new(template,10,new(0,0))],new()),token);
                    seed.Commit();members.Add(new(seed.ProposedAccount,seed.ProposedAssets));
                }
                return new(database,lease,store,deadline,members.ToImmutable());
            }
            catch {if(lease is not null)await lease.DisposeAsync();await database.DisposeAsync();deadline.Dispose();throw;}
        }
        public void Replace(LocalPartyDungeonMemberResult result)
            =>Members=Members.Select(member=>member.Account.Account==result.Account.Account?new(result.Account,result.Assets):member).ToImmutableArray();
        public async Task Sql(string sql)
        {
            await using var db=await database.Factory.OpenAsync(Token);using var command=db.CreateCommand();
            command.CommandText=sql;await command.ExecuteNonQueryAsync(Token);
        }
        public async Task<string> Facts()
        {
            await using var db=await database.Factory.OpenAsync(Token);using var command=db.CreateCommand();
            command.CommandText="SELECT CONCAT(account,':',HEX(owner),':',epoch,':',asset_revision) FROM local_entry_accounts ORDER BY account; SELECT CONCAT(id,':',revision,':',HEX(gameplay_json)) FROM local_entry_characters ORDER BY id; SELECT CONCAT(HEX(instance_id),':',count,':',slot) FROM local_item_assets ORDER BY instance_id; SELECT CONCAT(character_id,':',HEX(receipts_json)) FROM local_character_receipts ORDER BY character_id; SELECT CONCAT(character_id,':',append_no,':',HEX(receipts_json)) FROM local_character_receipt_appends ORDER BY character_id,append_no";
            await using var reader=await command.ExecuteReaderAsync(Token);var rows=new List<string>();
            do {while(await reader.ReadAsync(Token))rows.Add(reader.IsDBNull(0)?"<NULL>":reader.GetValue(0) is byte[] raw?Convert.ToHexString(raw):reader.GetString(0));}while(await reader.NextResultAsync(Token));
            return string.Join("\n",rows);
        }
        public async ValueTask DisposeAsync()
        {try{await lease.DisposeAsync();}finally{try{await database.DisposeAsync();}finally{deadline.Dispose();}}}
    }
}
