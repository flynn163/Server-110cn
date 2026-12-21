using System.Text;

namespace Serve100.Protocol;

public readonly record struct LocalAradMemberDto(uint Server,uint Character,uint Mercenary);
public sealed record LocalAradCombatDto(int Region,int Dungeon,int Mode,int Difficulty,int LimitedGrade,LocalAradMemberDto[] Members);
public sealed record LocalAradUnitView(byte Server,uint Character,uint Mercenary,string Name,byte Grade,byte Job,byte Grow,
    uint Level,uint Experience,uint Power,uint RewardLevel,uint ReadyAt);
public sealed record LocalAradRegionView(int Id,int Normal,int Hard,byte[] Attributes,int King=0);
public static class LocalAradRuntimePackets
{
    // 110CN inserts King at wire difficulty 2 and shifts Limited (每日限定地下城) to wire difficulty 3;
    // internal catalog/combat rules keep 0=Normal, 1=Hard, 2=Limited, 3=King.
    public static LocalAradCombatDto Start(ReadOnlySpan<byte> body,bool client110=false)
    {
        var r=new PacketReader(Payload(body,68,8));
        int region=r.I32(),dungeon=r.I32(),mode=r.I32(),difficulty=r.I32(),grade=r.I32();
        if(client110)difficulty=difficulty switch {2=>3,3=>2,_=>difficulty};
        var members=new LocalAradMemberDto[4];
        for(int i=0;i<members.Length;i++)members[i]=new(r.U32(),r.U32(),r.U32());
        return new(region,dungeon,mode,difficulty,grade,members);
    }
    public static uint Value(ushort opcode,ReadOnlySpan<byte> body)
    {
        if(opcode==1800)
        {
            if(body.Length is not (1 or 8))
                throw new ProtocolException("Invalid Arad command length or padding");
            return body[0];
        }
        if(opcode is not (1794 or 1876))throw new ProtocolException("Unknown Arad scalar request");
        var r=new PacketReader(Payload(body,4,16));return r.U32();
    }
    private static ReadOnlySpan<byte> Payload(ReadOnlySpan<byte> body,int used,int block)
    {
        if(body.Length!=used&&(body.Length!=(used+block-1)/block*block||body[used..].IndexOfAnyExcept((byte)0)>=0))
            throw new ProtocolException("Invalid Arad command length or padding");
        return body[..used];
    }
    public static byte[] Units(IEnumerable<LocalAradUnitView> members,uint mode,bool client110=false)
    {
        var rows=members.ToArray();
        if(mode>1)throw new ProtocolException("Invalid Arad roster mode");
        var writer=new PacketWriter().U32(mode).U32(checked((uint)rows.Length));
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding=Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
        byte characterGrade=client110?(byte)5:(byte)4;
        foreach(var unit in rows)
        {
            byte[] name=encoding.GetBytes(unit.Name);
            if(name.Length>29||unit.Level is <1 or >50||unit.RewardLevel>unit.Level||unit.Server==0
                ||(unit.Character!=0?unit.Grade!=characterGrade||unit.Mercenary!=0:unit.Grade>=characterGrade||unit.Mercenary==0))
                throw new ProtocolException("Invalid Arad unit");
            writer.U8(unit.Server).U32(unit.Character).U32(unit.Mercenary).Raw(name).Raw(new byte[30-name.Length]).U32(unit.Grade)
                .U8(unit.Job).U8(unit.Grow).U32(unit.Level).U32(unit.Experience).U32(unit.Power).U32(0).U32(unit.RewardLevel).U32(unit.ReadyAt);
        }
        return writer.Bytes();
    }
    public static byte[] Regions(int limited,uint clears,int normal,int hard,IReadOnlyList<LocalAradRegionView> rows,int? king=null)
    {
        var w=new PacketWriter().I32(limited).U32(clears).I32(normal).I32(hard);
        if(king.HasValue)w.I32(king.Value);
        w.U32((uint)rows.Count);
        foreach(var row in rows)
        {
            if(row.Attributes.Length!=3)throw new ProtocolException("Arad region requires three attributes");
            w.I32(row.Id).I32(row.Normal).I32(row.Hard);
            if(king.HasValue)w.I32(row.King);
            w.Raw(row.Attributes);
        }
        return w.Bytes();
    }
    public static byte[] End(bool record,uint seconds,uint tokens,uint balance,uint bonus)=>
        new PacketWriter().U8(1).U8(record?(byte)1:(byte)0).U8(0).U32(seconds).U32(tokens).U32(balance).U32(bonus).Bytes();
}
