using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record Client110DnlBuilding(
    uint BuildingId,
    uint PosX,
    uint PosY,
    uint Level = 1,
    uint Field10 = 0,
    uint Field14 = 0,
    byte IsStored = 0);

public sealed record Client110DnlDecoration(
    uint DecoId,
    uint PosX,
    uint PosY,
    uint ExtraParam = 0);

public sealed record Client110DnlPlot(byte PlotIndex, byte CropId, byte SubState = 0);

public sealed record Client110DnlStorageItem(
    byte Slot,
    uint ItemId,
    uint Count,
    uint ValA = 0,
    uint ValB = 0);

public sealed record Client110DnlMission(byte MissionId, byte State);

public sealed record Client110DnlCrop(uint PlotIndex, uint CropId, uint FinishTime, byte Flag);

public sealed record Client110DnlNpcState(
    uint NpcId,
    byte IntimacyLevel = 0,
    ushort IntimacyPoints = 0,
    byte ClothesIndex = 0,
    byte RequestIndex = 0,
    byte RequestState = 0);

public sealed record Client110DungeonAndLifeState
{
    public static readonly Client110DungeonAndLifeState Empty = new();

    /// <summary>
    /// Wire slot 2 of N2089 ([subMgr + 0x708]): Unix epoch seconds of next gathering wave spawn.
    /// Kept as FarmScore property name for backward-compatible JSON serialization in foundation_state.
    /// </summary>
    public uint FarmScore { get; init; }
    public uint AppearanceSlot0 { get; init; }
    public uint AppearanceSlot1 { get; init; }
    public uint AppearanceSlot2 { get; init; }
    public ImmutableArray<Client110DnlBuilding> Buildings { get; init; } = [];
    public ImmutableArray<Client110DnlDecoration> Decorations { get; init; } = [];
    public ImmutableArray<byte> RemovedTrees { get; init; } = [];
    public byte FieldLevel { get; init; }
    /// <summary>
    /// Wire gathering objects in N2089 (PlotIndex = spawn pos 0..11, CropId = gatheringobject.cos id 1..15).
    /// </summary>
    public ImmutableArray<Client110DnlPlot> Plots { get; init; } = [];
    public uint FieldAttr34 { get; init; }
    public uint FarmGold { get; init; }
    public uint PlayPoint { get; init; }

    public bool Initialized { get; init; }
    public byte StorageExpandLevel { get; init; } = 1;
    public ImmutableArray<Client110DnlStorageItem> StorageItems { get; init; } = [];
    public ImmutableArray<Client110DnlMission> DailyMissions { get; init; } = [];
    public ImmutableArray<Client110DnlCrop> Crops { get; init; } = [];
    public ImmutableArray<Client110DnlNpcState> NpcStates { get; init; } = [];
    public byte FountainDailyLike { get; init; }
    public byte FountainTotalLike { get; init; }
    public uint FountainPrayerBuffId { get; init; }
    public ImmutableArray<uint> SummonedNpcIds { get; init; } = [];
    public uint DailyRandomNpc0 { get; init; } = 400001302;
    public uint DailyRandomNpc1 { get; init; } = 400001303;
    public long LastDailyResetDay { get; init; }
}

public interface IClient110DungeonAndLifeStore
{
    Task<Client110DungeonAndLifeState> ReadAsync(string account, CancellationToken token);
    Task<Client110DungeonAndLifeState> MutateAsync(
        string account,
        Func<Client110DungeonAndLifeState, Client110DungeonAndLifeState> mutate,
        CancellationToken token);
}

public sealed class InMemoryClient110DungeonAndLifeStore : IClient110DungeonAndLifeStore
{
    private readonly ConcurrentDictionary<string, Client110DungeonAndLifeState> _states = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public Task<Client110DungeonAndLifeState> ReadAsync(string account, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(_states.GetValueOrDefault(account, Client110DungeonAndLifeState.Empty));
    }

    public Task<Client110DungeonAndLifeState> MutateAsync(
        string account,
        Func<Client110DungeonAndLifeState, Client110DungeonAndLifeState> mutate,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var current = _states.GetValueOrDefault(account, Client110DungeonAndLifeState.Empty);
            var next = mutate(current);
            _states[account] = next;
            return Task.FromResult(next);
        }
    }
}

public static class Client110DungeonAndLifeRules
{
    public const int MaxBuildings = 64;
    public const int MaxDecorations = 256;
    public const uint UnchangedAppearanceSlot = 0xFFFFu;

    public const uint SealItemId = 490023875u;
    public const uint FountainRewardItemId = 10333149u;
    public const uint NpcHelperRewardItemId = 10333705u;
    public const uint GatheringWaveIntervalSeconds = 3600u;
    public const uint CropGrowDurationSeconds = 60u;

    // 1-indexed gatheringobject.cos mapping (objId 1..15 -> itemId)
    public static readonly uint[] GatheringObjectItemIds =
    [
        0u,
        10332527u, 10332526u, 10332528u, 10332529u, 10332523u,
        10332522u, 10332525u, 10332531u, 10332534u, 10332537u,
        10332532u, 10332536u, 10332538u, 10332535u, 10332524u
    ];

    // storage.cos slot counts & costs for expandLevel 1..8
    public static readonly byte[] StorageSlotTiers = [24, 32, 40, 48, 56, 64, 72, 80];
    public static readonly uint[] StorageExpandCosts = [500, 1500, 2500, 3500, 4500, 5500, 6500, 7500];

    // Fish item pool for fishing (C1926)
    private static readonly uint[] FishItemPool =
    [
        10332595u, 10332596u, 10332597u, 10332598u, 10332599u, 10332600u
    ];

    // Default wave object IDs (12 spawn positions per group in gatheringobject.cos)
    private static readonly byte[] DefaultWaveObjectIds = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 5];

    public static byte GetStorageSlotCount(byte expandLevel)
    {
        int idx = Math.Clamp((expandLevel == 0 ? 1 : expandLevel) - 1, 0, StorageSlotTiers.Length - 1);
        return StorageSlotTiers[idx];
    }

    public static Client110DungeonAndLifeState EnsureInitializedAndRefresh(
        Client110DungeonAndLifeState state,
        DateTimeOffset nowUtc)
    {
        uint nowUnix = checked((uint)Math.Max(1L, nowUtc.ToUnixTimeSeconds()));
        long today = nowUtc.UtcDateTime.Date.Ticks / TimeSpan.TicksPerDay;

        var next = state;
        bool changed = false;

        if (next.StorageExpandLevel == 0)
        {
            next = next with { StorageExpandLevel = 1 };
            changed = true;
        }

        if (!next.Initialized)
        {
            var items = next.StorageItems.IsDefault ? ImmutableArray<Client110DnlStorageItem>.Empty : next.StorageItems;
            items = AddStorageItem(items, SealItemId, 500, GetStorageSlotCount(next.StorageExpandLevel));
            next = next with
            {
                Initialized = true,
                FarmGold = Math.Max(next.FarmGold, 5000u),
                PlayPoint = Math.Max(next.PlayPoint, 500u),
                StorageItems = items,
                DailyRandomNpc0 = next.DailyRandomNpc0 == 0 ? 400001302u : next.DailyRandomNpc0,
                DailyRandomNpc1 = next.DailyRandomNpc1 == 0 ? 400001303u : next.DailyRandomNpc1
            };
            changed = true;
        }

        // Spawn / refresh gathering wave if timestamp is invalid (0 or past) or no collectibles remain
        if (next.FarmScore == 0 || next.FarmScore <= nowUnix || next.Plots.IsDefaultOrEmpty)
        {
            var wave = ImmutableArray.CreateBuilder<Client110DnlPlot>(DefaultWaveObjectIds.Length);
            for (byte i = 0; i < DefaultWaveObjectIds.Length; i++)
                wave.Add(new Client110DnlPlot(i, DefaultWaveObjectIds[i], 0));

            next = next with
            {
                FarmScore = nowUnix + GatheringWaveIntervalSeconds,
                FieldLevel = (byte)((next.FieldLevel + 1) % 2),
                Plots = wave.ToImmutable()
            };
            changed = true;
        }

        // Initialize or daily-reset the 3 daily missions (1=collect 10332526, 2=collect 10332523, 3=collect 10332527)
        if (next.DailyMissions.IsDefaultOrEmpty || next.LastDailyResetDay != today)
        {
            next = next with
            {
                DailyMissions =
                [
                    new Client110DnlMission(1, 0),
                    new Client110DnlMission(2, 0),
                    new Client110DnlMission(3, 0)
                ],
                FountainDailyLike = next.LastDailyResetDay != 0 && next.LastDailyResetDay != today ? (byte)0 : next.FountainDailyLike,
                LastDailyResetDay = today
            };
            changed = true;
        }

        return changed ? next : state;
    }

    public static ImmutableArray<Client110DnlStorageItem> AddStorageItem(
        ImmutableArray<Client110DnlStorageItem> items,
        uint itemId,
        uint count,
        byte maxSlots)
    {
        if (itemId == 0 || count == 0)
            return items.IsDefault ? [] : items;

        var list = items.IsDefault ? [] : items.ToList();
        int existing = list.FindIndex(x => x.ItemId == itemId);
        if (existing >= 0)
        {
            ulong total = (ulong)list[existing].Count + count;
            list[existing] = list[existing] with { Count = (uint)Math.Min(total, 999999ul) };
            return list.ToImmutableArray();
        }

        var usedSlots = list.Select(x => x.Slot).ToHashSet();
        for (byte slot = 0; slot < maxSlots; slot++)
        {
            if (!usedSlots.Contains(slot))
            {
                list.Add(new Client110DnlStorageItem(slot, itemId, Math.Min(count, 999999u)));
                return list.OrderBy(x => x.Slot).ToImmutableArray();
            }
        }

        return list.ToImmutableArray();
    }

    public static ImmutableArray<Client110DnlStorageItem> RemoveStorageItem(
        ImmutableArray<Client110DnlStorageItem> items,
        uint itemId,
        uint count)
    {
        if (items.IsDefaultOrEmpty || itemId == 0 || count == 0)
            return items.IsDefault ? [] : items;

        var list = items.ToList();
        int idx = list.FindIndex(x => x.ItemId == itemId);
        if (idx < 0)
            return items;

        if (list[idx].Count <= count)
            list.RemoveAt(idx);
        else
            list[idx] = list[idx] with { Count = list[idx].Count - count };

        return list.ToImmutableArray();
    }

    public static (Client110DungeonAndLifeState Next, byte YieldCount, bool MissionUpdated, Client110DnlMission? UpdatedMission)
        ApplyCollectPlant(Client110DungeonAndLifeState state, byte posIdx, byte objId, DateTimeOffset nowUtc)
    {
        uint nowUnix = checked((uint)Math.Max(1L, nowUtc.ToUnixTimeSeconds()));
        byte resolvedObjId = objId;
        var plots = state.Plots.IsDefault ? [] : state.Plots.ToList();
        int plotListIdx = plots.FindIndex(p => p.PlotIndex == posIdx);
        if (plotListIdx >= 0)
        {
            if (resolvedObjId == 0)
                resolvedObjId = plots[plotListIdx].CropId;
            plots.RemoveAt(plotListIdx);
        }

        if (resolvedObjId == 0 || resolvedObjId >= GatheringObjectItemIds.Length)
            resolvedObjId = 1;

        uint itemId = GatheringObjectItemIds[resolvedObjId];
        const byte yieldCount = 3;
        byte maxSlots = GetStorageSlotCount(state.StorageExpandLevel);

        var items = AddStorageItem(state.StorageItems, itemId, yieldCount, maxSlots);
        items = AddStorageItem(items, SealItemId, 10, maxSlots);

        // Respawn wave immediately if player cleared all collectibles on the ground
        uint nextSpawnTime = state.FarmScore > nowUnix ? state.FarmScore : nowUnix + GatheringWaveIntervalSeconds;
        byte fieldLevel = state.FieldLevel;
        if (plots.Count == 0)
        {
            for (byte i = 0; i < DefaultWaveObjectIds.Length; i++)
                plots.Add(new Client110DnlPlot(i, DefaultWaveObjectIds[i], 0));
            nextSpawnTime = nowUnix + GatheringWaveIntervalSeconds;
            fieldLevel = (byte)((fieldLevel + 1) % 2);
        }

        // Advance matching collect daily mission (1=10332526, 2=10332523, 3=10332527)
        byte? matchMissionId = itemId switch
        {
            10332526u => 1,
            10332523u => 2,
            10332527u => 3,
            _ => null
        };

        var missions = state.DailyMissions.IsDefault ? [] : state.DailyMissions.ToList();
        bool missionUpdated = false;
        Client110DnlMission? updatedMission = null;
        if (matchMissionId is byte mid)
        {
            int mIdx = missions.FindIndex(m => m.MissionId == mid && m.State == 0);
            if (mIdx >= 0)
            {
                updatedMission = missions[mIdx] with { State = 1 };
                missions[mIdx] = updatedMission;
                missionUpdated = true;
            }
        }

        var next = state with
        {
            FarmScore = nextSpawnTime,
            FieldLevel = fieldLevel,
            Plots = plots.ToImmutableArray(),
            StorageItems = items,
            DailyMissions = missions.ToImmutableArray(),
            FarmGold = state.FarmGold + 50u,
            PlayPoint = state.PlayPoint + 10u
        };
        return (next, yieldCount, missionUpdated, updatedMission);
    }

    public static (Client110DungeonAndLifeState Next, byte ExpandLevel, byte SlotCount) ApplyExpandStorage(
        Client110DungeonAndLifeState state)
    {
        byte cur = state.StorageExpandLevel == 0 ? (byte)1 : state.StorageExpandLevel;
        if (cur >= StorageSlotTiers.Length)
            return (state, cur, GetStorageSlotCount(cur));

        byte nextLevel = (byte)(cur + 1);
        uint cost = StorageExpandCosts[cur];
        uint nextGold = state.FarmGold >= cost ? state.FarmGold - cost : state.FarmGold;
        var next = state with
        {
            StorageExpandLevel = nextLevel,
            FarmGold = nextGold
        };
        return (next, nextLevel, GetStorageSlotCount(nextLevel));
    }

    public static Client110DungeonAndLifeState ApplyMoveItemSlot(
        Client110DungeonAndLifeState state,
        byte srcSlot,
        uint itemId,
        byte dstSlot)
    {
        var list = state.StorageItems.IsDefault ? [] : state.StorageItems.ToList();
        int srcIdx = list.FindIndex(x => x.Slot == srcSlot && (itemId == 0 || x.ItemId == itemId));
        if (srcIdx < 0)
            return state;

        int dstIdx = list.FindIndex(x => x.Slot == dstSlot);
        if (dstIdx >= 0)
        {
            list[dstIdx] = list[dstIdx] with { Slot = srcSlot };
        }
        list[srcIdx] = list[srcIdx] with { Slot = dstSlot };
        return state with { StorageItems = list.OrderBy(x => x.Slot).ToImmutableArray() };
    }

    public static Client110DungeonAndLifeState ApplyConvertItem(
        Client110DungeonAndLifeState state,
        byte convertType,
        uint itemId,
        uint count,
        byte slot)
    {
        if (itemId == 0 || count == 0)
            return state;

        byte maxSlots = GetStorageSlotCount(state.StorageExpandLevel);
        var items = convertType == 1
            ? AddStorageItem(state.StorageItems, itemId, count, maxSlots)
            : RemoveStorageItem(state.StorageItems, itemId, count);

        return state with { StorageItems = items };
    }

    public static (Client110DungeonAndLifeState Next, byte IntimacyLevel, ushort IntimacyPoints) ApplyDonateItem(
        Client110DungeonAndLifeState state,
        uint npcId,
        uint itemId)
    {
        var items = RemoveStorageItem(state.StorageItems, itemId, 1);
        var npcs = state.NpcStates.IsDefault ? [] : state.NpcStates.ToList();
        int idx = npcs.FindIndex(n => n.NpcId == npcId);
        var cur = idx >= 0 ? npcs[idx] : new Client110DnlNpcState(npcId);
        int pts = Math.Min(200, cur.IntimacyPoints + 20);
        byte lvl = (byte)(pts / 50);
        var updated = cur with { IntimacyLevel = lvl, IntimacyPoints = (ushort)pts };
        if (idx >= 0)
            npcs[idx] = updated;
        else
            npcs.Add(updated);

        var next = state with
        {
            StorageItems = items,
            NpcStates = npcs.ToImmutableArray(),
            FarmGold = state.FarmGold + 100u,
            PlayPoint = state.PlayPoint + 20u
        };
        return (next, lvl, (ushort)pts);
    }

    public static (Client110DungeonAndLifeState Next, (uint ItemId, byte Count)[] Rewards) ApplyRequestNpc(
        Client110DungeonAndLifeState state,
        byte action,
        uint npcId,
        byte requestIndex)
    {
        byte maxSlots = GetStorageSlotCount(state.StorageExpandLevel);
        var items = AddStorageItem(state.StorageItems, NpcHelperRewardItemId, 1, maxSlots);
        items = AddStorageItem(items, SealItemId, 30, maxSlots);

        var npcs = state.NpcStates.IsDefault ? [] : state.NpcStates.ToList();
        int idx = npcs.FindIndex(n => n.NpcId == npcId);
        var cur = idx >= 0 ? npcs[idx] : new Client110DnlNpcState(npcId);
        var updated = cur with { RequestIndex = requestIndex, RequestState = action };
        if (idx >= 0)
            npcs[idx] = updated;
        else
            npcs.Add(updated);

        var next = state with
        {
            StorageItems = items,
            NpcStates = npcs.ToImmutableArray(),
            PlayPoint = state.PlayPoint + 50u,
            FarmGold = state.FarmGold + 200u
        };
        return (next, [(NpcHelperRewardItemId, (byte)1), (SealItemId, (byte)30)]);
    }

    public static (Client110DungeonAndLifeState Next, Client110DnlMission? ClaimedMission) ApplyClaimMissionReward(
        Client110DungeonAndLifeState state,
        byte slotIdx)
    {
        var missions = state.DailyMissions.IsDefault ? [] : state.DailyMissions.ToList();
        if (slotIdx >= missions.Count)
            return (state, null);

        var claimed = missions[slotIdx] with { State = 2 };
        missions[slotIdx] = claimed;

        byte maxSlots = GetStorageSlotCount(state.StorageExpandLevel);
        var items = AddStorageItem(state.StorageItems, SealItemId, 50, maxSlots);

        var next = state with
        {
            DailyMissions = missions.ToImmutableArray(),
            StorageItems = items,
            FarmGold = state.FarmGold + 500u,
            PlayPoint = state.PlayPoint + 50u
        };
        return (next, claimed);
    }

    public static Client110DungeonAndLifeState ApplySetNpcClothes(
        Client110DungeonAndLifeState state,
        uint npcId,
        byte clothesIndex)
    {
        var npcs = state.NpcStates.IsDefault ? [] : state.NpcStates.ToList();
        int idx = npcs.FindIndex(n => n.NpcId == npcId);
        var cur = idx >= 0 ? npcs[idx] : new Client110DnlNpcState(npcId);
        var updated = cur with { ClothesIndex = clothesIndex };
        if (idx >= 0)
            npcs[idx] = updated;
        else
            npcs.Add(updated);
        return state with { NpcStates = npcs.ToImmutableArray() };
    }

    public static Client110DungeonAndLifeState ApplyUseFountain(
        Client110DungeonAndLifeState state,
        byte action,
        ushort param)
    {
        byte daily = (byte)Math.Min(20, state.FountainDailyLike + 1);
        byte total = (byte)Math.Min(100, state.FountainTotalLike + 1);
        byte maxSlots = GetStorageSlotCount(state.StorageExpandLevel);
        var items = AddStorageItem(state.StorageItems, FountainRewardItemId, 1, maxSlots);

        return state with
        {
            FountainDailyLike = daily,
            FountainTotalLike = total,
            FountainPrayerBuffId = param != 0 ? param : state.FountainPrayerBuffId,
            StorageItems = items,
            PlayPoint = state.PlayPoint + 20u
        };
    }

    public static (Client110DungeonAndLifeState Next, byte RewardCount) ApplyClaimFountainReward(
        Client110DungeonAndLifeState state)
    {
        byte maxSlots = GetStorageSlotCount(state.StorageExpandLevel);
        var items = AddStorageItem(state.StorageItems, FountainRewardItemId, 2, maxSlots);
        items = AddStorageItem(items, SealItemId, 50, maxSlots);
        var next = state with
        {
            StorageItems = items,
            FarmGold = state.FarmGold + 300u,
            PlayPoint = state.PlayPoint + 30u
        };
        return (next, 2);
    }

    public static Client110DungeonAndLifeState ApplyCraft(
        Client110DungeonAndLifeState state,
        uint recipeId,
        uint count)
    {
        uint qty = Math.Clamp(count, 1u, 999u);
        byte maxSlots = GetStorageSlotCount(state.StorageExpandLevel);
        var items = AddStorageItem(state.StorageItems, recipeId, qty, maxSlots);
        return state with
        {
            StorageItems = items,
            PlayPoint = state.PlayPoint + 20u * qty,
            FarmGold = state.FarmGold + 50u * qty
        };
    }

    public static Client110DungeonAndLifeState ApplyCrop(
        Client110DungeonAndLifeState state,
        byte action,
        uint plotIdx,
        uint param,
        DateTimeOffset nowUtc)
    {
        uint nowUnix = checked((uint)Math.Max(1L, nowUtc.ToUnixTimeSeconds()));
        var crops = state.Crops.IsDefault ? [] : state.Crops.ToList();
        int idx = crops.FindIndex(c => c.PlotIndex == plotIdx);
        var items = state.StorageItems;
        uint farmGold = state.FarmGold;
        uint playPoint = state.PlayPoint;
        byte maxSlots = GetStorageSlotCount(state.StorageExpandLevel);

        switch (action)
        {
            case 1: // plant
            {
                var crop = new Client110DnlCrop(plotIdx, param, nowUnix + CropGrowDurationSeconds, 1);
                if (idx >= 0) crops[idx] = crop;
                else crops.Add(crop);
                break;
            }
            case 2: // water / speed up -> mature immediately
            {
                if (idx >= 0)
                    crops[idx] = crops[idx] with { FinishTime = nowUnix };
                break;
            }
            case 3: // harvest
            {
                uint cropId = idx >= 0 ? crops[idx].CropId : param;
                if (idx >= 0) crops.RemoveAt(idx);
                if (cropId != 0)
                    items = AddStorageItem(items, cropId, 5, maxSlots);
                items = AddStorageItem(items, SealItemId, 15, maxSlots);
                farmGold += 100u;
                playPoint += 25u;
                break;
            }
            case 4: // remove
            {
                if (idx >= 0) crops.RemoveAt(idx);
                break;
            }
        }

        return state with
        {
            Crops = crops.ToImmutableArray(),
            StorageItems = items,
            FarmGold = farmGold,
            PlayPoint = playPoint
        };
    }

    public static Client110DungeonAndLifeState ApplyShopBuy(
        Client110DungeonAndLifeState state,
        uint itemId,
        uint count)
    {
        uint qty = Math.Clamp(count, 1u, 999u);
        byte maxSlots = GetStorageSlotCount(state.StorageExpandLevel);
        var items = AddStorageItem(state.StorageItems, itemId, qty, maxSlots);
        return state with { StorageItems = items };
    }

    public static (Client110DungeonAndLifeState Next, uint FishItemId, uint FishSize) ApplyFishing(
        Client110DungeonAndLifeState state,
        uint seed)
    {
        uint fishId = FishItemPool[(int)(seed % (uint)FishItemPool.Length)];
        uint fishSize = 20u + (seed * 37u) % 80u;
        byte maxSlots = GetStorageSlotCount(state.StorageExpandLevel);
        var items = AddStorageItem(state.StorageItems, fishId, 1, maxSlots);
        items = AddStorageItem(items, SealItemId, 10, maxSlots);
        var next = state with
        {
            StorageItems = items,
            FarmGold = state.FarmGold + 50u,
            PlayPoint = state.PlayPoint + 15u
        };
        return (next, fishId, fishSize);
    }

    public static (Client110DungeonAndLifeState Next, byte IsUpgradeFlag) ApplyBuild(
        Client110DungeonAndLifeState state,
        uint action,
        byte buildCategory,
        uint slot0Id,
        uint slot1Id,
        uint slot2Id,
        uint objectId,
        uint posX,
        uint posY,
        uint oldPosX,
        uint oldPosY)
    {
        if (action is < 1 or > 4 || buildCategory is < 1 or > 3)
            throw new InvalidDataException("Invalid 110CN dungeon-and-life build action or category");

        if (buildCategory == 1)
        {
            var next = state with
            {
                AppearanceSlot0 = slot0Id == UnchangedAppearanceSlot ? state.AppearanceSlot0 : slot0Id,
                AppearanceSlot1 = slot1Id == UnchangedAppearanceSlot ? state.AppearanceSlot1 : slot1Id,
                AppearanceSlot2 = slot2Id == UnchangedAppearanceSlot ? state.AppearanceSlot2 : slot2Id
            };
            return (next, 0);
        }

        if (buildCategory == 2)
        {
            var list = state.Buildings.IsDefault ? [] : state.Buildings.ToList();
            byte isUpgrade = 0;
            uint playPoint = state.PlayPoint;
            switch (action)
            {
                case 1 or 4:
                {
                    int storedIdx = list.FindIndex(b => b.BuildingId == objectId && b.IsStored != 0);
                    if (storedIdx >= 0)
                    {
                        list[storedIdx] = list[storedIdx] with { PosX = posX, PosY = posY, IsStored = 0 };
                    }
                    else
                    {
                        int samePos = list.FindIndex(b => b.BuildingId == objectId && b.PosX == posX && b.PosY == posY && b.IsStored == 0);
                        if (samePos < 0 && list.Count < MaxBuildings)
                            list.Add(new Client110DnlBuilding(objectId, posX, posY, Level: 1, IsStored: 0));
                    }
                    break;
                }
                case 2:
                {
                    if (oldPosX == 0 && oldPosY == 0)
                    {
                        isUpgrade = 1;
                        int idx = list.FindIndex(b => b.BuildingId == objectId && b.PosX == posX && b.PosY == posY && b.IsStored == 0);
                        if (idx < 0)
                            idx = list.FindIndex(b => b.BuildingId == objectId && b.IsStored == 0);
                        if (idx >= 0)
                            list[idx] = list[idx] with { Level = checked(list[idx].Level + 1) };
                        else if (list.Count < MaxBuildings)
                            list.Add(new Client110DnlBuilding(objectId, posX, posY, Level: 2, IsStored: 0));
                        playPoint += 50u;
                    }
                    else
                    {
                        int idx = list.FindIndex(b => b.BuildingId == objectId && b.PosX == oldPosX && b.PosY == oldPosY && b.IsStored == 0);
                        if (idx < 0)
                            idx = list.FindIndex(b => b.BuildingId == objectId && b.IsStored == 0);
                        if (idx >= 0)
                            list[idx] = list[idx] with { PosX = posX, PosY = posY };
                        else if (list.Count < MaxBuildings)
                            list.Add(new Client110DnlBuilding(objectId, posX, posY, Level: 1, IsStored: 0));
                    }
                    break;
                }
                case 3:
                {
                    int idx = list.FindIndex(b => b.BuildingId == objectId && b.PosX == posX && b.PosY == posY && b.IsStored == 0);
                    if (idx < 0)
                        idx = list.FindIndex(b => b.BuildingId == objectId && b.IsStored == 0);
                    if (idx >= 0)
                        list.RemoveAt(idx);
                    break;
                }
            }
            return (state with { Buildings = list.ToImmutableArray(), PlayPoint = playPoint }, isUpgrade);
        }

        // buildCategory == 3 (decorations)
        {
            var list = state.Decorations.IsDefault ? [] : state.Decorations.ToList();
            switch (action)
            {
                case 1 or 4:
                {
                    int samePos = list.FindIndex(d => d.DecoId == objectId && d.PosX == posX && d.PosY == posY);
                    if (samePos < 0 && list.Count < MaxDecorations)
                        list.Add(new Client110DnlDecoration(objectId, posX, posY));
                    break;
                }
                case 2:
                {
                    int idx = list.FindIndex(d => d.DecoId == objectId && d.PosX == oldPosX && d.PosY == oldPosY);
                    if (idx < 0)
                        idx = list.FindIndex(d => d.DecoId == objectId);
                    if (idx >= 0)
                        list[idx] = list[idx] with { PosX = posX, PosY = posY };
                    else if (list.Count < MaxDecorations)
                        list.Add(new Client110DnlDecoration(objectId, posX, posY));
                    break;
                }
                case 3:
                {
                    int idx = list.FindIndex(d => d.DecoId == objectId && d.PosX == posX && d.PosY == posY);
                    if (idx < 0)
                        idx = list.FindIndex(d => d.DecoId == objectId);
                    if (idx >= 0)
                        list.RemoveAt(idx);
                    break;
                }
            }
            return (state with { Decorations = list.ToImmutableArray() }, 0);
        }
    }

    public static Client110DungeonAndLifeState ApplyRemoveTree(Client110DungeonAndLifeState state, byte treeObjectId)
    {
        var trees = state.RemovedTrees.IsDefault ? ImmutableArray<byte>.Empty : state.RemovedTrees;
        if (trees.Contains(treeObjectId))
            return state;
        return state with { RemovedTrees = trees.Add(treeObjectId).Sort() };
    }
}
