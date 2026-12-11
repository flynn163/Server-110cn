using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class Client110FarmingSideQuestTests
{
    private sealed class LosChestTowns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town==39&&area==0;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>AllowsPosition(to.Town,to.Area,level,to.X,to.Y);
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public int? DungeonGate(ushort town,ushort area)=>town==39&&area==0?184:null;
    }
    private static async Task ActualLosChestRoutes(string pvf,string profile)
    {
        using var provider=new PvfResourceProvider(pvf,profile,budgetPolicy:ResourceBudgetPolicy.Client110);
        var quests=new LocalQuestCatalog(provider);quests.Prepare([12184]);
        var quest=quests.Get(12184)!;
        var items=new LocalPvfItemTemplates(provider);items.Prepare([10313606]);
        var maps=provider.ReadIndex("map",8<<20).Entries;
        var monsters=provider.ReadIndex("monster",8<<20).Entries;
        var dungeons=provider.ReadIndex("dungeon",8<<20).Entries;
        var worlds=provider.ReadIndex("worldmap",8<<20).Entries;
        string world=provider.ReadText(worlds[184],8<<20);
        string guide=provider.ReadText("etc/guidesystem/100lvfarmingguideregulartab.etc",8<<20);
        (uint Named,uint Boss)[] pairs=[(107002218,107002219),(107002220,107002221),(107002222,107002223)];
        foreach(uint dungeon in new uint[]{100000176,100000177})
        {
            var catalog=LocalDungeonCatalog.ParseFarmingResources(world,guide,provider.ReadText(dungeons[dungeon],8<<20),
                map=>provider.ReadDungeonMapText(maps[map],8<<20),code=>monsters.ContainsKey(code),dungeon,184);
            foreach(byte difficulty in new byte[]{1,2})
            foreach(int survivor in dungeon==100000177?new[]{0,1,2}:new[]{-1})
            {
                await using var fixture=await QuestCinematicTests.Fixture.Create("loschest-adjacent-route",catalog:quests);
                var character=fixture.Account.Selected!;
                await fixture.Save(character with {Level=100,Gameplay=character.Gameplay with {Quests=LocalQuestState.Empty with
                    {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(12184,LocalQuestsRules.InitialActive(quest)),
                        Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12143,1)}}});
                var run=LocalDungeonState.Empty;
                LocalDungeonActorSpace? actorSpace=null;
                var settlementState=LocalDungeonSettlementState.Empty;
                var pending=LocalDungeonPendingConfirmationState.Empty;
                CommandContext Context()=>new(fixture.Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
                    .Add(typeof(LocalAccountSnapshot),fixture.Account).Add(typeof(LocalAssetsSnapshot),fixture.Assets)
                    .Add(typeof(LocalDungeonState),run).Add(typeof(LocalDungeonActorSpace),actorSpace??new(fixture.Account.OwnerGuid))
                    .Add(typeof(LocalDungeonSettlementState),settlementState).Add(typeof(LocalDungeonPendingConfirmationState),pending)));
                IModuleOutcome Publish(CommandEffect effect)
                {
                    using var prepared=effect.Prepared;
                    var published=prepared?.Success??effect;
                    Check.True(prepared?.Commit() is null);
                    foreach(var state in published.Outcome!.StateChanges)
                        switch(state)
                        {
                            case LocalAccountSnapshot account:fixture.Account=account;break;
                            case LocalAssetsSnapshot assets:fixture.Assets=assets;break;
                            case LocalDungeonState changed:run=changed;break;
                            case LocalDungeonActorSpace actors:actorSpace=actors;break;
                            case LocalDungeonSettlementState settlement:settlementState=settlement;break;
                            case LocalDungeonPendingConfirmationState confirmation:pending=confirmation;break;
                        }
                    return published.Outcome;
                }
                var navigation=new LocalDungeonExecutor(fixture.Store,new LosChestTowns(),catalog,new FoundationExecutor(),fixture.Store,quests,true);
                var combat=new LocalDungeonCombatExecutor(fixture.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),
                    new Experience(),new FoundationExecutor(),true,questItems:items.Get);
                async Task Navigate(SessionCommand command,LocalDungeonStatus expected)
                {
                    var result=(LocalDungeonOutcome)Publish(await navigation.ExecuteAsync(command,Context(),default));
                    Check.True(result.Result==expected,$"D{dungeon}/difficulty{difficulty}/survivor{survivor}: expected {expected}, got {result.Result}: {result.Reason}");
                }
                await Navigate(new LocalDungeonSelectCommand(0),LocalDungeonStatus.SelectorOpened);
                await Navigate(new LocalDungeonEnterCommand(dungeon,true,0){Difficulty=difficulty},LocalDungeonStatus.EntryStarted);
                Check.True(run.DeadActors.IsEmpty&&run.ClearedRooms.IsEmpty);
                Check.Equal(difficulty,run.Definition!.Difficulty);
                await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
                var definition=run.Definition!;
                var initialDefinition=definition;
                int moves=0,deaths=0;
                async Task ClearCurrent()
                {
                    var room=run.Room!;
                    ushort first=LocalDungeonNavigation.ActorBase(run);
                    for(int i=0;i<room.Monsters.Length;i++)
                    {
                        ushort actor=checked((ushort)(first+i));
                        if(!room.Monsters[i].BlocksRoom||run.DeadActors.Contains(actor))continue;
                        var body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
                        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),fixture.Account.Selected!.Id);
                        var result=(LocalDungeonCombatOutcome)Publish(await combat.ExecuteAsync(
                            new LocalDungeonDeathCommand(actor,fixture.Account.Selected.Id,body.ToImmutableArray()),Context(),default));
                        Check.True(result.Result==LocalDungeonCombatStatus.Accepted,result.Reason??"Actual route combat was rejected");deaths++;
                    }
                    Check.True(run.ClearedRooms.Contains((room.X,room.Y)));
                }
                async Task Walk(LocalDungeonRoom target,IReadOnlySet<(byte,byte)> excluded)
                {
                    var path=LosChestPath(definition,run.Room!,target,excluded);
                    foreach(var step in path)
                    {
                        await ClearCurrent();
                        Check.True(!run.DungeonCleared);
                        await Navigate(new LocalDungeonMoveCommand(step.X,step.Y),LocalDungeonStatus.RoomStarted);moves++;
                        await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
                        Check.Equal(step.MapId,run.Room!.MapId);
                    }
                }
                var boss=definition.Rooms.Single(room=>room.X==definition.BossX&&room.Y==definition.BossY);
                if(survivor>=0)
                {
                    var sources=pairs.Select(pair=>definition.Rooms.Single(room=>room.Monsters.Any(monster=>monster.Code==pair.Named))).ToArray();
                    // These are real connected routes: the eastern named cannot
                    // be reached first without crossing one of the other two.
                    int[] order=survivor switch {0=>[2,1],1=>[0,2],_=>[0,1]};
                    foreach(int selected in order)
                    {
                        var excluded=sources.Where((room,index)=>index!=selected&&!run.ClearedRooms.Contains((room.X,room.Y)))
                            .Append(boss).Select(room=>(room.X,room.Y)).ToHashSet();
                        await Walk(sources[selected],excluded);await ClearCurrent();
                    }
                    Check.True(!run.DungeonCleared);
                    Check.True(!fixture.Assets.Items.Any(item=>item.Template.TemplateId==10313606));
                    // Visit the reserved named's original room through real C45
                    // ownership. Its slot must disappear before its final form.
                    await Walk(sources[survivor],new HashSet<(byte,byte)>{(boss.X,boss.Y)});
                    Check.True(!run.Room!.Monsters.Any(monster=>monster.Code==pairs[survivor].Named));
                    await ClearCurrent();
                }
                await Walk(boss,new HashSet<(byte,byte)>());
                uint expectedBoss=survivor>=0?pairs[survivor].Boss:109010704;
                Check.Equal(expectedBoss,run.Room!.Monsters.Single(monster=>monster is {Type:3,Dummy:false}).Code);
                ushort bossFirst=LocalDungeonNavigation.ActorBase(run);
                int bossIndex=Enumerable.Range(0,run.Room.Monsters.Length).Single(i=>run.Room.Monsters[i].Code==expectedBoss);
                ushort bossActor=checked((ushort)(bossFirst+bossIndex));
                await ClearCurrent();
                Check.True(run.DungeonCleared);
                Check.Equal(1u,fixture.Assets.Items.Single(item=>item.Template.TemplateId==10313606).Count);
                Check.True(ReferenceEquals(initialDefinition,run.Definition));
                Check.True(initialDefinition.Rooms.Single(room=>room.X==boss.X&&room.Y==boss.Y).Monsters.Any(m=>m.Code==expectedBoss));
                if(survivor>=0)
                {
                    foreach(var pair in pairs)
                    {
                        var source=definition.Rooms.Single(room=>room.Monsters.Any(m=>m.Code==pair.Named));
                        int index=Enumerable.Range(0,source.Monsters.Length).Single(i=>source.Monsters[i].Code==pair.Named);
                        ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(run with {Room=source})+index));
                        Check.Equal(pair.Named!=pairs[survivor].Named,run.DeadActors.Contains(actor));
                    }
                }
                var settlement=new LocalDungeonSettlementExecutor(fixture.Store,fixture.Store,
                    new LocalRevivalExecutor(fixture.Store,new FoundationExecutor()));
                var confirmation=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(confirmation,fixture.Account.Selected!.Id);
                BinaryPrimitives.WriteUInt16LittleEndian(confirmation.AsSpan(2),bossActor);
                var entered=(LocalDungeonSettlementOutcome)Publish(await settlement.ExecuteAsync(new LocalDungeonBossConfirmationCommand(
                    bossActor,fixture.Account.Selected.Id,confirmation.ToImmutableArray()),Context(),default));
                Check.True(entered.Result==LocalDungeonSettlementStatus.Entered,entered.Reason??"Actual route settlement entry was rejected");
                var completed=(LocalDungeonSettlementOutcome)Publish(await settlement.ExecuteAsync(LocalDungeonSettlementTests.Play(),Context(),default));
                Check.True(completed.Result==LocalDungeonSettlementStatus.Completed,completed.Reason??"Actual route play result was rejected");
                Console.WriteLine($"ROUTE D{dungeon} difficulty={difficulty} boss={expectedBoss} moves={moves} committedDeaths={deaths} result=Completed");
            }
        }
    }
    private static ImmutableArray<LocalDungeonRoom> LosChestPath(LocalDungeonDefinition definition,LocalDungeonRoom from,
        LocalDungeonRoom target,IReadOnlySet<(byte,byte)> excluded)
    {
        var queue=new Queue<LocalDungeonRoom>();queue.Enqueue(from);
        var previous=new Dictionary<(byte,byte),LocalDungeonRoom?> {[(from.X,from.Y)]=null};
        while(queue.TryDequeue(out var current))
        {
            if((current.X,current.Y)==(target.X,target.Y))
            {
                var path=new List<LocalDungeonRoom>();
                while((current.X,current.Y)!=(from.X,from.Y))
                {path.Add(current);current=previous[(current.X,current.Y)]!;}
                path.Reverse();return path.ToImmutableArray();
            }
            foreach(var (dx,dy,exit,entry) in new[]{(1,0,1,4),(0,-1,2,8),(-1,0,4,1),(0,1,8,2)})
            {
                var next=definition.Rooms.FirstOrDefault(room=>room.X==current.X+dx&&room.Y==current.Y+dy);
                if(next is null||excluded.Contains((next.X,next.Y))||previous.ContainsKey((next.X,next.Y))
                    ||(current.Gates&exit)==0||(next.Gates&entry)==0)continue;
                previous[(next.X,next.Y)]=current;queue.Enqueue(next);
            }
        }
        throw new InvalidDataException($"No independent gate path from ({from.X},{from.Y}) to ({target.X},{target.Y})");
    }
}
