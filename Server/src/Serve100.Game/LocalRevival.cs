using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalPlayerDeath(ushort X,ushort Y,ushort RelatedActor,long Started,string Input);
public sealed record LocalPlayerDeathCommand(ushort X,ushort Y,ushort RelatedActor) : SessionCommand;
public sealed record LocalCoinRevivalCommand(ushort Target) : SessionCommand
{
    /// <summary>巴卡尔攻坚战副本内允许倒地超过 10 秒后继续消耗小队复活币复活，不影响 100 级与普通副本默认 10 秒窗口。</summary>
    public bool AllowExpiredWindow { get; init; }
    public bool IsPeerAssist { get; init; }
    public bool PeerSponsorDebitOnly { get; init; }
    public bool PeerSponsoredTarget { get; init; }
    public ushort SponsorTargetActor { get; init; }
    public uint SponsoredDeathCycle { get; init; }
    public string? SponsoredDeathInput { get; init; }
}
public sealed record LocalPhaseRevivalCommand(ushort Target) : SessionCommand;
public sealed record LocalDungeonReturnCommand(bool Expired=false) : SessionCommand
{
    public bool Client110Native {get;init;}
}
public sealed record LocalDungeonSelectionReturnCommand : SessionCommand;
public sealed record LocalRestoreTownVitalsCommand : SessionCommand;
public sealed record LocalDeathExpiryCommand(Guid Run,uint Cycle) : SessionCommand;
public sealed record LocalTownRecovery(Guid Owner,long Epoch,ushort CharacterId,Guid RunId) : IModuleState
{
    public static LocalTownRecovery Empty { get; }=new(Guid.Empty,0,0,Guid.Empty);
    // Cancelling an authorized selector never left the ready town's asset owner.
    // Its pending projection still blocks another dungeon entry until native C35.
    public bool SelectorOnly { get; init; }
    // Only the successful prepared return of an admitted dungeon run sets this.
    // Other scene teardown tokens do not prove a dungeon-return source.
    public bool CommittedDungeonReturn {get;init;}
    public bool WeiyangChannel {get;init;}
    public ushort RaidChannel {get;init;}
    public bool Current(LocalAccountSnapshot account)=>RunId!=Guid.Empty && Owner==account.OwnerGuid
        && Epoch==account.Epoch && CharacterId==account.Selected?.Id && (account.Phase==LocalEntryPhase.TownReady
            ||account.Phase==LocalEntryPhase.Selected&&(WeiyangChannel||RaidChannel is 72 or 73||LocalSpecialChannelRules.IsClient110(RaidChannel)));
}
public sealed record LocalTownRecoveryConfirmedCommand : SessionCommand;
public sealed record LocalTownRecoveryOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,bool Restored) : IModuleOutcome
{
    public LocalRaidSharedTownRecovery? SharedRaidRecovery {get;init;}
    public string Status=>Restored?"Restored":"Ignored";
    public ImmutableArray<IModuleState> StateChanges=>Restored&&Assets is not null
        ?SharedRaidRecovery is {} shared?[Assets,LocalTownRecovery.Empty,shared]:[Assets,LocalTownRecovery.Empty]:[];
}
public readonly record struct LocalRevivalAllowance(int Maximum,long Used)
{
    public long Remaining=>Math.Max(0,Maximum-Used);
}
public enum LocalRevivalStatus { Dead, Revived, Replay, Returned, Ignored, Rejected }
public sealed record LocalRevivalOutcome(LocalRevivalStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,LocalDungeonState Run,bool Apply=false,string? Reason=null) : IModuleOutcome
{
    // Projection baseline captured by the same owner before a return is
    // published. This is not persisted or a second inventory state owner.
    public LocalAssetsSnapshot? BeforeAssets { get; init; }
    public LocalTownRecovery? Recovery { get; init; }
    public bool CancelledSelector { get; init; }
    public bool BlessedRevival {get;init;}
    public ushort SponsorTargetActor {get;init;}
    public bool CoinRevivalProhibited {get;init;}
    public LocalRevivalAllowance? SharedCoinAllowance {get;init;}
    public LocalRevivalAllowance? PersonalCoinAllowance {get;init;}
    public ushort AbandonedHopeMission {get;init;}
    public LocalOculusState? Oculus { get; init; }
    public LocalChannelState? Channel {get;init;}
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            if(!Apply || Assets is null)return [];
            ImmutableArray<IModuleState> changes=Recovery is null?[Account,Assets,Run]:[Account,Assets,Run,Recovery];
            if(CancelledSelector)changes=changes.Add(LocalDungeonSettlementState.Empty);
            if(Channel is {} channel)changes=changes.Add(channel);
            return Oculus is {} party?changes.Add(party):changes;
        }
    }
}
public static class LocalRevivalRules
{
    internal static LocalProgressionState RestoreTownVitals(LocalProgressionState progression,LocalCharacterStats stats)
        =>progression with {Hp=checked((uint)stats.Get("hp_max")),Mp=checked((uint)stats.Get("mp_max"))};
    public static bool Active(LocalAccountSnapshot account,LocalDungeonState run)=>run.Current(account)
        && run.Phase==LocalDungeonPhase.Ready && run.RunId!=Guid.Empty && run.Definition is not null;
    public static bool OculusLoadingRetreat(LocalDungeonState run)=>run.Phase==LocalDungeonPhase.Loading
        &&run.RunId!=Guid.Empty&&run.Room is {} room&&LocalWisdomStory.OculusSequence(run.Definition,room);
    public static bool Due(LocalDungeonState run,long now,long frequency)=>run.Death is {} death
        && frequency>0 && now>=death.Started && (now-death.Started)/(double)frequency>=(run.Definition?.Abaddon==true?3.5:10);
    public static string Input(LocalDungeonState run,LocalPlayerDeathCommand command)=>JsonSerializer.Serialize(new
    {Version=1,run.RunId,run.CharacterId,Room=run.Room??run.Definition!.Start,run.DeathCycle,command.X,command.Y,command.RelatedActor});
    internal static bool HasCommittedPlayerDeath(LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        string key=$"death:{run.RunId:N}:{run.DeathCycle}";
        return run.Death is {} death&&run.DeathCycle>0&&assets.Receipts.TryGetValue(key,out var receipt)
            &&receipt.Key==key&&receipt.Input==death.Input&&receipt.Result=="self-forfeit-hp0"
            &&receipt.Revision>0&&receipt.Revision<=assets.Revision;
    }
}

// Self-reported player death is an explicit local forfeiture policy. It never
// proves a monster death, completes a task or grants a drop/clear reward.
public sealed class LocalRevivalExecutor(ILocalAssetsStore store,ICommandExecutor inner,
    Func<long>? clock=null,TimeProvider? calendar=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalTownRecoveryConfirmedCommand)
        {
            var current=context.Snapshot.Get<LocalAccountSnapshot>();
            var recovery=context.Snapshot.Get<LocalTownRecovery>();
            var active=context.Snapshot.Get<LocalDungeonState>();
            if(current is null || recovery is null || !recovery.Current(current)
                || !LocalEntryRules.Owns(current,context.SessionId) || active is {Phase:not LocalDungeonPhase.Idle})
                return new("LocalTownRecovery",new LocalTownRecoveryOutcome(current??LocalAccountSnapshot.Empty(context.SessionId),null,false));
            var candidate=context.Snapshot.Get<LocalAssetsSnapshot>();
            var durableAssets=await store.ReadAssetsAsync(current,candidate?.BelongsTo(current)==true?candidate:null,token);
            LocalAssetsRules.Validate(durableAssets,current);
            return new("LocalTownRecovery",new LocalTownRecoveryOutcome(current,durableAssets,true));
        }
        if(command is not (LocalPlayerDeathCommand or LocalCoinRevivalCommand or LocalPhaseRevivalCommand or LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand or LocalRestoreTownVitalsCommand or LocalDeathExpiryCommand))
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        if(assets?.BelongsTo(account)!=true)assets=null;
        CommandEffect Result(LocalRevivalStatus status,string? reason=null)=>new("LocalRevival",new LocalRevivalOutcome(status,account,assets,run,Reason:reason));
        if(command is (LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand) && LocalEntryRules.Owns(account,context.SessionId)
            && run.Phase==LocalDungeonPhase.Idle && context.Snapshot.Get<LocalTownRecovery>() is {} pendingReturn && pendingReturn.Current(account))
        {
            // Native timeout and the server clock can request the same return.
            // Recheck the durable lease and replay only teardown while awaiting C35.
            assets=await store.ReadAssetsAsync(account,assets,token);
            return Result(LocalRevivalStatus.Returned,"Already awaiting native town confirmation");
        }
        if(command is LocalRestoreTownVitalsCommand)
        {
            var client110Lobby=context.Snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.SpecialLobby,Ready:true} specialLobby
                &&LocalSpecialChannelRules.IsClient110(specialLobby.SpecialChannelId)?specialLobby:null;
            if(!LocalEntryRules.Owns(account,context.SessionId)||account.Selected is not {Gameplay.Initialized:true} currentChar
                ||(account.Phase!=LocalEntryPhase.TownReady&&!(account.Phase==LocalEntryPhase.Selected&&client110Lobby is not null))
                ||run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
                return Result(LocalRevivalStatus.Rejected,"Town vitals normalization requires an idle town or special-lobby character");
            if(currentChar.Gameplay.Progression.Hp>0)
                return Result(LocalRevivalStatus.Replay);
            assets=await store.ReadAssetsAsync(account,assets,token);
            var restoredProg=LocalRevivalRules.RestoreTownVitals(currentChar.Gameplay.Progression,currentChar.Stats);
            var nextChar=currentChar with {State=0,Gameplay=currentChar.Gameplay with {Progression=restoredProg,AlchemistBlessing=null}};
            IPreparedLocalAssetsWrite preparedRestore;
            try{preparedRestore=await store.PrepareGameplayChangeAsync(account,assets,nextChar,assets,token);}
            catch(LocalEntryPersistenceException){return Result(LocalRevivalStatus.Rejected,"Town vitals preparation rolled back");}
            catch(InvalidDataException error){return Result(LocalRevivalStatus.Rejected,error.Message);}
            try
            {
                LocalPreparedGameplayProof.Validate(preparedRestore,account,assets,nextChar,assets);
                return new("LocalRevival",Prepared:new Prepared(preparedRestore,LocalDungeonState.Empty,LocalRevivalStatus.Revived,
                    null,account,assets,run,true));
            }
            catch(InvalidDataException error){preparedRestore.Dispose();return Result(LocalRevivalStatus.Rejected,error.Message);}
            catch{preparedRestore.Dispose();throw;}
        }
        if(command is LocalDungeonSelectionReturnCommand)
        {
            // A queued native selector cancellation can arrive after C16 has
            // committed admission. Retire only that old UI request; it cannot
            // undo costs, tear down the admitted scene or authorize a return.
            if(LocalEntryRules.Owns(account,context.SessionId)&&run.Current(account)
                &&run.Phase==LocalDungeonPhase.Loading&&run.RunId!=Guid.Empty&&run.Definition is not null)
            {
                assets=await store.ReadAssetsAsync(account,token);
                return Result(LocalRevivalStatus.Ignored,"Late selector cancellation after committed entry");
            }
            // C132 cancels the native selector before entry. It has no run,
            // settlement or fatigue charge and must not apply the loaded-run
            // return's HP/MP recovery policy.
            // The native client also cancels after a rejected C15/C16. No
            // selector permission was published then, but its local scene
            // still needs the same 23/24 teardown and real C35 barrier.
            var client110Lobby=context.Snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.SpecialLobby,Ready:true} specialLobby
                &&LocalSpecialChannelRules.IsClient110(specialLobby.SpecialChannelId)?specialLobby:null;
            bool reservedSelector=LocalWeiyangEntryScene.ReservedExit(context.Snapshot) is not null;
            bool weiyangChannel=reservedSelector&&context.Snapshot.Get<LocalChannelState>() is
                {Kind:LocalChannelKind.SpecialLobby,SpecialChannelId:69,Ready:true,PendingPlacement:false,Position:{Town:126,Area:2}};
            bool unopened=run==LocalDungeonState.Empty
                &&(account.Phase==LocalEntryPhase.TownReady||account.Phase==LocalEntryPhase.Selected&&(client110Lobby is not null||weiyangChannel));
            if(!LocalEntryRules.Owns(account,context.SessionId) || !unopened && (!run.Current(account)
                || run.Phase!=LocalDungeonPhase.Selecting || run.Definition is not null || run.RunId!=Guid.Empty))
                return Result(LocalRevivalStatus.Rejected,"No current dungeon selector to cancel");
            assets=await store.ReadAssetsAsync(account,assets,token);
            var selected=account.Selected!;
            var next=selected with {State=0};
            IPreparedLocalAssetsWrite cancelled;
            try{cancelled=await store.PrepareGameplayChangeAsync(account,assets,next,assets,token);}
            catch(LocalEntryPersistenceException){return Result(LocalRevivalStatus.Rejected,"Selector cancel preparation rolled back");}
            catch(InvalidDataException error){return Result(LocalRevivalStatus.Rejected,error.Message);}
            // A selector has no run identity. This token identifies only its
            // pending native scene teardown and cannot qualify dungeon events.
            var recovery=new LocalTownRecovery(account.OwnerGuid,account.Epoch,selected.Id,Guid.NewGuid())
                {SelectorOnly=reservedSelector||run.Phase==LocalDungeonPhase.Selecting,WeiyangChannel=weiyangChannel,RaidChannel=client110Lobby?.SpecialChannelId??0};
            try
            {
                LocalPreparedGameplayProof.Validate(cancelled,account,assets,next,assets);
                return new("LocalRevival",Prepared:new Prepared(cancelled,LocalDungeonState.Empty,LocalRevivalStatus.Returned,
                    recovery,account,assets,run,true));
            }
            catch(InvalidDataException error){cancelled.Dispose();return Result(LocalRevivalStatus.Rejected,error.Message);}
            catch{cancelled.Dispose();throw;}
        }
        bool oculusLoadingRetreat=command is LocalDungeonReturnCommand&&run.Current(account)&&LocalRevivalRules.OculusLoadingRetreat(run);
        if(!LocalEntryRules.Owns(account,context.SessionId)||!LocalRevivalRules.Active(account,run)&&!oculusLoadingRetreat)
            return Result(LocalRevivalStatus.Rejected,"No current loaded run");
        if(LocalAbaddonMechanicsRules.Failed(run)&&command is not (LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand))
            return Result(LocalRevivalStatus.Ignored,"Abaddon failure is awaiting village return");
        if(command is LocalPlayerDeathCommand or LocalCoinRevivalCommand
            && context.Snapshot.Get<LocalDungeonSettlementState>() is {} settlement && settlement.Current(account,run))
        {
            if(command is not LocalPlayerDeathCommand lateDeath)
                return Result(LocalRevivalStatus.Rejected,"The completed run is already in settlement");
            if(lateDeath.RelatedActor!=0 && lateDeath.RelatedActor!=account.Selected!.Id)
                return Result(LocalRevivalStatus.Rejected,"Unsupported related actor");
            // Native C40 may arrive after C117/C46 when a remaining attack kills
            // the local player. Preserve the committed clear and card plans;
            // ignoring this report grants no death, revival or reward fact.
            // Re-read even a cached snapshot to fence a replaced durable owner.
            assets=await store.ReadAssetsAsync(account,assets,token);
            try
            {
                if(run.WeiyangEntry is not null)_=LocalWeiyangCompletion.RequireClear(account,assets,run);
                else
                {
                    var entry=LocalDungeonSettlementRules.ReadEntry(account,assets,run);
                    if(settlement.ResultSent)LocalDungeonSettlementRules.ReadResult(assets,run,entry);
                }
            }
            catch(InvalidDataException ex){return Result(LocalRevivalStatus.Rejected,ex.Message);}
            return Result(LocalRevivalStatus.Ignored,"Late player death after committed settlement");
        }
        if((run.WeiyangEntry is not null||run.Definition?.Id==LocalWisdomRules.Dungeon||LocalRubyCurse.Supported(run.Definition?.Id??0))
            &&run.DungeonCleared&&command is LocalPlayerDeathCommand wisdomDeath)
        {
            if(wisdomDeath.RelatedActor!=0&&wisdomDeath.RelatedActor!=account.Selected!.Id)
                return Result(LocalRevivalStatus.Rejected,"Unsupported related actor");
            assets=await store.ReadAssetsAsync(account,assets,token);
            try
            {
                if(run.WeiyangEntry is not null)_=LocalWeiyangCompletion.RequireClear(account,assets,run);
                else if(LocalRubyCurse.Supported(run.Definition?.Id??0))_=LocalRubyCurse.RequireClear(account,assets,run);
                else LocalWisdomRules.RequireClear(account,assets,run);
            }
            catch(InvalidDataException ex){return Result(LocalRevivalStatus.Rejected,ex.Message);}
            return Result(LocalRevivalStatus.Ignored,"Late player death after committed special clear");
        }
        long now=(clock??Stopwatch.GetTimestamp)();
        if(command is LocalDeathExpiryCommand expiry && (expiry.Run!=run.RunId||expiry.Cycle!=run.DeathCycle||!LocalRevivalRules.Due(run,now,Stopwatch.Frequency)))
            return Result(LocalRevivalStatus.Ignored);
        if(assets is null || !assets.Current(account))assets=await store.ReadAssetsAsync(account,assets,token);
        var character=account.Selected!;
        if(!character.Gameplay.Initialized)return Result(LocalRevivalStatus.Rejected,"Gameplay profile is not initialized");
        var progression=character.Gameplay.Progression;
        LocalRevivalStatus status;LocalDungeonState nextRun;LocalAssetsSnapshot nextAssets=assets;
        bool blessedRevival=false;ushort sponsorTargetActor=0;
        switch(command)
        {
            case LocalPlayerDeathCommand death:
                if(death.RelatedActor!=0 && death.RelatedActor!=character.Id)return Result(LocalRevivalStatus.Rejected,"Unsupported related actor");
                if(run.Death is not null)return LocalRevivalRules.Input(run,death)==run.Death.Input?Result(LocalRevivalStatus.Replay):Result(LocalRevivalStatus.Rejected,"Conflicting death report");
                nextRun=run with {DeathCycle=checked(run.DeathCycle+1),LastRevived=false};
                string input=LocalRevivalRules.Input(nextRun,death);
                if(LocalAlchemistPotionRules.TryBlessedRevival(account,run,(calendar??TimeProvider.System).GetUtcNow().ToUnixTimeMilliseconds(),
                    out var restored))
                {
                    nextRun=nextRun with {LastRevived=true};
                    nextAssets=LocalAssetMutations.PlanChange(account,assets,[],[],new(),
                        new($"revive:{run.RunId:N}:{nextRun.DeathCycle}",input,"sacred-blessing;coin:0;hp/mp:one-third"));
                    progression=restored;status=LocalRevivalStatus.Revived;blessedRevival=true;break;
                }
                nextRun=nextRun with {Death=new(death.X,death.Y,death.RelatedActor,now,input)};
                nextAssets=LocalAssetMutations.PlanChange(account,assets,[],[],new(),new($"death:{run.RunId:N}:{nextRun.DeathCycle}",input,"self-forfeit-hp0"));
                progression=progression with {Hp=0};status=LocalRevivalStatus.Dead;break;
            case LocalCoinRevivalCommand revive when run.Definition?.Abaddon!=true:
                if(LocalRubyCurse.Supported(run.Definition!.Id))return Result(LocalRevivalStatus.Rejected,"Ruby PVF prohibits coin revival");
                if(revive.PeerSponsorDebitOnly)
                {
                    if(assets.Coin<=0)return Result(LocalRevivalStatus.Rejected,"No revival coin");
                    if(run.WeiyangEntry is not null&&(LocalWeiyangRevivalRules.PersonalLimit(run) is not null||LocalWeiyangRevivalRules.SharedLimit(run) is not null))
                        return Result(LocalRevivalStatus.Rejected,"Weiyang revival coin limit does not support peer sponsorship");
                    nextAssets=LocalAssetMutations.PlanChange(account,assets,[],[],new(Coin:-1),
                        new($"revive-assist:{run.RunId:N}:{revive.SponsorTargetActor}:{revive.SponsoredDeathCycle}",revive.SponsoredDeathInput??"","coin:-1;assist"));
                    nextRun=run;status=LocalRevivalStatus.Revived;sponsorTargetActor=revive.SponsorTargetActor;break;
                }
                if(revive.Target!=character.Id)return Result(LocalRevivalStatus.Rejected,"Revival target is not the current player");
                if(run.Death is null)return Result(run.LastRevived?LocalRevivalStatus.Replay:LocalRevivalStatus.Rejected,"Player is not dead");
                if(!revive.AllowExpiredWindow && LocalRevivalRules.Due(run,now,Stopwatch.Frequency))
                {
                    if(revive.PeerSponsoredTarget)return Result(LocalRevivalStatus.Rejected,"This member's revival window expired");
                    goto default;
                }
                if(revive.PeerSponsoredTarget)
                {
                    nextAssets=LocalAssetMutations.PlanChange(account,assets,[],[],new(),
                        new($"revive-assisted:{run.RunId:N}:{run.DeathCycle}",run.Death.Input,"coin:0;hp/mp:maximum"));
                    progression=progression with {Hp=checked((uint)character.Stats.Get("hp_max")),Mp=checked((uint)character.Stats.Get("mp_max"))};
                    nextRun=run with {Death=null,LastRevived=true};status=LocalRevivalStatus.Revived;break;
                }
                if(assets.Coin<=0)return Result(LocalRevivalStatus.Rejected,"No revival coin");
                if(run.WeiyangEntry is not null)
                {
                    try
                    {
                        int? personal=LocalWeiyangRevivalRules.PersonalLimit(run),shared=LocalWeiyangRevivalRules.SharedLimit(run);
                        if(personal is not null||shared is not null)
                        {
                            int used=LocalWeiyangRevivalRules.Used(account,assets,run);
                            if(personal is {} memberLimit&&used>=memberLimit
                                ||run.SharedPartyGeneration==Guid.Empty&&shared is {} runLimit&&used>=runLimit)
                                return Result(LocalRevivalStatus.Rejected,"The Weiyang revival coin budget is exhausted");
                        }
                    }
                    catch(InvalidDataException error){return Result(LocalRevivalStatus.Rejected,error.Message);}
                }
                nextAssets=LocalAssetMutations.PlanChange(account,assets,[],[],new(Coin:-1),new($"revive:{run.RunId:N}:{run.DeathCycle}",run.Death.Input,"coin:-1;hp/mp:maximum"));
                progression=progression with {Hp=checked((uint)character.Stats.Get("hp_max")),Mp=checked((uint)character.Stats.Get("mp_max"))};
                nextRun=run with {Death=null,LastRevived=true};status=LocalRevivalStatus.Revived;break;
            case LocalPhaseRevivalCommand phaseRevive:
                if(phaseRevive.Target!=character.Id)return Result(LocalRevivalStatus.Rejected,"Phase revival target is not the current player");
                if(run.Death is null)return Result(LocalRevivalStatus.Replay,"Player is already alive");
                uint phaseHp=Math.Max(1u,checked((uint)(character.Stats.Get("hp_max")*3L/10L)));
                uint phaseMp=Math.Max(1u,checked((uint)(character.Stats.Get("mp_max")*3L/10L)));
                nextAssets=LocalAssetMutations.PlanChange(account,assets,[],[],new(),
                    new($"phase-revive:{run.RunId:N}:{run.DeathCycle}",run.Death.Input,"phase-revive;coin:0;hp/mp:30%"));
                progression=progression with {Hp=phaseHp,Mp=phaseMp};
                nextRun=run with {Death=null,LastRevived=true};status=LocalRevivalStatus.Revived;break;
            case LocalCoinRevivalCommand when run.Definition?.Abaddon==true:
            case LocalDeathExpiryCommand when run.Definition?.Abaddon==true:
                if(command is LocalCoinRevivalCommand automatic)
                {
                    if(automatic.Target!=character.Id)return Result(LocalRevivalStatus.Rejected,"Revival target is not the current player");
                    if(run.Death is null)return Result(run.LastRevived?LocalRevivalStatus.Replay:LocalRevivalStatus.Rejected,"Player is not dead");
                    if(!LocalRevivalRules.Due(run,now,Stopwatch.Frequency))return Result(LocalRevivalStatus.Rejected,"Abaddon automatic revival is not due");
                }
                try{LocalAbaddonRules.RequireEntry(assets,run);}
                catch(InvalidDataException error){return Result(LocalRevivalStatus.Rejected,error.Message);}
                nextAssets=LocalAssetMutations.PlanChange(account,assets,[],[],new(),new($"abaddon-revive:{run.RunId:N}:{run.DeathCycle}",
                    run.Death!.Input,"automatic;coin:0;hp/mp:maximum"));
                progression=progression with {Hp=checked((uint)character.Stats.Get("hp_max")),Mp=checked((uint)character.Stats.Get("mp_max"))};
                nextRun=run with {Death=null,LastRevived=true};status=LocalRevivalStatus.Revived;break;
            default:
                nextRun=LocalDungeonState.Empty;status=LocalRevivalStatus.Returned;
                progression=LocalRevivalRules.RestoreTownVitals(progression,character.Stats);break;
        }
        var nextGameplay=character.Gameplay with {Progression=progression,
            AlchemistBlessing=blessedRevival||status==LocalRevivalStatus.Returned?null:character.Gameplay.AlchemistBlessing};
        // Native N32 revival invokes maintenance event 1 (sub_3d0aa80(1), checking +0x1c);
        // dungeon return invokes maintenance event 2 (sub_3d0aa80(2), checking +0x1d).
        // Groups/items without the matching maintenance bit clear their cooldowns on client.
        nextGameplay=sponsorTargetActor!=0?nextGameplay:status switch
        {
            LocalRevivalStatus.Revived=>LocalPotionRules.ClearCooldownsOnRevival(nextGameplay),
            LocalRevivalStatus.Returned=>LocalPotionRules.ClearCooldownsOnDungeonReturn(nextGameplay),
            _=>nextGameplay
        };
        var nextCharacter=character with {Revision=checked(character.Revision+1),State=status==LocalRevivalStatus.Returned?(byte)0:character.State,
            Gameplay=nextGameplay};
        nextCharacter=LocalDungeonCheckpoint.Capture(nextCharacter,nextRun);
        IPreparedLocalAssetsWrite write;
        try{write=await store.PrepareGameplayChangeAsync(account,assets,nextCharacter,nextAssets,token);}
        catch(LocalEntryPersistenceException){return Result(LocalRevivalStatus.Rejected,"Revival preparation rolled back");}
        catch(InvalidDataException error){return Result(LocalRevivalStatus.Rejected,error.Message);}
        var returnLobby=context.Snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.SpecialLobby} retSpecial
            &&LocalSpecialChannelRules.IsClient110(retSpecial.SpecialChannelId)?retSpecial:null;
        var pending=status==LocalRevivalStatus.Returned?new LocalTownRecovery(account.OwnerGuid,account.Epoch,character.Id,run.RunId)
            {CommittedDungeonReturn=true,WeiyangChannel=LocalWeiyangEntryScene.ChannelEntrance(run.WeiyangEntry?.ChannelEntrance),
                RaidChannel=returnLobby?.SpecialChannelId??0}:null;
        var channel=pending?.WeiyangChannel==true&&context.Snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.SpecialLobby,SpecialChannelId:69} lobby
            ?lobby with {PendingPlacement=true}:null;
        try{LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,nextAssets);return new("LocalRevival",Prepared:new Prepared(write,nextRun,status,pending,account,assets,run,channel:channel,blessedRevival:blessedRevival,sponsorTargetActor:sponsorTargetActor));}
        catch(InvalidDataException error){write.Dispose();return Result(LocalRevivalStatus.Rejected,error.Message);}
        catch{write.Dispose();throw;}
    }
    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalDungeonState run,LocalRevivalStatus status,LocalTownRecovery? recovery,
        LocalAccountSnapshot before,LocalAssetsSnapshot assets,LocalDungeonState oldRun,bool cancelledSelector=false,LocalChannelState? channel=null,bool blessedRevival=false,ushort sponsorTargetActor=0) : IPreparedCommandEffect
    {
        public CommandEffect Success { get; }=new("LocalRevival",new LocalRevivalOutcome(status,write.ProposedAccount,write.ProposedAssets,run,true)
            {BeforeAssets=assets,Recovery=recovery,CancelledSelector=cancelledSelector,Channel=channel,BlessedRevival=blessedRevival,SponsorTargetActor=sponsorTargetActor,
                CoinRevivalProhibited=status==LocalRevivalStatus.Dead&&run.Definition is {} def&&LocalRubyCurse.Supported(def.Id),
                SharedCoinAllowance=status==LocalRevivalStatus.Dead&&run.SharedPartyGeneration==Guid.Empty
                    ?LocalWeiyangRevivalRules.DeathAllowance(write.ProposedAccount,write.ProposedAssets,run,shared:true):null,
                PersonalCoinAllowance=status==LocalRevivalStatus.Dead
                    ?LocalWeiyangRevivalRules.DeathAllowance(write.ProposedAccount,write.ProposedAssets,run,shared:false):null,
                AbandonedHopeMission=status==LocalRevivalStatus.Returned&&LocalOperationHopeMission.Select(oldRun) is >0 and var mission
                    &&(!LocalOperationHopeMission.Completed(oldRun)||!assets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(oldRun)))?mission:(ushort)0});
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){write.Dispose();return new("LocalRevival",
            new LocalRevivalOutcome(LocalRevivalStatus.Rejected,before,assets,oldRun,Reason:"Commit rolled back"));}}
        public void Dispose()=>write.Dispose();
    }
}
