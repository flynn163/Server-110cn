using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110Quest7903Tests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Quest 7903 library maze binds secret-room AIC boss 6111 on layered map 655567", ParseSecretRoomAicBoss);
        yield return ("Quest 7903 dummy 70216 still blocks boss room 655566 while secret-room AIC clear finishes the map objective", SecretRoomAicClearCompletesQuest);
        yield return ("Friendly-only cinematic AIC layers stay non-combat and existing monster-boss layers keep their actors", OtherLayerShapesUnchanged);
    }

    private const string Quest7903 = """
[grade]
`[mission]`
[job]
`[all]`
[level]
84 10000
[type]
`[clear map]`
[sub type]
-1
[int data]
655567
[/int data]
[dungeon info]
195 -1
[/dungeon info]
""";

    private const string LibraryDungeon = """
[basis level]
84
[minimum required level]
84
[maze info]
[quest connection]
0 7903 -1
[size]
3 2
[greed]
`FFFFFF`
[map specification]
`map` 0 0 655563
`map` 0 1 655564
`map` 1 0 655565
`map` 1 1 655562
`boss` 2 0 655566
`layered` 2 0 655567
[/map specification]
[start map]
1 1
[/start map]
[boss map]
2 0
[/boss map]
""";

    private const string StartRoom = """
[ai character]
6111 400 240 0 `[monster]` `[boss]` 0 0
[/ai character]
""";

    private const string BossRoom = """
[monster]
69716 1 0 320 240 0 1 1 `[fixed]` `[normal]`
69716 1 0 480 260 0 1 1 `[fixed]` `[normal]`
69715 1 0 560 220 0 1 1 `[fixed]` `[normal]`
69715 1 0 640 280 0 1 1 `[fixed]` `[normal]`
69715 1 0 720 240 0 1 1 `[fixed]` `[normal]`
70216 1 0 2081 240 0 1 1 `[fixed]` `[dummy]` `[boss]`
[/monster]
""";

    private const string SecretRoom = """
[ai character]
6111 420 250 0 `[monster]` `[boss]` 0 0
[/ai character]
""";

    private static LocalDungeonDefinition ParseLibrary(string secret = SecretRoom, string boss = BossRoom) =>
        LocalDungeonCatalog.ParseDefinition(195, LibraryDungeon,
            id => id == 655562 ? StartRoom : id == 655566 ? boss : id == 655567 ? secret : "",
            code => code is 69715 or 69716 or 70216, mazeIndex: 0, mainline: true,
            knownAic: code => code == 6111, isClient110: true)!;

    private static Task ParseSecretRoomAicBoss()
    {
        var definition = ParseLibrary();
        Check.Equal(195u, definition.Id);
        Check.True(definition.QuestConnections.SetEquals([7903]));
        Check.True(definition.Client110RelaxedStory);
        Check.Equal((byte)1, definition.Start.X);
        Check.Equal((byte)1, definition.Start.Y);
        Check.Equal(655562u, definition.Start.MapId);
        Check.Equal(1, definition.Start.Monsters.Length);
        Check.True(definition.Start.Monsters[0] is { Code: 6111, Type: 3, BlocksRoom: true, Dummy: false, AiScriptIndex: 0 });

        var boss = definition.Rooms.Single(room => room.X == 2 && room.Y == 0);
        Check.Equal(655566u, boss.MapId);
        Check.Equal(6, boss.Monsters.Length);
        Check.True(boss.Monsters.Take(5).All(monster => monster.Code is 69715 or 69716 && monster is { Type: 0, Dummy: false, BlocksRoom: true }));
        Check.True(boss.Monsters[5] is { Code: 70216, Type: 3, Dummy: true, BlocksRoom: true });
        Check.Equal(655567u, boss.CinematicLayer?.MapId ?? 0u);
        Check.True(!boss.MapAliases.Contains(655567u));
        Check.Equal(1, boss.CinematicLayer!.Monsters.Length);
        Check.True(boss.CinematicLayer.Monsters[0] is { Code: 6111, Type: 3, BlocksRoom: true, Dummy: false, AiScriptIndex: 0 });
        Check.True(boss.CinematicLayer.Companions.IsEmpty);
        Check.True(LocalWisdomStory.Layer(definition, boss), "Secret room 655567 must be a combat layer after AIC 6111 is bound");
        return Task.CompletedTask;
    }

    private static async Task SecretRoomAicClearCompletesQuest()
    {
        var quest = LocalQuestCatalog.Parse(7903, Quest7903, retainUnsupportedEligibility: false, isClient110: true);
        Check.Equal(LocalQuestKind.ClearMap, quest.Kind);
        Check.True(quest.Data.SequenceEqual([655567]));
        var definition = ParseLibrary();
        var quests = new QuestCatalog(quest);
        await using var fixture = await LocalGmGameTests.New("quest-7903-secret-room");
        var selected = fixture.Account.Selected! with
        {
            Level = 84,
            Gameplay = fixture.Account.Selected.Gameplay with
            {
                Initialized = true,
                Quests = LocalQuestState.Empty with
                {
                    Active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(7903, LocalQuestsRules.InitialActive(quest))
                }
            }
        };
        using (var write = await fixture.Store.PrepareGameplayChangeAsync(fixture.Account, fixture.Assets, selected, fixture.Assets, default))
        { write.Commit(); fixture.Account = write.ProposedAccount; fixture.Assets = write.ProposedAssets; }

        var boss = definition.Rooms.Single(room => room.MapId == 655566);
        var run = new LocalDungeonState(fixture.Account.OwnerGuid, fixture.Account.Epoch, fixture.Account.Selected!.Id,
            LocalDungeonPhase.Loading, 186, [definition.Id], definition)
        {
            RunId = Guid.NewGuid(),
            Room = boss,
            ActorFirst = 402,
            RewardLevel = 84,
            Visited = ImmutableHashSet.Create((boss.X, boss.Y)),
            MonsterExperienceTotals = [0, 0, 0, 0]
        };
        fixture.Apply(new CommandEffect("Seed", new SeedRunOutcome(fixture.Account, fixture.Assets, run)));
        var nav = new LocalDungeonExecutor(fixture.Store, new TownRoutes(), new DungeonCatalog(definition), new FoundationExecutor(), fixture.Store, quests, clientDelegatedCombat: true);
        var combat = new LocalDungeonCombatExecutor(fixture.Store, quests, new ProgressionCatalog(), new ExpCatalog(), new FoundationExecutor(), enabled: true);

        var loaded = (LocalDungeonOutcome)fixture.Apply(await nav.ExecuteAsync(new LocalDungeonLoadedCommand(), fixture.Context, default)).Outcome!;
        Check.Equal(LocalDungeonStatus.Loaded, loaded.Result);
        Check.True(!loaded.Run.ClearedRooms.Contains((boss.X, boss.Y)));
        Check.Equal(1u, fixture.Account.Selected!.Gameplay.Quests.Active[7903].Remaining[0]);

        ushort first = LocalDungeonNavigation.ActorBase(fixture.Run!);
        for (int i = 0; i < 5; i++)
        {
            var kill = (LocalDungeonCombatOutcome)fixture.Apply(await combat.ExecuteAsync(
                PlayerKill(checked((ushort)(first + i)), fixture.Account.Selected!.Id), fixture.Context, default)).Outcome!;
            Check.True(kill.Result == LocalDungeonCombatStatus.Accepted, kill.Reason ?? "normal kill rejected");
        }
        Check.True(!fixture.Run!.DeadActors.Contains(checked((ushort)(first + 5))), "Dummy 70216 must remain alive after the five normals die");
        Check.True(!LocalDungeonCombatRules.RoomCleared(fixture.Run, boss), "Dummy 70216 still blocks boss room 655566");
        Check.True(!fixture.Run.ClearedRooms.Contains((boss.X, boss.Y)));
        Check.Equal(1u, fixture.Account.Selected!.Gameplay.Quests.Active[7903].Remaining[0]);

        var toLayer = (LocalDungeonOutcome)fixture.Apply(await nav.ExecuteAsync(
            new LocalDungeonMoveCommand(boss.X, boss.Y) { Layer = true, Sequence = 21 }, fixture.Context, default)).Outcome!;
        Check.Equal(LocalDungeonStatus.RoomStarted, toLayer.Result);
        Check.True(toLayer.Run.InCinematicLayer);
        Check.Equal(655567u, toLayer.Run.Scene!.MapId);
        Check.Equal(1, toLayer.Run.Scene.Monsters.Length);

        var layerLoaded = (LocalDungeonOutcome)fixture.Apply(await nav.ExecuteAsync(new LocalDungeonLoadedCommand(), fixture.Context, default)).Outcome!;
        Check.Equal(LocalDungeonStatus.Loaded, layerLoaded.Result);
        Check.True(LocalWisdomStory.Loaded(layerLoaded.Run));
        Check.Equal(1u, fixture.Account.Selected!.Gameplay.Quests.Active[7903].Remaining[0]);

        ushort aic = LocalDungeonNavigation.SceneActorBase(layerLoaded.Run);
        var bossKill = (LocalDungeonCombatOutcome)fixture.Apply(await combat.ExecuteAsync(
            PlayerKill(aic, fixture.Account.Selected!.Id), fixture.Context, default)).Outcome!;
        Check.True(bossKill.Result == LocalDungeonCombatStatus.Accepted, bossKill.Reason ?? "secret-room AIC kill rejected");
        Check.True(bossKill.Run.ClearedRooms.Contains((boss.X, boss.Y)), "Clearing AIC 6111 must record the secret-room cell");
        Check.True(bossKill.Run.DungeonCleared, "Secret-room AIC boss clear must complete dungeon 195");
        Check.Equal(0u, fixture.Account.Selected!.Gameplay.Quests.Active[7903].Remaining[0]);
        Check.True(!bossKill.Run.DeadActors.Contains(checked((ushort)(first + 5))), "Quest 7903 does not require dummy 70216 death");
    }

    private static Task OtherLayerShapesUnchanged()
    {
        var friendly = ParseLibrary(secret: "[ai character]\n6111 420 250 0 `[character]` `[normal]` 0 0\n[/ai character]\n");
        var friendlyBoss = friendly.Rooms.Single(room => room.MapId == 655566);
        Check.True(friendlyBoss.CinematicLayer!.Monsters.IsEmpty, "Friendly-only AIC layers must stay non-combat");
        Check.True(!LocalWisdomStory.Layer(friendly, friendlyBoss));

        const string monsterBossLayer = "[monster]\n69715 1 0 400 240 0 1 1 `[fixed]` `[boss]`\n[/monster]\n";
        var monsterLayer = ParseLibrary(secret: monsterBossLayer);
        var monsterBoss = monsterLayer.Rooms.Single(room => room.MapId == 655566);
        Check.Equal(1, monsterBoss.CinematicLayer!.Monsters.Length);
        Check.True(monsterBoss.CinematicLayer.Monsters[0] is { Code: 69715, Type: 3, Dummy: false, BlocksRoom: true, AiScriptIndex: null });
        return Task.CompletedTask;
    }

    private static LocalDungeonDeathCommand PlayerKill(ushort actor, ushort playerId)
    {
        byte[] body = new byte[74 + 14];
        BinaryPrimitives.WriteUInt32LittleEndian(body, actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), playerId);
        body[30] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(31), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(33), playerId);
        return new LocalDungeonDeathCommand(actor, playerId, [.. body]);
    }

    private sealed class QuestCatalog(LocalQuestDefinition quest) : ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id) => id == quest.Id ? quest : null;
        public ImmutableArray<LocalQuestDefinition> All => [quest];
        public uint ExperienceReward(LocalQuestDefinition q, byte level) => 0;
    }

    private sealed class TownRoutes : ILocalTownRoutes
    {
        public bool IsRoom(ushort town, ushort area) => false;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => true;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => true;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => null;
        public int? DungeonGate(ushort town, ushort area) => 186;
    }

    private sealed class DungeonCatalog(LocalDungeonDefinition definition) : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate, byte level) => [definition.Id];
        public LocalDungeonDefinition? Get(int gate, uint id, byte level) => id == definition.Id ? definition : null;
    }

    private sealed class ExpCatalog : ILocalDungeonExperienceCatalog
    {
        public string Hash { get; } = new('E', 64);
        public uint Reward(uint monsterLevel, uint playerLevel, uint type, decimal multiplier) => 10;
    }

    private sealed class ProgressionCatalog : ILocalProgressionCatalog
    {
        public byte EffectiveMaxLevel => 110;
        public long ThresholdForNext(byte level) => level >= 110 ? 0 : 1_000_000;
        public ushort SkillPointsAtLevel(byte level) => 0;
        public LocalCharacterStats Growth(byte job, byte level, byte growType, LocalCharacterStats saved) => saved;
    }

    private sealed record SeedRunOutcome(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalDungeonState Run) : IModuleOutcome
    {
        public string Status => "SeedRun";
        public ImmutableArray<IModuleState> StateChanges => [Account, Assets, Run];
    }
}
