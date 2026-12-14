using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public enum Client110DumplingMissionKind { Score, MakeDumpling, VerySatisfied, Serving, DailyScoreCompletion, Clean }
public sealed record Client110DumplingMission(int Index,int ResetType,Client110DumplingMissionKind Kind,int Goal,uint TemplateId,uint Count);
public sealed record Client110DumplingMissionCatalog(string Hash,ImmutableArray<Client110DumplingMission> Missions,
    ImmutableDictionary<uint,LocalItemTemplate> Templates);

public sealed partial record Client110DumplingHouseState
{
    public int DailyScore {get;init;}
    public long MissionDayPeriod {get;init;}
    public long MissionWeekPeriod {get;init;}
    public int MissionDailyServing {get;init;}
    public int MissionWeeklyServing {get;init;}
    public int MissionDailyVerySatisfied {get;init;}
    public int MissionWeeklyVerySatisfied {get;init;}
    public int MissionDailyMakeDumpling {get;init;}
    public int MissionWeeklyMakeDumpling {get;init;}
    public int MissionTotalMakeDumpling {get;init;}
    public int MissionDailyClean {get;init;}
    public int MissionWeeklyClean {get;init;}
    public int MissionTotalClean {get;init;}
    public int MissionWeeklyDailyScoreCompletions {get;init;}
    public int MissionTotalDailyScoreCompletions {get;init;}
    public long MissionClaimSequence {get;init;}
    public ImmutableHashSet<int> MissionClaimed {get;init;}=[];
}

public static class Client110DumplingHouseMissions
{
    // Reviewed original event4163 [mission] records. Startup validates the live PVF
    // against every record and loads only these actual reward templates.
    public static ImmutableArray<Client110DumplingMission> Original {get;}=
    [
        new(0,0,Client110DumplingMissionKind.Score,500,490034017,1),
        new(1,0,Client110DumplingMissionKind.MakeDumpling,1,490034029,1),
        new(2,0,Client110DumplingMissionKind.VerySatisfied,20,490034051,10),
        new(3,0,Client110DumplingMissionKind.Serving,30,490034051,10),
        new(4,1,Client110DumplingMissionKind.DailyScoreCompletion,4,490034018,1),
        new(5,1,Client110DumplingMissionKind.MakeDumpling,4,490034024,1),
        new(6,1,Client110DumplingMissionKind.VerySatisfied,80,490034051,20),
        new(7,1,Client110DumplingMissionKind.Serving,120,490034051,20),
        new(8,2,Client110DumplingMissionKind.MakeDumpling,3,490034051,50),
        new(9,2,Client110DumplingMissionKind.Clean,5,490034051,50),
        new(10,2,Client110DumplingMissionKind.Serving,188,490034051,50),
        new(11,2,Client110DumplingMissionKind.DailyScoreCompletion,8,490034051,50),
        new(12,2,Client110DumplingMissionKind.Score,8000,490034041,1),
        new(13,2,Client110DumplingMissionKind.VerySatisfied,250,490034035,1),
        new(14,2,Client110DumplingMissionKind.MakeDumpling,14,490034051,50),
        new(15,2,Client110DumplingMissionKind.Clean,30,490034051,50),
        new(16,2,Client110DumplingMissionKind.Score,10000,490034051,50),
        new(17,2,Client110DumplingMissionKind.Serving,600,490034051,50),
        new(18,2,Client110DumplingMissionKind.MakeDumpling,22,490034033,1),
        new(19,2,Client110DumplingMissionKind.VerySatisfied,500,490034051,50),
        new(20,2,Client110DumplingMissionKind.Clean,50,490034043,1),
        new(21,2,Client110DumplingMissionKind.Score,20000,490034042,1),
        new(22,2,Client110DumplingMissionKind.DailyScoreCompletion,30,490034034,1),
        new(23,2,Client110DumplingMissionKind.Serving,888,490034036,1),
        new(24,2,Client110DumplingMissionKind.VerySatisfied,888,490034014,1),
        new(25,2,Client110DumplingMissionKind.MakeDumpling,33,490034044,1),
        new(26,2,Client110DumplingMissionKind.Score,30000,490034049,1)
    ];

    public static Client110DumplingHouseState Normalize(Client110DumplingHouseState state,long utc)
    {
        var now=DateTimeOffset.FromUnixTimeSeconds(utc);
        long day=Client110AttendanceEventsRules.DayPeriod(now),week=Client110AttendanceEventsRules.ThursdayWeekPeriod(now);
        var claims=state.MissionClaimed??ImmutableHashSet<int>.Empty;
        if(claims.Any(i=>i<0||i>=27))throw new InvalidDataException("Invalid restaurant mission claims");
        if(state.MissionDayPeriod!=day)
            state=state with {MissionDayPeriod=day,DailyScore=0,MissionDailyServing=0,MissionDailyVerySatisfied=0,
                MissionDailyMakeDumpling=0,MissionDailyClean=0,MissionClaimed=claims.Except(Original.Where(m=>m.ResetType==0).Select(m=>m.Index))};
        else state=state with {MissionClaimed=claims};
        if(state.MissionWeekPeriod!=week)
            state=state with {MissionWeekPeriod=week,MissionWeeklyServing=0,MissionWeeklyVerySatisfied=0,
                MissionWeeklyMakeDumpling=0,MissionWeeklyClean=0,MissionWeeklyDailyScoreCompletions=0,
                MissionClaimed=state.MissionClaimed.Except(Original.Where(m=>m.ResetType==1).Select(m=>m.Index))};
        return state;
    }

    public static Client110DumplingHouseState RecordServing(Client110DumplingHouseState state,int score,bool verySatisfied,long utc)
    {
        if(score is not (0 or 5 or 10 or 15))throw new InvalidDataException("Restaurant serving score is outside the source table");
        state=Normalize(state,utc);int very=verySatisfied&&score==15?1:0;
        return state with {TotalScore=checked(state.TotalScore+score),DailyScore=checked(state.DailyScore+score),
            ServingCount=checked(state.ServingCount+1),VerySatisfiedCount=checked(state.VerySatisfiedCount+very),
            MissionDailyServing=checked(state.MissionDailyServing+1),MissionWeeklyServing=checked(state.MissionWeeklyServing+1),
            MissionDailyVerySatisfied=checked(state.MissionDailyVerySatisfied+very),MissionWeeklyVerySatisfied=checked(state.MissionWeeklyVerySatisfied+very)};
    }
    public static Client110DumplingHouseState RecordMakeDumpling(Client110DumplingHouseState state,long utc)
    {state=Normalize(state,utc);return state with {MissionDailyMakeDumpling=checked(state.MissionDailyMakeDumpling+1),
        MissionWeeklyMakeDumpling=checked(state.MissionWeeklyMakeDumpling+1),MissionTotalMakeDumpling=checked(state.MissionTotalMakeDumpling+1)};}
    public static Client110DumplingHouseState RecordClean(Client110DumplingHouseState state,long utc)
    {state=Normalize(state,utc);return state with {MissionDailyClean=checked(state.MissionDailyClean+1),
        MissionWeeklyClean=checked(state.MissionWeeklyClean+1),MissionTotalClean=checked(state.MissionTotalClean+1)};}

    public static int Progress(Client110DumplingHouseState state,Client110DumplingMission row)=>Math.Min(row.Goal,(row.Kind,row.ResetType) switch
    {
        (Client110DumplingMissionKind.Score,0)=>state.DailyScore,
        (Client110DumplingMissionKind.Score,2)=>state.TotalScore,
        (Client110DumplingMissionKind.Serving,0)=>state.MissionDailyServing,
        (Client110DumplingMissionKind.Serving,1)=>state.MissionWeeklyServing,
        (Client110DumplingMissionKind.Serving,2)=>state.ServingCount,
        (Client110DumplingMissionKind.VerySatisfied,0)=>state.MissionDailyVerySatisfied,
        (Client110DumplingMissionKind.VerySatisfied,1)=>state.MissionWeeklyVerySatisfied,
        (Client110DumplingMissionKind.VerySatisfied,2)=>state.VerySatisfiedCount,
        (Client110DumplingMissionKind.MakeDumpling,0)=>state.MissionDailyMakeDumpling,
        (Client110DumplingMissionKind.MakeDumpling,1)=>state.MissionWeeklyMakeDumpling,
        (Client110DumplingMissionKind.MakeDumpling,2)=>state.MissionTotalMakeDumpling,
        (Client110DumplingMissionKind.Clean,0)=>state.MissionDailyClean,
        (Client110DumplingMissionKind.Clean,1)=>state.MissionWeeklyClean,
        (Client110DumplingMissionKind.Clean,2)=>state.MissionTotalClean,
        (Client110DumplingMissionKind.DailyScoreCompletion,1)=>state.MissionWeeklyDailyScoreCompletions,
        (Client110DumplingMissionKind.DailyScoreCompletion,2)=>state.MissionTotalDailyScoreCompletions,
        _=>throw new InvalidDataException("Unsupported original restaurant mission")
    });
    public static void ProjectNativeInfo(byte[] body,Client110DumplingHouseState state,long utc)
    {
        if(body.Length!=389)throw new InvalidDataException("Restaurant native info must contain389 bytes");
        state=Normalize(state,utc);
        foreach(var row in Original)
        {
            int at=0x82+row.Index*9;
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(at),row.Index);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(at+4),Progress(state,row));
            body[at+8]=state.MissionClaimed.Contains(row.Index)?(byte)1:(byte)0;
        }
    }
    public static bool Same(Client110DumplingHouseState left,Client110DumplingHouseState right)
        =>JsonSerializer.SerializeToUtf8Bytes(left).AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(right));

    public static Client110DumplingMissionPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        Client110DumplingHouseState previous,int index,Client110DumplingMissionCatalog catalog,DateTimeOffset now)
    {
        if(account.Selected is not {Gameplay.Initialized:true} character||!before.Current(account)
            ||index<0||index>=27||!catalog.Missions.SequenceEqual(Original)||catalog.Hash.Length!=64)
            throw new InvalidDataException("Restaurant mission qualification is unavailable");
        var state=Normalize(previous,now.ToUnixTimeSeconds());var row=catalog.Missions[index];
        if(state.MissionClaimed.Contains(index))return new(previous,state,character,before,index,true,false,false){AtUnix=now.ToUnixTimeSeconds()};
        if(Progress(state,row)<row.Goal)throw new InvalidDataException("Restaurant mission goal is not met");
        if(!catalog.Templates.TryGetValue(row.TemplateId,out var template))throw new InvalidDataException("Original restaurant reward template is unavailable");
        var grant=LocalGiftBoxRules.Grant(template,row.Count,now);
        LocalAssetsSnapshot nextAssets=before;bool assetsChanged=false,mail=false;
        try
        {
            nextAssets=LocalAssetMutations.PlanGrant(account,before,[grant]);
            (nextAssets,_)=LocalContractActivation.ActivateNewInventoryContracts(before,nextAssets,now);assetsChanged=true;
        }
        catch(InvalidDataException)
        {
            long period=row.ResetType==0?state.MissionDayPeriod:row.ResetType==1?state.MissionWeekPeriod:0;
            var delivered=LocalMailboxRules.Deliver(character.Id,character.Gameplay.Mailbox,$"dumpling4163:mission:{index}:{period}",
                new LocalSystemMailDraft("赛丽亚的饺子馆","赛丽亚的饺子馆任务奖励","请查收已完成任务的奖励。",0,[grant]),checked((uint)now.ToUnixTimeSeconds()));
            character=character with {Gameplay=character.Gameplay with {Mailbox=delivered.Next}};mail=delivered.Created;
        }
        state=state with {MissionClaimed=state.MissionClaimed.Add(index),MissionClaimSequence=checked(state.MissionClaimSequence+1)};
        // Original localized title: complete N daily target-score tasks.
        if(index==0)state=state with {MissionWeeklyDailyScoreCompletions=checked(state.MissionWeeklyDailyScoreCompletions+1),
            MissionTotalDailyScoreCompletions=checked(state.MissionTotalDailyScoreCompletions+1)};
        return new(previous,state,character,nextAssets,index,false,assetsChanged,mail){AtUnix=now.ToUnixTimeSeconds()};
    }

    public static void ValidateClaimTransition(Client110DumplingMissionPlan plan)
    {
        if(plan.Replay||plan.Index is <0 or >=27)throw new InvalidDataException("A replay cannot prepare a restaurant reward");
        var state=Normalize(plan.Previous,plan.AtUnix);var row=Original[plan.Index];
        if(state.MissionClaimed.Contains(plan.Index)||Progress(state,row)<row.Goal)
            throw new InvalidDataException("Restaurant claim has no unconsumed completed mission");
        state=state with {MissionClaimed=state.MissionClaimed.Add(plan.Index),MissionClaimSequence=checked(state.MissionClaimSequence+1)};
        if(plan.Index==0)state=state with {MissionWeeklyDailyScoreCompletions=checked(state.MissionWeeklyDailyScoreCompletions+1),
            MissionTotalDailyScoreCompletions=checked(state.MissionTotalDailyScoreCompletions+1)};
        if(!Same(state,plan.Next))throw new InvalidDataException("Restaurant claim changes unrelated progress");
    }
}

public sealed record Client110DumplingMissionPlan(Client110DumplingHouseState Previous,Client110DumplingHouseState Next,
    LocalCharacter Character,LocalAssetsSnapshot Assets,int Index,bool Replay,bool AssetsChanged,bool MailDelivered)
{
    public long AtUnix {get;init;}
}
public interface IClient110DumplingMissionStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareMissionClaimAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        Client110DumplingMissionPlan plan,CancellationToken token);
}
public sealed record Client110DumplingMissionCommand(ushort Sequence,int Index):SessionCommand;
public sealed record Client110DumplingMissionOutcome(bool Accepted,Client110DumplingHouseState State,string Reason,
    LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Before=null,LocalAssetsSnapshot? Assets=null,
    bool AssetsChanged=false,bool MailDelivered=false,bool Replay=false):IModuleOutcome
{
    public string Status=>Accepted?"Applied":"Rejected";
    public ImmutableArray<IModuleState> StateChanges=>Account is not null&&Assets is not null?[Account,Assets]:[];
}
public sealed class Client110DumplingMissionExecutor(ILocalAssetsStore assets,IClient110DumplingHouseStore restaurant,
    IClient110DumplingMissionStore claims,Client110DumplingMissionCatalog catalog,ICommandExecutor inner,
    Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not Client110DumplingMissionCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>();var previous=new Client110DumplingHouseState();
        CommandEffect Reject(string reason)=>new("Client110DumplingMission",new Client110DumplingMissionOutcome(false,previous,reason));
        if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{Town:127,Area:0}}||!LocalEntryRules.Owns(account,context.SessionId))return Reject("LeaseLostOrOutsideRestaurant");
        try
        {
            var before=await assets.ReadAssetsAsync(account,context.Snapshot.Get<LocalAssetsSnapshot>(),token);
            LocalAssetsRules.Validate(before,account);
            previous=await restaurant.ReadAsync(account,token);
            var plan=Client110DumplingHouseMissions.Plan(account,before,previous,request.Index,catalog,(clock??(()=>DateTimeOffset.UtcNow))());
            if(plan.Replay)return new("Client110DumplingMission",new Client110DumplingMissionOutcome(true,plan.Next,"Replay",account,before,before,Replay:true));
            var prepared=await claims.PrepareMissionClaimAsync(account,before,plan,token);
            var success=new CommandEffect("Client110DumplingMission",new Client110DumplingMissionOutcome(true,plan.Next,"Committed",
                prepared.ProposedAccount,before,prepared.ProposedAssets,plan.AssetsChanged,plan.MailDelivered));
            return new("Client110DumplingMission",Prepared:new LocalDungeonPreparedEffect(prepared,success,Reject("PersistenceFailure")));
        }
        catch(LocalEntryLeaseException){return Reject("LeaseLost");}
        catch(LocalEntryPersistenceException){return Reject("PersistenceFailure");}
        catch(InvalidDataException error){return Reject(error.Message);}
    }
}
