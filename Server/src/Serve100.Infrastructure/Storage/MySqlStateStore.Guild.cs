using System.Collections.Immutable;
using System.Data;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalGuildStore
{
    private LocalGuildDefinition? _guildDefinition;
    internal void BindGuildDefinition(LocalGuildDefinition definition)
    {
        if(_guildDefinition is not null&&_guildDefinition!=definition)throw new InvalidOperationException("Guild catalog is already frozen");
        _guildDefinition=definition;
    }
    public async ValueTask<LocalGuildSnapshot?> ReadGuildAsync(LocalAccountSnapshot expected,CancellationToken token)
    {
        try
        {
            await using var db=await _factory.OpenAsync(token);
            await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            var current=await RequireGuildAccountAsync(db,tx,expected,token);
            return await ReadGuildCoreAsync(db,tx,current.Selected!,token);
        }
        catch(MySqlException e){token.ThrowIfCancellationRequested();throw new LocalEntryPersistenceException("GuildRead",e);}
    }
    private async Task<LocalAccountSnapshot> RequireGuildAccountAsync(MySqlConnection db,MySqlTransaction tx,
        LocalAccountSnapshot expected,CancellationToken token)
    {
        var current=await ReadLocalSnapshot(db,tx,token,expected.Account);FenceAssets(current,expected);
        if(current.Selected is null||!LocalAssetsRules.SameAccountFacts(current with{EmptyRosterProbe=expected.EmptyRosterProbe,
            LastSceneTransition=expected.LastSceneTransition},expected))throw new LocalEntryLeaseException();
        return current;
    }
    public async ValueTask<bool> GuildNameAvailableAsync(LocalAccountSnapshot expected,string name,CancellationToken token)
    {
        if(!LocalGuildRules.ValidName(name))return false;
        try
        {
            await using var db=await _factory.OpenAsync(token);
            await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            var current=await RequireGuildAccountAsync(db,tx,expected,token);
            if(await ReadGuildCoreAsync(db,tx,current.Selected!,token) is not null)return false;
            return !await GuildNameTakenAsync(db,tx,name,token);
        }
        catch(MySqlException e){token.ThrowIfCancellationRequested();throw new LocalEntryPersistenceException("GuildNameRead",e);}
    }
    private static async Task<bool> GuildNameTakenAsync(MySqlConnection db,MySqlTransaction tx,string name,CancellationToken token)
    {
        using var command=new MySqlCommand("SELECT EXISTS(SELECT 1 FROM local_guilds WHERE name_key=@key)",db,tx);
        command.Parameters.AddWithValue("@key",StrictUtf8.GetBytes(LocalEntryRules.NameKey(name)));
        return Convert.ToInt64(await command.ExecuteScalarAsync(token))!=0;
    }
    public async ValueTask<IPreparedLocalGuildWrite> PrepareGuildCreateAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        string name,LocalGuildDefinition definition,CancellationToken token)
    {
        if(_guildDefinition!=definition)throw new InvalidDataException("Guild cost differs from the frozen startup resource");
        MySqlWriteTransaction? write=null;IPreparedLocalAssetsWrite? assetsWrite=null;
        try
        {
            // All guild mutations take account, character, then the one durable
            // global guild row; the asset core reuses this exact transaction.
            write=await BeginLocalAccountWriteAsync(token,expected.Account);
            await LockAssetCharactersAsync(write,expected.Selected?.Id??throw new LocalEntryLeaseException(),null,token);
            using var sequence=LocalCommand(write,"SELECT high_water FROM local_guild_state WHERE singleton=1 FOR UPDATE");
            object? scalar=await sequence.ExecuteScalarAsync(token);
            if(scalar is not long high||high<0||high>=uint.MaxValue-1L)throw new InvalidDataException("Guild sequence is absent or exhausted");
            var current=await RequireGuildAccountAsync(write.Connection,write.Transaction,expected,token);
            if(await ReadGuildCoreAsync(write.Connection,write.Transaction,current.Selected!,token) is not null)
                throw new InvalidDataException("Character already belongs to a guild");
            if(await GuildNameTakenAsync(write.Connection,write.Transaction,name,token))throw new LocalEntryNameTakenException();
            uint id=checked((uint)(high+1));var plan=LocalGuildRules.Create(current,before,name,definition,id);
            await ClearGuildApplicationsAsync(write,current.Selected!.Id,token);
            using(var insert=LocalCommand(write,"INSERT INTO local_guilds(id,name,name_key,master_id,mark,created) VALUES(@id,@name,@key,@master,1,@created)"))
            {
                insert.Parameters.AddWithValue("@id",(long)id);insert.Parameters.AddWithValue("@name",name);
                insert.Parameters.AddWithValue("@key",StrictUtf8.GetBytes(LocalEntryRules.NameKey(name)));
                insert.Parameters.AddWithValue("@master",(long)current.Selected!.Id);
                insert.Parameters.AddWithValue("@created",DateTimeOffset.UtcNow.ToUnixTimeSeconds());await RequireLocalWriteAsync(insert,token);
            }
            using(var member=LocalCommand(write,"INSERT INTO local_guild_members(character_id,guild_id,grade) VALUES(@character,@guild,1)"))
            {
                member.Parameters.AddWithValue("@character",(long)current.Selected!.Id);member.Parameters.AddWithValue("@guild",(long)id);
                await RequireLocalWriteAsync(member,token);
            }
            using(var advance=LocalCommand(write,"UPDATE local_guild_state SET high_water=@next WHERE singleton=1 AND high_water=@before"))
            {advance.Parameters.AddWithValue("@next",(long)id);advance.Parameters.AddWithValue("@before",high);await RequireLocalWriteAsync(advance,token);}
            assetsWrite=await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,sharedWrite:write,guildCreate:plan);
            var guild=await ReadGuildCoreAsync(write.Connection,write.Transaction,assetsWrite.ProposedAccount.Selected!,token)
                ??throw new InvalidDataException("Created guild was not read back");
            return new GuildWrite(assetsWrite,guild);
        }
        catch(Exception e)
        {
            if(assetsWrite is not null)assetsWrite.Dispose();else DisposeFailedLocalWrite(write,e);
            token.ThrowIfCancellationRequested();
            if(e is MySqlException)throw new LocalEntryPersistenceException("GuildPrepare",e);throw;
        }
    }
    private async Task<LocalGuildSnapshot?> ReadGuildCoreAsync(MySqlConnection db,MySqlTransaction tx,LocalCharacter character,CancellationToken token)
    {
        uint id,mark,created;string name;byte grade;ushort master;
        using(var command=new MySqlCommand("SELECT g.id,g.name,g.mark,m.grade,g.master_id,g.created FROM local_guild_members m JOIN local_guilds g ON g.id=m.guild_id WHERE m.character_id=@character",db,tx))
        {
            command.Parameters.AddWithValue("@character",(long)character.Id);await using var rows=await command.ExecuteReaderAsync(token);
            if(!await rows.ReadAsync(token))
            {if(character.Gameplay.Guild is not null)throw new InvalidDataException("Guild profile has no durable membership");return null;}
            id=checked((uint)rows.GetInt64(0));name=rows.GetString(1);mark=checked((uint)rows.GetInt64(2));grade=checked((byte)rows.GetInt64(3));
            master=checked((ushort)rows.GetInt64(4));
            long createdRaw=rows.IsDBNull(5)?0L:rows.GetInt64(5);
            created=createdRaw is >0 and <=uint.MaxValue?(uint)createdRaw:0u;
            if(await rows.ReadAsync(token))throw new InvalidDataException("Guild membership is not unique");
        }
        if(character.Gameplay.Guild!=new LocalGuildMembership(id,name,grade,mark))throw new InvalidDataException("Guild index differs from the character membership projection");
        var progress=await ReadGuildProgressCoreAsync(db,tx,id,token);
        var members=ImmutableArray.CreateBuilder<LocalGuildMember>();
        using(var command=new MySqlCommand("SELECT c.id,c.name,c.job,c.level,m.grade,c.gameplay_json FROM local_guild_members m JOIN local_entry_characters c ON c.id=m.character_id WHERE m.guild_id=@guild ORDER BY c.id LIMIT 1001",db,tx))
        {
            command.Parameters.AddWithValue("@guild",(long)id);await using var rows=await command.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))
            {
                var gameplay=JsonSerializer.Deserialize<LocalGameplayProfile>(rows.GetFieldValue<byte[]>(5))??throw new InvalidDataException("Guild member gameplay is absent");
                byte memberGrade=checked((byte)rows.GetInt64(4));
                if(gameplay.Guild!=new LocalGuildMembership(id,name,memberGrade,mark))throw new InvalidDataException("Guild member projection differs from its global index");
                members.Add(new(checked((ushort)rows.GetInt64(0)),rows.GetString(1),checked((byte)rows.GetInt64(2)),gameplay.Progression.GrowType,checked((byte)rows.GetInt64(3)),memberGrade));
            }
        }
        if(members.Count<1||members.Count>progress.MemberCapacity)throw new InvalidDataException("Guild member count exceeds its purchased capacity");
        if(members.Count(m=>m.Grade==1)!=1||!members.Any(m=>m.Id==master&&m.Grade==1))
            throw new InvalidDataException("Guild master index differs from its unique master membership");
        var services=await ReadGuildServicesCoreAsync(db,tx,id,token);
        if(services.Memos.Keys.Any(key=>!members.Any(m=>m.Id==key)))throw new InvalidDataException("Guild service memo has no current member owner");
        var hall=_guildGrowthDefinition is {} definition&&!definition.HallNpcs.IsDefaultOrEmpty
            ?LocalGuildGrowthRules.Hall(progress,definition,DateTimeOffset.UtcNow):null;
        return LocalGuildServicesRules.Project(new(id,name,mark,members.ToImmutable()){Progress=progress,Hall=hall,Created=created},services);
    }
    private sealed class GuildWrite(IPreparedLocalAssetsWrite inner,LocalGuildSnapshot guild):IPreparedLocalGuildWrite
    {
        public LocalGuildSnapshot Guild=>guild;
        public LocalAccountSnapshot ProposedAccount=>inner.ProposedAccount;
        public LocalAssetsSnapshot ProposedAssets=>inner.ProposedAssets;
        public LocalBattlePassGameplayProgress? BattlePassProgress=>inner.BattlePassProgress;
        public void Commit()=>inner.Commit();
        public void Dispose()=>inner.Dispose();
    }
}
