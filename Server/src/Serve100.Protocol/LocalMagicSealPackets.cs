using System.Buffers.Binary;

namespace Serve100.Protocol;

public readonly record struct LocalMagicSealRequest(ushort EquipmentSlot,ushort ScrollSlot);
public readonly record struct LocalMagicSealChangeRequest(ushort EquipmentSlot,byte OptionIndex);
public readonly record struct LocalMagicSealOptionView(byte Id,byte FirstRatio,byte SecondRatio);

/// <summary>Matched100 command393 and the random-option portion of inventory119.</summary>
public static class LocalMagicSealPackets
{
    // Native03B2CF28..03B2CF61 writes command393 followed by exactly two U16 values.
    public static LocalMagicSealRequest ReadUnseal(ReadOnlySpan<byte> body)
    {
        if(body.Length!=4)throw new ProtocolException("Magic-seal request requires equipment and scroll slots");
        return new(BinaryPrimitives.ReadUInt16LittleEndian(body),BinaryPrimitives.ReadUInt16LittleEndian(body[2..]));
    }

    // 110CN C429 live body, padded to the 16-byte cipher block:
    // U16 equipment slot, U16 0, U8 0, U8 zero-based option index.
    // A one-option item and the last stored option send index 0.
    // Selecting an earlier option sends 1 or 2 in the sixth byte; those bytes are not padding.
    public static LocalMagicSealChangeRequest ReadChange(ReadOnlySpan<byte> body)
    {
        if(body.Length!=6)throw new ProtocolException("Magic-seal change requires the equipment slot and the option index");
        if(BinaryPrimitives.ReadUInt16LittleEndian(body[2..])!=0 || body[4]!=0)
            throw new ProtocolException("Magic-seal change reserved field must be zero");
        return new(BinaryPrimitives.ReadUInt16LittleEndian(body),body[5]);
    }

    // Native032D5130 reads count, three parallel option arrays, seed and changed index.
    // The two values are percentages, not the item's level or a final attribute value.
    public static byte[] UnsealedCore(ReadOnlySpan<byte> core,IReadOnlyList<LocalMagicSealOptionView> options,byte seed)
    {
        if(core.Length!=119 || options.Count is <1 or >3 || options.Any(o=>o.Id==0 || o.FirstRatio>100 || o.SecondRatio>100)
            || options.Select(o=>o.Id).Distinct().Count()!=options.Count)
            throw new ProtocolException("Magic-seal result requires one to three distinct bounded options");
        // An existing option/change payload is not a sealed source. Do not silently overwrite it.
        if(core.Slice(0x47,16).IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Magic-seal source already contains option state");
        var result=core.ToArray();result[0x47]=checked((byte)options.Count);
        for(int i=0;i<options.Count;i++)
        {
            result[0x48+i]=options[i].Id;result[0x4B+i]=options[i].FirstRatio;result[0x4E+i]=options[i].SecondRatio;
        }
        result[0x51]=seed;result[0x52]=byte.MaxValue;
        return result;
    }
}
