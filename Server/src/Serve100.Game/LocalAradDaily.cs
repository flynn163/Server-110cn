namespace Serve100.Game;

public sealed record LocalAradDailyReceipt(int Day,Guid Owner,long Epoch,ushort Character,long Position,uint Award);
public sealed partial record LocalAradAccountState(uint GrowthCapsules=0,uint GoldPickCount=0,bool TutorialCompleted=false,
    bool FirstGemBoxUsed=false,LocalAradDailyReceipt? Claim=null)
{
    public bool Same(LocalAradAccountState other)=>ReferenceEquals(this,other)||this==other||
        System.Text.Json.JsonElement.DeepEquals(System.Text.Json.JsonSerializer.SerializeToElement(this),System.Text.Json.JsonSerializer.SerializeToElement(other));
}
public sealed partial record LocalAdventureState
{
    public LocalAradAccountState Arad {get;init;}=new();
}
public sealed partial class LocalAdventureDirectory
{
    public uint DailyAradTokens {get;init;}
}
public sealed record LocalAradDailyCommand(uint DailyTokens,long Position,bool IsNew,DateTimeOffset Now):SessionCommand
{
    public bool AllowSpecialLobby {get;init;}
}
public sealed record LocalAradDailyPlan(LocalAdventureState State,uint Award);
public sealed record LocalAradDailyOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,uint Award,bool Changed=false):IModuleOutcome
{
    public string Status=>Assets==null?"Rejected":"Accepted";
    public System.Collections.Immutable.ImmutableArray<IModuleState> StateChanges=>Changed?[Account]:[];
}
public interface ILocalAradDailyStore
{
    ValueTask<IPreparedLocalEntryWrite> PrepareAradDailyAsync(LocalAccountSnapshot account,LocalAradDailyCommand command,
        LocalAradDailyPlan plan,CancellationToken token);
}

public static class LocalAradDailyRules
{
    public static int Day(DateTimeOffset now)=>DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).DateTime).DayNumber;

    public static bool IsSpecialLobbyReady(LocalAccountSnapshot account,SessionSnapshot snapshot)
        =>account.Phase==LocalEntryPhase.Selected
            &&snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.SpecialLobby,Ready:true};

    public static bool CanUseAradInDungeonBackground(LocalAccountSnapshot account,SessionSnapshot snapshot)
        =>(account.Phase==LocalEntryPhase.TownReady||IsSpecialLobbyReady(account,snapshot))
            &&account.Selected is not null
            &&!(snapshot.Get<LocalTownRecovery>() is {SelectorOnly:false} recovery&&recovery.Current(account));

    public static bool CanUseAradInLobby(LocalAccountSnapshot account,SessionSnapshot snapshot)
        =>CanUseAradInDungeonBackground(account,snapshot)
            &&!(snapshot.Get<LocalDungeonState>() is {} run
                &&run.Owner==account.OwnerGuid&&run.Epoch==account.Epoch&&run.CharacterId==account.Selected!.Id
                &&run.Phase!=LocalDungeonPhase.Idle);

    public static LocalAradDailyPlan? Plan(LocalAccountSnapshot account,LocalAradDailyCommand command)
    {
        bool phaseReady=account.Phase==LocalEntryPhase.TownReady||command.AllowSpecialLobby&&account.Phase==LocalEntryPhase.Selected;
        if(!phaseReady||account.Selected is not {} character||account.Adventure.Name==null||
            account.AdventureEconomy is not {} economy||command.DailyTokens==0||command.Position<0)return null;
        var state=economy.ForMonth(account.Adventure,command.Now);
        int day=Day(command.Now);
        var last=state.Arad.Claim;
        if(last!=null&&last.Day>day)return null;
        if(last!=null&&last.Owner==account.OwnerGuid&&last.Epoch==account.Epoch&&last.Character==character.Id&&last.Position==command.Position)
            return new(account.Adventure,last.Award);
        if(last?.Day==day)return new(state,0);
        if(!command.IsNew)return null;
        if((ulong)state.Points3+command.DailyTokens>int.MaxValue)return null;
        var receipt=new LocalAradDailyReceipt(day,account.OwnerGuid,account.Epoch,character.Id,command.Position,command.DailyTokens);
        return new(state with {Points3=state.Points3+command.DailyTokens,Arad=state.Arad with {Claim=receipt}},command.DailyTokens);
    }

    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalEntryStore store,LocalAradDailyCommand request,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        CommandEffect Reject()=>new("LocalAradDaily",new LocalAradDailyOutcome(account,null,0));
        if(store is not ILocalAradDailyStore writer||store is not ILocalAssetsStore assetStore)return Reject();
        await store.ValidateLocalOwnerAsync(account,token);
        if(!request.AllowSpecialLobby&&IsSpecialLobbyReady(account,context.Snapshot))
            request=request with {AllowSpecialLobby=true};
        if(context.Snapshot.Get<LocalDungeonState>()?.Current(account)==true||
            context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true||Plan(account,request) is not {} plan)return Reject();
        var assets=await assetStore.ReadAssetsAsync(account,context.Snapshot.Get<LocalAssetsSnapshot>(),token);
        LocalAssetsRules.Validate(assets,account);
        if(account.Adventure.Same(plan.State))return new("LocalAradDaily",new LocalAradDailyOutcome(account,assets,plan.Award));
        try
        {
            var write=await writer.PrepareAradDailyAsync(account,request,plan,token);
            return new("LocalAradDaily",Prepared:new Prepared(write,new("LocalAradDaily",new LocalAradDailyOutcome(write.Proposed,assets,plan.Award,true))));
        }
        catch(LocalEntryPersistenceException){return Reject();}
    }

    private sealed class Prepared(IPreparedLocalEntryWrite write,CommandEffect success):IPreparedCommandEffect
    {
        public CommandEffect Success=>success;
        public CommandEffect? Commit(){write.Commit();return null;}
        public void Dispose()=>write.Dispose();
    }
}
