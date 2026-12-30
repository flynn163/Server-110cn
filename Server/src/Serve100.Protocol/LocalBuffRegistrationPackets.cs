using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalBuffRegistrationDto(ushort Skill,byte Part,byte List,ushort Slot);
public sealed record LocalBuffRegistrationWireSlot(byte Part,byte List,ushort Slot);
public static class LocalBuffRegistrationPackets
{
    public static LocalBuffRegistrationDto Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=6)throw new ProtocolException("Buff registration requires exactly six bytes");
        return new(BinaryPrimitives.ReadUInt16LittleEndian(body),body[2],body[3],BinaryPrimitives.ReadUInt16LittleEndian(body[4..]));
    }
    public const byte DefaultNoList=49,Client110NoList=50;
    private const byte Client110ExtendedPersonalCargo=0x31;
    public static byte[] Accepted()=>[1];
    public static byte[] Rejected()=>[0,0,0];
    // N1360 is an absolute part update; flag0 explicitly clears a missing source.
    public static byte[] Equipment(IReadOnlyList<LocalBuffRegistrationWireSlot> slots,byte noList=DefaultNoList)
    {
        if(slots.Count>38||slots.Any(s=>s.Part>=38||s.Slot==ushort.MaxValue
                ||s.List is not (0 or 1 or 2 or 3 or 7) && !(noList==Client110NoList && s.List==Client110ExtendedPersonalCargo))
            ||slots.Select(s=>s.Part).Distinct().Count()!=slots.Count)throw new ProtocolException("Invalid buff equipment projection");
        var w=new PacketWriter(191).U8(38);
        for(byte part=0;part<38;part++)
        {
            var slot=slots.SingleOrDefault(s=>s.Part==part);
            w.U8(slot is null?(byte)0:(byte)1).U8(part).U8(slot?.List??noList).U16(slot?.Slot??ushort.MaxValue);
        }
        return w.Bytes();
    }
    // N1361 toggles the supplied skill, then reads the same equipment update.
    // Clear0 is idempotent. Send it before any nonzero saved selection.
    public static byte[] Selection(ushort skill,byte[] equipment)=>new PacketWriter(equipment.Length+2).U16(skill).Raw(equipment).Bytes();

    public const ushort OtherUserSwitchInvenListOpcode=1492;

    public static ushort ReadOtherUserSwitchInvenRequest(ReadOnlySpan<byte> body)
    {
        if(body.Length<2)throw new ProtocolException("Other user switch-inven request requires at least two bytes");
        return BinaryPrimitives.ReadUInt16LittleEndian(body);
    }

    public static byte[] OtherUserSwitchInvenRejected(ushort error=0)=>[0,(byte)error,(byte)(error>>8)];

    /// <summary>
    /// 110CN ACK1492 (DNF.exe 0x3f8e0f0 -> 0x4304060):
    /// U8(1) + U16(targetPeerId) + U16(skillId) + U8(itemCount)
    /// + itemCount * [U8(part) + U8(list) + U16(slot) + Raw188(itemRow)
    ///   + if (list==1 || (list==3 && isAvatar)): Block(avatarSockets)
    ///   + if (list==1 || list==50 || (list==3 && isAvatar)): Block(avatarColors)
    ///   + if (isAvatar): U32(cloneTemplateId)]
    /// </summary>
    public static byte[] OtherUserSwitchInvenAccepted(ushort targetPeerId,ushort skillId,
        IReadOnlyList<Client110OtherBuffSwapEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if(entries.Count>38)throw new ProtocolException("Other user switch-inven exceeds 38 parts");
        var w=new PacketWriter(6+entries.Count*224)
            .U8(1)
            .U16(targetPeerId)
            .U16(skillId)
            .U8((byte)entries.Count);
        foreach(var entry in entries)
        {
            if(entry.ItemRow188.Length!=Client110AssetsPackets.ItemRowBytes)
                throw new ProtocolException("Other user switch-inven item row must be 188 bytes");
            w.U8(entry.Part).U8(entry.List).U16(entry.Slot).Raw(entry.ItemRow188);
            if(entry.List==1||(entry.List==3&&entry.IsAvatar))
                w.Block(entry.Avatar?.Sockets??[]);
            if(entry.List==1||entry.List==Client110NoList||(entry.List==3&&entry.IsAvatar))
                w.Block(entry.Avatar?.Colors??[]);
            if(entry.IsAvatar)
                w.U32(entry.Avatar?.Option??0u);
        }
        return w.Bytes();
    }
}

public sealed record Client110OtherBuffSwapEntry(byte Part,byte List,ushort Slot,byte[] ItemRow188,
    bool IsAvatar=false,LocalAvatarWireDetail? Avatar=null);
