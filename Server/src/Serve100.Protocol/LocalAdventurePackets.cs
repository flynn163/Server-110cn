using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

public sealed record LocalAdventureMemberView(byte Job,byte Branch,byte Level,byte Awakening,uint Mastery,string Name,uint Token=0);
public sealed record LocalAdventureGroupView(byte Id,byte Count,bool Complete);
public sealed record LocalAccountFlagView(uint FlagItemId,byte UpgradeLevel,uint Gem0ItemId,uint Gem1ItemId,uint Gem2ItemId,uint Gem3ItemId)
{
    public static LocalAccountFlagView Default110 {get;}=new(100380070u,0,90004u,90008u,90016u,90024u);
}
public static partial class LocalAdventurePackets
{
    public const ushort ProfileRequest=1395,CheckName=1436,CreateName=1430,Candidates=1468,Register=1469,Remove=1470;
    public const ushort AccountFlagUpgradeOpcode=2101;
    public const ushort NameNotice=1363,ProfileNotice=1331,ProgressNotice=1337;
    public const int InfoBlob110Bytes=0x20C4;
    public const int InfoBlob110LoginStreakOffset=0x14;
    public const int InfoBlob110CharacterCountOffset=0x44;
    public const int InfoBlob110PointsOffset=0x48;
    public const int InfoBlob110PurchasesOffset=0x70;
    public const int InfoBlob110CapsuleChargeOffset=0x2080;
    public const int InfoBlob110CapsulePreviewOffset=0x208C;
    public const int InfoBlob110AccountFlagOffset=0x209C;
    public const int CollectionBlob110Bytes=0x157C;
    public const int CollectionBlob110GroupsOffset=0x1450;
    private static readonly Encoding Text=CreateEncoding();
    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    }
    public static string ReadName(ReadOnlySpan<byte> body)=>ReadNameBody(body,1);
    public static string ReadName(ushort opcode,ReadOnlySpan<byte> body)=>ReadNameBody(body,opcode switch
    {
        CheckName=>8, CreateName=>16, _=>throw new ProtocolException("Unknown adventure name request")
    });
    private static string ReadNameBody(ReadOnlySpan<byte> body,int alignment)
    {
        var reader=new PacketReader(body);
        var bytes=reader.Block(16);
        EndRequest(ref reader,4+bytes.Length,alignment);
        try {return Text.GetString(bytes);}
        catch(DecoderFallbackException){throw new ProtocolException("Invalid adventure name encoding");}
    }
    // Native 110CN C1395 (0x142a8a5b9): U16(actor) + U32(mode) = 6B (100-cap uses 2B).
    public static (ushort Target,uint Mode) ReadProfileRequest(ReadOnlySpan<byte> body,bool isClient110=false)
    {
        var reader=new PacketReader(body);ushort target=reader.U16();uint mode=0;
        if(isClient110 && reader.Remaining>=4 && (body.Length==6 || body.Slice(2,4).IndexOfAnyExcept((byte)0)>=0))
        {
            var r6=new PacketReader(body);target=r6.U16();mode=r6.U32();EndRequest(ref r6,6,16);
        }
        else EndRequest(ref reader,2,16);
        if(target==0)throw new ProtocolException("Adventure profile requires an actor");
        return (target,mode);
    }
    public static ushort ReadTarget(ReadOnlySpan<byte> body,bool isClient110=false)=>ReadProfileRequest(body,isClient110).Target;
    public static (byte Job,byte Packed) ReadProfession(ReadOnlySpan<byte> body)
    {var reader=new PacketReader(body);var result=(reader.U8(),reader.U8());EndRequest(ref reader,2,16);return result;}
    public static (byte Tag,uint Token,byte Job,byte Packed) ReadRegistration(ReadOnlySpan<byte> body)
    {var reader=new PacketReader(body);var result=(reader.U8(),reader.U32(),reader.U8(),reader.U8());EndRequest(ref reader,7,8);return result;}

    private static void EndRequest(ref PacketReader reader,int used,int blockSize)
    {
        int tail=reader.Remaining;
        if(tail==0)return;
        if(tail!=(blockSize-used%blockSize)%blockSize||reader.Raw(tail).IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid adventure request padding");
    }
    public static byte[] AccountName(string? name)=>new PacketWriter().Block(Text.GetBytes(name??"")).U8(0).Bytes();
    // Native 110CN N1363 (0x143fe5a30): DSTR(name) + U8(0) + U8(forceRename=0).
    // When name is non-empty and forceRename==0, client applies the name and closes the 0x8a6 prompt.
    public static byte[] AccountName110(string? name,bool forceRename=false)=>new PacketWriter().Block(Text.GetBytes(name??"")).U8(0).U8(forceRename?(byte)1:(byte)0).Bytes();
    public static byte[] NameAccepted(string name)=>new PacketWriter().U8(1).Block(Text.GetBytes(name)).Bytes();
    public static byte[] Rejected(ushort error)=>new PacketWriter().U8(0).U16(error).Bytes();
    // Native 110CN ACK 1395 (0x142a80d20) & N1331 (0x142a88770):
    // mode=0: basic profile + clears collection tree; mode=1: basic profile preserving collection tree;
    // mode=2: character collection blob (0x157C = 100*52B MemberRow + 100*3B GroupRow) -> 0x142a89ea0.
    // infoBlob (base [rbp+0x120]):
    //   +0x0000 U32(level), +0x0008 U64(experience)
    //   +0x0014 U32(consecutiveLoginDays) -> [r13+0xf4] -> 0x1427abfb6
    //   +0x0044 U16(totalCharacterCount)  -> [r13+0x90] -> 0x1427abe68
    //   +0x0048 5*U64(shopPoints[0..4])
    //   +0x0070 1024*(U32 itemId + U32 count) shop purchase ledger
    //   +0x2080 U64(capsuleCharge), +0x208C U32(capsulePreview) -> [r13+0x12c/+0x130/+0x134]
    //   +0x209C 40B AccountFlag: U32(flagItemId)+U8(upgradeLv)+3B + 4*(U32(gemItemId)+4B) -> 0x1401e4730.
    public static byte[] Profile110(ushort actor,string? name,uint date,int level,ulong experience,
        IReadOnlyList<uint>? points=null,IReadOnlyDictionary<uint,uint>? purchases=null,
        LocalAccountFlagView? accountFlag=null,bool ack=true,ulong charge=0,uint preview=0,int mode=0,
        ushort characterCount=0,uint loginStreak=0)
    {
        var info=new byte[InfoBlob110Bytes];
        U32(info,0,checked((uint)Math.Max(level,1)));
        U64(info,8,experience);
        U32(info,InfoBlob110LoginStreakOffset,loginStreak);
        BinaryPrimitives.WriteUInt16LittleEndian(info.AsSpan(InfoBlob110CharacterCountOffset,2),characterCount);
        if(points is not null)
        {
            int count=Math.Min(points.Count,5);
            for(int i=0;i<count;i++)U64(info,InfoBlob110PointsOffset+i*8,points[i]);
        }
        if(purchases is not null)
        {
            int at=InfoBlob110PurchasesOffset;
            int written=0;
            foreach(var (item,count) in purchases.OrderBy(p=>p.Key))
            {
                if(written>=1024)break;
                U32(info,at,item);
                U32(info,at+4,count);
                at+=8;
                written++;
            }
        }
        U64(info,InfoBlob110CapsuleChargeOffset,charge);
        U32(info,InfoBlob110CapsulePreviewOffset,preview);
        var flag=accountFlag??LocalAccountFlagView.Default110;
        U32(info,InfoBlob110AccountFlagOffset,flag.FlagItemId);
        info[InfoBlob110AccountFlagOffset+4]=flag.UpgradeLevel;
        U32(info,InfoBlob110AccountFlagOffset+8,flag.Gem0ItemId);
        U32(info,InfoBlob110AccountFlagOffset+16,flag.Gem1ItemId);
        U32(info,InfoBlob110AccountFlagOffset+24,flag.Gem2ItemId);
        U32(info,InfoBlob110AccountFlagOffset+32,flag.Gem3ItemId);

        byte[] nameBytes=EncodeFixedText(name,16);
        var writer=new PacketWriter(InfoBlob110Bytes+64+nameBytes.Length);
        if(ack)writer.U8(1);
        return writer
            .I32(mode)
            .U16(actor)
            .U32(date==0?20260101u:date)
            .U8(0).U8(0).U8(0).U8(0)
            .Block(info)
            .Block(nameBytes)
            .U16(0)
            .I32(0).U16(0).U8(0)
            .Block([])
            .Bytes();
    }
    public static byte[] ProfileNotice110(ushort actor,string? name,uint date,int level,ulong experience,
        IReadOnlyList<uint>? points=null,IReadOnlyDictionary<uint,uint>? purchases=null,
        LocalAccountFlagView? accountFlag=null,ulong charge=0,uint preview=0,int mode=0,
        ushort characterCount=0,uint loginStreak=0)
        =>Profile110(actor,name,date,level,experience,points,purchases,accountFlag,ack:false,charge:charge,preview:preview,mode:mode,characterCount:characterCount,loginStreak:loginStreak);
    public static byte[] ProfileEmpty110(ushort actor)=>Profile110(actor,"",20260101u,1,0);

    // Native 110CN N1331/ACK1395 mode=2 (0x142a887b7 / 0x142a80d97 -> 0x142a89ea0):
    // [U8(1) if ack] + I32(2) + U16(actor) + Block(0x157C = 100*52B MemberRow + 100*3B GroupRow).
    // Note: 0x142a89f62 terminates the group loop on the first (Id==0 && Count==0) entry, so non-empty entries are packed first.
    // ACK1395 mode=2 (0x142a80d97 -> 0x142a89ea0 + 0x141245160 -> UI 0x1b8) 需在 Block(0x157C) 后附带与 N2176/N2177 相同的成就载荷。
    public static byte[] ProfileCollection110(ushort actor,byte tag,
        IReadOnlyList<LocalAdventureMemberView> members,IReadOnlyList<LocalAdventureGroupView> groups,bool ack=false,
        ReadOnlySpan<byte> trailingData=default)
    {
        var raw=new byte[CollectionBlob110Bytes];
        int memberCount=Math.Min(members.Count,100);
        for(int i=0;i<memberCount;i++)
            MemberRow(members[i],tag).CopyTo(raw,i*52);
        int groupIndex=0;
        foreach(var group in groups.OrderBy(g=>g.Id))
        {
            if(groupIndex>=100)break;
            if(group.Id==0&&group.Count==0)continue;
            int at=CollectionBlob110GroupsOffset+groupIndex*3;
            raw[at]=group.Id;
            raw[at+1]=group.Count;
            raw[at+2]=group.Complete?(byte)1:(byte)0;
            groupIndex++;
        }
        var writer=new PacketWriter(CollectionBlob110Bytes+16+trailingData.Length);
        if(ack)writer.U8(1);
        writer.I32(2).U16(actor).Block(raw);
        if(!trailingData.IsEmpty)writer.Raw(trailingData);
        return writer.Bytes();
    }

    // Native 110CN ACK 1469 (0x142a80ea0): U8(1) + Block(52B MemberRow) — omits 100-cap's 7B group prefix.
    public static byte[] Registered110(byte tag,LocalAdventureMemberView member)=>
        new PacketWriter(60).U8(1).Block(MemberRow(member,tag)).Bytes();

    // Native 110CN C2101 (0x1401e45d0 / 0x1401e4660, Cast5 bs=8B):
    // 21B logical payload = 13B opaque stack header + I32(opType: 0=advance, 1=upgrade) + I32(slot: 0..3=gem, 4=flag).
    public static (int OperationType,int Slot) ReadAccountFlagUpgrade110(ReadOnlySpan<byte> body)
    {
        if(body.Length<21||body.Length>24)
            throw new ProtocolException($"Invalid 110CN C2101 account flag upgrade length: {body.Length}");
        if(body.Length>21&&body[21..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid 110CN C2101 padding bytes");
        int opType=BinaryPrimitives.ReadInt32LittleEndian(body.Slice(13,4));
        int slot=BinaryPrimitives.ReadInt32LittleEndian(body.Slice(17,4));
        return (opType,slot);
    }

    // Native 110CN ACK 2101 (0x1401de3b0):
    // Outer U8(1) + 13B raw = I32(error: 0=ok) + I32(opType) + I32(slot) + U8(isSuccess).
    public static byte[] AccountFlagUpgradeAck110(int error,int operationType,int slot,bool succeeded)
        =>new PacketWriter(14)
            .U8(1)
            .I32(error)
            .I32(operationType)
            .I32(slot)
            .U8(succeeded?(byte)1:(byte)0)
            .Bytes();
    private static byte[] EncodeFixedText(string? value,int maxBytes)
    {
        if(string.IsNullOrEmpty(value)||maxBytes<=0)return [];
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var enc=Encoding.GetEncoding(936).GetEncoder();
        Span<byte> buf=stackalloc byte[maxBytes];
        enc.Convert(value,buf,true,out _,out int written,out _);
        return buf[..written].ToArray();
    }

    public static byte[] CandidateList(byte tag,IReadOnlyList<LocalAdventureMemberView> rows)
    {
        var writer=new PacketWriter().U8(1).U8(1).U8(tag).U8(checked((byte)rows.Count));
        foreach(var m in rows)
        {
            var row=new byte[52];U32(row,4,m.Mastery);U32(row,8,m.Level);U32(row,12,m.Token);
            WriteMemberName(row.AsSpan(20,30),m.Name);BinaryPrimitives.WriteUInt16LittleEndian(row.AsSpan(50),m.Awakening);
            writer.Raw(row);
        }
        return writer.Bytes();
    }

    private static byte[] MemberRow(LocalAdventureMemberView m,byte tag)
    {
        var row=new byte[52];row[0]=m.Job;row[1]=m.Branch;
        if(m.Name.Length!=0)
        {
            U32(row,4,m.Mastery);WriteMemberName(row.AsSpan(12,30),m.Name);row[42]=tag;
            BinaryPrimitives.WriteUInt16LittleEndian(row.AsSpan(44),m.Awakening);U32(row,48,m.Level);
        }
        return row;
    }
    private static void WriteMemberName(Span<byte> slot,string name)
    {
        // NUL terminates the fixed native string. Preserve complete encoded characters even for legacy long names.
        Text.GetEncoder().Convert(name,slot[..^1],true,out _,out _,out _);
    }
    public static byte[] Registered(byte tag,LocalAdventureGroupView group,LocalAdventureMemberView member)=>
        new PacketWriter().U8(1).U32(3).U8(group.Id).U8(group.Count).U8(group.Complete?(byte)1:(byte)0)
            .Block(MemberRow(member,tag)).Bytes();

    public static byte[] Profile(ushort actor,string name,uint date,int level,ulong experience,ulong charge,uint preview,
        IReadOnlyList<uint> points,IReadOnlyDictionary<uint,uint> purchases,byte tag,
        IReadOnlyList<LocalAdventureMemberView> members,IReadOnlyList<LocalAdventureGroupView> groups,bool ack)
    {
        if(members.Count>100||points.Count!=5||purchases.Count>256)throw new ProtocolException("Adventure profile exceeds native row limits");
        var raw=new byte[7524];
        U32(raw,0,checked((uint)level));U64(raw,8,experience);
        for(int i=0;i<members.Count;i++)MemberRow(members[i],tag).CopyTo(raw,72+i*52);
        for(int i=0;i<5;i++)U64(raw,5272+i*8,points[i]);
        int at=5312;
        foreach(var (item,count) in purchases.OrderBy(p=>p.Key)){U32(raw,at,item);U32(raw,at+4,count);at+=8;}
        for(byte i=0;i<20;i++)raw[7360+3*i]=i;
        foreach(var group in groups){raw[7361+3*group.Id]=group.Count;raw[7362+3*group.Id]=group.Complete?(byte)1:(byte)0;}
        U64(raw,7424,charge);U32(raw,7432,preview);
        var writer=new PacketWriter();if(ack)writer.U8(1);
        return writer.U16(actor).U32(date).U64(0).Block(raw).Block(Text.GetBytes(name)).Raw(new byte[9]).Bytes();
    }
    public static byte[] Progress(ushort actor,int level,ulong experience,ulong required,ulong charge,uint preview)
    {
        var raw=new byte[36];U32(raw,0,checked((uint)level));U64(raw,8,experience);U64(raw,16,required);
        U64(raw,24,charge);U32(raw,32,preview);
        return new PacketWriter().U16(actor).Block(raw).U32(0).Bytes();
    }
    private static void U32(byte[] value,int at,uint n)=>BinaryPrimitives.WriteUInt32LittleEndian(value.AsSpan(at),n);
    private static void U64(byte[] value,int at,ulong n)=>BinaryPrimitives.WriteUInt64LittleEndian(value.AsSpan(at),n);
}
