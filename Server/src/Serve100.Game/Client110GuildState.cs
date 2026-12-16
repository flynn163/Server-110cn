using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

/// <summary>
/// 110CN 公会全套扩展状态（P0 大厅 8 NPC / 福利 / 训练官 Buff / 硬币 / 资源产出；
/// P1 职位权限名 / 会标 / 改名 / 推荐频道 / 旗帜光环 / 签到 / 仓库与贡献日志 / 历史聊天；
/// P2 公会排名 / 红包 / 规格活动）。
/// 以独立 JSON 快照持久化，零侵入 100 级 MySQL Schema 约束。
/// </summary>
public sealed class Client110GuildNpcState
{
    public uint NpcId { get; set; }
    public byte Level { get; set; } = 1;
    public long UpgradeEndsAt { get; set; }
    public long ContractEndsAt { get; set; }
}

public sealed class Client110GuildBenefitEntry
{
    public uint BenefitId { get; set; }
    public short CountOrValue { get; set; }
    public long ExpireAt { get; set; }
}

public sealed class Client110GuildMemberExtState
{
    public ushort CharacterId { get; set; }
    public string CharacterName { get; set; } = "";
    public string CustomTitle { get; set; } = "";
    public uint GuildCoin { get; set; }
    public uint WeeklyContribution { get; set; }
    public uint TotalContribution { get; set; }
    public uint TodayAttendanceDay { get; set; } // yyyyMMdd
    public uint WaitContribution { get; set; }
    public long LastTrainerSwitchAt { get; set; }
    public List<Client110GuildBenefitEntry> IndividualBenefits { get; set; } = [];
    /// <summary>16 个训练官 Buff 槽位（5001..5016）：0=未解锁, 1=可买, 2=已买未激活, 3=已激活。</summary>
    public byte[] TrainerBuffStates { get; set; } = new byte[16];
    public uint HongbaoTodayDay { get; set; }
    public int HongbaoTodayTakenCount { get; set; }
    public int HongbaoTodayGiveCount { get; set; }
    public HashSet<uint> ClaimedSpecRewards { get; set; } = [];
}

public sealed class Client110GuildCargoHistoryRow
{
    public long Timestamp { get; set; }
    public byte Action { get; set; } // 0=存入, 1=取出
    public string CharacterName { get; set; } = "";
    public uint ItemId { get; set; }
    public uint Count { get; set; }
}

public sealed class Client110GuildMileageHistoryRow
{
    public long Timestamp { get; set; }
    public byte ReasonType { get; set; } // 0=通关, 1=签到, 2=捐献, 3=消费
    public string CharacterName { get; set; } = "";
    public int DeltaPoints { get; set; }
    public int DeltaFunds { get; set; }
    public int DeltaExperience { get; set; }
}

public sealed class Client110GuildChatHistoryRow
{
    public long Timestamp { get; set; }
    public ushort CharacterId { get; set; }
    public string CharacterName { get; set; } = "";
    public byte Job { get; set; }
    public string Text { get; set; } = "";
}

public sealed class Client110GuildHongbaoEntry
{
    public uint HongbaoId { get; set; }
    public uint ItemId { get; set; }
    public ushort SenderCharacterId { get; set; }
    public string SenderName { get; set; } = "";
    public byte TotalShares { get; set; }
    public byte RemainingShares { get; set; }
    public uint TotalRewardAmount { get; set; }
    public long CreatedAt { get; set; }
    public long ExpiresAt { get; set; }
    public List<Client110GuildHongbaoTakeRow> Takers { get; set; } = [];
}

public sealed class Client110GuildHongbaoTakeRow
{
    public ushort CharacterId { get; set; }
    public string CharacterName { get; set; } = "";
    public uint Amount { get; set; }
    public long TakenAt { get; set; }
}

public sealed class Client110GuildRecord
{
    public uint GuildId { get; set; }
    public string NameOverride { get; set; } = "";
    public string CachedName { get; set; } = "";
    public string CachedMasterName { get; set; } = "";
    public ushort CachedMemberCount { get; set; }
    public uint Mark32 { get; set; } // 低16位shape，高16位bg；0 表示沿用主表 mark
    public uint RecommendedChannel { get; set; }
    public int FlagItemId { get; set; } = -1;
    public int FlagAuraId { get; set; } = -1;

    // 110CN 养成资源（实时叠加/驱动 N70 Reform 与大厅升级）
    public ulong Experience { get; set; }
    public uint WeeklyContribution { get; set; }
    public uint WeeklyResetKey { get; set; } // 最近一次周四重置日 yyyyMMdd
    public uint PublicFunds { get; set; }
    public uint GuildCrystal { get; set; }
    public uint GuildPoints { get; set; }
    public uint LegacyGoldFund { get; set; }

    // 6 档职位名称与权限位（下标 0..5，0 保留）
    public string[] GradeNames { get; set; } = ["", "会长", "副会长", "高级会员", "普通会员", "新进会员"];
    public uint[] GradePermissions { get; set; } = [0u, 0x000FFFFFu, 0x0007FFFFu, 0x0000010Fu, 0x00000007u, 0x00000003u];

    // 大厅 8 个 NPC（400001060..400001067）
    public Dictionary<uint, Client110GuildNpcState> Npcs { get; set; } = [];
    public List<Client110GuildBenefitEntry> CommonBenefits { get; set; } = [];

    // 成员扩展（按 CharacterId）
    public Dictionary<ushort, Client110GuildMemberExtState> Members { get; set; } = [];

    // 日志与社交
    public uint TodayAttendanceDay { get; set; }
    public HashSet<ushort> TodayAttendedMembers { get; set; } = [];
    public List<Client110GuildCargoHistoryRow> CargoHistory { get; set; } = [];
    public List<Client110GuildMileageHistoryRow> MileageHistory { get; set; } = [];
    public List<Client110GuildChatHistoryRow> ChatHistory { get; set; } = [];
    public List<Client110GuildHongbaoEntry> Hongbaos { get; set; } = [];
    public uint NextHongbaoId { get; set; } = 1;
}

public sealed class Client110GuildPersistenceSnapshot
{
    public int Version { get; set; } = 1;
    public Dictionary<uint, Client110GuildRecord> Guilds { get; set; } = [];
}

public sealed record Client110GuildBenefitSpec(
    uint BenefitId,
    uint NpcId,
    byte RequiredNpcLevel,
    bool IsCommon,
    string Kind,
    uint PublicFundsCost,
    uint GuildCoinCost,
    uint GoldCost,
    uint DurationMinutes,
    short DefaultCountOrValue,
    uint OutputItemId = 0,
    uint OutputCount = 0);

public sealed record Client110GuildNpcTierSpec(
    byte Level,
    byte RequiredClass,
    byte RequiredLevel,
    uint PublicFunds,
    uint GuildCrystal,
    ushort UpgradeDays);

/// <summary>
/// 110CN PVF 实证静态配置表（来自 etc/guildreform.etc &amp; etc/guild.etc）。
/// </summary>
public static class Client110GuildRules
{
    public const uint GuardianStoneNpcId = 400001060u;
    public const uint GuardianSpriteNpcId = 400001061u;
    public const uint UpgradeMachineNpcId = 400001062u;
    public const uint RefineFurnaceNpcId = 400001063u;
    public const uint TrainerNpcId = 400001064u;
    public const uint AlchemistNpcId = 400001065u;
    public const uint WitchNpcId = 400001066u;
    public const uint EngineerNpcId = 400001067u;

    public const uint GuildCoinItemId = 490011648u;
    public const uint PureCrystalItemId = 490013121u;
    public const uint MaxGuildCrystal = 5000u;
    public const uint MaxContractDays = 90u;
    public const int MaxTrainerActiveBuffs = 12;
    public const int TrainerSwitchCooldownSeconds = 180;
    public const int MaxChatHistoryCount = 20; // N2081 客户端栈硬上限 20 条
    public const int MaxCargoHistoryCount = 50;
    public const int MaxMileageHistoryCount = 50;
    public const int MaxHongbaoDailyTake = 5;

    public static readonly uint[] AllHallNpcIds =
    [
        GuardianStoneNpcId, GuardianSpriteNpcId, UpgradeMachineNpcId, RefineFurnaceNpcId,
        TrainerNpcId, AlchemistNpcId, WitchNpcId, EngineerNpcId
    ];

    public static bool IsContractNpc(uint npcId) => npcId is >= TrainerNpcId and <= EngineerNpcId;
    public static byte MaxNpcLevel(uint npcId) => IsContractNpc(npcId) ? (byte)4 : (byte)5;

    public static readonly uint[] PublicFundsCaps = [0u, 1_000_000u, 1_200_000u, 1_500_000u, 2_000_000u, 3_000_000u];
    public static readonly uint[] GuildCoinCaps = [0u, 10_000u, 12_000u, 15_000u, 20_000u, 30_000u];
    public static readonly uint[] WeeklyContributionCaps = [0u, 2_000_000u, 3_000_000u, 5_000_000u, 7_000_000u, 10_000_000u];

    public static uint GetPublicFundsCap(byte guardianLevel) => PublicFundsCaps[Math.Clamp((int)guardianLevel, 1, 5)];
    public static uint GetGuildCoinCap(byte guardianLevel) => GuildCoinCaps[Math.Clamp((int)guardianLevel, 1, 5)];
    public static uint GetWeeklyContributionCap(byte guardianLevel) => WeeklyContributionCaps[Math.Clamp((int)guardianLevel, 1, 5)];

    /// <summary>契约 NPC 续约天数选项（1/7/15 天）及对应等级单价（公会资金）。</summary>
    public static bool TryGetContractCost(byte npcLevel, uint optionOrDays, out uint days, out uint publicFundsCost)
    {
        days = optionOrDays switch
        {
            0 or 1 => 1u,
            2 or 7 => 7u,
            3 or 15 => 15u,
            _ => 0u
        };
        if (days == 0 || npcLevel is < 1 or > 4)
        {
            publicFundsCost = 0;
            return false;
        }
        uint perDay = npcLevel switch
        {
            1 => 3_000u,
            2 => 6_000u,
            3 => 10_000u,
            4 => 15_000u,
            _ => 0u
        };
        publicFundsCost = perDay * days;
        return true;
    }

    /// <summary>5 阶 × 10 级累积经验门槛（etc/guildreform.etc [guild level exp]）。</summary>
    public static readonly (byte Class, byte Level, ulong Exp)[] LevelExperienceTable =
    [
        // low class
        (0, 1, 150_000ul), (0, 2, 305_250ul), (0, 3, 465_934ul), (0, 4, 632_241ul), (0, 5, 804_370ul),
        (0, 6, 982_523ul), (0, 7, 1_166_911ul), (0, 8, 1_357_753ul), (0, 9, 1_555_274ul), (0, 10, 1_759_709ul),
        // mid class
        (1, 1, 2_394_478ul), (1, 2, 3_051_465ul), (1, 3, 3_731_446ul), (1, 4, 4_435_226ul), (1, 5, 5_163_638ul),
        (1, 6, 5_917_545ul), (1, 7, 6_697_839ul), (1, 8, 7_505_443ul), (1, 9, 8_341_313ul), (1, 10, 9_206_439ul),
        // high class
        (2, 1, 11_892_654ul), (2, 2, 14_672_886ul), (2, 3, 17_550_427ul), (2, 4, 20_528_681ul), (2, 5, 23_611_175ul),
        (2, 6, 26_801_556ul), (2, 7, 30_103_600ul), (2, 8, 33_521_215ul), (2, 9, 37_058_447ul), (2, 10, 40_719_483ul),
        // guardian
        (3, 1, 49_139_864ul), (3, 2, 57_854_958ul), (3, 3, 66_875_081ul), (3, 4, 76_210_908ul), (3, 5, 85_873_489ul),
        (3, 6, 95_874_260ul), (3, 7, 106_225_059ul), (3, 8, 116_938_135ul), (3, 9, 128_026_169ul), (3, 10, 139_502_284ul),
        // conqueror
        (4, 1, 159_298_583ul), (4, 2, 179_787_752ul), (4, 3, 200_994_042ul), (4, 4, 222_942_552ul), (4, 5, 245_659_260ul),
        (4, 6, 269_171_053ul), (4, 7, 293_505_758ul), (4, 8, 318_692_178ul), (4, 9, 344_760_123ul), (4, 10, 371_740_446ul),
    ];

    public static (byte Class, byte Level) ComputeGuildClassAndLevel(byte guardianLevel, ulong experience)
    {
        byte guildClass = (byte)Math.Clamp(guardianLevel - 1, 0, 4);
        byte level = 1;
        foreach (var row in LevelExperienceTable)
        {
            if (row.Class == guildClass && row.Level == level && level < 10 && experience >= row.Exp)
                level++;
        }
        return (guildClass, level);
    }

    /// <summary>获取任意大厅 NPC 当前等级升下一级的消耗与前置条件。</summary>
    public static Client110GuildNpcTierSpec? GetUpgradeTier(uint npcId, byte currentLevel)
    {
        if (IsContractNpc(npcId))
        {
            if (currentLevel is < 1 or >= 4) return null;
            (uint funds, uint crystal, ushort days) = currentLevel switch
            {
                1 => (200_000u, 15u, (ushort)7),
                2 => (300_000u, 30u, (ushort)10),
                3 => (500_000u, 50u, (ushort)15),
                _ => (0u, 0u, (ushort)0)
            };
            byte reqClass = (byte)(currentLevel + 1); // 2=high, 3=guardian, 4=conqueror
            byte reqLevel = npcId switch
            {
                TrainerNpcId => 2,
                AlchemistNpcId => 1,
                WitchNpcId => currentLevel == 3 ? (byte)9 : (byte)10,
                EngineerNpcId => currentLevel == 3 ? (byte)7 : (byte)8,
                _ => 1
            };
            return new(currentLevel, reqClass, reqLevel, funds, crystal, days);
        }
        else
        {
            if (currentLevel is < 1 or >= 5) return null;
            (uint funds, uint crystal, ushort days) = currentLevel switch
            {
                1 => (100_000u, 1u, (ushort)5),
                2 => (200_000u, 15u, (ushort)7),
                3 => (300_000u, 30u, (ushort)10),
                4 => (500_000u, 50u, (ushort)15),
                _ => (0u, 0u, (ushort)0)
            };
            if (npcId == GuardianStoneNpcId)
                return new(currentLevel, (byte)(currentLevel - 1), 10, funds, crystal, days);
            byte reqClass = currentLevel; // 1=mid, 2=high, 3=guardian, 4=conqueror
            byte reqLevel = npcId switch
            {
                GuardianSpriteNpcId => 1,
                UpgradeMachineNpcId => 4,
                RefineFurnaceNpcId => currentLevel == 4 ? (byte)5 : (byte)6,
                _ => 1
            };
            return new(currentLevel, reqClass, reqLevel, funds, crystal, days);
        }
    }

    public static readonly ImmutableDictionary<uint, Client110GuildBenefitSpec> BenefitSpecs = BuildBenefits();

    private static ImmutableDictionary<uint, Client110GuildBenefitSpec> BuildBenefits()
    {
        var b = ImmutableDictionary.CreateBuilder<uint, Client110GuildBenefitSpec>();
        void Add(Client110GuildBenefitSpec s) => b[s.BenefitId] = s;

        // 守护石制作纯粹结晶体 (400001060): 1004/1009/1014/1019/1024
        uint[] gsIds = [1004, 1009, 1014, 1019, 1024];
        uint[] gsFunds = [10_000, 30_000, 50_000, 100_000, 200_000];
        uint[] gsYield = [1, 3, 5, 7, 10];
        for (int i = 0; i < 5; i++)
            Add(new(gsIds[i], GuardianStoneNpcId, (byte)(i + 1), true, "pure will crystal craft", gsFunds[i], 0, 0, 1440, (short)gsYield[i], PureCrystalItemId, gsYield[i]));

        // 守护精灵制作精炼时空石 (400001061): 2001/2003/2005/2007/2009
        uint[] spIds = [2001, 2003, 2005, 2007, 2009];
        uint[] spYield = [4, 6, 8, 12, 16];
        for (int i = 0; i < 5; i++)
            Add(new(spIds[i], GuardianSpriteNpcId, (byte)(i + 1), false, "purified teranium craft", 0, 400, 0, 1440, 1, 10158964u, spYield[i]));

        // 强化机 Buff (400001062): common 3001/3003/3005/3007/3009, individual 3002/3004/3006/3008/3010
        uint[] upFunds = [30_000, 60_000, 100_000, 150_000, 200_000];
        uint[] upCoins = [200, 400, 600, 800, 1000];
        for (int i = 0; i < 5; i++)
        {
            Add(new((uint)(3001 + i * 2), UpgradeMachineNpcId, (byte)(i + 1), true, "equip upgrade buff", upFunds[i], 0, 0, 180, (short)(i + 1)));
            Add(new((uint)(3002 + i * 2), UpgradeMachineNpcId, (byte)(i + 1), false, "equip upgrade buff", 0, upCoins[i], 0, 30, (short)(i + 1)));
        }

        // 锻造炉 Buff (400001063): common 4001/4003/4005/4007/4009, individual 4002/4004/4006/4008/4010
        for (int i = 0; i < 5; i++)
        {
            Add(new((uint)(4001 + i * 2), RefineFurnaceNpcId, (byte)(i + 1), true, "equip upgrade separate buff", upFunds[i], 0, 0, 180, (short)(i + 1)));
            Add(new((uint)(4002 + i * 2), RefineFurnaceNpcId, (byte)(i + 1), false, "equip upgrade separate buff", 0, upCoins[i], 0, 30, (short)(i + 1)));
        }

        // 训练教官 16 项 Buff (400001064): 5001..5016 (4系 × 4级)
        uint[] trCoins = [200, 400, 600, 1000];
        uint[] trGold = [300_000, 500_000, 800_000, 1_500_000];
        for (int cat = 0; cat < 4; cat++)
            for (int lv = 0; lv < 4; lv++)
                Add(new((uint)(5001 + cat * 4 + lv), TrainerNpcId, (byte)(lv + 1), false, "training buff", 0, trCoins[lv], trGold[lv], 0, 1));

        // 魔法师徽章合成 Buff (400001066): common 6001/6003/6005/6007, individual 6002/6004/6006/6008
        uint[] wiFunds = [60_000, 100_000, 150_000, 200_000];
        uint[] wiCoins = [400, 600, 800, 1000];
        for (int i = 0; i < 4; i++)
        {
            Add(new((uint)(6001 + i * 2), WitchNpcId, (byte)(i + 1), true, "emblem compound buff", wiFunds[i], 0, 0, 180, 5));
            Add(new((uint)(6002 + i * 2), WitchNpcId, (byte)(i + 1), false, "emblem compound buff", 0, wiCoins[i], 0, 30, 5));
        }

        // 炼金术师制作变身药水 (400001065): 7001..7005
        byte[] alReq = [1, 1, 2, 3, 4];
        uint[] alCoins = [200, 200, 300, 400, 500];
        uint[] alGold = [100_000, 100_000, 150_000, 300_000, 500_000];
        for (int i = 0; i < 5; i++)
            Add(new((uint)(7001 + i), AlchemistNpcId, alReq[i], false, "crafting item", 0, alCoins[i], alGold[i], 1440, 30, (uint)(490013242 + i), 30));

        // 工程师增幅 Buff (400001067): common 8001/8003/8005/8007, individual 8002/8004/8006/8008
        for (int i = 0; i < 4; i++)
        {
            Add(new((uint)(8001 + i * 2), EngineerNpcId, (byte)(i + 1), true, "equip amplify upgrade buff", wiFunds[i], 0, 0, 180, (short)(i + 2)));
            Add(new((uint)(8002 + i * 2), EngineerNpcId, (byte)(i + 1), false, "equip amplify upgrade buff", 0, wiCoins[i], 0, 30, (short)(i + 2)));
        }

        return b.ToImmutable();
    }

    public static uint CurrentDayKey(DateTimeOffset now)
    {
        var cst = now.ToOffset(TimeSpan.FromHours(8));
        return (uint)(cst.Year * 10000 + cst.Month * 100 + cst.Day);
    }

    public static uint CurrentThursdayResetKey(DateTimeOffset now)
    {
        var cst = now.ToOffset(TimeSpan.FromHours(8));
        int delta = ((int)cst.DayOfWeek - (int)DayOfWeek.Thursday + 7) % 7;
        var thu = cst.Date.AddDays(-delta);
        return (uint)(thu.Year * 10000 + thu.Month * 100 + thu.Day);
    }
}

/// <summary>
/// 线程安全、支持磁盘原子持久化的 110CN 公会扩展状态仓库。
/// </summary>
public sealed class Client110GuildStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly object _gate = new();
    private readonly string? _filePath;
    private readonly IClient110GuildPersistence? _persistence;
    private readonly Client110GuildPersistenceSnapshot _snapshot;

    public Client110GuildStateStore(string? filePath = null, IClient110GuildPersistence? persistence = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath) ? null : filePath;
        _persistence = persistence;
        if (persistence is null)
            _snapshot = Load(_filePath);
        else
        {
            _snapshot = new(); // Used only by unbound callers.
            persistence.Initialize(() => LoadForImport(_filePath));
        }
    }

    private static Client110GuildPersistenceSnapshot LoadForImport(string? path)
    {
        if (path is null)
            return new();
        try
        {
            return Client110GuildSnapshotDocument.Read(File.ReadAllBytes(path));
        }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
    }

    private static Client110GuildPersistenceSnapshot Load(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return new();
        try
        {
            string json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<Client110GuildPersistenceSnapshot>(json, JsonOptions) ?? new();
        }
        catch
        {
            return new();
        }
    }

    private void SaveLocked()
    {
        if (_filePath is null) return;
        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_snapshot, JsonOptions));
            File.Move(tmp, _filePath, overwrite: true);
        }
        catch
        {
            // 非致命磁盘写入错误不阻断在线游戏逻辑
        }
    }

    public T Read<T>(uint guildId, DateTimeOffset now, Func<Client110GuildRecord, T> selector, LocalGuildSnapshot? core = null)
    {
        if (_persistence is not null)
            return selector(PrepareGuild(_persistence.Read(), guildId, now, core));
        lock (_gate)
        {
            var rec = PrepareGuild(_snapshot, guildId, now, core);
            return selector(rec);
        }
    }

    public T Mutate<T>(uint guildId, DateTimeOffset now, Func<Client110GuildRecord, T> mutator, LocalGuildSnapshot? core = null, bool persist = true)
    {
        if (_persistence is not null)
            return persist
                ? _persistence.Mutate(snapshot => mutator(PrepareGuild(snapshot, guildId, now, core)))
                : mutator(PrepareGuild(_persistence.Read(), guildId, now, core));
        lock (_gate)
        {
            var rec = PrepareGuild(_snapshot, guildId, now, core);
            T result = mutator(rec);
            if (persist) SaveLocked();
            return result;
        }
    }

    public T ReadAll<T>(DateTimeOffset now, Func<IReadOnlyDictionary<uint, Client110GuildRecord>, T> selector)
    {
        if (_persistence is not null)
            return Select(_persistence.Read());
        lock (_gate)
            return Select(_snapshot);

        T Select(Client110GuildPersistenceSnapshot snapshot)
        {
            foreach (var rec in snapshot.Guilds.Values)
                AdvanceTimeLocked(rec, now);
            return selector(snapshot.Guilds);
        }
    }

    public static Client110GuildMemberExtState EnsureMember(Client110GuildRecord guild, ushort characterId, string characterName, DateTimeOffset now)
    {
        if (!guild.Members.TryGetValue(characterId, out var member))
        {
            member = new Client110GuildMemberExtState
            {
                CharacterId = characterId,
                CharacterName = characterName,
                TrainerBuffStates = new byte[16]
            };
            guild.Members[characterId] = member;
        }
        else if (!string.IsNullOrEmpty(characterName))
        {
            member.CharacterName = characterName;
        }
        if (member.TrainerBuffStates is null || member.TrainerBuffStates.Length != 16)
            member.TrainerBuffStates = new byte[16];

        uint today = Client110GuildRules.CurrentDayKey(now);
        if (member.HongbaoTodayDay != today)
        {
            member.HongbaoTodayDay = today;
            member.HongbaoTodayTakenCount = 0;
            member.HongbaoTodayGiveCount = 0;
        }
        RefreshTrainerUnlockStates(guild, member);
        return member;
    }

    public static void RefreshTrainerUnlockStates(Client110GuildRecord guild, Client110GuildMemberExtState member)
    {
        byte trainerLevel = guild.Npcs.TryGetValue(Client110GuildRules.TrainerNpcId, out var tr) ? tr.Level : (byte)1;
        for (int cat = 0; cat < 4; cat++)
        {
            for (int lv = 0; lv < 4; lv++)
            {
                int idx = cat * 4 + lv;
                bool unlocked = trainerLevel >= (lv + 1);
                if (unlocked && member.TrainerBuffStates[idx] == 0)
                    member.TrainerBuffStates[idx] = 1;
            }
        }
    }

    public static byte GuardianLevel(Client110GuildRecord guild)
        => guild.Npcs.TryGetValue(Client110GuildRules.GuardianStoneNpcId, out var gs) ? Math.Clamp(gs.Level, (byte)1, (byte)5) : (byte)1;

    public static Client110GuildRecord PrepareGuild(Client110GuildPersistenceSnapshot snapshot,
        uint guildId, DateTimeOffset now, LocalGuildSnapshot? core = null)
    {
        if (!snapshot.Guilds.TryGetValue(guildId, out var rec))
        {
            rec = new Client110GuildRecord { GuildId = guildId };
            snapshot.Guilds[guildId] = rec;
        }
        foreach (uint npcId in Client110GuildRules.AllHallNpcIds)
        {
            if (!rec.Npcs.ContainsKey(npcId))
                rec.Npcs[npcId] = new Client110GuildNpcState { NpcId = npcId, Level = 1 };
        }
        if (rec.GradeNames is null || rec.GradeNames.Length != 6)
            rec.GradeNames = ["", "会长", "副会长", "高级会员", "普通会员", "新进会员"];
        if (rec.GradePermissions is null || rec.GradePermissions.Length != 6)
            rec.GradePermissions = [0u, 0x000FFFFFu, 0x0007FFFFu, 0x0000010Fu, 0x00000007u, 0x00000003u];

        if (core is not null)
        {
            rec.CachedName = string.IsNullOrEmpty(rec.NameOverride) ? core.Name : rec.NameOverride;
            rec.CachedMemberCount = (ushort)core.Members.Length;
            var master = core.Members.FirstOrDefault(m => m.Grade == 1);
            if (master is not null) rec.CachedMasterName = master.Name;
            if (rec.Experience < core.Progress.Experience) rec.Experience = core.Progress.Experience;
            if (rec.PublicFunds < core.Progress.PublicFunds) rec.PublicFunds = core.Progress.PublicFunds;
            if (rec.GuildCrystal < core.Progress.GuildCrystal) rec.GuildCrystal = core.Progress.GuildCrystal;
            if (rec.GuildPoints < core.Progress.GuildPoints) rec.GuildPoints = core.Progress.GuildPoints;
            if (rec.LegacyGoldFund < core.Progress.LegacyGoldFund) rec.LegacyGoldFund = core.Progress.LegacyGoldFund;
            if (core.Progress.Guardian is { } g && rec.Npcs[Client110GuildRules.GuardianStoneNpcId].Level < g.Level)
                rec.Npcs[Client110GuildRules.GuardianStoneNpcId].Level = g.Level;
        }

        AdvanceTimeLocked(rec, now);
        return rec;
    }

    private static void AdvanceTimeLocked(Client110GuildRecord rec, DateTimeOffset now)
    {
        long unix = now.ToUnixTimeSeconds();
        // 1. 结算所有到期 NPC 升级与契约
        foreach (var npc in rec.Npcs.Values)
        {
            if (npc.UpgradeEndsAt > 0 && npc.UpgradeEndsAt <= unix)
            {
                byte maxLv = Client110GuildRules.MaxNpcLevel(npc.NpcId);
                if (npc.Level < maxLv) npc.Level++;
                npc.UpgradeEndsAt = 0;
            }
            if (npc.ContractEndsAt > 0 && npc.ContractEndsAt <= unix)
                npc.ContractEndsAt = 0;
        }

        // 2. 结算到期公共制作（如守护石生产纯粹的结晶体）并清理过期公共 Buff
        for (int i = rec.CommonBenefits.Count - 1; i >= 0; i--)
        {
            var entry = rec.CommonBenefits[i];
            if (entry.ExpireAt > 0 && entry.ExpireAt <= unix)
            {
                if (Client110GuildRules.BenefitSpecs.TryGetValue(entry.BenefitId, out var spec)
                    && spec.Kind == "pure will crystal craft" && spec.OutputCount > 0)
                {
                    rec.GuildCrystal = Math.Min(Client110GuildRules.MaxGuildCrystal, rec.GuildCrystal + spec.OutputCount);
                }
                rec.CommonBenefits.RemoveAt(i);
            }
        }

        // 3. 清理过期个人福利
        foreach (var member in rec.Members.Values)
        {
            member.IndividualBenefits.RemoveAll(e => e.ExpireAt > 0 && e.ExpireAt <= unix);
        }

        // 4. 每周四重置周贡献
        uint thuKey = Client110GuildRules.CurrentThursdayResetKey(now);
        if (rec.WeeklyResetKey != thuKey)
        {
            rec.WeeklyResetKey = thuKey;
            rec.WeeklyContribution = 0;
            foreach (var member in rec.Members.Values)
                member.WeeklyContribution = 0;
        }

        // 5. 每日重置出勤集合
        uint today = Client110GuildRules.CurrentDayKey(now);
        if (rec.TodayAttendanceDay != today)
        {
            rec.TodayAttendanceDay = today;
            rec.TodayAttendedMembers.Clear();
        }

        // 6. 清理过期红包
        rec.Hongbaos.RemoveAll(h => h.ExpiresAt > 0 && h.ExpiresAt <= unix);
    }
}
