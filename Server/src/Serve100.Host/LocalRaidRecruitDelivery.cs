using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Finite recipient delivery work, not online-player or recruiting
/// authority. Shared Game publication never waits for this network work.</summary>
public sealed partial class LocalRaidRecruitDelivery:IConnectionLifecycle,IAsyncDisposable
{
    private static readonly AsyncLocal<LocalRaidRecruitDelivery?> CurrentScope=new();
    private static readonly ConditionalWeakTable<LocalPlayerConnections,LocalRaidRecruiting> ConnectionRecruiters=new();
    internal static LocalRaidRecruiting? ResolveRecruiting(RouteContext context,LocalRaidRecruitDelivery? explicitDelivery=null)
    {
        if(explicitDelivery is not null)return explicitDelivery._recruiting;
        if(CurrentScope.Value is {} scoped)return scoped._recruiting;
        return context.Players is {} players&&ConnectionRecruiters.TryGetValue(players,out var bound)?bound:null;
    }
    private sealed record Request(LocalRaidRecruitPending Pending,ushort Sequence,CancellationToken Token,
        TaskCompletionSource<bool> Completion);
    private sealed record SentInfo(LocalPlayerIdentity Identity,byte[] Body,byte[]? Details);
    private sealed record Baseline(LocalPlayerIdentity Identity,ushort Town,ushort Area,LocalSceneTransition? Transition);
    private sealed record LobbyReturn(LocalPlayerIdentity Identity,LocalChannelState Channel);
    // Each recipient retains at most quota Info frames, quota request IDs, two
    // bounded raid and party roster references, one list baseline and one refresh bit. Queue entries hold fixed
    // pending DTO references, never frame arrays or full character snapshots.
    private sealed class Recipient(RouteContext context)
    {
        public readonly object Gate=new();
        public readonly RouteContext Context=context;
        public readonly CancellationTokenSource Stop=new();
        public readonly Channel<byte> Wake=Channel.CreateBounded<byte>(new BoundedChannelOptions(1)
            {SingleReader=true,FullMode=BoundedChannelFullMode.DropWrite,AllowSynchronousContinuations=false});
        public readonly Queue<Request> Requests=[];
        public readonly Dictionary<ushort,SentInfo> Info=[];
        public readonly Dictionary<string,Guid> Requested=new(StringComparer.Ordinal);
        public LocalPlayerIdentity? Identity;
        public LocalSharedRaid? OwnRaid,PreviousRaid;
        public LocalSharedRaidParty? OwnParty,PreviousParty;
        public SharedReceipt? Shared;
        public LocalRaidCampInvitation? CampInvitation;
        public BiddingReceipt? Bidding;
        public Baseline? Baseline;
        public LobbyReturn? Return;
        public Task? Retirement,ConnectionRetirement;
        public NativePeerReceipt? PeerTransport;
        public byte[]? List;
        public bool Refresh,Closing,StopRequested;
        public Guid? TownSceneReadyRun;
        public long ScheduledWakeTick;
        public int InTransportSend;
        public int TransportSendTimedOut;
        public Task Worker=Task.CompletedTask;
    }
    private readonly object _gate=new();
    private readonly Dictionary<GameSession,Recipient> _recipients=[];
    private readonly LocalPlayerConnections _players;
    private readonly LocalRaidRecruiting _recruiting;
    private readonly IConnectionLifecycle _inner;
    private readonly int _queueCapacity;
    private readonly TimeSpan _sendTimeout;
    private readonly IClient110ChnWeeklyMissionStore? _weeklyMissions;
    private bool _stopping;
    private Task? _stopTask;
    private readonly ILocalRaidRewardCountReader? _countReader;
    public LocalRaidRecruitDelivery(LocalPlayerConnections players,LocalRaidRecruiting recruiting,IConnectionLifecycle inner,
        int queueCapacity=32,TimeSpan? sendTimeout=null,ILocalRaidRewardCountReader? countReader=null,IClient110ChnWeeklyMissionStore? weeklyMissions=null)
    {
        if(queueCapacity is <1 or >1024)throw new ArgumentOutOfRangeException(nameof(queueCapacity));
        _countReader=countReader;
        _players=players;_recruiting=recruiting;_inner=inner;_queueCapacity=queueCapacity;
        _weeklyMissions=weeklyMissions;
        _sendTimeout=sendTimeout??TimeSpan.FromSeconds(15);
        if(_sendTimeout<=TimeSpan.Zero||_sendTimeout>TimeSpan.FromMinutes(1))throw new ArgumentOutOfRangeException(nameof(sendTimeout));
        ConnectionRecruiters.AddOrUpdate(players,recruiting);
    }
    internal async Task<LocalRaidRewardCounts?> ReadCountsAsync(RouteContext context,LocalAccountSnapshot account,CancellationToken token)
    {
        if(!context.Client110Bridge||_countReader is null)return null;
        try{return await _countReader.ReadRaidRewardCountsAsync(account,DateTimeOffset.UtcNow,token);}
        catch(LocalEntryLeaseException){return null;}
        catch(LocalEntryPersistenceException)
        {
            // A transient display failure must neither publish a false full quota nor interrupt reward delivery.
            await context.RecordResultAsync("RaidRewardCountsUnavailable","Retry on the next count refresh");
            return null;
        }
    }
    internal LocalRaidRecruiting Recruiting=>_recruiting;
    public int ActiveRecipients {get {lock(_gate)return _recipients.Count;}}
    internal bool HasPendingSettlement(GameSession session)=>_recruiting.Snapshot.Runtimes.Values.Any(runtime=>
        LocalRaidSharedSettlementGate.Pending(runtime)&&runtime.Reservation.Raid.Members.Any(member=>member.Identity.Session==session));
    public ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        =>_inner.OpenedAsync(transport,context,token);
    public async ValueTask ClosedAsync(TransportKind transport,GameSession session)
    {
        try {await RetireAsync(session);}
        finally {await _inner.ClosedAsync(transport,session);}
    }
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)yield return route.Key.Transport==TransportKind.Game
            ?new(route.Key,new AfterHandler(this,route.Value)):route;
    }
    private sealed class AfterHandler(LocalRaidRecruitDelivery owner,IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var priorScope=CurrentScope.Value;CurrentScope.Value=owner;
            try
            {
                var before=context.Session.Snapshot;long version=owner._recruiting.Snapshot.Version;
                var result=await inner.HandleAsync(packet,context,token);
                await owner.AfterAsync(context,before,version,packet.Opcode,token);
                if(packet.Opcode==35&&result.Outcome=="LocalEntryRaidMovementObserved")
                    await owner.ReplayGuideResultAsync(context,token);
                return result;
            }
            finally{CurrentScope.Value=priorScope;}
        }
    }
    private static bool Ready(LocalPlayerConnectionView view)=>view.Account.Phase==LocalEntryPhase.TownReady
        &&view.Channel is {Ready:true,Position:{}}&&LocalRaidLobbyRules.TryGetType(view.Channel.Kind,out _);
    private async ValueTask AfterAsync(RouteContext context,SessionSnapshot before,long previousVersion,ushort packetOpcode,CancellationToken token)
    {
        Recipient? recipient;lock(_gate)_recipients.TryGetValue(context.Session,out recipient);
        LocalPlayerIdentity? current=null;
        if(_players.TryGet(context.Session,out var view)&&Ready(view))
        {
            current=view.Identity;
            if(recipient is null)
            {
                lock(_gate)
                {
                    if(_stopping)return;
                    if(!_recipients.TryGetValue(context.Session,out recipient))
                    {
                        if(_recipients.Count>=_players.MaximumConnections)throw new InvalidOperationException("Raid recipient capacity exceeded");
                        recipient=new(context);_recipients.Add(context.Session,recipient);recipient.Worker=RunAsync(recipient);
                    }
                }
            }
        }
        LocalPlayerIdentity? old=null;
        if(recipient is not null)lock(recipient.Gate)old=recipient.Identity;
        if(old is not null&&old!=current)
        {
            // The handler already accepted the new selection/ready state. Its
            // caller's cancellation cannot cancel cleanup of the old binding.
            // Preserve Identity until joined cleanup succeeds, including errors.
            var retired=await _recruiting.RetireAsync(old,CancellationToken.None);
            if(retired.Status is not (LocalRaidRecruitStatus.Retired or LocalRaidRecruitStatus.RetireReplay))
                throw new InvalidOperationException("Old raid binding could not be retired");
        }
        if(recipient is not null)lock(recipient.Gate)recipient.Identity=current;
        var after=context.Session.Snapshot;
        if(current is not null&&after.Get<LocalChannelState>() is {Position:{} position} channel
            &&LocalRaidLobbyRules.TryGetType(channel.Kind,out byte raidType)&&raidType==3
            &&(old!=current||before.Get<LocalChannelState>()?.Position is not {} prior||!LocalTownRules.SameArea(prior,position))
            &&_recruiting.Snapshot.Memberships.TryGetValue(current.Account,out var binding)&&binding.Identity==current
            &&_recruiting.Snapshot.Runtimes.ContainsKey(binding.RaidId))
            await _recruiting.RefreshPreyBoardingAsync(current,token);
        if(after.Get<LocalRaidSharedTownRecovery>() is {Restored:true} restored
            &&before.Get<LocalRaidSharedTownRecovery>()!=restored&&recipient is not null)
        {
            lock(recipient.Gate)recipient.Refresh=true;
            recipient.Wake.Writer.TryWrite(1);
        }
        else if(packetOpcode is 35 or 623&&before.Get<LocalRaidSharedTownRecovery>() is {Restored:true} priorRestored
            &&after.Get<LocalRaidSharedTownRecovery>()==priorRestored&&recipient is not null
            &&priorRestored.Current(context.Session.Id,after))
        {
            bool wake=false;
            lock(recipient.Gate)
            {
                if(recipient.TownSceneReadyRun!=priorRestored.RunId)
                {
                    recipient.TownSceneReadyRun=priorRestored.RunId;
                    recipient.Refresh=true;
                    wake=true;
                }
            }
            if(wake)recipient.Wake.Writer.TryWrite(1);
        }
        var beforeChannel=before.Get<LocalChannelState>();
        var afterChannel=after.Get<LocalChannelState>();
        bool sceneChanged=beforeChannel is null||afterChannel is null
            ?!ReferenceEquals(beforeChannel,afterChannel)
            :!SameScene(beforeChannel,afterChannel);
        if(old!=current||previousVersion!=_recruiting.Snapshot.Version)
            Publish();
        else if(sceneChanged)
        {
            if(current is not null&&_recruiting.Snapshot.Memberships.ContainsKey(current.Account))Publish();
            else if(recipient is not null)WakeRecipient(recipient);
        }
        else if(!ReferenceEquals(before.Get<LocalAccountSnapshot>()?.Selected,after.Get<LocalAccountSnapshot>()?.Selected)
            &&current is not null&&recipient is not null&&_recruiting.Snapshot.Memberships.ContainsKey(current.Account))
        {
            WakeRecipient(recipient);
        }
    }
    private static void WakeRecipient(Recipient recipient)
    {
        lock(recipient.Gate){if(recipient.Closing)return;recipient.Refresh=true;}
        recipient.Wake.Writer.TryWrite(1);
    }
    /// <summary>One latest refresh slot per real recipient; this never waits for a socket.</summary>
    public void Publish()
    {
        Recipient[] recipients;lock(_gate)recipients=_recipients.Values.ToArray();
        foreach(var recipient in recipients)WakeRecipient(recipient);
    }
    private static void ScheduleWake(Recipient recipient,TimeSpan delay)
    {
        long waitMs=Math.Max(10L,(long)Math.Ceiling(delay.TotalMilliseconds));
        long targetTick=Environment.TickCount64+waitMs;
        CancellationToken stopToken;
        lock(recipient.Gate)
        {
            if(recipient.Closing)return;
            if(recipient.ScheduledWakeTick>0&&recipient.ScheduledWakeTick<=targetTick)return;
            recipient.ScheduledWakeTick=targetTick;
            stopToken=recipient.Stop.Token;
        }
        _=Task.Run(async()=>
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(waitMs),stopToken);
                lock(recipient.Gate)
                {
                    if(recipient.Closing||recipient.ScheduledWakeTick!=targetTick)return;
                    recipient.ScheduledWakeTick=0;
                    recipient.Refresh=true;
                }
                recipient.Wake.Writer.TryWrite(1);
            }
            catch(OperationCanceledException){}
            catch(ObjectDisposedException){}
        });
    }
    /// <summary>Required N7 is bounded and ordered on its recipient. A replay
    /// reuses a completed RequestId and cannot create another membership.</summary>
    internal async ValueTask<bool> InviteToCampPartyAsync(LocalRaidCampInvitation invite,uint peer,ushort sequence,CancellationToken token)
    {
        Recipient? recipient;lock(_gate)_recipients.TryGetValue(invite.Target.Session,out recipient);
        if(recipient is null||!recipient.Context.Client110Bridge
            ||invite.Inviter.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is not {} character)return false;
        lock(recipient.Gate)
        {
            if(recipient.Closing||recipient.Identity!=invite.Target
                ||recipient.CampInvitation is {} prior&&prior.Expires>Environment.TickCount64&&prior.Inviter!=invite.Inviter)
                return false;
            recipient.CampInvitation=invite;
        }
        bool Current()
        {
            lock(recipient.Gate)return !recipient.Closing&&ReferenceEquals(recipient.CampInvitation,invite);
        }
        try
        {
            await SendAsync(invite.Target,7,Client110PartyPackets.Invite110(invite.Inviter.Uid,peer,
                invite.Destination.Index,LocalEntryModule.View(character).Stats[84]),sequence,Current,token);
            return true;
        }
        catch(LocalPlayerProjectionStaleException)
        {
            lock(recipient.Gate)if(ReferenceEquals(recipient.CampInvitation,invite))recipient.CampInvitation=null;
            return false;
        }
    }

    internal LocalRaidCampInvitation? TakeCampInvitation(GameSession session,ushort inviter)
    {
        Recipient? recipient;lock(_gate)_recipients.TryGetValue(session,out recipient);
        if(recipient is null)return null;
        lock(recipient.Gate)
        {
            if(recipient.Closing||recipient.CampInvitation is not {} invite||invite.Inviter.Uid!=inviter
                ||invite.Target!=recipient.Identity)return null;
            recipient.CampInvitation=null;
            return invite;
        }
    }

    public async ValueTask<bool> RequestedAsync(LocalRaidRecruitingOutcome outcome,ushort sequence,CancellationToken token)
    {
        if(outcome.Pending is not {} pending||outcome.Status is not (LocalRaidRecruitStatus.Applied or LocalRaidRecruitStatus.ApplyReplay))return false;
        var target=pending.IsInvite?pending.Applicant:pending.Leader;
        Recipient? recipient;lock(_gate)_recipients.TryGetValue(target.Session,out recipient);
        if(recipient is null||!LocalRaidRecruitPackets.SupportsRequestedChannel(target.ChannelType,recipient.Context.Client110Bridge))return false;
        var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool full;
        lock(recipient.Gate)
        {
            if(recipient.Closing||recipient.Identity!=target)return false;
            full=recipient.Requests.Count>=_queueCapacity;
            if(!full)recipient.Requests.Enqueue(new(pending,sequence,token,completion));
        }
        // No frame exists for an overflowed request. Report bounded backpressure
        // to its caller without closing the healthy leader; the same pending
        // RequestId can be retried after earlier required notifications drain.
        if(full)return false;
        recipient.Wake.Writer.TryWrite(1);return await completion.Task.WaitAsync(token);
    }
    // ACK656 opens the window immediately. Share the worker's complete-write
    // receipt, including when it has already published this raid to the leader.
    internal async ValueTask EnsureCreatorRosterAsync(GameSession session,LocalSharedRaid created,CancellationToken token)
    {
        Recipient? recipient;lock(_gate)_recipients.TryGetValue(session,out recipient);
        if(recipient is null)throw new LocalPlayerProjectionStaleException();
        token.ThrowIfCancellationRequested();
        if(!_players.TryGet(session,out var receiver)||!Ready(receiver)||receiver.Identity!=created.Leader
            ||_recruiting.FindRaid(receiver.Identity)?.RaidId!=created.RaidId)throw new LocalPlayerProjectionStaleException();
        BindBaseline(recipient,receiver);
        if(recipient.OwnRaid?.RaidId==created.RaidId)return;
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(recipient.Stop.Token);
        using var close=deadline.Token.Register(()=>
        {
            if(!recipient.Stop.IsCancellationRequested&&Volatile.Read(ref recipient.InTransportSend)>0)
                Stop(recipient,true);
        });
        deadline.CancelAfter(_sendTimeout);
        await RefreshAsync(recipient,deadline.Token);
        if(recipient.OwnRaid?.RaidId!=created.RaidId)throw new LocalPlayerProjectionStaleException();
    }
    private async Task RunAsync(Recipient recipient)
    {
        Request? active=null;
        int staleStreak=0;
        try
        {
            while(await recipient.Wake.Reader.WaitToReadAsync(recipient.Stop.Token))
            {
                recipient.Wake.Reader.TryRead(out _);
                while(true)
                {
                    bool refresh;
                    lock(recipient.Gate)
                    {
                        active=recipient.Requests.Count>0?recipient.Requests.Dequeue():null;
                        refresh=active is null&&recipient.Refresh;
                        if(refresh){recipient.Refresh=false;recipient.ScheduledWakeTick=0;}
                    }
                    if(active is null&&!refresh)break;
                    if(active?.Token.IsCancellationRequested==true)
                    {active.Completion.TrySetResult(false);active=null;continue;}
                    var projection=LocalRevivalModule.ProjectionGate(recipient.Context.Session);
                    // Admission holds this gate until its reply. Waiting for it
                    // must not spend the recipient's delivery deadline.
                    await projection.WaitAsync(recipient.Stop.Token);
                    try
                    {
                        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(recipient.Stop.Token);
                        bool transportTimedOut=false;
                        // Only a started TCP transport send requires closing the connection on timeout;
                        // waiting on GameSession synchronization has not started a partial frame and retries cleanly.
                        using var deadlineClose=deadline.Token.Register(()=>
                        {
                            if(!recipient.Stop.IsCancellationRequested&&Volatile.Read(ref recipient.InTransportSend)>0)
                            {
                                Volatile.Write(ref transportTimedOut,true);
                                Stop(recipient,true);
                            }
                        });
                        deadline.CancelAfter(_sendTimeout);
                        try
                        {
                            if(active is {} request)
                            {
                                // A queued cancellation has not started any frame.
                                if(request.Token.IsCancellationRequested)request.Completion.TrySetResult(false);
                                else {await SendRequestAsync(recipient,request,deadline.Token);request.Completion.TrySetResult(true);}
                            }
                            else {await RefreshAsync(recipient,deadline.Token);staleStreak=0;}
                        }
                        catch(LocalPlayerProjectionStaleException)
                        {
                            active?.Completion.TrySetResult(false);
                            // Concurrent peer synchronization during a shared runtime update or recruiting refresh
                            // can interrupt Info/scene delivery without another Publish().
                            if(active is null
                                &&_players.TryGet(recipient.Context.Session,out var latest)&&Ready(latest))
                            {
                                staleStreak=Math.Min(staleStreak+1,5);
                                bool hasRuntime=recipient.Shared is not null
                                    ||_recruiting.Snapshot.Memberships.TryGetValue(latest.Identity.Account,out var member)&&member.Identity==latest.Identity
                                        &&_recruiting.Snapshot.Runtimes.ContainsKey(member.RaidId);
                                int stepMs=hasRuntime?20:50;
                                ScheduleWake(recipient,TimeSpan.FromMilliseconds(staleStreak*stepMs));
                            }
                        }
                        catch(OperationCanceledException) when(Volatile.Read(ref transportTimedOut)||Volatile.Read(ref recipient.TransportSendTimedOut)!=0)
                        {
                            active?.Completion.TrySetResult(false);
                            Stop(recipient,true);
                            try {await recipient.Context.RecordResultAsync("LocalRaidDeliveryTimedOut",$"Raid delivery timed out after {(long)_sendTimeout.TotalMilliseconds}ms");}catch { }
                            return;
                        }
                        catch(OperationCanceledException) when(!recipient.Context.Session.Snapshot.Active)
                        {
                            active?.Completion.TrySetResult(false);
                            Stop(recipient,false);
                            return;
                        }
                        catch(OperationCanceledException) when(!recipient.Stop.IsCancellationRequested)
                        {
                            active?.Completion.TrySetResult(false);
                            if(active is null
                                &&_players.TryGet(recipient.Context.Session,out var latest)&&Ready(latest))
                            {
                                staleStreak=Math.Min(staleStreak+1,5);
                                ScheduleWake(recipient,TimeSpan.FromMilliseconds(staleStreak*200));
                            }
                        }
                    }
                    finally {projection.Release();}
                    active=null;
                }
            }
        }
        catch(OperationCanceledException) when(recipient.Stop.IsCancellationRequested||!recipient.Context.Session.Snapshot.Active)
        {active?.Completion.TrySetResult(false);}
        catch(Exception error)
        {
            active?.Completion.TrySetResult(false);
            Stop(recipient,true);
            try {await recipient.Context.RecordResultAsync("LocalRaidDeliveryFailed",error.ToString());}catch { }
        }
        finally
        {
            lock(recipient.Gate)
            {
                recipient.Closing=true;
                while(recipient.Requests.TryDequeue(out var pending))pending.Completion.TrySetResult(false);
            }
        }
    }
    internal ValueTask<RouteResult> NearbyMenuAsync(WirePacket packet,RouteContext context,LocalPartyInviteRequest request,CancellationToken token)
    {
        _players.TryGet(context.Session,out var viewer);
        var target=_players.FindUid(request.Target,context.ChannelId);
        var partyId=target is null?null:ActualParty(_recruiting,target.Identity)?.Index;

        static Guid? Audience(LocalPlayerConnectionView player)
            =>Ready(player)&&player.Snapshot.Get<LocalDungeonState>() is not {Phase:not LocalDungeonPhase.Idle}
                &&player.Snapshot.Get<LocalTownRecovery>()?.Current(player.Account)!=true
                ?LocalTownVisibility.RaidAudience(player.Snapshot,player.Account,player.Channel,player.Identity.ChannelId):null;
        var audience=viewer is null?null:Audience(viewer);
        bool Visible()
        {
            // The native N7 menu shape is enabled on all known raid channels.
            if(context.ChannelId is not (LocalChannelCatalog.AntonId or LocalChannelCatalog.LukeId or LocalChannelCatalog.FiendwarId
                    or LocalChannelCatalog.PreyId or LocalChannelCatalog.SirocoId or LocalChannelCatalog.SirocoGuideId
                    or LocalChannelCatalog.OzmaId or LocalChannelCatalog.OzmaGuideId)
                ||!context.NativeChannelInformation||!context.NativePartyNotices||request is not {Peer:0,Raw7:0,Raw9:0}
                ||viewer is null||target is null||viewer.Identity==target.Identity||audience is null
                ||!_players.TryGet(context.Session,out var from)||from.Identity!=viewer.Identity
                ||!_players.TryGet(target.Identity.Session,out var to)||to.Identity!=target.Identity)return false;
            return SameScene(from.Channel,viewer.Channel)&&SameScene(to.Channel,target.Channel)
                &&Audience(from)==audience&&Audience(to)==audience
                &&LocalTownRules.SameArea(from.Channel.Position!,to.Channel.Position!)
                &&ActualParty(_recruiting,to.Identity)?.Index==partyId;
        }
        return LocalPartyModule.SendNearbyMenuAsync(packet,context,request,partyId,Visible,token,viewer?.Identity.Uid ?? 0);
    }

    private async ValueTask SendRequestAsync(Recipient recipient,Request request,CancellationToken token)
    {
        var pending=request.Pending;
        var targetIdentity=pending.IsInvite?pending.Applicant:pending.Leader;
        var sourceIdentity=pending.IsInvite?pending.Leader:pending.Applicant;
        if(!_recruiting.IsPendingCurrent(pending)||!_players.TryGet(recipient.Context.Session,out var receiver)
            ||receiver.Identity!=targetIdentity||!Ready(receiver))throw new LocalPlayerProjectionStaleException();
        BindBaseline(recipient,receiver);Prune(recipient);
        if(recipient.Requested.GetValueOrDefault(pending.Applicant.Account)==pending.RequestId)return;
        var subject=_players.FindUid(sourceIdentity.Uid,sourceIdentity.ChannelId);
        if(subject is null||subject.Identity!=sourceIdentity||!Ready(subject))throw new LocalPlayerProjectionStaleException();
        // The request belongs to the caller. Its cancellation may reject a
        // frame before the first byte, but must never cancel a recipient's frame
        // which the transport has already started writing.
        Func<bool> guard=()=>!request.Token.IsCancellationRequested&&_recruiting.IsPendingCurrent(pending)
            &&SubjectCurrent(subject)&&RecipientCurrent(receiver);
        await InfoAsync(recipient,targetIdentity,subject,guard,request.Sequence,token,includeDetails:true);
        var actor=LocalRaidSharedProjection.Actor(subject);
        // Summary and wordA preserve this C10. WordB is the actual actor's town
        // percentage; wordC and Ozma's three markers use explicit opaque zero policy.
        if(!LocalRaidRecruitPackets.TryRequested(targetIdentity.ChannelType,new(sourceIdentity.Uid,10,pending.SummaryRaw,
            pending.AuxiliaryRaw,actor.Stats[84],0,targetIdentity.ChannelType==76?new(0,0,0):null),out var body,recipient.Context.Client110Bridge))
            throw new LocalPlayerProjectionStaleException();
        await SendAsync(targetIdentity,7,body,request.Sequence,guard,token);
        if(recipient.Requested.Count>=_players.MaximumConnections)recipient.Requested.Remove(recipient.Requested.Keys.First());
        recipient.Requested[pending.Applicant.Account]=pending.RequestId;
    }
    private bool SubjectCurrent(LocalPlayerConnectionView subject)=>_players.TryGet(subject.Identity.Session,out var current)
        &&current.Identity==subject.Identity&&Ready(current)
        &&current.Account.Selected?.Revision==subject.Account.Selected?.Revision
        &&SameScene(current.Channel,subject.Channel);
    private static bool SameScene(LocalChannelState left,LocalChannelState right)=>left.Kind==right.Kind&&left.Ready==right.Ready
        &&left.SelectionGeneration==right.SelectionGeneration&&ReferenceEquals(left.LastTransition,right.LastTransition)
        &&left.Position is {} a&&right.Position is {} b&&LocalTownRules.SameArea(a,b);
    private bool RecipientCurrent(LocalPlayerConnectionView receiver)=>
        _players.TryGet(receiver.Identity.Session,out var current)&&current.Identity==receiver.Identity&&Ready(current)
        &&SameScene(current.Channel,receiver.Channel);
    private static void BindBaseline(Recipient recipient,LocalPlayerConnectionView receiver)
    {
        var point=receiver.Channel.Position!;var baseline=new Baseline(receiver.Identity,point.Town,point.Area,receiver.Channel.LastTransition);
        if(recipient.Baseline is {} old&&old.Identity==baseline.Identity&&old.Town==baseline.Town&&old.Area==baseline.Area
            &&ReferenceEquals(old.Transition,baseline.Transition))return;
        bool keepShared=recipient.Baseline is {} prior&&prior.Identity==baseline.Identity&&prior.Town==baseline.Town
            &&recipient.Shared is {} shared
            &&receiver.Snapshot.Get<LocalRaidSharedPlayerProjection>()?.Runtime is {} active
            &&(active.TimedOut||DeliversSettlementInTown(active.Reservation.Raid)
                ||!shared.Ended&&active.Phase!=LocalRaidSharedRuntimePhase.Ended)
            &&shared.Raid==active.RaidId&&shared.Generation==active.Generation;
        recipient.Baseline=baseline;recipient.Info.Clear();recipient.Requested.Clear();recipient.List=null;
        if(keepShared)return;
        // Preserve the last successfully displayed ID until its real removal is
        // completely written to the new scope. Do not invent an actor delete.
        recipient.PreviousRaid??=recipient.OwnRaid;recipient.OwnRaid=null;
        recipient.PreviousParty??=recipient.OwnParty;recipient.OwnParty=null;
        recipient.Shared=null;
    }
    private void Prune(Recipient recipient)
    {
        var state=_recruiting.Snapshot;
        foreach(var key in recipient.Info.Where(pair=>!_players.IsCurrent(pair.Value.Identity)).Select(pair=>pair.Key).ToArray())recipient.Info.Remove(key);
        foreach(var key in recipient.Requested.Where(pair=>!state.Pending.TryGetValue(pair.Key,out var pending)
            ||pending.RequestId!=pair.Value||!_players.IsCurrent(pending.Applicant)).Select(pair=>pair.Key).ToArray())recipient.Requested.Remove(key);
    }
    private async ValueTask InfoAsync(Recipient recipient,LocalPlayerIdentity identity,LocalPlayerConnectionView subject,
        Func<bool> guard,ushort sequence,CancellationToken token,bool includeDetails=false)
    {
        if(subject.Identity.ChannelId!=identity.ChannelId)throw new LocalPlayerProjectionStaleException();
        var actor=LocalRaidSharedProjection.Actor(subject);
        var body=LocalActorProjection.Mode0(recipient.Context,subject.Snapshot,actor);
        byte[]? details=includeDetails&&LocalTownVisibility.IndexedRaidChannel(identity.ChannelId)
            ?LocalActorProjection.TownMode1(recipient.Context,subject.Snapshot,subject.Identity.OwnerGuid,actor):null;
        bool hadPrevious=recipient.Info.TryGetValue(subject.Identity.Uid,out var previous)&&previous.Identity==subject.Identity;
        bool sendMode0=!hadPrevious||!previous!.Body.AsSpan().SequenceEqual(body);
        bool sendDetails=details is not null&&(!hadPrevious||previous!.Details is null||!previous.Details.AsSpan().SequenceEqual(details));
        if(!sendMode0&&!sendDetails)return;
        if(sendMode0)
            await SendAsync(identity,2,body,sequence,()=>guard()&&SubjectCurrent(subject),token);
        if(sendDetails)
            await SendAsync(identity,2,details!,sequence,()=>guard()&&SubjectCurrent(subject),token);
        Prune(recipient);
        if(!recipient.Info.ContainsKey(subject.Identity.Uid)&&recipient.Info.Count>=_players.MaximumConnections)
            recipient.Info.Remove(recipient.Info.Keys.First());
        recipient.Info[subject.Identity.Uid]=new(subject.Identity,body,details??(hadPrevious?previous!.Details:null));
    }
    private async ValueTask RefreshAsync(Recipient recipient,CancellationToken token)
    {
        if(!_players.TryGet(recipient.Context.Session,out var receiver)||!Ready(receiver))return;
        BindBaseline(recipient,receiver);Prune(recipient);
        bool shared=await RefreshSharedAsync(recipient,receiver,token);
        await RefreshBiddingAsync(recipient,token);
        if(shared)return;
        var identity=receiver.Identity;var own=_recruiting.FindRaid(identity);var party=_recruiting.FindParty(identity);
        var local=receiver.Snapshot.Get<LocalRaidState>();
        var localParty=receiver.Snapshot.Get<LocalRaidSubpartyState>();
        if(own is not null&&(local is null||local.RaidId!=own.RaidId||local.SharedVersion!=own.Version)
            ||own is null&&local is {SharedVersion:>0,Phase:not LocalRaidPhase.None}
            ||party is not null&&(localParty is null||!localParty.Active||localParty.PartyId!=party.PartyId||localParty.SharedVersion!=party.Version)
            ||party is null&&localParty is {SharedVersion:>0,Active:true}
            ||_recruiting.Snapshot.Raids.Values.Any(raid=>raid.ChannelId==identity.ChannelId&&raid.ChannelType==identity.ChannelType
                &&raid.Members.Any(member=>_players.TryGet(member.Identity.Session,out var subject)&&subject.Identity==member.Identity
                    &&subject.Account.Selected is {} actor
                    &&(actor.Name!=member.Name||actor.Job!=member.Job||actor.Level!=member.Level
                        ||actor.Gameplay.Progression.GrowType!=member.GrowType))))
        {
            var publication=await identity.Session.SubmitAsync(new LocalRaidRefreshCommand(),token);
            if(publication.Outcome is not LocalRaidOutcome {Result:LocalRaidStatus.List} refreshed)throw new LocalPlayerProjectionStaleException();
            if(refreshed.Recruiting is {Changed:true})Publish();
            if(!_players.TryGet(identity.Session,out receiver)||receiver.Identity!=identity||!Ready(receiver))throw new LocalPlayerProjectionStaleException();
            BindBaseline(recipient,receiver);
            if(refreshed.Channel is {} channel)recipient.Return=new(identity,channel);
        }
        var state=_recruiting.Snapshot;var directory=_recruiting.Directory(identity);own=_recruiting.FindRaid(identity);
        party=own is null||DelaysCombatParty(own)?null:_recruiting.FindParty(identity);
        LocalPlayerConnectionView[] subjects=[];
        bool Guard()=>RecipientCurrent(receiver)&&ReferenceEquals(_recruiting.Snapshot.Raids,state.Raids)
            &&ReferenceEquals(_recruiting.Snapshot.Parties,state.Parties)
            &&subjects.All(SubjectCurrent)&&directory.All(RosterCurrent)&&(own is null||RosterCurrent(own))
            &&(party is null||party.Members.All(member=>_players.IsCurrent(member.Identity)));
        // These are real info-cache entries, not invented world actors. The
        // native actor-deletion grammar is unproven; N9 party removal is not used.
        var sources=directory.Select(raid=>raid.Leader).Concat(own?.Members.Select(member=>member.Identity)??[])
            .Where(subject=>subject!=identity).Distinct().ToArray();
        subjects=sources.Select(source=>
        {
            var subject=_players.FindUid(source.Uid,source.ChannelId);
            if(subject is null||subject.Identity!=source||!Ready(subject))throw new LocalPlayerProjectionStaleException();
            return subject;
        }).ToArray();
        bool client110=recipient.Context.Client110Bridge;
        if(recipient.Return is {} lobby)
        {
            if(lobby.Identity==identity&&SameScene(lobby.Channel,receiver.Channel))
            {
                var actor=LocalRaidSharedProjection.Actor(receiver);
                await SendAsync(identity,LocalEntryPackets.AreaOpcode,client110?Client110EntryPackets.Area(actor):LocalEntryPackets.Area(actor),0,Guard,token);
                await SendAsync(identity,LocalEntryPackets.TownOpcode,client110?Client110EntryPackets.Town(actor):LocalEntryPackets.Town(actor),0,Guard,token);
            }
            // Complete receipts or a newer actual scene retire this one bounded
            // return intent. Stale guard exceptions leave it for a legal publish.
            recipient.Return=null;
        }
        foreach(var subject in subjects)
            await InfoAsync(recipient,identity,subject,Guard,0,token,
                includeDetails:own is not null&&own.Members.Any(member=>member.Identity==subject.Identity));
        if(recipient.PreviousRaid is {} previous)
        {
            if(previous.RaidId!=own?.RaidId)
                await SendAsync(identity,LocalRaidPackets.ModifyOpcode,LocalRaidPackets.Removed(LocalRaidSharedProjection.Id(previous,client110)),0,Guard,token);
            recipient.PreviousRaid=null;
        }
        if(recipient.OwnRaid is {} old&&(own is null||old.RaidId!=own.RaidId))
        {
            await SendAsync(identity,LocalRaidPackets.ModifyOpcode,LocalRaidPackets.Removed(LocalRaidSharedProjection.Id(old,client110)),0,Guard,token);
            recipient.OwnRaid=null;
        }
        if(own is not null&&recipient.OwnRaid?.Version!=own.Version)
        {
            var members=LocalRaidSharedProjection.Members(own,client110:client110);
            bool sameRaid=recipient.OwnRaid is {} sent&&sent.RaidId==own.RaidId&&sent.Leader==own.Leader;
            var body=sameRaid&&LocalRaidSharedProjection.SameMetadata(recipient.OwnRaid!,own,client110)
                ?LocalRaidPackets.MembersChanged(LocalRaidSharedProjection.Id(own,client110),members,client110)
                :sameRaid&&LocalRaidPackets.MembersChanged(LocalRaidSharedProjection.Id(own,client110),LocalRaidSharedProjection.Members(recipient.OwnRaid!,client110:client110),client110)
                    .AsSpan().SequenceEqual(LocalRaidPackets.MembersChanged(LocalRaidSharedProjection.Id(own,client110),members,client110))
                    ?LocalRaidPackets.MetadataChanged(LocalRaidSharedProjection.Metadata(own,client110),client110)
                    :LocalRaidPackets.Created(LocalRaidSharedProjection.Metadata(own,client110),members,client110);
            await SendAsync(identity,LocalRaidPackets.ModifyOpcode,body,0,Guard,token);recipient.OwnRaid=own;
        }
        if(recipient.PreviousParty is {} previousParty)
        {
            if(party is null||previousParty.PartyId!=party.PartyId)
                await SendAsync(identity,LocalRaidPartyPackets.PartyOpcode,RemovePartyBody(previousParty.Index,recipient.Context),0,Guard,token);
            recipient.PreviousParty=null;
        }
        if(recipient.OwnParty is {} oldParty&&(party is null||oldParty.PartyId!=party.PartyId))
        {
            await SendAsync(identity,LocalRaidPartyPackets.PartyOpcode,RemovePartyBody(oldParty.Index,recipient.Context),0,Guard,token);
            recipient.OwnParty=null;
        }
        if(party is not null)
        {
            bool changed=recipient.OwnParty?.PartyId!=party.PartyId||recipient.OwnParty.Version!=party.Version;
            await PartyWithNativePeersAsync(recipient,identity,party,LocalRaidSharedProjection.Party(party,recipient.Context),changed,Guard,token);
            recipient.OwnParty=party;
        }
        else RetirePeerTransport(recipient);
        var list=LocalRaidPackets.List(LocalRaidSharedProjection.Rows(directory,client110),client110);
        if(recipient.List is null||!recipient.List.AsSpan().SequenceEqual(list))
        {await SendAsync(identity,LocalRaidPackets.ListOpcode,list,0,Guard,token);recipient.List=list;}
        // Forgetting a receipt only forces a future full Mode0. It does not
        // pretend an unproven client cache-eviction notification was sent.
        Prune(recipient);
    }
    private static byte[] RemovePartyBody(ushort partyIndex,RouteContext context)
        =>context.Client110Bridge
            ?Client110PartyPackets.Remove110(partyIndex,(byte)Client110ChannelDirectoryPackets.DefaultServerGroup,LocalActorProjection.Channel(context))
            :LocalPartyPackets.Remove(partyIndex,0,LocalActorProjection.Channel(context));
    private bool RosterCurrent(LocalSharedRaid raid)=>raid.Members.All(member=>
        _players.TryGet(member.Identity.Session,out var current)&&current.Identity==member.Identity&&Ready(current)
        &&current.Account.Selected is {} actor
        &&actor.Name==member.Name&&actor.Job==member.Job&&actor.Level==member.Level
        &&actor.Gameplay.Progression.GrowType==member.GrowType);
    private async ValueTask SendAsync(LocalPlayerIdentity identity,ushort opcode,byte[] body,ushort sequence,Func<bool> guard,CancellationToken token)
    {
        Recipient? recipient;lock(_gate)_recipients.TryGetValue(identity.Session,out recipient);
        bool entered=false;
        if(recipient is not null)Interlocked.Increment(ref recipient.InTransportSend);
        try
        {
            token.ThrowIfCancellationRequested();
            entered=true;
            await _players.SendCompletedAsync(identity,PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),guard,token);
        }
        catch(OperationCanceledException) when(entered&&token.IsCancellationRequested&&recipient is not null&&!recipient.Stop.IsCancellationRequested)
        {
            // A deadline canceled a transport send that already entered the socket boundary.
            // Close the recipient connection so a partial frame can never be left on the wire.
            Interlocked.Exchange(ref recipient.TransportSendTimedOut,1);
            Stop(recipient,true);
            throw;
        }
        finally
        {
            if(recipient is not null)Interlocked.Decrement(ref recipient.InTransportSend);
        }
    }
    private void Stop(Recipient recipient,bool close)
    {
        lock(recipient.Gate)
        {if(recipient.StopRequested)return;recipient.StopRequested=true;recipient.Closing=true;}
        // Each registered real GameSession has one authenticated connection.
        // Retiring that handle works even after its selection becomes empty;
        // it cannot retire another account's replacement GameSession.
        if(close)CloseConnection(recipient);
        recipient.Stop.Cancel();recipient.Wake.Writer.TryComplete();
    }
    private void CloseConnection(Recipient recipient)
    {
        TaskCompletionSource completion;
        lock(recipient.Gate)
        {
            if(recipient.ConnectionRetirement is not null)return;
            completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
            recipient.ConnectionRetirement=completion.Task;
        }
        // Synchronous directory cancellation reaches the original TCP close
        // callback. The tracked completion is joined only outside this callback,
        // after the worker has left its complete-send receipt await.
        _=CloseConnectionAsync(recipient,completion);
    }
    private async Task CloseConnectionAsync(Recipient recipient,TaskCompletionSource completion)
    {
        try {await _players.RetireAsync(recipient.Context.Session);completion.TrySetResult();}
        catch(Exception error){completion.TrySetException(error);}
    }
    private ValueTask RetireAsync(GameSession session)
    {
        Task task;
        lock(_gate)
        {
            if(!_recipients.TryGetValue(session,out var recipient))return ValueTask.CompletedTask;
            task=recipient.Retirement??=RetireRecipientAsync(session,recipient);
        }
        return new(task);
    }
    private async Task RetireRecipientAsync(GameSession session,Recipient recipient)
    {
        // Yield before cancellation callbacks or an already-finished worker can
        // run under the registry lock which owns the retirement task.
        await Task.Yield();
        LocalPlayerIdentity? departing;
        lock(recipient.Gate)departing=recipient.Identity;
        var published=_recruiting.Snapshot;
        var ended=departing is not null&&published.RuntimeProjectionBindings.TryGetValue(departing,out var raidId)
            ?published.Runtimes.GetValueOrDefault(raidId):null;
        Stop(recipient,true);
        try
        {
            await recipient.Worker;
            // The transport can close after the reward commit and before the
            // recipient's worker sees that publication.
            if(departing is not null&&ended is {Phase:LocalRaidSharedRuntimePhase.Ended}
                &&DeliversSettlementInTown(ended.Reservation.Raid))
            {
                byte last=ended.Reservation.Program.Stages.Max(stage=>stage.WireIndex);
                var receipt=recipient.Shared;
                if((receipt?.Raid!=ended.RaidId||!receipt.RememberedGuideResult)
                    &&ended.SettledCompletions.TryGetValue(last,out var completion))
                    RememberGuideResult(departing,ended,ended.Reservation.Raid,last,completion,recipient.Context.Client110Bridge);
            }
            Task? connection;lock(recipient.Gate)connection=recipient.ConnectionRetirement;
            if(connection is not null)await connection;
            LocalPlayerIdentity? identity;lock(recipient.Gate)identity=recipient.Identity;
            if(identity is not null)await _recruiting.RetireAsync(identity);
        }
        finally
        {
            lock(_gate)_recipients.Remove(session);
            recipient.Stop.Dispose();Publish();
        }
    }
    public ValueTask DisposeAsync()
    {
        Task task;lock(_gate){_stopping=true;task=_stopTask??=StopAsync();}return new(task);
    }
    private async Task StopAsync()
    {
        await Task.Yield();GameSession[] sessions;lock(_gate)sessions=_recipients.Keys.ToArray();
        // Cancel all recipients before joining any slow one.
        foreach(var session in sessions)
        {
            Recipient? recipient;lock(_gate)_recipients.TryGetValue(session,out recipient);
            if(recipient is not null)Stop(recipient,true);
        }
        await Task.WhenAll(sessions.Select(session=>RetireAsync(session).AsTask()));
    }
}
