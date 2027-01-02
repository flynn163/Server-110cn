using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Serve100.Protocol;

/// <summary>
/// Native 110CN room transition request (C2S 1/45, fixed 118 bytes).
/// </summary>
public sealed record Client110MoveRoomRequest(
    byte X,
    byte Y,
    bool Layer,
    uint Field2,
    uint Field6,
    ImmutableArray<byte> RoomExtension,
    ImmutableArray<byte> CompleteBody);

/// <summary>
/// Native 110CN solo dungeon entry, room transition, combat, ground drop, revival and settlement packet layouts
/// verified against unpacked 110CN DNF.exe (ImageBase=0x140000000).
/// Only packets whose wire format differs from the 100-cap protocol (plus C2S padding-trim length helpers) live here.
/// </summary>
public static class Client110DungeonPackets
{
    public const int MoveRoomRequestBytes = 118;            // Native C45 (0x39f1935..0x39f1dda): 100B + 18B RoomExtension
    public const int MonsterKillBaseBytes = 70;             // Native C39 (0x4740bac/0x47fa10c/0x4935976): 70 + 14*count (no 4B trailer)
    public const int MonsterKillEntryBytes = 14;            // U16 + U16 + U64 + U16 per damage attribution entry
    public const int DropItemEntryBytes = 200;              // Native N38 (0x3fc3690): U32(objKey) + 188B ItemCore + U32(0) + U16(0xFFFF) + U16(owner)
    public const int EmptyDropBytes = 9;                    // Native N38 empty: U16(actor) + U16(0) + [0,0,255,0,0]
    public const int EmptyPartyMonstersBytes = 44;          // Native N27 (0x4002cf0): 20 fixed reads, 44 zero bytes
    public const int EmptyDungeonStateBytes = 41;           // Native N28 (0x3fb5650): 41B with 0xFFFFFFFF at +19..+22 and 3xU16 at +31..+36

    public const int ItemCoreBytes = 188;                   // Native 0xBC item core shared by N38 / N14 / N13
    public const int RoomExtensionBytes = 18;               // Native 0x12 room extension in N29 (+13..+30) and C45 (+100..+117)
    public const int RoomCachedBytes = 34;                  // Native N29 (0x3fbf740) CreateRoom == 0
    public const int RoomCreateBaseBytes = 41;              // Native N29 (0x3fbf740) CreateRoom == 1 with 0 spawns
    public const int RoomSpawnEntryBytes = 22;              // Native N29 spawn row (+16 special object index, -1 if absent)
    public const ushort VillageElevatorNoticeOpcode = 254;
    public const int RoomPassiveItemBytes = 21;             // Native N29 0x3fc023a..0x3fc0292
    public const int GroundPickupRequestBytes = 20;         // Native C43 (0x4695c57)
    public const int ReviveRequestBytes = 2;                // Native C41 (U16 targetActor)
    public const int BossConfirmationRequestBytes = 39;     // Native C117 (.tvm0 0x0d429a34..0x0d429d02)
    public const int SettlementExitRequestBytes = 3;        // Native C72 (all 43 producers write 3B)
    public const int ReviveCoinUpdateBytes = 191;           // Native N14 list=0: U8(0) + U16(1) + 188B
    public const int SettlementBaseBytes = 277;             // Native N35 (0x3faff90..0x3fb13b8) without cards
    public const int SettlementFreeItemBytes = 29;          // Native N35 Kind 0 item: U32 + U32 + Raw(21)
    public const int SettlementFreeItemTailBytes = 21;      // Native N35 0x3fb0a49 ReadRaw(0x15)
    public const int SettlementKind1ItemBytes = 8;          // Native N35 Kind 1 item: U32 + U32 (no 21B tail)
    public const int SettlementNamedExperienceBytes = 8;    // Native N35 named monster exp row: U32 + U32
    public const int SettlementTrailingEmptyGroupsBytes = 56; // Native N35 trailing 7 groups x 8 members
    public const ushort VariableFameNoticeOpcode = 2407;
    public const ushort StormWrathWeeklyNoticeOpcode = 2267;
    public const ushort AssaultModeDailyInfoNoticeOpcode = 1524; // N1524 (DNF.exe 0x2441ac0, 5B)
    public const ushort AssaultModeSelectOpcode = 1539;          // C1539 / ACK1539 (DNF.exe 0x2443430 / 0x24419a0)
    public const int AssaultModeSelectRequestBytes = 4;          // C1539: U32(baseDungeonId)

    /// <summary>
    /// 110CN 强袭模式每日信息通知 N1524 (DNF.exe 0x2441ac0, 固定 5B)：
    /// U8(normalClears) + U8(hiddenClears) + U8(weekday 0..6) + U8(0) + U8(0)。
    /// 客户端构造时将 weekday 初始化为 0xFF，未下发 N1524 时点击强袭模式会被本地直接拦截。
    /// </summary>
    public static byte[] AssaultModeDailyInfoN1524(byte normalClears, byte hiddenClears, byte weekday)
        => [normalClears, hiddenClears, weekday, 0, 0];

    public static uint ReadAssaultModeSelect(ReadOnlySpan<byte> body)
    {
        if (body.Length != AssaultModeSelectRequestBytes)
            throw new ProtocolException($"Invalid 110CN assault mode select payload length: {body.Length}");
        return BinaryPrimitives.ReadUInt32LittleEndian(body);
    }

    /// <summary>
    /// 110CN 强袭模式选图应答 ACK1539 成功包 (DNF.exe 0x24419a0, 9B)：
    /// U8(1) + U32(actualDungeonId) + U32(0)。
    /// </summary>
    public static byte[] AssaultModeSelectAccepted(uint actualDungeonId)
        => new PacketWriter(9).U8(1).U32(actualDungeonId).U32(0).Bytes();

    /// <summary>
    /// 110CN 强袭模式选图应答 ACK1539 失败包 (DNF.exe 0x24419a0, 3B)：U8(0) + U16(errorCode)。
    /// </summary>
    public static byte[] AssaultModeSelectRejected(ushort errorCode = 4)
        => new PacketWriter(3).U8(0).U16(errorCode).Bytes();

    // N2407 (0x3FF09C0) reads a count, then 28 bytes per row. The client
    // stores the dungeon ID and the following five signed difficulty values.
    public static byte[] StormCastleAdventureFame(uint threshold)
        => new PacketWriter(32)
            .U32(1).U32(400002193u)
            .U32(uint.MaxValue).U32(threshold).U32(uint.MaxValue).U32(uint.MaxValue).U32(uint.MaxValue)
            .U32(uint.MaxValue)
            .Bytes();

    public static byte[] StormWrathWeeklyInfo(IReadOnlyList<(ushort Id, byte[] Name, bool Cleared)> rows)
    {
        var writer = new PacketWriter().U16(checked((ushort)rows.Count));
        foreach (var row in rows)
        {
            // The native string reader accepts fewer than 29 encoded bytes.
            if (row.Name.Length is 0 or >= 29)
                throw new ProtocolException("Invalid Storm's Wrath character name length");
            writer.U8(checked((byte)Client110ChannelDirectoryPackets.DefaultServerGroup))
                .U32(row.Id).Block(row.Name)
                .U8(1).U8(row.Cleared ? (byte)1 : (byte)0);
        }
        return writer.Bytes();
    }

    private static readonly byte[] DefaultRoomExtensionBytes =
    [
        0x00, 0x00, 0x00, 0x00,
        0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
        0x00, 0x00, 0x00, 0x00,
        0x00, 0x00
    ];

    private static readonly Encoding NoticeTextEncoding = CreateNoticeTextEncoding();

    private static Encoding CreateNoticeTextEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    /// <summary>
    /// Default 18-byte room extension block: [00*4, FF*8, 00*4, 00*2].
    /// </summary>
    public static ReadOnlySpan<byte> DefaultRoomExtension => DefaultRoomExtensionBytes;

    /// <summary>
    /// 按 DNF.exe 0x4a016c0 (UnpackN29MoveMapOption18B) 与 0x49f6eb9..0x49f6f44 布局，
    /// 将 C2061 跨图门传入的目标落地像素坐标 (spawnX, spawnY, widthX, widthY) 打包为 18B N29 RoomExtension。
    /// 若坐标全 0、负值或越界则返回空数组（自动回退 DefaultRoomExtension）。
    /// </summary>
    public static byte[] BuildRoomExtensionForSpawn(int spawnX, int spawnY, int widthX, int widthY)
    {
        if (spawnX < 0 || spawnY < 0
            || spawnX > short.MaxValue || spawnY > short.MaxValue
            || (spawnX == 0 && spawnY == 0))
        {
            return [];
        }

        short clampedWidthX = widthX > 0 ? (short)Math.Min(widthX, short.MaxValue) : (short)0;
        short clampedWidthY = widthY > 0 ? (short)Math.Min(widthY, short.MaxValue) : (short)0;

        byte[] ext = new byte[RoomExtensionBytes];
        ext[4] = 0xFF; // dir1 = -1 (default 5)
        ext[5] = 0xFF; // dir2 = -1 (default 5)
        BinaryPrimitives.WriteInt16LittleEndian(ext.AsSpan(6, 2), (short)spawnX);
        BinaryPrimitives.WriteInt16LittleEndian(ext.AsSpan(8, 2), (short)spawnY);
        BinaryPrimitives.WriteInt16LittleEndian(ext.AsSpan(10, 2), -1); // spawnZ = -1 (default)
        BinaryPrimitives.WriteInt16LittleEndian(ext.AsSpan(12, 2), clampedWidthX);
        BinaryPrimitives.WriteInt16LittleEndian(ext.AsSpan(14, 2), clampedWidthY);
        // ext[16..17] = 0 (widthZ = 0)
        return ext;
    }

    // -------------------------------------------------------------------------
    // Selector / Entry ACKs (ACK 15 / ACK 16)
    // -------------------------------------------------------------------------

    // Native ACK15 (0x3f5a490): success returns immediately with 1B [1].
    public static byte[] SelectAccepted() => [1];

    // Native ACK15 (0x3f5a490): dispatcher reads U16(errorCode); only errorCode == 22 reads U8(memberSlot) (4B),
    // all other failure codes (including 4) are 3B [0, errLo, errHi].
    public static byte[] SelectRejected(ushort errorCode, byte slot = 0)
        => errorCode == 22
            ? new PacketWriter(4).U8(0).U16(errorCode).U8(slot).Bytes()
            : new PacketWriter(3).U8(0).U16(errorCode).Bytes();

    // Native ACK16 (0x3f51090): success switches state and returns without reading any trailing bytes (1B [1]).
    public static byte[] EnterAccepted() => [1];

    // Native ACK16 failure (0x3f528f0): dispatcher reads U16(errorCode), handler reads U8(slot) (4B).
    public static LocalDungeonSettlementExit ReadExit110(ReadOnlySpan<byte> body)
    {
        if (body.Length is not (2 or 3) || body[0] is not (1 or 2))
            throw new ProtocolException($"110CN C72 settlement exit requires 2..3B with action 1/2 (got len={body.Length}, hex={Convert.ToHexString(body)})");

        byte action = body[0];
        byte option = body[1];
        // 110CN 结算面板点击“再次挑战”或返回时，option 可能超出 100 级 0..3 或 action==2 时 body[2]==0。
        // 归一化到核心结算状态机支持的原生范围（0..3），确保再次挑战正常进入重开流程而不踢断连接。
        byte normalizedOption = option <= 3 ? option : (byte)0;
        byte[] complete = action == 2
            ? [2, normalizedOption, 1]
            : body.Length == 3 ? [1, normalizedOption, body[2]] : [1, normalizedOption];
        return new(action, normalizedOption, [.. complete]);
    }

    // Native ACK72 failure (DNF.exe 0x143f4ef7b..0x143f4f01b): ResultUI_SendChoice (0x14565c660) locks
    // [ResultUI+0x1488] before sending C72, and only errorCode == 0x85 (133) calls 0x14565fa40(-1),
    // 0x144658630(-1), and 0x140729570(-1) to unlock the result buttons for retry/return.
    public const ushort ExitUnlockErrorCode110 = 0x85;

    public static byte[] ExitRejected110(byte option = 0)
        => new PacketWriter(4).U8(0).U16(ExitUnlockErrorCode110).U8(option).Bytes();
    // Warning: errorCode == 0 jumps to 0x3f550bf and consumes an extra ReadRaw(4) (8B total), so reject errorCode == 0.
    public static byte[] EnterRejected(ushort errorCode, byte slot = 0)
    {
        if (errorCode == 0)
            throw new ProtocolException("110CN ACK16 errorCode 0 reads an extra 4-byte raw tail and is forbidden");
        return new PacketWriter(4).U8(0).U16(errorCode).U8(slot).Bytes();
    }

    public static byte[] EnterFatigueRejected(byte slot = 0) => EnterRejected(22, slot);

    public static byte[] EnterLevelRejected(byte slot = 0) => EnterRejected(14, slot);

    // -------------------------------------------------------------------------
    // Dungeon Scene Preparation, Info and Room State NOTIs (N27 / N28 / N29)
    // -------------------------------------------------------------------------

    // Native N27 (0x4002cf0): 20 fixed reads total 44 bytes.
    // byte0 = isDirectMove (0 -> 0x58eec90 clear keep-state; 1 -> 0x58e9d40 prepare keep-state with byte1 mask).
    // byte1 = [direct move keep state] bitmask (0x01 enable | 0x02 death | 0x04 buff&summons | 0x08 hp/mp | 0x10 skill CD | 0x20 skill use count = 0x3F).
    public const byte DirectMoveEnableMask = 0x01;
    public const byte DirectMoveKeepAllStateMask = 0x3F;

    public static byte[] EmptyN27() => new byte[EmptyPartyMonstersBytes];

    public static byte[] DirectMoveN27(byte keepStateMask = DirectMoveKeepAllStateMask)
    {
        var body = new byte[EmptyPartyMonstersBytes];
        if (keepStateMask != 0)
        {
            body[0] = 1;
            body[1] = keepStateMask;
        }
        return body;
    }

    public const ushort DefaultConsumableUseLimit = 12;     // Native N28 +14(+0x7f8) / +16(+0x800) / +31(+0x808) 药品可用次数上限
    public const ushort ConsumableUseLimitNoticeOpcode = 1584; // Native N1584 (0x630 -> 0x143fbde30 -> 0x144a4dc90): 4B U32(maxUseCount)
    public const ushort SuddenDungeonMissionAppearOpcode = 2174; // Native N2174 (0x87e -> 0x14149c950): 16B = 4xI32(missionIndex, 0, portalX, portalY)
    public const ushort SuddenDungeonMissionResultOpcode = 2175; // Native N2175 (0x87f -> 0x14149c9c0): 6B header + [if success: I32(count) + count*188B ItemCore]

    // Native N2174 (0x14149c950 -> 0x14149db20): 16 bytes -> triggers SuddenDungeonMissionManager (id 0xa12)
    // to display minimap icon at (portalX, portalY) and spawn crackgate portal (490019075) once that room clears.
    public static byte[] SuddenDungeonMissionAppearN2174(int missionIndex, byte portalX, byte portalY)
        => new PacketWriter(16)
            .I32(missionIndex)  // +0..+3: 0..5 index into suddendungeonmissionsystem.etc [dungeon mission]
            .I32(0)             // +4..+7: reserved
            .I32(portalX)       // +8..+11: portal room X
            .I32(portalY)       // +12..+15: portal room Y
            .Bytes();

    // Native N2175 (0x14149c9c0 -> UI_OnN2175 0x141955030):
    // +0 u8 isSuccess (1=success, 0=fail)
    // +1..+4 i32 reserved (-1)
    // +5 u8 deliveredToInventory (1="任务奖励已发放至背包。", 0="任务奖励已发放至邮箱。")
    // if isSuccess == 1: +6..+9 i32 count (1..3) + count * 188B (0xBC) ItemCore
    public static byte[] SuddenDungeonMissionResultN2175(
        bool isSuccess,
        bool deliveredToInventory,
        IReadOnlyList<(uint ItemId, uint Count)>? items = null)
    {
        if (!isSuccess)
        {
            return new PacketWriter(6)
                .U8(0)
                .I32(-1)
                .U8(0)
                .Bytes();
        }

        int count = items is null ? 0 : Math.Min(items.Count, 3);
        var writer = new PacketWriter(10 + count * ItemCoreBytes)
            .U8(1)
            .I32(-1)
            .U8(deliveredToInventory ? (byte)1 : (byte)0)
            .I32(count);

        for (int i = 0; i < count; i++)
        {
            var item = items![i];
            var row = new byte[ItemCoreBytes];
            BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(2, 4), item.ItemId);
            BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(6, 4), item.Count);
            writer.Raw(row);
        }

        return writer.Bytes();
    }

    // Native N1584 (0x143fbde30): 4B U32(maxUseCount) -> resets [user+0xce4]=0 (usedCount) and sets [user+0xce8]=maxUseCount.
    // Consumed by 110CN legion/raid recovery potion quickslot display (0x143cff5ce) and gate (0x1447d4087..0x1447d41c7).
    public static byte[] ConsumableUseLimitN1584(uint maxUseCount = DefaultConsumableUseLimit)
        => new PacketWriter(4).U32(maxUseCount).Bytes();

    // Native N28 (0x3fb5650): 41B with 1B flag at +18, sentinel 0xFFFFFFFF at +19..+22,
    // 3xU16 at +31..+36 and trailing U32 at +37..+40.
    public static byte[] EmptyN28() => DungeonStateN28(0);

    public static byte[] DungeonStateN28(LocalDungeonWireRun run, ushort consumableLimit = DefaultConsumableUseLimit)
    {
        ArgumentNullException.ThrowIfNull(run);
        bool classicHell=run.ClassicHellX.HasValue||run.ClassicHellY.HasValue;
        if(classicHell&&(run.ClassicHellX is null or 255||run.ClassicHellY is null or 255||run.HellType==0))
            throw new ProtocolException("Classic hell N28 requires verified nonzero type and both room coordinates");
        bool legacyHellDungeon = run.Wisdom || run.Dungeon == 100003305u;
        bool explicitHell = run.HellX != 0xFF && run.HellY != 0xFF;
        byte hellX = classicHell ? run.ClassicHellX!.Value : explicitHell ? run.HellX : (legacyHellDungeon ? run.BossX : (byte)0xFF);
        byte hellY = classicHell ? run.ClassicHellY!.Value : explicitHell ? run.HellY : (legacyHellDungeon ? run.BossY : (byte)0xFF);
        // 110CN DNF.exe N28 +12 写入 [Stage+0x690]：1 表示练习模式 (<练习>)，会导致客户端跳过通关结算(ResultUI)与 C69 翻牌。
        byte rawHellType = classicHell || explicitHell || legacyHellDungeon ? run.HellType : (byte)0;
        byte hellType = rawHellType == 1 ? (byte)0 : rawHellType;
        byte mode = run.Difficulty < 5 ? run.Difficulty : (byte)0;
        return DungeonStateN28(
            run.Dungeon,
            run.Difficulty,
            run.ChallengeStage,
            run.Maze,
            run.BossX,
            run.BossY,
            hellX,
            hellY,
            hellType,
            mode: mode,
            consumableLimit: consumableLimit, rule12Limit: consumableLimit);
    }

    public static byte[] DungeonStateN28(
        uint dungeonId,
        byte difficulty = 0,
        ushort challengeStage = 0,
        byte mazeIndex = 0,
        byte bossX = 0,
        byte bossY = 0,
        byte hellX = 0xFF,
        byte hellY = 0xFF,
        byte hellType = 0,
        byte mode = 0,
        ushort consumableLimit = 0,
        ushort rule12Limit = DefaultConsumableUseLimit)
    {
        if (mode >= 5)
            throw new ProtocolException("110CN N28 mode must be less than 5");

        return new PacketWriter(EmptyDungeonStateBytes)
            .U32(dungeonId)         // +0..+3
            .U8(difficulty)         // +4
            .U16(challengeStage)    // +5..+6
            .U8(mazeIndex)          // +7
            .U8(bossX)              // +8
            .U8(bossY)              // +9
            .U8(hellX)              // +10
            .U8(hellY)              // +11
            .U8(hellType)           // +12
            .U8(0)                  // +13 outerCount
            .U16(consumableLimit)   // +14..+15 DungeonManager+0x7f8 (rule type 0x0B consumable limit)
            .U16(rule12Limit)       // +16..+17 DungeonManager+0x800 (rule type 0x0C consumable limit)
            .U8(0)                  // +18 1-byte flag (100-cap was 2 bytes)
            .U32(uint.MaxValue)     // +19..+22 sentinel 0xFFFFFFFF
            .Raw(new byte[6])       // +23..+28 6 state bytes
            .U8(0)                  // +29 extraCount
            .U8(mode)               // +30 mode (< 5)
            .U16(consumableLimit)   // +31..+32 DungeonManager+0x808 (110CN rule type 0x0D consumable limit)
            .U16(0).U16(0)          // +33..+36 110CN added remaining 2xU16
            .U32(0)                 // +37..+40 trailing U32
            .Bytes();
    }

    // Native N29 (0x3fbf740): 32B fixed header (includes 18B RoomExtension at +13..+30);
    // CreateRoom == false -> 34B; CreateRoom == true -> 41 + 22*n bytes (explicit U8(0xFF) at row +16).
    public static byte[] RoomStateN29(LocalDungeonWireRun run, ReadOnlySpan<byte> roomExtension = default)
        => BuildRoomStateN29(run, recipientSlot: 0xFF, roomExtension);

    public static byte[] RoomStateSharedN29(LocalDungeonWireRun run, byte recipientSlot, ReadOnlySpan<byte> roomExtension = default,bool client110UnknownForest=false)
    {
        if (recipientSlot > (client110UnknownForest?5:3))
            throw new ProtocolException("110CN shared N29 requires recipient slot 0..3");
        return BuildRoomStateN29(run, recipientSlot, roomExtension);
    }

    private static byte[] BuildRoomStateN29(LocalDungeonWireRun run, byte recipientSlot, ReadOnlySpan<byte> roomExtension)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (run.TransitionMode > 2)
            throw new ProtocolException("Unsupported native scene transition");

        ReadOnlySpan<byte> ext = roomExtension.IsEmpty ? DefaultRoomExtension : roomExtension;
        if (ext.Length != RoomExtensionBytes)
            throw new ProtocolException("110CN N29 room extension must be 18 bytes");

        if (!run.CreateRoom)
        {
            return new PacketWriter(RoomCachedBytes)
                .U8(run.X).U8(run.Y).U8(run.TransitionMode).U32(run.Seed)
                .U8(2).U8(0).U32(1)
                .Raw(ext)
                .U8(0)              // +31 CreateRoom = 0
                .U8(0)              // +32 groupCount = 0
                .U8(recipientSlot)  // +33 recipientSlot
                .Bytes();
        }

        ArgumentNullException.ThrowIfNull(run.Monsters);
        ArgumentNullException.ThrowIfNull(run.Companions);

        foreach (var monster in run.Monsters)
        {
            if (monster is null
                || monster.HellPhase != 0 && (!(run.Dungeon == 100000151 && monster.HellPhase is 1 or 2 or 3 or 8
                    || run.Dungeon == 100003305u && monster.HellPhase is 1 or 2
                    || run.Dungeon is 7191u or 291100268u or 291100293u or 291100308u or 291100309u or 291100317u or 291100319u && monster.HellPhase is 1 or 2
                    || run.ClassicHellX == run.X && run.ClassicHellY == run.Y)
                    || monster.AiScriptIndex is not null || monster.NativeSpawnIndex is not null)
                || (monster.AiScriptIndex is { } index
                    ? index >= 64 || monster.Code == 0 || monster.Level == 0 || monster.Type is not (0 or 3)
                    : monster.Type > 3)
                || monster.NativeSpawnIndex is { } source && (source < 10000 || source >= 20000 || monster.Code == 0 || monster.Level == 0)
                || monster.SpecialPassiveObjectIndex is { } slot && (slot > 127 || monster.HellPhase != 0
                    || monster.NativeSpawnIndex is not null || monster.AiScriptIndex is not null || monster.Code == 0 || monster.Level == 0)
                || monster.AiScriptIndex is not null && monster.NativeSpawnIndex is not null)
            {
                throw new ProtocolException("Dungeon actor lacks a supported native category or AIC script index");
            }
        }

        foreach (var companion in run.Companions)
        {
            if (companion is null || companion.Code == 0 || companion.Level == 0 || companion.Type != 5 || companion.ScriptIndex >= 64)
                throw new ProtocolException("Dungeon companion lacks a supported native template, level, category or script index");
        }

        long total = (long)run.Monsters.Count + run.Companions.Count;
        if (total > byte.MaxValue)
            throw new ProtocolException("Dungeon spawn count exceeds the native byte width");

        int count = (int)total;
        if (count > 0 && (run.ActorBase < 402 || (uint)run.ActorBase + (uint)count > ushort.MaxValue))
            throw new ProtocolException("Dungeon actors exceed their reserved native identity range");
        var extras = run.ExtraItems ?? [];
        if (extras.Count > byte.MaxValue)
            throw new ProtocolException("Dungeon extra object count exceeds the native byte width");

        var passiveItems = run.PassiveItems;
        if (passiveItems.Count > byte.MaxValue - extras.Count)
            throw new ProtocolException("Too many room passive items");
        var writer = new PacketWriter(RoomCreateBaseBytes + count * RoomSpawnEntryBytes + (extras.Count + passiveItems.Count) * RoomPassiveItemBytes)
            .U8(run.X).U8(run.Y).U8(run.TransitionMode).U32(run.Seed)
            .U8(2).U8(0).U32(1)
            .Raw(ext)
            .U8(1)                  // +31 CreateRoom = 1
            .U32(run.Map)           // +32..+35
            .U8((byte)count);       // +36

        // The catalog splits the map's ordered AIC block into hostile and friendly
        // rows. Merge them for scene creation, keeping the original combat keys.
        // In quest 3551, cinematic 2234 parks APC 0 offscreen. The boss is APC 1.
        int nextCompanion = 0;
        for (int i = 0; i < run.Monsters.Count; i++)
        {
            var m = run.Monsters[i];
            if (m.AiScriptIndex is { } aic)
            {
                while (nextCompanion < run.Companions.Count && run.Companions[nextCompanion].ScriptIndex < aic)
                    WriteCompanion(nextCompanion++);
            }
            uint spawnIndex = m.AiScriptIndex is { } script ? script : m.NativeSpawnIndex ?? (uint)i;
            byte category = m.HellPhase != 0
                ? m.ClassicHellApc ? (byte)5 : (byte)0
                : m.AiScriptIndex is null ? m.Type : m.Type == 3 ? (byte)8 : (byte)5;
            // 0x46c2ac7..0x46c2b4f binds a deferred monster to its map object by signed index.
            bool deferred = m.HellPhase != 0 || m.SpecialPassiveObjectIndex is not null;
            uint team = deferred || m.NativeSpawnIndex is not null ? 100U : 0U;

            writer
                .U16(m.HellPhase)                              // +0..+1
                .U32(spawnIndex)                               // +2..+5
                .U16(checked((ushort)(run.ActorBase + i)))     // +6..+7
                .U32(m.Code)                                   // +8..+11
                .U8(m.Level)                                   // +12
                .U8(category)                                  // +13
                .U8(0)                                         // +14 reserved
                .U8(deferred ? (byte)1 : (byte)0)              // +15
                .U8(m.SpecialPassiveObjectIndex ?? 0xFF)       // +16
                .U32(team)                                     // +17..+20
                .U8(0);                                        // +21 tail
        }

        while (nextCompanion < run.Companions.Count)
            WriteCompanion(nextCompanion++);

        void WriteCompanion(int i)
        {
            var c = run.Companions[i];
            writer
                .U16(0)                                                       // +0..+1
                .U32(c.ScriptIndex)                                           // +2..+5
                .U16(checked((ushort)(run.ActorBase + run.Monsters.Count + i))) // +6..+7
                .U32(c.Code)                                                  // +8..+11
                .U8(c.Level)                                                  // +12
                .U8(c.Type)                                                   // +13 (5)
                .U8(0)                                                        // +14
                .U8(0)                                                        // +15
                .U8(0xFF)                                                     // +16 explicit absent sentinel
                .U32(0)                                                       // +17..+20
                .U8(0);                                                       // +21
        }

        writer.U8((byte)(passiveItems.Count + extras.Count));
        if (passiveItems.Count > 0)
        {
            var slots = new HashSet<ushort>();
            var parents = new HashSet<byte>();
            foreach (var item in passiveItems)
            {
                if (item.SceneSlot is 0 or ushort.MaxValue || item.Item == 0 ||
                    !slots.Add(item.SceneSlot) || !parents.Add(item.Association))
                    throw new ProtocolException("Invalid or duplicate room passive item");
                // A single ordinary material per parent. Keep the optional fields zero.
                writer.U8(item.Association).U32(item.SceneSlot).U32(item.Item).U32(1)
                    .U16(0).U8(0).U16(0).U16(0).U8(0);
            }
        }
        foreach (var extra in extras)
            writer.U8(extra.ObjectIndex).U32(extra.ObjectKey).U32(extra.ItemId).U32(extra.StackCount)
                .U16(0).U8(0).U16(0).U16(0).U8(0);
        // N29 reads this byte into the client's dungeon-wide hell-party state
        // (0x3fc0333 -> global 0xb4992e4), not a room-local spawn marker.
        // The minimap checks that state AND the N28 hell-room coordinates
        // (0x5668131..0x5668145); HellPhase rows remain restricted above.
        // Cached N29 does not carry this byte and preserves the last full N29 state.
        bool classicHellActive = run.ClassicHellX is not null and not 255
            && run.ClassicHellY is not null and not 255 && run.HellType == 2;
        return writer
            .U8((run.HellPartyFlag || classicHellActive) ? (byte)1 : (byte)0) // specialFlag (DNF.exe 0x3fc032c -> 0x14b4992e4 isHellParty & 0x14bd79660 HellGate activation)
            .U8(0)                  // groupCount
            .U8(recipientSlot)      // recipientSlot (0xFF solo, 0..3 shared)
            .Bytes();
    }

    // -------------------------------------------------------------------------
    // Room Movement, Combat, Player Death, Revival and Settlement C2S / ACK / NOTI
    // -------------------------------------------------------------------------

    // 0x3fb6f70 reads effect stage, then the landing branch on controller 1113.
    public static byte[] VillageElevatorN254(byte landing) => landing is 1 or 2
        ? [0, landing] : throw new ProtocolException("Invalid village elevator landing");

    // Stage 3 starts the alarm, then the native countdown three seconds later.
    public static byte[] VillageElevatorWarningN254() => [3, 0];

    // Native C45 (0x39f1935..0x39f1dda): fixed 118 bytes (100B stats + 18B RoomExtension at +100..+117).
    public static Client110MoveRoomRequest ReadMoveRoom(ReadOnlySpan<byte> body)
    {
        if (body.Length != MoveRoomRequestBytes)
            throw new ProtocolException("110CN room movement must contain 118 bytes");
        if (body[10] > 1)
            throw new ProtocolException("110CN room movement layer flag is not a native boolean");

        uint field2 = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(2, 4));
        uint field6 = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(6, 4));
        var roomExt = body.Slice(100, RoomExtensionBytes).ToArray().ToImmutableArray();
        return new Client110MoveRoomRequest(body[0], body[1], body[10] == 1, field2, field6, roomExt, body.ToArray().ToImmutableArray());
    }

    public static int? TryMoveRoomLength(ReadOnlySpan<byte> body)
        => body.Length >= MoveRoomRequestBytes ? MoveRoomRequestBytes : null;

    // Native C39 (0x4740bac/0x47fa10c/0x4935976 + pre-send hook 0x4371d50->0x1a9650 tag 0x2b):
    // 70 + 14*count payload + automatic 4B OpaqueTrailer = 74 + 14*count (also accepts 70 + 14*count without trailer).
    public static LocalDungeonDeathReport ReadMonsterDeath(ReadOnlySpan<byte> body)
    {
        if (body.Length < MonsterKillBaseBytes)
            throw new ProtocolException("110CN death report must contain 70 or 74 plus 14 bytes per declared entry");
        int compact = MonsterKillBaseBytes + MonsterKillEntryBytes * body[30];
        bool hasTrailer = body.Length == compact + 4;
        if (body.Length != compact && !hasTrailer)
            throw new ProtocolException("110CN death report must contain 70 or 74 plus 14 bytes per declared entry");

        var r = new PacketReader(body);
        uint actor = r.U32();
        ushort owner = r.U16();
        ulong field6 = r.U64();
        uint field14 = r.U32();
        ulong field18 = r.U64();
        uint field26 = r.U32();
        byte count = r.U8();
        var entries = ImmutableArray.CreateBuilder<LocalDungeonDeathEntry>(count);
        for (int i = 0; i < count; i++)
            entries.Add(new LocalDungeonDeathEntry(r.U16(), r.U16(), r.U64(), r.U16()));
        var tail = r.Raw(39).ToArray().ToImmutableArray();
        var trailer = hasTrailer ? r.Raw(4).ToArray().ToImmutableArray() : ImmutableArray<byte>.Empty;
        r.End();

        return new LocalDungeonDeathReport(
            actor,
            owner,
            field6,
            field14,
            field18,
            field26,
            entries.MoveToImmutable(),
            tail,
            trailer,
            body.ToArray().ToImmutableArray());
    }

    // Length helper for Client110PacketCodec C2S zero-padding trimming on opcode 39 (slot 11, bs=8).
    // Preserves the 4B OpaqueTrailer appended by native pre-send hook 0x4371d50 while trimming block zero padding.
    public static int? TryMonsterDeathLength(ReadOnlySpan<byte> body)
    {
        const int blockSize = 8;
        if (body.Length < MonsterKillBaseBytes) return null;
        int compact = MonsterKillBaseBytes + MonsterKillEntryBytes * body[30];
        int withTrailer = compact + 4;
        if (body.Length == compact) return compact;
        bool canTrimTrailer = withTrailer <= body.Length && body.Length - withTrailer < blockSize;
        bool canTrimCompact = compact <= body.Length && body.Length - compact < blockSize;
        if (canTrimTrailer && (!canTrimCompact || body.Slice(compact, 4).IndexOfAnyExcept((byte)0) >= 0))
            return withTrailer;
        if (canTrimCompact)
            return compact;
        return null;
    }

    // Native ACK39 failure (0x3f4e2a0): dispatcher reads U8(0)+U16(err), handler 0x3f4e2bd reads U16(actorId) -> 5B.
    public static byte[] MonsterDeathRejected(ushort err, ushort actorId)
        => new PacketWriter(5).U8(0).U16(err).U16(actorId).Bytes();

    // Native C40 (0x48971eb..0x48973e8) player death report: standard 6B (U16 X + U16 Y + U16 Related),
    // two rare branches send 4B (U16 X + U16 Y, Related defaults to 0).
    public static (ushort X, ushort Y, ushort Related) ReadPlayerDeath(ReadOnlySpan<byte> body)
    {
        if (body.Length is not (4 or 6))
            throw new ProtocolException("110CN player death report (C40) must contain 4 or 6 bytes");
        var r = new PacketReader(body);
        ushort x = r.U16();
        ushort y = r.U16();
        ushort related = body.Length == 6 ? r.U16() : (ushort)0;
        r.End();
        return (x, y, related);
    }

    // Length helper for C40 (slot 12, bs=16): raw 4B stays 4B; 6B or 16B zero-padded frames trim to 6B
    // so both 6B (related==0 or !=0) and 4B padded with zeros decode identically with Related==0.
    public static int? TryPlayerDeathLength(ReadOnlySpan<byte> body)
        => body.Length switch
        {
            4 => 4,
            >= 6 => 6,
            _ => null
        };

    // Native C43 (0x4695c57) ordinary ground pickup: identical 20B layout to 100-cap.
    public static LocalDungeonPickupRequest ReadGroundPickup(ReadOnlySpan<byte> body)
        => LocalDungeonDropPackets.ReadPickup(body);

    // Length helper for C43 (slot 1, bs=8): 20B padded to 24B trims back to 20B.
    public static int? TryGroundPickupLength(ReadOnlySpan<byte> body)
        => body.Length >= GroundPickupRequestBytes ? GroundPickupRequestBytes : null;

    // Length helper for C46 (0x498b694, slot 4, bs=16): memberCount is at body[3],
    // logical length is 42+7*n (compact) or 46+7*n (optional trailing U32).
    public static int? TryPlayResultLength(ReadOnlySpan<byte> body)
    {
        const int blockSize = 16;
        if (body.Length < 42) return null;
        int count = body[3];
        int compact = 42 + 7 * count;
        int optional = 46 + 7 * count;
        if (body.Length == compact) return compact;
        if (body.Length == optional) return optional;

        bool canTrimOptional = optional <= body.Length && body.Length - optional < blockSize;
        bool canTrimCompact = compact <= body.Length && body.Length - compact < blockSize;
        if (canTrimOptional && (!canTrimCompact || body.Slice(compact, 4).IndexOfAnyExcept((byte)0) >= 0))
            return optional;
        if (canTrimCompact)
            return compact;
        return null;
    }

    // Length helper for C71 (slot 1, bs=8): 1B [member] (auto free) or 2B [paid(0/1), member] (manual free/paid).
    // Note: without session member context, 8B zero-padded [1, 0, 0, 0, 0, 0, 0, 0] is wire-identical between
    // member 0's 2B paid card [1, 0] and member 1's 1B auto card [1]. Default to 2B here for solo member 0 and
    // use TryCardSelectionLength(body, expectedMember) / ReadCardSelection(body, expectedMember) in handlers.
    public static int? TryCardSelectionLength(ReadOnlySpan<byte> body)
    {
        if (body.Length == 0) return null;
        if (body.Length is 1 or 2) return body.Length;
        if (body[0] <= 1 && body[1] < 8) return 2;
        if (body[0] is >= 2 and < 8 && body[1] == 0) return 1;
        return null;
    }

    // Context-aware length helper for C71 (slot 1, bs=8) when the local party member (0..7) is known.
    // Resolves [1, 0, 0, ...] unambiguously: expectedMember==1 returns 1 (1B auto free card [1]) instead of
    // misclassifying it as 2B paid card [paid=1, member=0], while expectedMember==0 returns 2.
    public static int? TryCardSelectionLength(ReadOnlySpan<byte> body, byte expectedMember)
    {
        if (expectedMember >= 8 || body.Length == 0) return null;
        if (body.Length == 1) return body[0] == expectedMember ? 1 : null;
        if (body[0] <= 1 && body[1] == expectedMember) return 2;
        if (body[0] == expectedMember && body[1] == 0) return 1;
        return null;
    }

    // Context-aware C71 reader for 110CN handlers. Accepts raw 1B/2B bodies, 8B zero-padded bodies, and
    // 2B [1, 0] produced when context-free C2S trimming sees member 1's 1B automatic free card.
    public static LocalDungeonCardSelection ReadCardSelection(ReadOnlySpan<byte> body, byte expectedMember)
    {
        const int blockSize = 8;
        if (TryCardSelectionLength(body, expectedMember) is not int len || body.Length > blockSize)
            throw new ProtocolException("110CN card selection requires the local member and native free/paid selector");
        if (body.Length > len && body[len..].IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException("110CN card selection contains non-zero trailing bytes");
        return LocalDungeonSettlementPackets.ReadMemberCard(body[..len], expectedMember);
    }

    // Native ACK41 (0x3f51aa0): success reads U16(actorId) and returns without trailing U8(0) -> 3B.
    public static byte[] ReviveAccepted(ushort actorId)
        => new PacketWriter(3).U8(1).U16(actorId).Bytes();

    public static byte[] ReviveRejected(ushort errorCode = 0)
        => new PacketWriter(3).U8(0).U16(errorCode).Bytes();

    // Native N14 (0x3fed210) ordinary bag incremental update (list=0, 1 row of 188B 0xBC item core = 191B).
    public static byte[] ReviveCoinUpdate(ushort slot, uint templateId, uint remainingCount)
    {
        var row = new byte[ItemCoreBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(row.AsSpan(0, 2), slot);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(2, 4), templateId);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(6, 4), remainingCount);
        return new PacketWriter(ReviveCoinUpdateBytes)
            .U8(0)          // ordinary bag list = 0
            .U16(1)         // 1 row
            .Raw(row)       // 188B item core
            .Bytes();
    }

    public static byte[] ReviveCoinUpdate(uint remainingCount)
        => ReviveCoinUpdate(slot: 1, templateId: 1, remainingCount);

    // Native N31 (0x3fb7080..0x3fb7640): consumes 0 bytes from the wire.
    public static byte[] DungeonClearedNoticeN31() => [];

    // Native N12 (0x4008bb0): U8(0) + U16(0) + U8(0) + DSTR(msg) + DSTR(sender="") + U32(extra=0).
    // Differs from 100-cap by an extra trailing U32(0) (+4B).
    public static byte[] SpecialRemainingMessageN12(uint dungeon, byte remaining)
    {
        string name = dungeon switch
        {
            100000002 => "根特皇宫",
            100000176 => "无底坑道",
            100000177 => "记忆之地",
            100000178 => "痛苦地下室",
            100000179 or 100000180 or 100000181 => "暗黑神殿",
            100000007 => "复活圣殿",
            400000389 => "复活圣殿（引导）",
            100002669 => "复活圣殿（单人）",
            _ => throw new ProtocolException("Special reward message has no supported dungeon")
        };
        if (remaining > 32)
            throw new ProtocolException("Special reward message exceeds its supported count");

        return SystemMessageN12(name + "地下城奖励还剩" + remaining.ToString(CultureInfo.InvariantCulture) + "次。");
    }

    public static byte[] SystemMessageN12(string message)
    {
        byte[] text = NoticeTextEncoding.GetBytes(message);
        return new PacketWriter(4 + 4 + text.Length + 8)
            .U8(0).U16(0).U8(0)
            .Block(text)
            .U32(0)         // empty sender DSTR
            .U32(0)         // 110CN extra trailing U32
            .Bytes();
    }

    // Native 110CN N1734 (0x1b35520): U8(count) + count * (U32 dungeonId, U8 remaining).
    // 与 100 级 LocalDungeonSpecialRewardPackets.Remaining 隔离，支持合并 100 级与 110 级高级地下城/盖波加计数（<= 255 项）。
    public static byte[] SpecialRewardRemainingN1734(IReadOnlyList<(uint Dungeon, byte Remaining)> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count is 0 or > byte.MaxValue)
            throw new ProtocolException("110CN N1734 remaining count must be between 1 and 255");
        var seen = new HashSet<uint>(rows.Count);
        foreach (var row in rows)
        {
            if (row.Dungeon == 0 || row.Remaining > 99 || !seen.Add(row.Dungeon))
                throw new ProtocolException($"110CN N1734 contains invalid or duplicate dungeon row {row.Dungeon}");
        }
        var writer = new PacketWriter(1 + 5 * rows.Count).U8((byte)rows.Count);
        foreach (var row in rows)
            writer.U32(row.Dungeon).U8(row.Remaining);
        return writer.Bytes();
    }

    // -------------------------------------------------------------------------
    // Ground Drops N38 (0x3fc3690) & 188B (0xBC) Item Core
    // -------------------------------------------------------------------------

    public static byte[] DropsN38(ushort actor)
    {
        RequireActor(actor);
        return new PacketWriter(EmptyDropBytes)
            .U16(actor)
            .U16(0)
            .Raw([0, 0, 255, 0, 0])
            .Bytes();
    }

    // Native N38 (0x3fc3690):
    // Header: U16(actor) + U16(dropCount)
    // Per ordinary non-avatar drop (200B): U32(objectKey) + 188B ItemCore + U32(0) + U16(0xFFFF) + U16(ownerActorKey)
    // Tail (5B): [0, 0, 255, 0, 0]
    public static byte[] DropsN38(ushort actor, IReadOnlyList<LocalDungeonWireDrop> drops, ushort ownerActorKey)
    {
        ArgumentNullException.ThrowIfNull(drops);
        RequireActor(actor);
        if (drops.Count == 0)
            return DropsN38(actor);

        if (drops.Count > ushort.MaxValue || drops.Count > (WireRules.MaximumFrameBytes - 16 - EmptyDropBytes) / DropItemEntryBytes)
            throw new ProtocolException("110CN ground drop rows exceed the native packet budget");

        RequireActor(ownerActorKey);
        var objectKeys = new HashSet<uint>(drops.Count);
        var slots = new HashSet<ushort>(drops.Count);
        int budget = checked(EmptyDropBytes + drops.Count * DropItemEntryBytes);

        var writer = new PacketWriter(budget)
            .U16(actor)
            .U16((ushort)drops.Count);

        foreach (var drop in drops)
        {
            byte[] itemCore = ItemCore188(drop);
            if (!objectKeys.Add(drop.ObjectKey) || !slots.Add(drop.SceneSlot))
                throw new ProtocolException("Ground drop rows contain duplicate object keys or slots");

            writer
                .U32(drop.ObjectKey)
                .Raw(itemCore)
                .U32(0)                 // 110CN unconditional U32 added before the two U16s
                .U16(ushort.MaxValue)   // 0xFFFF
                .U16(ownerActorKey);
        }

        return writer.Raw([0, 0, 255, 0, 0]).Bytes();
    }

    // Encodes a single 188-byte (0xBC) 110CN item core for ordinary ground drops.
    public static byte[] ItemCore188(LocalDungeonWireDrop drop)
    {
        ArgumentNullException.ThrowIfNull(drop);
        ValidateDrop(drop);

        var row = new byte[ItemCoreBytes];
        if (!drop.NativeItemRaw.IsDefault)
        {
            drop.NativeItemRaw.AsSpan().CopyTo(row);
            return row;
        }

        BinaryPrimitives.WriteUInt16LittleEndian(row.AsSpan(0, 2), drop.SceneSlot);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(2, 4), drop.ItemId);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(6, 4), drop.IsGold || drop.IsStackable ? drop.Amount : drop.QualitySeed);
        row[10] = drop.Reinforcement;
        BinaryPrimitives.WriteUInt16LittleEndian(row.AsSpan(11, 2), drop.Durability);
        row[13] = drop.Binding;
        row[19] = drop.AmplificationType;
        BinaryPrimitives.WriteUInt16LittleEndian(row.AsSpan(20, 2), drop.AmplificationValue);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(56, 4), checked((uint)(drop.ExpiresAt ?? 0)));
        return row;
    }

    // -------------------------------------------------------------------------
    // Settlement Experience & Reward Cards N35 (0x3faff90..0x3fb13b8)
    // -------------------------------------------------------------------------

    public static byte[] SettlementWithoutCardsN35()
        => BuildSettlementN35(includeFreeCard: false, 0, 0, 0, 0);

    public readonly record struct Client110PartyFreeCardSeat(
        byte Slot,
        uint FreeGold,
        IReadOnlyList<LocalDungeonCardRewardView> FreeItems);

    public readonly record struct Client110PartyCardSnapshotSeat(
        byte Slot,
        bool FreeRevealed,
        bool PaidRevealed,
        IReadOnlyList<LocalDungeonCardRewardView>? PaidRewards = null,
        bool IsSpecial = false);

    public static byte[] SettlementCardsMultiSeatN35(
        uint normal,
        uint champion,
        uint superChampion,
        uint boss,
        IReadOnlyList<Client110PartyFreeCardSeat> partySeats,
        uint paidCost = 0,
        uint clearExperience = 0,
        uint rankExperience = 0,
        IReadOnlyList<LocalDungeonNamedExperienceView>? namedExperience = null,
        byte member = 0,
        IReadOnlyList<LocalDungeonCardRewardView>? kind1Items = null,
        uint blackDiamondExperience = 0,
        bool blackDiamondCard = false)
        => BuildSettlementN35(
            includeFreeCard: true,
            normal,
            champion,
            superChampion,
            boss,
            freeGold: 0,
            paidCost,
            freeItems: null,
            clearExperience,
            rankExperience,
            namedExperience,
            member,
            kind1Items,
            blackDiamondExperience,
            partySeats,
            blackDiamondCard);

    public static byte[] CardLayoutMultiSeat110(ReadOnlySpan<(byte Slot, ushort RemainingFatigue)> seats)
    {
        var w = new PacketWriter(17).U8(1);
        for (int slot = 0; slot < 8; slot++)
        {
            ushort fatigue = ushort.MaxValue;
            for (int i = 0; i < seats.Length; i++)
            {
                if (seats[i].Slot == slot)
                {
                    fatigue = seats[i].RemainingFatigue;
                    break;
                }
            }
            w.U16(fatigue);
        }
        return w.Bytes();
    }

    public static byte[] PartyCardSnapshotAck71(
        bool accepted,
        IReadOnlyList<Client110PartyCardSnapshotSeat> seats,
        ushort errorCode = 0)
    {
        ArgumentNullException.ThrowIfNull(seats);
        int extraPaidRows = 0;
        for (int i = 0; i < seats.Count; i++)
        {
            var s = seats[i];
            if (s.Slot >= 8)
                throw new ProtocolException("110CN party card snapshot slot must be within 0..7");
            if (s.PaidRevealed && s.PaidRewards is { Count: > 0 } r)
            {
                if (r.Count > 127 || r.Any(x => x is null || x.TemplateId == uint.MaxValue || x.Quantity == 0))
                    throw new ProtocolException("Paid card requires at most 127 ordinary rewards with positive amounts");
                bool goldPlaceholder = r[0].TemplateId != 0;
                int count = r.Count + (goldPlaceholder ? 1 : 0);
                if (count > 127)
                    throw new ProtocolException("Paid card items plus the native gold row exceed 127 rows");
                extraPaidRows += count;
            }
        }

        var w = new PacketWriter((accepted ? 33 : 35) + 8 * extraPaidRows);
        if (accepted)
            w.U8(1);
        else
            w.U8(0).U16(errorCode);

        for (int slot = 0; slot < 8; slot++)
        {
            bool found = false;
            Client110PartyCardSnapshotSeat seat = default;
            for (int i = 0; i < seats.Count; i++)
            {
                if (seats[i].Slot == slot)
                {
                    seat = seats[i];
                    found = true;
                    break;
                }
            }
            byte freeOwner = found && seat.FreeRevealed ? (byte)slot : (byte)0xFF;
            byte paidOwner = found && seat.PaidRevealed ? (byte)slot : (byte)0xFF;
            if (found && seat.PaidRevealed && seat.PaidRewards is { Count: > 0 } rewards)
            {
                bool goldPlaceholder = rewards[0].TemplateId != 0;
                int count = rewards.Count + (goldPlaceholder ? 1 : 0);
                w.U8(freeOwner).U8(paidOwner).U8((byte)count);
                if (goldPlaceholder)
                    w.U32(0).U32(0);
                for (int j = 0; j < rewards.Count; j++)
                    w.U32(rewards[j].TemplateId).U32(rewards[j].Quantity);
                w.U8(seat.IsSpecial ? (byte)1 : (byte)0);
            }
            else
            {
                w.U8(freeOwner).U8(paidOwner).U8(0).U8(found && seat.IsSpecial ? (byte)1 : (byte)0);
            }
        }
        return w.Bytes();
    }

    public static byte[] SettlementCardsN35(
        uint normal,
        uint champion,
        uint superChampion,
        uint boss,
        uint freeGold = 0,
        uint paidCost = 0,
        IReadOnlyList<LocalDungeonCardRewardView>? freeItems = null,
        uint clearExperience = 0,
        uint rankExperience = 0,
        IReadOnlyList<LocalDungeonNamedExperienceView>? namedExperience = null,
        byte member = 0,
        IReadOnlyList<LocalDungeonCardRewardView>? kind1Items = null,
        uint blackDiamondExperience = 0,
        bool blackDiamondCard = false)
        => BuildSettlementN35(
            includeFreeCard: true,
            normal,
            champion,
            superChampion,
            boss,
            freeGold,
            paidCost,
            freeItems,
            clearExperience,
            rankExperience,
            namedExperience,
            member,
            kind1Items,
            blackDiamondExperience,
            partySeats: null,
            blackDiamondCard);

    private static byte[] BuildSettlementN35(
        bool includeFreeCard,
        uint normal,
        uint champion,
        uint superChampion,
        uint boss,
        uint freeGold = 0,
        uint paidCost = 0,
        IReadOnlyList<LocalDungeonCardRewardView>? freeItems = null,
        uint clearExperience = 0,
        uint rankExperience = 0,
        IReadOnlyList<LocalDungeonNamedExperienceView>? namedExperience = null,
        byte member = 0,
        IReadOnlyList<LocalDungeonCardRewardView>? kind1Items = null,
        uint blackDiamondExperience = 0,
        IReadOnlyList<Client110PartyFreeCardSeat>? partySeats = null,
        bool blackDiamondCard = false)
    {
        freeItems ??= [];
        namedExperience ??= [];
        kind1Items ??= [];

        if (member >= 8)
            throw new ProtocolException("Result member exceeds the native eight-member groups");
        if (namedExperience.Count > 256
            || namedExperience.Any(r => r is null || r.Code == 0 || r.Experience == 0)
            || namedExperience.Select(r => r.Code).Distinct().Count() != namedExperience.Count)
        {
            throw new ProtocolException("Named experience requires unique bounded monster rows");
        }
        if (freeItems.Count > 126
            || freeItems.Any(row => row is null || row.TemplateId is 0 or uint.MaxValue || row.Quantity == 0))
        {
            throw new ProtocolException("Free special card requires bounded ordinary item quantities");
        }
        if (partySeats is not null)
        {
            foreach (var s in partySeats)
            {
                if (s.Slot >= 8)
                    throw new ProtocolException("Party free-card seat slot exceeds 0..7");
                var items = s.FreeItems ?? [];
                if (items.Count > 126 || items.Any(row => row is null || row.TemplateId is 0 or uint.MaxValue || row.Quantity == 0))
                    throw new ProtocolException("Party free-card seat requires bounded ordinary item quantities");
            }
        }
        if (kind1Items.Count > 127
            || kind1Items.Any(row => row is null || row.TemplateId == uint.MaxValue || row.Quantity == 0))
        {
            throw new ProtocolException("Kind 1 settlement reward requires bounded ordinary item quantities");
        }

        bool goldRow = includeFreeCard && (freeGold != 0 || freeItems.Count == 0);
        int ownCount = includeFreeCard ? (goldRow ? 1 : 0) + freeItems.Count : 0;
        int totalFreeEntries = ownCount;
        if (includeFreeCard && partySeats is { Count: > 0 })
        {
            totalFreeEntries = 0;
            for (int slot = 0; slot < 8; slot++)
            {
                for (int j = 0; j < partySeats.Count; j++)
                {
                    if (partySeats[j].Slot != slot) continue;
                    var sItems = partySeats[j].FreeItems ?? [];
                    bool sGold = partySeats[j].FreeGold != 0 || sItems.Count == 0;
                    totalFreeEntries += (sGold ? 1 : 0) + sItems.Count;
                    break;
                }
            }
        }
        int kind1Count = kind1Items.Count;
        uint monsterTotal = (uint)Math.Min(uint.MaxValue, (ulong)normal + champion + superChampion + boss);

        int totalBytes = SettlementBaseBytes
            + SettlementFreeItemBytes * totalFreeEntries
            + SettlementNamedExperienceBytes * namedExperience.Count
            + SettlementKind1ItemBytes * kind1Count;

        // Section 1 (105B): base experience scalars (+8..+11 = expSlot 2 黑钻通关经验)
        var writer = new PacketWriter(totalBytes)
            .U32(clearExperience)
            .U32(rankExperience)
            .U32(blackDiamondExperience)
            .U32(0)
            .U8(0);
        for (int i = 0; i < 22; i++) writer.U32(0);

        // Section 2 (2B): dynamic bonus lists A & B (both empty)
        writer.U8(0).U8(0);

        // Section 3 (52 + 8*named B): extended exp + monster exp + named monster table
        for (int i = 0; i < 8; i++) writer.U32(0);
        writer
            .U32(1)
            .U32(champion)
            .U32(superChampion)
            .U32(boss)
            .U32((uint)namedExperience.Count);
        foreach (var row in namedExperience)
            writer.U32(row.Code).U32(row.Experience);

        // Section 4 (8 + 29*own B): Kind 0 free reward cards (8 members, 29B per entry = U32 + U32 + Raw(21))
        Span<byte> freeItemTail = stackalloc byte[SettlementFreeItemTailBytes];
        freeItemTail.Clear();
        if (includeFreeCard && partySeats is { Count: > 0 })
        {
            for (int i = 0; i < 8; i++)
            {
                bool hasSeat = false;
                Client110PartyFreeCardSeat seat = default;
                for (int j = 0; j < partySeats.Count; j++)
                {
                    if (partySeats[j].Slot == i)
                    {
                        seat = partySeats[j];
                        hasSeat = true;
                        break;
                    }
                }
                if (!hasSeat)
                {
                    writer.U8(0);
                    continue;
                }
                var sItems = seat.FreeItems ?? [];
                bool sGold = seat.FreeGold != 0 || sItems.Count == 0;
                int sCount = (sGold ? 1 : 0) + sItems.Count;
                writer.U8((byte)sCount);
                if (sGold)
                    writer.U32(0).U32(seat.FreeGold).Raw(freeItemTail);
                foreach (var item in sItems)
                    writer.U32(item.TemplateId).U32(item.Quantity).Raw(freeItemTail);
            }
        }
        else
        {
            for (int i = 0; i < 8; i++)
            {
                writer.U8(i == member && includeFreeCard ? (byte)ownCount : (byte)0);
                if (i == member && includeFreeCard)
                {
                    if (goldRow)
                        writer.U32(0).U32(freeGold).Raw(freeItemTail);
                    foreach (var item in freeItems)
                        writer.U32(item.TemplateId).U32(item.Quantity).Raw(freeItemTail);
                }
            }
        }

        // Section 5 (20 + 8*kind1 B): paidCost (4B) + Kind 1 (8 members, 8B/entry) + Kind 2 (8 empty members)
        writer.U32(paidCost);
        for (int i = 0; i < 8; i++)
        {
            writer.U8(i == member ? (byte)kind1Count : (byte)0);
            if (i == member && kind1Count > 0)
            {
                foreach (var item in kind1Items)
                    writer.U32(item.TemplateId).U32(item.Quantity);
            }
        }
        writer.Raw(new byte[8]); // Kind 2 (8 empty members)

        // Section 6 (34B): trailing scalars (26B) + 8 member flags (8B)
        // Native 0x3fb0e2f -> 0x3fb0f30 sets ResultUI+0x153c (0x5661a70) from the first U8 when the
        // dungeon does not declare [disable black diamond card reward] (CDungeon+0x6e0).
        writer
            .U32(0).U32(0)
            // +0x153c=黑钻金牌标志，+0x153d=网吧（PC房）卡背标志，本服默认开启网吧特权。
            .U8(blackDiamondCard ? (byte)1 : (byte)0).U8(1)
            .U32(monsterTotal)
            .U32(0).U32(0).U32(0)
            .Raw(new byte[8]);

        // Section 7 (56B): 7 trailing empty reward groups (kinds 5, 6, 7, 9, 8, 12, 13) x 8 members
        return writer.Raw(new byte[SettlementTrailingEmptyGroupsBytes]).Bytes();
    }

    // -------------------------------------------------------------------------
    // Shared Validation Helpers
    // -------------------------------------------------------------------------

    private static void RequireActor(ushort actor)
    {
        if (actor is 0 or ushort.MaxValue)
            throw new ProtocolException("Ground notification requires a live native actor key");
    }

    private static void ValidateDrop(LocalDungeonWireDrop drop)
    {
        if (drop.ObjectKey == 0 || drop.SceneSlot is 0 or ushort.MaxValue)
            throw new ProtocolException("Ground row requires a nonzero object and ordinary scene slot");

        bool ability = drop.AmplificationType != 0;
        if ((drop.AmplificationType == 0
                ? drop.AmplificationValue != 0
                : drop.AmplificationType == 0x80
                    ? drop.AmplificationValue != 0
                    : drop.AmplificationType is < 1 or > 4 || drop.AmplificationValue == 0)
            || ability && (drop.IsGold || drop.IsStackable || drop.Reinforcement != 0))
        {
            throw new ProtocolException("Ground amplification must be an identified result or the native unidentified sentinel");
        }

        if (drop.Reinforcement > 31 || drop.Reinforcement != 0 && (drop.IsGold || drop.IsStackable))
            throw new ProtocolException("Ground reinforcement requires an ordinary equipment row");
        if (drop.Binding > 1 || drop.Binding != 0 && (drop.IsGold || drop.IsStackable))
            throw new ProtocolException("Ground binding requires a supported equipment acquisition state");
        if (drop.ExpiresAt is { } expiry && (expiry <= 0 || drop.IsGold || !drop.IsStackable))
            throw new ProtocolException("Ground expiration requires a positive native stackable deadline");

        if (drop.IsGold)
        {
            if (drop.ItemId != 0 || drop.Amount == 0 || drop.QualitySeed != 0 || drop.Durability != 0 || drop.IsStackable)
                throw new ProtocolException("Gold ground row must carry only its positive amount");
        }
        else if (drop.IsStackable)
        {
            if (drop.ItemId is 0 or 1199 || drop.Amount is 0 or > int.MaxValue || drop.QualitySeed != 0 || drop.Durability != 0)
                throw new ProtocolException("Ordinary stackable ground row requires a positive quantity without equipment attributes");
        }
        else if (drop.ItemId is 0 or 1199 || drop.Amount != 1 || drop.QualitySeed is 0 or > 999_999_998)
        {
            throw new ProtocolException("Ordinary equipment ground row requires one item and a valid frozen quality seed");
        }

        if (!drop.NativeItemRaw.IsDefault)
        {
            var raw = drop.NativeItemRaw.AsSpan();
            if (raw.Length is not (153 or ItemCoreBytes)
                || drop.IsGold
                || BinaryPrimitives.ReadUInt16LittleEndian(raw) != drop.SceneSlot
                || BinaryPrimitives.ReadUInt32LittleEndian(raw[2..]) != drop.ItemId
                || BinaryPrimitives.ReadUInt32LittleEndian(raw[6..]) != (drop.IsStackable ? drop.Amount : drop.QualitySeed)
                || raw[10] != drop.Reinforcement
                || BinaryPrimitives.ReadUInt16LittleEndian(raw[11..]) != drop.Durability
                || raw[13] != drop.Binding
                || raw[19] != drop.AmplificationType
                || BinaryPrimitives.ReadUInt16LittleEndian(raw[20..]) != drop.AmplificationValue
                || BinaryPrimitives.ReadUInt32LittleEndian(raw[56..]) != checked((uint)(drop.ExpiresAt ?? 0)))
            {
                throw new ProtocolException("Native ground item core differs from its explicit row facts");
            }
        }
    }
}
