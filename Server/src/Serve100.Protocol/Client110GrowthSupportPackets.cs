using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

public sealed record Client110LevelupCharacter1588Notice(
    int CharacterId,
    short Level,
    bool Registered,
    bool Flag1,
    bool Flag2,
    string CharacterName);

public sealed record Client110LevelupTierRow(
    short RequiredLevel,
    bool Achieved,
    bool Claimed,
    byte Extra = 0);

public sealed record Client110LevelupInfo1589Notice(
    bool Enabled,
    short CurrentLevel,
    IReadOnlyList<Client110LevelupTierRow> Tiers,
    bool FirstLoginClaimed,
    int SpecValue = 0,
    bool TailFlag = false);

public sealed record Client110SongOfBladeCharacterEntry(
    byte SlotIndex,
    int CharacterId,
    bool IsBlade,
    string CharacterName);

public readonly record struct Client110SongOfBladeMissionSlot(
    int Progress,
    sbyte ClaimedStage);

/// <summary>
/// 110CN 《利剑出鞘！成长支援活动》三联子系统精确线协议编解码器：
/// - Event 368 (0x170): LevelupAndSpecEvent -> N1588 (RVA 0x21c5100), N1589 (RVA 0x21c5270)
/// - Event 851 (0x353): SongOfBladeSpecEvent -> N2100 (RVA 0x14949a0)
/// - Event 518 (0x206): NewRoadmapEvent -> N2214 (RVA 0xf3f160), IconId 262 (0x106, RVA 0xf3f7bf), C680(518, nodeIndex, coinSlot) (RVA 0xf3f920)
/// 全部字节偏移均由 110CN DNF.exe (ImageBase 0x140000000) 反汇编实证。
/// </summary>
public static class Client110GrowthSupportPackets
{
    public const ushort LevelupEventId = 368;         // 0x0170 利剑出鞘！成长支援活动（指定角色与 1~110 级达成礼盒）
    public const ushort SongOfBladeEventId = 851;     // 0x0353 利剑出鞘！24 项成长任务（april_specup.evt）
    public const ushort NewRoadmapEventId = 518;      // 0x0206 利剑出鞘！路线图硬币商店（april_specup_roadmap.evt；619/0x26B 为韩服废弃在线抽签活动）

    public const ushort LevelupCharacterNoticeOpcode = 1588;   // slot=6 (Kasumi, bs=8B), RVA 0x21c5100
    public const ushort LevelupInfoNoticeOpcode = 1589;        // slot=7 (HalfInitBlowfish, bs=8B), RVA 0x21c5270
    public const ushort SongOfBladeInfoNoticeOpcode = 2100;    // slot=0 (Twofish128, bs=16B), RVA 0x14949a0
    public const ushort NewRoadmapInfoNoticeOpcode = 2214;     // slot=2 (Rc6, bs=16B), RVA 0xf3f160

    public const int SongOfBladeMissionSlots = 100;
    public const int SongOfBladeProgressNoticeBytes = 4 + 4 + SongOfBladeMissionSlots * 8 + 1; // 809B
    public const int NewRoadmapNodeSlots = 64;
    public const int NewRoadmapNoticeBytes = NewRoadmapNodeSlots * 4; // 256B = 0x100

    private static readonly Encoding ClientNameEncoding = CodePagesEncodingProvider.Instance.GetEncoding(54936)!;

    // N1588 (RVA 0x21c5100):
    //   U8(0) + I32(charId or -1) + I16(level) + U8(registered) + U8(flag1) + U8(flag2)
    //   + String(cap=0x80: I32 len + len bytes when len > 0)
    public static byte[] LevelupCharacterNotice1588(Client110LevelupCharacter1588Notice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        byte[] nameBytes = EncodeBoundedString(notice.CharacterName, 0x7E);
        var writer = new PacketWriter(14 + nameBytes.Length)
            .U8(0)
            .I32(notice.CharacterId)
            .U16(unchecked((ushort)notice.Level))
            .U8(notice.Registered ? (byte)1 : (byte)0)
            .U8(notice.Flag1 ? (byte)1 : (byte)0)
            .U8(notice.Flag2 ? (byte)1 : (byte)0)
            .I32(nameBytes.Length);
        if (nameBytes.Length > 0)
            writer.Raw(nameBytes);
        return writer.Bytes();
    }

    // N1589 (RVA 0x21c5270):
    //   Enabled=false -> U8(0) (1B, client returns early at 0x21c5303)
    //   Enabled=true  -> U8(1) + I16(curLevel) + U8(count)
    //                    + count * { I16(reqLevel) + U8(achieved) + U8(claimed) + U8(extra) }
    //                    + U8(firstLoginClaimed) + I32(specVal)
    //                    + U8(mapCount=0)
    //                    + U8(tailFlag) + 16 * { U8(0) + U8(0) }
    public static byte[] LevelupInfoNotice1589(Client110LevelupInfo1589Notice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        if (!notice.Enabled)
            return [0];

        int count = Math.Min(notice.Tiers.Count, 32);
        var writer = new PacketWriter(1 + 2 + 1 + count * 5 + 1 + 4 + 1 + 1 + 32)
            .U8(1)
            .U16(unchecked((ushort)notice.CurrentLevel))
            .U8((byte)count);
        for (int i = 0; i < count; i++)
        {
            var tier = notice.Tiers[i];
            writer.U16(unchecked((ushort)tier.RequiredLevel))
                .U8(tier.Achieved ? (byte)1 : (byte)0)
                .U8(tier.Claimed ? (byte)1 : (byte)0)
                .U8(tier.Extra);
        }
        writer.U8(notice.FirstLoginClaimed ? (byte)1 : (byte)0)
            .I32(notice.SpecValue)
            .U8(0) // mapCount
            .U8(notice.TailFlag ? (byte)1 : (byte)0);
        for (int i = 0; i < 16; i++)
            writer.U8(0).U8(0);
        return writer.Bytes();
    }

    // N2100 subType=3 (RVA 0x1494c9b):
    //   I32(3) + U8(count) + count * { U8(serverGroup) + I32(displayIndex) + U8(isBlade) + String(cap=0x1E: I32 len + len bytes) }
    public static byte[] SongOfBladeCharactersNotice2100(IReadOnlyList<Client110SongOfBladeCharacterEntry> characters)
    {
        ArgumentNullException.ThrowIfNull(characters);
        int count = Math.Min(characters.Count, 8);
        var encoded = new byte[count][];
        int totalBytes = 5;
        for (int i = 0; i < count; i++)
        {
            encoded[i] = EncodeBoundedString(characters[i].CharacterName, 0x1C);
            totalBytes += 1 + 4 + 1 + 4 + encoded[i].Length;
        }

        var writer = new PacketWriter(totalBytes)
            .I32(3)
            .U8((byte)count);
        for (int i = 0; i < count; i++)
        {
            var c = characters[i];
            writer.U8(c.SlotIndex)
                .I32(c.CharacterId)
                .U8(c.IsBlade ? (byte)1 : (byte)0)
                .I32(encoded[i].Length);
            if (encoded[i].Length > 0)
                writer.Raw(encoded[i]);
        }
        return writer.Bytes();
    }

    // N2100 subType=0 (RVA 0x1494a1e..0x1494b56): 严格 809B:
    //   I32(0) + I32(exp) + 100 * { I32(progress) + I8(claimedStage) + U8(0) + U8(0) + U8(0) } + U8(flag)
    public static byte[] SongOfBladeProgressNotice2100(
        int expOrPoint,
        IReadOnlyDictionary<int, Client110SongOfBladeMissionSlot>? slots,
        bool completedFlag = false)
    {
        byte[] body = new byte[SongOfBladeProgressNoticeBytes];
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0, 4), 0);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4, 4), Math.Max(0, expOrPoint));
        if (slots is not null)
        {
            foreach (var (index, slot) in slots)
            {
                if (index is < 0 or >= SongOfBladeMissionSlots)
                    continue;
                int off = 8 + index * 8;
                BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(off, 4), Math.Max(0, slot.Progress));
                body[off + 4] = unchecked((byte)slot.ClaimedStage);
            }
        }
        body[SongOfBladeProgressNoticeBytes - 1] = completedFlag ? (byte)1 : (byte)0;
        return body;
    }

    // N2214 (RVA 0xf3f160): 严格 256B (0x100) = 64 * I32(nodeBoughtCount[0..63]).
    public static byte[] NewRoadmapInfoNotice2214(IReadOnlyDictionary<int, int>? boughtCounts)
    {
        byte[] body = new byte[NewRoadmapNoticeBytes];
        if (boughtCounts is not null)
        {
            foreach (var (index, count) in boughtCounts)
            {
                if (index is < 0 or >= NewRoadmapNodeSlots || count <= 0)
                    continue;
                BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(index * 4, 4), count);
            }
        }
        return body;
    }

    private static byte[] EncodeBoundedString(string? text, int maxBytes)
    {
        if (string.IsNullOrEmpty(text) || maxBytes <= 0)
            return [];
        // N1588 与 N2100 共用客户端的 GB18030 字符串读取器。不能从多字节字符中间截断。
        byte[] bytes = new byte[maxBytes];
        ClientNameEncoding.GetEncoder().Convert(text.AsSpan(), bytes, true, out _, out int written, out _);
        return bytes[..written];
    }
}
