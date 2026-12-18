using System.Buffers.Binary;

namespace Serve100.Protocol;

/// <summary>Matched100 NOTI6: registration RVA03436172, consumer034344C0 reads one U16 through05079800.</summary>
public static class LocalSocialPresencePackets
{
    public static byte[] Remove(ushort character) => new PacketWriter(2).U16(character).Bytes();

    // Only for already validated, pre-transport S2C notifications in the outbound queue.
    // Removal is an actor-specific barrier. Unknown, compressed and sequenced frames
    // are global barriers because the queue cannot establish a safe replacement.
    public static bool TryClassifyTownUpdate(ReadOnlySpan<byte> raw, out ushort actor,
        out ushort opcode, out bool replaceable)
    {
        actor = opcode = 0;
        replaceable = false;
        int header = WireRules.HeaderSize(TransportKind.Game, PacketDirection.ServerToClient);
        if (raw.Length < header || raw[0] != 0 || raw[15] != 0 || BinaryPrimitives.ReadUInt16LittleEndian(raw[11..]) != 0)
            return false;
        opcode = BinaryPrimitives.ReadUInt16LittleEndian(raw[1..]);
        int length = opcode switch
        {
            6 => 2,
            LocalEntryPackets.PositionOpcode => 9,
            Client110SocialPackets.MotionNoticeOpcode => Client110SocialPackets.MotionNoticeBytes,
            _ => 0
        };
        var body = raw[header..];
        if (length == 0 || body.Length != length || (actor = BinaryPrimitives.ReadUInt16LittleEndian(body)) == 0)
            return false;
        if (opcode == 6) return true;
        replaceable = body[6] is >= 1 and <= 9 and not 5 && !body[9..].ContainsAnyExcept((byte)0);
        return true;
    }
}
