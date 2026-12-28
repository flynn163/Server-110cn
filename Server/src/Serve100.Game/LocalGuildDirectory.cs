using System.Collections.Immutable;
using System.Numerics;

namespace Serve100.Game;

public sealed record LocalGuildSearch(byte Mode,string Text,uint Tags,byte Page)
{
    public const int PageSize=30;
    public bool Valid=>Mode switch
    {
        0 or 1=>Tags==0&&Page==0&&Text.Length<=30&&!Text.Any(char.IsControl),
        2=>Text.Length==0&&(Tags&~0x7fu)==0&&BitOperations.PopCount(Tags)<=3,
        _=>false
    };
}
public sealed record LocalGuildDirectoryEntry(uint Id,string Name,string Master,ushort MemberCount,uint Mark,string Promotion="",uint Tags=0,byte RecruitmentMode=0);
public sealed record LocalGuildDirectoryMember(uint Guild,string Name);
public sealed record LocalGuildDirectoryDetail(LocalGuildDirectoryEntry Guild,uint Created,ushort Capacity);
public sealed record LocalGuildDirectoryPage(uint Total,byte Page,ImmutableArray<LocalGuildDirectoryEntry> Guilds,
    ImmutableArray<LocalGuildDirectoryMember> Characters);
// Whole-directory consumers must not truncate the live set at a client search page.
public interface ILocalGuildIdIndex
{
    ValueTask<IReadOnlySet<uint>> ReadExistingGuildIdsAsync(LocalAccountSnapshot expected,CancellationToken token);
}

public interface ILocalGuildPanelStore:ILocalGuildStore,ILocalGuildApplicationStore
{
    // Null search returns only the selected account's character memberships.
    ValueTask<LocalGuildDirectoryPage> ReadGuildDirectoryAsync(LocalAccountSnapshot expected,LocalGuildSearch? search,CancellationToken token);
    ValueTask<LocalGuildDirectoryDetail?> FindGuildDetailAsync(LocalAccountSnapshot expected,string name,CancellationToken token);
}
