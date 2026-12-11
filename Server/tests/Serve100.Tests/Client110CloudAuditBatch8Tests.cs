using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110CloudAuditBatch8Tests
{
    private static readonly string SampleHash = new('C', 64);

    internal static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Batch8-1 MoveRejected110 returns 0x11(17) while 100-cap MoveRejected stays 4", MoveRejected110ErrorCode);
        yield return ("Batch8-2 Cross-container stack merges into locked target preserving lock and overflows cleanly", CrossContainerStackLockedAndOverflow);
    }

    private static LocalAccountSnapshot CreateAccount(LocalEntryPhase phase = LocalEntryPhase.TownReady, byte level = 110)
    {
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261211, 10000, 8000);
        var profile = new LocalGameplayProfile(
            Skills: [new LocalLearnedSkill(12, 10, 0)],
            Progression: progression,
            Quests: new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true);
        var character = new LocalCharacter(
            Id: 88, StorageSlot: 0, Name: "Batch8Hero", Job: 0, Level: level,
            Created: 1700000000, Revision: 1, Stats: stats,
            Town: 39, Area: 0, X: 200, Y: 200, Direction: 0, State: 0,
            StoredResourceHash: SampleHash)
        { Gameplay = profile };
        return new LocalAccountSnapshot("cloud:88", Guid.NewGuid(), 1, phase, [character], character)
        {
            AssetRevision = 1,
            Cera = 100000
        };
    }

    private static LocalAssetsSnapshot MakeAssets(LocalAccountSnapshot account, ImmutableArray<LocalItemAsset> items, ushort personalCargo = 152)
        => new(account.OwnerGuid, account.Epoch, account.Selected!.Id, 1, [])
        {
            Items = items,
            Cera = 100000,
            BagExpansion = 24,
            PersonalCargoCapacity = personalCargo,
            AccountRevision = 1
        };

    private static LocalItemTemplate StackableTemplate(uint id, uint stackLimit = 1000, ushort first = 121, ushort last = 176)
        => new(id, LocalItemKind.Stackable, first, last, ushort.MaxValue, stackLimit, 0, 1, ushort.MaxValue, SampleHash);

    private static LocalItemAsset MakeAsset(LocalItemTemplate template, byte location, ushort slot, uint count, bool locked = false)
        => new(Guid.NewGuid(), template, count, location, slot,
            new LocalItemAttributes(0u, template.MaximumDurability, Locked: locked),
            ImmutableArray.CreateRange(new byte[119]), []);

    private static Task MoveRejected110ErrorCode()
    {
        var p110 = LocalAssetsPackets.MoveRejected110(0, 2);
        if (p110.Length != 9 || p110[0] != 0 || BinaryPrimitives.ReadUInt16LittleEndian(p110.AsSpan(1, 2)) != 0x11 || p110[3] != 0 || p110[4] != 2)
            throw new InvalidOperationException($"MoveRejected110 payload mismatch: {Convert.ToHexString(p110)}");

        var p100 = LocalAssetsPackets.MoveRejected(0, 2);
        if (p100.Length != 9 || p100[0] != 0 || BinaryPrimitives.ReadUInt16LittleEndian(p100.AsSpan(1, 2)) != 4)
            throw new InvalidOperationException($"100-cap MoveRejected payload changed unexpectedly: {Convert.ToHexString(p100)}");

        return Task.CompletedTask;
    }

    private static Task CrossContainerStackLockedAndOverflow()
    {
        var account = CreateAccount();
        var tpl = StackableTemplate(10000001u, stackLimit: 100);
        var bagItem = MakeAsset(tpl, location: 0, slot: 121, count: 60, locked: false);
        var lockedCargoItem = MakeAsset(tpl, location: 2, slot: 0, count: 80, locked: true);
        var before = MakeAssets(account, [bagItem, lockedCargoItem]);

        var move = new LocalAssetMove(
            Sequence: 1,
            SourceList: 0,
            SourceSlot: 121,
            SourceTemplate: tpl.TemplateId,
            Count: 60,
            DestinationList: 2,
            DestinationSlot: ushort.MaxValue,
            DestinationTemplate: 0,
            DestinationStack: 0,
            ActorIndex: uint.MaxValue,
            State0: 0,
            State1: 0);

        var (next, result) = LocalAssetsRules.PlanContainerMove(account, before, move);

        if (!LocalAssetsRules.ConservesMoveQuantities(account, before, next))
            throw new InvalidOperationException("Quantity conservation failed after locked-target overflow stack");

        var cargoSlot0 = next.Items.SingleOrDefault(x => x.Location == 2 && x.Slot == 0);
        var cargoOverflow = next.Items.SingleOrDefault(x => x.Location == 2 && x.Slot != 0);
        if (cargoSlot0 is null || cargoSlot0.Count != 100 || !cargoSlot0.Attributes.Locked)
            throw new InvalidOperationException("Target locked slot did not fill to 100 while preserving lock");
        if (cargoOverflow is null || cargoOverflow.Count != 40 || cargoOverflow.Attributes.Locked)
            throw new InvalidOperationException("Overflow stack did not land with 40 unlocked items in new cargo slot");
        if (result.Count != 20)
            throw new InvalidOperationException($"Expected primary move receipt count=20 for overflow detection, got {result.Count}");

        return Task.CompletedTask;
    }
}
