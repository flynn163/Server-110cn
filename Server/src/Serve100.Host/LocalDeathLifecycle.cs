using System.Diagnostics;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

// One cancellable clock per admitted game connection. It submits through
// the existing session queue and never owns or mutates a gameplay snapshot.
public sealed class LocalDeathLifecycle(IConnectionLifecycle inner,ILocalOculusCatalog? oculus=null,TimeProvider? timeProvider=null,
    ILocalDungeonDropCatalog? dropSource=null,int maximumConnections=2,LocalBlackExileModule? raids=null,
    LocalEvildomWarHost? evildomWar=null,LocalEvildomChallengeHost? evildomChallenge=null,LocalGuildDungeonModule? guildDungeons=null,
    LocalPartyWorld? parties=null,Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid=null,
    ILocalCommerceCatalog? commerce=null) : IConnectionLifecycle
{
    private readonly int _maximumConnections=maximumConnections is >=1 and <=128?maximumConnections
        :throw new ArgumentOutOfRangeException(nameof(maximumConnections));
    private readonly TimeProvider _time=timeProvider??TimeProvider.System;
    private sealed record Clock(CancellationTokenSource Cancellation,Task Task);
    private readonly Dictionary<Guid,Clock> _clocks=[];
    private readonly object _gate=new();
    public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
    {
        await inner.OpenedAsync(transport,context,token);
        if(transport!=TransportKind.Game)return;
        var cancellation=CancellationTokenSource.CreateLinkedTokenSource(token);
        lock(_gate)
        {
            if(_clocks.Count>=_maximumConnections || _clocks.ContainsKey(context.Session.Id)){cancellation.Dispose();throw new InvalidOperationException("Death clock admission capacity exceeded");}
            _clocks.Add(context.Session.Id,new(cancellation,Run(context,cancellation.Token)));
        }
    }
    public async ValueTask ClosedAsync(TransportKind transport,GameSession session)
    {
        Clock? clock=null;
        lock(_gate)if(_clocks.Remove(session.Id,out var found))clock=found;
        try
        {
            if(clock is not null)
            {clock.Cancellation.Cancel();try{await clock.Task;}finally{clock.Cancellation.Dispose();}}
        }
        finally{await inner.ClosedAsync(transport,session);}
    }
    public static async ValueTask<LocalDungeonLuckTickOutcome?> AdvanceLuckAsync(GameSession session,TimeProvider time,
        SemaphoreSlim existingGate,CancellationToken token=default)
    {
        await existingGate.WaitAsync(token);
        try
        {
            var current=session.Snapshot;var account=current.Get<LocalAccountSnapshot>();var luck=current.Get<LocalDungeonLuckClock>();
            if(!LocalDungeonLuckClock.Due(luck,account,time))return null;
            var result=await session.SubmitAsync(new LocalDungeonLuckTickCommand(account?.Selected?.Id??0,luck?.Timestamp??0),token);
            if(result.Outcome is not LocalDungeonLuckTickOutcome outcome||outcome.Status=="RolledBack")
                throw new InvalidOperationException("Luck timer failed; retire rather than repeatedly retrying a write");
            return outcome;
        }
        finally{existingGate.Release();}
    }
    private async Task Run(RouteContext context,CancellationToken token)
    {
        var projectionGate=LocalSessionProjectionGate.For(context.Session);
        Client110VillageElevator? village=null;
        var opened=_time.GetUtcNow();
        long fatigueDay=LocalProgressionRules.DayKey(opened);
        long nextTraceCheck=context.Client110Bridge?NextTraceReset(opened):long.MaxValue;
        long nextItemLockExpireCheck=0;
        static long NextTraceReset(DateTimeOffset now)=>LocalCashPurchaseLimits.Resolve(
            LocalCashPurchasePeriod.Weekly,now,null,LocalValorTraceTrade.WeeklyResetDay).Reset;
        using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        try
        {
            while(await timer.WaitForNextTickAsync(token))
            {
                var now=_time.GetUtcNow();
                long nowUnix=now.ToUnixTimeSeconds();
                long currentDay=LocalProgressionRules.DayKey(now);
                if(nowUnix>=nextTraceCheck)
                {
                    await projectionGate.WaitAsync(token);
                    try
                    {
                        bool refreshed=await Client110AssetsSkillsModule.RefreshValorTracesAsync(context,0,now,commerce?.ValorTraceTrade,token);
                        nextTraceCheck=refreshed?NextTraceReset(now):nowUnix+5;
                    }
                    finally{projectionGate.Release();}
                }
                if(context.Client110Bridge&&nowUnix>=nextItemLockExpireCheck)
                {
                    var lockSnap=context.Session.Snapshot;
                    if(LocalItemLockRules.HasExpiredUnlock(lockSnap.Get<LocalAccountSnapshot>(),lockSnap.Get<LocalAssetsSnapshot>(),nowUnix))
                    {
                        await projectionGate.WaitAsync(token);
                        try
                        {
                            bool settled=await Client110AssetsSkillsModule.SettleExpiredItemLocksAsync(context,0,now,token);
                            nextItemLockExpireCheck=settled?0:nowUnix+2;
                        }
                        finally{projectionGate.Release();}
                    }
                }
                if(!context.Client110Bridge&&currentDay>fatigueDay)
                {
                    fatigueDay=currentDay;
                    await projectionGate.WaitAsync(token);
                    try
                    {
                        var selected=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
                        if(selected is {Gameplay.Initialized:true}&&selected.Gameplay.Progression.FatigueDay<currentDay)
                        {
                            var heartbeat=await LocalFatigueItemModule.HeartbeatAsync(context,selected.Id,token);
                            await LocalFatigueItemModule.ProjectRefreshAsync(heartbeat,context,0,token);
                        }
                    }
                    finally{projectionGate.Release();}
                }
                await LocalCrystalCycleModule.AdvanceAsync(context,_time,token);
                if(!context.Client110Bridge&&evildomWar is not null&&await evildomWar.TickAsync(context,token))continue;
                if(!context.Client110Bridge&&evildomChallenge is not null&&await evildomChallenge.TickAsync(context,token))continue;
                if(raids is not null)await raids.TickAsync(context,token);
                var snapshot=context.Session.Snapshot;
                if(context.Client110Bridge&&snapshot.Get<LocalDungeonState>() is
                    {Phase:LocalDungeonPhase.Ready,Scene.MapId:16408,VillageElevator:{} elevator} villageRun)
                {
                    if(village?.RunId!=villageRun.RunId)village=new(villageRun.RunId);
                    if(village.Due(elevator,_time.GetUtcNow()))
                    {
                        await projectionGate.WaitAsync(token);
                        try
                        {
                            snapshot=context.Session.Snapshot;
                            if(snapshot.Get<LocalDungeonState>() is {} current)
                                await village.ProjectAsync(context,current,_time.GetUtcNow(),token);
                        }
                        finally{projectionGate.Release();}
                    }
                }
                var luckClock=snapshot.Get<LocalDungeonLuckClock>();
                var account=snapshot.Get<LocalAccountSnapshot>();
                if(guildDungeons is not null&&snapshot.Get<LocalDungeonState>() is {} guildRun&&(guildRun.GuildParty?.Matches(guildRun)==true||LocalOperationHopeAdmission.IsSharedCombatRun(guildRun)))
                {
                    await guildDungeons.TickAsync(context,dropSource?.LuckPolicy is not null&&LocalDungeonLuckClock.Due(luckClock,account,_time),token);
                    continue;
                }
                if(dropSource?.LuckPolicy is not null&&LocalDungeonLuckClock.Due(luckClock,account,_time))
                {
                    await AdvanceLuckAsync(context.Session,_time,projectionGate,token);
                    snapshot=context.Session.Snapshot;
                }
                bool sharedRuntime=snapshot.Get<LocalRaidSharedPlayerProjection>() is {Active:true};
                if(!sharedRuntime&&LocalRaidClockRules.Due(snapshot,_time) is not null)
                {
                    var raidOutcome=await LocalRaidLiveProjection.AdvanceClockAsync(context.Session,_time,
                        LocalRevivalModule.ProjectionGate(context.Session),context.SendAsync,0,token);
                    if(raidOutcome is {Result:LocalRaidClockStatus.Rejected})
                        throw new InvalidOperationException("Raid clock requires a missing real consumer: "+raidOutcome.Reason);
                    if(raidOutcome is {Result:LocalRaidClockStatus.Advanced})
                        await context.RecordResultAsync("LocalRaidClockAdvanced",
                            $"stageVersion={raidOutcome.Execution!.Stage.Version}; liveStageNotices=N570_N573_FROM_ORDERED_PLAN; UI=NOT_OBSERVED");
                    snapshot=context.Session.Snapshot;
                }
                // One shared clock owns run death/return and phase expiry.
                // A per-connection expiry must not end or mutate its mirror.
                if(sharedRuntime)continue;
                var party=snapshot.Get<LocalOculusState>();
                var run=LocalOculusSceneRules.EffectiveRun(party,snapshot.Get<LocalDungeonState>());
                bool ritualDue=oculus is not null&&run is {DungeonCleared:false}&&party is
                    {Phase:LocalOculusPhase.Running,Ritual:{} ritual}&&party.PartyId==run.RunId
                    &&LocalOculusRitualRules.Progress(ritual,_time.GetTimestamp())!=party.PrayerProgress;
                bool countdownDue=oculus is not null&&party is {Phase:LocalOculusPhase.Starting}
                    &&LocalOculusStartRules.Due(party,_time.GetTimestamp(),_time.TimestampFrequency);
                var card=snapshot.Get<LocalDungeonSettlementState>();
                bool cardDue=LocalDungeonSettlementRules.CardTimeoutDue(card,run,_time);
                bool abaddonDue=LocalAbaddonMechanicsRules.Due(run,_time.GetTimestamp(),_time.TimestampFrequency);
                if(run?.Death is null&&!ritualDue&&!countdownDue&&!cardDue&&!abaddonDue)continue;
                bool sharedPartyDeathManaged=false;
                if(run is {Death:not null,RunId:var sharedRunId}&&sharedRunId!=Guid.Empty
                    &&!LocalAbaddonMechanicsRules.Failed(run)&&run.ExileEntry is null&&run.BlackPurgatoryEntry is null
                    &&HasSharedPartyRunPeers(parties,context,sharedRunId))
                {
                    sharedPartyDeathManaged=true;
                    await TryExpireSharedPartyDeathAsync(parties,context,sharedRunId,Stopwatch.GetTimestamp(),Stopwatch.Frequency,token,bakalRaid);
                }
                if(sharedPartyDeathManaged&&!ritualDue&&!countdownDue&&!cardDue&&!abaddonDue)continue;
                await projectionGate.WaitAsync(token);
                try
                {
                    if(abaddonDue)
                    {
                        var tick=await context.Session.SubmitAsync(new LocalAbaddonClockCommand(run!.RunId),token);
                        if(tick.Outcome is LocalRevivalOutcome returned)
                        {
                            if(context.Client110Bridge)await Client110DungeonModule.ProjectRevivalAsync(returned,context,0,42,token);
                            else await LocalRevivalModule.SendAsync(returned,context,0,42,token);
                        }
                        else if(tick.Outcome is not LocalAbaddonMechanicsOutcome {Status:"Failed" or "Ignored"})
                            throw new ProtocolException("Abaddon clock failed to commit its current failure or return");
                    }
                    if(cardDue)
                    {
                        var result=await context.Session.SubmitAsync(new LocalDungeonCardTimeoutCommand(card!.RunId,card.FreeCardOpenedAt!.Value){Client110Bridge=context.Client110Bridge},token);
                        if(result.Outcome is not LocalDungeonSettlementOutcome outcome)
                            throw new ProtocolException("Card timer has no current settlement owner");
                        if(outcome.Result==LocalDungeonSettlementStatus.FreeCard)
                        {
                            uint dungeon=outcome.Run.Definition?.Id??0;
                            if(context.Client110Bridge)
                            {
                                await Client110DungeonModule.ProjectFreeCardAsync(outcome,context,0,token);
                                await Client110DungeonModule.SendRechallengeIfPresentAsync(outcome,context,0,token);
                                if(LocalDungeonSpecialRewardRules.Supported(dungeon)||LocalOculusRewardRules.Supported(dungeon))
                                    await Client110DungeonModule.ProjectSpecialRewards110Async(context,0,token,dungeon);
                            }
                            else
                            {
                                await LocalDungeonSettlementModule.ProjectFreeCardAsync(outcome,context,0,token);
                                if(LocalDungeonSpecialRewardRules.Supported(dungeon)||LocalOculusRewardRules.Supported(dungeon))
                                    await LocalDungeonSpecialRewardsModule.ProjectAsync(context,0,token,dungeon);
                            }
                            await context.RecordResultAsync("LocalDungeonSettlementAutomaticFreeCard",$"run={outcome.Run.RunId}; UI=NOT_OBSERVED");
                        }
                        else if(outcome.Result==LocalDungeonSettlementStatus.CardTimeoutBlocked)
                            await context.RecordResultAsync("LocalDungeonSettlementAutomaticFreeCardBlocked",$"run={outcome.Run.RunId}; reason={outcome.Reason}; UI=NOT_OBSERVED");
                        else if(outcome.Result!=LocalDungeonSettlementStatus.CardTimeoutSkipped)
                            throw new ProtocolException("Card timer stopped: "+outcome.Result+"; "+outcome.Reason);
                    }
                    if(ritualDue||countdownDue)
                    {
                        var tick=await context.Session.SubmitAsync(new LocalOculusClockCommand(party!.PartyId),token);
                        if(tick.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryStarted} started)
                        {
                            if(context.Client110Bridge)
                                await LocalOculusModule.SendEntry110Async(started,context,0,acknowledgeEntry:false,token,sendPreparationN27:true);
                            else
                                await LocalDungeonFlow.SendAutomaticEntryAsync(started,context,token);
                        }
                        if(tick.Outcome is LocalOculusOutcome outcome)
                        {
                            if(countdownDue&&outcome is {Result:LocalOculusStatus.Failed,Apply:false})
                            {
                                var stopped=await context.Session.SubmitAsync(new LocalOculusFailCommand
                                    {ExpectedStartingPartyId=party!.PartyId},token);
                                outcome=stopped.Outcome as LocalOculusOutcome
                                    ??throw new ProtocolException("Oculus countdown rollback lacks its fenced cancellation");
                            }
                            await LocalOculusModule.SendAsync(outcome,oculus!,context,0,null,token);
                            if(outcome.Result==LocalOculusStatus.Rejected)
                                throw new InvalidOperationException("Oculus ritual ending failed; the connection clock cannot retry a durable operation indefinitely");
                        }
                    }
                    // A timed-out ritual may already have torn the dungeon
                    // down. Read the now-published death owner again.
                    run=context.Session.Snapshot.Get<LocalDungeonState>();
                    if(!sharedPartyDeathManaged&&run?.Death is not null&&!LocalAbaddonMechanicsRules.Failed(run)
                        &&run.ExileEntry is null&&run.BlackPurgatoryEntry is null)
                    {
                        var beforeAssets=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                        uint expiredDungeonId=run.Definition?.Id??0u;
                        Guid expiredRunId=run.RunId;
                        var result=await context.Session.SubmitAsync(new LocalDeathExpiryCommand(run.RunId,run.DeathCycle),token);
                        if(result.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned or LocalRevivalStatus.Revived} outcome)
                        {
                            if(context.Client110Bridge)await Client110DungeonModule.ProjectRevivalAsync(outcome,context,0,42,token,beforeAssets);
                            else await LocalRevivalModule.SendAsync(outcome,context,0,42,token);
                            if(outcome.Result==LocalRevivalStatus.Returned&&bakalRaid is not null&&Client110BakalRaidModule.IsBakalDungeon(expiredDungeonId))
                                await bakalRaid.HandleDungeonDeathReturnAsync(context,expiredDungeonId,expiredRunId,token);
                        }
                        else if(result.Outcome is LocalOculusOutcome returned)
                        {
                            await LocalOculusModule.SendAsync(returned,oculus??throw new ProtocolException("Oculus death clock lacks its prepared catalog"),context,0,null,token);
                            if(returned.Result==LocalOculusStatus.Rejected)
                                throw new InvalidOperationException("Oculus death return failed; the clock cannot retry a durable operation indefinitely");
                        }
                    }
                }
                finally{projectionGate.Release();}
            }
        }
        catch(OperationCanceledException) { }
        catch(Exception ex)
        {
            // An uncertain COMMIT already retires GameSession. A transport or
            // other clock fault also retires this owner instead of retrying fees.
            context.Session.Cancel();
            await context.RecordResultAsync("LocalDeathClockStopped",ex.GetType().Name);
        }
    }

    private static (List<(GameSession Session,LocalDungeonState Run)> ActiveMembers,GameSession? GateAnchor) CollectSharedRunMembers(
        LocalPartyWorld? parties,
        RouteContext context,
        Guid runId)
    {
        var activeMembers=new List<(GameSession Session,LocalDungeonState Run)>(4);
        if(runId==Guid.Empty)
            return (activeMembers,null);

        var seen=new HashSet<Guid>();
        GameSession? partyLeader=null;

        void TryAdd(GameSession session)
        {
            if(!seen.Add(session.Id)||!session.Snapshot.Active)
                return;
            var memberRun=session.Snapshot.Get<LocalDungeonState>();
            if(memberRun is {Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready}&&memberRun.RunId==runId)
                activeMembers.Add((session,memberRun));
        }

        if(parties is not null&&LocalPartyModule.CaptureScope(context.Session,context.ChannelId,ready:false) is {} self
            &&parties.For(self) is {} roster)
        {
            foreach(var member in roster.Members)
            {
                if(member.Identity.Session.Id==roster.Leader)
                    partyLeader=member.Identity.Session;
                TryAdd(member.Identity.Session);
            }
        }

        TryAdd(context.Session);
        if(context.OnlinePeers?.Invoke() is {} peers)
        {
            foreach(var peer in peers)
                TryAdd(peer.Session);
        }

        if(activeMembers.Count==0)
            return (activeMembers,null);

        GameSession anchor=partyLeader is not null&&activeMembers.Any(m=>m.Session.Id==partyLeader.Id)
            ? partyLeader
            : activeMembers.OrderBy(m=>m.Session.Id).First().Session;
        return (activeMembers,anchor);
    }

    internal static bool HasSharedPartyRunPeers(LocalPartyWorld? parties,RouteContext context,Guid runId)
    {
        var (activeMembers,_)=CollectSharedRunMembers(parties,context,runId);
        return activeMembers.Count>=2;
    }

    /// <summary>
    /// 多人组队共享 RunId（涵盖普通组队、110CN 军团/开战、巴卡尔攻坚队小队等全部组队副本）的团灭判定与全队同步回城：
    /// 只要队内还有任一同副本在线成员存活、已通关、或 10 秒倒计时未到期，死亡成员继续留在副本观战，绝不单人踢回基地/城镇；
    /// 仅当同副本全体在线成员全部阵亡且倒计时全部到期（全队团灭）时，同步全队执行 LocalDeathExpiryCommand 并安全推送回城帧。
    /// </summary>
    internal static async ValueTask<bool> TryExpireSharedPartyDeathAsync(
        LocalPartyWorld? parties,
        RouteContext context,
        Guid runId,
        long now,
        long frequency,
        CancellationToken token,
        Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid=null)
    {
        var (initialMembers,gateAnchor)=CollectSharedRunMembers(parties,context,runId);
        if(initialMembers.Count<2||gateAnchor is null)
            return false;

        var leaderGate=LocalSessionProjectionGate.For(gateAnchor);
        await leaderGate.WaitAsync(token);
        try
        {
            var (activeMembers,_)=CollectSharedRunMembers(parties,context,runId);
            if(activeMembers.Count<2)
                return false;

            // 任一在线同副本队友仍存活、副本已通关、或死亡 10 秒倒计时未满 -> 不触发团灭，阵亡者留在副本内观战
            foreach(var (_,memberRun) in activeMembers)
            {
                if(memberRun.DungeonCleared||memberRun.Death is null||!LocalRevivalRules.Due(memberRun,now,frequency))
                    return false;
            }

            // 全员阵亡且全部到期 -> 全队同步团灭回城
            uint wipedDungeonId=activeMembers[0].Run.Definition?.Id??0u;
            var peers=context.OnlinePeers?.Invoke();
            bool anyReturned=false;
            foreach(var (session,memberRun) in activeMembers)
            {
                var beforeAssets=session.Snapshot.Get<LocalAssetsSnapshot>();
                var result=await session.SubmitAsync(new LocalDeathExpiryCommand(memberRun.RunId,memberRun.DeathCycle),token);
                if(result.Outcome is not LocalRevivalOutcome {Result:LocalRevivalStatus.Returned or LocalRevivalStatus.Revived} outcome)
                    continue;
                anyReturned=true;

                if(session==context.Session)
                {
                    if(context.Client110Bridge)await Client110DungeonModule.ProjectRevivalAsync(outcome,context,0,42,token,beforeAssets);
                    else await LocalRevivalModule.SendAsync(outcome,context,0,42,token);
                    continue;
                }

                RouteContext? recipient=peers?.FirstOrDefault(p=>p.Session==session);
                if(recipient is null)continue;
                var frames=new List<byte[]>();
                var capture=recipient with
                {
                    SendAsync=(bytes,_)=>{frames.Add(bytes);return ValueTask.CompletedTask;},
                    RecordResultAsync=(_,_)=>ValueTask.CompletedTask
                };
                if(recipient.Client110Bridge)await Client110DungeonModule.ProjectRevivalAsync(outcome,capture,0,42,token,beforeAssets);
                else await LocalRevivalModule.SendAsync(outcome,capture,0,42,token);
                if(frames.Count==0)continue;
                if(recipient.TrySendBatch is not null)
                    recipient.TrySendBatchChunked(frames,()=>recipient.Session.Snapshot.Active);
                else if(recipient.Session.Snapshot.Active)
                    foreach(byte[] frame in frames)
                        await recipient.SendAsync(frame,token);
            }
            if(anyReturned&&bakalRaid is not null&&Client110BakalRaidModule.IsBakalDungeon(wipedDungeonId))
                await bakalRaid.HandleDungeonDeathReturnAsync(context,wipedDungeonId,runId,token);
            return anyReturned;
        }
        finally{leaderGate.Release();}
    }
}
