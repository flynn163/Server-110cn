using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

/// <summary>Native117 confirms generated objects; only a completed boss enters
/// settlement. Native46 confirms committed combat receipts. No kill, EXP
/// recalculation or force-clear runs during this handshake. Free gold is frozen
/// in the result receipt and claimed in its own shared asset transaction.</summary>
public sealed class LocalDungeonSettlementExecutor(ILocalEntryStore entryStore,ILocalAssetsStore assetsStore,ICommandExecutor next,
    ILocalDungeonCardRewardCatalog? cardRewards=null,ILocalDungeonPaidCardRewardCatalog? paidCardRewards=null,
    ILocalDungeonSpecialRewardCatalog? specialRewards=null,TimeProvider? timeProvider=null,
    ILocalOculusCatalog? oculus=null,ILocalOculusRewardCatalog? oculusRewards=null,
    ILocalDungeonCompletionRewardCatalog? completionRewards=null,ILocalDungeonLuckPolicy? luck=null,
    ILocalDungeonClearExperienceCatalog? clearExperience=null,ILocalProgressionCatalog? progression=null,
    ILocalSkillCatalog? skills=null,ILocalGuildDungeonStore? guildStore=null,ILocalGuildDungeonCatalog? guildCatalog=null,
    ILocalGuildGrowthCatalog? guildGrowth=null,ILocalItemTemplates? guildItems=null,ILocalOperationHopeRewardCatalog? operationHopeRewards=null,
    ILocalWeaponRentalCatalog? rental=null,IClient110AdvancedClearCardPlanner? advancedClearCards=null,
    Func<LocalCharacter,DateTimeOffset,byte?>? guildClearExpBonus=null) : ICommandExecutor
{
    private readonly TimeProvider _time=timeProvider??TimeProvider.System;
    // One plan under this executor's existing serial session owner, no assets
    // or durable entitlement. Known rollback keeps it; committed ResultSent or
    // replacement of the run/owner releases it. The executor dies with session.
    private LocalOculusPendingReward? _pendingReward;
    private sealed record PendingCards(Guid Owner,long Epoch,ushort Character,Guid Run,string Body,uint Weight,byte Rank,
        LocalDungeonCardRewardPlan? Free,LocalDungeonPaidCardRewardPlan? Paid);
    // Bounded to this session's two previews. Known rollback never rerolls
    // them against a later timer tick; no durable assets exist before COMMIT.
    private PendingCards? _pendingCards;
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        var old=context.Snapshot.Get<LocalDungeonSettlementState>();
        var pending=context.Snapshot.Get<LocalDungeonPendingConfirmationState>();
        var party=context.Snapshot.Get<LocalOculusState>();
        if(_pendingReward is {} draft&&(account is null||!run.Current(account)
            ||draft.Qualification.RunId!=run.RunId||party?.Phase!=LocalOculusPhase.Cleared
            ||old?.Current(account,run)==true&&old.ResultSent))_pendingReward=null;
        if(_pendingCards is {} cards&&(account is null||!run.Current(account)||cards.Owner!=account.OwnerGuid
            ||cards.Epoch!=account.Epoch||cards.Character!=account.Selected?.Id||cards.Run!=run.RunId
            ||old?.Current(account,run)==true&&old.ResultSent))_pendingCards=null;
        bool tryPending=command is LocalDungeonTryConfirmPendingCommand;
        if(command is not (LocalDungeonCinematicClearCommand or LocalDungeonBossConfirmationCommand or LocalDungeonTryConfirmPendingCommand or LocalDungeonDrainWeiyangResultCommand or LocalOculusMovieCompletedCommand or LocalDungeonPlayResultCommand or LocalDungeonCardScrollCommand or LocalDungeonCardLayoutCommand or LocalDungeonFreeCardCommand or LocalDungeonCardTimeoutCommand or LocalDungeonPaidCardCommand or LocalDungeonSettlementExitCommand or LocalDungeonCardSkipCommand))
        {
            // The native retry path sends a real15 then16 for the old dungeon.
            // Keep the completed target until a fresh run or explicit ordinary selector replaces it.
            if(account is not null && old is {ExitOption:0} && old.Owner==account.OwnerGuid && old.Epoch==account.Epoch
                && old.CharacterId==account.Selected?.Id && run.Phase is LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting
                && command is LocalDungeonEnterCommand enter && Client110StormGuide.Resolve(enter.Dungeon,enter.Difficulty)!=old.ExitDungeon
                &&!(LocalStormLaneRules.Supported(enter.Dungeon)&&LocalStormLaneRules.Supported(old.ExitDungeon))
                &&!(LocalRubyCurse.Supported(enter.Dungeon)&&LocalRubyCurse.Supported(old.ExitDungeon)))
                return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,account,run,Reason:"Retry must name the dungeon just completed"));
            return await next.ExecuteAsync(command,context,token);
        }
        if(account is null)throw new LocalEntryLeaseException();
        CommandEffect Fail(LocalDungeonSettlementStatus status,string reason)=>new("LocalDungeonSettlement",
            new LocalDungeonSettlementOutcome(status,account,run,old,Reason:reason));
        if(command is LocalDungeonDrainWeiyangResultCommand expired
            &&(run.WeiyangEntry is null||expired.RunId!=run.RunId))
            return Fail(LocalDungeonSettlementStatus.ConfirmationSkipped,"Deferred Weiyang result belongs to a retired run");
        if(command is LocalDungeonCardTimeoutCommand timeout
            && (old?.Current(account,run)!=true || !LocalEntryRules.Owns(account,context.SessionId)
                || timeout.RunId!=run.RunId || timeout.OpenedAt!=old.FreeCardOpenedAt
                || !LocalDungeonSettlementRules.CardTimeoutDue(old,run,_time)))
            return Fail(LocalDungeonSettlementStatus.CardTimeoutSkipped,"Card timer is not due for this current unclaimed run");
        try
        {
            if(command is LocalDungeonCardSkipCommand cardSkip)
            {
                if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
                await entryStore.ValidateLocalCharacterAsync(account,token);token.ThrowIfCancellationRequested();
                if(old?.Current(account,run)!=true || !old.ResultSent || old.ExitOption is not null
                    || run.Phase!=LocalDungeonPhase.Ready || !run.DungeonCleared)
                    return Fail(LocalDungeonSettlementStatus.RetiredWindow,"Card skip report has no current result board");
                // This empty native report follows a local UI transition. It
                // creates no card claim and never bypasses a reward receipt.
                LocalAssetsSnapshot? skipAssets=null;
                if(run.Definition?.Id is LocalWisdomRules.Dungeon or LocalWatcherRules.Dungeon or LocalWatcherRules.EndGuide)
                {
                    skipAssets=await ReadAssetsAsync(context,account,token);
                    if(LocalWatcherRules.Supported(run.Definition.Id))LocalWatcherRules.RequireClear(account,skipAssets,run);
                    else LocalWisdomRules.RequireClear(account,skipAssets,run);
                }
                else if(run.Definition is { } skipDef && (cardSkip.Client110Bridge
                    || Client110AdvancedClearCards.UsesPvfEplpButtonMap(skipDef.Id)
                    || Client110AdvancedClearCards.SupportsReturnToTownOnlyRechallenge(skipDef.Id)
                    || skipDef.Id is >=100003295u and <=100003297u))
                {
                    skipAssets=await ReadAssetsAsync(context,account,token);
                }
                return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.CardSkipObserved,
                    account,run,old with {CardSkipReported=true},skipAssets,Apply:!old.CardSkipReported)
                    {Rechallenge=skipAssets is null?null:LocalDungeonSettlementRules.Rechallenge(account.Selected!,skipAssets,run.Definition,_time.GetUtcNow(),cardSkip.Client110Bridge)});
            }
            if(LocalAbaddonMechanicsRules.Failed(run))return Fail(LocalDungeonSettlementStatus.Rejected,"Abaddon failed attempt cannot settle");
            if(run.Definition?.Tournament is not null)
                return Fail(LocalDungeonSettlementStatus.Rejected,"Tournament uses its dedicated four-round reward owner");
            if(command is LocalDungeonSettlementExitCommand exit)
                return await ExitAsync(exit,context,account,run,old,token);
            if(run.WeiyangEntry is not null)
                return await WeiyangResultAsync(command,context,account,run,old,token);
            if(run.Definition?.Id is LocalWisdomRules.Dungeon or LocalWatcherRules.Dungeon or LocalWatcherRules.EndGuide||LocalRubyCurse.Supported(run.Definition?.Id??0))
            {
                if(tryPending)return Fail(LocalDungeonSettlementStatus.ConfirmationSkipped,"Special dungeon has no result-board confirmation queue");
                if(command is LocalDungeonBossConfirmationCommand or LocalDungeonPlayResultCommand)
                {
                    if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
                    await entryStore.ValidateLocalCharacterAsync(account,token);
                    var currentAssets=await ReadAssetsAsync(context,account,token);
                    if(LocalRubyCurse.Supported(run.Definition?.Id??0))LocalRubyCurse.RequireEntry(currentAssets,run);
                    else if(LocalWatcherRules.Supported(run.Definition?.Id??0))LocalWatcherRules.RequireEntry(currentAssets,run);
                    else LocalWisdomRules.RequireEntry(currentAssets,run);
                    if(command is LocalDungeonBossConfirmationCommand objectConfirmation)
                    {
                        LocalDungeonSettlementRules.ConfirmationTarget(account,currentAssets,run,objectConfirmation);
                        return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.ObjectConfirmed,
                            account,run,old,currentAssets){ConfirmationActor=objectConfirmation.Actor});
                    }
                    var specialResult=(LocalDungeonPlayResultCommand)command;
                    int length=specialResult.CompleteBody.Length;
                    if(length<42||length>46+7*byte.MaxValue||(length-42)%7!=0&&(length-46)%7!=0||specialResult.CompleteBody[10]!=specialResult.RankPoint)
                        return Fail(LocalDungeonSettlementStatus.Rejected,"Wisdom C46 shape is unsupported");
                    if(LocalRubyCurse.Supported(run.Definition?.Id??0))_=LocalRubyCurse.RequireClear(account,currentAssets,run);
                    else
                    {
                        ushort terminal=LocalWatcherRules.Supported(run.Definition?.Id??0)
                            ?LocalWatcherRules.RequireClear(account,currentAssets,run):LocalWisdomRules.RequireClear(account,currentAssets,run);
                        // No reward board still requires the native result
                        // progression before exit choices. This state only
                        // fences presentation; permanent clear remains the proof.
                        bool first=old?.Current(account,run)!=true||!old.ResultSent;
                        var finished=first?new LocalDungeonSettlementState(run.Owner,run.Epoch,run.CharacterId,run.RunId,terminal,ResultSent:true):old;
                        return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.NoResult,
                            account,run,finished,currentAssets,Apply:first){NoResultRankPoint=specialResult.RankPoint,
                                Rechallenge=LocalDungeonSettlementRules.Rechallenge(account.Selected!,currentAssets,run.Definition,_time.GetUtcNow())});
                    }
                    // Ruby keeps its dedicated progression; no ordinary result.
                    return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.NoResult,account,run,old,currentAssets)
                        {NoResultRankPoint=specialResult.RankPoint});
                }
                if((run.Definition?.Id is LocalWisdomRules.Dungeon or LocalWatcherRules.Dungeon or LocalWatcherRules.EndGuide)&&old?.Current(account,run)==true&&old.ResultSent
                    &&command is LocalDungeonCardScrollCommand or LocalDungeonCardLayoutCommand)
                {
                    var currentAssets=await ReadAssetsAsync(context,account,token);
                    if(LocalWatcherRules.Supported(run.Definition?.Id??0))LocalWatcherRules.RequireClear(account,currentAssets,run);
                    else LocalWisdomRules.RequireClear(account,currentAssets,run);
                    return CardWindow(new(command is LocalDungeonCardScrollCommand?LocalDungeonSettlementStatus.Scroll:LocalDungeonSettlementStatus.Layout,
                        account,run,old,currentAssets), refreshOnScroll:true);
                }
                return Fail(LocalDungeonSettlementStatus.Rejected,"Special PVF disables the result board and reward cards");
            }
            if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
            // Native C42 can finish returning before the old result window's
            // empty C69/C70 callbacks arrive. They cannot reopen a retired UI.
            // Still fence the actual durable owner/revisions; no receipt, reward,
            // ACK or state publication belongs to this read-only retirement.
            // Returning an unfinished run has no result receipt, but its current
            // non-selector recovery still proves the committed return until C35.
            // A no-card C72 exit intentionally clears ResultSent and may release
            // recovery for retry/select. Its committed exit choice is still proof
            // that this same owner's empty card window has already retired.
            bool client110SpecialChannel=context.Snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.SpecialLobby,Ready:true} specialCh
                &&LocalSpecialChannelRules.IsClient110(specialCh.SpecialChannelId);
            bool inIdleTownOrLobby=(account.Phase==LocalEntryPhase.TownReady
                    ||account.Phase==LocalEntryPhase.Selected&&(client110SpecialChannel
                        ||old?.WeiyangExit==true&&context.Snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.SpecialLobby,SpecialChannelId:69,Ready:true}))
                &&run==LocalDungeonState.Empty
                &&LocalEntryRules.Owns(account,context.SessionId);
            bool awaitingTownConfirmation=(account.Phase==LocalEntryPhase.TownReady
                    ||account.Phase==LocalEntryPhase.Selected&&client110SpecialChannel)
                &&context.Snapshot.Get<LocalTownRecovery>() is {SelectorOnly:false,CommittedDungeonReturn:true} recovery&&recovery.Current(account);
            // A native object confirmation may already be queued when the
            // return commits (or even after C35 clears LocalTownRecovery).
            // Its old target is gone, but the owner is still current; never report LeaseLost/"retired".
            if(command is LocalDungeonBossConfirmationCommand && inIdleTownOrLobby)
            {
                await entryStore.ValidateLocalCharacterAsync(account,token);
                return Fail(LocalDungeonSettlementStatus.ConfirmationSkipped,
                    awaitingTownConfirmation?"Late object confirmation after committed town return":"Late object confirmation after town return");
            }
            if(command is LocalDungeonCardScrollCommand or LocalDungeonCardLayoutCommand
                or LocalDungeonFreeCardCommand or LocalDungeonPaidCardCommand
                && inIdleTownOrLobby)
            {
                var currentAssets=await ReadAssetsAsync(context,account,token);
                return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.RetiredWindow,
                    account,run,old,currentAssets,Reason:"Late card-window callback after committed town return"));
            }
            if(tryPending && (pending is null || pending.Confirmations.IsDefaultOrEmpty))
                return Fail(LocalDungeonSettlementStatus.ConfirmationSkipped,"NoPending");
            if(!tryPending && !run.Current(account))throw new LocalEntryLeaseException();
            await entryStore.ValidateLocalCharacterAsync(account,token);
            // Read only, including duplicates. The receipt is a database fact rather than an in-memory phase flag.
            var assets=await ReadAssetsAsync(context,account,token);token.ThrowIfCancellationRequested();
            if(run.Definition?.Abaddon==true)
            {
                LocalAbaddonRules.RequireEntry(assets,run);
                if(command is LocalDungeonFreeCardCommand or LocalDungeonPaidCardCommand)
                    return Fail(LocalDungeonSettlementStatus.Rejected,"Abaddon PVF disables reward cards");
            }
            LocalDungeonBossConfirmationCommand? confirmation=command as LocalDungeonBossConfirmationCommand;
            if(tryPending)
            {
                if(!pending!.Current(account,run))
                    return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.ConfirmationSkipped,
                        account,run,null,assets,Apply:true,Reason:"Pending confirmation identity expired")
                        {PendingConfirmation=LocalDungeonPendingConfirmationState.Empty});
                var pendingRoom=LocalDungeonSettlementRules.EffectiveSettlementRoom(run)
                    ??throw new InvalidDataException("Pending confirmation has no active settlement room");
                if(pending.Confirmations.Length>pendingRoom.Monsters.Count(m=>m.Type==3)
                    || pending.Confirmations.Any(r=>r is null)
                    || pending.Confirmations.Select(r=>r.Actor).Distinct().Count()!=pending.Confirmations.Length)
                    throw new InvalidDataException("Pending confirmations exceed the current generated bosses");
                static LocalDungeonBossConfirmationCommand Restore(LocalDungeonPendingConfirmation candidate)
                {
                    if(candidate.CompleteBody.IsDefault||candidate.CompleteBody.Length!=39)
                        throw new InvalidDataException("Pending boss confirmation lost its complete native body");
                    return new(candidate.Actor,BinaryPrimitives.ReadUInt16LittleEndian(candidate.CompleteBody.AsSpan()),candidate.CompleteBody)
                        {Sequence=candidate.Sequence};
                }
                foreach(var candidate in pending.Confirmations)
                    if(LocalDungeonSettlementRules.ConfirmationTarget(account,assets,run,Restore(candidate)).Type!=3)
                        throw new InvalidDataException("Pending confirmation no longer names a generated boss");
                LocalDungeonSettlementRules.ValidateConfirmationDeaths(account,assets,run);
                if(!run.DungeonCleared)return Fail(LocalDungeonSettlementStatus.ConfirmationSkipped,"Awaiting committed boss-room completion");
                confirmation=Restore(pending.Confirmations[0]);
            }
            LocalDungeonSettlementReceiptInput input;LocalDungeonSettlementReceiptResult result;string key;bool replay;
            LocalGuildDungeonClearPlan? guildClear=null;
            var nextCharacter=account.Selected!;
            LocalDungeonSettlementState state;
            LocalDungeonSettlementStatus status;
            if(command is LocalDungeonCinematicClearCommand)
            {
                ushort actor=LocalDungeonSettlementRules.CinematicClearActor(account,assets,run);
                input=LocalDungeonSettlementRules.Proof(account,assets,run,actor,
                    System.Text.Encoding.UTF8.GetBytes("LocalTemplePeakCinematicClear/v1").ToImmutableArray());
                key=LocalDungeonSettlementRules.EntryKey(run);
                result=new(input.ElapsedMilliseconds,0,input.MonsterExperienceTotals);
                state=old?.Current(account,run)==true?old:new(run.Owner,run.Epoch,run.CharacterId,run.RunId,actor,
                    assets.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(run)));
                replay=assets.Receipts.ContainsKey(key);status=replay?LocalDungeonSettlementStatus.EntryReplay:LocalDungeonSettlementStatus.Entered;
            }
            else if(confirmation is {} boss)
            {
                var target=LocalDungeonSettlementRules.ConfirmationTarget(account,assets,run,boss);
                var room=LocalDungeonSettlementRules.EffectiveSettlementRoom(run)
                    ??throw new InvalidDataException("Boss confirmation has no active settlement room");
                bool stormObject=LocalStormLaneRules.Supported(run.Definition!.Id)&&room.StormCleanup is {} cleanup
                    &&boss.Actor==LocalDungeonNavigation.ActorBase(run)+cleanup.Index;
                // 通关用假 Boss(75100) 与遗忘之森(7157) 的脚本怪都是 Type0：它们的确认
                // 是副本通关确认，不是普通对象点击，必须允许进入结算 entry。
                // 没有 Type3 Boss 的脚本标记 Boss 房（诞生之圣所5109 map312116 的74669）：
                // 唯一阻塞标记怪的击杀就是副本通关确认。
                bool markerConfirmation=target is {Type:0,Dummy:false}
                    &&room.X==run.Definition!.BossX&&room.Y==run.Definition.BossY
                    &&room.Monsters.All(m=>m.Type!=3)&&run.DeadActors.Contains(boss.Actor);
                bool client110ClearConfirmation=(run.Definition!.Id>=100000000&&run.Definition.Id!=400000186||run.Definition.Client110RelaxedStory)
                    &&run.DungeonCleared&&room.X==run.Definition.BossX&&room.Y==run.Definition.BossY
                    &&run.DeadActors.Contains(boss.Actor);
                bool dungeonClearConfirmation=target.Code==LocalDungeonCombatRules.DungeonClearFakeBossCode
                    ||target.Dummy||markerConfirmation||client110ClearConfirmation
                    ||LocalDungeonCombatRules.ForgottenForestClearVictim(account,assets,run)==boss.Actor;
                bool secondaryPartAfterEntry=run.Definition!.Id>=100000000&&run.Definition.Id!=400000186
                    &&run.DungeonCleared
                    &&assets.Receipts.ContainsKey(LocalDungeonSettlementRules.EntryKey(run))
                    &&(old?.Current(account,run)==true?old.BossActor!=boss.Actor:true);
                if(target.Type!=3&&!dungeonClearConfirmation||stormObject||LocalAventusStory.Loaded(run)||secondaryPartAfterEntry)
                    return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.ObjectConfirmed,
                        account,run,old,assets,Apply:false,Reason:"Ordinary generated object confirmation; no death or clear decision")
                        {ConfirmationActor=boss.Actor});
                if(room.X!=run.Definition!.BossX || room.Y!=run.Definition.BossY)
                {
                    // 机械崛起：开战（100003219）的 [boss map] 为不可达空占位房 (6,6)，三龙分别在 (2,1)/(5,3)/(2,5)：
                    // 击杀前两条龙（!run.DungeonCleared）时返回 ObjectConfirmed 继续迷宫探索；
                    // 击杀第三条龙（run.DungeonCleared）时放行进入结算入口生成收据。
                    if(LocalDungeonSettlementRules.IsPreBakalDragonRoom(run.Definition,room)
                        && target.Type==3 && run.DeadActors.Contains(boss.Actor))
                    {
                        if(!run.DungeonCleared)
                            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.ObjectConfirmed,
                                account,run,old,assets,Apply:false,Reason:"Defeated Pre-Bakal dragon encounter confirmed")
                                {ConfirmationActor=boss.Actor});
                    }
                    else
                    {
                        // Published Oculus layouts also use Type3 for their named floor encounters.
                        // ConfirmationTarget already verified the committed death of this room actor.
                        if(target.Type==3 && run.DeadActors.Contains(boss.Actor)
                            && party is {Phase:LocalOculusPhase.Running,Layout:{} layout}
                            && party.Current(account,context.Snapshot.Get<LocalChannelState>())
                            && party.PartyId==run.RunId && layout.RunId==run.RunId
                            && layout.Dungeon.ResourceHash==run.Definition.ResourceHash
                            && layout.Cells.Any(cell=>cell.Position.X==room.X && cell.Position.Y==room.Y && cell.Monster==target.Code))
                            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.ObjectConfirmed,
                                account,run,old,assets,Apply:false,Reason:"Defeated Oculus floor encounter confirmed")
                                {ConfirmationActor=boss.Actor});
                        throw new InvalidDataException("Boss confirmation is outside the current boss room");
                    }
                }
                LocalDungeonSettlementRules.ValidateConfirmationDeaths(account,assets,run);
                bool currentPending=pending?.Current(account,run)==true;
                var same=currentPending?pending!.Confirmations.SingleOrDefault(r=>r.Actor==boss.Actor):null;
                if(same is not null && !same.CompleteBody.AsSpan().SequenceEqual(boss.CompleteBody.AsSpan()))
                    throw new InvalidDataException("Pending boss confirmation conflicts with its original complete input");
                if(!run.DungeonCleared)
                {
                    if(same is not null)
                        return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.PendingConfirmation,
                            account,run,null,assets,Reason:"Exact pending boss confirmation; no clear decision")
                            {ConfirmationActor=boss.Actor,PendingConfirmation=pending});
                    var saved=currentPending?pending!:new LocalDungeonPendingConfirmationState(run.Owner,run.Epoch,run.CharacterId,
                        run.RunId,room.X,room.Y,room.MapId,run.Definition.ResourceHash,run.DeathCycle,[]);
                    if(saved.Confirmations.Length>=room.Monsters.Count(m=>m.Type==3))
                        throw new InvalidDataException("Pending confirmations exceed the current generated bosses");
                    saved=saved with {Confirmations=saved.Confirmations.Add(new(boss.Actor,boss.CompleteBody){Sequence=boss.Sequence})};
                    return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.PendingConfirmation,
                        account,run,null,assets,Apply:true,Reason:"Pending boss confirmation; no death or clear decision")
                        {ConfirmationActor=boss.Actor,PendingConfirmation=saved});
                }
                var confirmationBody=boss.CompleteBody;
                if(LocalDungeonSettlementRules.CinematicClearSupported(run))
                {
                    if(boss.Actor!=LocalDungeonSettlementRules.CinematicClearActor(account,assets,run))
                        throw new InvalidDataException("Cinematic confirmation names another actor");
                    confirmationBody=System.Text.Encoding.UTF8.GetBytes("LocalTemplePeakCinematicClear/v1").ToImmutableArray();
                }
                input=LocalDungeonSettlementRules.Proof(account,assets,run,boss.Actor,confirmationBody,OculusScope(context,account,assets,run));
                key=LocalDungeonSettlementRules.EntryKey(run);
                result=new(input.ElapsedMilliseconds,0,input.MonsterExperienceTotals);
                state=old?.Current(account,run)==true?old:new(run.Owner,run.Epoch,run.CharacterId,run.RunId,boss.Actor,
                    assets.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(run)));
                replay=assets.Receipts.ContainsKey(key);status=replay?LocalDungeonSettlementStatus.EntryReplay:LocalDungeonSettlementStatus.Entered;
            }
            else
            {
                var scope=OculusScope(context,account,assets,run);
                var entry=LocalDungeonSettlementRules.ReadEntry(account,assets,run,scope);
                state=old?.Current(account,run)==true?old:new(run.Owner,run.Epoch,run.CharacterId,run.RunId,entry.BossActor);
                key=LocalDungeonSettlementRules.ResultKey(run);
                if(command is LocalOculusMovieCompletedCommand)
                {
                    // C1645/01 is the native kind3 movie-close signal, including
                    // a user skip. It authorizes only this UI handoff, never a
                    // death, clear, reward, or a recovered/new challenge.
                    if(scope is not {Mode:0 or 2 or 6} || old?.Current(account,run)!=true)
                        throw new InvalidDataException("Movie completion requires the current committed Oculus result entry");
                    return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                        state.OculusMovieCompleted?LocalDungeonSettlementStatus.MovieReplay:LocalDungeonSettlementStatus.MovieCompleted,
                        account,run,state with {OculusMovieCompleted=true},assets,Apply:!state.OculusMovieCompleted));
                }
                if(scope is not null&&!state.OculusMovieCompleted)
                    throw new InvalidDataException("Oculus result must follow its native movie-close request");
                if(command is LocalDungeonPlayResultCommand play)
                {
                    if(play.CompleteBody.IsDefaultOrEmpty || play.CompleteBody.Length>4096)throw new InvalidDataException("Missing complete play result body");
                    input=entry with {Body=Convert.ToBase64String(play.CompleteBody.AsSpan())};
                    replay=assets.Receipts.ContainsKey(key);
                    if(!replay&&LocalGuildDungeonRules.Supported(run.Definition!.Id)&&guildCatalog is not {SupportsConquest:false,SupportsFreeEntry:true})
                    {
                        if(guildStore is null||guildCatalog is null||guildGrowth is null||guildItems is null)
                            throw new InvalidDataException("Guild dungeon settlement persistent resources are unavailable");
                        var now=_time.GetUtcNow().ToOffset(TimeSpan.FromHours(8));
                        guildClear=LocalGuildDungeonProgressRules.CreateClear(account,assets,run,await guildStore.ReadGuildDungeonAsync(account,token),
                            guildCatalog.Resources,now.Year*100+now.Month,guildGrowth.Definition.DungeonClearGuildPoints);
                    }
                    LocalOculusClearRewardPlan? oculusPlan=null;
                    if(!replay&&scope is not null)
                    {
                        string body=input.Body;
                        if(_pendingReward is {} saved)
                        {
                            if(saved.Body!=body||saved.AssetRevision!=assets.Revision||saved.CharacterRevision!=account.Selected!.Revision
                                ||saved.AccountRevision!=assets.AccountRevision
                                ||JsonSerializer.Serialize(saved.Qualification)!=JsonSerializer.Serialize(scope))
                                throw new InvalidDataException("Oculus reward retry changed its original owner, revision or complete result");
                            LocalOculusRewardEntitlements.Validate(saved.Plan);oculusPlan=saved.Plan;
                        }
                        else
                        {
                            oculusPlan=LocalOculusRewardEntitlements.Freeze(account,assets,run,oculus!.Get(scope.Mode)!.Dungeon,
                                oculusRewards??throw new InvalidDataException("Oculus reward catalog is unavailable"),_time.GetUtcNow(),
                                upper=>(uint)Random.Shared.NextInt64(upper));
                            _pendingReward=new(body,scope,assets.Revision,account.Selected!.Revision,assets.AccountRevision,oculusPlan);
                        }
                    }
                    // A replay consumes the original plan, including legacy empty results.
                    // It must not reroll or acquire a reward after a catalog update.
                    bool blackDiamondActive=LocalDungeonCombatRules.HasBlackDiamondBonus(account,context.Snapshot.Get<LocalChannelState>(),_time.GetUtcNow());
                    uint rewardWeight=replay?0:LocalDungeonSettlementRules.RewardWeight(account,assets,run);
                    LocalDungeonState cardDrawRun=CardDrawRun(run,account.Selected!.Id);
                    LocalDungeonCardRewardPlan? freeCard=null;LocalDungeonPaidCardRewardPlan? paidCard=null;
                    bool isAdvancedClearCardDungeon=Client110AdvancedClearCards.SupportsClearCards(run.Definition!.Id);
                    if(!replay&&!run.Definition.DisableClearReward&&isAdvancedClearCardDungeon&&advancedClearCards is not null)
                    {
                        if(_pendingCards is {} frozenAdv)
                        {
                            if(frozenAdv.Body!=input.Body||frozenAdv.Weight!=rewardWeight||frozenAdv.Rank!=play.RankPoint)
                                throw new InvalidDataException("Card retry changed its original clear qualification");
                            freeCard=frozenAdv.Free;paidCard=null;
                        }
                        else
                        {
                            freeCard=advancedClearCards.Plan(cardDrawRun,account.Selected!);
                            paidCard=null;
                            if(freeCard is not null)
                                _pendingCards=new(account.OwnerGuid,account.Epoch,account.Selected!.Id,run.RunId,input.Body,rewardWeight,play.RankPoint,freeCard,null);
                        }
                    }
                    else if(!replay&&!run.Definition.DisableClearReward&&run.Definition.UsesOrdinaryRewards&&rewardWeight!=0)
                    {
                        if(_pendingCards is {} frozen)
                        {
                            if(frozen.Body!=input.Body||frozen.Weight!=rewardWeight||frozen.Rank!=play.RankPoint)
                                throw new InvalidDataException("Card retry changed its original clear qualification");
                            freeCard=frozen.Free;paidCard=frozen.Paid;
                        }
                        else
                        {
                            freeCard=cardRewards?.Plan(cardDrawRun,rewardWeight,play.RankPoint,account.Selected!,luck);
                            paidCard=paidCardRewards?.Plan(cardDrawRun,rewardWeight,account.Selected!,luck);
                            freeCard=LocalClient110GoldRewards.Apply(run,LocalStormLaneCardRewards.Apply(run,freeCard));
                            paidCard=LocalClient110GoldRewards.Apply(run,LocalStormLaneCardRewards.Apply(run,paidCard));
                            if(LocalStormWrathWeeklyRules.Supports(run.Definition.Id)&&advancedClearCards is not null)
                                freeCard=advancedClearCards.AppendStormWrathSpecialReward(cardDrawRun,account.Selected!,freeCard);
                            if(blackDiamondActive&&!run.Definition.DisableBlackDiamondCardReward&&paidCard is {UnavailableReason:null})
                                paidCard=paidCard with {Cost=0,BlackDiamondFree=true};
                            if(LocalStormLaneRules.Supported(run.Definition.Id)||LocalClient110GoldRewards.Supported(run.Definition.Id)
                                ||freeCard?.Luck is not null||paidCard?.Luck is not null)
                                _pendingCards=new(account.OwnerGuid,account.Epoch,account.Selected!.Id,run.RunId,input.Body,rewardWeight,play.RankPoint,freeCard,paidCard);
                        }
                    }
                    if(!replay&&run.Definition is {Id:LocalOperationHopeMission.Dungeon,OperationHope:not null,DisableClearReward:false})
                        freeCard=(operationHopeRewards??throw new InvalidDataException("Operation Hope reward catalog is unavailable")).PlanCard(account,assets,cardDrawRun);
                    result=replay ? LocalDungeonSettlementRules.ReadResult(assets,run,entry)
                        : new(entry.ElapsedMilliseconds,play.RankPoint,entry.MonsterExperienceTotals,FreeCardReward:freeCard,PaidCardReward:paidCard)
                        {NamedExperience=entry.NamedExperience,
                         SpecialReward=run.Definition!.DisableClearReward||!run.Definition.UsesOrdinaryRewards||isAdvancedClearCardDungeon||rewardWeight==0?null:
                            specialRewards?.Plan(account,assets,cardDrawRun,_time.GetUtcNow()),
                          CompletionReward=run.Definition.DisableClearReward||!run.Definition.UsesOrdinaryRewards||isAdvancedClearCardDungeon?null:
                            completionRewards?.Plan(cardDrawRun,rewardWeight==0?1:rewardWeight),
                          OculusReward=oculusPlan,
                          AbaddonReward=run.Definition.Abaddon?LocalAbaddonRules.Reward(assets,run):null};
                    if(guildClear is not null)result=result with {GuildReward=LocalGuildDungeonProgressRules.FreezeReward(guildClear,guildItems!)};
                    if((run.Definition!.DisableClearReward||!run.Definition.UsesOrdinaryRewards)&&!LocalOperationHopeMission.IsResult(run,result)&&(result.FreeCardReward is not null||result.PaidCardReward is not null
                        ||result.SpecialReward is not null||result.CompletionReward is not null))
                        throw new InvalidDataException("Settlement violates the dungeon clear-reward restriction");
                    if(result.PaidCardReward is {} paidPlan)
                    {
                        LocalDungeonSettlementRules.ValidatePaidPlan(paidPlan);
                        if(paidPlan.Surprise&&!LocalDungeonSettlementRules.PremiumDungeonMatches(run.Definition.Id,paidPlan))
                            throw new InvalidDataException("Surprise-card planning belongs to a different dungeon");
                    }
                    if(result.SpecialReward is {} specialPlan)LocalDungeonSpecialRewardRules.Validate(specialPlan);
                    state=state with {PaidCardRevealed=LocalDungeonSettlementRules.HasPaidCardClaim(assets,run,result)};
                    if(!replay&&scope is null&&LocalDungeonClearExperienceRules.Eligible(run.Definition)&&clearExperience is not null)
                    {
                        var rate=clearExperience.ClearExperience;
                        ulong before=nextCharacter.Gameplay.Progression.Experience;
                        byte? growthBonus=LocalDungeonCombatRules.HasGrowthContractBonus(account,context.Snapshot.Get<LocalChannelState>(),_time.GetUtcNow())
                            ?(byte?)LocalDungeonCombatRules.GrowthContractBonusPercent:null;
                        byte? blackDiamondBonus=blackDiamondActive?(byte?)LocalPremiumRules.BlackDiamondClearExpBonusPercent:null;
                        byte? guildExpBonus=guildClearExpBonus is not null&&!LocalSkillBuilds.IsDuel(context.Snapshot.Get<LocalChannelState>())
                            ?guildClearExpBonus(nextCharacter,_time.GetUtcNow()):null;
                        if(guildExpBonus is not (null or LocalDungeonClearExperienceRules.GuildClearExpBonusPercent))
                            guildExpBonus=null;
                        uint basis=LocalDungeonClearExperienceRules.Award(entry.MonsterExperienceTotals,rate,before,growthBonus);
                        var rankRate=clearExperience.RankExperience;
                        uint rank=rankRate is null?0:LocalDungeonClearExperienceRules.RankAward(basis,play.RankPoint,rankRate,before);
                        uint blackDiamondExp=LocalDungeonClearExperienceRules.BlackDiamondAward(entry.MonsterExperienceTotals,rate,before,checked(basis+rank),blackDiamondBonus);
                        uint guildExp=LocalDungeonClearExperienceRules.GuildAward(entry.MonsterExperienceTotals,rate,before,checked(basis+rank+blackDiamondExp),guildExpBonus);
                        uint award=checked(basis+rank+blackDiamondExp+guildExp);
                        if(award>0)
                        {
                            var change=LocalProgressionRules.AddExperience(nextCharacter.Job,nextCharacter.Level,nextCharacter.Stats,
                                nextCharacter.Gameplay.Progression,award,progression??throw new InvalidDataException("Clear experience progression is unavailable"));
                            byte previousLevel=nextCharacter.Level;
                            nextCharacter=nextCharacter with {Level=change.Level,Stats=change.Stats,
                                Gameplay=LocalSkillBuilds.ApplyProgression(nextCharacter.Gameplay,change.Progression)};
                            if(change.Level!=previousLevel&&(change.Progression.GrowType&15)!=0&&skills is not null)
                                nextCharacter=nextCharacter with {Gameplay=LocalSkillsRules.Advance(nextCharacter.Job,change.Level,
                                    nextCharacter.Gameplay,change.Progression.GrowType,skills)};
                        }
                        result=result with {AdventureCredit=LocalAdventureExperienceCredit.For(account,account.Selected!.Level,award),
                            ClearExperienceAward=basis,RankExperienceAward=rank,BlackDiamondClearExperienceAward=blackDiamondExp,
                            GuildClearExperienceAward=guildExp,
                            ClearExperience=new(LocalDungeonClearExperienceRules.Policy,rate,
                            before,nextCharacter.Gameplay.Progression.Experience){Rank=rankRate,GrowthBonusPercent=growthBonus,BlackDiamondBonusPercent=blackDiamondBonus,GuildBonusPercent=guildExpBonus}};
                    }
                    LocalDungeonClearExperienceRules.Validate(result,run);
                    // A fresh client has lost its local score. Recovery reuses
                    // the complete committed result and reward plan unchanged.
                    if(result.RankPoint!=play.RankPoint&&!(replay&&run.ReceiptOwner!=Guid.Empty)
                        || result.ElapsedMilliseconds!=entry.ElapsedMilliseconds
                        || !result.MonsterExperienceTotals.SequenceEqual(entry.MonsterExperienceTotals))
                        throw new InvalidDataException("Play result conflicts with its frozen settlement");
                    status=replay?LocalDungeonSettlementStatus.ResultReplay:LocalDungeonSettlementStatus.Completed;
                    bool immediateCompletion=!replay&&result.FreeCardReward is null&&result.CompletionReward is not null;
                    bool noCardSpecial=run.Definition.Abaddon||run.Definition.Id==LocalDungeonCombatRules.ArbitratorDungeonId;
                    state=state with {ResultSent=true,PlayResultReported=true,EmptyCardRevealed=state.EmptyCardRevealed||noCardSpecial||immediateCompletion
                        || (result.OculusReward is null||replay)&&LocalDungeonSettlementRules.HasFreeCardClaim(assets,run,result)};
                }
                else
                {
                    result=LocalDungeonSettlementRules.ReadResult(assets,run,entry);
                    // A no-card N35 still drives the native C69/C70 result UI.
                    // Acknowledge only a durable completed result, without
                    // opening a card window, timer, claim or another write.
                    bool client110Window=command is LocalDungeonCardLayoutCommand {Client110Bridge:true} or LocalDungeonCardScrollCommand {Client110Bridge:true};
                    if((run.Definition!.Abaddon||run.Definition.Id==LocalDungeonCombatRules.ArbitratorDungeonId)
                        && command is LocalDungeonCardScrollCommand or LocalDungeonCardLayoutCommand)
                        return CardWindow(new(command is LocalDungeonCardLayoutCommand?LocalDungeonSettlementStatus.Layout:LocalDungeonSettlementStatus.Scroll,
                            account,run,state,assets,result), refreshOnScroll:true, client110Bridge:client110Window);
                    state=state with {PaidCardRevealed=LocalDungeonSettlementRules.HasPaidCardClaim(assets,run,result)};
                    state=state with {EmptyCardRevealed=state.EmptyCardRevealed
                        || LocalDungeonSettlementRules.HasFreeCardClaim(assets,run,result)};
                    if(command is LocalDungeonFreeCardCommand card)
                        return await ClaimAsync(card,account,assets,run,state,result,token);
                    if(command is LocalDungeonCardTimeoutCommand cardTimeout)
                    {
                        byte member=LocalOperationHopeAdmission.CardMember(run);
                        try{return await ClaimAsync(new(member,true,[member]){Client110Bridge=cardTimeout.Client110Bridge},account,assets,run,state,result,token,allowOverflowMail:cardTimeout.Client110Bridge);}
                        catch(InvalidDataException ex) when(ex.Data[nameof(LocalAssetLimitKind)] is LocalAssetLimitKind.Gold or LocalAssetLimitKind.Weight || ex.Data[typeof(LocalAssetDestinationCapacity)] is LocalAssetDestinationCapacity)
                        {
                            // A full wallet/bag is a business refusal, not a lost owner.
                            // Stop this run's automatic attempt without claiming or
                            // changing its frozen reward. Manual selection may retry.
                            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                                LocalDungeonSettlementStatus.CardTimeoutBlocked,account,run,
                                state with {FreeCardTimeoutBlocked=true},Apply:true,Reason:ex.Message));
                        }
                    }
                    if(command is LocalDungeonPaidCardCommand paid)
                        return await ClaimPaidAsync(paid,account,assets,run,state,result,token);
                    state=state with {ResultSent=true,LayoutSent=state.LayoutSent || command is LocalDungeonCardLayoutCommand,
                        EmptyCardRevealed=state.EmptyCardRevealed,
                        FreeCardOpenedAt=command is LocalDungeonCardLayoutCommand ? state.FreeCardOpenedAt??_time.GetTimestamp():state.FreeCardOpenedAt};
                    return CardWindow(new(command is LocalDungeonCardLayoutCommand?LocalDungeonSettlementStatus.Layout:LocalDungeonSettlementStatus.Scroll,
                        account,run,state,assets,result,true), client110Bridge:client110Window);
                }
            }
            string receiptInput=JsonSerializer.Serialize(input);
            if(replay)
            {
                var prior=assets.Receipts[key];
                bool sameBodyOnly=false;
                bool sameResult=LocalDungeonSettlementRules.MatchesCardJson(result,prior.Result);
                if(prior.Input!=receiptInput&&sameResult&&input is LocalDungeonSettlementReceiptInput currentInput)
                {
                    try
                    {
                        sameBodyOnly=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptInput>(prior.Input) is {} priorInput
                            &&SameSettlementInputExceptBody(priorInput,currentInput);
                    }
                    catch(JsonException){}
                }
                if(prior.Revision<=0 || !sameResult || prior.Input!=receiptInput&&!sameBodyOnly)
                    throw new InvalidDataException("Settlement duplicate conflicts with the original complete input or result");
                if(!prior.Grants.IsEmpty)
                {
                    if(result.GuildReward is {} guildReward)
                        LocalGuildDungeonProgressRules.ValidateSettlementGrants(guildReward,result.FreeCardReward is null?result.CompletionReward:null,prior.Grants,run);
                    else if(result.FreeCardReward is not null||result.CompletionReward is null)
                        throw new InvalidDataException("Settlement result carries an unexpected immediate grant");
                    else LocalDungeonCompletionRewardRules.ValidateCombinedGrants(null,result.CompletionReward,prior.Grants);
                }
                return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(status,account,run,state,assets,result,true)
                    {ConfirmationActor=confirmation?.Actor??0,Oculus=input.Oculus is not null&&party?.Phase==LocalOculusPhase.Cleared?party:null,
                        RepeatedPlayResult=status==LocalDungeonSettlementStatus.ResultReplay
                            &&old is {PlayResultReported:true}&&old.Current(account,run),
                        Rechallenge=status is LocalDungeonSettlementStatus.Completed or LocalDungeonSettlementStatus.ResultReplay
                            ?LocalDungeonSettlementRules.Rechallenge(account.Selected!,assets,run.Definition,_time.GetUtcNow()):null,
                        PendingConfirmation=confirmation is not null && pending is {Confirmations.IsDefaultOrEmpty:false}?LocalDungeonPendingConfirmationState.Empty:null});
            }
            var resultCharacter=nextCharacter;
            var unlockedPermissions=ImmutableArray<(uint DungeonId, sbyte WireLevel)>.Empty;
            if(command is LocalDungeonPlayResultCommand&&run.Definition is {} clearDefinition)
                (resultCharacter,unlockedPermissions)=LocalDungeonDifficultyRules.AdvanceOnClear(resultCharacter,clearDefinition);
            if(result.AbaddonReward is {} fixedMaterial)
            {
                var row=run.Definition!.AbaddonMailRewards.Single(row=>row.Floor==0);
                var delivery=LocalAbaddonMailRules.Deliver(resultCharacter,row,LocalAbaddonMailRules.FinalKey(run.AbaddonEntry!.Day),_time.GetUtcNow());
                resultCharacter=delivery.Character;result=result with {AbaddonMail=delivery.Mail};
            }
            if(command is LocalDungeonPlayResultCommand&&run.Definition!.Abaddon)
                result=result with {AbaddonTimes=LocalAbaddonMailRules.Times(await assetsStore.ReadAbaddonHistoryAsync(account,token),run,result.ElapsedMilliseconds)};
            if(command is LocalDungeonPlayResultCommand&&rental is not null&&guildClear is null)
                result=result with {RentalPointsAward=LocalDungeonRentalRewardRules.Award(assets,run,rental)};
            var receipt=new LocalRewardReceipt(key,receiptInput,JsonSerializer.Serialize(result));
            // A clear reward must not depend on the optional free-card gold plan.
            // If the kill weight is zero (for example a fully scripted cleanup),
            // the PVF completion material is committed with the result receipt so
            // it still reaches the bag exactly once and remains replay-fenced.
            var immediateGrants=!replay&&result.FreeCardReward is null&&result.CompletionReward is {} completion
                ?LocalDungeonCompletionRewardRules.Grants(completion):ImmutableArray<LocalAssetGrant>.Empty;
            immediateGrants=immediateGrants.AddRange(LocalGuildDungeonProgressRules.Grants(result.GuildReward));
            var planned=LocalAssetMutations.PlanChange(account,assets,[],immediateGrants,new(),receipt,resultCharacter);
            if(guildClear is not null)planned=LocalReceiptChanges.Add(planned,LocalGuildDungeonProgressRules.ClearReceipt(guildClear));
            if(result.AbaddonReward is {} awardedMaterial)planned=LocalAbaddonRules.AttachReward(planned,run,key,awardedMaterial,true);
            planned=planned with {RentalPoints=checked(assets.RentalPoints+result.RentalPointsAward)};
            var write=result.RentalPointsAward!=0
                ?await assetsStore.PrepareDungeonRentalRewardAsync(account,assets,resultCharacter,planned,run,rental!,token)
                :guildClear is null?await assetsStore.PrepareGameplayChangeAsync(account,assets,resultCharacter,planned,token)
                :await guildStore!.PrepareGuildDungeonClearAsync(account,assets,resultCharacter,planned,guildClear,token);
            try
            {
                if(result.AbaddonMail is null)LocalPreparedGameplayProof.Validate(write,account,assets,resultCharacter,planned);
                else LocalCommerceExecutor.ValidatePrepared(account,assets,resultCharacter,
                    LocalBattlePassGameplayProgress.Normalize(write,account,assets,resultCharacter,planned),write.ProposedAccount,write.ProposedAssets);
                var success=new CommandEffect("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(status,write.ProposedAccount,run,state,write.ProposedAssets,result,true)
                    {ConfirmationActor=confirmation?.Actor??0,Oculus=input.Oculus is not null&&party?.Phase==LocalOculusPhase.Cleared?party:null,
                        Rechallenge=status is LocalDungeonSettlementStatus.Completed or LocalDungeonSettlementStatus.ResultReplay
                            ?LocalDungeonSettlementRules.Rechallenge(write.ProposedAccount.Selected!,write.ProposedAssets,run.Definition,_time.GetUtcNow()):null,
                        PendingConfirmation=confirmation is not null && pending is {Confirmations.IsDefaultOrEmpty:false}?LocalDungeonPendingConfirmationState.Empty:null,
                        UnlockedDungeonPermissions=unlockedPermissions});
                return new("LocalDungeonSettlement",Prepared:new LocalDungeonPreparedEffect(write,success,Fail(LocalDungeonSettlementStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Fail(LocalDungeonSettlementStatus.LeaseLost,"Settlement owner or current revision was retired");}
        catch(LocalEntryPersistenceException ex){return Fail(LocalDungeonSettlementStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Fail(LocalDungeonSettlementStatus.Rejected,ex.Message);}
        catch(JsonException ex){return Fail(LocalDungeonSettlementStatus.Rejected,ex.Message);}
        catch(OverflowException){return Fail(LocalDungeonSettlementStatus.Rejected,"Settlement totals exceed native widths");}
    }
    private LocalOculusClearQualification? OculusScope(CommandContext context,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(run.Definition is not {} definition||!LocalOculusRewardRules.Supported(definition.Id))return null;
        var party=context.Snapshot.Get<LocalOculusState>();
        if(party?.Current(account,context.Snapshot.Get<LocalChannelState>())!=true||(oculus is null?null:LocalOculusLayoutRules.Resolve(oculus,party)) is not {} mode
            ||mode.SourceHash!=party.SourceHash)
            throw new InvalidDataException("Oculus settlement lacks its current retained source owner");
        return LocalOculusClearRules.Qualify(account,assets,party,mode,run);
    }
    private async ValueTask<CommandEffect> ClaimPaidAsync(LocalDungeonPaidCardCommand command,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonSettlementState state,
        LocalDungeonSettlementReceiptResult result,CancellationToken token)
    {
        if(result.OculusReward is not null)throw new InvalidDataException("Oculus source disables paid cards");
        if(command.Member!=LocalOperationHopeAdmission.CardMember(run) || command.CompleteBody.IsDefault || command.CompleteBody.Length!=2
            || command.CompleteBody[0]!=1 || command.CompleteBody[1]!=command.Member
            || !state.LayoutSent && !LocalDungeonSettlementRules.HasPaidCardClaim(assets,run,result))
            throw new InvalidDataException("Empty paid card requires the local member, complete native selector and confirmed layout");
        var claimed=state with {ResultSent=true,PaidCardRevealed=true};
        CommandEffect Success(LocalAccountSnapshot owner,LocalAssetsSnapshot committed)=>new("LocalDungeonSettlement",
            new LocalDungeonSettlementOutcome(result.PaidCardReward is null?LocalDungeonSettlementStatus.EmptyPaidCard:LocalDungeonSettlementStatus.PaidCard,
                owner,run,claimed,committed,result,true));
        if(LocalDungeonSettlementRules.HasPaidCardClaim(assets,run,result))return Success(account,assets);
        var reward=result.PaidCardReward;
        if(reward is not null)LocalDungeonSettlementRules.ValidatePaidPlan(reward);
        if(assets.Gold<(reward?.Cost??0))throw new InvalidDataException("Paid-card price exceeds the payment-before-reward wallet");
        ImmutableArray<LocalAssetGrant> grants=reward is null?[]:reward.Items.Select(item=>
            new LocalAssetGrant(item.Template,item.Count,item.Attributes,item.Raw119,item.Detail)).ToImmutableArray();
        var cardLuck=LocalDungeonCardLuckRules.Claim(account.Selected!,reward?.Luck,reward?.Items??[],luck);
        var receipt=LocalDungeonSettlementRules.PaidCardReceipt(run,result,cardLuck.Proof);
        ImmutableArray<LocalSpecialAsset> specialGrants=default;var cardCharacter=cardLuck.Character;
        if(reward is not null)cardCharacter=LocalDungeonCardArtifactRules.Grant(cardCharacter,reward,out specialGrants);
        if(!specialGrants.IsDefault)receipt=receipt with {SpecialGrants=specialGrants};
        var planned=LocalAssetMutations.PlanChange(account,assets,[],grants,new(Gold:(long)(reward?.Gold??0)-(reward?.Cost??0)),receipt);
        var write=await assetsStore.PrepareGameplayChangeAsync(account,assets,cardCharacter,planned,token);
        try
        {
            LocalPreparedGameplayProof.Validate(write,account,assets,cardCharacter,planned);
            if(write is not ILocalPreparedGameplayPlan&&!LocalDungeonSettlementRules.HasPaidCardClaim(write.ProposedAssets,run,result))
                throw new InvalidDataException("Prepared paid-card transaction omitted its complete committed grant receipt");
            var success=Success(write.ProposedAccount,write.ProposedAssets);
            var failure=new CommandEffect("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                LocalDungeonSettlementStatus.PersistenceFailure,account,run,state,Reason:"Empty paid-card claim rolled back"));
            return new("LocalDungeonSettlement",Prepared:new LocalDungeonPreparedEffect(write,success,failure));
        }
        catch{write.Dispose();throw;}
    }
    private async ValueTask<CommandEffect> ClaimAsync(LocalDungeonFreeCardCommand command,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonSettlementState state,
        LocalDungeonSettlementReceiptResult result,CancellationToken token,bool allowOverflowMail=false)
    {
        // Oculus [result board]0 opens the dedicated state9/10 card input.
        // Its manual local-member C71 is sent without a C70/ACK70 guard. The
        // permanent result and retained committed clear remain authoritative.
        bool oculusManual=result.OculusReward is not null&&state.ResultSent&&!command.Automatic
            &&command.CompleteBody.AsSpan().SequenceEqual(new byte[]{0,0});
        if(command.Member!=LocalOperationHopeAdmission.CardMember(run) || !oculusManual&&!state.LayoutSent && !LocalDungeonSettlementRules.HasFreeCardClaim(assets,run,result))
            throw new InvalidDataException("Free card requires the current local member and native layout confirmation");
        if(!command.CompleteBody.IsDefault && !(command.Automatic
            ? command.CompleteBody.Length==1 && command.CompleteBody[0]==command.Member
            : command.CompleteBody.Length==2 && command.CompleteBody[0]==0 && command.CompleteBody[1]==command.Member))
            throw new InvalidDataException("Free card differs from its complete native input");
        var claimed=state with {ResultSent=true,EmptyCardRevealed=true};
        CommandEffect Success(LocalAccountSnapshot owner,LocalAssetsSnapshot committed,bool hopeMissionClaimed=false)=>new("LocalDungeonSettlement",
            new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.FreeCard,owner,run,claimed,committed,result,true)
            {
                HopeMissionClaimed=hopeMissionClaimed,
                // ACK71 changes the native no-board result controls again. The
                // earlier ACK70/N261 cannot unlock the later free-card transition.
                Rechallenge=(run.Definition is { } freeDef
                    && (command.Client110Bridge
                        || Client110AdvancedClearCards.SupportsClearCards(freeDef.Id)
                        || Client110AdvancedClearCards.UsesPvfEplpButtonMap(freeDef.Id)
                        || Client110AdvancedClearCards.SupportsReturnToTownOnlyRechallenge(freeDef.Id)
                        || freeDef.Id is >=100003295u and <=100003297u))
                    ?LocalDungeonSettlementRules.Rechallenge(owner.Selected!,committed,run.Definition,_time.GetUtcNow(),command.Client110Bridge):null
            });
        if(result.OculusReward is {} oculusReward)
        {
            if(oculusReward.Ordinal==0||LocalOculusRewardEntitlements.HasClaim(assets,run,oculusReward))return Success(account,assets);
            var oculusPlanned=LocalOculusRewardEntitlements.Claim(account,assets,run,oculusReward);
            var oculusWrite=await assetsStore.PrepareGameplayChangeAsync(account,assets,account.Selected!,oculusPlanned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(oculusWrite,account,assets,account.Selected!,oculusPlanned);
                var failure=new CommandEffect("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                    LocalDungeonSettlementStatus.PersistenceFailure,account,run,state,Reason:"Oculus special-card claim rolled back"));
                return new("LocalDungeonSettlement",Prepared:new LocalDungeonPreparedEffect(oculusWrite,
                    Success(oculusWrite.ProposedAccount,oculusWrite.ProposedAssets),failure));
            }
            catch{oculusWrite.Dispose();throw;}
        }
        // Previously announced empty v1 groups remain empty even after an update.
        if(result.FreeCardReward is not {} reward)return Success(account,assets);
        // Automatic [00] and manual [00,00] name the same member's entitlement.
        // The clicked visual card is retained by the client and is not on the wire.
        if(LocalDungeonSettlementRules.HasFreeCardClaim(assets,run,result))return Success(account,assets);
        var cardLuck=LocalDungeonCardLuckRules.Claim(account.Selected!,reward.Luck,reward.Items,luck);
        var receipt=LocalDungeonSettlementRules.FreeCardReceipt(run,reward,result.SpecialReward,result.CompletionReward,cardLuck.Proof);
        var cardCharacter=LocalDungeonCardArtifactRules.Grant(cardLuck.Character,reward,out var artifactGrants);
        if(!artifactGrants.IsDefault)receipt=receipt with {SpecialGrants=artifactGrants};
        if(result.SpecialReward is {} special)
        {
            LocalDungeonSpecialRewardRules.Validate(special);
            uint dungeon=LocalDungeonSpecialRewardRules.Dungeon(special);
            byte used=LocalDungeonSpecialRewardRules.Used(assets,special.Day,dungeon);
            if(specialRewards is null||special.Limit>LocalDungeonSpecialRewardCredits.Limit(assets,special.Day,specialRewards.DailyLimit(dungeon),dungeon))
                throw new InvalidDataException("Special-card frozen limit lacks its original or explicit additional allowance");
            if(special.Ordinal==0?used<special.Limit:used!=special.Ordinal-1)
                throw new InvalidDataException("Special-card daily qualification changed since the frozen clear");
        }
        LocalDungeonSettlementRules.ValidateFreePlan(reward);
        var grants=reward.Items.IsDefaultOrEmpty?ImmutableArray<LocalAssetGrant>.Empty:reward.Items.Select(item=>
            new LocalAssetGrant(item.Template,item.Count,item.Attributes,item.Raw119,item.Detail)).ToImmutableArray();
        grants=grants.AddRange(LocalDungeonSpecialRewardRules.Grants(result.SpecialReward))
            .AddRange(LocalDungeonCompletionRewardRules.Grants(result.CompletionReward));
        LocalAssetsSnapshot planned;
        bool mailed=false;
        try { planned=LocalAssetMutations.PlanChange(account,assets,[],grants,new(Gold:reward.Gold),receipt); }
        catch(InvalidDataException ex) when(allowOverflowMail && !grants.IsDefaultOrEmpty
            && ex.Data[typeof(LocalAssetDestinationCapacity)] is LocalAssetDestinationCapacity)
        {
            // Do not publish any direct item grant when the bundle cannot fit.
            // Mail, the frozen claim receipt and gold are one gameplay transaction.
            // Expected mail capacity/attachment refusals leave the claim untouched.
            (LocalMailboxState Next,long MailId,bool Created) delivery;
            try
            {
                delivery=LocalMailboxRules.Deliver(cardCharacter.Id,cardCharacter.Gameplay.Mailbox,
                    LocalDungeonSettlementRules.FreeCardOverflowMailKey(run),
                    new("系统","副本翻牌奖励","背包对应栏位已满，自动翻牌道具已转至邮件。请腾出空位后领取。",0,grants),
                    checked((uint)_time.GetUtcNow().ToUnixTimeSeconds()),allowSupportedNew:true);
            }
            catch(InvalidDataException)
            {
                return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                    LocalDungeonSettlementStatus.CardTimeoutBlocked,account,run,
                    state with {FreeCardTimeoutBlocked=true},Apply:true,Reason:"Automatic free-card overflow mail was refused; reward retained"));
            }
            if(!delivery.Created)throw new InvalidDataException("Free-card overflow mail exists without its settlement claim");
            cardCharacter=cardCharacter with {Gameplay=cardCharacter.Gameplay with {Mailbox=delivery.Next}};
            receipt=LocalDungeonSettlementRules.FreeCardReceipt(run,reward,result.SpecialReward,result.CompletionReward,cardLuck.Proof,delivery.MailId)
                with {SpecialGrants=receipt.SpecialGrants};
            planned=LocalAssetMutations.PlanChange(account,assets,[],[],new(Gold:reward.Gold),receipt);
            mailed=true;
        }
        if(result.SpecialReward is {Ordinal:>0} grantedSpecial)
            planned=LocalAssetMutations.PlanChange(account,planned,[],[],new(),
                receipt with {Key=LocalDungeonSpecialRewardRules.Key(grantedSpecial.Day,grantedSpecial.Ordinal,LocalDungeonSpecialRewardRules.Dungeon(grantedSpecial))});
        var write=await assetsStore.PrepareGameplayChangeAsync(account,assets,cardCharacter,planned,token);
        try
        {
            LocalPreparedGameplayProof.Validate(write,account,assets,cardCharacter,planned);
            if(write is not ILocalPreparedGameplayPlan&&!LocalDungeonSettlementRules.HasFreeCardClaim(write.ProposedAssets,run,result))
                throw new InvalidDataException("Prepared free-card transaction omitted its frozen entitlement");
            var success=Success(write.ProposedAccount,write.ProposedAssets,LocalOperationHopeMission.Completed(run));
            var failure=new CommandEffect("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                mailed?LocalDungeonSettlementStatus.CardTimeoutBlocked:LocalDungeonSettlementStatus.PersistenceFailure,account,run,
                mailed?state with {FreeCardTimeoutBlocked=true}:state,Apply:mailed,Reason:"Free-card claim rolled back"));
            return new("LocalDungeonSettlement",Prepared:new LocalDungeonPreparedEffect(write,success,failure));
        }
        catch{write.Dispose();throw;}
    }
    private async Task<LocalAssetsSnapshot> ReadAssetsAsync(CommandContext context,LocalAccountSnapshot account,CancellationToken token)
    {
        var candidate=context.Snapshot.Get<LocalAssetsSnapshot>();
        if(candidate?.BelongsTo(account)!=true)candidate=null;
        // Storage reads current asset facts and checks the receipt generation.
        // A coordinate-only revision change need not discard the immutable history.
        var assets=await assetsStore.ReadAssetsAsync(account,candidate,token);
        token.ThrowIfCancellationRequested();
        LocalAssetsRules.Validate(assets,account);
        if(candidate?.Current(account)==true&&candidate.LastMove is {} replay&&LocalItemRules.SameAssets(candidate,assets))
            assets=assets with {LastMove=replay};
        return assets;
    }
    private CommandEffect CardWindow(LocalDungeonSettlementOutcome outcome, bool refreshOnScroll=false, bool client110Bridge=false)
    {
        bool layout=outcome.Result==LocalDungeonSettlementStatus.Layout;
        if(!layout && !refreshOnScroll)return new("LocalDungeonSettlement",outcome);
        // A layout can be replayed after the daily reset while its original clear receipt remains current.
        var now=_time.GetUtcNow();
        var character=outcome.Account.Selected!;
        return new("LocalDungeonSettlement",outcome with
        {
            MenuFatigue=layout?LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression,now).Fatigue:null,
            Rechallenge=outcome.Rechallenge??LocalDungeonSettlementRules.Rechallenge(character,outcome.Assets!,outcome.Run.Definition,now,client110Bridge)
        });
    }

    private async ValueTask<CommandEffect> ExitAsync(LocalDungeonSettlementExitCommand command,CommandContext context,
        LocalAccountSnapshot account,LocalDungeonState run,LocalDungeonSettlementState? old,CancellationToken token)
    {
        CommandEffect Reject(string reason)=>new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Rejected,account,run,old,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId) || account.Selected is null)throw new LocalEntryLeaseException();
        if(command.Action is not (1 or 2) || command.Option>3 || command.CompleteBody.IsDefaultOrEmpty
            || command.CompleteBody.Length is not (2 or 3)
            || command.CompleteBody[0]!=command.Action || command.CompleteBody[1]!=command.Option
            || command.Action==2 && (command.CompleteBody.Length!=3 || command.CompleteBody[2]!=1))
            return Reject("Unsupported native settlement exit");
        var now=_time.GetUtcNow();
        ushort? retryFatigue=command.Option==0?LocalProgressionRules.RefreshFatigue(account.Selected.Gameplay.Progression,now).Fatigue:null;
        if(run.WeiyangEntry is not null||run.Definition?.Id is LocalWisdomRules.Dungeon or LocalWatcherRules.Dungeon or LocalWatcherRules.EndGuide||LocalRubyCurse.Supported(run.Definition?.Id??0))
            return await ExitWisdomAsync(command,context,account,run,old,retryFatigue,now,token);
        if(command.Action==2)
        {
            // Native action2 updates the proposed button choice only. The client
            // sends action1 separately when it actually confirms leaving.
            if(old?.Current(account,run)!=true || !old.ResultSent || old.ExitOption is not null)
                return Reject("Choice preview before the current committed result");
            await entryStore.ValidateLocalCharacterAsync(account,token);
            var currentAssets=await ReadAssetsAsync(context,account,token);
            var entry=LocalDungeonSettlementRules.ReadEntry(account,currentAssets,run,OculusScope(context,account,currentAssets,run));
            LocalDungeonSettlementRules.ReadResult(currentAssets,run,entry);
            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.ChoicePreview,account,run,old,currentAssets));
        }
        string body=Convert.ToBase64String(command.CompleteBody.AsSpan());
        if(old?.Exited(account,run)==true)
        {
            // Next-task emits [1,1|2,1] followed by [1,3,1] for one click.
            // ACKing the outer confirmation would overwrite the native window's
            // committed destination with option3 and force a town transition.
            bool confirmation=command.CompleteBody.AsSpan().SequenceEqual(new byte[]{1,3,1})
                && old.ExitOption is 1 or 2
                && old.ExitBody==Convert.ToBase64String(new byte[]{1,old.ExitOption.Value,1});
            if(old.ExitBody!=body && !confirmation)return Reject("Settlement exit conflicts with its original option");
            var assets=await ReadAssetsAsync(context,account,token);
            if(confirmation)
            {
                if(old.ExitOption==1)old.MarkNextTaskConfirmed();
                return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                    LocalDungeonSettlementStatus.ExitConfirmed,account,run,old,assets));
            }
            var returned=new LocalRevivalOutcome(LocalRevivalStatus.Returned,account,assets,run);
            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.ExitReplay,account,run,old,assets){Return=returned,MenuFatigue=retryFatigue});
        }
        if(old?.Current(account,run)!=true || !old.ResultSent || old.ExitOption is not null)
            return Reject("No current committed settlement result to exit");
        if(command.Option==0 && Client110AdvancedClearCards.SupportsReturnToTownOnlyRechallenge(run.Definition?.Id??0u))
            return Reject("Weekly advanced dungeon does not allow direct rechallenge");
        if(retryFatigue is {} hopeFatigue && run.Definition is {Id:LocalOperationHopeAdmission.Dungeon} hope)
        {
            var eligibility=LocalDungeonSettlementRules.OperationHopeRetry(account.Selected.Gameplay,hope,hopeFatigue,now);
            if(eligibility==LocalDungeonRechallengeStatus.FatigueUnavailable)
                return Reject("Insufficient fatigue for an Operation Hope retry");
            if(eligibility!=LocalDungeonRechallengeStatus.Allowed)
                return Reject("Operation Hope retry requires a remaining daily and weekly visit");
        }
        if(command.Option==0 && LocalStormWrathWeeklyRules.Supports(run.Definition?.Id??0))
        {
            try
            {
                var weekly=LocalStormWrathWeeklyRules.Admission(account,now);
                if(weekly.Cost>0&&retryFatigue==0)
                    return Reject("No fatigue available for a retry");
            }
            catch(InvalidDataException error){return Reject(error.Message);}
        }
        else if(retryFatigue==0 && run.Definition?.RunEntryCost is null&&!LocalDungeonSettlementRules.RetryWithoutFatigue(run.Definition))
            return Reject("No fatigue available for a retry");
        await entryStore.ValidateLocalCharacterAsync(account,token);
        var before=await ReadAssetsAsync(context,account,token);
        // A pass shown in the result window may no longer be usable when retry is confirmed.
        // Check the current inventory before retiring this run. Only the next admission debits it.
        if(command.Option==0 && !LocalStormWrathWeeklyRules.Supports(run.Definition?.Id??0)
            && run.Definition?.Abaddon!=true && !LocalGuildDungeonRules.Supported(run.Definition?.Id??0)
            && run.Definition?.RunEntryCost is {} retryCost
            && !retryCost.TryPlanAdmission(before,now,fatigueAvailable:retryFatigue is >0,out _,out _,out _))
            return Reject(retryFatigue==0?"No fatigue available for a retry":retryCost.ShortageMessage());
        var proof=LocalDungeonSettlementRules.ReadEntry(account,before,run,OculusScope(context,account,before,run));
        LocalDungeonSettlementRules.ReadResult(before,run,proof);
        if(command.Option==1&&!old.LayoutSent&&proof.Oculus is null&&run.Definition?.Abaddon!=true
            &&run.Definition?.DisableClearReward!=true&&run.Definition?.UsesOrdinaryRewards!=false)
            return Reject("Select-other exit before native card layout");
        var state=old with {ExitOption=command.Option,ExitBody=body,ExitDungeon=run.Definition!.Id,ExitGate=run.Gate,ExitDifficulty=run.Definition.Difficulty};
        // Reuse the actual return transaction and town recovery barrier. No
        // reward or second transaction is introduced by the option handshake.
        // Pass only the already-read candidate to the nested return operation;
        // this context is not published, and the return still owns its transaction.
        var returnContext=context with {Snapshot=context.Snapshot with
            {Modules=(context.Snapshot.Modules??ImmutableDictionary<Type,IModuleState>.Empty).SetItem(typeof(LocalAssetsSnapshot),before)}};
        var inner=await next.ExecuteAsync(new LocalDungeonReturnCommand(),returnContext,token);
        CommandEffect Project(CommandEffect effect)
        {
            if(effect.Outcome is not LocalRevivalOutcome returned || returned.Result!=LocalRevivalStatus.Returned)
                return Reject("The native town return did not commit");
            // Native retry/select options continue with real15/16, without a town35.
            // Keep the same committed return facts but release only this scene barrier.
            if(command.Option is 0 or 1)returned=returned with {Recovery=null};
            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Exited,
                returned.Account,returned.Run,state,returned.Assets,Apply:true){Return=returned,MenuFatigue=retryFatigue});
        }
        return inner.Prepared is {} prepared?new("LocalDungeonSettlement",Prepared:new ExitPrepared(prepared,Project)):Project(inner);
    }
    private async ValueTask<CommandEffect> ExitWisdomAsync(LocalDungeonSettlementExitCommand command,CommandContext context,
        LocalAccountSnapshot account,LocalDungeonState run,LocalDungeonSettlementState? old,ushort? retryFatigue,DateTimeOffset now,CancellationToken token)
    {
        CommandEffect Reject(string reason)=>new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Rejected,account,run,old,Reason:reason));
        string body=Convert.ToBase64String(command.CompleteBody.AsSpan());
        if(command.Action==1&&old?.Exited(account,run)==true)
        {
            bool confirmation=command.CompleteBody.AsSpan().SequenceEqual(new byte[]{1,3,1})
                && old.ExitOption is 1 or 2
                && old.ExitBody==Convert.ToBase64String(new byte[]{1,old.ExitOption.Value,1});
            if(old.ExitBody!=body&&!confirmation)return Reject("Settlement exit conflicts with its original option");
            var replayAssets=await ReadAssetsAsync(context,account,token);
            if(confirmation)
            {
                if(old.ExitOption==1)old.MarkNextTaskConfirmed();
                return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                    LocalDungeonSettlementStatus.ExitConfirmed,account,run,old,replayAssets));
            }
            var returned=new LocalRevivalOutcome(LocalRevivalStatus.Returned,account,replayAssets,run);
            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.ExitReplay,account,run,old,replayAssets){Return=returned,MenuFatigue=retryFatigue});
        }
        await entryStore.ValidateLocalCharacterAsync(account,token);
        var before=await ReadAssetsAsync(context,account,token);
        ushort boss=run.WeiyangEntry is not null?LocalWeiyangCompletion.RequireClear(account,before,run):LocalRubyCurse.Supported(run.Definition?.Id??0)
            ?LocalRubyCurse.RequireClear(account,before,run):LocalWatcherRules.Supported(run.Definition?.Id??0)
                ?LocalWatcherRules.RequireClear(account,before,run):LocalWisdomRules.RequireClear(account,before,run);
        if(retryFatigue==0
            && run.Definition?.MaterialEntryCost?.TryPlanAdmission(before,now,fatigueAvailable:false,out _,out _,out _)!=true)
            return Reject("No fatigue available for a special dungeon retry");
        if(command.Action==2)return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
            LocalDungeonSettlementStatus.ChoicePreview,account,run,old,before));
        // A retry must not discard the cleared room and its remaining drops when
        // this run spent the last pass, guide stones or Terminal Guide gauge.
        if(command.Option==0 && run.WeiyangEntry is null
            && run.Definition?.Id is LocalWisdomRules.Dungeon or LocalWatcherRules.Dungeon or LocalWatcherRules.EndGuide
            && LocalDungeonSettlementRules.Rechallenge(account.Selected!,before,run.Definition,now)!=LocalDungeonRechallengeStatus.Allowed)
            return Reject("Special dungeon retry requires the current entry materials or pass and any required gauge");
        // This is an exit projection, never a fabricated result/card receipt.
        var state=new LocalDungeonSettlementState(run.Owner,run.Epoch,run.CharacterId,run.RunId,boss)
            {ExitOption=command.Option,ExitBody=body,ExitDungeon=run.Definition!.Id,ExitGate=run.Gate,ExitDifficulty=run.Definition.Difficulty,
                WeiyangReservedReturn=run.WeiyangEntry is not null&&command.WeiyangReservedReturn,
                WeiyangExit=run.WeiyangEntry is not null,ResultSent=run.WeiyangEntry is not null&&old?.Current(account,run)==true&&old.ResultSent};
        // Pass only the already-read candidate to the nested return operation;
        // this context is not published, and the return still owns its transaction.
        var returnContext=context with {Snapshot=context.Snapshot with
            {Modules=(context.Snapshot.Modules??ImmutableDictionary<Type,IModuleState>.Empty).SetItem(typeof(LocalAssetsSnapshot),before)}};
        var inner=await next.ExecuteAsync(new LocalDungeonReturnCommand(),returnContext,token);
        CommandEffect Project(CommandEffect effect)
        {
            if(effect.Outcome is not LocalRevivalOutcome returned||returned.Result!=LocalRevivalStatus.Returned)
                return Reject("The special dungeon town return did not commit");
            // Retry/select-next continue with real15/16 and no C35. Do not leave the
            // special-channel lobby waiting for a position confirmation that never comes.
            if(command.Option is 0 or 1)returned=returned with {Recovery=null,Channel=null};
            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Exited,
                returned.Account,returned.Run,state,returned.Assets,Apply:true){Return=returned,MenuFatigue=retryFatigue});
        }
        return inner.Prepared is {} prepared?new("LocalDungeonSettlement",Prepared:new ExitPrepared(prepared,Project)):Project(inner);
    }
    private async ValueTask<CommandEffect> WeiyangResultAsync(SessionCommand command,CommandContext context,
        LocalAccountSnapshot account,LocalDungeonState run,LocalDungeonSettlementState? old,CancellationToken token)
    {
        CommandEffect Reject(string reason)=>new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Rejected,account,run,old,Reason:reason));
        var pending=context.Snapshot.Get<LocalDungeonPendingConfirmationState>();
        if(command is LocalDungeonDrainWeiyangResultCommand drain)
        {
            if(drain.RunId!=run.RunId||pending?.Current(account,run)!=true||pending.WeiyangResult is null)
                return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                    LocalDungeonSettlementStatus.ConfirmationSkipped,account,run,old,Reason:"No current loaded Weiyang result to drain"));
            command=pending.WeiyangResult;
        }
        bool tryPending=command is LocalDungeonTryConfirmPendingCommand;
        if(tryPending&&(pending?.Current(account,run)!=true||pending.Confirmations.IsDefaultOrEmpty))
            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                LocalDungeonSettlementStatus.ConfirmationSkipped,account,run,old,Reason:"No current Weiyang Boss confirmation"));
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        var durable=await entryStore.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);
        if(durable.Selected?.Id!=account.Selected?.Id||durable.Selected?.Revision!=account.Selected?.Revision)throw new LocalEntryLeaseException();
        var assets=await ReadAssetsAsync(context,account,token);
        _=LocalWeiyangEntryRules.RequireCommitted(account,assets,run);
        var proofRun=run.Phase==LocalDungeonPhase.Loading?run with {Phase=LocalDungeonPhase.Ready}:run;
        bool currentPending=pending?.Current(account,run,allowLoading:true)==true;
        LocalDungeonPendingConfirmationState Queue()=>currentPending?pending!:new(run.Owner,run.Epoch,run.CharacterId,
            run.RunId,run.Room!.X,run.Room.Y,run.Room.MapId,run.Definition!.ResourceHash,run.DeathCycle,[]);
        var confirmation=command as LocalDungeonBossConfirmationCommand;
        if(tryPending)
        {
            if(pending!.Confirmations.Length!=1) return Reject("Weiyang pending confirmation must name its unique Boss");
            var saved=pending.Confirmations[0];
            confirmation=new(saved.Actor,BinaryPrimitives.ReadUInt16LittleEndian(saved.CompleteBody.AsSpan()),saved.CompleteBody){Sequence=saved.Sequence};
        }
        if(confirmation is not null)
        {
            var confirmationRun=run;ushort? committedBoss=null;
            if(run.DungeonCleared)
            {
                committedBoss=LocalWeiyangCompletion.RequireClear(account,assets,proofRun);
                if(confirmation.Actor==committedBoss)confirmationRun=proofRun with {Room=LocalWeiyangCompletion.BossRoom(run)};
            }
            var target=LocalDungeonSettlementRules.ConfirmationTarget(account,assets,confirmationRun,confirmation);
            if(target is not {Type:3,BlocksRoom:true,Dummy:false,NativeSpawnIndex:null,AiScriptIndex:null})
                return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.ObjectConfirmed,
                    account,run,old,assets){ConfirmationActor=confirmation.Actor});
            var room=confirmationRun.Room??run.Definition!.Start;
            if(room.X!=run.Definition!.BossX||room.Y!=run.Definition.BossY)
                return Reject("Weiyang Boss confirmation is outside its final room");
            var saved=currentPending?pending!.Confirmations.SingleOrDefault():null;
            bool replaceMirror=saved is {PartyMirror:true}&&!confirmation.PartyMirror&&!tryPending;
            if(saved is not null&&(saved.Actor!=confirmation.Actor||!replaceMirror&&!confirmation.PartyMirror
                &&!saved.CompleteBody.AsSpan().SequenceEqual(confirmation.CompleteBody.AsSpan())))
                return Reject("Weiyang Boss confirmation conflicts with its pending complete input");
            if(!run.DungeonCleared||run.Phase==LocalDungeonPhase.Loading)
            {
                if(tryPending)return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                    LocalDungeonSettlementStatus.ConfirmationSkipped,account,run,old,assets,Reason:"Awaiting committed Weiyang final-room clear"));
                var queued=Queue() with {Confirmations=[new(confirmation.Actor,confirmation.CompleteBody)
                    {Sequence=confirmation.Sequence,PartyMirror=confirmation.PartyMirror}]};
                return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.PendingConfirmation,
                    account,run,old,assets,Apply:saved is null||replaceMirror){ConfirmationActor=confirmation.Actor,PendingConfirmation=queued});
            }
            ushort boss=committedBoss??LocalWeiyangCompletion.RequireClear(account,assets,run);
            if(confirmation.Actor!=boss)return Reject("Weiyang confirmation differs from its committed final Boss");
            bool first=old?.Current(account,run)!=true;
            var state=first?new LocalDungeonSettlementState(run.Owner,run.Epoch,run.CharacterId,run.RunId,boss):old;
            // N115's clear flag and N31 start the native C46 producer. This is
            // a projection of permanent clear facts, with no ordinary rewards.
            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                first?LocalDungeonSettlementStatus.Entered:LocalDungeonSettlementStatus.EntryReplay,
                account,run,state,assets,Apply:first||currentPending)
                {ConfirmationActor=boss,PendingConfirmation=currentPending&&pending!.WeiyangResult is not null
                    ?pending with {Confirmations=[]}:LocalDungeonPendingConfirmationState.Empty});
        }
        if(command is LocalDungeonPlayResultCommand play)
        {
            int length=play.CompleteBody.Length;
            if(length<42||length>46+7*byte.MaxValue||(length-42)%7!=0&&(length-46)%7!=0||play.CompleteBody[10]!=play.RankPoint)
                return Reject("Weiyang C46 shape is unsupported");
            ushort boss=LocalWeiyangCompletion.RequireClear(account,assets,proofRun);
            bool first=old?.Current(account,run)!=true||!old.ResultSent;
            var saved=currentPending?pending!.WeiyangResult:null;
            if(first&&saved is not null&&(saved.RankPoint!=play.RankPoint||!saved.CompleteBody.AsSpan().SequenceEqual(play.CompleteBody.AsSpan())))
                return Reject("Weiyang result conflicts with its queued complete input");
            if(first&&run.Phase==LocalDungeonPhase.Loading)
                return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.ResultDeferred,
                    account,run,old,assets,Apply:saved is null){PendingConfirmation=Queue() with {WeiyangResult=saved??play}});
            var state=first?new LocalDungeonSettlementState(run.Owner,run.Epoch,run.CharacterId,run.RunId,boss,ResultSent:true):old;
            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.WeiyangCompleted,
                account,run,state,assets,Apply:first){NoResultRankPoint=play.RankPoint,PendingConfirmation=LocalDungeonPendingConfirmationState.Empty});
        }
        if(old?.Current(account,run)==true&&old.ResultSent&&command is LocalDungeonCardScrollCommand or LocalDungeonCardLayoutCommand)
        {
            _=LocalWeiyangCompletion.RequireClear(account,assets,proofRun);
            bool client110=command is LocalDungeonCardScrollCommand {Client110Bridge:true} or LocalDungeonCardLayoutCommand {Client110Bridge:true};
            if(client110&&run.Phase==LocalDungeonPhase.Ready)
            {
                // 110CN PVF declares all 656 Weiyang dungeons with RewardCard=0, ResultBoard=1.
                // Native ACK69 (0x143f5fb10) advances ResultUI::SetState(2) and ACK70 (0x143f57a10) + N261([5]) enables Return-to-Town.
                return CardWindow(new(command is LocalDungeonCardScrollCommand?LocalDungeonSettlementStatus.Scroll:LocalDungeonSettlementStatus.Layout,
                    account,run,old,assets) { Rechallenge=command is LocalDungeonCardLayoutCommand?LocalDungeonRechallengeStatus.EntryCostUnavailable:null });
            }
            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.RetiredWindow,
                account,run,old,assets,Reason:"Weiyang PVF has no card window"));
        }
        return Reject("Weiyang PVF disables ordinary result rewards and cards");
    }
    internal static LocalDungeonState CardDrawRun(LocalDungeonState run,ushort characterId)
    {
        if(run.SharedPartyGeneration==Guid.Empty&&run.GuildParty is null&&run.PartyCombatMembers.IsDefaultOrEmpty)
            return run;
        return run with {Seed=DerivePartyMemberCardSeed(run.RunId,run.Seed,characterId)};
    }
    internal static uint DerivePartyMemberCardSeed(Guid runId,uint baseSeed,ushort characterId)
    {
        ReadOnlySpan<byte> domain="Serve100.PartyMemberCardSeed/v1"u8;
        Span<byte> input=stackalloc byte[domain.Length+22];
        domain.CopyTo(input);
        runId.TryWriteBytes(input.Slice(domain.Length,16));
        BinaryPrimitives.WriteUInt32LittleEndian(input.Slice(domain.Length+16,4),baseSeed);
        BinaryPrimitives.WriteUInt16LittleEndian(input.Slice(domain.Length+20,2),characterId);
        Span<byte> hash=stackalloc byte[32];
        SHA256.HashData(input,hash);
        uint derived=BinaryPrimitives.ReadUInt32LittleEndian(hash);
        return derived==0?1u:derived;
    }
    private static bool SameSettlementInputExceptBody(LocalDungeonSettlementReceiptInput a,LocalDungeonSettlementReceiptInput b)
        =>a.Version==b.Version&&a.Owner==b.Owner&&a.Epoch==b.Epoch&&a.CharacterId==b.CharacterId
        &&a.RunId==b.RunId&&a.Dungeon==b.Dungeon&&a.Maze==b.Maze&&a.BossMap==b.BossMap
        &&a.BossActor==b.BossActor&&a.ResourceHash==b.ResourceHash&&a.ElapsedMilliseconds==b.ElapsedMilliseconds
        &&a.MonsterExperienceTotals.SequenceEqual(b.MonsterExperienceTotals)
        &&(a.NamedExperience is null&&b.NamedExperience is null
            ||a.NamedExperience is {} an&&b.NamedExperience is {} bn&&an.SequenceEqual(bn))
        &&Equals(a.Oculus,b.Oculus);
    private sealed class ExitPrepared(IPreparedCommandEffect inner,Func<CommandEffect,CommandEffect> project) : IPreparedCommandEffect
    {
        public CommandEffect Success { get; }=project(inner.Success);
        public CommandEffect? Commit(){var failure=inner.Commit();return failure is null?null:project(failure);}
        public void Dispose()=>inner.Dispose();
    }
}
