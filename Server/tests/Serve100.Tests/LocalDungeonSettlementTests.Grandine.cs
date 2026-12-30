using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task GrandineBreakBatch()
    {
        uint[] codes = [10673, 10674, 20151, 20152, 20153, 20154, 20155, 20156, 20157, 20158, 20159];
        var room = new LocalDungeonRoom(0, 0, 42004, [new(11, 1, 0), new(12, 1, 3)])
        {
            GrandineStonePer10000 = 3000,
            PassiveObjectCodes = [.. codes],
            GrandineStones = [.. codes.Select((code, i) => new LocalGrandinePlacement(code, (byte)i))]
        };
        await using var f = await Seed("grandine-batch", room, dungeonId: 104);
        f.Run = f.Run with { RunId = new Guid("66acec9f-9eba-4311-95fe-118ff9ce9190"), Seed = 123, NextGroundSlot = 12 };
        LocalDungeonCombatExecutor CombatFor(ILocalAssetsStore store) => new(store, f.Quests,
            new LocalGameplayRulesTests.ProgressionCatalog(), new Exp(), new FoundationExecutor(), true,
            questItems: id => id == 3341 ? SpecialMaterial(id) : null);
        var combat = CombatFor(f.Store);
        var reports = codes.Select(code => Death(code, ushort.MaxValue)).ToImmutableArray();
        // A monster after the nine rocks must stay available to the next dispatch.
        var batch = new LocalDungeonDeathBatchCommand([.. reports.Take(9).Reverse(), Death(402, f.Account.Selected!.Id)]);
        long revision = f.Assets.Revision;
        await Sql(f, "CREATE TRIGGER break_fail BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='stone rollback'");
        var failed = (LocalDungeonDeathBatchOutcome)f.Apply(await combat.ExecuteAsync(batch, f.Context, default)).Outcome!;
        Check.True(!failed.Apply && failed.Items.Length == 9 && failed.Items.All(i => i.Result == LocalDungeonCombatStatus.Rejected));
        var unchanged = await f.Store.ReadAssetsAsync(f.Account, default);
        Check.True(unchanged.Revision == revision && unchanged.Receipts.IsEmpty && f.Run.DeadPassiveObjects.IsEmpty);
        await Sql(f, "DROP TRIGGER break_fail");

        var accepted = (LocalDungeonDeathBatchOutcome)f.Apply(await combat.ExecuteAsync(batch, f.Context, default)).Outcome!;
        Check.True(accepted.Apply && accepted.Items.Length == 9 && f.Run.DeadActors.IsEmpty);
        Check.True(accepted.Items.Select(i => i.PassiveObjectCode).SequenceEqual(codes.Take(9).Reverse().Cast<uint?>()));
        Check.True(accepted.Items.All(i => i.ProvenanceVersion == LocalDungeonCombatRules.GrandineGroundVersion
            && i.Result == LocalDungeonCombatStatus.Accepted && !i.QuestItemsChanged && i.Drops.IsEmpty));
        Check.Equal(revision + 1, f.Assets.Revision);
        Check.True(f.Assets.Receipts.Count == 9 && f.Assets.Receipts.Values.All(r => r.Revision == revision + 1 && r.Grants.IsEmpty));
        // Independent low-word rolls are 2097 and 955 for slots 2 and 7. Other slots miss.
        Check.True(f.Run.GroundDrops.Values.Select(d => d.SceneSlot).Order().SequenceEqual(new ushort[] { 2, 7 }));
        var eligible = Client110AvatarAutoPickupRules.SelectEligibleDrops(f.Run, f.Account.Selected.Id, assets: f.Assets);
        Check.Equal(2, eligible.Length);
        Check.True(!LocalItemRules.All(f.Assets).Any(i => i.Template.TemplateId == 3341));
        foreach (var duplicate in new[] { reports[0], Death(codes[0], ushort.MaxValue, opaque: 1) })
        {
            var replay = await combat.ExecuteAsync(new LocalDungeonDeathBatchCommand([duplicate, reports[9]]), f.Context, default);
            Check.True(replay.Prepared is null);
            Check.Equal(duplicate == reports[0] ? LocalDungeonCombatStatus.Replay : LocalDungeonCombatStatus.Rejected,
                ((LocalDungeonDeathBatchOutcome)replay.Outcome!).Items.Single().Result);
        }
        var pick = Client110AvatarAutoPickupRules.BuildSyntheticPickupCommand(eligible.Single(d => d.SceneSlot == 7));
        var pickups = new LocalDungeonPickupExecutor(f.Store, new FoundationExecutor());
        foreach (var status in new[] { LocalDungeonPickupStatus.Accepted, LocalDungeonPickupStatus.Replay })
            Check.Equal(status, ((LocalDungeonPickupOutcome)f.Apply(await pickups.ExecuteAsync(pick, f.Context, default)).Outcome!).Result);
        Check.Equal(1u, LocalItemRules.All(f.Assets).Single(i => i.Template.TemplateId == 3341).Count);
        // Commit the last two rocks, but lose the result before session publication.
        var lost = new IOException("Grandine commit outcome unknown");
        var pending = await CombatFor(new UnknownStore(f.Store, lost)).ExecuteAsync(
            new LocalDungeonDeathBatchCommand([reports[9], reports[10]]), f.Context, default);
        using (var write = pending.Prepared ?? throw new InvalidDataException("Missing prepared stone batch"))
        {
            try { write.Commit(); throw new InvalidDataException("Unknown stone commit was swallowed"); }
            catch (IOException error) { Check.True(ReferenceEquals(lost, error)); }
        }
        var cold = await f.ColdStoreAsync();
        var account = await cold.ReadLocalEntryAsync(f.Account.OwnerGuid, f.Account.Epoch, default);
        var assets = await cold.ReadAssetsAsync(account, default);
        var restored = account.Selected!.Gameplay.DungeonCheckpoint!.Restore(account, new ResumeCatalog(f.Run.Definition!));
        Check.True(assets.Revision == revision + 3 && assets.Receipts.Count == 12);
        Check.True(restored.DeadPassiveObjects.Count == 11 && restored.GroundDrops.Values.Single().SceneSlot == 2);
        foreach (uint code in codes)
            Check.Equal(LocalDungeonCombatStatus.Replay, LocalDungeonCombatRules.ReadCommittedPassiveDeath(
                account, assets, restored, room, code)!.Result);
    }
}
