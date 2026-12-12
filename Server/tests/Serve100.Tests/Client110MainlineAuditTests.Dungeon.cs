using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class Client110MainlineAuditTests
{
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
