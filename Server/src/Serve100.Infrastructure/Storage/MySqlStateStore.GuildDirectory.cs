using System.Collections.Immutable;
using System.Data;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalGuildPanelStore,ILocalGuildIdIndex
{
    public async ValueTask<IReadOnlySet<uint>> ReadExistingGuildIdsAsync(LocalAccountSnapshot expected,CancellationToken token)
    {
        try
        {
            await using var db=await _factory.OpenAsync(token);
            await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            await RequireGuildAccountAsync(db,tx,expected,token);
            using var query=new MySqlCommand("SELECT id FROM local_guilds",db,tx);
            await using var rows=await query.ExecuteReaderAsync(token);
            var ids=new HashSet<uint>();
            while(await rows.ReadAsync(token))ids.Add(checked((uint)rows.GetInt64(0)));
            return ids;
        }
        catch(MySqlException error){token.ThrowIfCancellationRequested();throw new LocalEntryPersistenceException("GuildIdRead",error);}
    }

    private const string GuildTagsSql="COALESCE(JSON_VALUE(CONVERT(p.state_json USING utf8mb4),'$.Recruitment.Tags' RETURNING UNSIGNED),0)";
    private const string GuildDirectoryFields="""
        g.id,g.name,master.name,g.mark,
        (SELECT COUNT(*) FROM local_guild_members all_members WHERE all_members.guild_id=g.id),
        COALESCE(JSON_VALUE(CONVERT(p.state_json USING utf8mb4),'$.Recruitment.Promotion'),''),
        """+GuildTagsSql+",COALESCE(JSON_VALUE(CONVERT(p.state_json USING utf8mb4),'$.Recruitment.Mode' RETURNING UNSIGNED),0)";
    private const string GuildDirectoryFrom=" FROM local_guilds g JOIN local_entry_characters master ON master.id=g.master_id LEFT JOIN local_guild_progress p ON p.guild_id=g.id ";

    public async ValueTask<LocalGuildDirectoryDetail?> FindGuildDetailAsync(LocalAccountSnapshot expected,string name,CancellationToken token)
    {
        try
        {
            await using var db=await _factory.OpenAsync(token);
            await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            await RequireGuildAccountAsync(db,tx,expected,token);
            using var query=new MySqlCommand("SELECT "+GuildDirectoryFields+",g.created"+GuildDirectoryFrom+" WHERE g.name_key=@key",db,tx);
            query.Parameters.AddWithValue("@key",StrictUtf8.GetBytes(LocalEntryRules.NameKey(name)));
            LocalGuildDirectoryEntry guild;uint created;
            await using(var row=await query.ExecuteReaderAsync(token))
            {
                if(!await row.ReadAsync(token))return null;
                guild=DirectoryEntry(row);created=checked((uint)row.GetInt64(8));
            }
            var progress=await ReadGuildProgressCoreAsync(db,tx,guild.Id,token);
            return new(guild,created,progress.MemberCapacity);
        }
        catch(MySqlException error){token.ThrowIfCancellationRequested();throw new LocalEntryPersistenceException("GuildDetailRead",error);}
    }

    public async ValueTask<LocalGuildDirectoryPage> ReadGuildDirectoryAsync(LocalAccountSnapshot expected,LocalGuildSearch? search,CancellationToken token)
    {
        try
        {
            await using var db=await _factory.OpenAsync(token);
            await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            var account=await RequireGuildAccountAsync(db,tx,expected,token);
            if(search is null)return await ReadAccountGuildDirectoryAsync(db,tx,account,token);
            if(!search.Valid)throw new InvalidDataException("Invalid guild search");
            string where=search.Mode switch
            {
                0=>" WHERE LOCATE(LOWER(@query),LOWER(g.name))>0",
                1=>" WHERE LOCATE(LOWER(@query),LOWER(master.name))>0",
                _=>" WHERE ("+GuildTagsSql+" & @tags)=@tags"
            };
            using var query=new MySqlCommand("SELECT COUNT(*)"+GuildDirectoryFrom+where,db,tx);
            query.Parameters.AddWithValue("@query",search.Text);query.Parameters.AddWithValue("@tags",(long)search.Tags);
            uint total=checked((uint)Convert.ToInt64(await query.ExecuteScalarAsync(token)));
            query.CommandText="SELECT "+GuildDirectoryFields+GuildDirectoryFrom+where+" ORDER BY g.id LIMIT @limit OFFSET @offset";
            query.Parameters.AddWithValue("@limit",LocalGuildSearch.PageSize);
            query.Parameters.AddWithValue("@offset",search.Page*LocalGuildSearch.PageSize);
            var page=ImmutableArray.CreateBuilder<LocalGuildDirectoryEntry>();
            await using var rows=await query.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))page.Add(DirectoryEntry(rows));
            return new(total,search.Page,page.ToImmutable(),[]);
        }
        catch(MySqlException error){token.ThrowIfCancellationRequested();throw new LocalEntryPersistenceException("GuildDirectoryRead",error);}
    }

    private static async Task<LocalGuildDirectoryPage> ReadAccountGuildDirectoryAsync(MySqlConnection db,MySqlTransaction tx,
        LocalAccountSnapshot account,CancellationToken token)
    {
        using var query=new MySqlCommand("SELECT "+GuildDirectoryFields+",ch.id,m.grade"+GuildDirectoryFrom+"""
             JOIN local_guild_members m ON m.guild_id=g.id
             JOIN local_entry_characters ch ON ch.id=m.character_id
             WHERE ch.account=@account ORDER BY ch.storage_slot,ch.id
            """,db,tx);
        query.Parameters.AddWithValue("@account",account.Account);
        var guilds=new Dictionary<uint,LocalGuildDirectoryEntry>();
        var members=ImmutableArray.CreateBuilder<LocalGuildDirectoryMember>();
        var expected=account.Characters.Where(c=>c.Gameplay.Guild is not null).ToDictionary(c=>c.Id);
        await using(var rows=await query.ExecuteReaderAsync(token))
        while(await rows.ReadAsync(token))
        {
            var guild=DirectoryEntry(rows);
            ushort character=checked((ushort)rows.GetInt64(8));byte grade=checked((byte)rows.GetInt64(9));
            if(!expected.Remove(character,out var member)||member.Gameplay.Guild!=new LocalGuildMembership(guild.Id,guild.Name,grade,guild.Mark))
                throw new InvalidDataException("Account guild directory differs from character membership");
            guilds.TryAdd(guild.Id,guild);members.Add(new(guild.Id,member.Name));
        }
        if(expected.Count!=0)throw new InvalidDataException("Account guild directory is missing a character membership");
        using var pending=new MySqlCommand("SELECT "+GuildDirectoryFields+GuildDirectoryFrom+
            " JOIN local_guild_applications a ON a.guild_id=g.id JOIN local_entry_characters ch ON ch.id=a.character_id WHERE ch.account=@account",db,tx);
        pending.Parameters.AddWithValue("@account",account.Account);
        await using(var row=await pending.ExecuteReaderAsync(token))
            while(await row.ReadAsync(token)){var guild=DirectoryEntry(row);guilds.TryAdd(guild.Id,guild);}
        return new((uint)guilds.Count,0,guilds.Values.OrderBy(g=>g.Id).ToImmutableArray(),members.ToImmutable());
    }

    private static LocalGuildDirectoryEntry DirectoryEntry(MySqlDataReader row)
    {
        byte mode=checked((byte)row.GetInt64(7));
        if(mode is not (LocalGuildRecruitment.ApprovalRequired or LocalGuildRecruitment.FreeJoin))
            throw new InvalidDataException("Invalid guild recruitment mode");
        return new(checked((uint)row.GetInt64(0)),row.GetString(1),row.GetString(2),
            checked((ushort)row.GetInt64(4)),checked((uint)row.GetInt64(3)),row.GetString(5),checked((uint)row.GetInt64(6)),mode);
    }
}
