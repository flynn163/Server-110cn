using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class Client110QuestDungeonRouteTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("110CN Oculus Siroco and Arbitrator use their connected quest route and clear map", ActualResources);
        yield return ("Client110 relaxed story quest dungeon allows PVF SelectableDifficulties and scopes StoryExperience safely",
            Client110StoryQuestAllowsSelectableDifficultiesAndScopesExp);
    }

    private static Task Client110StoryQuestAllowsSelectableDifficultiesAndScopesExp()
    {
        var room = new LocalDungeonRoom(0, 0, 292106887, []);
        var storyExp4 = new LocalDungeonStoryExperience([100u, 70u, 60u, 52u]);
        var relaxedWithExp = new LocalDungeonDefinition(100000006, 95, 0, 0, 0, room)
        {
            ResourceHash = new string('a', 64),
            QuestConnections = [12158],
            SelectableDifficulties = [0, 1, 2, 3],
            StoryExperience = storyExp4,
            Client110RelaxedStory = true
        };

        var enteredKing = relaxedWithExp.SelectEnterDifficulty(0, 3);
        Check.True(enteredKing is not null);
        Check.Equal((byte)3, enteredKing!.Difficulty);
        Check.True(enteredKing.StoryExperience is not null);
        Check.Equal(52u, enteredKing.StoryExperience!.BonusPercents[3]);
        Check.True(relaxedWithExp.SelectEnterDifficulty(0, 4) is null);

        // Maze 4..7 (e.g. 21083..21087) without matching StoryExperience still allows King difficulty
        var relaxedNoExp = relaxedWithExp with { QuestConnections = [21083], StoryExperience = null };
        var enteredNoExp = relaxedNoExp.SelectEnterDifficulty(0, 3);
        Check.True(enteredNoExp is not null);
        Check.Equal((byte)3, enteredNoExp!.Difficulty);
        Check.True(enteredNoExp.StoryExperience is null);

        // Short StoryExperience table clears cleanly instead of throwing during settlement
        var relaxedShortExp = relaxedWithExp with { StoryExperience = new LocalDungeonStoryExperience([100u, 70u]) };
        var enteredShortExp = relaxedShortExp.SelectEnterDifficulty(0, 3);
        Check.True(enteredShortExp is not null);
        Check.Equal((byte)3, enteredShortExp!.Difficulty);
        Check.True(enteredShortExp.StoryExperience is null);

        // Legacy non-110 frozen quest dungeon remains locked to its declared difficulty
        var legacyFrozen = relaxedWithExp with { Client110RelaxedStory = false };
        Check.True(legacyFrozen.SelectEnterDifficulty(0, 3) is null);
        return Task.CompletedTask;
    }

    private static async Task ActualResources()
    {
        string path=Environment.GetEnvironmentVariable("DNF110_PVF_PATH")??@"C:\Games\110CN\110CN\Script.pvf";
        string profile=Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")
            ??@"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if(!File.Exists(path)||!File.Exists(profile))return;

        using var provider=new PvfResourceProvider(path,profile,budgetPolicy:ResourceBudgetPolicy.Client110);
        var expertJobs=new LocalExpertJobCatalog(provider);
        expertJobs.Prepare();
        var quests=new LocalQuestCatalog(provider,1,expertJobs);
        quests.Prepare();
        var dungeons=new LocalDungeonCatalog(provider,quests);

        (ushort Quest,int Gate,uint Dungeon,byte Maze,int Map)[] routes=
        [
            (12163,185,291100434,2,292106918),
            (21083,185,100000006,4,100008510),
            (21084,185,100000006,5,100008529),
            (21085,185,100000006,6,100008533),
            (21086,185,291100434,3,100008538),
            (21087,185,100000006,7,100008568),
            (21089,185,100000156,1,100008572),
            (12307,185,100000326,4,100001168),
            (12308,185,100000326,5,100001178),
            (21119,350,100003395,1,100009783),
            (12157,185,291100434,1,292106875),
            (21117,350,100003395,0,100009780)
        ];
        var failures=new List<string>();
        foreach(var (id,gate,dungeon,maze,map) in routes)
        try
        {
            var quest=quests.Get(id)!;
            Check.True(quest is {UnsupportedReason:null,Kind:LocalQuestKind.ClearMap}, $"Q{id} failed preparation");
            Check.Equal(map,quest.Data.Single());
            var flags=quest.Required.FirstOrDefault().ToImmutableDictionary(previous=>previous,_=>(byte)1);
            var actor=new LocalCharacter(1,0,"Quest route",quest.Job<0?(byte)0:(byte)quest.Job,110,1,0,
                new(ImmutableDictionary<string,long>.Empty),22,4,657,242,5,0,"SYNTHETIC")
            {
                Gameplay=LocalGameplayProfile.Empty with
                {
                    Initialized=true,Progression=LocalProgressionState.Empty with {GrowType=1},
                    Quests=LocalQuestState.Empty with {Cleared=flags}
                }
            };
            var unaccepted=dungeons.GetForCharacter(gate,dungeon,actor,0,[id],0);
            Check.True(unaccepted is null||!unaccepted.QuestConnections.Contains(id), $"Q{id} route selected without an active quest");
            var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,actor.Id,actor.Revision,[]);
            actor=LocalQuestsRules.Accept(actor,assets,quest,quests);
            Check.True(dungeons.AvailableForCharacter(gate,actor).Contains(dungeon), $"Q{id} has no selector entry");
            foreach(uint hint in new uint[]{id,0})
            {
                var definition=dungeons.GetForCharacter(gate,dungeon,actor,hint,[id],0);
                Check.True(definition is not null&&definition.MazeIndex==maze&&definition.QuestConnections.Contains(id),
                    $"Q{id} hint {hint} did not select D{dungeon}/M{maze}");
                LocalQuestsRules.RequireDungeonObjective(quest,LocalDungeonState.Empty with {Definition=definition},quests);
            }
            if(id is not (12157 or 21117))
            {
                var definition=dungeons.GetForCharacter(gate,dungeon,actor,id,[id],0)!;
                await CompleteLoadedScene(provider,dungeons,quests,quest,definition,gate,flags);
            }
        }
        catch(Exception error) when(error is InvalidDataException or InvalidOperationException)
        {
            failures.Add($"Q{id} D{dungeon}/M{maze}: {error}");
        }
        Check.True(failures.Count==0,string.Join(Environment.NewLine,failures));
    }

    private static async Task CompleteLoadedScene(PvfResourceProvider resources,LocalDungeonCatalog dungeons,LocalQuestCatalog catalog,
        LocalQuestDefinition quest,LocalDungeonDefinition definition,int gate,ImmutableDictionary<ushort,byte> flags)
    {
        await using var fixture=await QuestCinematicTests.Fixture.Create("110-story-"+quest.Id,catalog:catalog);
        var character=fixture.Account.Selected!;
        await fixture.Save(character with {Level=quest.MinimumLevel,Gameplay=character.Gameplay with
            {Quests=LocalQuestState.Empty with {Cleared=flags}}});
        var room=definition.Rooms.Single(r=>r.X==definition.BossX&&r.Y==definition.BossY);
        var cell=(room.X,room.Y);
        LocalDungeonState NewRun()=>new(fixture.Account.OwnerGuid,fixture.Account.Epoch,fixture.Account.Selected!.Id,
            LocalDungeonPhase.Loading,gate,[definition.Id],definition)
        {
            RunId=Guid.NewGuid(),Room=room,ActorFirst=402,RewardLevel=quest.MinimumLevel,StartedAtTimestamp=Stopwatch.GetTimestamp(),
            Visited=[cell]
        };
        var run=NewRun();
        var progression=new LocalProgressionCatalog(resources);
        progression.Prepare([fixture.Account.Selected!.Job]);
        var navigation=new LocalDungeonExecutor(fixture.EntryStore,new LocalTownRoutes(resources),dungeons,
            new FoundationExecutor(),fixture.AssetsStore,catalog,true);
        var combat=new LocalDungeonCombatExecutor(fixture.AssetsStore,catalog,progression,new TestExperience(),new FoundationExecutor(),enabled:true);
        var items=new LocalPvfItemTemplates(resources);
        items.Prepare(quest.Rewards.Concat(quest.RewardRows.Select(row=>row.Item))
            .Concat(quest.SelectionRewardRows.Select(row=>row.Item)).Select(row=>row.Template));
        var claim=new LocalQuestsExecutor(fixture.AssetsStore,catalog,progression,items.Get,new FoundationExecutor(),delegatedCombat:true);
        var accepted=await claim.ExecuteAsync(new LocalQuestAcceptCommand(quest.Id),fixture.Context(),default);
        Check.True(accepted.Prepared is not null,(accepted.Outcome as LocalGameplayOutcome)?.Reason??"Expected quest acceptance transaction");
        Check.Equal(LocalGameplayStatus.Accepted,((LocalGameplayOutcome)Apply(accepted)).Result);
        Check.True(fixture.Account.Selected!.Gameplay.Quests.Active.ContainsKey(quest.Id));

        CommandContext Context()=>new(fixture.Account.OwnerGuid,new(true,0,null,
            ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),fixture.Account)
                .Add(typeof(LocalAssetsSnapshot),fixture.Assets).Add(typeof(LocalDungeonState),run)));
        IModuleOutcome Apply(CommandEffect effect)
        {
            using var prepared=effect.Prepared;
            var current=prepared?.Success??effect;
            Check.True(prepared?.Commit() is null);
            foreach(var state in current.Outcome!.StateChanges)
            {
                if(state is LocalDungeonState dungeon)run=dungeon;
                if(state is LocalAccountSnapshot account)fixture.Account=account;
                if(state is LocalAssetsSnapshot assets)fixture.Assets=assets;
            }
            return current.Outcome;
        }
        async Task Death(int index,byte reason=0,LocalDungeonCombatStatus expected=LocalDungeonCombatStatus.Accepted)
        {
            var actual=run.Scene!;
            ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(run with {Room=actual})+index));
            ushort owner=reason==7?ushort.MaxValue:fixture.Account.Selected!.Id;
            byte[] bytes=new byte[74];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes,actor);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4),owner);
            bytes[68]=reason;
            var outcome=(LocalDungeonCombatOutcome)Apply(await combat.ExecuteAsync(
                new LocalDungeonDeathCommand(actor,owner,bytes.ToImmutableArray()),Context(),default));
            Check.True(outcome.Result==expected,outcome.Reason??outcome.Status);
        }
        async Task Navigate(SessionCommand command,LocalDungeonStatus expected)
        {
            var outcome=(LocalDungeonOutcome)Apply(await navigation.ExecuteAsync(command,Context(),default));
            Check.True(outcome.Result==expected,outcome.Reason??outcome.Status);
        }
        async Task KillBlocking()
        {
            var targets=run.Scene!.Monsters.Select((monster,index)=>(monster,index))
                .Where(row=>row.monster.BlocksRoom).OrderBy(row=>row.monster.Type).ToArray();
            foreach(var target in targets)await Death(target.index);
        }
        async Task CheckIncomplete()
        {
            Check.True(!run.DungeonCleared&&LocalQuestsRules.Remaining(fixture.Account.Selected!,fixture.Assets,quest,catalog,inDungeon:true)>0);
            var result=await claim.ExecuteAsync(new LocalQuestCompleteCommand(quest.Id),Context(),default);
            using var prepared=result.Prepared;
            Check.True(prepared is null&&result.Outcome is LocalGameplayOutcome {Result:LocalGameplayStatus.Rejected});
        }
        async Task IgnoreSceneDeath(int index)
        {
            var currentRun=run;
            var currentAccount=fixture.Account;
            var currentAssets=fixture.Assets;
            await Death(index,7);
            Check.Equal(currentRun,run);
            Check.Equal(currentAccount,fixture.Account);
            Check.Equal(currentAssets,fixture.Assets);
            var durable=await fixture.AssetsStore.ReadAssetsAsync(fixture.Account,default);
            Check.Equal(currentAssets.Revision,durable.Revision);
            Check.Equal(currentAssets.Receipts.Count,durable.Receipts.Count);
        }
        async Task RejectUnboundTerminal()
        {
            var saved=run;
            var terminal=room.CinematicLayer!;
            var rule=terminal.CinematicDestroys.Single();
            ImmutableArray<LocalDungeonCinematicDestroyRule>[] variants=[[],[rule with {Hash=new('!',64)}]];
            foreach(var rules in variants)
            {
                var unavailable=room with {CinematicLayer=terminal with {CinematicDestroys=rules}};
                var withoutProof=definition with
                {
                    Start=definition.Start==room?unavailable:definition.Start,
                    Rooms=definition.Rooms.Replace(room,unavailable)
                };
                run=saved with {Definition=withoutProof,Room=unavailable};
                await Navigate(new LocalDungeonMoveCommand(room.X,room.Y){Layer=true,Sequence=1},LocalDungeonStatus.Rejected);
                run=run with {InCinematicLayer=true,InitializedLayers=[cell]};
                await Death(rule.Index,expected:LocalDungeonCombatStatus.Rejected);
                await CheckIncomplete();
            }
            run=saved;
        }
        await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
        await CheckIncomplete();
        if(quest.Id is 12307 or 21087)
            await Death(0);
        if(quest.Id is 21084 or 21086 or 21087)
            await RejectUnboundTerminal();
        if(quest.Id is 12308 or 21086 or 21087)
        {
            await CheckIncomplete();
            await Navigate(new LocalDungeonMoveCommand(room.X,room.Y){Layer=true,Sequence=1},LocalDungeonStatus.RoomStarted);
            await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
            Check.Equal((uint)quest.Data[0],run.Scene!.MapId);
            if(quest.Id==21087)
                await Death(2,7);
            else if(quest.Id==21086)
                await Death(0,7);
            else
                await KillBlocking();
        }
        if(quest.Id==21084)
        {
            ushort first=LocalDungeonNavigation.SceneActorBase(run);
            var firstMove=new LocalDungeonMoveCommand(room.X,room.Y){Layer=true,Sequence=1};
            var secondMove=firstMove with {Sequence=2};
            await Navigate(firstMove with {X=1},LocalDungeonStatus.Rejected);
            await Navigate(firstMove,LocalDungeonStatus.RoomStarted);
            Check.True(run.CreateCurrentRoom);
            Check.Equal(100008528U,run.Scene!.MapId);
            Check.Equal(first+1,(int)LocalDungeonNavigation.SceneActorBase(run));
            await Navigate(secondMove,LocalDungeonStatus.Rejected);
            await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
            await Navigate(firstMove,LocalDungeonStatus.Rejected);
            await IgnoreSceneDeath(0);
            await CheckIncomplete();
            Check.True(fixture.Account.Selected!.Gameplay.DungeonCheckpoint is null);
            await fixture.Reconnect(Guid.NewGuid());
            Check.True(fixture.Account.Selected!.Gameplay.Quests.Active.ContainsKey(quest.Id));
            run=NewRun();
            await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
            await Navigate(firstMove,LocalDungeonStatus.RoomStarted);
            await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
            await Navigate(secondMove,LocalDungeonStatus.RoomStarted);
            Check.True(run.CreateCurrentRoom);
            Check.Equal(100008529U,run.Scene!.MapId);
            Check.Equal(first+4,(int)LocalDungeonNavigation.SceneActorBase(run));
            await IgnoreSceneDeath(1);
            await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
            await Navigate(secondMove with {Sequence=3},LocalDungeonStatus.Rejected);
            await CheckIncomplete();
            await Death(1,7);
        }
        if(quest.Id is not (12307 or 12308 or 21084 or 21086 or 21087))
            await KillBlocking();
        Check.True(run.DungeonCleared);
        Check.Equal(0U,LocalQuestsRules.Remaining(fixture.Account.Selected!,fixture.Assets,quest,catalog,inDungeon:true));
        var request=new LocalQuestCompleteCommand(quest.Id);
        var effect=await claim.ExecuteAsync(request,Context(),default);
        Check.True(effect.Prepared is not null,(effect.Outcome as LocalGameplayOutcome)?.Reason??"Expected quest reward transaction");
        Check.Equal(LocalGameplayStatus.Completed,((LocalGameplayOutcome)Apply(effect)).Result);
        var restored=await fixture.AssetsStore.ReadAssetsAsync(fixture.Account,default);
        Check.True(restored.Receipts.ContainsKey("quest:"+quest.Id));
        Check.True(!fixture.Account.Selected!.Gameplay.Quests.Active.ContainsKey(quest.Id));
        Check.True(fixture.Account.Selected.Gameplay.Quests.Cleared.GetValueOrDefault(quest.Id)>0);
        await fixture.Reconnect(Guid.NewGuid());
        string committed=await fixture.ReadFactsAsync();
        var replay=await claim.ExecuteAsync(request,fixture.Context(),default);
        Check.True(replay.Prepared is null);
        Check.Equal(LocalGameplayStatus.Completed,((LocalGameplayOutcome)replay.Outcome!).Result);
        Check.Equal(committed,await fixture.ReadFactsAsync());
    }

    private sealed class TestExperience : ILocalDungeonExperienceCatalog
    {
        public string Hash=>new('B',64);
        public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>0;
    }
}
