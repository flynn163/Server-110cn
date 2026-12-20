using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;

namespace Serve100.Game;

public sealed record Client110GrowthRewardGrant(uint TemplateId, uint Count);

public sealed record Client110Levelup368Tier(short RequiredLevel, Client110GrowthRewardGrant Reward);

public sealed record Client110Levelup368Config(
    Client110GrowthRewardGrant? FirstLoginReward,
    ImmutableArray<Client110Levelup368Tier> LevelRewards,
    short MinLevel = 1,
    short MaxLevel = 110);

public readonly record struct Client110BladeJobGrow(byte Job, byte GrowType);

public sealed record Client110SongOfBladeMissionConfig(
    int Index,
    int Category, // 2=核心成长, 3=每周任务, 4=每日任务
    string MissionType,
    ImmutableArray<int> RequireConditions,
    int GoalCount,
    Client110GrowthRewardGrant NormalReward,
    Client110GrowthRewardGrant BladeReward,
    string Title);

public sealed record Client110SongOfBlade851Config(
    int MaxCharacters,
    short MinSelectLevel,
    short MaxSelectLevel,
    short RewardLevel,
    ImmutableHashSet<Client110BladeJobGrow> BladeJobs,
    ImmutableArray<Client110SongOfBladeMissionConfig> Missions);

public sealed record Client110Roadmap619NodeConfig(
    int Index,
    int LimitCount, // 0=无限或未设限则按 1 处理；PVF 末节点无 [limit count] 时按 999 处理
    uint Price,
    ImmutableArray<int> PrevIndices,
    Client110GrowthRewardGrant Reward,
    bool BladeDoubleReward);

public sealed record Client110Roadmap619Config(
    uint PayItemId,
    ImmutableArray<Client110Roadmap619NodeConfig> Nodes);

public sealed record Client110GrowthSupportCatalogData(
    Client110Levelup368Config? Levelup368,
    Client110SongOfBlade851Config? SongOfBlade851,
    Client110Roadmap619Config? Roadmap619,
    ImmutableDictionary<uint, LocalItemTemplate> RewardTemplates)
{
    public static Client110GrowthSupportCatalogData Empty { get; } = new(
        null, null, null, ImmutableDictionary<uint, LocalItemTemplate>.Empty);

    public LocalItemTemplate? GetRewardTemplate(uint templateId)
        => RewardTemplates is not null && RewardTemplates.TryGetValue(templateId, out var tpl) ? tpl : null;
}

public sealed record Client110Levelup368State(
    uint DesignatedCharacterId = 0,
    string DesignatedCharacterName = "",
    bool FirstLoginClaimed = false,
    ImmutableArray<short> ClaimedLevels = default)
{
    public static Client110Levelup368State Empty { get; } = new(0, "", false, []);

    public Client110Levelup368State Normalize() => this with
    {
        DesignatedCharacterName = DesignatedCharacterName ?? "",
        ClaimedLevels = ClaimedLevels.IsDefault ? [] : ClaimedLevels
    };
}

public sealed record Client110SongOfBladeCharacterRecord(
    byte SlotIndex,
    uint CharacterId,
    string CharacterName,
    bool? IsBlade = null);

public sealed record Client110SongOfBladeCharacterProgress(
    long DailyPeriod = 0,
    long WeeklyPeriod = 0,
    int WeeklyOnlineSeconds = 0,
    ImmutableDictionary<string, int>? MissionProgress = null,
    ImmutableArray<int> ClaimedMissions = default)
{
    public static Client110SongOfBladeCharacterProgress Empty { get; } = new(
        0, 0, 0, ImmutableDictionary<string, int>.Empty, []);

    public Client110SongOfBladeCharacterProgress Normalize() => this with
    {
        MissionProgress = MissionProgress ?? ImmutableDictionary<string, int>.Empty,
        ClaimedMissions = ClaimedMissions.IsDefault ? [] : ClaimedMissions
    };

    public int GetProgress(int missionIndex)
        => MissionProgress is not null && MissionProgress.TryGetValue(missionIndex.ToString(CultureInfo.InvariantCulture), out int v) ? v : 0;

    public bool IsClaimed(int missionIndex)
        => !ClaimedMissions.IsDefaultOrEmpty && ClaimedMissions.Contains(missionIndex);
}

public sealed record Client110SongOfBlade851State(
    ImmutableArray<Client110SongOfBladeCharacterRecord> Characters = default,
    ImmutableDictionary<string, Client110SongOfBladeCharacterProgress>? ProgressByCharacter = null)
{
    public static Client110SongOfBlade851State Empty { get; } = new(
        [], ImmutableDictionary<string, Client110SongOfBladeCharacterProgress>.Empty);

    public Client110SongOfBlade851State Normalize() => this with
    {
        Characters = Characters.IsDefault ? [] : Characters,
        ProgressByCharacter = ProgressByCharacter ?? ImmutableDictionary<string, Client110SongOfBladeCharacterProgress>.Empty
    };

    public Client110SongOfBladeCharacterRecord? FindCharacter(uint characterId)
    {
        if (Characters.IsDefaultOrEmpty) return null;
        for (int i = 0; i < Characters.Length; i++)
            if (Characters[i].CharacterId == characterId) return Characters[i];
        return null;
    }

    public Client110SongOfBladeCharacterProgress GetProgress(uint characterId)
    {
        string key = characterId.ToString(CultureInfo.InvariantCulture);
        if (ProgressByCharacter is not null && ProgressByCharacter.TryGetValue(key, out var p) && p is not null)
            return p.Normalize();
        return Client110SongOfBladeCharacterProgress.Empty;
    }
}

public sealed record Client110Roadmap619State(
    ImmutableDictionary<string, int>? BoughtCounts = null)
{
    public static Client110Roadmap619State Empty { get; } = new(ImmutableDictionary<string, int>.Empty);

    public Client110Roadmap619State Normalize() => this with
    {
        BoughtCounts = BoughtCounts ?? ImmutableDictionary<string, int>.Empty
    };

    public int GetBoughtCount(int nodeIndex)
        => BoughtCounts is not null && BoughtCounts.TryGetValue(nodeIndex.ToString(CultureInfo.InvariantCulture), out int v) ? v : 0;
}

public sealed record Client110GrowthSupportState(
    Client110Levelup368State Levelup368,
    Client110SongOfBlade851State SongOfBlade851,
    Client110Roadmap619State Roadmap619,
    long OperationSequence = 0)
{
    public static Client110GrowthSupportState Empty { get; } = new(
        Client110Levelup368State.Empty,
        Client110SongOfBlade851State.Empty,
        Client110Roadmap619State.Empty,
        0);

    public Client110GrowthSupportState Normalize() => new(
        (Levelup368 ?? Client110Levelup368State.Empty).Normalize(),
        (SongOfBlade851 ?? Client110SongOfBlade851State.Empty).Normalize(),
        (Roadmap619 ?? Client110Roadmap619State.Empty).Normalize(),
        OperationSequence);
}

public enum Client110GrowthSupportOperation : byte
{
    Sync = 0,
    Levelup368Designate = 1,
    Levelup368ClaimFirstLogin = 2,
    Levelup368ClaimLevel = 3,
    SongOfBlade851Designate = 4,
    SongOfBlade851ClaimMission = 5,
    SongOfBlade851ClientTrigger = 6,
    SongOfBlade851GameplayProgress = 7,
    Roadmap619Buy = 8
}

public enum Client110GrowthProgressKind : byte
{
    None = 0,
    DungeonClear = 1,
    MonsterKill = 2,
    DailyMissionComplete = 3,
    EquipmentGrowth = 4,
    MagicalBookAmalgamationOpen = 5
}

public sealed record Client110GrowthSupportCommand(
    ushort Sequence,
    Client110GrowthSupportOperation Operation,
    int Arg0 = 0,
    int Arg1 = 0,
    int AddOnlineSeconds = 0,
    uint CurrentFame = 0,
    Client110GrowthProgressKind ProgressKind = Client110GrowthProgressKind.None,
    uint ProgressTargetId = 0,
    int ProgressDelta = 0,
    bool AutoClaimFirstLogin368 = false) : SessionCommand;

public sealed record Client110GrowthSupportPlan(
    Client110GrowthSupportCommand Request,
    Client110GrowthSupportState Previous,
    Client110GrowthSupportState Next,
    LocalCharacter? Character,
    LocalAssetsSnapshot? Assets,
    long CommittedAtUnixSeconds,
    bool AssetsChanged,
    bool MailDelivered,
    int AckValue0 = 0);

public sealed record Client110GrowthSupportOutcome(
    bool Accepted,
    Client110GrowthSupportState State,
    string Reason = "",
    LocalAccountSnapshot? Account = null,
    LocalAssetsSnapshot? Before = null,
    LocalAssetsSnapshot? Assets = null,
    bool AssetsChanged = false,
    bool MailDelivered = false,
    int AckValue0 = 0) : IModuleOutcome
{
    public string Status => Accepted ? "Applied" : "Rejected";
    public ImmutableArray<IModuleState> StateChanges => Account is not null && Assets is not null && (AssetsChanged || MailDelivered)
        ? [Account, Assets]
        : [];
}

public interface IClient110GrowthSupportStore
{
    Task<Client110GrowthSupportState?> ReadClient110GrowthSupportAsync(
        LocalAccountSnapshot account,
        CancellationToken token);

    ValueTask<IPreparedLocalAssetsWrite> PrepareClient110GrowthSupportAsync(
        LocalAccountSnapshot expected,
        LocalAssetsSnapshot? before,
        Client110GrowthSupportPlan plan,
        CancellationToken token);
}

public sealed class InMemoryClient110GrowthSupportStore : IClient110GrowthSupportStore
{
    private readonly ConcurrentDictionary<string, Client110GrowthSupportState> _states = new(StringComparer.Ordinal);

    public Task<Client110GrowthSupportState?> ReadClient110GrowthSupportAsync(
        LocalAccountSnapshot account,
        CancellationToken token)
        => Task.FromResult(_states.TryGetValue(account.Account, out var s) ? s : null);

    public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110GrowthSupportAsync(
        LocalAccountSnapshot expected,
        LocalAssetsSnapshot? before,
        Client110GrowthSupportPlan plan,
        CancellationToken token)
    {
        var updatedAccount = plan.Character is not null
            ? expected with
            {
                Selected = plan.Character,
                Characters = expected.Characters.Select(c => c.Id == plan.Character.Id ? plan.Character : c).ToImmutableArray()
            }
            : expected;
        var updatedAssets = before is not null && plan.Assets is not null
            ? plan.Assets with { Revision = before.Revision + 1 }
            : new LocalAssetsSnapshot(expected.OwnerGuid, expected.Epoch, 0, 0, []);
        return ValueTask.FromResult<IPreparedLocalAssetsWrite>(
            new PreparedWrite(this, expected.Account, plan.Next, updatedAccount, updatedAssets));
    }

    private sealed class PreparedWrite(
        InMemoryClient110GrowthSupportStore owner,
        string accountKey,
        Client110GrowthSupportState nextState,
        LocalAccountSnapshot proposedAccount,
        LocalAssetsSnapshot proposedAssets) : IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount => proposedAccount;
        public LocalAssetsSnapshot ProposedAssets => proposedAssets;
        public void Commit() => owner._states[accountKey] = nextState;
        public void Dispose() { }
    }
}

public static class Client110GrowthSupportRules
{
    private const string MailSender = "利剑出鞘成长支援";
    private const string LevelupMailTitle = "利剑出鞘！成长支援礼盒";
    private const string LevelupMailBody = "感谢参与利剑出鞘！成长支援活动，请查收您的升级达成礼盒。";
    private const string SongMailTitle = "利剑出鞘！成长任务奖励";
    private const string SongMailBody = "恭喜完成利剑出鞘！成长支援任务，请查收任务奖励。";
    private const string RoadmapMailTitle = "利剑出鞘！成长路线图奖励";
    private const string RoadmapMailBody = "感谢在利剑出鞘！成长路线图兑换奖励，请查收。";

    // 110CN 权威副本 ID 集合（对齐 Client110LegionBakalCatalog 与 april_specup.evt 国服全通判定）：
    // - 伊斯大陆(100003223) / 次元回廊(100003213)：仅在全通（4龙 / 3Boss全击杀）时由军团模块按 RewardDungeonId 触发；
    // - 机械崛起：开战(100003219)：在三龙全灭通关时触发；
    // - 巴卡尔攻坚战(100003149/100003165)：在全团通关时触发。
    private static readonly HashSet<uint> IspinsDungeonIds = [100003223u];
    private static readonly HashSet<uint> DimensionCloisterDungeonIds = [100003213u];
    private static readonly HashSet<uint> BakalOrWarDungeonIds = [100003219u, 100003149u, 100003165u];
    private static readonly HashSet<uint> BakalRaidOnlyDungeonIds = [100003149u, 100003165u];

    /// <summary>
    /// 军团单阶段/开战/巴卡尔全部托管子图：非普通推荐地下城，也不应由常规 C39/C45/C191 半途触发成长支援通关进度，
    /// 必须由军团/开战/巴卡尔模块在真正全通时对全队/全团在线成员统一回调。
    /// </summary>
    public static readonly HashSet<uint> LegionAndRaidManagedDungeonIds =
    [
        // 失落之地：伊斯大陆（4龙 + 奖励图）
        100002985u, 100002986u, 100002987u, 100002988u, 100003223u,
        // 大魔法师的次元回廊（5 Boss + 奖励图）
        100003180u, 100003185u, 100003190u, 100003195u, 100003200u, 100003213u,
        // 幽暗岛（3 Boss + 奖励图）
        100003431u, 100003432u, 100003433u, 100003434u,
        // 机械崛起：开战
        100003219u,
        // 巴卡尔攻坚战全部 17 张子图
        100003149u, 100003150u, 100003151u, 100003152u, 100003153u, 100003154u, 100003155u, 100003156u,
        100003157u, 100003158u, 100003159u, 100003160u, 100003161u, 100003162u, 100003163u, 100003164u, 100003165u
    ];

    // 851 的 PVF 沿用了 buffer 标签，这一版实际配置的是利剑专属职业。高四位是觉醒阶段。
    private static bool CanDesignateBlade(LocalCharacter character, Client110SongOfBlade851Config config)
        => config.BladeJobs.Contains(new(character.Job, (byte)(character.Gameplay.Progression.GrowType & 0x0F)));

    // 旧 JSON 的 IsBuffer 是按奶职推断的，未保存玩家选择。只为没有新标记的记录补位，
    // 按原指定顺序把首个符合条件的角色放入专属栏，不重置任务、领取记录或 368 绑定。
    private static Client110GrowthSupportState ResolveLegacyBladeSlots(
        Client110GrowthSupportState state, LocalAccountSnapshot account, Client110SongOfBlade851Config? config)
    {
        var song = state.SongOfBlade851;
        if (config is null || config.BladeJobs.IsEmpty || !song.Characters.Any(c => c.IsBlade is null))
            return state;

        bool taken = song.Characters.Any(c => c.IsBlade == true);
        var rows = song.Characters.ToBuilder();
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.IsBlade.HasValue)
                continue;
            var character = account.Characters.FirstOrDefault(c => c.Id == row.CharacterId);
            if (character is null)
                continue;
            bool blade = !taken && CanDesignateBlade(character, config);
            rows[i] = row with { IsBlade = blade, CharacterName = character.Name };
            taken |= blade;
        }
        return state with { SongOfBlade851 = song with { Characters = rows.ToImmutable() } };
    }

    public static Client110GrowthSupportState NormalizeForCharacter(
        Client110GrowthSupportState? saved,
        LocalCharacter? character,
        Client110GrowthSupportCatalogData catalog,
        DateTimeOffset now,
        uint currentFame = 0,
        int addOnlineSeconds = 0)
    {
        var state = (saved ?? Client110GrowthSupportState.Empty).Normalize();
        if (character is null || catalog.SongOfBlade851 is not { } songCfg)
            return state;

        if (state.SongOfBlade851.FindCharacter(character.Id) is null)
            return state;

        long today = Client110AttendanceEventsRules.DayPeriod(now);
        long thisWeek = Client110AttendanceEventsRules.ThursdayWeekPeriod(now);
        var cp = state.SongOfBlade851.GetProgress(character.Id);
        var map = cp.MissionProgress!.ToBuilder();
        var claimed = cp.ClaimedMissions.ToBuilder();
        int weeklySec = cp.WeeklyOnlineSeconds;

        // 每日 06:00 重置 category == 4 的每日任务
        if (cp.DailyPeriod != today)
        {
            foreach (var m in songCfg.Missions)
            {
                if (m.Category == 4)
                {
                    map.Remove(m.Index.ToString(CultureInfo.InvariantCulture));
                    claimed.Remove(m.Index);
                }
            }
        }

        // 每周四 06:00 重置 category == 3 的每周任务
        if (cp.WeeklyPeriod != thisWeek)
        {
            weeklySec = 0;
            foreach (var m in songCfg.Missions)
            {
                if (m.Category == 3)
                {
                    map.Remove(m.Index.ToString(CultureInfo.InvariantCulture));
                    claimed.Remove(m.Index);
                }
            }
        }

        if (addOnlineSeconds > 0)
            weeklySec = Math.Min(86400 * 7, weeklySec + addOnlineSeconds);

        // 自动推进：名望达成、每日登录、每周在线时长
        foreach (var m in songCfg.Missions)
        {
            string key = m.Index.ToString(CultureInfo.InvariantCulture);
            int cur = map.TryGetValue(key, out int existing) ? existing : 0;
            int updated = cur;

            if (m.MissionType.Equals("achieved fame value", StringComparison.OrdinalIgnoreCase))
            {
                int reqFame = m.RequireConditions.Length > 0 ? m.RequireConditions[0] : 0;
                if (reqFame <= 0 || currentFame >= (uint)reqFame)
                    updated = Math.Max(updated, m.GoalCount);
            }
            else if (m.MissionType.Equals("daily login", StringComparison.OrdinalIgnoreCase))
            {
                updated = Math.Max(updated, m.GoalCount);
            }
            else if (m.MissionType.Equals("play time", StringComparison.OrdinalIgnoreCase))
            {
                updated = Math.Max(updated, Math.Min(m.GoalCount, weeklySec));
            }

            if (updated != cur)
                map[key] = updated;
        }

        // 刷新组合任务（clear mission）：计算其依赖的前置任务中已完成的个数
        RefreshCompositeMissions(songCfg, map, claimed);

        var nextCp = new Client110SongOfBladeCharacterProgress(
            today,
            thisWeek,
            weeklySec,
            map.ToImmutable(),
            claimed.ToImmutable());

        string charKey = character.Id.ToString(CultureInfo.InvariantCulture);
        return state with
        {
            SongOfBlade851 = state.SongOfBlade851 with
            {
                ProgressByCharacter = state.SongOfBlade851.ProgressByCharacter!.SetItem(charKey, nextCp)
            }
        };
    }

    public static bool SupportsAccountLevelExecution(Client110GrowthSupportOperation operation)
        => operation is Client110GrowthSupportOperation.Sync
            or Client110GrowthSupportOperation.SongOfBlade851Designate
            or Client110GrowthSupportOperation.Levelup368Designate;

    public static LocalCharacter ResolveDesignateTarget(
        LocalAccountSnapshot account,
        LocalCharacter? selected,
        int rawArg,
        bool preferDisplayIndex)
    {
        if (preferDisplayIndex)
        {
            // 851 的 C681 和 C5 联动均使用列表下标，即使下标刚好也是另一个角色的 ID。
            if ((uint)rawArg >= (uint)account.Characters.Length)
                throw new InvalidDataException($"目标角色下标 {rawArg} 不存在");
            return account.Characters[rawArg];
        }

        if (selected is null)
        {
            if (rawArg >= 0 && rawArg < account.Characters.Length)
                return account.Characters[rawArg];
            if (rawArg > 0 && account.Characters.FirstOrDefault(c => c.Id == (uint)rawArg) is { } byId)
                return byId;
            throw new InvalidDataException($"目标角色 {rawArg} 不存在");
        }

        if (rawArg > 0)
        {
            var byId = account.Characters.FirstOrDefault(c => c.Id == (uint)rawArg)
                ?? (selected.Id == (uint)rawArg ? selected : null);
            if (byId is not null)
                return byId;
            if (rawArg < account.Characters.Length)
                return account.Characters[rawArg];
            throw new InvalidDataException($"目标角色 {rawArg} 不存在");
        }
        return selected;
    }

    public static Client110GrowthSupportPlan Plan(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot? before,
        Client110GrowthSupportState? saved,
        Client110GrowthSupportCommand request,
        Client110GrowthSupportCatalogData catalog,
        ILocalItemTemplates? fallbackTemplates,
        DateTimeOffset now)
    {
        var character = account.Selected;
        if (character is null && !SupportsAccountLevelExecution(request.Operation))
            throw new InvalidDataException("Selected character is absent");
        var previous = (saved ?? Client110GrowthSupportState.Empty).Normalize();
        var withSlots = ResolveLegacyBladeSlots(previous, account, catalog.SongOfBlade851);
        var current = NormalizeForCharacter(withSlots, character, catalog, now, request.CurrentFame, request.AddOnlineSeconds);
        long nowSec = now.ToUnixTimeSeconds();
        long nextSeq = checked(current.OperationSequence + 1);

        var rewards = new List<(Client110GrowthRewardGrant Grant, string MailTitle, string MailBody, string KeySuffix, bool ForceMail)>();
        var nextState = current;
        var nextCharacter = character;
        var nextAssets = before;
        bool assetsChanged = false;
        bool mailDelivered = false;
        int ackValue0 = 0;

        switch (request.Operation)
        {
            case Client110GrowthSupportOperation.Sync:
            {
                // DNF.exe 0x1421c5392..0x1421c53b2 & 0x142b2e4f0 实证：
                // UI 0x978（升级支援首登/等级奖励提示框）为纯客户端通知弹窗，点击“确定”仅关窗并打开邮箱 UI 0x83，不发任何 C680/C681 包；
                // 因此在已指定 368 角色进城同步或游戏内升级同步（AutoClaimFirstLogin368=true）时，
                // 由服务端统一自动结算首登礼盒 490033767 与所有已达标未领取的 12 档等级达成礼盒（490033771..490033794）直发邮件箱。
                if (request.AutoClaimFirstLogin368 && character is not null)
                {
                    nextState = CollectPendingLevelup368Rewards(
                        current, character, catalog.Levelup368, nextSeq, rewards, out bool justClaimedFirst);
                    if (justClaimedFirst)
                        ackValue0 = 1;
                }
                break;
            }

            case Client110GrowthSupportOperation.Levelup368Designate:
            {
                var cfg = catalog.Levelup368 ?? throw new InvalidDataException("成长支援活动 368 未配置");
                var target = ResolveDesignateTarget(account, character, request.Arg0, preferDisplayIndex: false);
                if (target.Level < cfg.MinLevel || target.Level > cfg.MaxLevel)
                    throw new InvalidDataException($"角色等级需在 Lv.{cfg.MinLevel}~{cfg.MaxLevel} 之间");
                if (current.Levelup368.DesignatedCharacterId != 0 && current.Levelup368.DesignatedCharacterId != target.Id)
                    throw new InvalidDataException("账号已指定成长支援升级角色，无法重复指定");

                nextState = current with
                {
                    Levelup368 = current.Levelup368 with
                    {
                        DesignatedCharacterId = target.Id,
                        DesignatedCharacterName = target.Name
                    },
                    OperationSequence = nextSeq
                };
                if (character is not null && target.Id == character.Id)
                {
                    nextState = CollectPendingLevelup368Rewards(
                        nextState, character, cfg, nextSeq, rewards, out _);
                }
                ackValue0 = checked((int)target.Id);
                break;
            }

            case Client110GrowthSupportOperation.Levelup368ClaimFirstLogin:
            {
                var cfg = catalog.Levelup368 ?? throw new InvalidDataException("成长支援活动 368 未配置");
                if (current.Levelup368.DesignatedCharacterId != character!.Id)
                    throw new InvalidDataException("当前角色不是已指定的成长支援角色");
                if (current.Levelup368.FirstLoginClaimed)
                    throw new InvalidDataException("活动角色指定礼盒已领取");
                if (cfg.FirstLoginReward is not { } firstReward)
                    throw new InvalidDataException("未配置活动角色指定礼盒");

                rewards.Add((firstReward, LevelupMailTitle, LevelupMailBody, $"growth368:c{character.Id}:first:{nextSeq}", true));
                nextState = current with
                {
                    Levelup368 = current.Levelup368 with { FirstLoginClaimed = true },
                    OperationSequence = nextSeq
                };
                ackValue0 = 1;
                break;
            }

            case Client110GrowthSupportOperation.Levelup368ClaimLevel:
            {
                var activeChar = character!;
                var cfg = catalog.Levelup368 ?? throw new InvalidDataException("成长支援活动 368 未配置");
                if (current.Levelup368.DesignatedCharacterId != activeChar.Id)
                    throw new InvalidDataException("当前角色不是已指定的成长支援角色");

                // 参数 Arg0 可以是具体等级（如 10/20/110），也可以是 0（自动领取首个可领档位）或 0-based 索引
                Client110Levelup368Tier? tier = null;
                if (request.Arg0 > 0)
                {
                    tier = cfg.LevelRewards.FirstOrDefault(t => t.RequiredLevel == request.Arg0);
                    if (tier is null && request.Arg0 < cfg.LevelRewards.Length)
                        tier = cfg.LevelRewards[request.Arg0];
                }
                else
                {
                    tier = cfg.LevelRewards.FirstOrDefault(t =>
                        activeChar.Level >= t.RequiredLevel && !current.Levelup368.ClaimedLevels.Contains(t.RequiredLevel));
                }

                if (tier is null)
                    throw new InvalidDataException("没有可领取的等级达成礼盒");
                if (activeChar.Level < tier.RequiredLevel)
                    throw new InvalidDataException($"需达到 Lv.{tier.RequiredLevel} 后才能领取");
                if (current.Levelup368.ClaimedLevels.Contains(tier.RequiredLevel))
                    throw new InvalidDataException($"Lv.{tier.RequiredLevel} 达成礼盒已领取");

                rewards.Add((tier.Reward, LevelupMailTitle,
                    $"恭喜达到 Lv.{tier.RequiredLevel}！您的成长支援升级礼盒已送达邮件箱，请查收。",
                    $"growth368:c{activeChar.Id}:lv{tier.RequiredLevel}:{nextSeq}", true));
                nextState = current with
                {
                    Levelup368 = current.Levelup368 with
                    {
                        ClaimedLevels = current.Levelup368.ClaimedLevels.Add(tier.RequiredLevel)
                    },
                    OperationSequence = nextSeq
                };
                ackValue0 = tier.RequiredLevel;
                break;
            }

            case Client110GrowthSupportOperation.SongOfBlade851Designate:
            {
                var cfg = catalog.SongOfBlade851 ?? throw new InvalidDataException("成长任务活动 851 未配置");
                var target = ResolveDesignateTarget(account, character, request.Arg0, preferDisplayIndex: true);
                if (target.Level < cfg.MinSelectLevel || target.Level > cfg.MaxSelectLevel)
                    throw new InvalidDataException($"角色等级需在 Lv.{cfg.MinSelectLevel}~{cfg.MaxSelectLevel} 之间");

                var updatedState = current;
                if (request.Arg1 is not (0 or 1))
                    throw new InvalidDataException("无效的成长支援角色类型");
                bool isBlade = request.Arg1 == 1;
                var existing = current.SongOfBlade851.FindCharacter(target.Id);
                if (existing is not null && existing.IsBlade != isBlade)
                    throw new InvalidDataException("该角色已指定到另一活动栏位");
                bool changed = false;
                if (existing is null)
                {
                    if (current.SongOfBlade851.Characters.Length >= cfg.MaxCharacters)
                        throw new InvalidDataException($"成长支援角色最多指定 {cfg.MaxCharacters} 名");

                    if (isBlade && !CanDesignateBlade(target, cfg))
                        throw new InvalidDataException("该职业无法指定为利剑出鞘角色");
                    if (current.SongOfBlade851.Characters.Any(c => c.IsBlade == isBlade))
                        throw new InvalidDataException(isBlade ? "已指定利剑出鞘角色" : "已指定一般活动角色");
                    byte slotIdx = (byte)current.SongOfBlade851.Characters.Length;
                    var added = new Client110SongOfBladeCharacterRecord(slotIdx, target.Id, target.Name, isBlade);
                    updatedState = updatedState with
                    {
                        SongOfBlade851 = updatedState.SongOfBlade851 with
                        {
                            Characters = updatedState.SongOfBlade851.Characters.Add(added)
                        },
                        OperationSequence = nextSeq
                    };
                    changed = true;
                }

                // 368 + 851 双开联动（DNF.exe 0x20c7050 / 0x21c7757）：双开时客户端不单独发 C681(368,1)，
                // 由 851 指定角色时自动联动绑定首个未占用的 368 升级支援角色位。
                if (catalog.Levelup368 is { } lvCfg
                    && updatedState.Levelup368.DesignatedCharacterId == 0
                    && target.Level >= lvCfg.MinLevel
                    && target.Level <= lvCfg.MaxLevel)
                {
                    updatedState = updatedState with
                    {
                        Levelup368 = updatedState.Levelup368 with
                        {
                            DesignatedCharacterId = target.Id,
                            DesignatedCharacterName = target.Name
                        },
                        OperationSequence = nextSeq
                    };
                    changed = true;
                }

                // 若指定的就是当前已选角色，立刻刷新名望/登录进度并自动发放 368 已达标礼盒至邮件箱
                nextState = changed && character is not null && target.Id == character.Id
                    ? NormalizeForCharacter(updatedState, character, catalog, now, request.CurrentFame)
                    : updatedState;
                if (character is not null && target.Id == character.Id
                    && nextState.Levelup368.DesignatedCharacterId == character.Id)
                {
                    nextState = CollectPendingLevelup368Rewards(
                        nextState, character, catalog.Levelup368, nextSeq, rewards, out _);
                }
                ackValue0 = checked((int)target.Id);
                break;
            }

            case Client110GrowthSupportOperation.SongOfBlade851ClaimMission:
            {
                var activeChar = character!;
                var cfg = catalog.SongOfBlade851 ?? throw new InvalidDataException("成长任务活动 851 未配置");
                var designated = current.SongOfBlade851.FindCharacter(activeChar.Id)
                    ?? throw new InvalidDataException("当前角色未指定为成长支援任务角色");
                int missionIndex = request.Arg0;
                var mission = cfg.Missions.FirstOrDefault(m => m.Index == missionIndex)
                    ?? throw new InvalidDataException($"成长任务 {missionIndex} 不存在");
                var cp = current.SongOfBlade851.GetProgress(activeChar.Id);
                if (cp.IsClaimed(missionIndex))
                    throw new InvalidDataException($"成长任务 {missionIndex} 奖励已领取");
                int progress = cp.GetProgress(missionIndex);
                if (progress < mission.GoalCount)
                    throw new InvalidDataException($"成长任务 {missionIndex} 尚未达成 ({progress}/{mission.GoalCount})");

                var grant = designated.IsBlade == true ? mission.BladeReward : mission.NormalReward;
                rewards.Add((grant, SongMailTitle, SongMailBody, $"growth851:c{activeChar.Id}:m{missionIndex}:{nextSeq}", false));

                var map = cp.MissionProgress!.ToBuilder();
                var claimed = cp.ClaimedMissions.ToBuilder();
                claimed.Add(missionIndex);
                RefreshCompositeMissions(cfg, map, claimed);

                var nextCp = cp with { MissionProgress = map.ToImmutable(), ClaimedMissions = claimed.ToImmutable() };
                string charKey = activeChar.Id.ToString(CultureInfo.InvariantCulture);
                nextState = current with
                {
                    SongOfBlade851 = current.SongOfBlade851 with
                    {
                        ProgressByCharacter = current.SongOfBlade851.ProgressByCharacter!.SetItem(charKey, nextCp)
                    },
                    OperationSequence = nextSeq
                };
                ackValue0 = missionIndex;
                break;
            }

            case Client110GrowthSupportOperation.SongOfBlade851ClientTrigger:
            {
                var activeChar = character!;
                var cfg = catalog.SongOfBlade851;
                if (cfg is null || current.SongOfBlade851.FindCharacter(activeChar.Id) is null)
                    break;

                // 客户端主动上报（如 C681(851, 0, 16) 打开装备之力魔法书融合页签）
                var cp = current.SongOfBlade851.GetProgress(activeChar.Id);
                var map = cp.MissionProgress!.ToBuilder();
                var claimed = cp.ClaimedMissions.ToBuilder();
                bool changed = false;

                foreach (var m in cfg.Missions)
                {
                    if (!m.MissionType.Equals("open magical book store amalgamation tab", StringComparison.OrdinalIgnoreCase))
                        continue;
                    string key = m.Index.ToString(CultureInfo.InvariantCulture);
                    int cur = map.TryGetValue(key, out int existing) ? existing : 0;
                    if (cur < m.GoalCount)
                    {
                        map[key] = m.GoalCount;
                        changed = true;
                    }
                }

                if (changed)
                {
                    RefreshCompositeMissions(cfg, map, claimed);
                    string charKey = activeChar.Id.ToString(CultureInfo.InvariantCulture);
                    nextState = current with
                    {
                        SongOfBlade851 = current.SongOfBlade851 with
                        {
                            ProgressByCharacter = current.SongOfBlade851.ProgressByCharacter!.SetItem(
                                charKey, cp with { MissionProgress = map.ToImmutable() })
                        },
                        OperationSequence = nextSeq
                    };
                }
                break;
            }

            case Client110GrowthSupportOperation.SongOfBlade851GameplayProgress:
            {
                var activeChar = character!;
                var cfg = catalog.SongOfBlade851;
                if (cfg is null || current.SongOfBlade851.FindCharacter(activeChar.Id) is null)
                    break;

                var cp = current.SongOfBlade851.GetProgress(activeChar.Id);
                var map = cp.MissionProgress!.ToBuilder();
                var claimed = cp.ClaimedMissions.ToBuilder();
                bool changed = false;
                int delta = Math.Max(1, request.ProgressDelta);

                foreach (var m in cfg.Missions)
                {
                    if (!MatchesGameplayProgress(m, request.ProgressKind, request.ProgressTargetId))
                        continue;
                    string key = m.Index.ToString(CultureInfo.InvariantCulture);
                    int cur = map.TryGetValue(key, out int existing) ? existing : 0;
                    int nextVal = Math.Min(m.GoalCount, cur + delta);
                    if (nextVal != cur)
                    {
                        map[key] = nextVal;
                        changed = true;
                    }
                }

                if (changed)
                {
                    RefreshCompositeMissions(cfg, map, claimed);
                    string charKey = activeChar.Id.ToString(CultureInfo.InvariantCulture);
                    nextState = current with
                    {
                        SongOfBlade851 = current.SongOfBlade851 with
                        {
                            ProgressByCharacter = current.SongOfBlade851.ProgressByCharacter!.SetItem(
                                charKey, cp with { MissionProgress = map.ToImmutable() })
                        },
                        OperationSequence = nextSeq
                    };
                }
                break;
            }

            case Client110GrowthSupportOperation.Roadmap619Buy:
            {
                var cfg = catalog.Roadmap619 ?? throw new InvalidDataException("成长路线图商店 518 未配置");
                int nodeIndex = request.Arg0;
                var node = cfg.Nodes.FirstOrDefault(n => n.Index == nodeIndex)
                    ?? throw new InvalidDataException($"路线图节点 {nodeIndex} 不存在");
                int bought = current.Roadmap619.GetBoughtCount(nodeIndex);
                if (node.LimitCount > 0 && bought >= node.LimitCount)
                    throw new InvalidDataException($"路线图节点 {nodeIndex} 已达到购买上限");
                foreach (int prevIdx in node.PrevIndices)
                {
                    if (current.Roadmap619.GetBoughtCount(prevIdx) <= 0)
                        throw new InvalidDataException($"请先解锁前置节点 {prevIdx}");
                }

                // 扣减背包中的利剑出鞘硬币（Location == 0）
                if (node.Price > 0)
                {
                    var activeAssets = nextAssets ?? throw new InvalidDataException("Character assets are absent");
                    nextAssets = ConsumeTemplateFromBag(account, activeAssets, cfg.PayItemId, node.Price, nowSec);
                    assetsChanged = true;
                }

                var activeChar = character!;
                bool isBlade = current.SongOfBlade851.FindCharacter(activeChar.Id)?.IsBlade == true;
                uint grantCount = node.BladeDoubleReward && isBlade ? checked(node.Reward.Count * 2) : node.Reward.Count;
                rewards.Add((new Client110GrowthRewardGrant(node.Reward.TemplateId, grantCount),
                    RoadmapMailTitle, RoadmapMailBody, $"growth619:node{nodeIndex}:{nextSeq}", false));

                string nodeKey = nodeIndex.ToString(CultureInfo.InvariantCulture);
                nextState = current with
                {
                    Roadmap619 = current.Roadmap619 with
                    {
                        BoughtCounts = current.Roadmap619.BoughtCounts!.SetItem(nodeKey, bought + 1)
                    },
                    OperationSequence = nextSeq
                };
                ackValue0 = nodeIndex;
                break;
            }

            default:
                throw new InvalidDataException($"Unsupported growth support operation '{request.Operation}'");
        }

        if (rewards.Count > 0)
        {
            var activeChar = nextCharacter ?? throw new InvalidDataException("Selected character is absent");
            var beforeAssets = before ?? throw new InvalidDataException("Character assets are absent");
            var activeAssets = nextAssets ?? beforeAssets;
            var resolved = new List<(LocalAssetGrant Grant, string MailTitle, string MailBody, string KeySuffix, bool ForceMail)>(rewards.Count);
            foreach (var r in rewards)
            {
                var template = catalog.GetRewardTemplate(r.Grant.TemplateId)
                    ?? fallbackTemplates?.Get(r.Grant.TemplateId)
                    ?? throw new InvalidDataException($"成长支援奖励道具模板 {r.Grant.TemplateId} 不可用");
                resolved.Add((LocalGiftBoxRules.Grant(template, r.Grant.Count, now), r.MailTitle, r.MailBody, r.KeySuffix, r.ForceMail));
            }

            var workingCharacter = activeChar;
            void DeliverByMail(LocalAssetGrant grant, string mailTitle, string mailBody, string keySuffix)
            {
                var draft = new LocalSystemMailDraft(MailSender, mailTitle, mailBody, 0, [grant]);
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

            var bagEntries = new List<(LocalAssetGrant Grant, string MailTitle, string MailBody, string KeySuffix)>();
            foreach (var item in resolved)
            {
                if (item.ForceMail)
                    DeliverByMail(item.Grant, item.MailTitle, item.MailBody, item.KeySuffix);
                else
                    bagEntries.Add((item.Grant, item.MailTitle, item.MailBody, item.KeySuffix));
            }

            if (bagEntries.Count > 0)
            {
                try
                {
                    nextAssets = LocalAssetMutations.PlanGrant(account, activeAssets, bagEntries.Select(x => x.Grant).ToArray());
                    (nextAssets, _) = LocalContractActivation.ActivateNewInventoryContracts(beforeAssets, nextAssets, now);
                    assetsChanged = true;
                }
                catch (InvalidDataException)
                {
                    foreach (var entry in bagEntries)
                        DeliverByMail(entry.Grant, entry.MailTitle, entry.MailBody, entry.KeySuffix);
                }
            }

            nextCharacter = workingCharacter;
        }

        return new Client110GrowthSupportPlan(
            request, previous, nextState, nextCharacter, nextAssets, nowSec, assetsChanged, mailDelivered, ackValue0);
    }

    private static Client110GrowthSupportState CollectPendingLevelup368Rewards(
        Client110GrowthSupportState state,
        LocalCharacter character,
        Client110Levelup368Config? cfg,
        long nextSeq,
        List<(Client110GrowthRewardGrant Grant, string MailTitle, string MailBody, string KeySuffix, bool ForceMail)> rewards,
        out bool justClaimedFirstLogin)
    {
        justClaimedFirstLogin = false;
        if (cfg is null || state.Levelup368.DesignatedCharacterId != character.Id)
            return state;

        bool firstClaimed = state.Levelup368.FirstLoginClaimed;
        bool anyAdded = false;
        if (cfg.FirstLoginReward is { } autoFirstReward && !firstClaimed)
        {
            rewards.Add((autoFirstReward, LevelupMailTitle, LevelupMailBody, $"growth368:c{character.Id}:first:{nextSeq}", true));
            firstClaimed = true;
            justClaimedFirstLogin = true;
            anyAdded = true;
        }

        var claimedLevels = state.Levelup368.ClaimedLevels.ToBuilder();
        foreach (var tier in cfg.LevelRewards)
        {
            if (character.Level >= tier.RequiredLevel && !claimedLevels.Contains(tier.RequiredLevel))
            {
                rewards.Add((tier.Reward, LevelupMailTitle,
                    $"恭喜达到 Lv.{tier.RequiredLevel}！您的成长支援升级礼盒已送达邮件箱，请查收。",
                    $"growth368:c{character.Id}:lv{tier.RequiredLevel}:{nextSeq}", true));
                claimedLevels.Add(tier.RequiredLevel);
                anyAdded = true;
            }
        }

        if (!anyAdded)
            return state;

        return state with
        {
            Levelup368 = (state.Levelup368 with
            {
                FirstLoginClaimed = firstClaimed,
                ClaimedLevels = claimedLevels.ToImmutable()
            }).Normalize(),
            OperationSequence = nextSeq
        };
    }

    public static bool HasClaimableReward(
        Client110GrowthSupportState state,
        LocalCharacter character,
        Client110GrowthSupportCatalogData catalog)
    {
        var norm = state.Normalize();
        if (catalog.Levelup368 is { } lcfg && norm.Levelup368.DesignatedCharacterId == character.Id)
        {
            if (lcfg.FirstLoginReward is not null && !norm.Levelup368.FirstLoginClaimed)
                return true;
            foreach (var t in lcfg.LevelRewards)
            {
                if (character.Level >= t.RequiredLevel && !norm.Levelup368.ClaimedLevels.Contains(t.RequiredLevel))
                    return true;
            }
        }
        if (catalog.SongOfBlade851 is { } scfg && norm.SongOfBlade851.FindCharacter(character.Id) is not null)
        {
            var cp = norm.SongOfBlade851.GetProgress(character.Id);
            foreach (var m in scfg.Missions)
            {
                if (!cp.IsClaimed(m.Index) && cp.GetProgress(m.Index) >= m.GoalCount)
                    return true;
            }
        }
        return false;
    }

    public static bool SameState(Client110GrowthSupportState left, Client110GrowthSupportState right)
    {
        left = left.Normalize();
        right = right.Normalize();
        if (left.OperationSequence != right.OperationSequence) return false;
        if (left.Levelup368.DesignatedCharacterId != right.Levelup368.DesignatedCharacterId
            || left.Levelup368.FirstLoginClaimed != right.Levelup368.FirstLoginClaimed
            || !left.Levelup368.ClaimedLevels.SequenceEqual(right.Levelup368.ClaimedLevels))
            return false;
        if (!left.SongOfBlade851.Characters.SequenceEqual(right.SongOfBlade851.Characters))
            return false;
        var lp = left.SongOfBlade851.ProgressByCharacter!;
        var rp = right.SongOfBlade851.ProgressByCharacter!;
        if (lp.Count != rp.Count) return false;
        foreach (var (k, v) in lp)
        {
            if (!rp.TryGetValue(k, out var rv)) return false;
            var a = v.Normalize();
            var b = rv.Normalize();
            if (a.DailyPeriod != b.DailyPeriod || a.WeeklyPeriod != b.WeeklyPeriod || a.WeeklyOnlineSeconds != b.WeeklyOnlineSeconds)
                return false;
            if (!a.ClaimedMissions.SequenceEqual(b.ClaimedMissions)) return false;
            if (a.MissionProgress!.Count != b.MissionProgress!.Count) return false;
            foreach (var (mk, mv) in a.MissionProgress)
                if (!b.MissionProgress.TryGetValue(mk, out int bmv) || bmv != mv) return false;
        }
        var lb = left.Roadmap619.BoughtCounts!;
        var rb = right.Roadmap619.BoughtCounts!;
        if (lb.Count != rb.Count) return false;
        foreach (var (k, v) in lb)
            if (!rb.TryGetValue(k, out int rv) || rv != v) return false;
        return true;
    }

    private static void RefreshCompositeMissions(
        Client110SongOfBlade851Config cfg,
        ImmutableDictionary<string, int>.Builder map,
        ImmutableArray<int>.Builder claimed)
    {
        // 两轮扫描以支持 每日完成 -> 每周累计每日完成 的二级依赖
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (var m in cfg.Missions)
            {
                if (!m.MissionType.Equals("clear mission", StringComparison.OrdinalIgnoreCase)
                    || m.RequireConditions.IsDefaultOrEmpty)
                    continue;
                string key = m.Index.ToString(CultureInfo.InvariantCulture);
                int cur = map.TryGetValue(key, out int existing) ? existing : 0;

                if (m.Category == 4)
                {
                    // 每日总任务：计算当日子任务中达成数
                    int done = 0;
                    foreach (int subIdx in m.RequireConditions)
                    {
                        var sub = cfg.Missions.FirstOrDefault(x => x.Index == subIdx);
                        if (sub is null) continue;
                        int subProg = map.TryGetValue(subIdx.ToString(CultureInfo.InvariantCulture), out int sp) ? sp : 0;
                        if (subProg >= sub.GoalCount || claimed.Contains(subIdx))
                            done++;
                    }
                    int val = Math.Min(m.GoalCount, done);
                    if (val > cur) map[key] = val;
                }
                else if (m.Category == 3)
                {
                    // 每周汇总任务：idx=19（累计完成成长支援每日任务次数）按当日已领每日任务增量累加，idx=23（完成所有每周任务）按 19..22 达成数计数
                    bool isAllWeekly = m.RequireConditions.All(subIdx =>
                        cfg.Missions.FirstOrDefault(x => x.Index == subIdx)?.Category == 3);
                    if (isAllWeekly)
                    {
                        int done = 0;
                        foreach (int subIdx in m.RequireConditions)
                        {
                            var sub = cfg.Missions.FirstOrDefault(x => x.Index == subIdx);
                            if (sub is null) continue;
                            int subProg = map.TryGetValue(subIdx.ToString(CultureInfo.InvariantCulture), out int sp) ? sp : 0;
                            if (subProg >= sub.GoalCount || claimed.Contains(subIdx))
                                done++;
                        }
                        int val = Math.Min(m.GoalCount, done);
                        if (val > cur) map[key] = val;
                    }
                    else
                    {
                        // 依赖每日任务（如 idx=19 依赖 15,16,17,18）：只要今天有每日任务达成或已领，至少确保进度不低于当日完成数
                        int todayDone = 0;
                        foreach (int subIdx in m.RequireConditions)
                        {
                            if (claimed.Contains(subIdx))
                                todayDone++;
                        }
                        if (todayDone > cur)
                            map[key] = Math.Min(m.GoalCount, todayDone);
                    }
                }
            }
        }
    }

    private static bool MatchesGameplayProgress(
        Client110SongOfBladeMissionConfig m,
        Client110GrowthProgressKind kind,
        uint targetId)
    {
        return kind switch
        {
            Client110GrowthProgressKind.DungeonClear =>
                (m.MissionType.Equals("dungeon clear", StringComparison.OrdinalIgnoreCase)
                    && m.RequireConditions.Contains(checked((int)targetId)))
                || (m.MissionType.Equals("clear ispins", StringComparison.OrdinalIgnoreCase)
                    && IspinsDungeonIds.Contains(targetId))
                || (m.MissionType.Equals("clear dimension cloister", StringComparison.OrdinalIgnoreCase)
                    && DimensionCloisterDungeonIds.Contains(targetId))
                || (m.MissionType.Equals("clear bakal", StringComparison.OrdinalIgnoreCase)
                    && BakalOrWarDungeonIds.Contains(targetId))
                || (m.MissionType.Equals("clear raid", StringComparison.OrdinalIgnoreCase)
                    && BakalRaidOnlyDungeonIds.Contains(targetId)
                    && (m.RequireConditions.IsDefaultOrEmpty || m.RequireConditions.Contains(8)))
                || (m.MissionType.Equals("clear proper dungeon", StringComparison.OrdinalIgnoreCase)
                    && targetId > 0
                    && !LegionAndRaidManagedDungeonIds.Contains(targetId)),

            Client110GrowthProgressKind.MonsterKill =>
                m.MissionType.Equals("kill monster proper dungeon", StringComparison.OrdinalIgnoreCase),

            Client110GrowthProgressKind.DailyMissionComplete =>
                m.MissionType.Equals("clear mission system", StringComparison.OrdinalIgnoreCase),

            Client110GrowthProgressKind.EquipmentGrowth =>
                m.MissionType.Equals("growth random option", StringComparison.OrdinalIgnoreCase),

            Client110GrowthProgressKind.MagicalBookAmalgamationOpen =>
                m.MissionType.Equals("open magical book store amalgamation tab", StringComparison.OrdinalIgnoreCase),

            _ => false
        };
    }

    private static LocalAssetsSnapshot ConsumeTemplateFromBag(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,
        uint templateId,
        uint requiredCount,
        long nowSec)
    {
        var candidates = LocalItemRules.All(assets)
            .Where(r => r.Location == 0
                && r.Template.TemplateId == templateId
                && r.Count > 0
                && !r.Attributes.Locked
                && !LocalFixedExpirationPolicy.IsExpired(r, nowSec)
                && LocalItemQuickSlots.OpenInventory(r, assets))
            .OrderBy(r => r.Slot)
            .ToList();

        uint remaining = requiredCount;
        var consumes = new List<LocalAssetDebit>();
        foreach (var row in candidates)
        {
            if (remaining == 0) break;
            uint take = Math.Min(remaining, row.Count);
            consumes.Add(new LocalAssetDebit(row.InstanceId, take, row));
            remaining -= take;
        }
        if (remaining > 0)
            throw new InvalidDataException($"利剑出鞘硬币不足（需要 {requiredCount} 个）");

        return LocalAssetMutations.PlanChange(account, assets, [.. consumes], [], new());
    }
}

public sealed class Client110GrowthSupportExecutor(
    ILocalAssetsStore assetsStore,
    IClient110GrowthSupportStore growthStore,
    Client110GrowthSupportCatalogData catalog,
    ILocalItemTemplates? fallbackTemplates,
    ICommandExecutor inner,
    Func<DateTimeOffset>? clock = null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is not Client110GrowthSupportCommand req)
            return await inner.ExecuteAsync(command, context, token);

        var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        var before = context.Snapshot.Get<LocalAssetsSnapshot>();
        var now = (clock ?? (() => DateTimeOffset.UtcNow))();

        CommandEffect Reject(string reason, Client110GrowthSupportState? current = null) => new(
            "Client110GrowthSupport",
            new Client110GrowthSupportOutcome(
                false,
                Client110GrowthSupportRules.NormalizeForCharacter(current, account.Selected, catalog, now, req.CurrentFame),
                Reason: reason,
                Account: account,
                Before: before,
                Assets: before));

        if (!LocalEntryRules.Owns(account, context.SessionId))
            return Reject("LeaseLost");
        if (account.Selected is null && !Client110GrowthSupportRules.SupportsAccountLevelExecution(req.Operation))
            return Reject("Selected character is absent");

        Client110GrowthSupportState? currentState = null;
        try
        {
            if (account.Selected is not null)
            {
                var candidate = before?.BelongsTo(account) == true ? before : null;
                before = await assetsStore.ReadAssetsAsync(account, candidate, token);
                LocalAssetsRules.Validate(before, account);
            }
            else
            {
                before = null;
            }
            currentState = await growthStore.ReadClient110GrowthSupportAsync(account, token);

            var plan = Client110GrowthSupportRules.Plan(
                account, before, currentState, req, catalog, fallbackTemplates, now);

            if (Client110GrowthSupportRules.SameState(plan.Previous, plan.Next)
                && !plan.AssetsChanged && !plan.MailDelivered)
            {
                return new CommandEffect(
                    "Client110GrowthSupport",
                    new Client110GrowthSupportOutcome(
                        true, plan.Next, Account: account, Before: before, Assets: before, AckValue0: plan.AckValue0));
            }

            var write = await growthStore.PrepareClient110GrowthSupportAsync(account, before, plan, token);
            try
            {
                var outcome = new Client110GrowthSupportOutcome(
                    true,
                    plan.Next,
                    Account: write.ProposedAccount,
                    Before: before,
                    Assets: before is not null ? write.ProposedAssets : null,
                    AssetsChanged: plan.AssetsChanged,
                    MailDelivered: plan.MailDelivered,
                    AckValue0: plan.AckValue0);
                return new CommandEffect(
                    "Client110GrowthSupport",
                    Prepared: new LocalDungeonPreparedEffect(
                        write,
                        new CommandEffect("Client110GrowthSupport", outcome),
                        Reject("PersistenceFailure", currentState)));
            }
            catch
            {
                write.Dispose();
                throw;
            }
        }
        catch (LocalEntryLeaseException) { return Reject("LeaseLost", currentState); }
        catch (LocalEntryPersistenceException ex)
        {
            string detail = ex.InnerException is { } inner
                ? $"{ex.Phase}:{inner.GetType().Name}({ex.Data["MySqlErrorNumber"]}):{inner.Message}"
                : ex.Phase;
            return Reject(detail, currentState);
        }
        catch (InvalidDataException ex) { return Reject(ex.Message, currentState); }
    }
}
