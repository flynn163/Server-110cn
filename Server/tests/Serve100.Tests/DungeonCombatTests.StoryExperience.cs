using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class DungeonCombatTests
{
    private static LocalDungeonDefinition StoryMaze154()
    {
        LocalDungeonRoom Room(byte x,uint map,params LocalDungeonMonster[] monsters)=>new(x,0,map,[..monsters]);
        var start=Room(0,655927,Enumerable.Repeat(new LocalDungeonMonster(59700,5,0),7).ToArray());
        var rooms=ImmutableArray.Create(
            start,
            Room(1,655928,Enumerable.Repeat(new LocalDungeonMonster(59700,5,0),7).ToArray()),
            Room(2,655929,Enumerable.Repeat(new LocalDungeonMonster(59700,5,0),6).ToArray()),
            Room(3,655930,new LocalDungeonMonster(59763,5,3)));
        return new(154,1,3,3,0,start)
        {
            Rooms=rooms,ResourceHash=new('A',64),QuestConnections=[7917],
            SelectableDifficulties=[0,1,2],
            StoryExperience=new([100u,80u])
        };
    }
    private static LocalDungeonDropCatalog StoryDrops(LocalDungeonDefinition definition)
    {
        const string gold="[gold drop ref table]\n5 100 0";
        const string ground="""
            [drop prob count]
            1
            [drop prob]
            1 5 10000 0 0 0 0
            [basis of rarity dicision]
            1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004
            1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004
            1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004
            1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004
            [party member drop bonusrate]
            1 2 3 4 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1
            [dungeon difficulty drop bonusrate]
            1 2 3 4 5 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1
            [monster type drop bonusrate]
            1 2 3 4 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1
            [item drop ref table]
            5 0 3
            """;
        const string equipment="""
            [grade]
            5
            [rarity]
            0
            [creation rate]
            1
            [minimum level]
            1
            [equipment type]
            `[weapon]` 18
            [attach type]
            `[free]`
            [usable job]
            `[all]`
            [durability]
            45
            """;
        return LocalDungeonDropCatalog.Parse(gold,ground,
            [LocalDungeonDropCatalog.ParseEquipment(10,equipment,definition.ResourceHash)],[definition]);
    }
    private static Task StoryExperiencePreparedVariant()
    {
        var prepared=StoryMaze154();
        Check.True(prepared.MatchesPreparedVariant(prepared));
        var difficulty1=(prepared with {Difficulty=1}).ScopeStoryExperience();
        Check.Equal((byte)1,difficulty1.Difficulty);Check.True(difficulty1.StoryExperience!.BonusPercents.SequenceEqual(new uint[]{100,80}));
        Check.True(prepared.MatchesPreparedVariant(difficulty1));
        var difficulty2=(prepared with {Difficulty=2}).ScopeStoryExperience();
        Check.Equal((byte)2,difficulty2.Difficulty);Check.True(difficulty2.StoryExperience is null);
        Check.True(prepared.MatchesPreparedVariant(difficulty2));
        Check.True(!prepared.MatchesPreparedVariant(difficulty2 with {StoryExperience=new([100u,80u])}));
        Check.True(!prepared.MatchesPreparedVariant(difficulty2 with {StoryExperience=new([999u,80u])}));
        Check.True(!prepared.MatchesPreparedVariant(difficulty1 with {StoryExperience=null}));
        Check.True(!prepared.MatchesPreparedVariant(difficulty1 with {StoryExperience=new([100u,81u])}));
        Check.True(!prepared.MatchesPreparedVariant(difficulty2 with {EntryFatigueCost=0}));
        Check.True(!prepared.MatchesPreparedVariant(difficulty2 with {MazeIndex=0}));
        var drops=StoryDrops(prepared);
        var character=TownRouteCatalogTests.Character(13);
        LocalDungeonState Run(LocalDungeonDefinition definition)=>new(Guid.NewGuid(),1,character.Id,LocalDungeonPhase.Ready,2,[154],definition)
            {RunId=Guid.Parse("79177917-7917-7917-7917-791779177917"),Room=definition.Start,ActorFirst=402};
        var accepted=drops.Plan(Run(difficulty2),402,difficulty2.Start.Monsters[0],character);
        Check.True(accepted.Rewards.Any(reward=>reward.IsGold&&reward.Gold>0));
        try
        {
            drops.Plan(Run(difficulty2 with {StoryExperience=new([999u,80u])}),402,difficulty2.Start.Monsters[0],character);
            throw new InvalidOperationException("Tampered story experience must not plan ground drops");
        }
        catch(InvalidDataException error)
        {
            Check.Equal("Dungeon drop source is not a prepared run definition",error.Message);
        }
        return Task.CompletedTask;
    }
    private sealed class StoryExperienceCatalog:ILocalDungeonExperienceCatalog
    {
        public string Hash=>new('E',64);
        public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>25;
    }
    private static LocalQuestDefinition Quest7917(string monsterCode=" -1")
    {
        var quest=LocalQuestCatalog.Parse(7917,LocalGameplayRulesTests.MeetNpc.Replace("meet npc","hunt monster",StringComparison.Ordinal)
            .Replace("100\n[/int data]",$"154 -1{monsterCode} 20\n[/int data]",StringComparison.Ordinal)+"[dungeon info]\n154 -1\n[/dungeon info]\n",
            retainUnsupportedEligibility:false,isClient110:true);
        Check.Equal(LocalQuestKind.HuntMonster,quest.Kind);Check.True(quest.Client110Verified);
        Check.True(quest.DestinationDungeons.Contains(154));
        return quest;
    }
    private static Task HuntMonsterWildcardPending()
    {
        var wildcard=Quest7917();
        Check.True(wildcard.Data.SequenceEqual(new[]{154,-1,-1,20}));
        var specific=Quest7917(" 59700");
        Check.True(specific.Data.SequenceEqual(new[]{154,-1,59700,20}));
        var prepared=StoryMaze154();
        var room=prepared.Start;
        var character=TownRouteCatalogTests.Character(13) with
        {
            Gameplay=LocalGameplayProfile.Empty with
            {
                Initialized=true,
                Quests=LocalQuestState.Empty with
                {
                    Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(7917,new(wildcard.Hash,[20],ImmutableHashSet<string>.Empty))
                }
            }
        };
        var run=new LocalDungeonState(Guid.NewGuid(),1,character.Id,LocalDungeonPhase.Ready,2,[154],prepared)
            {RunId=Guid.NewGuid(),Room=room,ActorFirst=402,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        var wildCatalog=new LocalGameplayRulesTests.QuestCatalog(wildcard);
        Check.True(LocalQuestsRules.HasPendingMonsterKillInRoom(character,wildCatalog,run,room));
        Check.True(LocalQuestsRules.HasPendingRoomObjective(character,wildCatalog,run,room));
        Check.True(LocalQuestsRules.IsPendingMonsterKillTarget(character,wildCatalog,run,59700));
        Check.True(LocalQuestsRules.IsPendingMonsterKillTarget(character,wildCatalog,run,59763));
        var specificCharacter=character with
        {
            Gameplay=character.Gameplay with
            {
                Quests=character.Gameplay.Quests with
                {
                    Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(7917,new(specific.Hash,[20],ImmutableHashSet<string>.Empty))
                }
            }
        };
        var specificCatalog=new LocalGameplayRulesTests.QuestCatalog(specific);
        Check.True(LocalQuestsRules.HasPendingMonsterKillInRoom(specificCharacter,specificCatalog,run,room));
        Check.True(LocalQuestsRules.IsPendingMonsterKillTarget(specificCharacter,specificCatalog,run,59700));
        Check.True(!LocalQuestsRules.IsPendingMonsterKillTarget(specificCharacter,specificCatalog,run,59763));
        var boss=prepared.Rooms.Single(row=>row.MapId==655930);
        var bossRun=run with {Room=boss};
        Check.True(LocalQuestsRules.HasPendingMonsterKillInRoom(character,wildCatalog,bossRun,boss));
        Check.True(!LocalQuestsRules.HasPendingMonsterKillInRoom(specificCharacter,specificCatalog,bossRun,boss));
        Check.True(!LocalQuestsRules.IsPendingMonsterKillTarget(specificCharacter,specificCatalog,bossRun,59763));
        var last=character with
        {
            Gameplay=character.Gameplay with
            {
                Quests=character.Gameplay.Quests with
                {
                    Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(7917,new(wildcard.Hash,[1],ImmutableHashSet<string>.Empty))
                }
            }
        };
        Check.True(LocalQuestsRules.CompletesPendingMonsterKillInRoom(last,wildCatalog,run,room,59700));
        Check.True(!LocalQuestsRules.CompletesPendingMonsterKillInRoom(specificCharacter,specificCatalog,bossRun,boss,59763));
        return Task.CompletedTask;
    }
    private static async Task StoryExperienceDifficultyCombat(byte difficulty)
    {
        string file=Path.Combine(Program.Work,"story-exp-"+Guid.NewGuid().ToString("N")+".db");
        var store=new SqliteStateStore(file);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
            {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
        using(var write=await store.PrepareCreateAsync(account,"STORYEXP",template,1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {write.Commit();account=write.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        var quest=Quest7917();
        Check.True(quest.Data.SequenceEqual(new[]{154,-1,-1,20}));
        var quests=new LocalGameplayRulesTests.QuestCatalog(quest);
        var accepted=LocalQuestsRules.Accept(account.Selected!,assets,quest,quests);
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,accepted,assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        Check.Equal(20U,account.Selected!.Gameplay.Quests.Active[7917].Remaining[0]);
        var prepared=StoryMaze154();
        var runtime=(prepared with {Difficulty=difficulty}).ScopeStoryExperience();
        Check.Equal(difficulty,runtime.Difficulty);
        Check.Equal(difficulty<2,runtime.StoryExperience is not null);
        Check.True(prepared.MatchesPreparedVariant(runtime));
        var drops=StoryDrops(prepared);
        var combat=new LocalDungeonCombatExecutor(store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),
            new StoryExperienceCatalog(),new FoundationExecutor(),true,drops);
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected.Id,LocalDungeonPhase.Ready,2,[154],runtime)
        {
            RunId=Guid.NewGuid(),ActorFirst=402,RewardLevel=account.Selected.Level,StartedAtTimestamp=Stopwatch.GetTimestamp(),
            Room=runtime.Start,InitializedRooms=runtime.Rooms.Select(room=>(room.X,room.Y)).ToImmutableHashSet()
        };
        CommandContext Context()=>new(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalDungeonState),run)));
        async Task<LocalDungeonCombatOutcome> Kill(ushort actor)
        {
            var body=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),account.Selected!.Id);body[30]=1;
            var effect=await combat.ExecuteAsync(new LocalDungeonDeathCommand(actor,account.Selected.Id,body.ToImmutableArray()),Context(),default);
            var outcome=(LocalDungeonCombatOutcome)(effect.Prepared?.Success.Outcome??effect.Outcome!);
            Check.Equal(LocalDungeonCombatStatus.Accepted,outcome.Result);
            Check.True(outcome.Reason is null||!outcome.Reason.Contains("Dungeon drop source is not a prepared run definition",StringComparison.Ordinal));
            if(effect.Prepared is not null)
            {
                using(effect.Prepared)
                {
                    Check.True(effect.Prepared.Commit() is null);
                    account=outcome.Account;assets=outcome.Assets!;run=outcome.Run;
                }
            }
            return outcome;
        }
        uint remaining=20;
        foreach(var room in runtime.Rooms.Where(room=>room.X!=runtime.BossX||room.Y!=runtime.BossY))
        {
            run=run with {Room=room};
            ushort first=LocalDungeonNavigation.ActorBase(run);
            for(int index=0;index<room.Monsters.Length;index++)
            {
                var killed=await Kill(checked((ushort)(first+index)));
                remaining--;
                Check.Equal(remaining,account.Selected!.Gameplay.Quests.Active[7917].Remaining[0]);
                Check.True(killed.QuestChanged);Check.True(run.DeadActors.Contains(checked((ushort)(first+index))));
                Check.True(!run.GroundDrops.IsEmpty);
            }
            Check.True(run.ClearedRooms.Contains((room.X,room.Y)));Check.True(!run.DungeonCleared);
        }
        Check.Equal(0U,remaining);Check.Equal(0U,account.Selected!.Gameplay.Quests.Active[7917].Remaining[0]);
        var boss=runtime.Rooms.Single(room=>room.X==runtime.BossX&&room.Y==runtime.BossY);
        run=run with {Room=boss};
        ushort bossActor=LocalDungeonNavigation.ActorBase(run);
        var tampered=run with {Definition=runtime with {StoryExperience=new([999u,80u])}};
        if(difficulty==0)Check.True(runtime.StoryExperience is not null);
        var saved=run;run=tampered;
        var body=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(body,bossActor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),account.Selected!.Id);body[30]=1;
        var rejected=await combat.ExecuteAsync(new LocalDungeonDeathCommand(bossActor,account.Selected.Id,body.ToImmutableArray()),Context(),default);
        Check.True(rejected.Prepared is null);
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)rejected.Outcome!).Result);
        Check.Equal("Dungeon drop source is not a prepared run definition",((LocalDungeonCombatOutcome)rejected.Outcome!).Reason);
        Check.True(!run.DeadActors.Contains(bossActor));Check.True(!run.DungeonCleared);
        run=saved;
        var cleared=await Kill(bossActor);
        Check.True(run.ClearedRooms.Contains((boss.X,boss.Y)));Check.True(run.DungeonCleared);Check.True(cleared.DungeonClearCommitted);
        Check.True(run.DeadActors.Contains(bossActor));
        var durable=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.Equal(0U,durable.Selected!.Gameplay.Quests.Active[7917].Remaining[0]);
        Check.True((await store.ReadAssetsAsync(durable,default)).Receipts.Count>=21);
    }
}
