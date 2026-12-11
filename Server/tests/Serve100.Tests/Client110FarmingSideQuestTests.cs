using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class Client110FarmingSideQuestTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        string? pvf=Environment.GetEnvironmentVariable("DNF110_PVF_PATH");
        string? profile=Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH");
        if(!string.IsNullOrWhiteSpace(pvf)&&!string.IsNullOrWhiteSpace(profile))
        {
            yield return("110CN actual Ghent12181 and LosChest12184 boss deaths preserve per-run settlement and cumulative objectives",
                ()=>ActualBossClears(pvf,profile));
            yield return("110CN actual LosChest12184 adjacent routes cover both difficulties all three Memory bosses and Mine settlement",
                ()=>ActualLosChestRoutes(pvf,profile));
            yield return("110CN actual LosChest8723 MySQL five kills of each boss settle every run and retain cumulative progress on cold read",
                ()=>ActualLosChestCumulativeQuest(pvf,profile));
        }
    }
    private sealed class Experience:ILocalDungeonExperienceCatalog
    {
        public string Hash=>new('E',64);
        public uint Reward(uint monster,uint player,uint type,decimal multiplier)=>25;
    }
    private static async Task ActualBossClears(string pvf,string profile)
    {
        using var provider=new PvfResourceProvider(pvf,profile,budgetPolicy:ResourceBudgetPolicy.Client110);
        var quests=new LocalQuestCatalog(provider);quests.Prepare([12181,12184]);
        var items=new LocalPvfItemTemplates(provider);items.Prepare([10313606]);
        var dungeons=provider.ReadIndex("dungeon",8<<20).Entries;
        var maps=provider.ReadIndex("map",8<<20).Entries;
        var monsters=provider.ReadIndex("monster",8<<20).Entries;
        Check.True(quests.Get(12181)!.Data.SequenceEqual([100000002,-1,109009964,5]));
        Check.Equal(LocalQuestKind.Seeking,quests.Get(12184)!.Kind);
        Check.True(quests.Get(12184)!.DestinationDungeons.ToHashSet().SetEquals([100000176,100000177]));
        foreach(uint id in new uint[]{100000002,100000176,100000177})
        {
            string text=provider.ReadText(dungeons[id],8<<20);
            int count=id==100000002?4:1;
            for(int maze=0;maze<count;maze++)
            {
                var definition=LocalDungeonCatalog.ParseDefinition(id,text,map=>provider.ReadDungeonMapText(maps[map],8<<20),
                    code=>monsters.ContainsKey(code),maze,true)!;
                definition=definition.SelectDifficulty(id==100000002?(byte)0:(byte)1)!;
                ushort questId=id==100000002?(ushort)12181:(ushort)12184;
                var quest=quests.Get(questId)!;
                await using var fixture=await QuestCinematicTests.Fixture.Create("farming-side-boss",catalog:quests);
                var character=fixture.Account.Selected!;
                await fixture.Save(character with {Level=100,Gameplay=character.Gameplay with {Quests=LocalQuestState.Empty with
                    {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(questId,LocalQuestsRules.InitialActive(quest)),
                        Cleared=quest.Required.SelectMany(row=>row).ToImmutableDictionary(q=>q,_=>(byte)1)}}});
                var run=new LocalDungeonState(fixture.Account.OwnerGuid,fixture.Account.Epoch,fixture.Account.Selected!.Id,
                    LocalDungeonPhase.Ready,id==100000002?183:184,[id],definition)
                    {RunId=Guid.NewGuid(),Room=definition.Start,RewardLevel=100};
                var combat=new LocalDungeonCombatExecutor(fixture.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),
                    new Experience(),new FoundationExecutor(),true,questItems:items.Get);
                CommandContext Context()=>new(fixture.Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
                    .Add(typeof(LocalAccountSnapshot),fixture.Account).Add(typeof(LocalAssetsSnapshot),fixture.Assets).Add(typeof(LocalDungeonState),run)));
                async Task Kill(LocalDungeonRoom room,ushort actor)
                {
                    run=run with {Room=room,InitializedRooms=run.InitializedRooms.Add((room.X,room.Y))};
                    var bytes=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(bytes,actor);
                    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4),fixture.Account.Selected!.Id);
                    var report=new LocalDungeonDeathCommand(actor,fixture.Account.Selected.Id,bytes.ToImmutableArray());
                    var effect=await combat.ExecuteAsync(report,Context(),default);
                    Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??"Boss combat was not prepared");
                    using(effect.Prepared!)
                    {
                        var outcome=(LocalDungeonCombatOutcome)effect.Prepared!.Success.Outcome!;
                        Check.True(effect.Prepared.Commit() is null);fixture.Account=outcome.Account;fixture.Assets=outcome.Assets!;run=outcome.Run;
                    }
                    long revision=fixture.Assets.Revision;
                    var replay=await combat.ExecuteAsync(report,Context(),default);
                    Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)replay.Outcome!).Result);
                    Check.Equal(revision,fixture.Assets.Revision);
                }
                var boss=definition.Rooms.Single(room=>room.X==definition.BossX&&room.Y==definition.BossY);
                if(id==100000177)
                {
                    // Two actual named deaths choose the third native boss; their
                    // permanent sources remain available to settlement accounting.
                    foreach(uint code in new uint[]{107002218,107002220})
                    {
                        var named=definition.Rooms.Single(room=>room.Monsters.Any(m=>m.Code==code));
                        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=named});
                        int slot=Enumerable.Range(0,named.Monsters.Length).Single(i=>named.Monsters[i].Code==code);
                        await Kill(named,checked((ushort)(first+slot)));
                    }
                    boss=LocalDungeonNavigation.PrepareMemoryLandBossRoom(run,boss);
                }
                ushort bossFirst=LocalDungeonNavigation.ActorBase(run with {Room=boss});
                int bossIndex=Enumerable.Range(0,boss.Monsters.Length).Single(i=>boss.Monsters[i] is {Type:3,Dummy:false});
                ushort bossActor=checked((ushort)(bossFirst+bossIndex));
                await Kill(boss,bossActor);
                Check.True(run.DungeonCleared,$"Dungeon{id}/maze{maze} must clear with quest{questId} still active");
                Check.True(run.ClearedRooms.Contains((boss.X,boss.Y)));
                if(id==100000002)Check.Equal(4u,fixture.Account.Selected!.Gameplay.Quests.Active[12181].Remaining.Single());
                else Check.Equal(1u,fixture.Assets.Items.Single(item=>item.Template.TemplateId==10313606).Count);
                var body=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(body,fixture.Account.Selected!.Id);
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),bossActor);
                var settlement=new LocalDungeonSettlementExecutor(fixture.Store,fixture.Store,
                    new LocalRevivalExecutor(fixture.Store,new FoundationExecutor()));
                var confirmed=await settlement.ExecuteAsync(new LocalDungeonBossConfirmationCommand(bossActor,fixture.Account.Selected.Id,body.ToImmutableArray()),Context(),default);
                Check.True(confirmed.Prepared is not null,((LocalDungeonSettlementOutcome?)confirmed.Outcome)?.Reason??"Settlement entry was not prepared");
                using(confirmed.Prepared!)
                {
                    Check.Equal(LocalDungeonSettlementStatus.Entered,((LocalDungeonSettlementOutcome)confirmed.Prepared!.Success.Outcome!).Result);
                    Check.True(confirmed.Prepared.Commit() is null);
                }
            }
        }
    }
}
