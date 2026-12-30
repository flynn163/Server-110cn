using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Serve100.Game;

/// <summary>
/// 110 级白图紧急任务（SuddenDungeonMissionSystem）单条奖励配置（物品模板 ID + 数量）。
/// 对应 PVF `suddendungeonmissionsystem.etc` 的 `[base reward]` 与 `[etc reward]`。
/// </summary>
public sealed record LocalSuddenDungeonMissionRewardItem(uint ItemId, uint Count);

/// <summary>
/// 110 级白图紧急任务单个任务条目（0..5，对应地图 400004860..400004865）。
/// </summary>
public sealed record LocalSuddenDungeonMissionEntry(
    int MissionIndex,
    uint MapId,
    uint PassiveObjectId,
    uint AppearWeight,
    ImmutableArray<LocalSuddenDungeonMissionRewardItem> BaseRewards,
    ImmutableDictionary<byte, ImmutableArray<LocalSuddenDungeonMissionRewardItem>> EtcRewardsByDifficulty);

/// <summary>
/// 挂在 8 大 110 白图 `LocalDungeonDefinition` 上的紧急任务静态配置（来自 PVF `suddendungeonmissionsystem.etc`）。
/// </summary>
public sealed record LocalSuddenDungeonMissionConfig(
    byte DummyX,
    byte DummyY,
    byte PortalX,
    byte PortalY,
    uint AppearProbability,
    ImmutableArray<LocalSuddenDungeonMissionEntry> Missions);

/// <summary>
/// 单次副本进程冻结后的紧急任务实例（由进图 `seed` 确定性抽中，单人/组队全员一致）。
/// </summary>
public sealed record LocalSuddenDungeonMissionActive(
    int MissionIndex,
    uint MapId,
    byte PortalX,
    byte PortalY,
    byte DummyX,
    byte DummyY,
    ImmutableArray<LocalSuddenDungeonMissionRewardItem> Rewards);

/// <summary>
/// 紧急任务通关发奖投影载荷（用于 `Client110DungeonModule.Combat` 下发 N13 / 邮件红点 + N2175）。
/// </summary>
public sealed record LocalSuddenDungeonMissionRewardOutcome(
    bool DeliveredToInventory,
    ImmutableArray<LocalSuddenDungeonMissionRewardItem> Items,
    long MailId = 0);

/// <summary>
/// 110CN 紧急任务（SuddenDungeonMissionSystem）规则与进图/通关发奖状态机。
/// </summary>
public static class LocalSuddenDungeonMissionRules
{
    // 只认入场时构造的完整不可变实例。重连按原种子重新调用 ApplyEntry，重新绑定，
    // 不向存档或网络写入资源图。修改房间、传送门或奖励得到的新实例没有此绑定。
    private sealed record EntrySource(LocalDungeonDefinition Definition, uint Seed);
    private static readonly ConditionalWeakTable<LocalDungeonDefinition, EntrySource> Sources = new();

    internal static LocalDungeonDefinition? PreparedSource(LocalDungeonDefinition definition, uint? seed = null)
        => definition.SuddenMission is null ? definition
            : Sources.TryGetValue(definition, out var source) && (seed is null || source.Seed == seed)
                ? source.Definition : null;

    public const uint DummyMapId = 400004859u;
    public const uint ClearDummyCode = 407003631u;
    public const uint ProbabilityScale = 100000u;
    public const uint MinMissionMapId = 400004860u;
    public const uint MaxMissionMapId = 400004865u;

    public static string RewardReceiptKey(Guid runId) => $"sudden-mission-reward:{runId:N}";
    public static string MailDeliveryKey(Guid runId) => $"sudden-mission-mail:{runId:N}";

    /// <summary>
    /// 进图时按 `seed` 确定性判定是否触发紧急任务，若触发则把任务房 `(DummyX, DummyY)` 与双向传送门
    /// `(PortalX, PortalY) &lt;-&gt; (DummyX, DummyY)` 挂入本次运行的 `LocalDungeonDefinition`。
    /// </summary>
    public static LocalDungeonDefinition ApplyEntry(LocalDungeonDefinition definition, uint seed)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.SuddenMission is not null || definition.SuddenMissionConfig is not { } config)
            return definition;
        if (config.AppearProbability == 0 || config.Missions.IsDefaultOrEmpty)
            return definition;

        // 防止已有同坐标房间导致 LocalDungeonNavigation.BuildLayout 冲突
        if (definition.Rooms.Any(r => r.X == config.DummyX && r.Y == config.DummyY)
            || (definition.Start.X == config.DummyX && definition.Start.Y == config.DummyY))
            return definition;

        // 入口传送门所在房必须存在于当前迷宫布局中
        if (!definition.Rooms.Any(r => r.X == config.PortalX && r.Y == config.PortalY)
            && !(definition.Start.X == config.PortalX && definition.Start.Y == config.PortalY))
            return definition;

        uint appearRoll = MixSeed(seed, 0x53444D31u) % ProbabilityScale;
        if (appearRoll >= config.AppearProbability)
            return definition;

        ulong totalWeight = 0;
        foreach (var entry in config.Missions)
            totalWeight += entry.AppearWeight;
        if (totalWeight == 0)
            return definition;

        ulong missionRoll = MixSeed(seed, 0x53444D32u) % totalWeight;
        LocalSuddenDungeonMissionEntry? selected = null;
        foreach (var entry in config.Missions)
        {
            if (missionRoll < entry.AppearWeight)
            {
                selected = entry;
                break;
            }
            missionRoll -= entry.AppearWeight;
        }
        selected ??= config.Missions[0];

        var rewards = ImmutableArray.CreateBuilder<LocalSuddenDungeonMissionRewardItem>();
        if (!selected.BaseRewards.IsDefaultOrEmpty)
        {
            foreach (var r in selected.BaseRewards)
                if (r.ItemId != 0 && r.Count != 0)
                    rewards.Add(r);
        }
        if (selected.EtcRewardsByDifficulty.TryGetValue(definition.Difficulty, out var diffRewards)
            && !diffRewards.IsDefaultOrEmpty)
        {
            foreach (var r in diffRewards)
                if (r.ItemId != 0 && r.Count != 0)
                    rewards.Add(r);
        }

        // 任务房仅含 1 只隐藏清场傀儡 407003631（[fixed][cinematic][normal]），BlocksRoom=false 以允许超时失败时仍可经传送门返回主图。
        var missionRoom = new LocalDungeonRoom(
            config.DummyX,
            config.DummyY,
            selected.MapId,
            [new LocalDungeonMonster(ClearDummyCode, 1, 0, BlocksRoom: false)],
            Gates: 0);

        var active = new LocalSuddenDungeonMissionActive(
            selected.MissionIndex,
            selected.MapId,
            config.PortalX,
            config.PortalY,
            config.DummyX,
            config.DummyY,
            rewards.ToImmutable());

        var warps = definition.Warps
            .Add(new LocalDungeonWarp(config.PortalX, config.PortalY, config.DummyX, config.DummyY))
            .Add(new LocalDungeonWarp(config.DummyX, config.DummyY, config.PortalX, config.PortalY));

        var expanded = definition with
        {
            Rooms = definition.Rooms.Add(missionRoom),
            Warps = warps,
            SuddenMission = active
        };
        Sources.Add(expanded, new(definition, seed));
        return expanded;
    }

    public static bool IsClearDummy(LocalDungeonDefinition? definition, LocalDungeonRoom? room, LocalDungeonMonster monster)
        => definition?.SuddenMission is { } active
            && room is not null
            && room.X == active.DummyX
            && room.Y == active.DummyY
            && room.MapId == active.MapId
            && monster.Code == ClearDummyCode;

    public static bool IsClearDummyReport(uint dungeonId, uint mapId, uint monsterCode, LocalDungeonDeathCommand report)
        => dungeonId != 0
            && mapId is >= MinMissionMapId and <= MaxMissionMapId
            && monsterCode == ClearDummyCode
            && !report.GmAuthorized
            && LocalDungeonCombatRules.BodyMatches(report);

    /// <summary>
    /// 在紧急任务清场傀儡 `407003631` 销毁提交时发放奖励（优先进背包，背包满时自动转系统邮件，带幂等收据防重发）。
    /// </summary>
    public static (LocalCharacter Character, LocalAssetsSnapshot Assets, LocalSuddenDungeonMissionRewardOutcome? Outcome) TryGrantCompletionRewards(
        LocalAccountSnapshot account,
        LocalCharacter character,
        LocalAssetsSnapshot assets,
        LocalDungeonState run,
        Func<uint, LocalItemTemplate?>? templateLookup,
        DateTimeOffset now)
    {
        if (run.Definition?.SuddenMission is not { } active || active.Rewards.IsDefaultOrEmpty || templateLookup is null)
            return (character, assets, null);

        string receiptKey = RewardReceiptKey(run.RunId);
        if (assets.Receipts.ContainsKey(receiptKey))
            return (character, assets, null);

        var grants = ImmutableArray.CreateBuilder<LocalAssetGrant>();
        var resolvedItems = ImmutableArray.CreateBuilder<LocalSuddenDungeonMissionRewardItem>();
        foreach (var reward in active.Rewards)
        {
            if (reward.ItemId == 0 || reward.Count == 0)
                continue;
            var template = templateLookup(reward.ItemId);
            if (template is null || !LocalItemRules.ValidTemplate(template))
                continue;
            grants.Add(new LocalAssetGrant(template, reward.Count, new(0, 0)));
            resolvedItems.Add(reward);
        }

        if (grants.Count == 0)
            return (character, assets, null);

        var grantArray = grants.ToImmutable();
        var itemArray = resolvedItems.ToImmutable();
        string inputJson = JsonSerializer.Serialize(new { run.RunId, active.MissionIndex, active.MapId, Items = itemArray });

        try
        {
            var bagAssets = LocalAssetMutations.PlanChange(
                account,
                assets,
                [],
                grantArray,
                new(),
                new(receiptKey, inputJson, "bag"),
                character);
            return (character, bagAssets, new LocalSuddenDungeonMissionRewardOutcome(DeliveredToInventory: true, itemArray));
        }
        catch (InvalidDataException)
        {
            // 背包已满时回退到系统邮件发放，与官方客户端 N2175 byte[5]=0 提示一致
            string mailKey = MailDeliveryKey(run.RunId);
            var draft = new LocalSystemMailDraft(
                "紧急任务",
                "紧急任务奖励",
                "背包空间不足，紧急任务奖励已通过邮件发放。",
                0,
                grantArray);
            var delivery = LocalMailboxRules.Deliver(
                character.Id,
                character.Gameplay.Mailbox,
                mailKey,
                draft,
                checked((uint)Math.Max(0, now.ToUnixTimeSeconds())));
            var nextCharacter = character with { Gameplay = character.Gameplay with { Mailbox = delivery.Next } };
            var mailAssets = LocalReceiptChanges.Add(
                assets,
                new(receiptKey, inputJson, $"mail:{delivery.MailId}"));
            return (nextCharacter, mailAssets, new LocalSuddenDungeonMissionRewardOutcome(DeliveredToInventory: false, itemArray, delivery.MailId));
        }
    }

    private static uint MixSeed(uint seed, uint salt)
    {
        uint x = seed ^ salt;
        x ^= x >> 16;
        x *= 0x7FEB352Du;
        x ^= x >> 15;
        x *= 0x846CA68Bu;
        x ^= x >> 16;
        return x;
    }
}
