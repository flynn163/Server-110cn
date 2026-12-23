using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class WatcherLifecycleTests
{
    private sealed partial class Harness
    {
        public static Harness RetryRoom(uint dungeon)
        {
            var store=new Client110BakalRaidTests.InMemoryBakalMailStore();
            var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
            var character=new LocalCharacter(1,0,"GuideRetry",0,100,1,1,template.Stats,78,0,1100,300,0,0,template.SourceHash)
            {
                Gameplay=new([],new(0,13,0,0,156,156,LocalProgressionRules.DayKey(DateTimeOffset.UtcNow),100,80),
                    LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(LocalWatcherRules.Quest,1).Add(12177,1)},true)
                    {WatcherGauge=dungeon==LocalWatcherRules.EndGuide?LocalWatcherGaugeRules.Required:0}
            };
            var account=new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount,Guid.NewGuid(),1,
                LocalEntryPhase.TownReady,[character],character);
            var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]);
            store.Seed(account,assets);
            var h=new Harness(new QuestCinematicTests.Fixture
                {EntryStore=store,AssetsStore=store,File=string.Empty,Account=account,Assets=assets});
            if(dungeon==LocalWisdomRules.Dungeon)
            {
                var room=new LocalDungeonRoom(0,0,100,[new(1,5,0){HellPhase=1},new(2,5,3){HellPhase=3},
                    new(LocalWisdomRules.PillarMarker,5,0){HellPhase=8}]);
                h.Definition=new(dungeon,96,0,0,0,room)
                {
                    Rooms=[room],EntryTicketCount=18,EntryFatigueCost=8,RoomFatigueCost=0,ResourceHash=new('A',64),
                    DisableClearReward=true,SelectableDifficulties=[0],WisdomReward=new(LocalWisdomRules.Policy,new('D',64),999999,0,null)
                };
            }
            else h.PrepareWatcherDefinition(dungeon==LocalWatcherRules.EndGuide);
            return h;
        }
    }

    private static async Task ConfirmSpecialRetry(uint dungeon)
    {
        bool wisdom=dungeon==LocalWisdomRules.Dungeon,terminal=dungeon==LocalWatcherRules.EndGuide;
        await using var h=Harness.RetryRoom(dungeon);
        await h.Fund((h.Stone,wisdom?18u:terminal?54u:27u));
        await h.Select();
        var admitted=await h.Commit(Enter(dungeon));
        Check.True(admitted.Result==LocalDungeonStatus.EntryStarted,admitted.Reason??"Expected guide admission");
        Check.Equal(LocalDungeonStatus.Loaded,(await h.Commit(new LocalDungeonLoadedCommand())).Result);
        if(!wisdom)
        {
            Check.Equal(LocalDungeonStatus.RoomStarted,(await h.Commit(new LocalDungeonMoveCommand(1,0))).Result);
            Check.Equal(LocalDungeonStatus.Loaded,(await h.Commit(new LocalDungeonLoadedCommand())).Result);
        }
        var combat=terminal?new LocalDungeonCombatExecutor(h.Fixture.AssetsStore,new LocalGameplayRulesTests.QuestCatalog([]),
            new LocalGameplayRulesTests.ProgressionCatalog(),new CombatExperience(),new FoundationExecutor(),true,
            IntruderDrops(h.Definition,IntruderItem(false).Reward!.Template!)):h.Combat();
        async Task Kill(SessionCommand command,LocalDungeonCombatStatus expected=LocalDungeonCombatStatus.Accepted)
        {
            var outcome=(LocalDungeonCombatOutcome)await h.CommitOther(combat,command);
            Check.True(outcome.Result==expected,outcome.Reason??$"Expected {expected}, got {outcome.Result}");
        }
        ushort first=LocalDungeonNavigation.ActorBase(h.Run),player=h.Account.Selected!.Id;
        if(wisdom)
        {
            await Kill(CombatDeath(first,player));
            await Kill(CombatDeath((ushort)(first+1),player));
            await Kill(CombatDeath((ushort)(first+2),ushort.MaxValue));
        }
        else
        {
            ushort dummy=(ushort)(first+1);
            await Kill(CombatDeath(dummy,ushort.MaxValue,7),LocalDungeonCombatStatus.Deferred);
            await Kill(CombatDeath(first,player));
            await Kill(new LocalDungeonDrainCleanupCommand(h.Run.RunId,dummy));
        }
        Check.True(h.Run.DungeonCleared && h.Account.Selected!.Gameplay.Progression.Fatigue>0);
        Check.Equal(terminal?27u:0u,h.Count(h.Stone.TemplateId));
        if(terminal)Check.Equal(0,LocalWatcherGaugeRules.Read(h.Account.Selected!.Gameplay));
        var result=await SettleApply(h,CombatPlay());
        Check.Equal(LocalDungeonRechallengeStatus.EntryCostUnavailable,result.Rechallenge);
        Check.Equal(LocalDungeonSettlementStatus.ChoicePreview,(await SettleApply(h,CombatExit(0,2))).Result);
        string cleared=h.CombatMemory();
        var refused=await SettleApply(h,CombatExit(0));
        Check.Equal(LocalDungeonSettlementStatus.Rejected,refused.Result);
        Check.True(refused.Return is null && refused.StateChanges.IsEmpty);
        Check.Equal(cleared,h.CombatMemory());
        if(terminal)
        {
            var gear=h.Run.GroundDrops.Values.Single(drop=>drop.Reward.Template is not null);
            var pickups=new LocalDungeonPickupExecutor(h.Fixture.AssetsStore,new FoundationExecutor());
            var pickup=(LocalDungeonPickupOutcome)await h.CommitOther(pickups,IntruderPickupCommand(gear.ObjectKey));
            Check.True(pickup.Result==LocalDungeonPickupStatus.Accepted,pickup.Reason??"Expected preserved ground reward");
        }
        else if(!wisdom)
        {
            await h.Fund((h.Pass,1));
            Check.Equal(LocalDungeonRechallengeStatus.Allowed,(await SettleApply(h,new LocalDungeonCardSkipCommand())).Rechallenge);
        }
        byte option=wisdom?(byte)1:terminal?(byte)2:(byte)0;
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await SettleApply(h,CombatExit(option))).Result);
        Check.Equal(LocalDungeonPhase.Idle,h.Run.Phase);
        Check.Equal(LocalDungeonSettlementStatus.ExitReplay,(await SettleApply(h,CombatExit(option))).Result);
        if(option==0)Check.Equal(1u,h.Count(h.Pass.TemplateId));
    }
}
