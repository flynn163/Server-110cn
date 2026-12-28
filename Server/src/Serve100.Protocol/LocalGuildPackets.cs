using System.Text;

namespace Serve100.Protocol;

public sealed record LocalGuildRequest(ushort Opcode,string? Name=null,uint Argument=0,byte SearchMode=0,byte Page=0);
public sealed record LocalGuildMemberView(uint Id,string Name,byte Job,byte GrowType,ushort Level,byte Grade,byte Channel=255)
{
    public string Memo {get;init;}="";
    public uint WeeklyContribution {get;init;}
    public uint TotalContribution {get;init;}
}
// Native100 reads these three legacy row values into a discarded scratch
// record. Their old-version time/state semantics are not asserted here.
public sealed record LocalGuildContentView(byte Id,uint State04,byte State08,uint State0C);
public sealed record LocalGuildReformView(uint Class,uint Level,ulong Experience,uint TodayGuildExperience=0,uint PublicFunds=0,uint GuildCrystal=0,byte Mode=0);
public sealed record LocalGuildHallNpcRow(uint Id,byte Level,long UpgradeEndsAt);
public sealed record LocalGuildView(uint Id,string Name,uint Mark,IReadOnlyList<LocalGuildMemberView> Members)
{
    public string Promotion {get;init;}="";
    public uint Tags {get;init;}
    public byte RecruitmentMode {get;init;}
    public string Notice {get;init;}="";
    public string MasterName {get;init;}="";
    public uint Created {get;init;}
    // The retained old-fund slot is read and discarded by native100. Its
    // legacy fund meaning comes from the explicitly supported86 rules.
    public uint LegacyFund {get;init;}
    public IReadOnlyList<LocalGuildContentView> Contents {get;init;}=[];
    public LocalGuildReformView? Reform {get;init;}
}
public static partial class LocalGuildPackets
{
    private static readonly Encoding Encoding=CreateEncoding();
    private static Encoding CreateEncoding()
    {System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return System.Text.Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);}
    public static LocalGuildRequest Read(ushort opcode,ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);string? name=null;uint argument=0;byte mode=0,page=0;
        switch(opcode)
        {
            case 67:case 158:case 339:case 1446:case 1447:case 1761:break;
            case 68:case 140:argument=r.U32();break;
            case 156:case 737:
                var bytes=r.Block(64);
                try{name=Encoding.GetString(bytes);}catch(DecoderFallbackException){throw new ProtocolException("Invalid guild name encoding");}
                if(name.Any(char.IsControl)||name.Contains('\uFFFD'))throw new ProtocolException("Invalid guild name characters");
                if(opcode==737)argument=r.U32();
                break;
            case 1445:
                mode=r.U8();
                if(mode==2){argument=r.U32();page=r.U8();}
                else if(mode is 0 or 1)
                {
                    try{name=Encoding.GetString(r.Block(60));}catch(DecoderFallbackException){throw new ProtocolException("Invalid guild search encoding");}
                    if(name.Any(char.IsControl)||name.Contains('\uFFFD'))throw new ProtocolException("Invalid guild search characters");
                }
                else throw new ProtocolException("Invalid guild search mode");
                break;
            default:throw new ProtocolException("Unsupported native guild command");
        }
        r.End();return new(opcode,name,argument,mode,page);
    }
    public static byte[] Accepted()=>[1];
    public static byte[] Rejected(ushort error=0)=>new PacketWriter(3).U8(0).U16(error).Bytes();
    private static PacketWriter Text(PacketWriter w,string value,int capacity)
    {
        byte[] b;
        try{b=Encoding.GetBytes(value);}catch(EncoderFallbackException){throw new ProtocolException("Guild text cannot be encoded");}
        if(b.Length>=capacity||value.Any(char.IsControl))throw new ProtocolException("Guild text exceeds native reader capacity");
        return w.Block(b);
    }
    private static void Validate(LocalGuildView guild)
    {
        if(guild.Id is 0 or uint.MaxValue||guild.Mark is 0 or >15||guild.Members.Count is <1 or >1000
            ||guild.Members.Select(m=>m.Id).Distinct().Count()!=guild.Members.Count
            ||guild.Contents.Count>byte.MaxValue||guild.Contents.Select(c=>c.Id).Distinct().Count()!=guild.Contents.Count
            ||guild.Reform is { } reform&&(reform.Class>4||reform.Level is <1 or >10))
            throw new ProtocolException("Guild projection requires a complete supported member page");
    }
    public static byte[] Created(LocalGuildView guild)
    {Validate(guild);return Text(new PacketWriter().U32(guild.Id),guild.Name,50).Bytes();}
    public static byte[] Info(LocalGuildView guild,byte grade,bool client110=false)
    {
        Validate(guild);var w=Text(new PacketWriter(),guild.Name,50).U8(grade==1?(byte)1:(byte)0).U8(0).U16((ushort)guild.Members.Count).U8(0);
        w.Raw(LocalGuildServicesPackets.Notice(guild.Notice)).U8(0).U8(0).U8(0).U32(guild.Mark).U32(guild.LegacyFund);
        Text(w,"",1024);Text(w,"",17).U16(0).Raw(LocalGuildServicesPackets.Notice(guild.Promotion));
        // Native342ABD1 reads six 28-byte grade rows, including the unused row0.
        string[] names=["","会长","副会长","高级会员","普通会员","新进会员"];
        for(int i=0;i<6;i++)
        {
            byte[] name=Encoding.GetBytes(names[i]);
            w.U32(GradePermissions((byte)i)).Raw(name).Raw(new byte[24-name.Length]);
        }
        w.U8((byte)guild.Contents.Count);
        foreach(var content in guild.Contents)w.U8(content.Id).U32(content.State04).U8(content.State08).U32(content.State0C);
        // Native 110CN N70 (0x4006c5a..0x4006d07) consumes 23B (5xU32+U8+U16), 5B shorter than 100-cap's 28B.
        if(client110)
            w.U32(0).U8(0).U32(0).U32(0).U32(0).U32(0).U16(0);
        else
            w.U32(0).U8(0).U32(0).U8(0).U32(0).U32(0).U32(0).U32(0).U16(0);
        w.U8(0).U8(0).U32(guild.Tags).U8(guild.RecruitmentMode).U32(guild.Created);
        // Native100342AFF3..342B039 always consumes this 29-byte block.
        // E07450 looks up reform experience by class and class-local level.
        // Debug format07E53280 independently names today's experience,
        // public funds and guild crystal in this same fixed order.
        var state=guild.Reform;
        return w.U32(state?.Class??0).U32(state?.Level??0).U64(state?.Experience??0)
            .U32(state?.TodayGuildExperience??0).U32(state?.PublicFunds??0).U32(state?.GuildCrystal??0).U8(state?.Mode??0).Bytes();
    }
    public static byte[] EmptyAllMembers()=>new PacketWriter().U8(1).U32(0).Block([]).U16(0).U16(0).U32(0).Bytes();
    public static byte[] Hall(IReadOnlyList<LocalGuildHallNpcRow> rows)
    {
        if(rows.Count!=8)throw new ProtocolException("Guild hall requires eight NPC rows");
        // N1819 reads a fixed 128-byte snapshot with no header or row count.
        var writer=new PacketWriter(128);
        uint expectedId=400001060;
        foreach(var row in rows.OrderBy(row=>row.Id))
        {
            if(row.Id!=expectedId++||row.Level<1||row.Level>(row.Id<=400001063?5:4)
                ||row.UpgradeEndsAt is <0 or >int.MaxValue)
                throw new ProtocolException("Guild hall NPC does not match the native roster or field bounds");
            writer.U32(row.Id).U32(row.Level).U32((uint)row.UpgradeEndsAt).U32(0);
        }
        return writer.Bytes();
    }
    public static byte[] Members(LocalGuildView guild,bool all)
    {
        Validate(guild);var w=new PacketWriter().U8(1).U32(guild.Id);
        Text(w,guild.Name,31).U16((ushort)guild.Members.Count).U16((ushort)guild.Members.Count);
        foreach(var m in guild.Members)
        {
            w.U32(m.Id);Text(w,m.Name,31);Text(w,m.Memo,21).U16(m.Level).U8(m.Job).U8(m.GrowType)
                .U8(1).U8(0).U8(m.Channel).U8(1).U8(0).U8(m.Grade).U32(0).U32(m.Id).U8(1);
            Text(w,"",31).U8(1).U8(1).U8(0).U8(0).U32(m.WeeklyContribution).U32(0).U32(m.TotalContribution).U8(0).U8(0);
        }
        if(all)w.U32(0);return w.Bytes();
    }
}
