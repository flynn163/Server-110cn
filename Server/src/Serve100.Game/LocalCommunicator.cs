using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public long CommunicatorUsedAt {get;init;}
}
public sealed record LocalCommunicatorTarget(string ItemHash,string SceneHash,LocalTownPoint Arrival)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? PreviousObjectiveHash {get;init;}
}
public sealed record LocalCommunicatorCommand(ushort Slot,byte List,uint Reserved,uint Action,uint Argument0,uint Argument1) : SessionCommand;
public sealed record LocalCommunicatorPlan(LocalQuestDefinition Quest,LocalCommunicatorCommand Request,long UsedAt,
    LocalTownPoint Origin,LocalCharacter Character,LocalAssetsSnapshot Assets,ILocalTownRoutes Routes);
public sealed record LocalCommunicatorReplay(Guid Owner,long Epoch,ushort Character,Guid Recovery,LocalCommunicatorCommand Request,Guid Instance) : IModuleState;
public enum LocalCommunicatorStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalCommunicatorOutcome(LocalCommunicatorStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalTownRecovery? Recovery=null,bool Apply=false,string? Reason=null,LocalCommunicatorReplay? Replay=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is not null&&Recovery is not null&&Replay is not null
        ?[Account,Assets,LocalDungeonState.Empty,LocalDungeonSettlementState.Empty,Recovery,Replay]:[];
}
public static class LocalCommunicatorRules
{
    public const ushort QuestId=12122;
    public const uint ItemId=10312154,Action=239,Client110Action=236;
    private const string Result="communicator-use:v1";
    private sealed record Fact(ushort Character,ushort Quest,string QuestHash,string ItemHash,string SceneHash,
        Guid Instance,ushort Slot,LocalTownPoint Origin,LocalTownPoint Destination,long UsedAt)
    {
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
        public bool TransportOnly {get;init;}
    }
    private static string Key(LocalQuestDefinition q)=>$"communicator:{q.Id}:{q.Hash}";
    public static bool Client110UseOnly(LocalQuestDefinition q)
        =>q.Client110Verified&&q.Id==QuestId&&q.ObjectiveType=="use item"&&q.Data.SequenceEqual([1,(int)ItemId,1]);
    public static bool Supported(LocalQuestDefinition q)=>q.Id==QuestId&&q.Kind==LocalQuestKind.UseItemAndMeetNpc
        &&q.Subtype==1&&q.Grade=="epic"&&q.Materials.IsEmpty&&q.AwakeningAward is null&&q.UnsupportedReason is null
        &&q.Required.Length==1&&q.Required[0].SequenceEqual([Prerequisite(q)])
        &&q.CommunicatorTarget is {Arrival:{Town:76,Area:0,X:1783,Y:300,Direction:5}} target
        &&Hash(q.Hash)&&Hash(target.ItemHash)&&Hash(target.SceneHash)
        &&(Client110UseOnly(q)?target.PreviousObjectiveHash is {} previous&&Hash(previous)&&q.NpcRangeTarget is null:
            q.Data.SequenceEqual([1,(int)ItemId,1,100000198])
            &&q.NpcRangeTarget is {NpcId:100000198,Town:76,Area:0,X:1916,Y:292} npc&&Hash(npc.ResourceHash));
    private static ushort Prerequisite(LocalQuestDefinition q)=>Client110UseOnly(q)?(ushort)13595:(ushort)12121;
    private static bool Hash(string value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    public static bool ValidRequest(LocalCommunicatorCommand c)=>c.List==0&&c.Action is Action or Client110Action&&c.Reserved==0&&c.Argument0==0&&c.Argument1==0;
    public static void ValidateActive(LocalQuestDefinition q,LocalActiveQuest active)
    {
        if(!Supported(q)||active.ObjectiveHash!=q.Hash||active.Remaining.IsDefault||active.Remaining.Length!=1||active.Remaining[0]>1
            ||active.Answer is not null||active.UsedItemCount!=1-active.Remaining[0]||active.Receipts is null
            ||active.Receipts.Count!=(active.Remaining[0]==0?1:0)
            ||active.Remaining[0]==0&&!active.Receipts.Contains(Key(q))||active.NpcMet&&(active.Remaining[0]!=0||Client110UseOnly(q)))
            throw new InvalidDataException("Communicator objective differs from its saved use fact");
    }
    public static void RequireUsed(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,bool claimed=false)
    {
        if(!Supported(q)||c.Id!=assets.CharacterId||c.Revision!=assets.Revision
            ||!assets.Receipts.TryGetValue(Key(q),out var receipt)||receipt.Key!=Key(q)||receipt.Result!=Result
            ||receipt.Revision<=0||receipt.Revision>assets.Revision||!receipt.Grants.IsEmpty)
            throw new InvalidDataException("Communicator has no committed use receipt");
        if(!claimed)
        {
            if(!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))throw new InvalidDataException("Communicator quest is not active");
            ValidateActive(q,active);if(active.Remaining[0]!=0)throw new InvalidDataException("Communicator has not been used");
        }
        else if(c.Gameplay.Quests.Cleared.GetValueOrDefault(q.Id)==0)throw new InvalidDataException("Communicator quest has no committed claim");
        if(Receipt(c,assets,q).TransportOnly)
            throw new InvalidDataException("Communicator transport-only use does not prove quest progress");
        if(claimed&&!HasPreviousClaim(c,assets,q))RequireClaim(c,assets,q);
    }
    private static Fact Receipt(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q)
    {
        if(!Supported(q)||c.Id!=assets.CharacterId||c.Revision!=assets.Revision
            ||!assets.Receipts.TryGetValue(Key(q),out var receipt)||receipt.Key!=Key(q)||receipt.Result!=Result
            ||receipt.Revision<=0||receipt.Revision>assets.Revision||!receipt.Grants.IsEmpty)
            throw new InvalidDataException("Communicator receipt has no current committed owner");
        Fact? fact;
        try{fact=JsonSerializer.Deserialize<Fact>(receipt.Input);}catch(JsonException ex){throw new InvalidDataException("Malformed communicator receipt",ex);}
        if(fact is null||fact.Character!=c.Id||fact.Quest!=q.Id||fact.QuestHash!=q.Hash
            ||fact.ItemHash!=q.CommunicatorTarget!.ItemHash||fact.SceneHash!=q.CommunicatorTarget.SceneHash
            ||fact.Instance==Guid.Empty||fact.Slot is not (>=3 and <=8 or >=65 and <=120)||fact.Origin.Town>255||fact.Origin.Area>255
            ||fact.Origin.X>short.MaxValue||fact.Origin.Y>short.MaxValue||fact.Origin.Direction>7||fact.Destination!=q.CommunicatorTarget.Arrival||fact.Origin.Town==76
            ||fact.UsedAt<=0||fact.UsedAt>c.Gameplay.CommunicatorUsedAt)
            throw new InvalidDataException("Communicator receipt does not match this character and resource version");
        return fact;
    }
    internal static bool HasPreviousClaim(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q)
    {
        string key="quest:"+q.Id;
        if(!Client110UseOnly(q)||!Supported(q)||q.CommunicatorTarget?.PreviousObjectiveHash is not {} previous
            ||c.Id!=assets.CharacterId||c.Revision!=assets.Revision||c.Gameplay.Quests.Cleared.GetValueOrDefault(q.Id)!=1
            ||c.Gameplay.Quests.Active.ContainsKey(q.Id)||!assets.Receipts.TryGetValue(key,out var receipt)
            ||receipt.Key!=key||receipt.Revision<=0||receipt.Revision>assets.Revision
            ||receipt.Input!=JsonSerializer.Serialize(new LocalQuestCompleteCommand(q.Id)))
            return false;
        try
        {
            return JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(receipt.Result) is
                {ObjectiveHash:var hash,QuestId:QuestId,QuestionAnswer:null,DungeonRunId:var run,
                    ParentQuestId:0,TerminalQuestId:0} claim&&hash==previous&&run==Guid.Empty
                    &&!claim.Rewards.IsDefault&&claim.Rewards.IsEmpty;
        }
        catch(JsonException){return false;}
    }

    // Existing skip and chapter flows can clear an epic quest without awarding or
    // recording its normal claim. Backfill only genuine item use, never a claim.
    private static bool HasReceiptlessClear(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q)
        =>Client110UseOnly(q)&&Supported(q)&&c.Id==assets.CharacterId&&c.Revision==assets.Revision
        &&c.Gameplay.Quests.Cleared.GetValueOrDefault(q.Id)==1
        &&c.Gameplay.Quests.Cleared.GetValueOrDefault(Prerequisite(q))==1
        // Require durable evidence that the save already progressed beyond Q12122.
        &&c.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)12123)==1
        &&!c.Gameplay.Quests.Active.ContainsKey(q.Id)&&!assets.Receipts.ContainsKey($"quest:{q.Id}");

    internal static void RequireTransportUsed(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,LocalCommunicatorCommand request)
    {
        if(Receipt(c,assets,q).TransportOnly)
        {
            if(request.Action!=Client110Action||!HasReceiptlessClear(c,assets,q))
                throw new InvalidDataException("Communicator transport-only receipt does not match its saved quest state");
            return;
        }
        RequireUsed(c,assets,q,c.Gameplay.Quests.Cleared.GetValueOrDefault(q.Id)!=0);
    }

    private static void RequireClaim(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q)
    {
        string key="quest:"+q.Id;
        if(c.Gameplay.Quests.Cleared.GetValueOrDefault(q.Id)!=1||c.Gameplay.Quests.Active.ContainsKey(q.Id)
            ||!assets.Receipts.TryGetValue(key,out var receipt)||receipt.Key!=key||receipt.Revision<=0
            ||receipt.Revision>assets.Revision||receipt.Revision<assets.Receipts[Key(q)].Revision
            ||receipt.Input!=JsonSerializer.Serialize(new LocalQuestCompleteCommand(q.Id)))
            throw new InvalidDataException("Communicator completed quest has no matching claim");
        LocalQuestCompletionReceipt? claim;
        try{claim=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(receipt.Result);}
        catch(JsonException ex){throw new InvalidDataException("Malformed communicator claim",ex);}
        if(claim is null||claim.QuestId!=q.Id||claim.ObjectiveHash!=q.Hash||claim.Rewards.IsDefault
            ||claim.QuestionAnswer is not null||claim.DungeonRunId!=Guid.Empty||claim.ParentQuestId!=0||claim.TerminalQuestId!=0)
            throw new InvalidDataException("Communicator claim differs from its frozen quest");
    }
    public static LocalCharacter Trigger(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,byte trigger,
        byte increment,ILocalTownRoutes? towns)
    {
        bool useOnly=Client110UseOnly(q);
        if(increment!=0||trigger is not (0x10 or 0x20)&&!(useOnly&&trigger==0))throw new InvalidDataException("Communicator requires native use/meet callbacks");
        RequireUsed(c,assets,q);
        if(trigger==0x10||useOnly)return c; // Echo of the committed 507 event never creates use progress.
        RequireScene(c,q,towns);
        var active=c.Gameplay.Quests.Active[q.Id];
        return active.NpcMet?c:c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
            {Active=c.Gameplay.Quests.Active.SetItem(q.Id,active with {NpcMet=true})}}};
    }
    public static void RequireScene(LocalCharacter c,LocalQuestDefinition q,ILocalTownRoutes? towns)
    {
        if(!Supported(q)||c.Level<93||c.Gameplay.Quests.Cleared.GetValueOrDefault(Prerequisite(q))==0
            ||c.Town!=76||c.Area!=0||towns is null||!towns.AllowsPosition(c,LocalTownRules.Point(c))
            ||!towns.HasNpc(c,q.NpcRangeTarget!))throw new InvalidDataException("Communicator meeting requires the qualified airship NPC scene");
    }
    public static void RequireCompleted(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,ILocalTownRoutes? towns)
    {
        RequireUsed(c,assets,q);
        if(Client110UseOnly(q))return;
        RequireScene(c,q,towns);
        if(!c.Gameplay.Quests.Active[q.Id].NpcMet)throw new InvalidDataException("The captain has not been met after using the communicator");
    }
    public static LocalCommunicatorPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalQuestDefinition q,
        LocalCommunicatorCommand request,long now,ILocalTownRoutes towns)
    {
        var c=account.Selected??throw new InvalidDataException("No selected communicator character");
        LocalAssetsRules.Validate(before,account);
        if(!Supported(q)||!ValidRequest(request)||account.Phase!=LocalEntryPhase.TownReady||c.Level<93||!c.Gameplay.Initialized
            ||c.Gameplay.Quests.Cleared.GetValueOrDefault(Prerequisite(q))==0||c.Town==76||towns.IsRoom(c.Town,c.Area)
            ||!towns.AllowsPosition(c,LocalTownRules.Point(c))||!towns.AllowsPosition(c,q.CommunicatorTarget!.Arrival))
            throw new InvalidDataException("Communicator origin, target or prerequisite is not qualified");
        return Build(account,before,q,request,now,towns);
    }
    private static LocalCommunicatorPlan Build(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalQuestDefinition q,LocalCommunicatorCommand request,long now,ILocalTownRoutes towns)
    {
        var c=account.Selected!;
        if(!Supported(q)||!ValidRequest(request)||!before.Current(account)||account.Phase!=LocalEntryPhase.TownReady
            ||c.Level<93||!c.Gameplay.Initialized||c.Town==76||c.Gameplay.Quests.Cleared.GetValueOrDefault(Prerequisite(q))==0
            ||towns.IsRoom(c.Town,c.Area)||!towns.AllowsPosition(c,LocalTownRules.Point(c))
            ||!towns.AllowsPosition(c,q.CommunicatorTarget!.Arrival)||now<=0||c.Gameplay.CommunicatorUsedAt<0
            ||c.Gameplay.CommunicatorUsedAt!=0&&(now<c.Gameplay.CommunicatorUsedAt||now-c.Gameplay.CommunicatorUsedAt<3000))
            throw new InvalidDataException("Communicator active objective or cooldown is not ready");
        bool claimed=c.Gameplay.Quests.Cleared.GetValueOrDefault(q.Id)!=0;
        var active=c.Gameplay.Quests.Active.GetValueOrDefault(q.Id);
        bool previousClaim=claimed&&HasPreviousClaim(c,before,q);
        bool hasUse=before.Receipts.ContainsKey(Key(q));
        bool firstTransportOnly=claimed&&!hasUse&&request.Action==Client110Action&&c.Gameplay.CommunicatorUsedAt==0
            &&HasReceiptlessClear(c,before,q)
            &&!before.Receipts.Keys.Any(key=>key.StartsWith($"communicator:{QuestId}:",StringComparison.Ordinal));
        if(claimed&&(hasUse||!previousClaim&&!firstTransportOnly))RequireTransportUsed(c,before,q,request);
        if(!claimed)
        {
            if(active is null)throw new InvalidDataException("Communicator quest is neither active nor completed");
            ValidateActive(q,active);
        }
        var item=LocalItemRules.All(before).SingleOrDefault(i=>i.Location==request.List&&i.Slot==request.Slot);
        if(item is null||item.Template.TemplateId!=ItemId||item.Template.Kind!=LocalItemKind.Stackable
            ||item.Template.ResourceHash!=q.CommunicatorTarget!.ItemHash||item.Template.MinimumLevel is not (93 or 96)
            ||c.Level<item.Template.MinimumLevel||item.Count!=1
            ||item.Template.StackLimit!=1||item.Template.FirstBagSlot!=65||item.Template.LastBagSlot!=120||item.Template.UsableJobs!=ushort.MaxValue
            ||item.InstanceId==Guid.Empty||item.Attributes.ExpiresAt is {} expiry&&expiry<=now/1000||item.Attributes.Locked)
            throw new InvalidDataException("Communicator slot does not contain its frozen usable item");
        LocalRewardReceipt? receipt=null;
        if(hasUse)
        {
            if(!claimed&&Receipt(c,before,q).TransportOnly)
                throw new InvalidDataException("Communicator transport-only receipt does not prove quest progress");
        }
        else
        {
            if(claimed&&!previousClaim&&!firstTransportOnly||active?.Remaining[0]==0)
                throw new InvalidDataException("Communicator used objective has no receipt");
            receipt=new(Key(q),JsonSerializer.Serialize(new Fact(c.Id,q.Id,q.Hash,q.CommunicatorTarget.ItemHash,q.CommunicatorTarget.SceneHash,
                item.InstanceId,item.Slot,LocalTownRules.Point(c),q.CommunicatorTarget.Arrival,now)
                {TransportOnly=firstTransportOnly}),Result);
        }
        var profile=c.Gameplay with {CommunicatorUsedAt=now};
        if(!claimed)profile=profile with {Quests=profile.Quests with {Active=profile.Quests.Active.SetItem(q.Id,
            active! with {Remaining=[0],UsedItemCount=1,Receipts=ImmutableHashSet.Create(Key(q))})}};
        var target=q.CommunicatorTarget.Arrival;
        var character=c with {Town=target.Town,Area=target.Area,X=target.X,Y=target.Y,Direction=target.Direction,State=0,Gameplay=profile};
        var assets=LocalAssetsRules.PlanChange(account,before,[],[],new(),receipt,c with {State=0,Gameplay=profile});
        return new(q,request,now,LocalTownRules.Point(c),character,assets,towns);
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCommunicatorPlan plan)
    {
        if(plan.Origin!=LocalTownRules.Point(account.Selected!))throw new InvalidDataException("Communicator source moved after planning");
        var expected=Build(account,before,plan.Quest,plan.Request,plan.UsedAt,plan.Routes);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Communicator plan changes unrelated facts");
        LocalAssetsRules.ValidateGameplayPlan(account,before,RestoreOrigin(plan.Character,account.Selected!),plan.Assets);
    }
    public static LocalCharacter RestoreOrigin(LocalCharacter c,LocalCharacter origin)=>c with
        {Town=origin.Town,Area=origin.Area,X=origin.X,Y=origin.Y,Direction=origin.Direction};
}
public sealed class LocalCommunicatorExecutor(ILocalAssetsStore store,ILocalQuestCatalog quests,ILocalTownRoutes towns,
    ICommandExecutor inner,Func<long>? clock=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalQuestTriggerCommand {Id:LocalCommunicatorRules.QuestId,Trigger:0x10} echo)
            return await AcknowledgeUse(echo,context,token);
        if(command is not LocalCommunicatorCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();var run=context.Snapshot.Get<LocalDungeonState>();
        var pending=context.Snapshot.Get<LocalTownRecovery>();
        var replay=context.Snapshot.Get<LocalCommunicatorReplay>();
        CommandEffect Reject(LocalCommunicatorStatus status,string? why=null)=>new("LocalCommunicator",new LocalCommunicatorOutcome(status,account,assets,Reason:why));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalCommunicatorStatus.LeaseLost);
        try
        {
            var q=quests.Get(LocalCommunicatorRules.QuestId)??throw new InvalidDataException("Communicator objective resource missing");
            if(!LocalCommunicatorRules.ValidRequest(request))throw new InvalidDataException("Unsupported communicator action arguments");
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(pending?.Current(account)==true&&run is {Phase:LocalDungeonPhase.Idle}&&account.Selected is {Town:76,Area:0} c
                &&replay is not null&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.Character==c.Id&&replay.Recovery==pending.RunId&&replay.Request==request)
            {
                LocalCommunicatorRules.RequireTransportUsed(c,assets,q,request);
                var item=LocalItemRules.All(assets).SingleOrDefault(x=>x.Location==request.List&&x.Slot==request.Slot);
                if(item is null||item.InstanceId!=replay.Instance||item.Template.TemplateId!=LocalCommunicatorRules.ItemId||item.Template.ResourceHash!=q.CommunicatorTarget!.ItemHash)
                    throw new InvalidDataException("Repeated communicator slot differs from the original item");
                return new("LocalCommunicator",new LocalCommunicatorOutcome(LocalCommunicatorStatus.Replay,account,assets,pending));
            }
            if(!LocalAssetsRules.CanMove(account,run,pending)||run is {Phase:not LocalDungeonPhase.Idle}&&run.Current(account))
                throw new InvalidDataException("Communicator requires a ready ordinary town");
            var plan=LocalCommunicatorRules.Plan(account,assets,q,request,(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))(),towns);
            var write=await store.PrepareCommunicatorAsync(account,assets,plan,token);
            try{return new("LocalCommunicator",Prepared:new Prepared(write,account,assets,plan));}catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalCommunicatorStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalCommunicatorStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalCommunicatorStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalCommunicatorStatus.Rejected,"Communicator values exceed native limits");}
    }
    private async ValueTask<CommandEffect> AcknowledgeUse(LocalQuestTriggerCommand echo,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalGameplayStatus status,string? reason=null,uint remaining=0)=>new("LocalCommunicatorEcho",
            new LocalGameplayOutcome(status,account,assets,QuestId:echo.Id,Remaining:remaining,Reason:reason){QuestReply=LocalQuestReply.AckOnly});
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGameplayStatus.LeaseLost);
        try
        {
            var run=context.Snapshot.Get<LocalDungeonState>();
            if(account.Phase!=LocalEntryPhase.TownReady||!echo.HasExplicitTrigger||echo.Increment!=0
                ||run is {Phase:not LocalDungeonPhase.Idle}&&run.Current(account))
                throw new InvalidDataException("Communicator echo requires its ordinary-town use fact");
            var q=quests.Get(echo.Id)??throw new InvalidDataException("Communicator objective is unavailable");
            assets=await store.ReadAssetsAsync(account,token);LocalAssetsRules.Validate(assets,account);
            LocalCommunicatorRules.RequireUsed(account.Selected!,assets,q);
            return Result(LocalGameplayStatus.Progressed,remaining:LocalQuestsRules.Remaining(account.Selected!,assets,q,quests));
        }
        catch(LocalEntryLeaseException){return Result(LocalGameplayStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Result(LocalGameplayStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Result(LocalGameplayStatus.Rejected,ex.Message);}
    }
    private sealed class Prepared : IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite write;private readonly CommandEffect failure;private int disposed;
        public CommandEffect Success {get;}
        public Prepared(IPreparedLocalAssetsWrite w,LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCommunicatorPlan plan)
        {
            write=w;LocalCommunicatorRules.ValidatePlan(account,before,plan);
            LocalPreparedGameplayProof.Validate(w,account,before,plan.Character,plan.Assets);
            var next=w.ProposedAccount with {LastSceneTransition=null};
            var recovery=new LocalTownRecovery(next.OwnerGuid,next.Epoch,next.Selected!.Id,Guid.NewGuid());
            var item=LocalItemRules.All(before).Single(x=>x.Location==plan.Request.List&&x.Slot==plan.Request.Slot);
            var replay=new LocalCommunicatorReplay(next.OwnerGuid,next.Epoch,next.Selected.Id,recovery.RunId,plan.Request,item.InstanceId);
            Success=new("LocalCommunicator",new LocalCommunicatorOutcome(LocalCommunicatorStatus.Used,next,w.ProposedAssets,recovery,true,Replay:replay));
            failure=new("LocalCommunicator",new LocalCommunicatorOutcome(LocalCommunicatorStatus.PersistenceFailure,account,before,Reason:"Commit"));
        }
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return failure;}}
        public void Dispose(){if(Interlocked.Exchange(ref disposed,1)==0)write.Dispose();}
    }
}
