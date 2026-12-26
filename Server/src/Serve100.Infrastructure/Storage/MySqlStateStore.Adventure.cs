using System.Text;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalAdventureStore,ILocalAdventureLoginStore,ILocalAdventureWeeklyDungeonConfigStore,ILocalAradDailyStore
{
    private LocalAdventureEconomyCatalog? _adventureEconomy;
    public void BindAdventureEconomy(LocalAdventureEconomyCatalog catalog)
    {
        var prior=Interlocked.CompareExchange(ref _adventureEconomy,catalog,null);
        if(prior!=null&&!ReferenceEquals(prior,catalog))throw new InvalidOperationException("Adventure economy catalog is already bound");
    }
    private static LocalAdventureState ReadAdventureState(byte[] bytes)
    {
        if(bytes.Length is <2 or >65536)throw new InvalidDataException("Invalid saved adventure account size");
        var state=JsonSerializer.Deserialize<LocalAdventureState>(bytes)??throw new InvalidDataException("Missing adventure state");
        if(state.Arad==null || state.Arad.Claim is {} claim&&(claim.Day<=0||claim.Day>DateOnly.MaxValue.DayNumber||claim.Owner==Guid.Empty||
            claim.Epoch<=0||claim.Character==0||claim.Position<0||claim.Award==0) ||
            (state.Name==null)!=(state.CreatedDate==0) || state.Name!=null&&!LocalAdventureRules.ValidName(state.Name) ||
            state.LastLoginDay<0 || state.LastLoginDay>DateOnly.MaxValue.DayNumber || (state.LastLoginDay==0)!=(state.ConsecutiveLoginDays==0) ||
            state.Representatives==null||state.Representatives.Count>100||state.Representatives.Values.Any(id=>id==0))
            throw new InvalidDataException("Invalid saved adventure account");
        LocalAccountStoryRules.Validate(state);
        if(state.SummerStage2023 is {} stage)LocalMidsummer2021Rules.ValidateState(stage);
        LocalStormWrathWeeklyRules.Validate(state.StormWrathWeek);
        if(state.WeeklyDungeonConfig is {} weeklyCfg && !LocalAdventureWeeklyDungeonConfigRules.IsValid(weeklyCfg))
            throw new InvalidDataException("Invalid saved weekly dungeon config");
        return state;
    }

    public async Task<bool> AdventureNameAvailableAsync(LocalAccountSnapshot account,string name,CancellationToken token)
    {
        await using var db=await _factory.OpenAsync(token);
        using var command=db.CreateCommand();
        command.CommandText="""
            SELECT NOT EXISTS(SELECT 1 FROM local_account_adventure WHERE name_key=@key AND account<>@account)
            FROM local_entry_accounts WHERE account=@account AND owner=@owner AND epoch=@epoch
            """;
        command.Parameters.AddWithValue("@key",Encoding.UTF8.GetBytes(LocalEntryRules.NameKey(name)));
        command.Parameters.AddWithValue("@account",account.Account);
        command.Parameters.AddWithValue("@owner",OwnerBytes(account.OwnerGuid));
        command.Parameters.AddWithValue("@epoch",account.Epoch);
        var result=await command.ExecuteScalarAsync(token)??throw new LocalEntryLeaseException();
        return Convert.ToInt32(result)!=0;
    }

    // The caller holds the parent account row lock and has fenced the owner's current snapshot.
    private static async Task SaveAdventureAsync(MySqlWriteTransaction write,string account,LocalAdventureState state,CancellationToken token)
    {
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(state);
        if(bytes.Length>65536)throw new InvalidDataException("Adventure account exceeds its saved state budget");
        using var read=LocalCommand(write,"SELECT 1 FROM local_account_adventure WHERE account=@account");
        read.Parameters.AddWithValue("@account",account);
        bool exists=await read.ExecuteScalarAsync(token)!=null;
        // A conflicting name belongs to a different account. Never use an upsert on this table's two unique keys.
        using var command=LocalCommand(write,exists?
            "UPDATE local_account_adventure SET name_key=@key,state_json=@state WHERE account=@account":
            "INSERT INTO local_account_adventure(account,name_key,state_json) VALUES(@account,@key,@state)");
        command.Parameters.AddWithValue("@account",account);
        command.Parameters.AddWithValue("@key",state.Name==null?(object)DBNull.Value:Encoding.UTF8.GetBytes(LocalEntryRules.NameKey(state.Name)));
        command.Parameters.AddWithValue("@state",bytes);
        try {await RequireLocalWriteAsync(command,token);}
        catch(MySqlException error) when(error.Number==1062){throw new LocalEntryNameTakenException();}
    }

    public ValueTask<IPreparedLocalEntryWrite> PrepareAradDailyAsync(LocalAccountSnapshot account,LocalAradDailyCommand command,
        LocalAradDailyPlan plan,CancellationToken token)
        =>PrepareLocalWriteAsync(async write=>
        {
            var actual=await ReadLocalSnapshot(write.Connection,write.Transaction,token,account.Account,false);
            Fence(actual,account);
            if(actual.Selected?.Revision!=account.Selected?.Revision||LocalAradDailyRules.Plan(actual,command) is not {} confirmed||
                !confirmed.State.Same(plan.State)||confirmed.Award!=plan.Award)throw new LocalEntryLeaseException();
            await SaveAdventureAsync(write,account.Account,confirmed.State,token);
            return account with {Adventure=confirmed.State};
        },token,account.Account);

    public ValueTask<IPreparedLocalEntryWrite> PrepareLoginStreakAsync(LocalAccountSnapshot account,DateTimeOffset now,CancellationToken token)
        =>PrepareLocalWriteAsync(async write=>
        {
            var actual=await ReadLocalSnapshot(write.Connection,write.Transaction,token,account.Account,false);
            Fence(actual,account);
            var next=actual.Adventure.WithLoginObserved(now);
            if(ReferenceEquals(next,actual.Adventure))return account with {Adventure=next};
            await SaveAdventureAsync(write,account.Account,next,token);
            return account with {Adventure=next};
        },token,account.Account);

    public ValueTask<IPreparedLocalEntryWrite> PrepareWeeklyDungeonConfigAsync(LocalAccountSnapshot account,System.Collections.Immutable.ImmutableArray<byte> columns,CancellationToken token)
        =>PrepareLocalWriteAsync(async write=>
        {
            var actual=await ReadLocalSnapshot(write.Connection,write.Transaction,token,account.Account,false);
            Fence(actual,account);
            if(!LocalAdventureWeeklyDungeonConfigRules.IsValid(columns))
                throw new InvalidDataException("Invalid weekly dungeon config");
            var next=actual.Adventure with {WeeklyDungeonConfig=columns};
            await SaveAdventureAsync(write,account.Account,next,token);
            return account with {Adventure=next};
        },token,account.Account);

    public ValueTask<IPreparedLocalEntryWrite> PrepareChallengeSelectionAsync(LocalAccountSnapshot account,ushort category,
        LocalAdventureDirectory directory,CancellationToken token)
        =>PrepareLocalWriteAsync(async write=>
        {
            var actual=await ReadLocalSnapshot(write.Connection,write.Transaction,token,account.Account,false);
            Fence(actual,account);
            if(actual.Phase!=LocalEntryPhase.TownReady||actual.Selected==null||actual.Adventure.Name==null||
                !directory.UnlockedCategories(actual.Adventure.Level,actual.MaxLevelCharacterCount).Contains(category))throw new LocalEntryLeaseException();
            var next=actual.Adventure with {SelectedChallengeCategory=category};
            await SaveAdventureAsync(write,account.Account,next,token);
            return account with {Adventure=next};
        },token,account.Account);

    public ValueTask<IPreparedLocalEntryWrite> PrepareAdventureAsync(LocalAccountSnapshot account,LocalAdventureState next,
        LocalAdventureCandidate? candidate,LocalAdventureDirectory directory,CancellationToken token,ushort? removeProfession=null)
        =>PrepareLocalWriteAsync(async write=>
        {
            var actual=LocalRosterLayoutRules.Align(await ReadLocalSnapshot(write.Connection,write.Transaction,token,account.Account,false),account.Characters);
            Fence(actual,account);
            if(!actual.Adventure.SameEconomy(next))throw new InvalidDataException("Adventure registration cannot change the wallet");
            if(removeProfession is {} removed)
            {
                if(actual.Phase!=LocalEntryPhase.TownReady||actual.Selected==null||actual.Adventure.Name==null||candidate!=null||
                    !directory.Groups.ContainsKey(removed)||!actual.Adventure.Representatives.ContainsKey(removed)||
                    !(actual.Adventure with {Representatives=actual.Adventure.Representatives.Remove(removed)}).Same(next))
                    throw new InvalidDataException("Invalid adventure representative removal");
            }
            else if(candidate is null)
            {
                if(actual.Adventure.Name!=null||!LocalAdventureRules.ValidName(next.Name)||next.CreatedDate==0||
                    !(actual.Adventure with {Name=next.Name,CreatedDate=next.CreatedDate}).Same(next))
                    throw new InvalidDataException("Invalid initial adventure name transition");
            }
            else
            {
                var member=actual.Characters.SingleOrDefault(c=>c.Id==candidate.Character);
                if(actual.Phase!=LocalEntryPhase.TownReady||actual.Selected==null)
                    throw new LocalEntryLeaseException();
                if(member==null||directory.Profession(member) is not {} key||directory.Candidate(member,candidate.Token)!=candidate||
                    !(actual.Adventure with {Representatives=actual.Adventure.Representatives.SetItem(key,member.Id)}).Same(next))
                    throw new LocalAdventureCandidateChangedException();
            }
            await SaveAdventureAsync(write,account.Account,next,token);
            return account with {Adventure=next};
        },token,account.Account);
}
