using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{

    private static Task MixedStoryLateBossRules()
    {
        var room=new LocalDungeonRoom(0,0,292106830,[new(109010748,1,3,false){Dummy=true},new(109010994,1,0,true)])
            {CinematicLayer=new(0,0,100000294,[new(109010976,1,0,true),new(109010748,1,0,true)])};
        var definition=new LocalDungeonDefinition(291100432,1,0,0,0,room)
            {ResourceHash=new('A',64),Client110RelaxedStory=true};
        var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,2,[definition.Id],definition,123)
            {RunId=Guid.NewGuid(),Room=room,TransitionMode=2,
                InitializedLayers=ImmutableHashSet.Create((room.X,room.Y)),
                InitializedRooms=ImmutableHashSet.Create((room.X,room.Y))};
        ushort boss=LocalDungeonNavigation.ActorBase(run),mob=checked((ushort)(boss+1));
        var early=run with {DeadActors=run.DeadActors.Add(mob),ClearedRooms=run.ClearedRooms.Add((room.X,room.Y))};
        var next=early with {DeadActors=early.DeadActors.Add(boss)};
        Check.Equal<ushort?>(boss,LocalDungeonCombatRules.MixedStoryTerminalActor(run,room));
        Check.True(LocalDungeonCombatRules.IsDungeonClearedAfterRoomClear(early,next,room,false,false));
        Check.True(!LocalDungeonCombatRules.IsDungeonClearedAfterRoomClear(early,early,room,false,false));
        Check.True(!LocalDungeonCombatRules.IsDungeonClearedAfterRoomClear(run,next,room,false,false));
        Check.True(!LocalDungeonCombatRules.IsDungeonClearedAfterRoomClear(early,next,room,false,true));
        Check.True(!LocalDungeonCombatRules.IsDungeonClearedAfterRoomClear(early with {DungeonCleared=true},next,room,false,false));
        Check.True(!LocalDungeonCombatRules.IsDungeonClearedAfterRoomClear(early with {Definition=definition with {Client110RelaxedStory=false}},next,room,false,false));
        Check.Equal<ushort?>(boss,LocalDungeonSettlementRules.ScriptedSettlementActor(next with {DungeonCleared=true}));
        return Task.CompletedTask;
    }

    private static async Task MixedStoryLateBoss()
    {
        var room=new LocalDungeonRoom(0,0,292106830,[new(109010748,1,3,false){Dummy=true},new(109010994,1,0,true)])
            {CinematicLayer=new(0,0,100000294,[new(109010976,1,0,true),new(109010748,1,0,true)])};
        foreach(bool bossFirst in new[]{false,true})
        {
            await using var f=await Seed(bossFirst?"mixed-story-boss-first":"mixed-story-boss-last",room,dungeonId:291100432);
            f.Run=f.Run with {Definition=f.Run.Definition! with {Client110RelaxedStory=true}};
            ushort boss=LocalDungeonNavigation.ActorBase(f.Run),mob=checked((ushort)(boss+1));
            Check.Equal<ushort?>(boss,LocalDungeonCombatRules.MixedStoryTerminalActor(f.Run,room));
            if(bossFirst)f.Run=f.Run with {TransitionMode=2,InitializedLayers=ImmutableHashSet.Create((room.X,room.Y))};
            await Kill(f,bossFirst?boss:mob);
            Check.True(!f.Run.DungeonCleared,"One kill is not a completed mixed room");
            if(!bossFirst)
            {
                Check.True(f.Run.ClearedRooms.Contains((0,0)));
                Check.True(LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run) is null);
                var after=f.Run with {DeadActors=f.Run.DeadActors.Add(boss)};
                var ordinary=f.Run with {Definition=f.Run.Definition! with {Client110RelaxedStory=false}};
                Check.True(!LocalDungeonCombatRules.IsDungeonClearedAfterRoomClear(ordinary,after,room,false,false));
                var otherRoom=f.Run with {Definition=f.Run.Definition! with {BossX=1}};
                Check.True(!LocalDungeonCombatRules.IsDungeonClearedAfterRoomClear(otherRoom,after,room,false,false));
                Check.True(!LocalDungeonCombatRules.IsDungeonClearedAfterRoomClear(f.Run,f.Run,room,false,false));
            }
            f.Run=f.Run with {TransitionMode=2,InitializedLayers=ImmutableHashSet.Create((room.X,room.Y))};
            if(bossFirst)await Kill(f,mob);
            else
            {
                var effect=await Combat(f,UnattributedReport(boss,7));
                Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??"Expected terminal removal");
                f.Apply(effect);
            }
            Check.True(f.Run.DungeonCleared,"Both kill orders must produce a clear");
            Check.Equal<ushort?>(boss,LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run));
            Check.True(!LocalDungeonCombatRules.IsDungeonClearedAfterRoomClear(f.Run,f.Run,room,false,false),"Clear cannot repeat");
            var owner=f.Account.Selected!.Id;
            Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Confirmation(boss,owner))).Result);
            Check.Equal(LocalDungeonSettlementStatus.EntryReplay,(await Execute(f,Confirmation(boss,owner))).Result);
            Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
            Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Execute(f,Play())).Result);
            var cold=await f.Store.ReadAssetsAsync(f.Account,default);
            ushort finishingActor=bossFirst?mob:boss;
            var finished=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,cold,f.Run,room,finishingActor);
            Check.True(finished.DungeonCleared && finished.RoomCleared,"A committed final death must preserve the previously cleared room on cold read");
            if(!bossFirst)Check.Equal(0UL,finished.ExperienceAward);
            Check.True(cold.Receipts.ContainsKey(LocalDungeonSettlementRules.EntryKey(f.Run)));
            Check.True(cold.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(f.Run)));
        }
    }
}