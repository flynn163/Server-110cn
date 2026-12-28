namespace Serve100.Protocol;

public sealed record LocalGuildDirectoryRow(uint Id,string Name,string Master,ushort Members,uint Mark,string Promotion="",uint Tags=0,byte RecruitmentMode=0,byte GuildClass=0,byte GuildLevel=1);
public sealed record LocalGuildDirectoryCharacter(uint Guild,string Name);

public static partial class LocalGuildPackets
{
    public static byte[] DirectoryDetail(LocalGuildDirectoryRow guild,uint created,ushort capacity)
    {
        var w=new PacketWriter().U8(1).U32(guild.Id);
        Text(w,guild.Name,256).U16(guild.Members);Text(w,guild.Master,256).U32(0);
        var tags=Enumerable.Range(0,7).Where(bit=>(guild.Tags&(1u<<bit))!=0).Select(bit=>(byte)bit).ToArray();
        w.U8((byte)tags.Length).Raw(tags).Raw(LocalGuildServicesPackets.Notice(guild.Promotion)).U8(guild.RecruitmentMode).U32(guild.Tags).U32(0).U32(created).U32(capacity).U32(0).U8(guild.GuildClass).U8(guild.GuildLevel);
        return w.Bytes();
    }

    public static byte[] Directory(uint total,byte page,IReadOnlyList<LocalGuildDirectoryRow> guilds,
        IReadOnlyList<LocalGuildDirectoryCharacter>? accountMembers)
    {
        var w=new PacketWriter().U8(1);
        if(accountMembers is null)w.U32(total).U8(page);
        w.U8(checked((byte)guilds.Count));
        foreach(var guild in guilds)
        {
            // The list and details share the same saved recruitment fields.
            w.U32(guild.Id).U8(guild.RecruitmentMode).U32(guild.Tags).U16(guild.Members).U32(guild.Mark);
            Text(w,guild.Name,256);Text(w,guild.Master,256).Raw(LocalGuildServicesPackets.Notice(guild.Promotion));
            if(accountMembers is null)w.U32(0);
            w.U8(guild.GuildClass).U8(guild.GuildLevel); // Same reform class and level as N70.
        }
        if(accountMembers is not null)
        {
            w.U8(checked((byte)accountMembers.Count));
            foreach(var member in accountMembers)Text(w.U32(member.Guild).U8(1),member.Name,256);
        }
        return w.Bytes();
    }

    public static IEnumerable<(ushort Opcode,byte[] Body)> MemberGradePages(LocalGuildView guild)
    {
        Validate(guild);
        const int rowsPerPage=128;
        for(int offset=0;offset<guild.Members.Count;offset+=rowsPerPage)
        {
            int count=Math.Min(rowsPerPage,guild.Members.Count-offset);
            var w=new PacketWriter().U8(1).U32(guild.Id);
            if(offset==0)w.U16(checked((ushort)guild.Members.Count));
            w.U16(checked((ushort)count));
            for(int i=offset;i<offset+count;i++)
            {
                var member=guild.Members[i];
                Text(w.U8(1),member.Name,50).U8(member.Grade).U8(0).U8(0);
            }
            yield return (offset==0?(ushort)1447:(ushort)1448,w.Bytes());
        }
    }
}
