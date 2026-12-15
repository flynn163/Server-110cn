using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalBagWeaponView(ushort Slot,uint TemplateId,uint QualitySeed,ushort Durability,byte[] Raw119)
{
    public byte[]? SelectionAbilities {get;init;}
    public uint FusionSource {get;init;}
    public bool Inherited {get;init;}
    public int CompletedTrades {get;init;}
}
public sealed record Client110ItemExtensionView(
    ulong OptionExp = 0,
    ushort Option0 = 0,
    ushort Option1 = 0,
    ushort Option2 = 0,
    ushort Option3 = 0,
    byte TransferredMask = 0,
    bool IsMistGear = false,
    byte ExtraFlags = 0)
{
    public ushort Option4 { get; init; }
    public ushort Option5 { get; init; }
    public byte UsedCount { get; init; }
    public byte SpecialEquipMode { get; init; }
    public byte TransformationFlag { get; init; }
    public byte[]? VisualExtra10 { get; init; }
}

public sealed record LocalBagItemView(ushort Slot,uint TemplateId,uint CountOrQuality,ushort Durability,byte[] Raw119,
    bool Equipment=false,byte Reinforcement=0,byte Forge=0,byte AmplificationType=0,ushort AmplificationValue=0,byte Binding=0)
{
    public bool Emblem {get;init;}
    public bool EpicExchangeInstance {get;init;}
    public bool DisjointRestricted {get;init;}
    public bool BanTransportStone {get;init;}

    public byte[]? SelectionAbilities {get;init;}
    public uint FusionSource {get;init;}
    public bool Inherited {get;init;}
    public int CompletedTrades {get;init;}
    public bool BoundByWear {get;init;}
    public byte[]? WeiyangAttributes16 {get;init;}
    public Client110ItemExtensionView? Client110Extension {get;init;}
}

/// <summary>Original 153-byte inventory rows; actor equipment has an independent conditional grammar.</summary>
public static class LocalAssetsPackets
{
    // Native worn replacement carries a fixed 15-slot equipment set.
    // Medal moves use the compact native container form without slot24.
    private static readonly ushort[] OrdinaryWearSlots=[12,13,14,15,16,17,18,19,20,21,22,23,24,25,32];
    private static readonly ushort[] CompactWearSlots=[12,13,14,15,16,17,18,19,20,21,22,23,25,32];
    private static readonly uint[] SharedMaterialTemplates=[3033,3034,3035,3036,3037,3262,10100115,10100116,10099773,10099774,10099775,10158124];
    private static bool BagPosition(LocalBagItemView row)=>row.Slot is >=3 and <=344
        ||row.Slot is >=345 and <=360&&!row.Equipment&&(row.Emblem||row.TemplateId is >=2500000 and <=2500004 or >=2510000 and <=2510004 or >=2520000 and <=2520004 or >=2530000 and <=2530004)
        ||row.Slot is >=363 and <=374&&!row.Equipment&&row.TemplateId==SharedMaterialTemplates[row.Slot-363];
    public static EquipmentMoveRequest ReadMove(ReadOnlySpan<byte> body)=>RequestParser.Move(body);
    // Native33B21E0 success reads U8/U16/U32/U8/U16 after the common result byte.
    public static byte[] MoveAccepted(byte source,ushort sourceSlot,uint count,byte destination,ushort destinationSlot)
        =>new PacketWriter(11).U8(1).U8(source).U16(sourceSlot).U32(count).U8(destination).U16(destinationSlot).Bytes();
    // Common3A4201E reads error U16;33B397A then reads two U8 lists and U32.
    // Error4 uses the verified ordinary rejection branch33B3B0B, which ignores the U32.
    public static byte[] MoveRejected(byte source,byte destination)
        =>new PacketWriter(9).U8(0).U16(4).U8(source).U8(destination).U32(0).Bytes();
    // 110CN ACK19 failure handler (DNF.exe 0x143f8caa6 -> 0x143f8cb0c) ONLY pops the pending
    // container move locks (0x1446775b0) when errorCode == 0x11 (17). Returning 4 leaks the
    // [CNRDItemManager + 0x1a8..0x1b0] lock stack and blocks subsequent cargo transfers & C95 mail claim.
    public static byte[] MoveRejected110(byte source,byte destination)
        =>new PacketWriter(9).U8(0).U16(0x11).U8(source).U8(destination).U32(0).Bytes();
    public static byte[] Bag(IReadOnlyList<LocalBagWeaponView> weapons)
    {
        if(weapons.Count>56 || weapons.Select(w=>w.Slot).Distinct().Count()!=weapons.Count
            || weapons.Any(w=>w.Slot is <9 or >64))throw new ProtocolException("Ordinary weapon bag capacity or slot mismatch");
        var writer=new PacketWriter(5+56*153).U8(0).U16(0).U16(checked((ushort)weapons.Count));
        foreach(var weapon in weapons.OrderBy(w=>w.Slot))writer.Raw(Row(weapon));
        return writer.Bytes();
    }
    public static byte[] OrdinaryBag(uint gold,uint coin,IReadOnlyList<LocalBagItemView> items,ushort expansion=0)
    {
        if(expansion is not (0 or 8 or 16 or 24) || items.Count>370 || items.Select(x=>x.Slot).Distinct().Count()!=items.Count || items.Any(x=>!BagPosition(x)))
            throw new ProtocolException("Ordinary inventory capacity or slot mismatch");
        var writer=new PacketWriter(5+(items.Count+2)*153).U8(0).U16(expansion).U16(checked((ushort)(items.Count+2)));
        // Native checkout reads gold as signed32; the durable uint32 balance remains unchanged.
        writer.Raw(WalletRow(0,0,Math.Min(gold,int.MaxValue))).Raw(WalletRow(1,1,coin));
        foreach(var item in items.OrderBy(x=>x.Slot))writer.Raw(ItemRow(item));return writer.Bytes();
    }
    // NOTI14 uses list/count/rows, unlike the complete NOTI13 replacement.
    // Values are absolute; pickup retries never increment the client's wallet.
    public static byte[] OrdinaryBagUpdate(uint? gold,IReadOnlyList<LocalBagItemView> items,uint? coin=null)
    {
        if(items.Count>370 || items.Select(x=>x.Slot).Distinct().Count()!=items.Count
            || items.Any(x=>!BagPosition(x)))
            throw new ProtocolException("Ordinary inventory update capacity or slot mismatch");
        var writer=new PacketWriter(3+(items.Count+(gold is null?0:1)+(coin is null?0:1))*153)
            .U8(0).U16(checked((ushort)(items.Count+(gold is null?0:1)+(coin is null?0:1))));
        if(gold is {} amount)writer.Raw(WalletRow(0,0,Math.Min(amount,int.MaxValue)));
        if(coin is {} coins)writer.Raw(WalletRow(1,1,coins));
        foreach(var item in items.OrderBy(x=>x.Slot))writer.Raw(ItemRow(item));return writer.Bytes();
    }
    // Native14 03418CE6..03418CF9 deletes only this slot when template is FFFFFFFF.
    // Keep unrelated inventory objects alive while projecting committed crafting changes.
    public static byte[] OrdinaryBagDelta(uint? gold,IReadOnlyList<LocalBagItemView> items,IReadOnlyList<ushort> clearedSlots,uint? coin=null)
    {
        if(clearedSlots.Count>370 || items.Count>370-clearedSlots.Count
            || clearedSlots.Distinct().Count()!=clearedSlots.Count
            || clearedSlots.Any(slot=>slot is not (>=3 and <=360 or >=363 and <=374))
            || items.Any(item=>clearedSlots.Contains(item.Slot)))
            throw new ProtocolException("Ordinary inventory delta capacity or slot mismatch");
        byte[] updates=OrdinaryBagUpdate(gold,items,coin);
        var body=new byte[updates.Length+clearedSlots.Count*153];updates.CopyTo(body,0);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),checked((ushort)(items.Count+clearedSlots.Count+(gold is null?0:1)+(coin is null?0:1))));
        int offset=updates.Length;
        foreach(ushort slot in clearedSlots.Order())
        {
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(offset),slot);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset+2),uint.MaxValue);offset+=153;
        }
        return body;
    }
    public static byte[] Cargo(byte list,ushort capacity,IReadOnlyList<LocalBagItemView> items,uint gold=0)
    {
        if(list==2 && gold!=0 || gold>int.MaxValue || list is not (2 or 12) || capacity>(list==2?264:256) || items.Count>capacity
            || items.Any(x=>x.Slot>=capacity) || items.Select(x=>x.Slot).Distinct().Count()!=items.Count)
            throw new ProtocolException("Cargo capacity or slot mismatch");
        var writer=new PacketWriter(9+items.Count*153).U8(list).U16(capacity);
        if(list==12)writer.U32(gold);writer.U16(checked((ushort)items.Count));
        foreach(var item in items.OrderBy(x=>x.Slot))writer.Raw(ItemRow(item));return list==2?writer.U8(0).Bytes():writer.Bytes();
    }
    public static byte[] OrdinaryWorn(LocalBagItemView? weapon)
    {
        if(weapon is null)return Worn(null);
        if(!weapon.Equipment || weapon.Slot!=12)throw new ProtocolException("Ordinary weapon update requires native slot12");
        return new PacketWriter(156).U8(3).U16(1).Raw(ItemRow(weapon)).Bytes();
    }
    public static byte[] OrdinaryWornSet(IReadOnlyList<LocalBagItemView> items,bool compactMedal=false)
    {
        var slots=compactMedal&&items.All(row=>row.Slot!=24)?CompactWearSlots:OrdinaryWearSlots;
        if(items.Count>slots.Length || items.Select(row=>row.Slot).Distinct().Count()!=items.Count
            || items.Any(row=>!row.Equipment || !slots.Contains(row.Slot)))
            throw new ProtocolException("Ordinary worn update requires distinct native equipment slots");
        var w=new PacketWriter(3+slots.Length*153).U8(3).U16(checked((ushort)slots.Length));
        foreach(ushort slot in slots)
        {
            if(items.SingleOrDefault(row=>row.Slot==slot) is {} item)w.Raw(ItemRow(item));
            else {var empty=new byte[153];BinaryPrimitives.WriteUInt16LittleEndian(empty,slot);
                BinaryPrimitives.WriteUInt32LittleEndian(empty.AsSpan(2),uint.MaxValue);w.Raw(empty);}
        }
        return w.Bytes();
    }
    public static byte[] OrdinaryWornUpdate(ushort slot,LocalBagItemView? item)
    {
        if(!OrdinaryWearSlots.Contains(slot) || item is not null && (!item.Equipment || item.Slot!=slot))
            throw new ProtocolException("Ordinary worn update requires a matching native equipment slot");
        var writer=new PacketWriter(156).U8(3).U16(1);
        if(item is not null)return writer.Raw(ItemRow(item)).Bytes();
        var empty=new byte[153];BinaryPrimitives.WriteUInt16LittleEndian(empty,slot);
        BinaryPrimitives.WriteUInt32LittleEndian(empty.AsSpan(2),uint.MaxValue);
        return writer.Raw(empty).Bytes();
    }
    public static byte[] ItemRow(LocalBagItemView item)=>LocalEquipmentSelectionPackets.NativeRow(item);

    public static byte[] ItemPrefix(LocalBagItemView item)
    {
        if(item.TemplateId is 0 or uint.MaxValue || item.CountOrQuality==0 || item.Raw119.Length!=119
            || item.Equipment && item.CountOrQuality>=999999999)throw new ProtocolException("Invalid ordinary inventory row");
        var row=(byte[])item.Raw119.Clone();BinaryPrimitives.WriteUInt16LittleEndian(row,item.Slot);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(2),item.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(6),item.CountOrQuality);
        if(item.Equipment)
        {
            row[10]=item.Reinforcement;BinaryPrimitives.WriteUInt16LittleEndian(row.AsSpan(11),item.Durability);
            row[13]=item.Binding;row[19]=item.AmplificationType;
            BinaryPrimitives.WriteUInt16LittleEndian(row.AsSpan(20),item.AmplificationValue);row[0x57]=item.Forge;
        }
        return row;
    }
    private static byte[] WalletRow(ushort slot,uint template,uint amount)
    {var row=new byte[153];BinaryPrimitives.WriteUInt16LittleEndian(row,slot);BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(2),template);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(6),amount);return row;}
    public static byte[] Worn(LocalBagWeaponView? weapon)
    {
        var writer=new PacketWriter(156).U8(3).U16(1);
        if(weapon is not null)
        {
            if(weapon.Slot!=12)throw new ProtocolException("Ordinary weapon update requires native slot12");
            return writer.Raw(Row(weapon)).Bytes();
        }
        var empty=new byte[153];BinaryPrimitives.WriteUInt16LittleEndian(empty,12);
        BinaryPrimitives.WriteUInt32LittleEndian(empty.AsSpan(2),uint.MaxValue);
        return writer.Raw(empty).Bytes();
    }
    private static byte[] Row(LocalBagWeaponView weapon)
    {
        if(weapon.TemplateId is 0 or uint.MaxValue || weapon.QualitySeed is 0 or >=999_999_999 || weapon.Raw119.Length!=119)
            throw new ProtocolException("Invalid ordinary weapon row");
        var row=(byte[])weapon.Raw119.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(row,weapon.Slot);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(2),weapon.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(6),weapon.QualitySeed);
        BinaryPrimitives.WriteUInt16LittleEndian(row.AsSpan(11),weapon.Durability);
        return LocalEquipmentSelectionPackets.NativeCore(row,weapon.SelectionAbilities,weapon.FusionSource,weapon.Inherited,
            completedTrades:weapon.CompletedTrades);
    }
}
