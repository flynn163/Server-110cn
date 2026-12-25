using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record Client110ChnWeeklyMissionDefinition(
    int Id,
    int Type,
    int Value,
    ImmutableArray<uint> ValueList,
    ImmutableArray<string> DungeonTypes,
    int ClearTarget,
    uint RewardItemId,
    uint RewardCount);

public sealed record Client110ChnWeeklyMissionCategory(
    int CategoryId,
    ImmutableDictionary<int, ImmutableArray<int>> SelectGroups);

public sealed record Client110ChnWeeklyMissionCatalogData(
    int LimitLevel,
    ushort OpenQuestId,
    ImmutableDictionary<int, Client110ChnWeeklyMissionDefinition> Missions,
    ImmutableDictionary<int, Client110ChnWeeklyMissionCategory> Categories,
    ImmutableDictionary<uint, LocalItemTemplate> RewardTemplates,
    ImmutableDictionary<uint, ImmutableHashSet<string>> DungeonTypesById,
    ImmutableHashSet<uint> ProperDungeonIds)
{
    public static Client110ChnWeeklyMissionCatalogData Empty { get; } = new(
        LimitLevel: 96,
        OpenQuestId: 8734,
        Missions: ImmutableDictionary<int, Client110ChnWeeklyMissionDefinition>.Empty,
        Categories: ImmutableDictionary<int, Client110ChnWeeklyMissionCategory>.Empty,
        RewardTemplates: ImmutableDictionary<uint, LocalItemTemplate>.Empty,
        DungeonTypesById: ImmutableDictionary<uint, ImmutableHashSet<string>>.Empty,
        ProperDungeonIds: ImmutableHashSet<uint>.Empty);

    public bool HardSirocoEnabled { get; init; }
    public bool IsEnabled => Missions is { Count: > 0 } && Categories is { Count: > 0 };

    public Client110ChnWeeklyMissionDefinition? GetMission(int id)
        => Missions is not null && Missions.TryGetValue(id, out var m) ? m : null;

    public Client110ChnWeeklyMissionCategory? GetCategory(int categoryId)
        => Categories is not null && Categories.TryGetValue(categoryId, out var c) ? c : null;

    public LocalItemTemplate? GetRewardTemplate(uint templateId)
        => RewardTemplates is not null && RewardTemplates.TryGetValue(templateId, out var tpl) ? tpl : null;
}

public sealed record Client110ChnWeeklyMissionSlotState(
    ushort MissionId,
    ushort Progress,
    bool IsCleared);

public sealed record Client110ChnWeeklyMissionCharacterState(
    ushort CharacterId,
    string CharacterName,
    byte ServerGroup,
    int Category,
    bool IsRewarded,
    ImmutableArray<Client110ChnWeeklyMissionSlotState> Slots)
{
    public Client110ChnWeeklyMissionCharacterState Normalize()
    {
        var normalizedSlots = Slots.IsDefault
            ? ImmutableArray<Client110ChnWeeklyMissionSlotState>.Empty
            : Slots;
        return this with
        {
            CharacterName = CharacterName ?? string.Empty,
            ServerGroup = ServerGroup == 0 ? (byte)1 : ServerGroup,
            Slots = normalizedSlots
        };
    }

    public bool IsAllCleared()
    {
        if (Slots.IsDefault || Slots.Length < 4)
            return false;
        for (int i = 0; i < 4; i++)
        {
            if (Slots[i].MissionId == 0 || !Slots[i].IsCleared)
                return false;
        }
        return true;
    }
}

public sealed record Client110ChnWeeklyMissionState(
    long WeeklyCycleId,
    ImmutableArray<Client110ChnWeeklyMissionCharacterState> Characters,
    long OperationSequence)
{
    public const int MaxCharactersPerWeek = 3;

    public static Client110ChnWeeklyMissionState Empty { get; } = new(
        WeeklyCycleId: 0,
        Characters: ImmutableArray<Client110ChnWeeklyMissionCharacterState>.Empty,
        OperationSequence: 0);

    public Client110ChnWeeklyMissionState Normalize()
    {
        if (Characters.IsDefault)
            return this with { Characters = ImmutableArray<Client110ChnWeeklyMissionCharacterState>.Empty };
        var builder = ImmutableArray.CreateBuilder<Client110ChnWeeklyMissionCharacterState>(Characters.Length);
        foreach (var ch in Characters)
        {
            if (ch is not null && ch.CharacterId > 0)
                builder.Add(ch.Normalize());
        }
        return this with { Characters = builder.ToImmutable() };
    }

    public Client110ChnWeeklyMissionCharacterState? FindCharacter(ushort characterId)
    {
        if (Characters.IsDefault)
            return null;
        for (int i = 0; i < Characters.Length; i++)
        {
            if (Characters[i].CharacterId == characterId)
                return Characters[i];
        }
        return null;
    }
}

public enum Client110ChnWeeklyMissionOperation
{
    Sync = 0,
    SelectMissions = 1,
    RecordDungeonClear = 2,
    ClaimReward = 3
}

public sealed record Client110ChnWeeklyMissionCommand(
    ushort Sequence,
    Client110ChnWeeklyMissionOperation Operation,
    int Category = 0,
    int[]? MissionIds = null,
    uint DungeonId = 0,
    bool IsWeiyangDungeon = false,
    bool IsChallengeMode = false,
    byte RubyFloor = 0,
    string? ExplicitDungeonType = null,
    int RaidModeKind = 0) : SessionCommand;

public sealed record Client110ChnWeeklyMissionPlan(
    Client110ChnWeeklyMissionCommand Request,
    Client110ChnWeeklyMissionState Previous,
    Client110ChnWeeklyMissionState Next,
    LocalCharacter? Character,
    LocalAssetsSnapshot? Assets,
    long NowUnixSeconds,
    bool MailDelivered,
    int ErrorCode = 0);

public sealed record Client110ChnWeeklyMissionOutcome(
    bool Accepted,
    Client110ChnWeeklyMissionState State,
    string Reason = "",
    int ErrorCode = 0,
    LocalAccountSnapshot? Account = null,
    LocalAssetsSnapshot? Before = null,
    LocalAssetsSnapshot? Assets = null,
    bool MailDelivered = false,
    bool ProgressChanged = false) : IModuleOutcome
{
    public string Status => Accepted ? "Applied" : "Rejected";
    public ImmutableArray<IModuleState> StateChanges => Accepted && Account is not null && Assets is not null && (ProgressChanged || MailDelivered)
        ? [Account, Assets]
        : [];
}

public interface IClient110ChnWeeklyMissionStore
{
    Task<Client110ChnWeeklyMissionState?> ReadClient110ChnWeeklyMissionAsync(
        LocalAccountSnapshot account,
        CancellationToken token);

    ValueTask<IPreparedLocalAssetsWrite> PrepareClient110ChnWeeklyMissionAsync(
        LocalAccountSnapshot expected,
        LocalAssetsSnapshot? before,
        Client110ChnWeeklyMissionPlan plan,
        CancellationToken token);
}

/// <summary>
/// 110CN 国服每周任务系统（EventId=2548, etc/chn_weeklymissionsystem.etc）纯规则引擎：
/// - 周期重置：UTC+8 每周四 06:00 清空本周角色与任务记录；
/// - 账号限制：每周最多 3 名角色各自独立选定 1 个阶段（1..5）及 4 个不重复分组任务；
/// - 进度推进：完整支持 etc/chn_weeklymissionsystem.etc 全部 type 0..14 任务；
/// - 领奖事务：4 个任务全部完成后响应 C680(2548)，原子将 4 份任务奖励礼盒邮寄至角色邮箱并置 IsRewarded=true。
/// </summary>
public static class Client110ChnWeeklyMissionRules
{
    public const string MailSender = "每周任务";
    public const string MailTitle = "每周任务奖励";
    public const string MailBody = "已完成本周全部每周任务，请查收任务奖励！";

    public const int RaidModeNormal = 1;
    public const int RaidModeGuideOrSquad = 2;
    public const int RaidModeHard = 3;
    public const string HardSirocoUnavailable = "本服未开放困难希洛克，请改选同组其他任务。";

    private static bool IsBlocked(Client110ChnWeeklyMissionSlotState slot, Client110ChnWeeklyMissionCatalogData catalog)
        => !catalog.HardSirocoEnabled && !slot.IsCleared && catalog.GetMission(slot.MissionId)?.Type == 12;

    public static bool NeedsReselection(Client110ChnWeeklyMissionCharacterState? entry, Client110ChnWeeklyMissionCatalogData catalog)
        => entry is { IsRewarded: false, Slots.Length: 4 } && entry.Slots.Any(slot => IsBlocked(slot, catalog));

    private static readonly TimeSpan CnUtcOffset = TimeSpan.FromHours(8);
    // 2023-09-21 06:00:00 +08:00 (Thursday) — 与全服周常统一的周四 06:00 基准点
    private static readonly DateTimeOffset WeeklyAnchor = new(2023, 9, 21, 6, 0, 0, CnUtcOffset);

    public static long ComputeWeeklyCycleId(DateTimeOffset now)
    {
        double days = (now - WeeklyAnchor).TotalDays;
        return (long)Math.Floor(days / 7.0);
    }

    public static Client110ChnWeeklyMissionState ApplyWeeklyReset(
        Client110ChnWeeklyMissionState? raw,
        DateTimeOffset now)
    {
        var state = (raw ?? Client110ChnWeeklyMissionState.Empty).Normalize();
        long currentWeek = ComputeWeeklyCycleId(now);
        if (state.WeeklyCycleId == currentWeek)
            return state;

        return new Client110ChnWeeklyMissionState(
            WeeklyCycleId: currentWeek,
            Characters: ImmutableArray<Client110ChnWeeklyMissionCharacterState>.Empty,
            OperationSequence: state.OperationSequence);
    }

    public static bool SameState(Client110ChnWeeklyMissionState a, Client110ChnWeeklyMissionState b)
    {
        var na = a.Normalize();
        var nb = b.Normalize();
        if (na.WeeklyCycleId != nb.WeeklyCycleId || na.OperationSequence != nb.OperationSequence)
            return false;
        if (na.Characters.Length != nb.Characters.Length)
            return false;
        for (int i = 0; i < na.Characters.Length; i++)
        {
            var ca = na.Characters[i];
            var cb = nb.Characters[i];
            if (ca.CharacterId != cb.CharacterId
                || !string.Equals(ca.CharacterName, cb.CharacterName, StringComparison.Ordinal)
                || ca.ServerGroup != cb.ServerGroup
                || ca.Category != cb.Category
                || ca.IsRewarded != cb.IsRewarded
                || ca.Slots.Length != cb.Slots.Length)
                return false;
            for (int j = 0; j < ca.Slots.Length; j++)
            {
                if (ca.Slots[j] != cb.Slots[j])
                    return false;
            }
        }
        return true;
    }

    public static (Client110ChnWeeklyMissionPlan? Plan, string Error, int ErrorCode) Plan(
        Client110ChnWeeklyMissionCommand request,
        LocalAccountSnapshot account,
        LocalAssetsSnapshot? before,
        Client110ChnWeeklyMissionState currentRaw,
        Client110ChnWeeklyMissionCatalogData catalog,
        ILocalItemTemplates? fallbackTemplates,
        DateTimeOffset now)
    {
        if (!catalog.IsEnabled)
            return (null, "每周任务配置不可用", 1);

        var selected = account.Selected;
        if (selected is null)
            return (null, "当前未选择角色", 1);

        var previous = currentRaw.Normalize();
        var state = ApplyWeeklyReset(previous, now);
        long nowSec = now.ToUnixTimeSeconds();
        LocalCharacter? nextCharacter = selected;
        LocalAssetsSnapshot? nextAssets = before;
        bool mailDelivered = false;

        switch (request.Operation)
        {
            case Client110ChnWeeklyMissionOperation.Sync:
            {
                // 如果当前角色已在列表中且改名了，顺带刷新角色名以保持客户端高亮匹配
                var existing = state.FindCharacter(selected.Id);
                if (existing is not null && !string.Equals(existing.CharacterName, selected.Name, StringComparison.Ordinal))
                {
                    state = ReplaceCharacter(state, existing with { CharacterName = selected.Name });
                }
                if (SameState(previous, state))
                {
                    return (new Client110ChnWeeklyMissionPlan(
                        request, previous, state, nextCharacter, nextAssets, nowSec, false), string.Empty, 0);
                }
                state = state with { OperationSequence = previous.OperationSequence + 1 };
                return (new Client110ChnWeeklyMissionPlan(
                    request, previous, state, nextCharacter, nextAssets, nowSec, false), string.Empty, 0);
            }

            case Client110ChnWeeklyMissionOperation.SelectMissions:
            {
                if (selected.Level < catalog.LimitLevel)
                    return (null, $"需要达到 {catalog.LimitLevel} 级才可参与每周任务", 4);

                var existing = state.FindCharacter(selected.Id);
                if (existing is not null && (!NeedsReselection(existing, catalog) || existing.Category != request.Category))
                    return (null, "当前角色本周已接取每周任务", 1);

                if (existing is null && state.Characters.Length >= Client110ChnWeeklyMissionState.MaxCharactersPerWeek)
                    return (null, "本周每周任务参与角色数已达上限（3名）", 2);

                var cat = catalog.GetCategory(request.Category);
                if (cat is null)
                    return (null, $"无效的每周任务阶段: {request.Category}", 1);

                if (request.MissionIds is null || request.MissionIds.Length != 4)
                    return (null, "必须选择 4 个每周任务", 1);

                var slots = ImmutableArray.CreateBuilder<Client110ChnWeeklyMissionSlotState>(4);
                var usedIds = new HashSet<int>();
                for (int i = 0; i < 4; i++)
                {
                    int groupId = i + 1;
                    int missionId = request.MissionIds[i];
                    if (!cat.SelectGroups.TryGetValue(groupId, out var allowed) || !allowed.Contains(missionId))
                        return (null, $"第 {groupId} 组任务 {missionId} 不属于阶段 {request.Category}", 1);
                    if (catalog.GetMission(missionId) is not { } definition)
                        return (null, $"未知每周任务 ID: {missionId}", 1);
                    if (!usedIds.Add(missionId))
                        return (null, $"重复选择了任务 {missionId}", 1);
                    if (existing is not null && !IsBlocked(existing.Slots[i], catalog))
                    {
                        if (existing.Slots[i].MissionId != missionId)
                            return (null, "只能替换未开放的困难希洛克任务，其他选项须保持不变。", 1);
                        slots.Add(existing.Slots[i]);
                        continue;
                    }
                    if (definition.Type == 12 && !catalog.HardSirocoEnabled)
                        return (null, HardSirocoUnavailable, 1);
                    slots.Add(new Client110ChnWeeklyMissionSlotState(checked((ushort)missionId), 0, false));
                }

                var entry = new Client110ChnWeeklyMissionCharacterState(
                    CharacterId: selected.Id,
                    CharacterName: selected.Name,
                    ServerGroup: existing?.ServerGroup ?? 1,
                    Category: cat.CategoryId,
                    IsRewarded: false,
                    Slots: slots.ToImmutable());

                state = ReplaceCharacter(state, entry) with { OperationSequence = previous.OperationSequence + 1 };
                return (new Client110ChnWeeklyMissionPlan(
                    request, previous, state, nextCharacter, nextAssets, nowSec, false), string.Empty, 0);
            }

            case Client110ChnWeeklyMissionOperation.RecordDungeonClear:
            {
                state = RecordClear(previous, selected.Id, selected.Name, request, catalog, now);
                return (new Client110ChnWeeklyMissionPlan(
                    request, previous, state, nextCharacter, nextAssets, nowSec, false), string.Empty, 0);
            }

            case Client110ChnWeeklyMissionOperation.ClaimReward:
            {
                var entry = state.FindCharacter(selected.Id);
                if (entry is null)
                    return (null, "当前角色本周未接取每周任务", 1);
                if (entry.IsRewarded)
                    return (null, "本周每周任务奖励已领取", 2);
                if (!entry.IsAllCleared())
                    return (null, "尚未完成本周全部 4 个每周任务", 3);

                var workingCharacter = selected;
                for (int i = 0; i < entry.Slots.Length; i++)
                {
                    var slot = entry.Slots[i];
                    var def = catalog.GetMission(slot.MissionId);
                    if (def is null || def.RewardItemId == 0 || def.RewardCount == 0)
                        continue;

                    var tpl = catalog.GetRewardTemplate(def.RewardItemId)
                        ?? fallbackTemplates?.Get(def.RewardItemId)
                        ?? throw new InvalidDataException($"每周任务奖励道具模板 {def.RewardItemId} 不可用");
                    var grant = LocalGiftBoxRules.Grant(tpl, def.RewardCount, now);
                    string keySuffix = $"chn-weekly-2548:w{state.WeeklyCycleId}:c{selected.Id}:s{i}:m{def.Id}";
                    var draft = new LocalSystemMailDraft(MailSender, MailTitle, MailBody, 0, [grant]);
                    var delivery = LocalMailboxRules.Deliver(
                        workingCharacter.Id,
                        workingCharacter.Gameplay.Mailbox,
                        keySuffix,
                        draft,
                        checked((uint)nowSec));
                    workingCharacter = workingCharacter with
                    {
                        Gameplay = workingCharacter.Gameplay with { Mailbox = delivery.Next }
                    };
                    if (delivery.Created)
                        mailDelivered = true;
                }

                nextCharacter = workingCharacter;
                state = ReplaceCharacter(state, entry with
                {
                    CharacterName = selected.Name,
                    IsRewarded = true
                });
                state = state with { OperationSequence = previous.OperationSequence + 1 };

                return (new Client110ChnWeeklyMissionPlan(
                    request, previous, state, nextCharacter, nextAssets, nowSec, mailDelivered), string.Empty, 0);
            }

            default:
                return (null, $"不支持的每周任务操作: {request.Operation}", 1);
        }
    }

    public static Client110ChnWeeklyMissionCommand DungeonClear(ushort sequence, LocalDungeonState run)
    {
        uint id = run.Definition?.Id ?? 0;
        return new(sequence, Client110ChnWeeklyMissionOperation.RecordDungeonClear, DungeonId: id,
            IsWeiyangDungeon: run.WeiyangEntry is not null, IsChallengeMode: run.EvildomChallengeProof is not null,
            RubyFloor: run.RubyEntry?.Floor ?? (LocalRubyCurse.Supported(id) ? LocalRubyCurse.Floor(id) : (byte)0));
    }

    // Shared settlement has already validated and locked the account and the participant.
    // A late completion from an older week must never erase the new week's selections.
    public static Client110ChnWeeklyMissionState RecordClear(
        Client110ChnWeeklyMissionState previous, ushort characterId, string? name,
        Client110ChnWeeklyMissionCommand request, Client110ChnWeeklyMissionCatalogData catalog, DateTimeOffset now)
    {
        if (request.Operation != Client110ChnWeeklyMissionOperation.RecordDungeonClear ||
            !catalog.IsEnabled || previous.WeeklyCycleId > ComputeWeeklyCycleId(now))
            return previous;
        var state = ApplyWeeklyReset(previous, now);
        if (state.FindCharacter(characterId) is { IsRewarded: false } entry)
        {
            var slots = entry.Slots.ToBuilder();
            bool changed = false;
            for (int i = 0; i < slots.Count; i++)
            {
                var slot = slots[i];
                if (slot.IsCleared || catalog.GetMission(slot.MissionId) is not { } def)
                    continue;
                int value = EvaluateNextProgress(def, slot.Progress, request, catalog);
                if (value == slot.Progress)
                    continue;
                ushort progress = checked((ushort)Math.Clamp(value, 0, Math.Max(1, def.ClearTarget)));
                slots[i] = slot with { Progress = progress, IsCleared = progress >= def.ClearTarget };
                changed = true;
            }
            if (changed)
                state = ReplaceCharacter(state, entry with { CharacterName = name ?? entry.CharacterName, Slots = slots.ToImmutable() });
        }
        return SameState(previous, state) ? previous : state with { OperationSequence = previous.OperationSequence + 1 };
    }

    /// <summary>
    /// 按 etc/chn_weeklymissionsystem.etc 的 15 种 [type] (0..14) 精确计算本次副本通关后的新进度。
    /// </summary>
    public static int EvaluateNextProgress(
        Client110ChnWeeklyMissionDefinition def,
        ushort currentProgress,
        Client110ChnWeeklyMissionCommand evt,
        Client110ChnWeeklyMissionCatalogData catalog)
    {
        if (currentProgress >= def.ClearTarget)
            return currentProgress;

        bool matched = false;
        switch (def.Type)
        {
            case 0: // 指定 dungeon type 通关（代号希望、眩惑之塔、风暴航路、未央幻境）
            case 5: // 指定 dungeon type 特殊奖励次数（根特皇宫、记忆之地/无底坑道、黑魔痕迹、暗黑神殿/痛苦地下室）
                matched = MatchesAnyDungeonType(def.DungeonTypes, evt, catalog);
                break;

            case 1: // 推荐地下城（任务 7 / 35：100~110 级推荐地下城均计入）
                matched = evt.DungeonId > 0 && catalog.ProperDungeonIds.Contains(evt.DungeonId);
                break;

            case 2: // 每周地下城（任务 5：扭曲世界的次元）
                matched = MatchesExplicitType(evt, "weekly dungeon")
                    || evt.DungeonId is 8540u or 8541u or 8542u or 8543u or 8544u or 8545u;
                break;

            case 3: // 魔界大战/洞察之眼/超时空漩涡/普雷（含单人/引导模式）
                matched = MatchesAnyDungeonType(def.DungeonTypes, evt, catalog);
                break;

            case 4: // 魔界大战/洞察之眼/超时空/普雷/希洛克普通模式
                matched = MatchesAnyDungeonType(def.DungeonTypes, evt, catalog)
                    && (evt.RaidModeKind == 0 || evt.RaidModeKind == RaidModeNormal);
                break;

            case 6: // 挑战模式（任务 27）
                matched = evt.IsChallengeMode
                    || evt.DungeonId is 100000199u or 100000209u or 100000210u or 100000211u
                        or 100000212u or 100000214u or 100000215u;
                break;

            case 7: // 被深渊蚕食的圣殿（任务 11）
                matched = evt.DungeonId == 100000213u
                    || MatchesExplicitType(evt, "oculus abysm");
                break;

            case 8: // 黑色魔物的庭院第 5 层（任务 28）
                matched = evt.DungeonId == 9651u
                    || MatchesAnyDungeonType(def.DungeonTypes, evt, catalog);
                break;

            case 9: // 红玉的诅咒：通关指定层数及以上（任务 18~22, 29~31）
            {
                byte floor = evt.RubyFloor;
                if (floor == 0 && LocalRubyCurse.Supported(evt.DungeonId))
                    floor = LocalRubyCurse.Floor(evt.DungeonId);
                if (floor > 0)
                {
                    int targetFloor = Math.Max(1, def.ClearTarget);
                    int nextVal = Math.Max(currentProgress, Math.Min((int)floor, targetFloor));
                    return nextVal;
                }
                return currentProgress;
            }

            case 10: // 无相冥渊第 3~5 狱（任务 16）
                matched = evt.DungeonId is 100000159u or 100000160u or 100000161u
                    || MatchesAnyDungeonType(def.DungeonTypes, evt, catalog);
                break;

            case 11: // 希洛克攻坚战（引导/小队）（任务 32）
                matched = MatchesAnyDungeonType(def.DungeonTypes, evt, catalog)
                    && (evt.RaidModeKind == RaidModeGuideOrSquad
                        || evt.DungeonId is 100000387u or 100000388u or 100000516u or 100000517u);
                break;

            case 12: // 希洛克攻坚战（困难）（任务 34）
                matched = MatchesAnyDungeonType(def.DungeonTypes, evt, catalog)
                    && evt.RaidModeKind == RaidModeHard;
                break;

            case 13: // 流放者山脉（任务 36：[value list] 100000386 100000381）
            case 14: // 希洛克征战模式（任务 37：[value list] 100000539）
                matched = (!def.ValueList.IsDefaultOrEmpty && def.ValueList.Contains(evt.DungeonId))
                    || MatchesAnyDungeonType(def.DungeonTypes, evt, catalog);
                break;
        }

        return matched ? Math.Min(def.ClearTarget, currentProgress + 1) : currentProgress;
    }

    private static bool MatchesExplicitType(Client110ChnWeeklyMissionCommand evt, string expected)
        => !string.IsNullOrWhiteSpace(evt.ExplicitDungeonType)
           && string.Equals(evt.ExplicitDungeonType.Trim(), expected, StringComparison.OrdinalIgnoreCase);

    private static bool MatchesAnyDungeonType(
        ImmutableArray<string> missionTypes,
        Client110ChnWeeklyMissionCommand evt,
        Client110ChnWeeklyMissionCatalogData catalog)
    {
        if (missionTypes.IsDefaultOrEmpty)
            return false;

        if (!string.IsNullOrWhiteSpace(evt.ExplicitDungeonType))
        {
            string explicitType = evt.ExplicitDungeonType.Trim();
            foreach (string t in missionTypes)
            {
                if (string.Equals(t, explicitType, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        if (evt.IsWeiyangDungeon)
        {
            foreach (string t in missionTypes)
            {
                if (t.StartsWith("miang devil palace", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        if (evt.DungeonId > 0 && catalog.DungeonTypesById.TryGetValue(evt.DungeonId, out var idTypes))
        {
            foreach (string t in missionTypes)
            {
                if (idTypes.Contains(t))
                    return true;
            }
        }

        return false;
    }

    private static Client110ChnWeeklyMissionState ReplaceCharacter(
        Client110ChnWeeklyMissionState state,
        Client110ChnWeeklyMissionCharacterState updated)
    {
        var builder = ImmutableArray.CreateBuilder<Client110ChnWeeklyMissionCharacterState>(state.Characters.Length);
        bool replaced = false;
        for (int i = 0; i < state.Characters.Length; i++)
        {
            if (state.Characters[i].CharacterId == updated.CharacterId)
            {
                builder.Add(updated);
                replaced = true;
            }
            else
            {
                builder.Add(state.Characters[i]);
            }
        }
        if (!replaced)
            builder.Add(updated);
        return state with { Characters = builder.ToImmutable() };
    }
}

public sealed class Client110ChnWeeklyMissionExecutor(
    ILocalAssetsStore assetsStore,
    IClient110ChnWeeklyMissionStore weeklyStore,
    Client110ChnWeeklyMissionCatalogData catalog,
    ILocalItemTemplates? fallbackTemplates,
    ICommandExecutor inner,
    Func<DateTimeOffset>? clock = null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is not Client110ChnWeeklyMissionCommand req)
            return await inner.ExecuteAsync(command, context, token);

        var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        var before = context.Snapshot.Get<LocalAssetsSnapshot>();
        var now = (clock ?? (() => DateTimeOffset.UtcNow))();

        CommandEffect Reject(string reason, int errorCode = 1, Client110ChnWeeklyMissionState? current = null) => new(
            "Client110ChnWeeklyMission",
            new Client110ChnWeeklyMissionOutcome(
                Accepted: false,
                State: Client110ChnWeeklyMissionRules.ApplyWeeklyReset(current, now),
                Reason: reason,
                ErrorCode: errorCode,
                Account: account,
                Before: before,
                Assets: before));

        if (!LocalEntryRules.Owns(account, context.SessionId))
            return Reject("LeaseLost");
        if (account.Selected is null)
            return Reject("Selected character is absent");

        Client110ChnWeeklyMissionState? currentState = null;
        try
        {
            var candidate = before?.BelongsTo(account) == true ? before : null;
            before = await assetsStore.ReadAssetsAsync(account, candidate, token);
            LocalAssetsRules.Validate(before, account);
            currentState = await weeklyStore.ReadClient110ChnWeeklyMissionAsync(account, token);

            var (plan, error, errorCode) = Client110ChnWeeklyMissionRules.Plan(
                req, account, before, currentState ?? Client110ChnWeeklyMissionState.Empty, catalog, fallbackTemplates, now);
            if (plan is null)
                return Reject(error, errorCode, currentState);

            bool progressChanged = !Client110ChnWeeklyMissionRules.SameState(plan.Previous, plan.Next);
            if (!progressChanged && !plan.MailDelivered)
            {
                return new CommandEffect(
                    "Client110ChnWeeklyMission",
                    new Client110ChnWeeklyMissionOutcome(
                        Accepted: true,
                        State: plan.Next,
                        Account: account,
                        Before: before,
                        Assets: before,
                        ProgressChanged: false));
            }

            var write = await weeklyStore.PrepareClient110ChnWeeklyMissionAsync(account, before, plan, token);
            try
            {
                var outcome = new Client110ChnWeeklyMissionOutcome(
                    Accepted: true,
                    State: plan.Next,
                    Account: write.ProposedAccount,
                    Before: before,
                    Assets: write.ProposedAssets,
                    MailDelivered: plan.MailDelivered,
                    ProgressChanged: progressChanged);
                return new CommandEffect(
                    "Client110ChnWeeklyMission",
                    Prepared: new LocalDungeonPreparedEffect(
                        write,
                        new CommandEffect("Client110ChnWeeklyMission", outcome),
                        Reject("PersistenceFailure", 1, currentState)));
            }
            catch
            {
                write.Dispose();
                throw;
            }
        }
        catch (LocalEntryLeaseException) { return Reject("LeaseLost", 1, currentState); }
        catch (LocalEntryPersistenceException ex)
        {
            string detail = ex.InnerException is { } innerEx
                ? $"{innerEx.GetType().Name}: {innerEx.Message}"
                : ex.Message;
            return Reject($"PersistenceFailure: {detail}", 1, currentState);
        }
        catch (InvalidDataException ex) { return Reject(ex.Message, 1, currentState); }
    }
}
