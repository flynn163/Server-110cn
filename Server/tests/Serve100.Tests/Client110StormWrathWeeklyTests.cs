using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

public static class Client110StormWrathWeeklyTests
{
    private static readonly DateTimeOffset Reset=new(2026,12,3,6,0,0,TimeSpan.FromHours(8));
    private const uint Normal=100003221u;
    private const uint Hero=100003294u;
    private static readonly string Hash=new('A',64);

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("110CN weekly Storm's Wrath binds ten distinct characters in the persisted account and resets Thursday 06:00",
            AccountBindingAndReset);
        yield return ("110CN weekly Storm's Wrath retries without fatigue and closes all modes on a jointly committed dungeon death",
            RetryAndJointClear);
        yield return ("110CN weekly Storm's Wrath appends PVF special clear card materials while preserving gold",
            SpecialClearCardRewards);
        yield return ("110CN weekly Storm's Wrath applies party binding and clear to every member only after the shared commit",
            PartyTransactions);
    }

    private static Task AccountBindingAndReset()
    {
        LocalAdventureState adventure=LocalAdventureState.Empty;
        for(ushort id=1;id<=10;id++)
        {
            var (account,assets)=Fixture(id,adventure);
            var (week,cost)=LocalStormWrathWeeklyRules.Admission(account,Reset.AddTicks(-1));
            Check.Equal(20261126L,week);
            Check.Equal((ushort)30,cost);
            var run=Run(account,Normal,week);
            var plan=LocalStormWrathWeeklyRules.Attach(assets,run);
            var proposed=LocalAssetsRules.ProposedGameplayAccount(account,assets,account.Selected!,plan);
            adventure=JsonSerializer.Deserialize<LocalAdventureState>(JsonSerializer.Serialize(proposed.Adventure))!;
            Check.True(adventure.Same(proposed.Adventure));
            Check.Equal((int)id,adventure.StormWrathWeek!.Bound.Length);
        }

        var (eleventh,remaining)=Fixture(11,adventure);
        Check.Throws<InvalidDataException>(()=>LocalStormWrathWeeklyRules.Admission(eleventh,Reset.AddTicks(-1)));
        var (newWeek,newCost)=LocalStormWrathWeeklyRules.Admission(eleventh,Reset);
        Check.Equal(20261203L,newWeek);
        Check.Equal((ushort)30,newCost);
        var newBind=LocalStormWrathWeeklyRules.Attach(remaining,Run(eleventh,Hero,newWeek));
        var newAccount=LocalAssetsRules.ProposedGameplayAccount(eleventh,remaining,eleventh.Selected!,newBind);
        Check.True(newAccount.Adventure.StormWrathWeek!.Bound.SequenceEqual(new ushort[]{11}));
        Check.True(newAccount.Adventure.StormWrathWeek.Cleared.IsEmpty);
        return Task.CompletedTask;
    }

    private static Task RetryAndJointClear()
    {
        var (account,assets)=Fixture(99,LocalAdventureState.Empty);
        var (week,cost)=LocalStormWrathWeeklyRules.Admission(account,Reset);
        var binding=LocalStormWrathWeeklyRules.Attach(assets,Run(account,Normal,week));
        var progress=LocalProgressionRules.ChargeFatigue(account.Selected!.Gameplay.Progression,Reset,true,cost:cost);
        var player=account.Selected with {Gameplay=account.Selected.Gameplay with {Progression=progress}};
        var bound=LocalAssetsRules.ProposedGameplayAccount(account,assets,player,binding);
        var stored=Materialize(assets,binding);
        Check.Equal((ushort)0,bound.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal((ushort)0,LocalStormWrathWeeklyRules.Admission(bound,Reset).Cost);
        Check.True(!LocalStormWrathWeeklyRules.Claimed(stored,Reset));

        var second=Run(bound,Hero,week);
        LocalStormWrathWeeklyRules.RequireAdmission(bound,second);
        var checkpoint=LocalDungeonCheckpoint.Capture(bound.Selected!,second).Gameplay.DungeonCheckpoint!;
        Check.True(!checkpoint.IsLegacyStormWrath());
        var oldRun=System.Text.Json.Nodes.JsonNode.Parse(checkpoint.RunJson)!.AsObject();
        Check.True(oldRun.Remove(nameof(LocalDungeonState.StormWrathWeek)));
        var legacy=checkpoint with {RunJson=oldRun.ToJsonString()};
        Check.True(legacy.IsLegacyStormWrath());
        Check.Throws<InvalidDataException>(()=>legacy.Restore(bound,new WeeklyCatalog(Hero)));
        string deathKey=LocalDungeonCombatRules.DeathKey(second,second.Definition!.Start,402);
        var onlyMarker=LocalStormWrathWeeklyRules.Attach(stored,second,deathKey);
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ProposedGameplayAccount(bound,stored,bound.Selected,onlyMarker));

        var deathInput=new LocalDungeonDeathReceiptInput(LocalDungeonCombatRules.Source,LocalDungeonCombatRules.Version,
            account.Account,bound.OwnerGuid,bound.Epoch,bound.Selected.Id,second.RunId,Hero,0,0,0,1,[1],402,1,110,3,true,Hash,1,110,Hash,0,1,39,"");
        var death=new LocalDungeonDeathReceiptResult(402,0,true,true,[1],1,[0,0,0,0]);
        var deathPlan=LocalReceiptChanges.Add(stored,new(deathKey,JsonSerializer.Serialize(deathInput),JsonSerializer.Serialize(death)));
        var combined=LocalStormWrathWeeklyRules.Attach(deathPlan,second,deathKey);
        var closed=LocalAssetsRules.ProposedGameplayAccount(bound,stored,bound.Selected,combined);
        var committed=Materialize(stored,combined);
        Check.True(LocalStormWrathWeeklyRules.Claimed(committed,Reset));
        Check.True(closed.Adventure.StormWrathWeek!.Cleared.Contains(bound.Selected.Id));
        Check.Throws<InvalidDataException>(()=>LocalStormWrathWeeklyRules.Admission(closed,Reset));
        Check.Equal((ushort)30,LocalStormWrathWeeklyRules.Admission(closed,Reset.AddDays(7)).Cost);
        Check.True(!LocalStormWrathWeeklyRules.Claimed(committed,Reset.AddDays(7)));
        return Task.CompletedTask;
    }

    private static Task SpecialClearCardRewards()
    {
        var templates=new StormWrathTestItemTemplates();
        var planner=new Client110AdvancedClearCardPlanner(templates,null,clock:()=>Reset);
        var (account,_)=Fixture(99,LocalAdventureState.Empty);

        // 普通难度 (100003221): 保留原有金币 + 追加 10333178 (1~3) & 10333179 (1~3)
        var normalRun=Run(account,Normal,20261203L);
        var baseFree=new LocalDungeonCardRewardPlan("PVFFreeCard/v1",Hash,Gold:8888u,Items:[]);
        var normalMerged=planner.AppendStormWrathSpecialReward(normalRun,account.Selected!,baseFree);
        Check.True(normalMerged is not null);
        Check.Equal(8888u,normalMerged!.Gold);
        Check.Equal(2,normalMerged.Items.Length);
        Check.Equal(Client110AdvancedClearCardPlanner.StormWrathDarkEyeStorageId,normalMerged.Items[0].Template.TemplateId);
        Check.True(normalMerged.Items[0].StackCount is >=1u and <=3u);
        Check.Equal(Client110AdvancedClearCardPlanner.StormWrathEfficientDarkEyeStorageId,normalMerged.Items[1].Template.TemplateId);
        Check.True(normalMerged.Items[1].StackCount is >=1u and <=3u);

        // 勇士难度 (100003294): existing=null 兜底 ZeroGoldFreePolicy + 7~10 个
        var heroRun=Run(account,Hero,20261203L);
        var heroMerged=planner.AppendStormWrathSpecialReward(heroRun,account.Selected!,null);
        Check.True(heroMerged is not null);
        Check.Equal(LocalDungeonSettlementRules.ZeroGoldFreePolicy,heroMerged!.Policy);
        Check.Equal(0u,heroMerged.Gold);
        Check.Equal(2,heroMerged.Items.Length);
        Check.Equal(Client110AdvancedClearCardPlanner.StormWrathDarkEyeStorageId,heroMerged.Items[0].Template.TemplateId);
        Check.True(heroMerged.Items[0].StackCount is >=7u and <=10u);
        Check.Equal(Client110AdvancedClearCardPlanner.StormWrathEfficientDarkEyeStorageId,heroMerged.Items[1].Template.TemplateId);
        Check.True(heroMerged.Items[1].StackCount is >=7u and <=10u);
        return Task.CompletedTask;
    }

    private sealed class StormWrathTestItemTemplates : ILocalItemTemplates
    {
        private readonly ImmutableDictionary<uint,LocalItemTemplate> _map=ImmutableDictionary<uint,LocalItemTemplate>.Empty
            .Add(Client110AdvancedClearCardPlanner.StormWrathDarkEyeStorageId,
                new LocalItemTemplate(Client110AdvancedClearCardPlanner.StormWrathDarkEyeStorageId,
                    LocalItemKind.Stackable,105,152,ushort.MaxValue,1000,0,1,ushort.MaxValue,Client110StormWrathWeeklyTests.Hash))
            .Add(Client110AdvancedClearCardPlanner.StormWrathEfficientDarkEyeStorageId,
                new LocalItemTemplate(Client110AdvancedClearCardPlanner.StormWrathEfficientDarkEyeStorageId,
                    LocalItemKind.Stackable,105,152,ushort.MaxValue,1000,0,1,ushort.MaxValue,Client110StormWrathWeeklyTests.Hash));

        public string Hash=>Client110StormWrathWeeklyTests.Hash;
        public LocalItemTemplate? Get(uint id)=>_map.TryGetValue(id,out var tpl)?tpl:null;
    }

    private static async Task PartyTransactions()
    {
        await using var fixture=await LocalPartyDungeonCoordinatorTests.Fixture.Create(2);
        var towns=new LocalPartyDungeonCoordinatorTests.Towns();
        var quests=new LocalGuildPartyDungeonTests.Quests();
        var catalog=new WeeklyCatalog();
        foreach(var player in fixture.Players)
            await player.Change(character=>character with {Level=110},fixture.Store);
        ICommandExecutor Planner(ILocalAssetsStore store,ILocalGuildDungeonStore guild)
        {
            var dungeon=new LocalDungeonExecutor(fixture.Store,towns,catalog,new FoundationExecutor(),store,quests,true);
            return new LocalDungeonCombatExecutor(store,quests,new WeeklyProgression(),
                new LocalGuildPartyDungeonTests.Experience(),dungeon,true,new LocalGuildPartyDungeonTests.Drops(),
                enableServerQuestDropRolls:false,nativeDropOnly:true);
        }

        var coordinator=new LocalPartyDungeonCoordinator(fixture.World,fixture.Store,fixture.Store,fixture.Store,towns,catalog,quests,
            peerReady:_=>true,guildEventPlannerFactory:Planner);
        async Task Call(LocalPartyIdentity actor,SessionCommand command)
        {
            var reply=await coordinator.ExecuteAsync(actor,command);
            Check.True(reply.Accepted,reply.Reason??reply.Status);
        }

        await Call(fixture.Leader,new LocalDungeonSelectCommand(Normal));
        var enter=new LocalDungeonEnterCommand(Normal,true,0);
        var rollback=new LocalEntryPersistenceException("StormWrathRollback",new IOException("simulated rollback"));
        fixture.Store.CommitError=rollback;
        Check.True(!(await coordinator.ExecuteAsync(fixture.Leader,enter)).Accepted);
        Check.True(fixture.Players.All(player=>player.Account.Adventure.StormWrathWeek is null
            &&player.Account.Selected!.Gameplay.Progression.Fatigue==156));
        fixture.Store.CommitError=null;
        await Call(fixture.Leader,enter);
        var admitted=coordinator.For(fixture.Leader)!.Run;
        Check.True(fixture.Players.All(player=>player.Account.Adventure.StormWrathWeek is {} state
            &&state.Week==admitted.StormWrathWeek&&state.Bound.SequenceEqual(new[]{player.Account.Selected!.Id})
            &&player.Account.Selected.Gameplay.Progression.Fatigue==126));
        foreach(var player in fixture.Players)await Call(player.Identity,new LocalDungeonLoadedCommand());

        var now=DateTimeOffset.UtcNow;
        var death=LocalGuildPartyDungeonTests.Death(admitted.ActorFirst,fixture.Leader.Character);
        fixture.Store.CommitError=rollback;
        Check.True(!(await coordinator.ExecuteAsync(fixture.Leader,death)).Accepted);
        Check.True(fixture.Players.All(player=>player.Account.Adventure.StormWrathWeek!.Cleared.IsEmpty
            &&!LocalStormWrathWeeklyRules.Claimed(fixture.Store.Accounts[player.Account.Account].Assets,now)));
        fixture.Store.CommitError=null;
        await Call(fixture.Leader,death);
        Check.True(fixture.Players.All(player=>player.Account.Adventure.StormWrathWeek!.Cleared.Contains(player.Account.Selected!.Id)
            &&LocalStormWrathWeeklyRules.Claimed(fixture.Store.Accounts[player.Account.Account].Assets,now)));
    }

    private sealed class WeeklyProgression : ILocalProgressionCatalog
    {
        public byte EffectiveMaxLevel=>110;
        public long ThresholdForNext(byte level)=>long.MaxValue;
        public ushort SkillPointsAtLevel(byte level)=>0;
        public LocalCharacterStats Growth(byte job,byte level,byte growType,LocalCharacterStats saved)=>saved;
    }

    private sealed class WeeklyCatalog(uint dungeonId=Normal) : ILocalDungeonCatalog
    {
        private static readonly LocalDungeonRoom Room=new(0,0,101,[new(201,100,3,true)]);
        private readonly LocalDungeonDefinition _dungeon=new(dungeonId,110,0,0,0,Room)
            {EntryFatigueCost=30,RoomFatigueCost=0,ResourceHash=Hash,Rooms=[Room]};
        public ImmutableArray<uint> Available(int gate,byte level)=>level>=110?[dungeonId]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>id==dungeonId&&level>=110?_dungeon:null;
    }

    private static LocalAssetsSnapshot Materialize(LocalAssetsSnapshot before,LocalAssetsSnapshot plan)
        =>LocalReceiptChanges.MapNewReceipts(before,plan,receipt=>receipt with {Revision=before.Revision+1}) with {Revision=before.Revision+1};

    private static LocalDungeonState Run(LocalAccountSnapshot account,uint dungeon,long week)
    {
        var definition=new WeeklyCatalog(dungeon).Get(340,dungeon,110)!;
        return new(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Loading,340,[dungeon],definition)
            {RunId=Guid.NewGuid(),Room=definition.Start,StormWrathWeek=week};
    }

    private static (LocalAccountSnapshot,LocalAssetsSnapshot) Fixture(ushort id,LocalAdventureState adventure)
    {
        var owner=Guid.NewGuid();
        var stats=new LocalCharacterStats(ImmutableDictionary<string,long>.Empty);
        var progress=new LocalProgressionState(0,0,0,1,30,156,20261203,100,100);
        var quests=new LocalQuestState(ImmutableDictionary<ushort,LocalActiveQuest>.Empty,ImmutableDictionary<ushort,byte>.Empty);
        var player=new LocalCharacter(id,0,"Tester",0,110,1700000000,1,stats,0,0,0,0,0,0,Hash)
            {Gameplay=new LocalGameplayProfile([],progress,quests,true)};
        return (new(LocalAccountSnapshot.LocalAccount,owner,1,LocalEntryPhase.TownReady,[player],player){Adventure=adventure},
            new LocalAssetsSnapshot(owner,1,id,1,[]));
    }
}
