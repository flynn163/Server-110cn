using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task ChaosGateLayeredEnding(string pvf,string profile)
    {
        using var resources=new PvfResourceProvider(pvf,profile,budgetPolicy:ResourceBudgetPolicy.Client110);
        var dungeons=resources.ReadIndex("dungeon",1<<20).Entries;
        var maps=resources.ReadIndex("map",1<<20).Entries;
        var monsters=resources.ReadIndex("monster",1<<20).Entries;
        var aics=resources.ReadIndex("aicharacter",1<<20).Entries;
        const uint dungeon=100000623;
        var raw=LocalDungeonCatalog.ParseDefinition(dungeon,resources.ReadText(dungeons[dungeon],1<<20),
            id=>resources.ReadDungeonMapText(maps[id],1<<20),id=>monsters.ContainsKey(id),0,true,
            id=>aics.ContainsKey(id),new LocalMonsterObjectTypes(resources,monsters).Lookup,optionalRank:true,isClient110:true)!;
        var rejected=LocalDungeonCinematicBindings.BindEndingSource(raw,(path,map)=>
            path.EndsWith("Q12391_100008494.act",StringComparison.Ordinal)?"changed":
            map?resources.ReadDungeonMapText(path,1<<20):resources.ReadText(path,1<<20));
        Check.Equal(raw.ResourceHash,rejected.ResourceHash);
        var definition=new LocalDungeonCinematicBindings(resources).Bind(raw);
        var basis=definition.Rooms.Single(room=>room is {X:3,Y:4,MapId:100002318});
        var fight=basis.CinematicLayer!;
        Check.Equal(100008494U,fight.MapId);
        Check.Equal(100002319U,basis.ExtraCinematicLayers.Single().MapId);
        Check.Equal(9,fight.Monsters.Length);
        Check.Equal(109012412U,fight.Monsters.Single(m=>m.BlocksRoom).Code);
        Check.True(fight.MapAliases.SetEquals([100002319U]));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var quest=quests.Get(12391)!;
        foreach(bool lateConfirm in new[]{false,true})
        {
            var catalog=new LocalGameplayRulesTests.QuestCatalog(quest.Required.SelectMany(row=>row).Distinct()
                .Select(id=>quests.Get(id)!).Append(quest).ToArray());
            var target=quest.Targets.FirstOrDefault();
            await using var f=await Seed("chaos-gate",basis,quests:new LocalGameplayRulesTests.QuestCatalog(quest),
                dungeonId:dungeon,job:(byte)Math.Max(0,target?.Job??quest.Job));
            f.Quests=catalog;
            var selected=f.Account.Selected! with {Level=100,Gameplay=f.Account.Selected!.Gameplay with
            {Progression=f.Account.Selected.Gameplay.Progression with {GrowType=(byte)(Math.Max(0,target?.Grow??quest.Grow)|Math.Max(0,target?.Awakening??quest.GrowNumber)<<4)},
                Quests=f.Account.Selected.Gameplay.Quests with {Cleared=quest.Required.SelectMany(row=>row).Distinct().ToImmutableDictionary(id=>id,_=>(byte)1)}}};
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,selected,f.Assets,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            f.Run=f.Run with {Definition=definition,Room=basis,Gate=162,RewardLevel=100,InCinematicLayer=true,TransitionMode=1,
                Visited=[(basis.X,basis.Y)],InitializedRooms=[(basis.X,basis.Y)],InitializedLayers=[(basis.X,basis.Y)]};
            ushort first=LocalDungeonNavigation.ActorBase(f.Run with {Room=fight});
            ushort boss=checked((ushort)(first+4));
            Check.True(!LocalDungeonCombatRules.RoomCleared(f.Run,fight));
            Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[quest.Id].Remaining[0]);
            if(!lateConfirm)
                Check.Equal(LocalDungeonSettlementStatus.PendingConfirmation,(await Execute(f,Confirmation(boss,f.Account.Selected.Id))).Result);
            await Kill(f,boss);
            Check.True(f.Run.DungeonCleared);
            Check.True(!f.Run.DeadActors.Contains((ushort)(first+3))&&!f.Run.DeadActors.Contains((ushort)(first+5)));
            Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[quest.Id].Remaining[0]);
            LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected,f.Assets,quest,catalog,f.Run,f.Account);
            if(lateConfirm)
            {
                var navigation=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),f.Store,catalog,true);
                var moved=(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(new LocalDungeonMoveCommand(basis.X,basis.Y)
                    {Layer=true,Sequence=72},f.Context,default)).Outcome!;
                Check.Equal(LocalDungeonStatus.RoomStarted,moved.Result);
                var loaded=(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(new LocalDungeonLoadedCommand(),f.Context,default)).Outcome!;
                Check.Equal(LocalDungeonStatus.Loaded,loaded.Result);
                Check.Equal((byte)1,f.Run.CinematicLayerIndex);
            }
            var confirm=Confirmation(boss,f.Account.Selected.Id);
            var settlement=await Execute(f,lateConfirm?confirm:new LocalDungeonTryConfirmPendingCommand());
            Check.True(settlement.Result==LocalDungeonSettlementStatus.Entered,settlement.Reason??"Expected regular settlement entry");
            long revision=f.Assets.Revision;
            Check.Equal(LocalDungeonSettlementStatus.EntryReplay,(await Execute(f,confirm)).Result);
            Check.Equal(revision,f.Assets.Revision);
            var cold=await f.ColdStoreAsync();
            f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            f.Assets=await cold.ReadAssetsAsync(f.Account,default);
            Check.True(f.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.EntryKey(f.Run)));
            Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[quest.Id].Remaining[0]);
        }
    }
}
