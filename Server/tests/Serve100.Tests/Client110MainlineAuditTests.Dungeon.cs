using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class Client110MainlineAuditTests
{
    private static async Task<(string? Action, string? Error)> ExerciseDungeonMovie(
        QuestCinematicTests.Fixture fixture, LocalQuestDefinition quest, LocalDungeonDefinition dungeon,
        Func<SessionCommand, LocalDungeonState, Task<LocalGameplayOutcome>> apply)
    {
        uint map = quest.DungeonCinematicTarget!.Map;
        var scene = LoadedAuditScenes(fixture.Account, dungeon).FirstOrDefault(run => run.Scene?.MapId == map);
        if (scene is null) return (null, $"movie map {map} is not present in D{dungeon.Id}/{dungeon.MazeIndex}");
        var callback = new LocalQuestTriggerCommand(quest.Id, 0, 0);
        string before = await fixture.ReadFactsAsync();
        var rejected = await apply(callback, scene with { Phase = LocalDungeonPhase.Loading });
        if (rejected.Result != LocalGameplayStatus.Rejected || before != await fixture.ReadFactsAsync())
            return (null, "movie callback was accepted before its scene loaded or changed saved facts");
        var accepted = await apply(callback, scene);
        if (accepted.Result != LocalGameplayStatus.Progressed)
            return (null, $"loaded movie callback rejected: {accepted.Reason}");
        string committed = await fixture.ReadFactsAsync();
        var replay = await apply(callback, scene);
        if (replay.Result != LocalGameplayStatus.Progressed || committed != await fixture.ReadFactsAsync())
            return (null, "movie callback replay rejected or mutated saved facts");
        return ($"D{dungeon.Id}/{dungeon.MazeIndex} map {map} movie report and durable replay (loaded-scene fixture)", null);
    }

    private static IEnumerable<LocalDungeonState> LoadedAuditScenes(LocalAccountSnapshot account, LocalDungeonDefinition dungeon)
    {
        foreach (var room in dungeon.Rooms)
        {
            var cell = (room.X, room.Y);
            var run = new LocalDungeonState(account.OwnerGuid, account.Epoch, account.Selected!.Id,
                LocalDungeonPhase.Ready, 0, [dungeon.Id], dungeon)
            {
                RunId = Guid.NewGuid(), ActorFirst = 402, RewardLevel = account.Selected.Level, Room = room,
                InitializedRooms = [cell], Visited = [cell]
            };
            yield return run;
            if (room.CinematicInterlude is not null)
                yield return run with { InCinematicInterlude = true };
            if (room.CinematicLayer is not null)
                yield return run with { InCinematicLayer = true, InitializedLayers = [cell] };
            for (int index = 1; index <= room.ExtraCinematicLayers.Length; index++)
                yield return run with { InCinematicLayer = true, InitializedLayers = [cell], CinematicLayerIndex = (byte)index };
        }
    }

    private static async Task<(string? Action, string? Error)> ExerciseCombatQuest(
        QuestCinematicTests.Fixture fixture, LocalQuestDefinition quest, LocalQuestCatalog catalog,
        LocalDungeonDefinition dungeon, LocalProgressionCatalog progression, LocalDungeonExperienceCatalog experience)
    {
        if (quest.Kind == LocalQuestKind.HuntMonster && quest.Data[0] is -2 or -4)
            return (null, $"regional hunt selector {quest.Data[0]}/{quest.Data[1]} has no evidenced production dungeon mapping");
        experience.Prepare();
        bool terminalClear = quest.Kind == LocalQuestKind.ClearCondition;
        var combat = new LocalDungeonCombatExecutor(fixture.AssetsStore, catalog, progression, experience,
            new FoundationExecutor(), enabled: true, enableServerQuestDropRolls: false);
        var failures = new HashSet<string>();
        foreach (var scene in LoadedAuditScenes(fixture.Account, dungeon))
        {
            var run = scene;
            if (run.Scene is not { } room) continue;
            if (terminalClear && (room.X != dungeon.BossX || room.Y != dungeon.BossY)) continue;
            var monsters = room.Monsters.Select((monster, index) => (monster, index));
            foreach (var (monster, index) in terminalClear ? monsters.OrderBy(row => row.monster.Type) : monsters)
            {
                if (monster.Code > int.MaxValue) continue;
                var actor = checked((ushort)(LocalDungeonNavigation.SceneActorBase(run) + index));
                var evidence = new LocalQuestDungeonEvent(LocalDungeonCombatRules.DeathKey(run, room, actor),
                    (int)dungeon.Id, LocalQuestDungeonEventKind.MonsterKilled, (int)monster.Code,
                    monster.AiScriptIndex is null ? 1 : 2, room.MapId, dungeon.Difficulty) { MonsterType = monster.Type };
                var character = fixture.Account.Selected!;
                if (terminalClear ? !monster.BlocksRoom
                    : ReferenceEquals(character, LocalQuestsRules.AdvanceDungeon(character, fixture.Assets, evidence, catalog)))
                    continue;
                ushort owner = character.Id;
                var bytes = new byte[74];
                BinaryPrimitives.WriteUInt32LittleEndian(bytes, actor);
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), owner);
                var command = new LocalDungeonDeathCommand(actor, owner, bytes.ToImmutableArray());
                var effect = await combat.ExecuteAsync(command, Context(run), default);
                using (var prepared = effect.Prepared)
                {
                    var result = (LocalDungeonCombatOutcome)(prepared?.Success ?? effect).Outcome!;
                    if (result.Result != LocalDungeonCombatStatus.Accepted || prepared is null)
                    {
                        failures.Add($"map {room.MapId}, monster {monster.Code}: {result.Reason ?? result.Status}");
                        continue;
                    }
                    Check.True(prepared.Commit() is null);
                    fixture.Account = result.Account;
                    fixture.Assets = result.Assets!;
                    run = result.Run;
                }
                if (!fixture.Assets.Receipts.ContainsKey(evidence.Key))
                    return (null, "quest hunt was driven by a death with no matching committed death receipt");
                string committed = await fixture.ReadFactsAsync();
                var replay = await combat.ExecuteAsync(command, Context(run), default);
                using var repeated = replay.Prepared;
                if (repeated is not null || committed != await fixture.ReadFactsAsync())
                    return (null, "duplicate monster death prepared or committed another change");
                if (LocalQuestsRules.Remaining(fixture.Account.Selected!, fixture.Assets, quest, catalog) == 0)
                    return ($"D{dungeon.Id}/{dungeon.MazeIndex} map {room.MapId} monster {monster.Code} committed "
                        + (terminalClear ? "terminal clear" : "death") + " and replay (loaded-scene fixture)", null);
            }
        }
        return (null, failures.Count == 0 ? $"D{dungeon.Id}/{dungeon.MazeIndex} did not produce the required objective from actual room spawns"
            : string.Join("; ", failures));

        CommandContext Context(LocalDungeonState run)
        {
            var context = fixture.Context();
            return context with { Snapshot = context.Snapshot with
                { Modules = context.Snapshot.Modules!.Add(typeof(LocalDungeonState), run) } };
        }
    }

    private static async Task<(string? Action, string? Error)> ExerciseRoomCountObjective(
        QuestCinematicTests.Fixture fixture, LocalQuestDefinition quest, LocalQuestCatalog catalog, LocalDungeonDefinition dungeon)
    {
        var character = fixture.Account.Selected!;
        var progressed = character;
        var run = LocalDungeonState.Empty with { Definition = dungeon, RunId = Guid.NewGuid(), ActorFirst = 402 };
        foreach (var room in dungeon.Rooms)
        {
            progressed = LocalDungeonCombatRules.AdvanceRoom(progressed, fixture.Assets, run, room, catalog);
            var duplicate = LocalDungeonCombatRules.AdvanceRoom(progressed, fixture.Assets, run, room, catalog);
            if (!ReferenceEquals(progressed, duplicate))
                return (null, "duplicate room clear changed progress");
            if (LocalQuestsRules.Remaining(progressed, fixture.Assets, quest, catalog) == 0) break;
        }
        if (LocalQuestsRules.Remaining(progressed, fixture.Assets, quest, catalog) != 0)
            return (null, $"actual D{dungeon.Id} maze {dungeon.MazeIndex} did not provide enough matching objective events");
        await fixture.Save(progressed);
        return ($"D{dungeon.Id} maze {dungeon.MazeIndex} matched room-count objective (simulated room-clear events)", null);
    }

    // Feed a synthetic cleared room through the real room-to-quest mapper. This checks
    // saved progress and turn-in after returning to town, not combat or door navigation.
    private static async Task<string?> ApplyClearMap(QuestCinematicTests.Fixture fixture,
        LocalQuestDefinition quest, LocalQuestCatalog catalog, LocalDungeonDefinition dungeon)
    {
        var run = LocalDungeonState.Empty with { Definition = dungeon, RunId = Guid.NewGuid() };
        var actor = fixture.Account.Selected!;
        foreach (var room in LocalDungeonCinematicClear.EvidenceRooms(dungeon).SelectMany(room =>
                 LocalDungeonNavigation.SkyTowerCombatLayer(dungeon, room) is { } layer
                     ? new[] { room, layer } : new[] { room }))
        {
            if (!LocalQuestsRules.MatchesClearMapRoom(dungeon, room, (uint)quest.Data[0])) continue;
            var changed = LocalDungeonCombatRules.AdvanceRoom(actor, fixture.Assets, run, room, catalog);
            var key = LocalDungeonCombatRules.RoomKey(run, room) + ":" + quest.Data[0];
            if (!changed.Gameplay.Quests.Active[quest.Id].Receipts.Contains(key)) continue;
            if (LocalQuestsRules.Remaining(changed, fixture.Assets, quest, catalog) != 0)
                return "mapped room left an outstanding clear objective";
            var duplicate = LocalDungeonCombatRules.AdvanceRoom(changed, fixture.Assets, run, room, catalog);
            if (!ReferenceEquals(changed, duplicate)) return "duplicate room event changed quest state";
            LocalQuestsRules.RequireCompletedDungeonObjective(changed, fixture.Assets, quest, catalog, run);
            Check.Throws<InvalidDataException>(() => LocalQuestsRules.RequireCompletedDungeonObjective(
                changed, fixture.Assets, quest, catalog, run with { RunId = Guid.NewGuid() }));
            await fixture.Save(changed);
            return null;
        }
        return "no selected room produced the objective receipt";
    }
}
