namespace Serve100.Protocol;

/// <summary>110CN 公会庆典合作石头剪刀布（C1776）请求载荷（固定 25B）。</summary>
public sealed record Client110GuildMiniGameRoomRequest(
    ushort X,
    ushort Y,
    uint Action,
    ushort Arg);

/// <summary>
/// 110CN 公会庆典活动（Event 2528）全套协议编解码：
/// - 跳舞活动：C1777 (13B) / ACK1777 (13B成/3B败) / N1919 (11B)
/// - 合作石头剪刀布：C1776 (25B) / ACK1776 (9B成/3B败) / N1915 (42B) / N1916 (12B) / N1917 (4B) / N1918 (13B)
/// 字节布局均由 110CN DNF.exe 实证反汇编确认。
/// </summary>
public static class Client110GuildCelebrationPackets
{
    public const ushort MiniGameRoomOpcode = 1776;
    public const ushort MiniGameDanceOpcode = 1777;

    public const ushort MiniGameRpsStartNoticeOpcode = 1915;
    public const ushort MiniGameRpsResultNoticeOpcode = 1916;
    public const ushort MiniGameRpsNextRoundNoticeOpcode = 1917;
    public const ushort MiniGameRoomStateNoticeOpcode = 1918;
    public const ushort GuildMiniGameDanceNoticeOpcode = 1919;

    public const uint RoomActionCreate = 1;
    public const uint RoomActionClose = 2;
    public const uint RoomActionJoin = 3;
    public const uint RoomActionLeave = 4;
    public const uint RoomActionStart = 5;
    public const uint RoomActionSubmitHand = 6;

    public const int RpsTotalRounds = 21;

    /// <summary>
    /// 解码 C1776：兼容未填充 25B / ECB 8 字节对齐 32B（[0..12]0, +13 U16 x, +15 U16 y, +17 U32 action, +21 U16 arg）
    /// 以及去头 12B / ECB 对齐 16B（+0 U16 x, +2 U16 y, +4 U32 action, +8 U16 arg）。
    /// </summary>
    public static Client110GuildMiniGameRoomRequest ReadMiniGameRoom(ReadOnlySpan<byte> body)
    {
        if (body.Length is 25 or 32)
        {
            ushort x = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(13, 2));
            ushort y = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(15, 2));
            uint action = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(17, 4));
            ushort arg = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(21, 2));
            return new Client110GuildMiniGameRoomRequest(x, y, action, arg);
        }
        if (body.Length is 12 or 16)
        {
            ushort x = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(0, 2));
            ushort y = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2, 2));
            uint action = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4, 4));
            ushort arg = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(8, 2));
            return new Client110GuildMiniGameRoomRequest(x, y, action, arg);
        }
        throw new ProtocolException($"C1776 requires 12/16/25/32 bytes, got {body.Length}");
    }

    /// <summary>编码 C1776 请求体（测试用）。</summary>
    public static byte[] WriteMiniGameRoom(ushort x, ushort y, uint action, ushort arg)
    {
        var w = new PacketWriter();
        for (int i = 0; i < 13; i++) w.U8(0);
        w.U16(x).U16(y).U32(action).U16(arg).U16(0);
        return w.Bytes();
    }

    /// <summary>ACK1776 成功响应（9B：U8(1) + U32(action) + U32(error)）。</summary>
    public static byte[] MiniGameRoomAck(uint action, uint error = 0)
        => new PacketWriter().U8(1).U32(action).U32(error).Bytes();

    /// <summary>ACK1776 失败响应（3B：U8(0) + U16(err)）。</summary>
    public static byte[] MiniGameRoomFailed(ushort error = 1)
        => new PacketWriter().U8(0).U16(error).Bytes();

    /// <summary>N1915 合作石头剪刀布开局通知（固定 42B：21 × U16 对手/回合编号）。</summary>
    public static byte[] MiniGameRpsStartNotice(ReadOnlySpan<ushort> roundOpponents)
    {
        var w = new PacketWriter();
        for (int i = 0; i < RpsTotalRounds; i++)
            w.U16(i < roundOpponents.Length ? roundOpponents[i] : (ushort)(i + 1));
        return w.Bytes();
    }

    /// <summary>
    /// N1916 单回合结算通知（固定 12B）：
    /// +0 U8(0), +1 I16 roundIdx (0..20), +3 U8 rewardCount, +4 U32 rewardItemId,
    /// +8 I16 result (0=负, 1=平, 2=胜), +10 U8 playerHand (0..2), +11 U8 npcHand (0..2)。
    /// </summary>
    public static byte[] MiniGameRpsRoundResultNotice(
        short roundIdx,
        byte rewardCount,
        uint rewardItemId,
        short result,
        byte playerHand,
        byte npcHand)
        => new PacketWriter()
            .U8(0)
            .U16(unchecked((ushort)roundIdx))
            .U8(rewardCount)
            .U32(rewardItemId)
            .U16(unchecked((ushort)result))
            .U8(playerHand)
            .U8(npcHand)
            .Bytes();

    /// <summary>
    /// N1916 终局总奖励通知（固定 12B）：
    /// +0 U8(1), +1 U16(0), +3 U8 totalRewardCount, +4 U32 rewardItemId, +8 U32(0)。
    /// </summary>
    public static byte[] MiniGameRpsEndNotice(byte totalRewardCount, uint rewardItemId)
        => new PacketWriter()
            .U8(1)
            .U16(0)
            .U8(totalRewardCount)
            .U32(rewardItemId)
            .U32(0)
            .Bytes();

    /// <summary>N1917 推进至下一回合通知（固定 4B：I16 nextRound, U16 0）。</summary>
    public static byte[] MiniGameRpsNextRoundNotice(short nextRound)
        => new PacketWriter()
            .U16(unchecked((ushort)nextRound))
            .U16(0)
            .Bytes();

    /// <summary>N1918 小游戏房间状态同步通知（固定 13B：U32 roomId, U32 ownerCharId, U32 memberCount, U8 state）。</summary>
    public static byte[] MiniGameRoomStateNotice(uint roomId, uint ownerCharId, uint memberCount, byte state)
        => new PacketWriter()
            .U32(roomId)
            .U32(ownerCharId)
            .U32(memberCount)
            .U8(state)
            .Bytes();

    /// <summary>校验 C1777（跳舞心跳：空包 0B、未填充 13B 或实机 client110-ecb 8 字节块对齐后的 16B 全零）。</summary>
    public static void ReadMiniGameDance(ReadOnlySpan<byte> body)
    {
        if (body.Length is not (0 or 13 or 16))
            throw new ProtocolException($"C1777 requires 0/13/16 bytes, got {body.Length}");
    }

    /// <summary>ACK1777 跳舞成功响应（13B：U8(1) + U32(result=0) + U32(count 1..5) + U32(extra=0)）。</summary>
    public static byte[] MiniGameDanceAck(uint count, uint result = 0, uint extra = 0)
        => new PacketWriter().U8(1).U32(result).U32(count).U32(extra).Bytes();

    /// <summary>ACK1777 跳舞失败响应（3B：U8(0) + U16(err)）。</summary>
    public static byte[] MiniGameDanceFailed(ushort error = 1)
        => new PacketWriter().U8(0).U16(error).Bytes();

    /// <summary>
    /// N1919 公会庆典跳舞状态通知（固定 11B）：
    /// U8 eventType (+0x64), U8 subType (+0x68), U8 count 0..5 (+0x60),
    /// U32 state (1=进行中, 2=已结束, +0x6c), U32 remainTimeSeconds (+0x70)。
    /// </summary>
    public static byte[] GuildMiniGameDanceNotice(
        byte eventType,
        byte subType,
        byte count,
        uint state,
        uint remainTimeSeconds)
        => new PacketWriter()
            .U8(eventType)
            .U8(subType)
            .U8(count)
            .U32(state)
            .U32(remainTimeSeconds)
            .Bytes();
}
