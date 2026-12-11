using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

// These two MySQL boundaries supplement the permanent-season and pending-hunt
// SQLite regressions. The existing groups own purchase and ordinary combat cases.
internal static class BattlePassCloudBoundaryTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Battle Pass permanent MySQL keeps same-season rights claims and mission keys across2038 cold owners",PermanentSeason);
        yield return("Battle Pass pending hunt MySQL ordinary and target deaths share progress clear proof rollback retry and owner fence",PendingHunt);
    }
    private sealed class Items:ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id==10?new(10,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('B',64)):null;
    }
    private sealed class Experience:ILocalDungeonExperienceCatalog
    {
        public string Hash=>new('E',64);
        public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>25;
    }
    private static async Task PermanentSeason()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var now=DateTimeOffset.FromUnixTimeSeconds(int.MaxValue-86400L);
        var future=DateTimeOffset.FromUnixTimeSeconds((long)int.MaxValue+14*86400L);
        var definition=BattlePassMissionTests.Definition() with {Schedule=LocalBattlePassSchedule.Permanent,
            Rewards=ImmutableDictionary<int,ImmutableArray<LocalBattlePassReward>>.Empty.Add(1,[new(10,1,0),new(10,2,1)])};
        // Represent rights already acquired in this season. Purchase debits and
        // entitlement dependency already have separate MySQL transaction tests.
        var seeded=LocalBattlePassMissionRules.Refresh(new(definition.ResourceHash,Certificate:true,Deluxe:true,Level:50,Experience:777),definition,now,new Random(1));
        seeded=LocalBattlePassMissionRules.Apply(seeded,definition,new(11),now);
        await f.ExecuteMySqlAsync("INSERT INTO local_account_battle_pass(account,state_json) VALUES('local',0x"+Convert.ToHexString(JsonSerializer.SerializeToUtf8Bytes(seeded))+")");
        await f.Reconnect(Guid.NewGuid());
        var store=await f.ColdMySqlStoreAsync();var items=new Items();var request=new LocalBattlePassClaim(1,0,1);
        var claim=LocalBattlePassRules.Claim(f.Account,f.Assets,request,definition,items,now);
        using(var write=await store.PrepareBattlePassClaimAsync(f.Account,f.Assets,claim,items,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var before=f.Account.Premium.BattlePass;var item=f.Assets.Items.Single();
        Check.Equal(3U,item.Count);Check.True(LocalBattlePassRules.Claimed(before,1,0));Check.True(LocalBattlePassRules.Claimed(before,1,1));
        byte[] saved=await MissionBytes(f);string facts=await f.ReadFactsAsync();
        var refresh=LocalBattlePassMissionRules.PlanRefresh(f.Account,f.Assets,definition,future,false,new Random(7));
        Check.True(refresh.Assets.Premium.BattlePass.MissionState.DailyPeriod>int.MaxValue);
        Check.True(refresh.Assets.Premium.BattlePass.MissionState.WeeklyPeriod>int.MaxValue);
        using(var abandoned=await store.PrepareBattlePassMissionAsync(f.Account,f.Assets,refresh,default)){}
        Check.Equal(facts,await f.ReadFactsAsync());Check.Bytes(saved,await MissionBytes(f));
        await FailMissionWrite(f,"fail_permanent_future");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
            {using var failed=await store.PrepareBattlePassMissionAsync(f.Account,f.Assets,refresh,default);});
            Check.Equal(facts,await f.ReadFactsAsync());Check.Bytes(saved,await MissionBytes(f));
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_permanent_future");}
        using(var write=await store.PrepareBattlePassMissionAsync(f.Account,f.Assets,refresh,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var expected=f.Account.Premium.BattlePass;long revision=f.Assets.Revision;
        Check.Equal(before.Season,expected.Season);Check.Equal(before.Certificate,expected.Certificate);Check.Equal(before.Deluxe,expected.Deluxe);
        Check.Equal(before.Level,expected.Level);Check.Equal(before.Experience,expected.Experience);Check.Equal(before.Claims,expected.Claims);
        Check.True(before.MissionState.Season.SequenceEqual(expected.MissionState.Season));
        Check.True(expected.MissionState.Daily.All(row=>row.Progress==0));Check.True(expected.MissionState.Weekly.All(row=>row.Progress==0));
        var same=LocalBattlePassMissionRules.PlanRefresh(f.Account,f.Assets,definition,future,false,new Random(99));
        using(var write=await store.PrepareBattlePassMissionAsync(f.Account,f.Assets,same,default))
        {write.Commit();Check.Equal(revision,write.ProposedAssets.Revision);}
        byte[] futureBytes=await MissionBytes(f);
        for(int restart=0;restart<2;restart++)
        {
            await f.Reconnect(Guid.NewGuid());var cold=await f.ColdMySqlStoreAsync();
            var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            var assets=await cold.ReadAssetsAsync(account,default);
            Check.Equal(expected,account.Premium.BattlePass);Check.Equal(expected,assets.Premium.BattlePass);
            Check.Equal(expected,LocalBattlePassMissionRules.Refresh(account.Premium.BattlePass,definition,future,new Random(3)));
            Check.True(account.Premium.BattlePass.Advanced);Check.Equal(item.InstanceId,assets.Items.Single().InstanceId);
            Check.Equal(3U,assets.Items.Single().Count);Check.Equal(revision,assets.Revision);Check.Bytes(futureBytes,await MissionBytes(f));
            Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.Claim(account,assets,request,definition,items,future));
        }
    }
    private static async Task PendingHunt()
    {
        foreach(uint remaining in new uint[]{1,2})
        {
            var quest=LocalQuestCatalog.Parse(101,LocalGameplayRulesTests.MeetNpc) with
                {Kind=LocalQuestKind.HuntMonster,Data=[100000002,-1,200,2],DestinationDungeons=[100000002]};
            var quests=new LocalGameplayRulesTests.QuestCatalog(quest);
            await using var f=await QuestCinematicTests.Fixture.CreateMySql(catalog:quests);
            var character=f.Account.Selected!;
            await f.Save(character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with
                {Active=character.Gameplay.Quests.Active.Add(101,new(quest.Hash,[remaining],ImmutableHashSet<string>.Empty))}}});
            var now=new DateTimeOffset(2040,10,19,6,0,0,TimeSpan.FromHours(8));
            var definition=BattlePassMissionTests.Definition() with {Schedule=LocalBattlePassSchedule.Permanent};
            definition=definition with {Missions=definition.Missions.SetItem(1,new(1,3,200,1,"monster",-1))
                .SetItem(2,new(2,3,200,2,"boss",-1)).SetItem(3,new(3,3,200,5,"without revival",-1))};
            var store=await f.ColdMySqlStoreAsync();store.BindBattlePassDefinition(definition,()=>now);
            var refresh=LocalBattlePassMissionRules.PlanRefresh(f.Account,f.Assets,definition,now);
            using(var write=await store.PrepareBattlePassMissionAsync(f.Account,f.Assets,refresh,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            // The ordinary blocker can die while the nonblocking hunt target
            // remains. Counting every dead blocker as a clear is the regression.
            var room=new LocalDungeonRoom(0,0,100000045,[new(201,20,0),new(200,20,3,false)]);
            var dungeon=new LocalDungeonDefinition(100000002,1,0,0,0,room){ResourceHash=new('A',64)};
            var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,0,[],dungeon)
                {RunId=Guid.NewGuid(),RewardLevel=22,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
            ushort first=LocalDungeonNavigation.ActorBase(run);
            var combat=new LocalDungeonCombatExecutor(store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true);
            CommandContext Context(LocalAccountSnapshot? account=null,LocalAssetsSnapshot? assets=null)=>new((account??f.Account).OwnerGuid,
                new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account??f.Account)
                    .Add(typeof(LocalAssetsSnapshot),assets??f.Assets).Add(typeof(LocalDungeonState),run)));
            LocalDungeonDeathCommand Report(ushort actor)
            {
                var body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Account.Selected!.Id);
                return new(actor,f.Account.Selected.Id,body.ToImmutableArray());
            }
            var ordinary=Report(first);var target=Report(checked((ushort)(first+1)));
            foreach(var report in new[]{ordinary,target})
            {
                string facts=await f.ReadFactsAsync();byte[] mission=await MissionBytes(f);var originalRun=run;
                await FailMissionWrite(f,"fail_hunt_pass");
                try
                {
                    var failed=await combat.ExecuteAsync(report,Context(),default);
                    Check.True(failed.Prepared is null);var outcome=(LocalDungeonCombatOutcome)failed.Outcome!;
                    Check.Equal(LocalDungeonCombatStatus.Rejected,outcome.Result);Check.Equal("Preparation rolled back",outcome.Reason);
                    Check.Equal(facts,await f.ReadFactsAsync());Check.Bytes(mission,await MissionBytes(f));Check.Equal(originalRun,run);
                }
                finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_hunt_pass");}
                var abandoned=await combat.ExecuteAsync(report,Context(),default);Check.True(abandoned.Prepared is not null);abandoned.Prepared!.Dispose();
                Check.Equal(facts,await f.ReadFactsAsync());Check.Bytes(mission,await MissionBytes(f));
                var effect=await combat.ExecuteAsync(report,Context(),default);Check.True(effect.Prepared is not null);
                using(effect.Prepared!)
                {
                    var accepted=(LocalDungeonCombatOutcome)effect.Prepared!.Success.Outcome!;Check.Equal(25U,accepted.ExperienceAward);
                    Check.True(effect.Prepared.Commit() is null);f.Account=accepted.Account;f.Assets=accepted.Assets!;run=accepted.Run;
                }
                bool targetDeath=report.ActorKey!=first;bool clear=targetDeath;
                Check.Equal(clear,run.DungeonCleared);Check.Equal(clear,run.ClearedRooms.Contains((0,0)));
                Check.Equal(targetDeath?remaining-1:remaining,f.Account.Selected!.Gameplay.Quests.Active[101].Remaining[0]);
                Check.Equal(targetDeath?2:1,Progress(1));Check.Equal(targetDeath?1:0,Progress(2));Check.Equal(clear?1:0,Progress(3));
                string key=LocalDungeonCombatRules.DeathKey(run,room,checked((ushort)report.ActorKey));
                Check.Equal(f.Assets.Revision,f.Assets.Receipts[key].Revision);
                var recorded=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,run,room,checked((ushort)report.ActorKey));
                Check.Equal(clear,recorded.DungeonCleared);Check.Equal(clear,recorded.RoomCleared);
                long revision=f.Assets.Revision;byte[] committed=await MissionBytes(f);
                var replay=await combat.ExecuteAsync(report,Context(),default);Check.True(replay.Prepared is null);
                Check.Equal(revision,(await store.ReadAssetsAsync(f.Account,default)).Revision);Check.Bytes(committed,await MissionBytes(f));
            }
            var saved=f.Account;var savedAssets=f.Assets;var pass=saved.Premium.BattlePass;
            await f.Reconnect(Guid.NewGuid());var cold=await f.ColdMySqlStoreAsync();
            var restored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);var assets=await cold.ReadAssetsAsync(restored,default);
            Check.Equal(pass,restored.Premium.BattlePass);Check.Equal(remaining-1,restored.Selected!.Gameplay.Quests.Active[101].Remaining[0]);
            Check.Equal(saved.Selected!.Gameplay.Progression.Experience,restored.Selected.Gameplay.Progression.Experience);
            foreach(var report in new[]{ordinary,target})
            {
                string key=LocalDungeonCombatRules.DeathKey(run,room,checked((ushort)report.ActorKey));
                Check.True(LocalItemRules.SameReceipt(savedAssets.Receipts[key],assets.Receipts[key]));
            }
            Check.True(!run.Current(restored));string after=await f.ReadFactsAsync();byte[] passAfter=await MissionBytes(f);
            await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{await combat.ExecuteAsync(target,Context(saved,savedAssets),default);});
            // An old snapshot with no receipt for this attempted run reaches
            // prepared-write owner revalidation, rather than only replay read.
            var attempted=run with {RunId=Guid.NewGuid(),DeadActors=ImmutableHashSet<ushort>.Empty,
                ClearedRooms=ImmutableHashSet<(byte,byte)>.Empty,DungeonCleared=false,ClearElapsedMilliseconds=0,
                MonsterExperienceTotals=[0,0,0,0]};
            var retired=new CommandContext(saved.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot),saved).Add(typeof(LocalAssetsSnapshot),savedAssets).Add(typeof(LocalDungeonState),attempted)));
            await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{await combat.ExecuteAsync(ordinary,retired,default);});
            Check.Equal(after,await f.ReadFactsAsync());Check.Bytes(passAfter,await MissionBytes(f));
            int Progress(int id)=>f.Account.Premium.BattlePass.MissionState.Daily.Single(row=>row.Id==id).Progress;
        }
    }
    private static async Task<byte[]> MissionBytes(QuestCinematicTests.Fixture f)=>(byte[])(await f.ReadMySqlScalarAsync(
        "SELECT state_json FROM local_account_battle_pass WHERE account='local'"))!;
    private static Task FailMissionWrite(QuestCinematicTests.Fixture f,string name)=>f.ExecuteMySqlAsync($"""
        CREATE TRIGGER {name} BEFORE UPDATE ON local_account_battle_pass FOR EACH ROW
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='boundary rollback'
        """);
}
