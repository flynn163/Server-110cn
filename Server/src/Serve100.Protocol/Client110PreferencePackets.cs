using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;

namespace Serve100.Protocol;

public sealed record Client110HotkeySave(byte[] Data, bool PerCharacter, byte Layout);
public sealed record Client110QuickChatSave(byte Block, byte[] Data, bool PerCharacter);
public sealed record Client110TitleBookPutRequest(uint InvenType, uint InvenSlot, uint ItemId, uint TitleBookCategory, uint TitleBookSlot);
public sealed record Client110UserChannelRequest(byte ServerGroup, string CharacterName);
public sealed record Client110DungeonAndLifeBuildRequest(
    uint Action,
    byte BuildCategory,
    uint Slot0Id,
    uint Slot1Id,
    uint Slot2Id,
    uint ObjectId,
    uint PosX,
    uint PosY,
    uint OldPosX,
    uint OldPosY);

/// <summary>
/// Native 110CN client preference, game option, hotkey, quick-chat, cinematic, quest reminder,
/// and live-capture auxiliary ACK layouts verified against unpacked 110CN DNF.exe consumers/producers.
/// </summary>
public static class Client110PreferencePackets
{
    public const ushort UdpReportOpcode = 2;             // Native 0x51fb84a / ACK 0x3f62550
    public const ushort GenCeraTicketOpcode = 65;        // Native 0x109d3e0/0x43b0070/0xd85930 / ACK 0x3f837e0 (0B, err=210 unlocks mall)
    public const ushort GuildAllMembersOpcode = 140;     // Native 0x4a662bb / ACK 0x3f5bf70 -> 0x3f84d00
    public const ushort GameOptionsNoticeOpcode = 173;   // Native 0x3fd9a90 -> 0x4288fe0 + 0x4289df0
    public const ushort GameOptionsSaveOpcode = 197;     // Native 0x4289677 / 0x428a416
    public const ushort GrowthEffectNoticeOpcode = 343;   // 0x3ff9e62 -> 0x3fd1830: U16 actor, U8 flags
    public const ushort HotkeySaveOpcode = 198;          // Native 0x428a746..0x428a78b
    public const ushort UdpCharacteristicOpcode = 209;   // Native 0x59af360 (7B, one-way)
    public const ushort OperateRidableObjectOpcode = 316;// Native 0x4e20460/0x4e223a0/0x4e2b790 (7B, one-way)
    public const ushort QuickChatSaveOpcode = 368;       // Native 0x428a944 / 0x428a991
    public const ushort TitleBookPutOpcode = 404;        // Native 0x46896e0 / ACK 0x3f9fc60 (20B; failure ACK MUST be 11B to unlock containers)
    public const ushort HotkeyNoticeOpcode = 440;        // Native 0x3fdcc60 (100-cap wire compatible)
    public const ushort Notice2ndOpcode = 495;           // Native 0x42c5cb6 (one-way, no ACK consumer)
    public const ushort QuestNotificationsOpcode = 498;  // Native 0x3ebc460 (one-way)
    public const ushort RecentFriendsOpcode = 666;       // Native 0x53d2343 / ACK 0x53ce220
    public const ushort ShopPurchaseCountOpcode = 707;   // Native 0x3bf123c / ACK 0x3f9e220
    public const ushort RequestUserChannelOpcode = 798;  // Native 0x55f2450 / ACK 0x55c9320 (U8 serverGroup + StringBlock name)
    public const ushort CinematicBitmapOpcode = 1352;    // Native 0x2a77970
    public const ushort StoryDigestInfoOpcode = 1370;    // Native 0x32beeb0 (ENUM_NOTIPACKET_STORY_DIGEST_INFO: I32 level)
    public const ushort CinematicSkipOpcode = 1417;      // Native 0x2a73ce5
    public const ushort StoryDigestUpdateOpcode = 1438;  // Native 0x32c0eb3 (ENUM_CMDPACKET_STORY_DIGEST_UPDATE: 0B, one-way)
    public const ushort OptionSaveTelemetryOpcode = 1465; // Native 0x0af3c56 (20B, one-way option save report)
    public const ushort TrainingRoomBaseInfoOpcode = 1526; // Native 0x4181580/0x690a70 / ACK 0x4172750 (0B -> U8(1)+U8(count)+entries+U8(flag))
    public const ushort AccountFriendRefreshOpcode = 1676; // Native 0x2d6a1c0 (0B, one-way)
    public const ushort DungeonAndLifeTutorialOpcode = 1907; // Native 0x1478690 / ACK 0x147e500 (ENUM_CMDPACKET_DUNGEON_AND_LIFE_TUTORIAL: 5B = U32+U8)
    public const ushort DungeonAndLifeBuildOpcode = 1921;    // Native 0x14351f0/0x1482730/0x14840f0/0x148bff0 / ACK 0x147d630 (37B -> 39B)
    public const ushort DungeonAndLifeNpcStateNoticeOpcode = 2082; // Native 0x1480700 -> SetTutorialStep(0x1478b00)
    public const uint DungeonAndLifeOpeningTutorialId = 400001302U; // Native 0x1479c07 (0x17d78916, 开拓者阿伊开场引导)
    public const ushort TCloudLoginCheckOpcode = 1952;   // Native 0x3f5ccdb (shifted from 100-cap 1927)
    public const ushort SynopsisReadOpcode = 2078;       // Native 0x570b50 (ENUM_CMDPACKET_SYNOPSIS_READ: 17B = 13B stack header + I32 id)
    public const ushort GrowthGuideUiInfoCommandOpcode = 2140; // Native 0x412caa0 (ENUM_CMDPACKET_GROWTH_GUIDE_UI_INFO: 2B, one-way, no ACK)
    public const ushort AntiBotOpcode = 2159;            // Native 0x5953480 (one-way)
    public const ushort DProtoCallbackOpcode = 2161;     // Native 0x59533b0 (one-way)
    public const ushort SynopsisTableInfoOpcode = 2318;  // Native 0x56ffe0 (ENUM_NOTIPACKET_SYNOPSIS_TABLE_INFO: U8 mode + I16 count + count*I32)
    public const ushort GrowthGuideUiInfoNoticeOpcode = 2435; // Native 0x3fdba00 (ENUM_NOTIPACKET_GROWTH_GUIDE_UI_INFO: I8 weaponIdx+1 + U8 autoOpenFlag)

    public const int UdpCharacteristicBytes = 7;
    public const int OperateRidableObjectBytes = 7;
    public const int TitleBookPutBytes = 20;
    public const int RequestUserChannelMaxNameBytes = 49; // Native 0x55c9381 ReadStringBlock maxLen=0x32 (strictly < 50)
    public const int DungeonAndLifeBuildBytes = 37;
    private static readonly Encoding NameEncoding = CreateNameEncoding();

    public const int GameOptionBytes = 506;              // Native 0x1FA (expanded from 100-cap 372B)
    public const int GameOptionSaveBytes = GameOptionBytes + 4;
    public const int QuickChatBlockBytes = LocalQuickChatPackets.BlockLength;
    public const int QuickChatSaveBytes = 1 + 4 + QuickChatBlockBytes + 1; // 306B (+1B isPerChar)
    public const int HotkeyMaxDataLength = LocalHotkeyPackets.MaximumDataLength; // 1399 (< 0x578)
    public const int CinematicMaxId = 40000;             // Native 0x9C40 (expanded from 100-cap 30000)
    public const int CinematicBitmapBytes = 5000;        // 40000 bits = 0x1388 bytes
    public const int SynopsisReadBytes = 17;             // 13B uninit stack header + I32(synopsisId)
    public const int SynopsisReadIdOffset = 13;
    public const int GrowthGuideUiInfoBytes = 2;         // U8(weaponIdx+1) + U8(reserved/autoOpenFlag)
    public const int DungeonAndLifeTutorialBytes = 5;    // U32(tutorialId) + U8(step)
    public const ushort QuestNotificationMaxIdExclusive = ushort.MaxValue;

    // Control 109 saves option 1 (0xaef7ba), but reopens from actor+0x74.
    // N2 Mode0 (0x4306f21) and N343 share the stage bits. Keep the other
    // Mode0 flags from 0x07. The native setter limits the stage to the actor.
    public static byte GrowthEffectFlags(ReadOnlySpan<byte> options, byte growType)
    {
        const byte baseline = 0x05;
        if (options.Length != GameOptionBytes || options.IndexOfAnyExcept((byte)0) < 0)
            return 0x07; // No saved preference. Preserve the original Mode0 default.
        int stage = BinaryPrimitives.ReadUInt16LittleEndian(options[2..]);
        int maximum = (growType >> 4 & 7) switch
        {
            3 => 3, 2 => 2, _ => (growType & 15) != 0 ? 1 : 0
        };
        // 4 selects the highest available effect (0x4a4de54).
        if (stage > 4) stage = 1;
        return Math.Min(stage, maximum) switch
        {
            3 => baseline | 0x40,
            2 => baseline | 0x20,
            1 => baseline | 0x02,
            _ => baseline
        };
    }

    public static byte[] GrowthEffectNotice(ushort actor, byte flags)
        => new PacketWriter(3).U16(actor).U8(flags).Bytes();

    // Native C197 (0x4289677 / 0x428a416): U32(506) + Raw(506) = 510B.
    public static byte[] ReadGameOptionsSave(ReadOnlySpan<byte> body)
    {
        if (body.Length != GameOptionSaveBytes || BinaryPrimitives.ReadUInt32LittleEndian(body) != GameOptionBytes)
            throw new ProtocolException("Invalid 110CN game option snapshot length");
        return body[4..].ToArray();
    }

    // Native N173 (0x3fd9a90 -> 0x4288fe0 + 0x4289df0):
    // U32(506) + Raw(506) + 2 * (U32(0|300) + Raw(0|300)) = 518B or 1118B.
    public static byte[] RestoreGameOptions(ReadOnlySpan<byte> options506,
        ReadOnlySpan<byte> quickChat0 = default, ReadOnlySpan<byte> quickChat1 = default)
    {
        if (options506.Length != GameOptionBytes)
            throw new ArgumentException("Expected 506-byte 110CN game option snapshot", nameof(options506));
        if (!quickChat0.IsEmpty && !LocalQuickChatPackets.ValidBlock(quickChat0)
            || !quickChat1.IsEmpty && !LocalQuickChatPackets.ValidBlock(quickChat1))
            throw new ArgumentException("Expected absent or complete 110CN quick chat blocks");

        int blockLength = quickChat0.IsEmpty && quickChat1.IsEmpty ? 0 : QuickChatBlockBytes;
        var body = new byte[4 + GameOptionBytes + 8 + 2 * blockLength];
        BinaryPrimitives.WriteUInt32LittleEndian(body, GameOptionBytes);
        options506.CopyTo(body.AsSpan(4));
        int at = 4 + GameOptionBytes;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at), checked((uint)blockLength));
        at += 4;
        quickChat0.CopyTo(body.AsSpan(at));
        at += blockLength;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at), checked((uint)blockLength));
        at += 4;
        quickChat1.CopyTo(body.AsSpan(at));
        return body;
    }

    // Native N173 (0x3fd9a90 -> 0x4288fe0 + 0x4289df0) with 0B options triggers native default 506B
    // generation (0x5cf2810), sets [OptionManager+0]=1, and causes the client to save via C197.
    public static byte[] EmptyGameOptions(ReadOnlySpan<byte> quickChat0 = default, ReadOnlySpan<byte> quickChat1 = default)
    {
        if (!quickChat0.IsEmpty && !LocalQuickChatPackets.ValidBlock(quickChat0)
            || !quickChat1.IsEmpty && !LocalQuickChatPackets.ValidBlock(quickChat1))
            throw new ArgumentException("Expected absent or complete 110CN quick chat blocks");

        int blockLength = quickChat0.IsEmpty && quickChat1.IsEmpty ? 0 : QuickChatBlockBytes;
        var body = new byte[4 + 8 + 2 * blockLength];
        BinaryPrimitives.WriteUInt32LittleEndian(body, 0);
        int at = 4;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at), checked((uint)blockLength));
        at += 4;
        quickChat0.CopyTo(body.AsSpan(at));
        at += blockLength;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at), checked((uint)blockLength));
        at += 4;
        quickChat1.CopyTo(body.AsSpan(at));
        return body;
    }

    public const ushort CharacterHotkeyNoticeOpcode = 2302;

    public const ushort UiLayoutSaveOpcode = 2077;
    public const ushort AccountUiLayoutNoticeOpcode = 2314;
    public const ushort UiLayoutScopeNoticeOpcode = 2315;
    private const int CooldownLayoutBytes = 7 * sizeof(ushort);
    private const int CharacterLayoutOffset = 0x100 * sizeof(ushort);
    private const int AccountLayoutOffset = 0xe8 * sizeof(ushort);

    // C2077 subtype 2 (0x4281870): 13B native header, 16B unrelated settings, seven
    // WORDs (E8..EE), U8 account-wide, U32 subtype. Never retain the stack header.
    public static bool TryReadCooldownLayout(ReadOnlySpan<byte> body, out bool accountWide, out byte[] layout)
    {
        accountWide = false;
        layout = [];
        if (body.Length != 48 || BinaryPrimitives.ReadUInt32LittleEndian(body[44..]) != 2 || body[43] > 1)
            return false;
        var fields = body.Slice(29, CooldownLayoutBytes);
        if (!ValidCooldownLayout(fields)) return false;
        accountWide = body[43] == 1;
        layout = fields.ToArray();
        return true;
    }

    private static bool ValidCooldownLayout(ReadOnlySpan<byte> fields) =>
        fields.Length == CooldownLayoutBytes && Word(fields, 0) <= 1 && Word(fields, 1) <= 2
        && Word(fields, 2) <= 2 && Word(fields, 3) <= 1 && Word(fields, 4) <= 10000
        && Word(fields, 5) <= 10000 && Word(fields, 6) <= 1;

    private static ushort Word(ReadOnlySpan<byte> data, int index) =>
        BinaryPrimitives.ReadUInt16LittleEndian(data[(index * sizeof(ushort))..]);

    // ACK2077 success consumes a 48-byte block (0x4279630).
    public static byte[] CooldownLayoutAccepted(bool accountWide, ReadOnlySpan<byte> layout) =>
        new PacketWriter(49).U8(1).Raw(new byte[29]).Raw(layout).U8(accountWide ? (byte)1 : (byte)0).U32(2).Bytes();

    // N2314 fills the account cache (0x4279690). N2315 byte 2 selects that cache
    // or N376 words 100..106 and reapplies the widget (0x4279740 -> 0x4284ac0).
    // Y=0 deliberately requests the client's resolution-dependent default position.
    public static (byte[] Account, byte[] Scope) RestoreUiLayout(ReadOnlySpan<byte> options,
        ReadOnlySpan<byte> locks, ReadOnlySpan<byte> accountLayout, bool characterOverride)
    {
        byte[] account = new byte[30];
        bool savedAccount = ValidCooldownLayout(accountLayout);
        bool preferCharacter = false;
        if (options.Length == GameOptionBytes)
        {
            options.Slice(0xdb * 2, 12).CopyTo(account);
            if (!savedAccount)
            {
                preferCharacter = Word(options, 0xe7) == 1;
                if (!preferCharacter) accountLayout = options.Slice(AccountLayoutOffset, CooldownLayoutBytes);
            }
        }
        if (ValidCooldownLayout(accountLayout)) accountLayout.CopyTo(account.AsSpan(16));
        bool hasCharacter = locks.Length == Client110SkillsMailPackets.CommandLockBytes
            && ValidCooldownLayout(locks.Slice(CharacterLayoutOffset, CooldownLayoutBytes)) && Word(locks, 0x105) != 0;
        bool useCharacter = characterOverride || (!savedAccount && hasCharacter && (preferCharacter || Word(account, 13) == 0));
        return (account, [0, 0, useCharacter ? (byte)1 : (byte)0, 0]);
    }

    public static void ApplyCharacterCooldownLayout(Span<byte> commandLockNotice, ReadOnlySpan<byte> layout)
    {
        if (commandLockNotice.Length != Client110SkillsMailPackets.CommandLockPacketBytes || !ValidCooldownLayout(layout))
            throw new ProtocolException("Invalid 110CN character cooldown layout");
        layout.CopyTo(commandLockNotice.Slice(4 + CharacterLayoutOffset, CooldownLayoutBytes));
    }

    public static byte[] RestoreHotkeys(byte layout, ReadOnlySpan<byte> data)
    {
        var body=LocalHotkeyPackets.Restore(data);
        body[0]=layout;
        return body;
    }

    // N2302 最后一字节 0 表示不覆盖 N173 的账号快捷聊天。
    public static byte[] RestoreCharacterHotkeys(ReadOnlySpan<byte> data)
    {
        if(data.Length>HotkeyMaxDataLength)throw new ProtocolException("Invalid character hotkey block");
        return data.IsEmpty ? [0,0] : new PacketWriter(data.Length+6).U8(1).Block(data).U8(0).Bytes();
    }

    // Native C198 (0x428a746..0x428a78b): U32(len) + Raw(len) + U8(account-wide) + U8(layout).
    public static Client110HotkeySave ReadHotkeySave(ReadOnlySpan<byte> body)
    {
        if (body.Length < 7 || body.Length > 6 + HotkeyMaxDataLength)
            throw new ProtocolException("Invalid 110CN hotkey snapshot length");
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(body);
        if (length == 0 || length > HotkeyMaxDataLength || length != (uint)(body.Length - 6))
            throw new ProtocolException("Invalid 110CN hotkey snapshot length prefix");
        byte accountWide = body[4 + (int)length];
        byte layout = body[5 + (int)length];
        if (accountWide > 1)
            throw new ProtocolException("Invalid 110CN hotkey scope flag");
        return new Client110HotkeySave(body.Slice(4, (int)length).ToArray(), accountWide == 0, layout);
    }

    // Native C368 (0x428a944 / 0x428a991): U8(block 0|1) + U32(300) + Raw(300) + U8(isPerChar 0|1) = 306B.
    public static Client110QuickChatSave ReadQuickChatSave(ReadOnlySpan<byte> body)
    {
        if (body.Length != QuickChatSaveBytes
            || body[0] > 1
            || BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1, 4)) != QuickChatBlockBytes
            || !LocalQuickChatPackets.ValidBlock(body.Slice(5, QuickChatBlockBytes))
            || body[305] > 1)
            throw new ProtocolException("Invalid 110CN quick chat block index, length, slot termination or scope flag");
        return new Client110QuickChatSave(body[0], body.Slice(5, QuickChatBlockBytes).ToArray(), body[305] == 1);
    }

    // Native C1417 (0x2a73ce5..0x2a73d35): U16(id), id < 40000 (0x9C40).
    public static ushort ReadCinematicSkip(ReadOnlySpan<byte> body)
    {
        if (body.Length != 2)
            throw new ProtocolException("110CN cinematic skip requires one U16 movie identity");
        ushort id = BinaryPrimitives.ReadUInt16LittleEndian(body);
        if (id >= CinematicMaxId)
            throw new ProtocolException("110CN cinematic skip movie identity exceeds 39999");
        return id;
    }

    // Native N1352 (0x2a77970..0x2a77a13): U32(5000) + Raw(5000) = 5004B (unpacked 40000 bits on unzeroed stack).
    public static byte[] CinematicBitmap(IReadOnlyCollection<ushort> skipped)
    {
        ArgumentNullException.ThrowIfNull(skipped);
        if (skipped.Count > CinematicMaxId || skipped.Any(id => id >= CinematicMaxId))
            throw new ProtocolException("110CN cinematic bitmap exceeds native bounds");
        var bits = new byte[CinematicBitmapBytes];
        foreach (ushort id in skipped)
            bits[id / 8] |= (byte)(1 << (id % 8));
        return new PacketWriter(4 + CinematicBitmapBytes).U32(CinematicBitmapBytes).Raw(bits).Bytes();
    }

    // Native C498 (0x3ebc460): U8(count <= 4) + count * U32(questId); 110CN relaxes upper bound to < 65535.
    public static ImmutableArray<ushort> ReadQuestNotifications(ReadOnlySpan<byte> body)
    {
        if (body.IsEmpty || body[0] > 4 || body.Length != 1 + 4 * body[0])
            throw new ProtocolException("110CN quest reminders require at most four U32 identities");
        var result = ImmutableArray.CreateBuilder<ushort>(body[0]);
        for (int i = 0; i < body[0]; i++)
        {
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(body[(1 + 4 * i)..]);
            if (id is 0 or >= QuestNotificationMaxIdExclusive || result.Contains((ushort)id))
                throw new ProtocolException("Invalid or duplicate 110CN quest reminder identity");
            result.Add((ushort)id);
        }
        return result.MoveToImmutable();
    }

    // Native ACK 2 (0x3f62550): result==1 consumes 0B and returns immediately.
    public static byte[] UdpReportAccepted() => [1];

    // Native ACK 140 (0x3f5bf70 -> 0x3f84d00): result==0 consumes U16(0) in class1 dispatcher and returns cleanly.
    public static byte[] GuildAllMembersUnavailable() => [0, 0, 0];

    // Native ACK 666 (0x53ce220): result==1 -> U32(count=0), marks recent partner list initialized.
    public static byte[] RecentFriendsEmpty() => [1, 0, 0, 0, 0];

    // Native ACK 707 (0x3f9e220): result==1 -> 6x I32(count=0) empty purchase-limit tables = 25B.
    public static byte[] ShopPurchaseCountEmpty()
    {
        var body = new byte[25];
        body[0] = 1;
        return body;
    }

    // Native C1438 (0x32c0eb3): 0B one-way StoryDigest completion notification.
    public static void ReadStoryDigestUpdate(ReadOnlySpan<byte> body)
    {
        if (!body.IsEmpty)
            throw new ProtocolException("110CN story digest update must be empty");
    }

    // Native N1370 (0x32beeb0): 4B I32(lastDigestLevel) written to StoryDigestMgr[+0x8c].
    public static byte[] StoryDigestInfo(int level)
    {
        if (level < 0)
            throw new ProtocolException("110CN story digest level cannot be negative");
        return new PacketWriter(4).I32(level).Bytes();
    }

    // Native C2078 (0x570b50): 17B = 13B uninit stack header + I32(synopsisId).
    public static int ReadSynopsisRead(ReadOnlySpan<byte> body)
    {
        if (body.Length != SynopsisReadBytes)
            throw new ProtocolException("110CN synopsis read requires 17 bytes");
        int id = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(SynopsisReadIdOffset, 4));
        if (id < 0)
            throw new ProtocolException("110CN synopsis identity cannot be negative");
        return id;
    }

    // Native N2318 (0x56ffe0 -> 0x571630 -> 0x570e90): U8(mode) + I16(count) + count * I32(id).
    // Replaces SynopsisMgr readSet ([+0x58]) and rebuilds unreadSet ([+0x70]).
    public static byte[] SynopsisTableInfo(IReadOnlyCollection<int> readIds, byte mode = 0)
    {
        ArgumentNullException.ThrowIfNull(readIds);
        if (readIds.Count > short.MaxValue)
            throw new ProtocolException("110CN synopsis list exceeds I16 wire bound");
        var writer = new PacketWriter(3 + 4 * readIds.Count).U8(mode).U16(checked((ushort)readIds.Count));
        foreach (int id in readIds)
        {
            if (id < 0)
                throw new ProtocolException("110CN synopsis identity cannot be negative");
            writer.I32(id);
        }
        return writer.Bytes();
    }

    // Native C2140 (0x412caa0): 2B = U8(selectedWeaponIdx + 1) + U8(uninit/reserved), one-way without ACK.
    public static byte ReadGrowthGuideUiInfo(ReadOnlySpan<byte> body)
    {
        if (body.Length != GrowthGuideUiInfoBytes)
            throw new ProtocolException("110CN growth guide UI info requires 2 bytes");
        byte weaponSelectionPlus1 = body[0];
        if (weaponSelectionPlus1 > (byte)sbyte.MaxValue)
            throw new ProtocolException("110CN growth guide weapon selection exceeds signed byte bound");
        return weaponSelectionPlus1;
    }

    // Native N2435 (0x3fdba00): 2B = I8(weaponIdx + 1) + U8(autoOpenFlag).
    // Client writes GrowthGuideManager[+0x78] = (sbyte)byte0 - 1 (0 -> -1 so 110LvGrowthguide.etc single-weapon keys match),
    // and sets GrowthGuideManager[+0x7c] = 1 when byte1 == 1.
    public static byte[] GrowthGuideUiInfo(byte weaponSelectionPlus1, byte autoOpenFlag = 0)
    {
        if (weaponSelectionPlus1 > (byte)sbyte.MaxValue)
            throw new ProtocolException("110CN growth guide weapon selection exceeds signed byte bound");
        return [weaponSelectionPlus1, autoOpenFlag];
    }

    // Native C1907 (0x1478690): U32(tutorialId) + U8(step) = 5B.
    public static (uint TutorialId, byte Step) ReadDungeonAndLifeTutorial(ReadOnlySpan<byte> body)
    {
        if (body.Length != DungeonAndLifeTutorialBytes)
            throw new ProtocolException("110CN dungeon-and-life tutorial requires 5 bytes");
        uint tutorialId = BinaryPrimitives.ReadUInt32LittleEndian(body);
        byte step = body[4];
        if (tutorialId == 0)
            throw new ProtocolException("110CN dungeon-and-life tutorial identity cannot be zero");
        return (tutorialId, step);
    }

    // Native ACK 1907 (0x147e500): result==1 invokes 0x1476df0 and returns cleanly.
    public static byte[] DungeonAndLifeTutorialAccepted() => [1];

    // Native N2082 (0x1480700): U8(count) + count * (U32(id) + U8(0) + I16(0) + U8(0) + U32(0) + U32(0) + U8(0) + U32(0) + U8(0) + U8(0 subCount) + U8(tutorialStep)).
    // Calls SetTutorialStep (0x1478b00) to populate [DungeonAndLifeMgr + 0x148] tutorialMap[id] = step.
    public static byte[] DungeonAndLifeTutorialStates(IReadOnlyDictionary<uint, byte> tutorials)
    {
        ArgumentNullException.ThrowIfNull(tutorials);
        if (tutorials.Count > byte.MaxValue)
            throw new ProtocolException("110CN dungeon-and-life tutorial list exceeds U8 wire bound");
        var writer = new PacketWriter(1 + tutorials.Count * 24).U8(checked((byte)tutorials.Count));
        foreach (var (id, step) in tutorials.OrderBy(pair => pair.Key))
        {
            if (id == 0)
                throw new ProtocolException("110CN dungeon-and-life tutorial identity cannot be zero");
            writer.U32(id)
                .U8(0).U16(0).U8(0)
                .U32(0).U32(0).U8(0).U32(0).U8(0)
                .U8(0) // subCount = 0
                .U8(step);
        }
        return writer.Bytes();
    }

    // Native ACK 65 (0x3f837e0): failure errCode=210 (0xD2) cleanly closes Cera ticket popup and clears mall busy state (0x5249e70).
    public static byte[] GenCeraTicketUnavailable() => [0, 210, 0];

    // Native C404 (0x46896e0): 5 * U32 = 20B (invenType, invenSlot, itemId, titleBookCategory, titleBookSlot).
    public static Client110TitleBookPutRequest ReadTitleBookPut(ReadOnlySpan<byte> body)
    {
        if (body.Length != TitleBookPutBytes)
            throw new ProtocolException("110CN title-book put requires 20 bytes");
        return new(
            BinaryPrimitives.ReadUInt32LittleEndian(body),
            BinaryPrimitives.ReadUInt32LittleEndian(body[4..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[8..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[12..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[16..]));
    }

    // Native ACK 404 (0x3f9fc60): failure MUST carry 8B tail (U32 srcInvenType + U32 titleBookCategory) = 11B total
    // so 0x3f9ff94/0x3f9ff9e unlock both source bag and title-book containers (errCode=2 clears busy silently).
    public static byte[] TitleBookPutRejected(ushort errorCode, uint srcInvenType, uint titleBookCategory)
        => new PacketWriter(11).U8(0).U16(errorCode).U32(srcInvenType).U32(titleBookCategory).Bytes();

    // Native C798 (0x55f2450): U8(serverGroup) + StringBlock(U32 len + CP936 bytes).
    public static Client110UserChannelRequest ReadRequestUserChannel(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        byte serverGroup = reader.U8();
        var raw = reader.Block(RequestUserChannelMaxNameBytes);
        reader.End();
        try
        {
            string name = NameEncoding.GetString(raw);
            if (name.Contains('\0'))
                throw new ProtocolException("Invalid 110CN user-channel target name");
            return new(serverGroup, name);
        }
        catch (DecoderFallbackException)
        {
            throw new ProtocolException("Invalid 110CN user-channel target name encoding");
        }
    }

    // Native ACK 798 (0x55c9320): U8(1) + U8(serverGroup) + StringBlock(name, 1..49B) + U8(channelGroup) + U8(channelNo).
    public static byte[] RequestUserChannelFound(byte serverGroup, string charName, byte channelGroup, byte channelNo)
    {
        byte[] encoded;
        try
        {
            encoded = NameEncoding.GetBytes(charName);
            if (encoded.Length is < 1 or > RequestUserChannelMaxNameBytes || charName.Contains('\0'))
                throw new ProtocolException("Invalid 110CN user-channel response name");
        }
        catch (EncoderFallbackException)
        {
            throw new ProtocolException("Invalid 110CN user-channel response name encoding");
        }
        return new PacketWriter(8 + encoded.Length)
            .U8(1).U8(serverGroup).Block(encoded).U8(channelGroup).U8(channelNo).Bytes();
    }

    // Native ACK 798 (0x55c94db): U8(0) + U16(errCode) = 3B, writes errCode into [mgr+0x110].
    public static byte[] RequestUserChannelNotFound(ushort errorCode = 1)
        => [0, checked((byte)(errorCode & 0xFF)), checked((byte)(errorCode >> 8))];

    // Native ACK 1526 (0x4172750): U8(1) + U8(count=0) + U8(enabledOrFlag=0) = 3B minimal empty success.
    public static byte[] TrainingRoomBaseInfoEmpty() => [1, 0, 0];

    // Native C1921 (0x14351f0..0x148bff0): 37B fixed (U32 action + U8 category + 8*U32).
    public static Client110DungeonAndLifeBuildRequest ReadDungeonAndLifeBuild(ReadOnlySpan<byte> body)
    {
        if (body.Length != DungeonAndLifeBuildBytes)
            throw new ProtocolException("110CN dungeon-and-life build requires 37 bytes");
        return new(
            BinaryPrimitives.ReadUInt32LittleEndian(body),
            body[4],
            BinaryPrimitives.ReadUInt32LittleEndian(body[5..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[9..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[13..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[17..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[21..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[25..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[29..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[33..]));
    }

    // Native ACK 1921 (0x147d630): U8(1) + 37B echoed request + U8(isUpgradeFlag) = 39B fixed.
    public static byte[] DungeonAndLifeBuildAccepted(Client110DungeonAndLifeBuildRequest req, byte isUpgradeFlag)
        => new PacketWriter(39)
            .U8(1)
            .U32(req.Action)
            .U8(req.BuildCategory)
            .U32(req.Slot0Id)
            .U32(req.Slot1Id)
            .U32(req.Slot2Id)
            .U32(req.ObjectId)
            .U32(req.PosX)
            .U32(req.PosY)
            .U32(req.OldPosX)
            .U32(req.OldPosY)
            .U8(isUpgradeFlag)
            .Bytes();

    // Native ACK 1921 (0x147e1a2): U8(0) + U16(errCode) = 3B.
    public static byte[] DungeonAndLifeBuildRejected(ushort errorCode = 1)
        => [0, checked((byte)(errorCode & 0xFF)), checked((byte)(errorCode >> 8))];

    private static Encoding CreateNameEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }
}
