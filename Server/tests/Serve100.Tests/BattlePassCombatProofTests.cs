using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static class BattlePassCombatProofTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Battle Pass combat proof binds first generated player death and excludes untrusted sources",Proof);
        yield return("Battle Pass combat proof respects pending hunt clear gating and rejects forged clear receipts",PendingHunt);
        yield return("Battle Pass pending hunt SQLite combat rollback retry replay and cold reconnect preserve clear facts",PendingHuntTransaction);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Battle Pass combat MySQL death progress rollback replay and reconnect share one transaction",Transaction);
    }
    private sealed class Experience:ILocalDungeonExperienceCatalog
    {
        public string Hash=>new('E',64);
        public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>25;
    }
    private static Task PendingHunt()
    {
        var quest=Serve100.Infrastructure.Resources.LocalQuestCatalog.Parse(101,LocalGameplayRulesTests.MeetNpc) with
            {Kind=LocalQuestKind.HuntMonster,Data=[100000002,-1,200,2],DestinationDungeons=[100000002]};
        var quests=new LocalGameplayRulesTests.QuestCatalog(quest);
        var owner=Guid.NewGuid();
        var character=new LocalCharacter(1,0,"combat-proof",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"")
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100},
                Quests=LocalQuestState.Empty with {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(101,new(quest.Hash,[2],ImmutableHashSet<string>.Empty))}}};
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var before=new LocalAssetsSnapshot(owner,1,1,0,[]);
        var room=new LocalDungeonRoom(0,0,100000045,[new(200,100,3),new(200,100,3,false)]);
        var definition=new LocalDungeonDefinition(100000002,1,0,0,0,room){ResourceHash=new('A',64)};
        var run=new LocalDungeonState(owner,1,1,LocalDungeonPhase.Ready,0,[],definition)
            {RunId=Guid.NewGuid(),RewardLevel=100,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        ushort actor=LocalDungeonNavigation.ActorBase(run);
        var nextRun=run with {DeadActors=run.DeadActors.Add(actor)};
        Check.True(LocalDungeonCombatRules.RoomCleared(nextRun,room));
        Check.True(LocalQuestsRules.HasPendingMonsterKillInRoom(character,quests,run,room));
        Check.True(LocalQuestsRules.HasPendingMonsterKillInRoom(character,quests,nextRun,room));
        Check.True(!LocalQuestsRules.CompletesPendingMonsterKillInRoom(character,quests,run,room,200));
        var raw=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(raw,actor);BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(4),character.Id);
        var command=new LocalDungeonDeathCommand(actor,character.Id,raw.ToImmutableArray());
        string key=LocalDungeonCombatRules.DeathKey(run,room,actor);
        string input=LocalDungeonCombatRules.Input(account,run,room,actor,room.Monsters[0],command,new('B',64),0);
        var result=new LocalDungeonDeathReceiptResult(actor,0,false,false,[100000045],0,[0,0,0,0]);
        var receipt=new LocalRewardReceipt(key,input,JsonSerializer.Serialize(result));
        var next=before with {Receipts=before.Receipts.Add(key,receipt)};
        var proof=new LocalBattlePassCombatProof(run,nextRun,room,actor,quests);
        Check.True(proof.Events(account,before,next).SequenceEqual(new[]{new LocalBattlePassMissionEvent(1),new LocalBattlePassMissionEvent(2)}));
        proof.ValidateMaterialized(account,before,next with {Revision=1,Receipts=next.Receipts.SetItem(key,receipt with {Revision=1})});
        Check.True(before.Receipts.IsEmpty);Check.True(run.DeadActors.IsEmpty);Check.True(!nextRun.DungeonCleared);
        var forged=next with {Receipts=next.Receipts.SetItem(key,receipt with {Result=JsonSerializer.Serialize(result with {RoomCleared=true,DungeonCleared=true})})};
        Check.Throws<InvalidDataException>(()=>proof.Events(account,before,forged));
        var forgedRun=nextRun with {DungeonCleared=true,ClearedRooms=nextRun.ClearedRooms.Add((0,0))};
        Check.Throws<InvalidDataException>(()=>(proof with {NextRun=forgedRun}).Events(account,before,forged));
        return Task.CompletedTask;
    }
    private static async Task PendingHuntTransaction()
    {
        foreach(uint remaining in new uint[]{1,2})
        {
            var quest=Serve100.Infrastructure.Resources.LocalQuestCatalog.Parse(101,LocalGameplayRulesTests.MeetNpc) with
                {Kind=LocalQuestKind.HuntMonster,Data=[100000002,-1,200,2],DestinationDungeons=[100000002]};
            var quests=new LocalGameplayRulesTests.QuestCatalog(quest);
            await using var f=await QuestCinematicTests.Fixture.Create("pending-hunt",catalog:quests);
            var c=f.Account.Selected!;
            await f.Save(c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
                {Active=c.Gameplay.Quests.Active.Add(101,new(quest.Hash,[remaining],ImmutableHashSet<string>.Empty))}}});
            var room=new LocalDungeonRoom(0,0,100000045,[new(200,20,3)]);
            var definition=new LocalDungeonDefinition(100000002,1,0,0,0,room){ResourceHash=new('A',64)};
            var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,0,[],definition)
                {RunId=Guid.NewGuid(),RewardLevel=22,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
            ushort actor=LocalDungeonNavigation.ActorBase(run);
            var raw=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(raw,actor);BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(4),f.Account.Selected.Id);
            var command=new LocalDungeonDeathCommand(actor,f.Account.Selected.Id,raw.ToImmutableArray());
            CommandContext Context()=>new(f.Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot),f.Account).Add(typeof(LocalAssetsSnapshot),f.Assets).Add(typeof(LocalDungeonState),run)));
            var combat=new LocalDungeonCombatExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true);
            string facts=f.Facts();var initialRun=run;
            f.Sql("CREATE TRIGGER fail_pending_hunt BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(FAIL,'synthetic combat rollback'); END;");
            try
            {
                var failed=await combat.ExecuteAsync(command,Context(),default);
                Check.True(failed.Prepared is null);
                Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)failed.Outcome!).Result);
                Check.Equal(facts,f.Facts());Check.Equal(initialRun,run);
            }
            finally{f.Sql("DROP TRIGGER fail_pending_hunt;");}
            var discarded=await combat.ExecuteAsync(command,Context(),default);
            Check.True(discarded.Prepared is not null);discarded.Prepared!.Dispose();Check.Equal(facts,f.Facts());
            var accepted=await combat.ExecuteAsync(command,Context(),default);
            Check.True(accepted.Prepared is not null);
            using(accepted.Prepared!)
            {
                var result=(LocalDungeonCombatOutcome)accepted.Prepared!.Success.Outcome!;
                Check.True(accepted.Prepared.Commit() is null);f.Account=result.Account;f.Assets=result.Assets!;run=result.Run;
            }
            Check.True(run.DungeonCleared);Check.True(run.ClearedRooms.Contains((0,0)));
            Check.Equal(remaining-1,f.Account.Selected!.Gameplay.Quests.Active[101].Remaining[0]);
            string key=LocalDungeonCombatRules.DeathKey(run,room,actor);
            Check.Equal(1,f.Assets.Receipts.Count(row=>row.Key==key));
            string committed=f.Facts();var receipt=f.Assets.Receipts[key];
            var replay=await combat.ExecuteAsync(command,Context(),default);
            Check.True(replay.Prepared is null);Check.Equal(committed,f.Facts());
            Check.True(LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,run,room,actor).DungeonCleared);
            ulong experience=f.Account.Selected.Gameplay.Progression.Experience;
            await f.Reconnect(Guid.NewGuid());
            var cold=new Serve100.Infrastructure.Storage.SqliteStateStore(f.File);
            var saved=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            var assets=await cold.ReadAssetsAsync(saved,default);
            Check.Equal(remaining-1,saved.Selected!.Gameplay.Quests.Active[101].Remaining[0]);
            Check.True(LocalItemRules.SameReceipt(receipt,assets.Receipts[key]));
            Check.Equal(experience,saved.Selected.Gameplay.Progression.Experience);
            Check.True(!run.Current(saved));
            var persisted=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(assets.Receipts[key].Result)!;
            Check.True(persisted.DungeonCleared);Check.True(persisted.RoomCleared);
        }
    }
    private static async Task Transaction()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var store=await f.ColdMySqlStoreAsync();
        var now=new DateTimeOffset(2026,10,19,6,0,0,TimeSpan.FromHours(8));
        var definition=BattlePassMissionTests.Definition();
        definition=definition with {Missions=definition.Missions.SetItem(1,new(1,3,200,1,"monster",-1))
            .SetItem(2,new(2,3,200,2,"boss",-1)).SetItem(3,new(3,3,200,5,"without revival",-1))};
        store.BindBattlePassDefinition(definition,()=>now);
        var refresh=LocalBattlePassMissionRules.PlanRefresh(f.Account,f.Assets,definition,now);
        using(var write=await store.PrepareBattlePassMissionAsync(f.Account,f.Assets,refresh,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var room=new LocalDungeonRoom(0,0,100,[new(200,20,3)]);
        var dungeon=new LocalDungeonDefinition(10,1,0,0,0,room){ResourceHash=new('A',64)};
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,0,[],dungeon)
            {RunId=Guid.NewGuid(),RewardLevel=22,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        ushort actor=LocalDungeonNavigation.ActorBase(run);
        var raw=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(raw,actor);BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(4),f.Account.Selected.Id);
        var command=new LocalDungeonDeathCommand(actor,f.Account.Selected.Id,raw.ToImmutableArray());
        CommandContext Context()=>new(f.Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),f.Account).Add(typeof(LocalAssetsSnapshot),f.Assets).Add(typeof(LocalDungeonState),run)));
        var combat=new LocalDungeonCombatExecutor(store,f.Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true);
        async Task<byte[]> MissionBytes()=>(byte[])(await f.ReadMySqlScalarAsync("SELECT state_json FROM local_account_battle_pass WHERE account='local'"))!;
        var before=f.Assets;string facts=await f.ReadFactsAsync();var initialPass=f.Account.Premium.BattlePass;
        byte[] initialMission=await MissionBytes();
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER fail_combat_mission BEFORE UPDATE ON local_account_battle_pass FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='combat progress rollback'
            """);
        try
        {
            var failed=await combat.ExecuteAsync(command,Context(),default);
            var rejected=(LocalDungeonCombatOutcome)failed.Outcome!;
            Check.True(failed.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Rejected,rejected.Result);
            Check.Equal("Preparation rolled back",rejected.Reason);
            Check.Equal(facts,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(f.Account,default)));
            Check.Equal(initialPass,(await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Premium.BattlePass);
            Check.Bytes(initialMission,await MissionBytes());
            Check.True(run.DeadActors.IsEmpty);Check.True(!run.DungeonCleared);
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_combat_mission");}
        var discarded=await combat.ExecuteAsync(command,Context(),default);Check.True(discarded.Prepared is not null);discarded.Prepared!.Dispose();
        Check.Equal(facts,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(f.Account,default)));
        Check.Bytes(initialMission,await MissionBytes());
        var effect=await combat.ExecuteAsync(command,Context(),default);Check.True(effect.Prepared is not null);
        using(effect.Prepared!)
        {
            var accepted=(LocalDungeonCombatOutcome)effect.Prepared!.Success.Outcome!;
            Check.True(effect.Prepared.Commit() is null);f.Account=accepted.Account;f.Assets=accepted.Assets!;run=accepted.Run;
            Check.Equal(25U,accepted.ExperienceAward);
        }
        Check.True(run.DungeonCleared);Check.True(run.DeadActors.Contains(actor));
        foreach(int id in new[]{1,2,3})
        {
            var initial=initialPass.MissionState.Daily.Single(row=>row.Id==id);
            Check.Equal(initial with {Progress=1},f.Account.Premium.BattlePass.MissionState.Daily.Single(row=>row.Id==id));
        }
        string key=LocalDungeonCombatRules.DeathKey(run,room,actor);Check.Equal(f.Assets.Revision,f.Assets.Receipts[key].Revision);
        var receipt=f.Assets.Receipts[key];byte[] savedMission=await MissionBytes();
        Check.True(!initialMission.AsSpan().SequenceEqual(savedMission));
        Check.True(LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,run,room,actor).DungeonCleared);
        var saved=f.Account.Premium.BattlePass;long revision=f.Assets.Revision;ulong experience=f.Account.Selected!.Gameplay.Progression.Experience;
        var replay=await combat.ExecuteAsync(command,Context(),default);Check.True(replay.Prepared is null);
        Check.Equal(revision,(await store.ReadAssetsAsync(f.Account,default)).Revision);Check.Bytes(savedMission,await MissionBytes());
        await f.Reconnect(Guid.NewGuid());Check.Equal(saved,f.Account.Premium.BattlePass);
        var cold=await f.ColdMySqlStoreAsync();
        var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var assets=await cold.ReadAssetsAsync(account,default);
        Check.Equal(saved,account.Premium.BattlePass);Check.Equal(experience,account.Selected!.Gameplay.Progression.Experience);
        Check.Equal(revision,assets.Revision);Check.Equal(1,assets.Receipts.Count(row=>row.Key==key));
        Check.True(LocalItemRules.SameReceipt(receipt,assets.Receipts[key]));Check.Bytes(savedMission,await MissionBytes());
    }
    private static Task Proof()
    {
        var owner=Guid.NewGuid();var c=new LocalCharacter(1,0,"battlepass-combat",0,20,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"")
        {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100}}};
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[c],c);
        var before=new LocalAssetsSnapshot(owner,1,1,0,[]);
        var room=new LocalDungeonRoom(0,0,100,[new(200,20,3)]);
        var definition=new LocalDungeonDefinition(10,1,0,0,0,room){ResourceHash=new string('A',64)};
        var run=new LocalDungeonState(owner,1,1,LocalDungeonPhase.Ready,0,[],definition)
        {RunId=Guid.NewGuid(),RewardLevel=20,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        ushort actor=LocalDungeonNavigation.ActorBase(run);
        var nextRun=run with {DeadActors=run.DeadActors.Add(actor),ClearedRooms=run.ClearedRooms.Add((0,0)),DungeonCleared=true,ClearElapsedMilliseconds=500};
        var raw=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(raw,actor);BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(4),c.Id);
        var command=new LocalDungeonDeathCommand(actor,c.Id,raw.ToImmutableArray());
        string key=LocalDungeonCombatRules.DeathKey(run,room,actor);
        string input=LocalDungeonCombatRules.Input(account,run,room,actor,room.Monsters[0],command,new string('B',64),0);
        string result=JsonSerializer.Serialize(new LocalDungeonDeathReceiptResult(actor,0,true,true,[100],500,[0,0,0,0]));
        var receipt=new LocalRewardReceipt(key,input,result);
        var next=before with {Receipts=before.Receipts.Add(key,receipt)};
        var proof=new LocalBattlePassCombatProof(run,nextRun,room,actor,new LocalGameplayRulesTests.QuestCatalog());
        Check.True(proof.Events(account,before,next).SequenceEqual(new[]{new LocalBattlePassMissionEvent(1),new LocalBattlePassMissionEvent(2),new LocalBattlePassMissionEvent(5)}));
        var materialized=next with {Revision=1,Receipts=next.Receipts.SetItem(key,receipt with {Revision=1})};
        proof.ValidateMaterialized(account,before,materialized);
        Check.Throws<InvalidDataException>(()=>proof.ValidateMaterialized(account,before,next));
        string revived=$"revive:{run.RunId:N}:1";
        var afterRevive=before with {Receipts=before.Receipts.Add(revived,new(revived,"existing","coin:-1;hp/mp:maximum",1))};
        Check.True(proof.Events(account,afterRevive,next with {Receipts=next.Receipts.Add(revived,afterRevive.Receipts[revived])})
            .SequenceEqual(new[]{new LocalBattlePassMissionEvent(1),new LocalBattlePassMissionEvent(2)}));
        Check.Throws<InvalidDataException>(()=>proof.Events(account,materialized,next));
        Check.Throws<InvalidDataException>(()=>(proof with {BeforeRun=run with {DeadActors=run.DeadActors.Add(actor)}}).Events(account,before,next));
        Check.Throws<InvalidDataException>(()=>(proof with {Actor=(ushort)(actor+1)}).Events(account,before,next));
        Check.Throws<InvalidDataException>(()=>(proof with {BeforeRun=run with {RunId=Guid.NewGuid()}}).Events(account,before,next));
        var parsed=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(input)!;
        void Reject(LocalDungeonDeathReceiptInput changed)
        {
            var altered=next with {Receipts=next.Receipts.SetItem(key,receipt with {Input=JsonSerializer.Serialize(changed)})};
            Check.Throws<InvalidDataException>(()=>proof.Events(account,before,altered));
        }
        Reject(parsed with {Source=LocalDungeonCombatRules.GmSource,Version=LocalDungeonCombatRules.GmVersion,Class=0,Opcode=0});
        Reject(parsed with {Version=LocalDungeonCombatRules.BossCleanupVersion,CleanupBossActor=(ushort)(actor+1)});
        Reject(parsed with {Version=LocalDungeonCombatRules.UnattributedVersion});
        Reject(parsed with {Version=LocalDungeonCombatRules.CompanionVersion,CompanionActor=(ushort)(actor+1)});
        Reject(parsed with {Dummy=true});Reject(parsed with {AiScriptIndex=1});Reject(parsed with {Code=999});
        var notCleared=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(result)! with {DungeonCleared=false};
        Check.Throws<InvalidDataException>(()=>proof.Events(account,before,next with {Receipts=next.Receipts.SetItem(key,receipt with {Result=JsonSerializer.Serialize(notCleared)})}));
        Check.True(proof.Events(account,before,next).All(fact=>fact.EventType is not (0 or 6)));
        var ordinaryRoom=room with {Monsters=[new(201,20,0)]};
        var clearedRun=run with {Definition=definition with {Start=ordinaryRoom},Room=ordinaryRoom,DungeonCleared=true,
            ClearedRooms=run.ClearedRooms.Add((0,0)),ClearElapsedMilliseconds=500};
        var ordinaryInput=LocalDungeonCombatRules.Input(account,clearedRun,ordinaryRoom,actor,ordinaryRoom.Monsters[0],command,new string('B',64),0);
        var ordinaryResult=JsonSerializer.Serialize(new LocalDungeonDeathReceiptResult(actor,0,false,false,[100],500,[0,0,0,0]));
        var ordinaryNext=next with {Receipts=next.Receipts.SetItem(key,new(key,ordinaryInput,ordinaryResult))};
        var postClearProof=new LocalBattlePassCombatProof(clearedRun,clearedRun with {DeadActors=clearedRun.DeadActors.Add(actor)},ordinaryRoom,actor,new LocalGameplayRulesTests.QuestCatalog());
        Check.True(postClearProof.Events(account,before,ordinaryNext).SequenceEqual(new[]{new LocalBattlePassMissionEvent(1)}));
        return Task.CompletedTask;
    }
}
