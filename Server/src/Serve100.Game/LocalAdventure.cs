using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed partial record LocalAccountSnapshot
{
    public LocalAdventureState Adventure {get;init;}=LocalAdventureState.Empty;
}

public sealed partial record LocalAdventureState
{
    public static LocalAdventureState Empty {get;}=new();
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalMidsummer2021State? SummerStage2023 {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableDictionary<Guid,LocalStage2023Operation>? SummerStage2023Operations {get;init;}
    public string? Name {get;init;}
    public uint CreatedDate {get;init;}
    public int LastLoginDay {get;init;}
    public uint ConsecutiveLoginDays {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<byte>? WeeklyDungeonConfig {get;init;}
    public ImmutableDictionary<ushort,ushort> Representatives {get;init;}=ImmutableDictionary<ushort,ushort>.Empty;
    public LocalAdventureState WithLoginObserved(DateTimeOffset now)
    {
        int today=LocalAradDailyRules.Day(now);
        if(LastLoginDay==today)return this;
        uint streak=LastLoginDay==today-1?checked(ConsecutiveLoginDays+1):1u;
        return this with {LastLoginDay=today,ConsecutiveLoginDays=streak};
    }
    private bool SameSummerStageOperations(LocalAdventureState other)
    {
        var left=SummerStage2023Operations;
        var right=other.SummerStage2023Operations;
        return (left?.Count??0)==(right?.Count??0)
            &&(left is null||left.All(pair=>right?.TryGetValue(pair.Key,out var entry)==true&&entry==pair.Value));
    }

    private bool SameWeeklyDungeonConfig(LocalAdventureState other)
    {
        var left=WeeklyDungeonConfig;
        var right=other.WeeklyDungeonConfig;
        if(left is null && right is null)return true;
        if(left is null || right is null)return false;
        return !left.Value.IsDefault && !right.Value.IsDefault && left.Value.SequenceEqual(right.Value);
    }

    public bool Same(LocalAdventureState other)=>ReferenceEquals(this,other)||
        SummerStage2023==other.SummerStage2023 && SameSummerStageOperations(other) && Name==other.Name && CreatedDate==other.CreatedDate && LastLoginDay==other.LastLoginDay && ConsecutiveLoginDays==other.ConsecutiveLoginDays && SelectedChallengeCategory==other.SelectedChallengeCategory && Arad.Same(other.Arad) && SameEconomy(other) && SameStories(other) && SameAccountFlag(other) && SameWeeklyDungeonConfig(other) &&
        (StormWrathWeek is null?other.StormWrathWeek is null:StormWrathWeek.Same(other.StormWrathWeek)) &&
        Representatives.Count==other.Representatives.Count &&
        Representatives.All(pair=>other.Representatives.TryGetValue(pair.Key,out ushort id)&&id==pair.Value);
}

public sealed partial class LocalAdventureDirectory(ImmutableDictionary<ushort,byte> groups,ILocalProgressionCatalog? progression=null)
{
    public static LocalAdventureDirectory Empty {get;}=new(ImmutableDictionary<ushort,byte>.Empty);
    public ImmutableDictionary<ushort,byte> Groups {get;}=groups;
    public byte GroupSize(byte group)=>checked((byte)Groups.Values.Count(value=>value==group));
    public ushort? Profession(byte job,byte packed)
    {
        int branch=packed&15;
        if((packed>>4) is <2 or >3 || job>16)return null;
        if(job is 9 or 10)
        {
            if(branch!=0)return null;
            branch=1;
        }
        ushort key=(ushort)(job<<8|branch);
        return Groups.ContainsKey(key)?key:null;
    }
    public ushort? Profession(LocalCharacter character)=>character.Level is >=90 and <=110?
        Profession(character.Job,character.Gameplay.Progression.GrowType):null;
    public uint MasteryLevel(LocalCharacter character)
    {
        var state=character.Gameplay.Progression;
        return (progression?.ExperiencePresentation??state.ExperiencePresentation)?.Project(character.Level,state.Experience).MasteryLevel??0;
    }
    public LocalAdventureCandidate Candidate(LocalCharacter character,uint token)=>new(token,character.Id,character.Name,
        character.Level,character.Gameplay.Progression.GrowType,MasteryLevel(character));
}

public enum LocalAdventureOperation { CheckName,CreateName,Profile,Candidates,Register,Remove,SelectChallenge }
public sealed record LocalAdventureRequest(LocalAdventureOperation Operation,LocalAdventureDirectory Directory,
    string? Name=null,ushort Target=0,byte Job=0,byte Packed=0,byte GroupTag=0,uint Token=0):SessionCommand;
public sealed record LocalAdventureCandidate(uint Token,ushort Character,string Name,byte Level,byte Packed,uint Mastery);
public sealed class LocalAdventureCandidateChangedException : Exception;
public sealed record LocalAdventureSelection(Guid Owner,long Epoch,ushort Character,long Generation,string? CheckedName=null,
    ushort? Profession=null,ImmutableArray<LocalAdventureCandidate> Rows=default):IModuleState;
public sealed record LocalAdventureOutcome(ushort Error,LocalAccountSnapshot Account,LocalAdventureSelection? Selection=null,
    bool PublishAccount=false,ushort? Profession=null):IModuleOutcome
{
    public string Status=>Error==0?"Accepted":"Rejected";
    public ImmutableArray<IModuleState> StateChanges=>PublishAccount
        ?Selection is null?[Account]:[Account,Selection]
        :Selection is null?[]:[Selection];
}
public interface ILocalAdventureStore
{
    ValueTask<IPreparedLocalEntryWrite> PrepareChallengeSelectionAsync(LocalAccountSnapshot account,ushort category,
        LocalAdventureDirectory directory,CancellationToken token);
    Task<bool> AdventureNameAvailableAsync(LocalAccountSnapshot account,string name,CancellationToken token);
    ValueTask<IPreparedLocalEntryWrite> PrepareAdventureAsync(LocalAccountSnapshot account,LocalAdventureState next,
        LocalAdventureCandidate? candidate,LocalAdventureDirectory directory,CancellationToken token,ushort? removeProfession=null);
}
public interface ILocalAdventureLoginStore
{
    ValueTask<IPreparedLocalEntryWrite> PrepareLoginStreakAsync(LocalAccountSnapshot account,DateTimeOffset now,CancellationToken token);
}
public sealed record LocalAdventureLoginCommand(DateTimeOffset Now):SessionCommand;
public static class LocalAdventureLoginRules
{
    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalEntryStore store,LocalAdventureLoginCommand command,
        CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        CommandEffect Reply(ushort error)=>new("LocalAdventureLogin",new LocalAdventureOutcome(error,account));
        if(store is not ILocalAdventureLoginStore login)return Reply(0);
        var next=account.Adventure.WithLoginObserved(command.Now);
        if(ReferenceEquals(next,account.Adventure))return Reply(0);
        try
        {
            var write=await login.PrepareLoginStreakAsync(account,command.Now,token);
            var success=new CommandEffect("LocalAdventureLogin",new LocalAdventureOutcome(0,write.Proposed,PublishAccount:true));
            return new("LocalAdventureLogin",Prepared:new Prepared(write,success));
        }
        catch(LocalEntryPersistenceException){return Reply(3);}
    }

    private sealed class Prepared(IPreparedLocalEntryWrite write,CommandEffect success):IPreparedCommandEffect
    {
        public CommandEffect Success=>success;
        public CommandEffect? Commit(){write.Commit();return null;}
        public void Dispose()=>write.Dispose();
    }
}

public interface ILocalAdventureWeeklyDungeonConfigStore
{
    ValueTask<IPreparedLocalEntryWrite> PrepareWeeklyDungeonConfigAsync(
        LocalAccountSnapshot account,
        ImmutableArray<byte> columns,
        CancellationToken token);
}

public sealed record LocalAdventureWeeklyDungeonConfigCommand(ImmutableArray<byte> Columns):SessionCommand;

public static class LocalAdventureWeeklyDungeonConfigRules
{
    public const int ColumnCount=5;
    public const byte Unselected=0xFF;
    public const byte MaxKnownType=43;

    public static bool IsValidColumn(byte value)=>value==Unselected || value<=MaxKnownType;
    public static bool IsValid(ImmutableArray<byte> columns)
        =>!columns.IsDefault && columns.Length==ColumnCount && columns.All(IsValidColumn);

    public static async ValueTask<CommandEffect> ExecuteAsync(
        ILocalEntryStore store,
        LocalAdventureWeeklyDungeonConfigCommand command,
        CommandContext context,
        CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        CommandEffect Reply(ushort error)=>new("LocalAdventureWeeklyDungeonConfig",new LocalAdventureOutcome(error,account));
        if(!IsValid(command.Columns))return Reply(3);
        if(account.Adventure.WeeklyDungeonConfig is {IsDefault:false} existing && existing.SequenceEqual(command.Columns))
            return Reply(0);
        if(store is not ILocalAdventureWeeklyDungeonConfigStore configStore)
        {
            var nextAccount=account with {Adventure=account.Adventure with {WeeklyDungeonConfig=command.Columns}};
            return new("LocalAdventureWeeklyDungeonConfig",new LocalAdventureOutcome(0,nextAccount,PublishAccount:true));
        }
        try
        {
            var write=await configStore.PrepareWeeklyDungeonConfigAsync(account,command.Columns,token);
            var success=new CommandEffect("LocalAdventureWeeklyDungeonConfig",new LocalAdventureOutcome(0,write.Proposed,PublishAccount:true));
            return new("LocalAdventureWeeklyDungeonConfig",Prepared:new Prepared(write,success));
        }
        catch(LocalEntryPersistenceException){return Reply(3);}
    }

    private sealed class Prepared(IPreparedLocalEntryWrite write,CommandEffect success):IPreparedCommandEffect
    {
        public CommandEffect Success=>success;
        public CommandEffect? Commit(){write.Commit();return null;}
        public void Dispose()=>write.Dispose();
    }
}

public static class LocalAdventureRules
{
    public const byte CandidateGroup=1;
    public static bool ValidName(string? name)=>name is {Length:>0 and <=16} &&
        name.All(c=>char.IsAsciiLetterOrDigit(c)||c is >= '\u4e00' and <= '\u9fff');

    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalEntryStore store,LocalAdventureRequest request,
        CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        long generation=context.Snapshot.Get<LocalChannelState>()?.SelectionGeneration??0;
        var blank=new LocalAdventureSelection(account.OwnerGuid,account.Epoch,account.Selected?.Id??0,generation);
        var prior=context.Snapshot.Get<LocalAdventureSelection>();
        bool current=prior is not null&&prior.Owner==blank.Owner&&prior.Epoch==blank.Epoch&&prior.Character==blank.Character&&prior.Generation==generation;
        CommandEffect Reply(ushort error,LocalAdventureSelection? selection=null,ushort? key=null)=>
            new("LocalAdventure",new LocalAdventureOutcome(error,account,selection,Profession:key));
        if(store is not ILocalAdventureStore adventure)return Reply(3);
        await store.ValidateLocalOwnerAsync(account,token);
        if(request.Operation==LocalAdventureOperation.Profile)
            return Reply((ushort)(account.Selected?.Id==request.Target&&account.Adventure.Name!=null?0:3));
        bool town=account.Selected!=null && account.Phase==LocalEntryPhase.TownReady &&
            context.Snapshot.Get<LocalDungeonState>()?.Current(account)!=true && context.Snapshot.Get<LocalTownRecovery>()?.Current(account)!=true;
        LocalAdventureState next;
        LocalAdventureCandidate? chosen=null;
        ushort? profession=null;
        if(request.Operation==LocalAdventureOperation.SelectChallenge)
        {
            if(!town||account.Adventure.Name==null||!request.Directory.UnlockedCategories(account.Adventure.Level,account.MaxLevelCharacterCount).Contains(request.Target))
                return Reply(3);
            if(request.Target==account.Adventure.SelectedChallengeCategory)return Reply(0);
            try
            {
                var write=await adventure.PrepareChallengeSelectionAsync(account,request.Target,request.Directory,token);
                var success=new CommandEffect("LocalAdventure",new LocalAdventureOutcome(0,write.Proposed,PublishAccount:true));
                return new("LocalAdventure",Prepared:new Prepared(write,success));
            }
            catch(LocalEntryPersistenceException){return Reply(3);}
        }
        if(request.Operation is LocalAdventureOperation.CheckName or LocalAdventureOperation.CreateName)
        {
            if(!town&&!LocalEntryRules.CanManageRoster(account))return Reply(3,blank);
            if(!ValidName(request.Name))return Reply(159,blank);
            if(request.Operation==LocalAdventureOperation.CreateName&&(!current||prior!.CheckedName!=request.Name))return Reply(3,blank);
            if(account.Adventure.Name is {} existing && existing!=request.Name)return Reply(3,blank);
            if(request.Operation==LocalAdventureOperation.CheckName)
                return await adventure.AdventureNameAvailableAsync(account,request.Name!,token)?
                    Reply(0,blank with {CheckedName=request.Name}):Reply(20,blank);
            if(account.Adventure.Name!=null)return Reply(0,blank);
            var date=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
            next=account.Adventure with {Name=request.Name,CreatedDate=(uint)(date.Year*10000+date.Month*100+date.Day)};
        }
        else
        {
            if(!town)return Reply(19,blank);
            profession=request.Directory.Profession(request.Job,request.Packed);
            if(profession is null||account.Adventure.Name==null)return Reply(3,blank);
            if(request.Operation==LocalAdventureOperation.Candidates)
            {
                var rows=ImmutableArray.CreateBuilder<LocalAdventureCandidate>();
                var tokens=new HashSet<uint>();
                foreach(var member in account.Characters.Where(c=>request.Directory.Profession(c)==profession))
                {
                    uint id;
                    do {id=(uint)RandomNumberGenerator.GetInt32(1,int.MaxValue);} while(!tokens.Add(id));
                    rows.Add(request.Directory.Candidate(member,id));
                }
                return rows.Count==0?Reply(3,blank):Reply(0,blank with {Profession=profession,Rows=rows.ToImmutable()},profession);
            }
            if(request.Operation==LocalAdventureOperation.Remove)
            {
                if(request.Packed>>4!=2)return Reply(3,blank);
                next=account.Adventure with {Representatives=account.Adventure.Representatives.Remove(profession.Value)};
            }
            else
            {
                if(!current||prior!.Profession!=profession||prior.Rows.IsDefault||request.GroupTag!=CandidateGroup||request.Packed>>4!=2)
                    return Reply(3,blank);
                chosen=prior.Rows.SingleOrDefault(c=>c.Token==request.Token);
                if(chosen==null||!account.Characters.Any(c=>c.Id==chosen.Character&&request.Directory.Profession(c)==profession&&request.Directory.Candidate(c,chosen.Token)==chosen))
                    return Reply(3,blank);
                next=account.Adventure with {Representatives=account.Adventure.Representatives.SetItem(profession.Value,chosen.Character)};
            }
            if(next.Same(account.Adventure))return Reply(0,blank,profession);
        }
        try
        {
            var write=await adventure.PrepareAdventureAsync(account,next,chosen,request.Directory,token,request.Operation==LocalAdventureOperation.Remove?profession:null);
            var success=new CommandEffect("LocalAdventure",new LocalAdventureOutcome(0,write.Proposed,blank,true,profession));
            return new("LocalAdventure",Prepared:new Prepared(write,success));
        }
        catch(LocalAdventureCandidateChangedException){return Reply(3,blank);}
        catch(LocalEntryNameTakenException){return Reply(20,blank);}
        catch(LocalEntryPersistenceException){return Reply(3,blank);}
    }

    private sealed class Prepared(IPreparedLocalEntryWrite write,CommandEffect success):IPreparedCommandEffect
    {
        public CommandEffect Success=>success;
        public CommandEffect? Commit(){write.Commit();return null;}
        public void Dispose()=>write.Dispose();
    }
}
