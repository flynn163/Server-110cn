using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;

namespace Serve100.Protocol;

public sealed record Client110UpgradeRequest(LocalEquipmentUpgradeRequest Base, byte ExtraTail);

public sealed record Client110PurifyRequest(
    short TargetSlot,
    uint TargetItemId,
    short MaterialSlot,
    uint MaterialItemId);

public sealed record Client110AmplifyBookRequest(
    uint PrefixParam,
    byte Action,
    short TargetSlot,
    uint TargetItemId,
    short BookSlot,
    uint BookItemId,
    byte SelectedOption)
{
    public LocalEquipmentAmplifyBookRequest ToLegacy()
        => new(Action, TargetSlot, TargetItemId, BookSlot, BookItemId, SelectedOption, "");
}

public sealed record Client110QualityBoxRequest(
    ushort TargetSlot,
    uint TargetTemplate,
    byte DestinationList,
    ushort SourceSlot,
    ushort Mode);

public sealed record Client110MythologyBoxRequest(
    ushort TargetSlot,
    byte DestinationList,
    ushort SourceSlot);

public sealed record Client110MythologySingleBoxRequest(
    ushort TargetSlot,
    byte DestinationList,
    ushort SourceSlot,
    byte Option);

public sealed record Client110AvatarEmblemRequest(
    byte Space,
    ushort Target,
    uint Reference,
    ImmutableArray<LocalEmblemRowView> Rows,
    byte ExtraTail);

public sealed record Client110EquipmentEmblemRequest(
    ushort Target,
    uint Reference,
    ImmutableArray<LocalEmblemRowView> Rows,
    byte TargetLocation);

public sealed record Client110PetEvolutionRequest(
    byte List,
    ushort Slot,
    uint TemplateId,
    ushort SourceSlot,
    byte ExtraTail);

public sealed record Client110FestivalLotteryRequest(
    int Action,
    int ExtraParam,
    ImmutableArray<byte> Prefix13);

public sealed record Client110InheritanceRequest(
    ushort SourceSlot,
    uint SourceTemplateId,
    ushort TargetSlot,
    uint TargetTemplateId,
    int PortableTemplateId,
    int CostOptionId,
    byte SourceList,
    byte TargetList,
    byte Flag);

public sealed record Client110TextureRequest(
    ushort Slot,
    byte List,
    byte Texture,
    int PortableTemplateId,
    uint AltMaterial0,
    uint AltMaterial1,
    uint AltMaterial2);

public sealed record Client110EventRewardRequest(int EventId, int Parameter0, int Parameter1 = 0);

public sealed record Client110EpicTheoryRequest(int Action, int Parameter1, int Parameter2);

public readonly record struct Client110CardLotterySlot(int CardType, int IsOpened);

public sealed record Client110CardLotteryRequest(int Action, int Param);

public sealed record Client110ExchangePaymentItemEntry(ushort Slot, uint Count);

public sealed record Client110ExchangePaymentItemRequest(
    ImmutableArray<Client110ExchangePaymentItemEntry> Slots);

public sealed record Client110CardLotteryProjection(
    int GameType,
    int GameState,
    ImmutableArray<Client110CardLotterySlot> Slots,
    ImmutableArray<byte> CardSetUsedCounts,
    byte Mission0Points,
    bool Mission0Claimed,
    byte Mission1Points,
    bool Mission1Claimed,
    int CurrentCardSetIndex,
    bool HiddenRewardTriggered);

/// <summary>
/// 110CN 春节活动、大礼包、收集箱、附魔与全套养成道具协议编解码器。
/// 全部字节偏移与长度均基于 110CN 原生 DNF.exe (ImageBase 0x140000000) 反汇编实证：
/// - 强化/增幅 C80(17+DSTR) / ACK80(37B = 27B + 10B武器流光)
/// - 黄金增幅书/净化书 C205(18B无DSTR) / ACK205(17B/18B中部+4B U32)
/// - 品质/神话调整箱 C81(11B) / C1733(5B) / C1826(6B) 均插入 1B dstList
/// - 徽章打孔 C201(9+7n) / C907(8+7n) / C908(8B) / ACK908(5B = U8+U16+U16)
/// - 瞬移 C237(16B/17B) / ACK237(8B = U8+U16+U32+U8)
/// - 宠物进化/道具转化 C874(10B) / ACK874(6B)
/// - 新版节日/仲夏抽奖 C1934(21B) / ACK1934(5B成/7B败) / N2105(13B)，严禁使用 1910/2090
/// - 活动开关总表 N108(3+15n) 与 188B 容器刷新（N13/N14 背包/时装/宠物/共用库存/符文）
/// - Class1 统一 3B 失败包红线（含 ACK490/ACK451 绝不发 1B [0]）。
/// </summary>
public static class Client110FestivalItemsPackets
{
    public const ushort DisassembleOpcode = 26;
    public const ushort PotionOpcode = 44;
    public const ushort UpgradeOpcode = 80;
    public const ushort QualityBoxOpcode = 81;
    public const ushort EventVisibilityOpcode = 108;
    public const ushort AvatarEmblemOpcode = 201;
    public const ushort PurifyOpcode = 204;
    public const ushort AmplifyBookOpcode = 205;
    public const ushort TeleportOpcode = 237;
    public const ushort BeadEnchantOpcode = 272;
    public const ushort ForgeOpcode = 430;
    public const ushort AvatarAbilityChangeOpcode = 451;
    public const ushort AuraTeleportOpcode = LocalAuraTeleportPackets.Opcode;
    public const ushort PrivilegeTeleportOpcode = 1633;
    public const ushort AvatarDyeOpcode = 490;
    public const ushort ItemActionOpcode = 507;
    public const ushort CashPackageOpenOpcode = 510;
    public const ushort EventRewardOpcode = 680;
    public const ushort EpicTheoryOpcode = 1873;
    public const ushort EpicTheoryInfoNoticeOpcode = 2035;
    public const ushort PetEvolutionOpcode = 874;
    public const ushort EquipmentEmblemOpcode = 907;
    public const ushort EquipmentSocketOpcode = 908;
    public const ushort CollectBoxSelectOpcode = 1015;
    public const ushort CollectBoxAddOpcode = 1016;
    public const ushort CollectBoxRemoveOpcode = 1017;
    public const ushort CollectBoxExtendOpcode = 1018;
    public const ushort CollectBoxNoticeOpcode = 1018;
    public const ushort TextureChangeOpcode = 1538;
    public const ushort InheritanceOpcode = 1722;
    public const ushort MythologyQualityBoxOpcode = 1733;
    public const ushort RemodelOpcode = 1734;               // 0x06C6 UPGRADE_ITEM_REMODEL (C2S 0x468bec0 9B / ACK 0x3fa4210 -> jmp ACK80 37B)
    public const ushort MythologySingleQualityBoxOpcode = 1826;
    public const ushort SirocoConvertOpcode = 1847;         // 0x0737 EPIC_ITEM_CONVERT (C2S 0x189b8d0 23B / ACK 0x3f5ab20 9B)
    public const ushort BlackSelectionRandomOpcode = 1854;  // 0x073E RANDOM_CHANGE_ABILITY (C2S 0x13f85d0 11B / ACK 0x13f49e0 9B)
    public const ushort BlackSelectionApplyOpcode = 1855;   // 0x073F SET_CHANGE_ABILITY (C2S 0x13f8710 6B / ACK 0x13f5350 1B)
    public const ushort OzmaConvertOpcode = 1902;           // 0x076E EPIC_ITEM_CONVERT_OZMA_VER (C2S 0x18f6390 25B / ACK 0x3f5ad30 8B)
    public const ushort MythologyTransformOpcode = 1931;    // 0x078B TRANSFORMATION_MYTHOLOGY_ITEM (C2S 0x118731f 9B / ACK 0x3fa0c30 4B; 100-cap was 1908)
    public const ushort FestivalLotteryOpcode = 1934;
    public const ushort BlackSelectionSelectOpcode = 1946;  // 0x079A SELECT_CHANGE_ABILITY (C2S 0x13f86b0 6B / ACK 0x13f5120 5B; 100-cap was 1921)
    public const ushort BlackSelectionTransferOpcode = 1947;// 0x079B TRANSFER_CHANGE_ABILITY (C2S 0x13f8810 6B / ACK 0x13f5590 5B; 100-cap was 1922)
    public const ushort FestivalLotteryNoticeOpcode = 2105;
    public const ushort FestivalLotteryEventId = 2599; // 0x0A27 (0x118b544 / 0x118b6e9)
    public const ushort CardLotteryOpcode = 2144;       // 0x0860 (0x6ffc80 / 0x701fd0 / ACK 0x6ff400)
    public const ushort CardLotteryNoticeOpcode = 2447; // 0x098F (0x6ff5b0, 79B)
    public const ushort CardLotteryEventId = 2699;      // 0x0A8B (2023 金秋【瑞兔送福】)
    public const ushort ExchangePaymentItemOpcode = 2100;   // 0x0834 (0x21ced0 / ACK 0x21a6a0)
    public const ushort ExchangePaymentItemEventId = 2687;  // 0x0A7F (Live/Else/Chn/Common/package/Change/ExchangePaymentItemEvent.cos)
    public const int ExchangePaymentItemRequestBytes = 53;  // 0x35 = 13B 栈头 + 5 * (I32 slot, I32 count)
    public const int ExchangePaymentItemAcceptedBytes = 5;  // U8(1) + U32(totalRewardCount)

    /// <summary>
    /// 110CN 全天候常驻开放的团本/军团/特殊频道与克隆变换器 N108 活动开关（来源：原生 PVF etc/enterablespecialchannel.cos 与 DNF.exe 反汇编实证）：
    /// - 团本/军团/特殊频道（0x1445d4150 / 0x143240000..0x143256500 / 0x14278c780）：
    ///   181(0xb5)=安徒恩(ch23/25), 281(0x119)+282(0x11a)=卢克(ch32), 2449(0x991)=超时空漩涡(ch45),
    ///   414(0x19e)=普雷(ch50), 2505(0x9c9)+2506(0x9ca)=ch64/65, 462(0x1ce)=希洛克(ch67/68),
    ///   482(0x1e2)=奥兹玛(ch76/78), 2631(0xa47)=ch79, 776(0x308)=伊斯大陆(ch81),
    ///   641(0x281)=机械崛起开战(ch82), 640(0x280)=巴卡尔攻坚战(ch83), 621(0x26d)=次元回廊(ch84),
    ///   642(0x282)=幽暗岛(ch91), 2519(0x9d7)=频道选择分页开关, 2535(0x9e7)+2548(0x9f4)=云上未央(ch69), 2636=丹青笔记本；
    /// - 装扮变换器前端开关：
    ///   2626(0xa42)=稀有克隆武器装扮变换器(0x140e0c043), 2705(0xa91)=稀有克隆皮肤装扮变换器(0x140a03f93)。
    /// </summary>
    public static readonly ushort[] AlwaysOpenEndgameEventIds =
    [
        776, 640, 641, 621, 2636, 2449, 414, 462, 482, 642, 2535, 2548,
        181, 281, 282, 2505, 2506, 2631, 2519,
        2626, 2705,
        2691, 2692,
        2484, // Permanent platinum personal teleport HUD, including older festival catalogs.
        826, // Unknown Forest NPCs declare [default npc visible]0 / [open visible event]826.
        2514 // Weekly dungeon SeriaRoom cat NPC 400001083 declares [open visible event]2514 (Quest 8709).
    ];

    public const int UpgradeAcceptedBaseBytes = 37;       // 27B + 10B visualEffect (0x3fa3b13..34)
    public const int UpgradeVisualEffectBytes = 10;       // 10x ReadU8
    public const int PurifyRequestBytes = 12;             // 0x4697322..0x469737c: U16+U32+U16+U32
    public const int PurifyAcceptedBytes = 12;            // 0x3f8edc5..0x3f8edf7: U8(1)+U16+U32+U16+U8+U16
    public const int AmplifyBookRequestBytes = 18;        // 0x466edd0..0x466ee99
    public const int AmplifyBookAcceptedBaseBytes = 17;   // action != 2 (0x3f89ba5..0x3f89be6)
    public const int AmplifyBookAcceptedRandomBytes = 18; // action == 2 (+U8 level @ 0x3f89c01)
    public const int QualityBoxRequestBytes = 11;         // 0x468c242..0x468c2c2
    public const int MythologyBoxRequestBytes = 5;        // 0x1b1c84f..0x1b1c899
    public const int MythologySingleBoxRequestBytes = 6;  // 0x44353eb..0x4435438
    public const int EquipmentSocketAcceptedBytes = 5;    // 0x3f6c8b4..0x3f6c8cd: U8(1)+U16(target)+U16(material)
    public const int TeleportAcceptedBytes = 8;           // 0x3f9f0a0..0x3f9f0dc: U8(1)+U16+U32+U8
    public const int PetEvolutionRequestBytes = 10;       // 0x10e98e8..0x10e998f: 9B + U8(0xFF)
    public const int PetEvolutionAcceptedBytes = 6;       // 0x3fa0590..0x3fa06ea: U8(1)+U8(0)+U8(list)+U16(slot)+U8
    public const int FestivalLotteryRequestBytes = 21;    // 0x118fa8b..0x118fac1: 13B + I32 + I32
    public const int FestivalLotteryAcceptedBytes = 5;    // 0x118b530..0x118b5aa: U8(1) + I32
    public const int FestivalLotteryRejectedBytes = 7;    // 0x118b530..0x118b5aa: U8(0) + U16 + I32
    public const int FestivalLotteryNoticeBytes = 13;     // 0x118b6a0..0x118b6dc: 10B + 3B
    public const int InheritanceRequestBytes = 23;        // 0x140759623 / 0x141f6ce2c
    public const int InheritanceAcceptedBytes = 15;       // 0x143f7f6f0: U8(1)+U16+U32+U8+U16+U32+U8
    public const int TextureRequestBytes = 20;            // 0x1423c55c0: U16+U8+U8+I32+3*U32
    public const int CardUpgradeAcceptedBytes = 8;        // 0x1422d9140: U8(1)+U8+U32+U8+U8

    private static readonly Encoding GbkEncoding = CreateGbkEncoding();

    private static Encoding CreateGbkEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    // 110CN Class1 分发器 (0x1445ca255 / 0x1445ca296) 在 result==0 时统一消费 U16 errorCode，
    // 因此所有 Class1 失败包必须至少 3 字节，绝不发送 1B [0]。
    public static byte[] Rejected3B(ushort error = 0)
        => [0, unchecked((byte)error), unchecked((byte)(error >> 8))];

    public static byte[] AvatarDyeRejected(ushort error = 0) => Rejected3B(error);

    public static byte[] AvatarAbilityChangeRejected(ushort error = 0) => Rejected3B(error);

    // 110CN 拍卖行冷却配置事件 (0x96d = 2413):
    // 客户端启动在 0x144335c1e 无条件注册空 Event(2413)，拖入上架格 C182 (0x14527a328..375) 与
    // 上架 C183 (0x145279335..390) 直接访问 int_data.at(1) 无空校验；参数由 N108 尾部第二段
    // (0x1443533f6..55e -> 0x144337ae0 -> 0x140d4fef0) 注入，默认值沿用客户端 UI 兜底 700/100ms (0x1452974d7..528)。
    public const ushort AuctionCooldownEventId = 2413;
    public const ushort BattlePassEventId = 2520;
    public const int AuctionSearchCooldownMs = 700;
    public const int AuctionActionCooldownMs = 100;
    public const int EventParamEntryBytes = 50; // U16(eventId) + 12 * I32(params)

    // 110CN N108 (0x434e6f0 -> 0x4354260 + 0x43532b0):
    // U16(count) + count * [U16(eventId) + U32(0) + U32(0) + U32(0) + U8(0)]
    // + U8(paramCount) + paramCount * [U16(eventId) + 12 * I32(params)].
    // 始终携带 Event 2413 (700/100ms 拍卖行冷却防崩)；当战令激活时自动包含 Event 2520 及其截止时间参数；
    // 当每日签到 Event 2370 激活时 (0x4353f0d -> 0x2dde090)：int_data[0] 写入每日任务目标次数(this+0x47c)，
    // int_data[1..10] 写入最多 10 个双倍签到日(MMDD，如 1213 表示 12 月 13 日)。
    public static int[] UpcomingSundayMmdd(DateTimeOffset now, int count = 10)
    {
        int clamped = Math.Clamp(count, 0, 10);
        if (clamped == 0)
            return [];
        var cn = now.ToOffset(TimeSpan.FromHours(8));
        var serviceDate = cn.Hour < 6 ? cn.Date.AddDays(-1) : cn.Date;
        int daysUntilSunday = ((int)DayOfWeek.Sunday - (int)serviceDate.DayOfWeek + 7) % 7;
        var nextSunday = serviceDate.AddDays(daysUntilSunday);
        int[] result = new int[clamped];
        for (int i = 0; i < clamped; i++)
        {
            var d = nextSunday.AddDays(i * 7);
            result[i] = d.Month * 100 + d.Day;
        }
        return result;
    }

    private static byte[] SeriaShopMenu(int year)
    {
        const string title = "赛丽亚特别商店";
        const string fields = $"[title] `{title}`\n[menu string] `特别商店`\n" +
            "[menu icon image] 12\n[menu type] `event`\n";
        var start = new DateTimeOffset(year, 1, 1, 0, 0, 0, TimeSpan.FromHours(8));
        return new PacketWriter().U8(1).U8(0).U8(0)
            .Block(GbkEncoding.GetBytes(title)).Block([]).Block([])
            .I32(checked((int)start.ToUnixTimeSeconds()))
            .I32(checked((int)(start.AddYears(1).ToUnixTimeSeconds() - 1)))
            .Block([]).Block(GbkEncoding.GetBytes(fields)).U8(0).Bytes();
    }

    public static byte[] EventVisibility108(
        IReadOnlyList<ushort> eventIds,
        uint? battlePassEndsAt = null,
        int dailyAttendanceTargetCount = 1,
        IReadOnlyList<int>? dailyAttendanceDoubleDaysMmdd = null,
        int? seriaShopYear = null)
    {
        ArgumentNullException.ThrowIfNull(eventIds);
        bool includeBattlePassParam = battlePassEndsAt is > 0 and <= int.MaxValue;
        bool hasBattlePassId = false;
        bool hasDailyAttendanceId = false;
        for (int i = 0; i < eventIds.Count; i++)
        {
            if (eventIds[i] == BattlePassEventId)
                hasBattlePassId = true;
            else if (eventIds[i] == Client110AttendanceEventPackets.DailyAttendanceEventId)
                hasDailyAttendanceId = true;
        }
        int totalEvents = eventIds.Count + (includeBattlePassParam && !hasBattlePassId ? 1 : 0);
        if (totalEvents > 512)
            throw new ProtocolException("110CN N108 event visibility count exceeds safe bound");

        int paramCount = 1 + (includeBattlePassParam ? 1 : 0) + (hasDailyAttendanceId ? 1 : 0);
        var seen = new HashSet<ushort>();
        var menu = seriaShopYear is int year ? SeriaShopMenu(year) : null;
        var writer = new PacketWriter(3 + totalEvents * 15 + paramCount * EventParamEntryBytes + (menu?.Length ?? 0))
            .U16(checked((ushort)totalEvents));
        for (int i = 0; i < eventIds.Count; i++)
        {
            ushort id = eventIds[i];
            if (id == 0 || !seen.Add(id))
                throw new ProtocolException($"110CN N108 contains invalid or duplicate eventId '{id}'");
            writer.U16(id).U32(0).U32(0).U32(0);
            if (id == 521 && menu is not null) writer.Raw(menu);
            else writer.U8(0);
        }
        if (includeBattlePassParam && seen.Add(BattlePassEventId))
        {
            writer.U16(BattlePassEventId).U32(0).U32(0).U32(0).U8(0);
        }
        writer.U8(checked((byte)paramCount))
            .U16(AuctionCooldownEventId)
            .I32(AuctionSearchCooldownMs)
            .I32(AuctionActionCooldownMs)
            .Raw(new byte[40]);
        if (includeBattlePassParam)
        {
            writer.U16(BattlePassEventId)
                .U32(battlePassEndsAt!.Value)
                .Raw(new byte[44]);
        }
        if (hasDailyAttendanceId)
        {
            writer.U16(Client110AttendanceEventPackets.DailyAttendanceEventId)
                .I32(Math.Clamp(dailyAttendanceTargetCount, 0, 999));
            int doubleCount = dailyAttendanceDoubleDaysMmdd is null ? 0 : Math.Min(10, dailyAttendanceDoubleDaysMmdd.Count);
            for (int i = 0; i < 10; i++)
                writer.I32(i < doubleCount ? dailyAttendanceDoubleDaysMmdd![i] : 0);
            writer.I32(0);
        }
        return writer.Bytes();
    }

    // 110CN C80 (0x468e31d..0x468e42b / 0x468eb6f..0x468ecaf, cipher block=4):
    // U8(method) + U8(list) + U16(slot) + U32(templateId) + I16(mat) + I16(prot) + DSTR(name) + I16(npc) + I16(npcMat) + U8(extraTail).
    public static Client110UpgradeRequest ReadUpgrade110(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        byte method = reader.U8();
        byte list = reader.U8();
        ushort slot = reader.U16();
        uint templateId = reader.U32();
        short materialSlot = unchecked((short)reader.U16());
        short protectionSlot = unchecked((short)reader.U16());
        string displayName = ReadGbkBlock(ref reader, 512);
        short npc = unchecked((short)reader.U16());
        short npcMaterialSlot = unchecked((short)reader.U16());
        byte extraTail = reader.U8();
        ConsumeZeroPadding(ref reader, maxPadding: 3, "110CN C80 upgrade request");

        var legacy = new LocalEquipmentUpgradeRequest(
            method, list, slot, templateId, materialSlot, protectionSlot, displayName, npc, npcMaterialSlot);
        return new Client110UpgradeRequest(legacy, extraTail);
    }

    // 110CN ACK 80 (0x3fa2950..0x3fa3b40):
    // Legacy 27B (+ 1+10n when ResultCode==3) + trailing 10B weapon visual effect (10x ReadU8) = 37B standard.
    public static byte[] UpgradeAccepted37(LocalEquipmentUpgradeView view, ReadOnlySpan<byte> visualEffect10 = default)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (!visualEffect10.IsEmpty && visualEffect10.Length != UpgradeVisualEffectBytes)
            throw new ProtocolException($"110CN ACK 80 visual effect must be {UpgradeVisualEffectBytes} bytes");

        byte[] legacy = LocalEquipmentCraftPackets.Upgraded(view);
        byte[] result = new byte[legacy.Length + UpgradeVisualEffectBytes];
        legacy.CopyTo(result, 0);
        if (!visualEffect10.IsEmpty)
            visualEffect10.CopyTo(result.AsSpan(legacy.Length, UpgradeVisualEffectBytes));
        return result;
    }

    // 110CN C204 (0x4697322..0x469737c, 12B):
    // I16(targetSlot) + U32(targetItemId) + I16(materialSlot) + U32(materialItemId).
    public static Client110PurifyRequest ReadPurify110(ReadOnlySpan<byte> body)
    {
        if (body.Length < PurifyRequestBytes)
            throw new ProtocolException($"110CN C204 purify request must be at least {PurifyRequestBytes} bytes");

        var reader = new PacketReader(body);
        short targetSlot = unchecked((short)reader.U16());
        uint targetItemId = reader.U32();
        short materialSlot = unchecked((short)reader.U16());
        uint materialItemId = reader.U32();
        ConsumeZeroPadding(ref reader, maxPadding: 15, "110CN C204 purify request");
        return new Client110PurifyRequest(targetSlot, targetItemId, materialSlot, materialItemId);
    }

    // 110CN ACK 204 (0x3f8edc5..0x3f8edf7, 12B):
    // U8(1) + U16(materialSlot) + U32(materialRemaining) + U16(targetSlot) + U8(amplifyType) + U16(amplifyValue).
    public static byte[] PurifyAccepted110(
        short materialSlot,
        uint materialRemaining,
        short targetSlot,
        byte amplifyType,
        ushort amplifyValue)
    {
        if (materialSlot < 0 || targetSlot < 0 || materialRemaining > int.MaxValue || amplifyType > 4)
            throw new ProtocolException("Invalid 110CN ACK 204 purify response");

        return new PacketWriter(PurifyAcceptedBytes)
            .U8(1)
            .U16(unchecked((ushort)materialSlot))
            .U32(materialRemaining)
            .U16(unchecked((ushort)targetSlot))
            .U8(amplifyType)
            .U16(amplifyValue)
            .Bytes();
    }

    // 110CN C430 random forge ticket (e.g. 2683049): overwrites weapon forge level to any rolled value 0..8.
    public static byte[] ForgedRandomTicket(
        byte list,
        ushort slot,
        short materialSlot,
        uint remaining,
        byte previousLevel,
        byte newLevel,
        bool succeeded = true)
    {
        if (previousLevel > 8 || newLevel > 8 || remaining > int.MaxValue || materialSlot < 0 || list is not (0 or 3))
            throw new ProtocolException("Invalid random forge-ticket response");

        return new PacketWriter(13)
            .U8(1)
            .U16(unchecked((ushort)materialSlot))
            .U32(remaining)
            .U8(previousLevel)
            .U8(succeeded ? (byte)0 : (byte)1)
            .U8(newLevel)
            .U8(list)
            .U16(slot)
            .Bytes();
    }

    // 110CN C205 (0x466edd0..0x466ee99, cipher block=16):
    // U32(prefixParam) + U8(action) + I16(targetSlot) + U32(targetItemId) + I16(bookSlot) + U32(bookItemId) + U8(selectedOption) = 18B (no DSTR).
    public static Client110AmplifyBookRequest ReadAmplifyBook110(ReadOnlySpan<byte> body)
    {
        if (body.Length < AmplifyBookRequestBytes)
            throw new ProtocolException($"110CN C205 amplify book request must be at least {AmplifyBookRequestBytes} bytes");

        var reader = new PacketReader(body);
        uint prefixParam = reader.U32();
        byte action = reader.U8();
        short targetSlot = unchecked((short)reader.U16());
        uint targetItemId = reader.U32();
        short bookSlot = unchecked((short)reader.U16());
        uint bookItemId = reader.U32();
        byte selectedOption = reader.U8();
        if (action > 2)
            throw new ProtocolException("110CN C205 amplify book action is unsupported");
        ConsumeZeroPadding(ref reader, maxPadding: 15, "110CN C205 amplify book request");

        return new Client110AmplifyBookRequest(
            prefixParam, action, targetSlot, targetItemId, bookSlot, bookItemId, selectedOption);
    }

    // 110CN ACK 205 (0x3f898b0, 0x3f89ba5..0x3f89c01):
    // U8(1) + U8(action) + U16(bookSlot) + U32(bookRemaining) + U32(targetList) + U16(targetSlot) + U8(amplifyType) + U16(amplifyValue) + [action==2 ? U8(upgradeLevel)] = 17B / 18B.
    // Keep the public parameter name. The client looks up (extraValue, targetSlot) at 0x3f89c51 before presenting the result.
    public static byte[] AmplifyBookAccepted110(
        byte action,
        short bookSlot,
        uint bookRemaining,
        short targetSlot,
        byte amplifyType,
        byte upgradeLevel,
        uint extraValue = 0,
        ushort amplifyValue = 0)
    {
        if (action > 2 || bookSlot < 0 || targetSlot < 0 || bookRemaining > int.MaxValue || amplifyType is < 1 or > 4 || upgradeLevel > 31)
            throw new ProtocolException("Invalid 110CN ACK 205 amplification book response");

        var writer = new PacketWriter(action == 2 ? AmplifyBookAcceptedRandomBytes : AmplifyBookAcceptedBaseBytes)
            .U8(1)
            .U8(action)
            .U16(unchecked((ushort)bookSlot))
            .U32(bookRemaining)
            .U32(extraValue)
            .U16(unchecked((ushort)targetSlot))
            .U8(amplifyType)
            .U16(amplifyValue);
        if (action == 2)
            writer.U8(upgradeLevel);
        return writer.Bytes();
    }

    // 110CN C81 (0x468c242..0x468c2c2, cipher block=8):
    // U16(targetSlot) + U32(targetTemplate) + U8(dstList) + U16(sourceSlot) + U16(mode) = 11B.
    public static Client110QualityBoxRequest ReadQualityBox110(ReadOnlySpan<byte> body)
    {
        if (body.Length < QualityBoxRequestBytes)
            throw new ProtocolException($"110CN C81 quality box request requires {QualityBoxRequestBytes} bytes");

        var reader = new PacketReader(body);
        ushort targetSlot = reader.U16();
        uint targetTemplate = reader.U32();
        byte dstList = reader.U8();
        ushort sourceSlot = reader.U16();
        ushort mode = reader.U16();
        ConsumeZeroPadding(ref reader, maxPadding: 7, "110CN C81 quality box request");
        return new Client110QualityBoxRequest(targetSlot, targetTemplate, dstList, sourceSlot, mode);
    }

    // 110CN C1733 (0x1b1c84f..0x1b1c899, cipher block=8):
    // U16(targetSlot) + U8(dstList) + U16(sourceSlot) = 5B.
    public static Client110MythologyBoxRequest ReadMythologyBox110(ReadOnlySpan<byte> body)
    {
        if (body.Length < MythologyBoxRequestBytes)
            throw new ProtocolException($"110CN C1733 mythology box request requires {MythologyBoxRequestBytes} bytes");

        var reader = new PacketReader(body);
        ushort targetSlot = reader.U16();
        byte dstList = reader.U8();
        ushort sourceSlot = reader.U16();
        ConsumeZeroPadding(ref reader, maxPadding: 7, "110CN C1733 mythology box request");
        return new Client110MythologyBoxRequest(targetSlot, dstList, sourceSlot);
    }

    // 110CN C1826 (0x44353eb..0x4435438, cipher block=8):
    // U16(targetSlot) + U8(dstList) + U16(sourceSlot) + U8(option) = 6B.
    public static Client110MythologySingleBoxRequest ReadMythologySingleBox110(ReadOnlySpan<byte> body)
    {
        if (body.Length < MythologySingleBoxRequestBytes)
            throw new ProtocolException($"110CN C1826 single mythology box request requires {MythologySingleBoxRequestBytes} bytes");

        var reader = new PacketReader(body);
        ushort targetSlot = reader.U16();
        byte dstList = reader.U8();
        ushort sourceSlot = reader.U16();
        byte option = reader.U8();
        ConsumeZeroPadding(ref reader, maxPadding: 7, "110CN C1826 single mythology box request");
        return new Client110MythologySingleBoxRequest(targetSlot, dstList, sourceSlot, option);
    }

    // 110CN C201 (0x559192e..0x55919f7, cipher block=8):
    // U8(space) + U16(target) + U32(ref) + U8(count) + count*(U16+U32+U8) + U8(extraTail) = 9 + 7*count B.
    public static Client110AvatarEmblemRequest ReadAvatarEmblem110(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        byte space = reader.U8();
        ushort target = reader.U16();
        uint reference = reader.U32();
        byte count = reader.U8();
        if (space is not (1 or 3) || count is < 1 or > 5)
            throw new ProtocolException("110CN C201 avatar emblem request header is invalid");
        var rows = ReadEmblemRows(ref reader, count);
        byte extraTail = reader.U8();
        ConsumeZeroPadding(ref reader, maxPadding: 7, "110CN C201 avatar emblem request");
        if (target > 479 || reference is 0 or uint.MaxValue)
            throw new ProtocolException("110CN C201 avatar emblem target exceeds native bounds");
        return new Client110AvatarEmblemRequest(space, target, reference, rows, extraTail);
    }

    // 110CN C907 (0x55918f2..0x55919f7, cipher block=8):
    // U16(target) + U32(template) + U8(count) + count*(U16+U32+U8) + U8(isCarried).
    // 0x55919d5..0x55919f2 writes 0 for native list 3 (worn), 1 for carried equipment.
    public static Client110EquipmentEmblemRequest ReadEquipmentEmblem110(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        ushort target = reader.U16();
        uint reference = reader.U32();
        byte count = reader.U8();
        if (count is < 1 or > 2)
            throw new ProtocolException("110CN C907 equipment emblem request count is invalid");
        var rows = ReadEmblemRows(ref reader, count);
        byte isCarried = reader.U8();
        ConsumeZeroPadding(ref reader, maxPadding: 7, "110CN C907 equipment emblem request");
        if (target > 479 || reference is 0 or uint.MaxValue || isCarried > 1)
            throw new ProtocolException("110CN C907 equipment emblem target exceeds native bounds");
        return new Client110EquipmentEmblemRequest(target, reference, rows, isCarried == 0 ? (byte)3 : (byte)0);
    }

    // 110CN C908 (0x43f5dde..0x43f5e43): 8B identical to 100-cap (LocalEmblemPackets.ReadSocket tolerates zero block padding).
    public static (ushort Target, uint Reference, ushort Material) ReadEquipmentSocket110(ReadOnlySpan<byte> body)
        => LocalEmblemPackets.ReadSocket(body);

    // 110CN ACK 908 (0x3f6c870..0x3f6c98a):
    // Rebuilt 5B layout: U8(1) + U16(targetSlot @ [rsp+0x48]) + U16(materialSlot @ [rsp+0x40]).
    public static byte[] EquipmentSocketAccepted5(ushort targetSlot, ushort materialSlot)
    {
        if (targetSlot > 479 || materialSlot > 374)
            throw new ProtocolException("Invalid 110CN ACK 908 equipment socket slots");
        return new PacketWriter(EquipmentSocketAcceptedBytes)
            .U8(1)
            .U16(targetSlot)
            .U16(materialSlot)
            .Bytes();
    }

    // 110CN C237 (0xcf8d56 / 0x4464265 / 0x44e959e, cipher block=8): 16B or 17B (17B pads to 24B with 7 zero bytes).
    public static LocalTeleportRequest ReadTeleport110(ReadOnlySpan<byte> body)
    {
        if (body.Length is 16 or 17)
            return LocalTeleportPackets.Read(body);
        if (body.Length is > 17 and <= 24 && body.Slice(17).IndexOfAnyExcept((byte)0) < 0)
            return LocalTeleportPackets.Read(body.Slice(0, 17));
        throw new ProtocolException("110CN C237 teleport request must be 16 or 17 logical bytes");
    }

    // 110CN ACK 237 (0x3f9f0a0..0x3f9f0dc):
    // U8(1) + U16(slot) + U32(templateId) + U8(modeOrList) = 8B.
    public static byte[] TeleportAccepted8(ushort slot, uint templateId, byte modeOrList)
        => new PacketWriter(TeleportAcceptedBytes)
            .U8(1)
            .U16(slot)
            .U32(templateId)
            .U8(modeOrList)
            .Bytes();

    // C1633 0x44e9656..0x44e96ab: uninitialized WriteStruct header + world map destination.
    public static (uint Town, byte Area, ushort X, ushort Y) ReadPrivilegeTeleport(ReadOnlySpan<byte> body)
    {
        if (body.Length is not (22 or 32) || body[22..].IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException("110CN C1633 privilege teleport requires 22 bytes plus optional block padding");
        var r = new PacketReader(body[13..22]);
        uint town = r.U32();
        byte area = r.U8();
        ushort x = r.U16(), y = r.U16();
        r.End();
        if (town > byte.MaxValue || x > short.MaxValue || y > short.MaxValue)
            throw new ProtocolException("110CN C1633 destination exceeds town bounds");
        return (town, area, x, y);
    }

    // ACK 0x231f660 reads 8 bytes on both branches but never uses their values.
    public static byte[] PrivilegeTeleportAck(bool success) => success
        ? new PacketWriter(9).U8(1).U64(0).Bytes()
        : new PacketWriter(11).U8(0).U16(1).U64(0).Bytes();

    // 110CN C462 光环瞬移 (DNF.exe 0x32bdd00 / 0x44e942f / 0x44643e6 / 0x446445d):
    // U32(User) + U32(Npc) + U32(Town) + U8(Area) + U16(X) + U16(Y) + U8(Direction) = 18B (+可选零填充)。
    // 支持 3 种原生模式：世界地图选点 (User=FFFF, Npc=FFFF, Dir=5)、NPC 列表选点 (User=FFFF, Npc!=FFFF, Dir=5)、
    // 同频道角色传送 (User<=FFFF, Npc=FFFF, Town=FFFF, Area=FF, X=FFFF, Y=FFFF, Dir=FF)。
    public static LocalAuraTeleportRequest ReadAuraTeleport110(ReadOnlySpan<byte> body)
    {
        if (body.Length < 18 || body[18..].IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException("110CN C462 aura teleport request must contain 18 bytes and only zero padding");

        var reader = new PacketReader(body);
        var request = new LocalAuraTeleportRequest(
            reader.U32(), reader.U32(), reader.U32(), reader.U8(), reader.U16(), reader.U16(), reader.U8());
        reader.Raw(reader.Remaining);
        reader.End();

        bool peerMode = request.User is > 0 and <= ushort.MaxValue
            && request.Npc == uint.MaxValue
            && request.Town == uint.MaxValue
            && request.Area == byte.MaxValue
            && request.X == ushort.MaxValue
            && request.Y == ushort.MaxValue
            && request.Direction == byte.MaxValue;
        bool mapOrNpcMode = request.User == uint.MaxValue
            && request.Direction == 5
            && request.Town <= byte.MaxValue
            && request.X <= short.MaxValue
            && request.Y <= short.MaxValue;

        if (!peerMode && !mapOrNpcMode)
            throw new ProtocolException("110CN C462 aura teleport destination or mode is unsupported");

        return request;
    }

    // 110CN ACK 462 (DNF.exe 0x32bd600..0x32bda10):
    // 成功 = [1] (1B)；失败 = U8(0) + U16(err) + U32(remainingCooldownSec) (7B; err=22 显示冷却秒数, err=23 通用不可用)。
    public static byte[] AuraTeleportAccepted1() => LocalAuraTeleportPackets.Accepted();

    public static byte[] AuraTeleportRejected7(ushort error = 23, uint remainingCooldownSeconds = 0)
        => new PacketWriter(7)
            .U8(0)
            .U16(error)
            .U32(remainingCooldownSeconds)
            .Bytes();

    // 110CN C874 (0x10e98e8..0x10e998f / 0x442b21c..0x442b2c3, cipher block=8):
    // U8(list) + U16(slot) + U32(templateId) + U16(sourceSlot) + U8(extraTail=0xFF) = 10B.
    public static Client110PetEvolutionRequest ReadPetEvolution110(ReadOnlySpan<byte> body)
    {
        if (body.Length < PetEvolutionRequestBytes)
            throw new ProtocolException($"110CN C874 pet evolution request requires {PetEvolutionRequestBytes} bytes");

        var reader = new PacketReader(body);
        byte list = reader.U8();
        ushort slot = reader.U16();
        uint templateId = reader.U32();
        ushort sourceSlot = reader.U16();
        byte extraTail = reader.U8();
        ConsumeZeroPadding(ref reader, maxPadding: 7, "110CN C874 pet evolution request");
        return new Client110PetEvolutionRequest(list, slot, templateId, sourceSlot, extraTail);
    }

    // 110CN ACK 874 (0x3fa0590..0x3fa06ea):
    // U8(1) + U8(mode=0) + U8(list) + U16(slot) + U8(extraFlag=0) = 6B.
    public static byte[] PetEvolutionAccepted6(byte list, ushort slot, byte extraFlag = 0)
        => new PacketWriter(PetEvolutionAcceptedBytes)
            .U8(1)
            .U8(0)
            .U8(list)
            .U16(slot)
            .U8(extraFlag)
            .Bytes();

    // 110CN C1934 (0x118fa8b..0x118fac1, cipher block=16):
    // Raw(13B opaque prefix) + I32(action @ +0x0D) + I32(extraParam @ +0x11) = 21B.
    public static Client110FestivalLotteryRequest ReadFestivalLottery110(ReadOnlySpan<byte> body)
    {
        if (body.Length < FestivalLotteryRequestBytes)
            throw new ProtocolException($"110CN C1934 festival lottery request requires {FestivalLotteryRequestBytes} bytes");

        var reader = new PacketReader(body);
        byte[] prefix = reader.Raw(13).ToArray();
        int action = reader.I32();
        int extraParam = reader.I32();
        ConsumeZeroPadding(ref reader, maxPadding: 15, "110CN C1934 festival lottery request");
        if (action is not (0 or 1 or 2))
            throw new ProtocolException("110CN C1934 festival lottery action is unsupported");

        return new Client110FestivalLotteryRequest(action, extraParam, ImmutableArray.Create(prefix));
    }

    // 110CN ACK 1934 (0x118b530..0x118b5aa):
    // Unconditionally reads 4B after common prefix -> success = U8(1) + I32(resultCode) = 5B;
    // failure = U8(0) + U16(commonError) + I32(reason) = 7B.
    public static byte[] FestivalLotteryAccepted5(int resultCode = 0)
        => new PacketWriter(FestivalLotteryAcceptedBytes).U8(1).I32(resultCode).Bytes();

    public static byte[] FestivalLotteryRejected7(ushort commonError = 4, int reason = 4)
        => new PacketWriter(FestivalLotteryRejectedBytes).U8(0).U16(commonError).I32(reason).Bytes();

    // 110CN N2105 (0x118b6a0..0x118b735, eventId 0xA27 = 2599):
    // I32(resultIndex) + U8(chance) + I32(claimedMask) + U8(completeClaimed) + U8(resetCount) + U16(extra1) = 13B.
    // Supports both legacy 16-slot (0x1FFFE, chance<=4) and 2024 PurchasePackage 20-slot (0x1FFFFE, chance<=100, reset<=3).
    public static byte[] FestivalLotteryNotice13(
        int resultIndex,
        byte chance,
        uint claimedMask,
        bool completeClaimed,
        byte extra0 = 0,
        ushort extra1 = 0)
    {
        if (resultIndex is < -1 or > 20 || resultIndex == 0 || chance > 100
            || (claimedMask & ~0x1FFFFEu) != 0)
            throw new ProtocolException("Invalid 110CN N2105 festival lottery projection");

        return new PacketWriter(FestivalLotteryNoticeBytes)
            .I32(resultIndex)
            .U8(chance)
            .I32(checked((int)claimedMask))
            .U8(completeClaimed ? (byte)1 : (byte)0)
            .U8(extra0)
            .U16(extra1)
            .Bytes();
    }

    // 110CN 零填充安全读取辅助（兼容未裁剪密文块对齐零填充的 110CN 帧）
    public static LocalPotionUseRequest ReadPotion110(ReadOnlySpan<byte> body)
    {
        if (body.Length == 15)
            return LocalPotionPackets.Read(body);
        if (body.Length is > 15 and <= 16 && body.Slice(15).IndexOfAnyExcept((byte)0) < 0)
            return LocalPotionPackets.Read(body.Slice(0, 15));
        throw new ProtocolException("110CN C44 potion request must contain 15 logical bytes");
    }

    public static LocalQuestTicketDto ReadItemAction110(ReadOnlySpan<byte> body)
    {
        if (body.Length == 19)
            return LocalQuestTicketPackets.Read(body);
        if (body.Length is > 19 and <= 32 && body.Slice(19).IndexOfAnyExcept((byte)0) < 0)
            return LocalQuestTicketPackets.Read(body.Slice(0, 19));
        throw new ProtocolException("110CN C507 item action request must contain 19 logical bytes");
    }

    public static LocalGiftBoxRequest ReadCashPackageOpen110(ReadOnlySpan<byte> body)
    {
        if (body.Length < 3)
            throw new ProtocolException("110CN C510 cash package request is truncated");
        int logicalLength = 3 + 5 * body[2];
        if (body.Length == logicalLength)
            return LocalCommercePackets.ReadGiftBoxOpen(body);
        if (body.Length > logicalLength && body.Length - logicalLength <= 7
            && body.Slice(logicalLength).IndexOfAnyExcept((byte)0) < 0)
            return LocalCommercePackets.ReadGiftBoxOpen(body.Slice(0, logicalLength));
        throw new ProtocolException("110CN C510 cash package request length mismatch");
    }

    public static LocalDisassemblyRequest ReadDisassembly110(ReadOnlySpan<byte> body)
    {
        if (body.Length < 8)
            throw new ProtocolException("110CN C26 disassembly request is truncated");
        int logicalLength = 8 + 2 * body[7];
        if (body.Length == logicalLength)
            return LocalCommercePackets.ReadDisassembly(body,allowPetArtifacts:true);
        if (body.Length > logicalLength && body.Length - logicalLength <= 15
            && body.Slice(logicalLength).IndexOfAnyExcept((byte)0) < 0)
            return LocalCommercePackets.ReadDisassembly(body.Slice(0, logicalLength),allowPetArtifacts:true);
        throw new ProtocolException("110CN C26 disassembly request length mismatch");
    }

    public static LocalEquipmentBeadRequest ReadBead110(ReadOnlySpan<byte> body)
    {
        if (body.Length == 10)
            return LocalEquipmentCraftPackets.ReadBead(body);
        if (body.Length is > 10 and <= 16 && body.Slice(10).IndexOfAnyExcept((byte)0) < 0)
            return LocalEquipmentCraftPackets.ReadBead(body.Slice(0, 10));
        throw new ProtocolException("110CN C272 bead enchant request must contain 10 logical bytes");
    }

    public static LocalEquipmentForgeRequest ReadForge110(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        byte list = reader.U8();
        ushort slot = reader.U16();
        uint templateId = reader.U32();
        short materialSlot = unchecked((short)reader.U16());
        string displayName = ReadGbkBlock(ref reader, 512);
        byte mode = reader.U8();
        ConsumeZeroPadding(ref reader, maxPadding: 3, "110CN C430 forge request");
        return new LocalEquipmentForgeRequest(list, slot, templateId, materialSlot, displayName, mode);
    }

    public static LocalCollectBoxRequest ReadCollectBox110(ushort opcode, ReadOnlySpan<byte> body)
    {
        int logicalLength = opcode switch
        {
            CollectBoxSelectOpcode => 1,
            CollectBoxAddOpcode or CollectBoxExtendOpcode => 8,
            CollectBoxRemoveOpcode => 5,
            _ => throw new ProtocolException("Unknown 110CN collect box opcode")
        };
        if (body.Length == logicalLength)
            return LocalCollectBoxPackets.Read(opcode, body);
        if (body.Length > logicalLength && body.Length - logicalLength <= 15
            && body.Slice(logicalLength).IndexOfAnyExcept((byte)0) < 0)
            return LocalCollectBoxPackets.Read(opcode, body.Slice(0, logicalLength));
        throw new ProtocolException($"110CN collect box opcode {opcode} length mismatch");
    }

    // ======================== 188B 容器同步辅助（N13/N14） ========================

    // N14 list=0 增量更新（支持携带绝对金币 slot=0 / 复活币 slot=1 + 变更槽位 + 删除槽位，全部 188B）
    public static byte[] OrdinaryBagDeltaWithWallet188(
        uint? gold,
        IReadOnlyList<LocalBagItemView> updates,
        IReadOnlyList<ushort>? deletedSlots = null,
        uint? coin = null)
    {
        ArgumentNullException.ThrowIfNull(updates);
        IReadOnlyList<ushort> cleared = deletedSlots ?? [];
        if (updates.Any(x => x is null || x.Slot is < 3 or > 374)
            || cleared.Any(s => s is < 3 or > 374)
            || updates.Select(x => x.Slot).Distinct().Count() != updates.Count
            || cleared.Distinct().Count() != cleared.Count
            || updates.Any(x => cleared.Contains(x.Slot)))
            throw new ProtocolException("110CN 188B ordinary bag delta slots are invalid");

        int totalRows = updates.Count + cleared.Count + (gold.HasValue ? 1 : 0) + (coin.HasValue ? 1 : 0);
        if (totalRows > 372)
            throw new ProtocolException("110CN 188B ordinary bag delta exceeds capacity");

        var writer = new PacketWriter(3 + totalRows * Client110AssetsPackets.ItemRowBytes)
            .U8(0)
            .U16(checked((ushort)totalRows));
        if (gold is { } goldAmount)
            writer.Raw(Client110AssetsPackets.WalletRow(0, 0, Math.Min(goldAmount, (uint)int.MaxValue)));
        if (coin is { } coinAmount)
            writer.Raw(Client110AssetsPackets.WalletRow(1, 1, coinAmount));
        foreach (var item in updates.OrderBy(x => x.Slot))
            writer.Raw(Client110AssetsPackets.ItemRow(item));
        foreach (ushort slot in cleared.Order())
            writer.Raw(Client110AssetsPackets.EmptyDeleteRow(slot));
        return writer.Bytes();
    }

    // N14 list=3 单槽普通穿戴装备 188B 更新/删除
    public static byte[] OrdinaryWornSlotDelta188(ushort slot, LocalBagItemView? item)
    {
        if (item is not null && (!item.Equipment || item.Slot != slot))
            throw new ProtocolException("110CN 188B ordinary worn slot update mismatch");
        return new PacketWriter(3 + Client110AssetsPackets.ItemRowBytes)
            .U8(3)
            .U16(1)
            .Raw(item is null ? Client110AssetsPackets.EmptyDeleteRow(slot) : Client110AssetsPackets.ItemRow(item))
            .Bytes();
    }

    // N13 list=1 时装背包：188B Core + 原版 AvatarSuffix (Sockets + Colors + U32 Option)
    public static byte[] AvatarBag188(IReadOnlyList<LocalSpecialItemView> items, ushort expansion = 0)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (expansion > 520 || expansion % 8 != 0 || items.Count > 120 + expansion
            || items.Any(r => r is null || r.Slot >= 120 + expansion || r.Avatar is null || r.Pet is not null)
            || items.Select(r => r.Slot).Distinct().Count() != items.Count)
            throw new ProtocolException("110CN 188B avatar bag rows are invalid");

        var writer = new PacketWriter(5 + items.Count * (Client110AssetsPackets.ItemRowBytes + 46))
            .U8(1)
            .U16(expansion)
            .U16(checked((ushort)items.Count));
        foreach (var row in items.OrderBy(r => r.Slot))
        {
            writer.Raw(Client110AssetsPackets.ExpandItemRow(LocalSpecialAssetsPackets.Core(row)));
            LocalSpecialAssetsPackets.AvatarSuffix(writer, row.Avatar!);
        }
        return writer.Bytes();
    }

    // N14 list=3 穿戴时装（12 槽）：有值槽写 188B Core + AvatarSuffix，空槽写 188B EmptyDeleteRow
    public static byte[] AvatarWorn188(IReadOnlyList<LocalSpecialItemView> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Any(r => r is null || r.Slot > 11 || r.Avatar is null || r.Pet is not null)
            || items.Select(r => r.Slot).Distinct().Count() != items.Count)
            throw new ProtocolException("110CN 188B avatar worn details are invalid");

        var writer = new PacketWriter(3 + 12 * (Client110AssetsPackets.ItemRowBytes + 46))
            .U8(3)
            .U16(12);
        for (ushort slot = 0; slot < 12; slot++)
        {
            var row = items.SingleOrDefault(r => r.Slot == slot);
            if (row is null)
            {
                writer.Raw(Client110AssetsPackets.EmptyDeleteRow(slot));
            }
            else
            {
                writer.Raw(Client110AssetsPackets.ExpandItemRow(LocalSpecialAssetsPackets.Core(row)));
                LocalSpecialAssetsPackets.AvatarSuffix(writer, row.Avatar!);
            }
        }
        return writer.Bytes();
    }

    // N13 list=7 宠物栏：188B Core（宠物与宠物装备）+ 188B ItemRow（宠物消耗品）
    public static byte[] PetBag188(IReadOnlyList<LocalSpecialItemView> items, IReadOnlyList<LocalBagItemView>? supplies = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        supplies ??= [];
        if (items.Count > 216
            || items.Any(r => r is null || r.Slot > 215 || r.Avatar is not null || (r.Slot <= 159) != (r.Pet is not null))
            || items.Select(r => r.Slot).Distinct().Count() != items.Count)
            throw new ProtocolException("110CN 188B pet/artifact bag rows are invalid");
        if (supplies.Count > 56
            || supplies.Any(r => r is null || r.Slot is < 216 or > 271 || r.Equipment)
            || supplies.Select(r => r.Slot).Distinct().Count() != supplies.Count)
            throw new ProtocolException("110CN 188B pet supplies rows are invalid");

        var writer = new PacketWriter(3 + (items.Count + supplies.Count) * Client110AssetsPackets.ItemRowBytes)
            .U8(7)
            .U16(checked((ushort)(items.Count + supplies.Count)));
        foreach (var row in items.OrderBy(r => r.Slot))
            writer.Raw(Client110AssetsPackets.ExpandItemRow(LocalSpecialAssetsPackets.Core(row)));
        foreach (var row in supplies.OrderBy(r => r.Slot))
            writer.Raw(Client110AssetsPackets.ItemRow(row));
        return writer.Bytes();
    }

    // N14 list=3 穿戴宠物（slot 26，可选含宠物幻化皮肤 slot 33），全部 188B
    public static byte[] PetWorn188(LocalSpecialItemView? pet, LocalSpecialItemView? skin = null, bool includeSkin = false)
    {
        if (pet is not null && (pet.Slot != 26 || pet.Pet is null || pet.Avatar is not null))
            throw new ProtocolException("110CN 188B worn creature must own slot 26");
        if (skin is not null && (skin.Slot != 33 || skin.Pet is null || skin.Avatar is not null))
            throw new ProtocolException("110CN 188B pet skin must own slot 33");

        includeSkin |= skin is not null;
        var writer = new PacketWriter(3 + (includeSkin ? 2 : 1) * Client110AssetsPackets.ItemRowBytes)
            .U8(3)
            .U16(includeSkin ? (ushort)2 : (ushort)1)
            .Raw(pet is null
                ? Client110AssetsPackets.EmptyDeleteRow(26)
                : Client110AssetsPackets.ExpandItemRow(LocalSpecialAssetsPackets.Core(pet)));
        if (includeSkin)
        {
            writer.Raw(skin is null
                ? Client110AssetsPackets.EmptyDeleteRow(33)
                : Client110AssetsPackets.ExpandItemRow(LocalSpecialAssetsPackets.Core(skin)));
        }
        return writer.Bytes();
    }

    // N13 list=45 账号共用库存（用于节日抽奖券/活动材料）：188B ItemRow
    public static byte[] CommonInventory45_188(IReadOnlyList<LocalBagItemView> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count > 50
            || items.Select(row => row.Slot).Distinct().Count() != items.Count
            || items.Any(row => row is null || row.Slot >= 50 || row.Equipment || row.CountOrQuality is 0 or > int.MaxValue))
            throw new ProtocolException("110CN 188B common inventory list 45 rows are invalid");

        var writer = new PacketWriter(3 + items.Count * Client110AssetsPackets.ItemRowBytes)
            .U8(45)
            .U16(checked((ushort)items.Count));
        foreach (var row in items.OrderBy(row => row.Slot))
            writer.Raw(Client110AssetsPackets.ItemRow(row));
        return writer.Bytes();
    }

    // N13 list=46 护石/符文栏：188B Core
    public static byte[] RuneBag46_188(IReadOnlyList<LocalSpecialItemView> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count > 329
            || items.Any(r => r is null || r.Slot > 328 || r.Avatar is not null || r.Pet is not null)
            || items.Select(r => r.Slot).Distinct().Count() != items.Count)
            throw new ProtocolException("110CN 188B rune bag list 46 rows are invalid");

        var writer = new PacketWriter(3 + items.Count * Client110AssetsPackets.ItemRowBytes)
            .U8(46)
            .U16(checked((ushort)items.Count));
        foreach (var row in items.OrderBy(r => r.Slot))
            writer.Raw(Client110AssetsPackets.ExpandItemRow(LocalSpecialAssetsPackets.Core(row)));
        return writer.Bytes();
    }

    // N14 list=3 穿戴护石（slots 34..36）：188B Core / EmptyDeleteRow
    public static byte[] RuneWorn188(IReadOnlyList<LocalSpecialItemView> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count > 3
            || items.Any(r => r is null || r.Slot is < 34 or > 36 || r.RuneStone || r.Avatar is not null || r.Pet is not null)
            || items.Select(r => r.Slot).Distinct().Count() != items.Count)
            throw new ProtocolException("110CN 188B worn rune slots 34..36 are invalid");

        var writer = new PacketWriter(3 + 3 * Client110AssetsPackets.ItemRowBytes)
            .U8(3)
            .U16(3);
        for (ushort slot = 34; slot <= 36; slot++)
        {
            var row = items.SingleOrDefault(r => r.Slot == slot);
            writer.Raw(row is null
                ? Client110AssetsPackets.EmptyDeleteRow(slot)
                : Client110AssetsPackets.ExpandItemRow(LocalSpecialAssetsPackets.Core(row)));
        }
        return writer.Bytes();
    }

    // 110CN C1722 装备继承 (0x140759623 / 0x141f6ce2c, cipher block=8):
    // U16(srcSlot) + U32(srcTid) + U16(dstSlot) + U32(dstTid) + I32(portableTid) + I32(costOpt) + U8(srcList) + U8(dstList) + U8(flag) = 23B.
    public static Client110InheritanceRequest ReadInheritance110(ReadOnlySpan<byte> body)
    {
        if (body.Length < InheritanceRequestBytes)
            throw new ProtocolException($"110CN C1722 inheritance request requires {InheritanceRequestBytes} bytes");
        var reader = new PacketReader(body);
        ushort srcSlot = reader.U16();
        uint srcTid = reader.U32();
        ushort dstSlot = reader.U16();
        uint dstTid = reader.U32();
        int portableTid = reader.I32();
        int costOption = reader.I32();
        byte srcList = reader.U8();
        byte dstList = reader.U8();
        byte flag = reader.U8();
        ConsumeZeroPadding(ref reader, maxPadding: 7, "110CN C1722 inheritance request");
        if (srcList is not (0 or 3) || dstList is not (0 or 3)
            || (srcList == dstList && srcSlot == dstSlot)
            || srcTid is 0 or > int.MaxValue || dstTid is 0 or > int.MaxValue || portableTid < -1)
            throw new ProtocolException("110CN C1722 inheritance references are invalid");
        return new Client110InheritanceRequest(srcSlot, srcTid, dstSlot, dstTid, portableTid, costOption, srcList, dstList, flag);
    }

    // 110CN ACK 1722 (0x143f7f6f0): U8(1) + U16(srcSlot) + U32(srcTid) + U8(srcList) + U16(dstSlot) + U32(dstTid) + U8(dstList) = 15B.
    public static byte[] InheritanceAccepted15(
        ushort sourceSlot, uint sourceTemplateId, byte sourceList,
        ushort targetSlot, uint targetTemplateId, byte targetList)
        => new PacketWriter(InheritanceAcceptedBytes)
            .U8(1)
            .U16(sourceSlot).U32(sourceTemplateId).U8(sourceList)
            .U16(targetSlot).U32(targetTemplateId).U8(targetList)
            .Bytes();

    // 110CN C1538 装备材质转换 (0x1423c55c0, cipher block=16):
    // U16(slot) + U8(list) + U8(texture) + I32(portableTid) + U32(alt0) + U32(alt1) + U32(alt2) = 20B.
    public static Client110TextureRequest ReadTexture110(ReadOnlySpan<byte> body)
    {
        if (body.Length < TextureRequestBytes)
            throw new ProtocolException($"110CN C1538 texture request requires {TextureRequestBytes} bytes");
        var reader = new PacketReader(body);
        ushort slot = reader.U16();
        byte list = reader.U8();
        byte texture = reader.U8();
        int portableTid = reader.I32();
        uint alt0 = reader.U32();
        uint alt1 = reader.U32();
        uint alt2 = reader.U32();
        ConsumeZeroPadding(ref reader, maxPadding: 15, "110CN C1538 texture request");
        if (list is not (0 or 3) || texture > 4 || portableTid < -1)
            throw new ProtocolException("110CN C1538 texture request parameters are invalid");
        return new Client110TextureRequest(slot, list, texture, portableTid, alt0, alt1, alt2);
    }

    // 110CN ACK 595 新版卡片升级 UI (0x1422d9140): U8(1) + U8(upgraded) + U32(templateId) + U8(level) + U8(extra) = 8B.
    public static byte[] CardUpgradeAccepted8(bool upgraded, uint templateId, byte level, byte extra = 0)
        => new PacketWriter(CardUpgradeAcceptedBytes)
            .U8(1)
            .U8(upgraded ? (byte)1 : (byte)0)
            .U32(templateId)
            .U8(level)
            .U8(extra)
            .Bytes();

    // N14 list=46 单槽护石/符文 188B 更新（用于 C1818 护石重调）
    public static byte[] RuneBagUpdate46_188(LocalSpecialItemView item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Slot > 328 || item.Avatar is not null || item.Pet is not null)
            throw new ProtocolException("110CN 188B rune bag list 46 update row is invalid");
        return new PacketWriter(3 + Client110AssetsPackets.ItemRowBytes)
            .U8(46)
            .U16(1)
            .Raw(Client110AssetsPackets.ExpandItemRow(LocalSpecialAssetsPackets.Core(item)))
            .Bytes();
    }

    // 110CN C680 (ENUM_CMDPACKET_EVENT_REWARD, slot=8 LittleEndianXtea, bs=8B):
    // 同步发 8B = I32(eventId) + I32(param0)；领奖（如 HoneyTime 313）发 12B = I32(eventId) + I32(subType) + I32(tierIndex)（16B块对齐）。
    public static Client110EventRewardRequest ReadEventReward110(ReadOnlySpan<byte> body)
    {
        if (body.Length < 4 || body.Length > 256)
            throw new ProtocolException("110CN C680 event reward request length is invalid");
        int eventId = BinaryPrimitives.ReadInt32LittleEndian(body);
        int param0 = body.Length >= 8 ? BinaryPrimitives.ReadInt32LittleEndian(body.Slice(4, 4)) : 0;
        int param1 = body.Length >= 12 ? BinaryPrimitives.ReadInt32LittleEndian(body.Slice(8, 4)) : 0;
        return new Client110EventRewardRequest(eventId, param0, param1);
    }

    // 110CN ACK680 (0x14432fc20):
    // 在判 result(bl) 之前先读 I32(eventId)！
    // - 成功: U8(1) + I32(eventId) + 10 * I32(values) = 45B
    // - 失败: U8(0) + U16(errorCode) + I32(eventId) = 7B (非对称失败包红线)
    public static byte[] EventRewardAccepted45(int eventId, ReadOnlySpan<int> values = default)
    {
        var writer = new PacketWriter(45).U8(1).I32(eventId);
        for (int i = 0; i < 10; i++)
            writer.I32(i < values.Length ? values[i] : 0);
        return writer.Bytes();
    }

    public static byte[] EventRewardRejected7(int eventId, ushort errorCode = 0)
        => new PacketWriter(7).U8(0).U16(errorCode).I32(eventId).Bytes();

    // 110CN C1873 (ENUM_CMDPACKET_EVENT_EPIC_THEORY_INTRODUCTION, slot=11 Khazad, bs=8B):
    // 原生发送器 (0x15b0490 / 0x15b0b60 / 0x15b0bd0) 固定发 25B（加密块填充至 32B）：
    // +0..12 为 13B 未初始化栈头，+13 I32(action), +17 I32(param1), +21 I32(param2)。
    public const int EpicTheoryRequestLogicalBytes = 25;
    public const int EpicTheoryInfoNoticeEmptyBytes = 361;

    public static Client110EpicTheoryRequest ReadEpicTheory110(ReadOnlySpan<byte> body)
    {
        if (body.Length < EpicTheoryRequestLogicalBytes || body.Length > 32)
            throw new ProtocolException("110CN C1873 epic theory request length is invalid");
        int action = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(13, 4));
        int param1 = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(17, 4));
        int param2 = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(21, 4));
        return new Client110EpicTheoryRequest(action, param1, param2);
    }

    // 110CN ACK1873 (0x1415af920): 成功 U8(1)+I32(result)=5B；失败 U8(0)+U16(err)=3B。
    public static byte[] EpicTheoryAccepted5(int result = 0)
        => new PacketWriter(5).U8(1).I32(result).Bytes();

    public static byte[] EpicTheoryRejected3(ushort errorCode = 0)
        => Rejected3B(errorCode);

    // 110CN N2035 (0x1415af950 -> 0x1415b0650, slot=5 Skipjack, bs=8B):
    // [0] U8(stageCount) + [1..4] I32(score) + [5..104] byte[100](stageFlags)
    // + [105..108] I32(serverNowSec) + [109..112] I32(misc) + [113..352] byte[240](30*8B entries)
    // + [353..356] I32(mapCount=0) + [357..360] I32(tailFlags) = 361B。
    public static byte[] EpicTheoryInfoNotice361(uint serverNowSec = 0, byte stageCount = 0, int score = 0)
    {
        byte[] body = new byte[EpicTheoryInfoNoticeEmptyBytes];
        body[0] = Math.Min(stageCount, (byte)100);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1, 4), score);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(105, 4), serverNowSec);
        return body;
    }

    // 110CN C2144 (ENUM_CMDPACKET_EVENT_CARD_LOTTERY, slot=2 CustomByteKeyRc6, bs=16B):
    // 原生发送器 (0x6ffc80 / 0x701fd0) 固定发 21B（密文块对齐最多填充至 32B）：
    // +0..12 为 13B 未初始化栈头，+13 I32(action: 0..4)，+17 I32(param)。
    public const int CardLotteryRequestLogicalBytes = 21;
    public const int CardLotteryAcceptedBytes = 13;
    public const int CardLotteryNoticeBytes = 79;

    public static Client110CardLotteryRequest ReadCardLottery110(ReadOnlySpan<byte> body)
    {
        if (body.Length < CardLotteryRequestLogicalBytes || body.Length > 32)
            throw new ProtocolException("110CN C2144 card lottery request length is invalid");
        if (body.Length > CardLotteryRequestLogicalBytes
            && body.Slice(CardLotteryRequestLogicalBytes).IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException("110CN C2144 card lottery request has non-zero trailing padding");
        int action = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(13, 4));
        int param = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(17, 4));
        if (action is < 0 or > 4)
            throw new ProtocolException($"110CN C2144 card lottery action '{action}' is unsupported");
        return new Client110CardLotteryRequest(action, param);
    }

    // 110CN ACK2144 (0x1406ff400):
    // 成功(dl!=0): 必读 12B -> U8(1) + I32(action) + I32(resultCode: 0=正常, 5/6=客户端提示) + I32(param) = 13B；
    // 失败(dl==0): 直接 ret -> U8(0) + U16(errorCode) = 3B。
    public static byte[] CardLotteryAccepted13(int action, int resultCode = 0, int param = 0)
        => new PacketWriter(CardLotteryAcceptedBytes)
            .U8(1)
            .I32(action)
            .I32(resultCode)
            .I32(param)
            .Bytes();

    public static byte[] CardLotteryRejected3(ushort errorCode = 4)
        => Rejected3B(errorCode);

    // 110CN N2447 (ENUM_NOTIPACKET_EVENT_CARD_LOTTERY_INFO, 0x1406ff5b0 -> 0x1407032d0, slot=11 Khazad, bs=8B):
    // 固定 79B 拷入 Event(2699) +0x18..+0x66：
    // [0..3] I32(gameType: 0=普通6卡, 1=黄金4卡) + [4..7] I32(gameState: 0=待开始, 1=翻牌中, 2=结算态)
    // + [8..55] 6 * [I32(cardType: 0..8), I32(isOpened: 0/1)]
    // + [56..69] byte[14](cardSetUsedCounts[0..13])
    // + [70] U8(mission0Points) + [71] U8(mission0Claimed)
    // + [72] U8(mission1Points) + [73] U8(mission1Claimed)
    // + [74..77] I32(currentCardSetIndex: 0..13 或 99) + [78] U8(hiddenRewardTriggered: 0/1)。
    public static byte[] CardLotteryNotice79(Client110CardLotteryProjection view)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (view.GameType is not (0 or 1)
            || view.GameState is < 0 or > 2
            || view.Slots.IsDefault || view.Slots.Length != 6
            || view.CardSetUsedCounts.IsDefault || view.CardSetUsedCounts.Length != 14)
        {
            throw new ProtocolException("Invalid 110CN N2447 card lottery projection");
        }

        var writer = new PacketWriter(CardLotteryNoticeBytes)
            .I32(view.GameType)
            .I32(view.GameState);
        for (int i = 0; i < 6; i++)
        {
            var slot = view.Slots[i];
            writer.I32(slot.CardType).I32(slot.IsOpened);
        }
        for (int i = 0; i < 14; i++)
            writer.U8(view.CardSetUsedCounts[i]);
        writer.U8(view.Mission0Points)
            .U8(view.Mission0Claimed ? (byte)1 : (byte)0)
            .U8(view.Mission1Points)
            .U8(view.Mission1Claimed ? (byte)1 : (byte)0)
            .I32(view.CurrentCardSetIndex)
            .U8(view.HiddenRewardTriggered ? (byte)1 : (byte)0);
        return writer.Bytes();
    }

    // 110CN C2100 (ENUM_CMDPACKET_EVENT_EXCHANGE_PAYMENT_ITEM, slot=0 BigEndianXtea, bs=16B):
    // 原生发送器 (0x21ced0) 固定发 53B (0x35B，密文块对齐最多填充至 64B)：
    // [0..12] 13B 未初始化栈头，[13..52] 5 组 (I32 slot, I32 count)，空槽为 (-1, 0)。
    public static Client110ExchangePaymentItemRequest ReadExchangePaymentItem110(ReadOnlySpan<byte> body)
    {
        if (body.Length < ExchangePaymentItemRequestBytes || body.Length > 68)
            throw new ProtocolException("110CN C2100 exchange payment item request length is invalid");
        if (body.Length > ExchangePaymentItemRequestBytes
            && body.Slice(ExchangePaymentItemRequestBytes).IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException("110CN C2100 exchange payment item request has non-zero trailing padding");

        var entries = ImmutableArray.CreateBuilder<Client110ExchangePaymentItemEntry>(5);
        var seenSlots = new HashSet<ushort>();
        for (int i = 0; i < 5; i++)
        {
            int offset = 13 + i * 8;
            int slot = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(offset, 4));
            int count = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(offset + 4, 4));
            if (slot == -1 && count == 0)
                continue;
            if (slot is < 0 or > ushort.MaxValue || count <= 0)
                throw new ProtocolException($"110CN C2100 slot entry {i} has invalid slot/count ({slot}, {count})");
            ushort slotU16 = (ushort)slot;
            if (!seenSlots.Add(slotU16))
                throw new ProtocolException($"110CN C2100 contains duplicate slot {slotU16}");
            entries.Add(new Client110ExchangePaymentItemEntry(slotU16, (uint)count));
        }

        if (entries.Count == 0)
            throw new ProtocolException("110CN C2100 exchange payment item requires at least one valid slot");
        return new Client110ExchangePaymentItemRequest(entries.ToImmutable());
    }

    // 110CN ACK2100 (0x21a6a0 -> 0x21d370):
    // 成功(dl!=0): U8(1) + U32(totalRewardCount) = 5B（写入 [rbx+0x780] 用于成功结果弹窗显示获得数量）；
    // 失败(dl==0): U8(0) + U16(errorCode) = 3B（0x69=背包满, 1=通用失败）。
    public static byte[] ExchangePaymentItemAccepted5(uint totalRewardCount)
        => new PacketWriter(ExchangePaymentItemAcceptedBytes)
            .U8(1)
            .U32(totalRewardCount)
            .Bytes();

    public static byte[] ExchangePaymentItemRejected3(ushort errorCode = 1)
        => Rejected3B(errorCode);

    private static ImmutableArray<LocalEmblemRowView> ReadEmblemRows(ref PacketReader reader, int count)
    {
        var rows = ImmutableArray.CreateBuilder<LocalEmblemRowView>(count);
        for (int i = 0; i < count; i++)
            rows.Add(new LocalEmblemRowView(reader.U16(), reader.U32(), reader.U8()));
        return rows.MoveToImmutable();
    }

    private static string ReadGbkBlock(ref PacketReader reader, int maxBytes)
    {
        var bytes = reader.Block(maxBytes);
        if (bytes.IndexOf((byte)0) >= 0)
            throw new ProtocolException("110CN equipment display name contains NUL");
        try
        {
            return GbkEncoding.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new ProtocolException("110CN equipment display name is not valid GBK");
        }
    }

    private static void ConsumeZeroPadding(ref PacketReader reader, int maxPadding, string context)
    {
        int remaining = reader.Remaining;
        if (remaining == 0)
            return;
        if (remaining > maxPadding)
            throw new ProtocolException($"{context} has excess trailing bytes ({remaining})");
        if (reader.Raw(remaining).IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException($"{context} has non-zero trailing padding");
    }
}
