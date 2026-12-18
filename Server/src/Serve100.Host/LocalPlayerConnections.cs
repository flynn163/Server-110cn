using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class LocalPlayerProjectionStaleException() : OperationCanceledException("Player selection/connection is no longer current");

public sealed record LocalPlayerConnectionView(LocalPlayerIdentity Identity,SessionSnapshot Snapshot,
    LocalAccountSnapshot Account,LocalChannelState Channel);

/// <summary>The actual authenticated connection. No character or asset state is stored here.</summary>
public sealed class LocalPlayerConnectionBinding
{
    internal LocalPlayerConnectionBinding(LocalPlayerConnections owner,GameSession session,TransportKind transport,
        string principal,int channelId,long generation,Func<byte[],Func<bool>?,CancellationToken,ValueTask> sender,Action close,uint nativePeerKey=0)
    {Owner=owner;Session=session;Transport=transport;Principal=principal;ChannelId=channelId;Generation=generation;Sender=sender;Close=close;
        NativePeerKey=transport==TransportKind.Game?(nativePeerKey==0?checked((uint)generation):nativePeerKey):0;}
    internal LocalPlayerConnections Owner {get;}
    public GameSession Session {get;}
    public TransportKind Transport {get;}
    public string Principal {get;}
    public int ChannelId {get;}
    public long Generation {get;}
    public uint NativePeerKey {get;}
    internal Func<byte[],Func<bool>?,CancellationToken,ValueTask> Sender {get;}
    internal Action Close {get;}
    internal CancellationTokenSource Lifetime {get;}=new();
    internal TaskCompletionSource RetiredCompletion {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal bool Admitted,Retired,CancelFinished;
    internal int Sending;
    internal Exception? Failure;
}

/// <summary>
/// The bounded directory of real session/connection handles. TcpServer owns the sessions;
/// this directory owns only registrations, connection fences and in-flight peer delivery joins.
/// The registry may sample session publication counters under its lock. It releases the lock before canceling an owner or awaiting IO.
/// </summary>
public sealed partial class LocalPlayerConnections : ILocalRaidParticipants,IAsyncDisposable
{
    private sealed class Registration(GameSession session)
    {
        public GameSession Session {get;}=session;
        public LocalPlayerConnectionBinding? Binding;
        public long PeerCommands=-1;
        public bool PeerActive,PeerAdmitted;
        public CancellationTokenSource WatchStop {get;}=new();
        public Task Watch=Task.CompletedTask;
    }
    private readonly object _gate=new();
    private readonly int _maximumConnections;
    private readonly Dictionary<Guid,Registration> _sessions=[];
    private readonly HashSet<LocalPlayerConnectionBinding> _retiring=[];
    private long _generation;
    private bool _stopping;
    private Task? _stopTask;
    private Exception? _retirementFailure;
    public LocalPlayerConnections(int maximumConnections)
    {
        if(maximumConnections is <1 or >128)throw new ArgumentOutOfRangeException(nameof(maximumConnections));
        _maximumConnections=maximumConnections;
    }
    public int MaximumConnections=>_maximumConnections;
    public GameSession Register(GameSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock(_gate)
        {
            ObjectDisposedException.ThrowIf(_stopping,this);
            if(_sessions.ContainsKey(session.Id))throw new InvalidOperationException("Session owner is already registered");
            if(_sessions.Count>=_maximumConnections)throw new InvalidOperationException("Player connection directory capacity is exhausted");
            var registration=new Registration(session);_sessions.Add(session.Id,registration);
            // Queue the callback rather than running it inline under this registry lock.
            registration.Watch=session.Completion.ContinueWith(_=>Completed(registration),registration.WatchStop.Token,
                TaskContinuationOptions.None,TaskScheduler.Default);
        }
        return session;
    }
    public IReadOnlyList<GameSession> RegisteredSessions()
    {lock(_gate)return _sessions.Values.Select(row=>row.Session).ToArray();}
    private Registration[] Registrations(){lock(_gate)return _sessions.Values.ToArray();}
    public LocalPlayerConnectionBinding BindAuthenticated(GameSession session,TransportKind transport,string principal,int channelId,
        Func<byte[],Func<bool>?,CancellationToken,ValueTask> sendCompleted,Action close,uint nativePeerKey=0)
    {
        ArgumentNullException.ThrowIfNull(sendCompleted);ArgumentNullException.ThrowIfNull(close);
        if(!LocalAccountIdentity.IsValid(principal))throw new ArgumentException("Authenticated principal is invalid",nameof(principal));
        if(transport is not (TransportKind.Game or TransportKind.Channel)||channelId is <0 or >65535)
            throw new ArgumentOutOfRangeException(nameof(channelId));
        lock(_gate)
        {
            ObjectDisposedException.ThrowIf(_stopping,this);
            if(!_sessions.TryGetValue(session.Id,out var row)||!ReferenceEquals(row.Session,session))
                throw new InvalidOperationException("Authenticated session is not registered");
            if(row.Binding!=null)throw new InvalidOperationException("Session already has an authenticated connection");
            return row.Binding=new(this,session,transport,principal,channelId,checked(++_generation),sendCompleted,close,nativePeerKey);
        }
    }
    public void Admit(LocalPlayerConnectionBinding binding)
        =>AdmitCore(binding,allowClosedChannel:false);
    internal bool TryAdmitOpened(LocalPlayerConnectionBinding binding)
        =>AdmitCore(binding,allowClosedChannel:true);
    private bool AdmitCore(LocalPlayerConnectionBinding binding,bool allowClosedChannel)
    {
        RequireOwner(binding);
        if(binding.Transport==TransportKind.Game&&binding.Session.Snapshot.Get<LocalAccountSnapshot>()!=null
            &&!TryRead(binding,false,out _,out _,out _))
            throw new InvalidOperationException("Opened game connection has no matching admitted account/channel owner");
        lock(_gate)
        {
            ObjectDisposedException.ThrowIf(_stopping,this);
            _sessions.TryGetValue(binding.Session.Id,out var row);
            // TCP cancels the session before its socket token. Completed may already
            // have retired this channel and removed its registration in that gap.
            if(allowClosedChannel&&binding.Transport==TransportKind.Channel&&binding.Retired&&row==null
                &&!binding.Session.Snapshot.Active&&binding.Session.Completion.IsCompletedSuccessfully)
                return false;
            if(binding.Retired||row==null||!ReferenceEquals(row.Binding,binding))
                throw new InvalidOperationException("Connection binding has retired");
            if(binding.Admitted)throw new InvalidOperationException("Connection binding is already admitted");
            binding.Admitted=true;
        }
        if(binding.Transport!=TransportKind.Game)return true;
        // A higher durable admission epoch permanently retires older bindings.
        var peers=Registrations().Select(row=>row.Binding).Where(peer=>peer!=null&&peer.Transport==TransportKind.Game)
            .Select(peer=>TryRead(peer!,true,out _,out var account,out _)?(Binding:peer!,Account:account):default)
            .Where(row=>row.Binding!=null&&row.Account.Account==binding.Principal).ToArray();
        if(peers.Length==0)return true;
        long epoch=peers.Max(row=>row.Account.Epoch);
        foreach(var stale in peers.Where(row=>row.Account.Epoch<epoch))BeginRetire(stale.Binding);
        if(IsRetired(binding))throw new InvalidOperationException("A newer account epoch has replaced this connection");
        return true;
    }
    private bool IsRetired(LocalPlayerConnectionBinding binding){lock(_gate)return binding.Retired;}
    private static byte ChannelType(LocalChannelKind kind,ushort specialChannelId=0)=>kind switch
    {LocalChannelKind.Town=>1,LocalChannelKind.FreeDuel=>13,LocalChannelKind.RankedDuel=>8,
        LocalChannelKind.Oculus=>63,
        LocalChannelKind.SpecialLobby=>LocalSpecialChannelRules.Find(specialChannelId)?.Type??0,_=>LocalRaidLobbyRules.ChannelType(kind)};
    private static int ChannelId(LocalChannelKind kind,ushort specialChannelId=0)=>kind switch
    {LocalChannelKind.Town=>19,LocalChannelKind.FreeDuel=>251,LocalChannelKind.RankedDuel=>252,
        LocalChannelKind.Oculus=>63,
        LocalChannelKind.SpecialLobby=>specialChannelId,_=>LocalRaidLobbyRules.ChannelType(kind)};
    private bool TryRead(LocalPlayerConnectionBinding binding,bool admitted,out SessionSnapshot snapshot,
        out LocalAccountSnapshot account,out LocalChannelState channel)
    {
        snapshot=null!;account=null!;channel=null!;
        lock(_gate)if(_stopping||binding.Retired||admitted&&!binding.Admitted)return false;
        if(binding.Transport!=TransportKind.Game)return false;
        var current=binding.Session.Snapshot;
        if(!current.Active||current.Get<LocalAccountSnapshot>() is not {} owner||!LocalEntryRules.Owns(owner,binding.Session.Id)
            ||!StringComparer.Ordinal.Equals(owner.Account,binding.Principal)||current.Get<LocalChannelState>() is not {} scene
            ||(scene.Kind==LocalChannelKind.Town?!LocalChannelCatalog.IsTownChannel(binding.ChannelId):ChannelId(scene.Kind,scene.SpecialChannelId)!=binding.ChannelId)
            ||ChannelType(scene.Kind,scene.SpecialChannelId)==0)return false;
        lock(_gate)if(_stopping||binding.Retired||admitted&&!binding.Admitted)return false;
        snapshot=current;account=owner;channel=scene;return true;
    }
    public IReadOnlyList<LocalPlayerConnectionView> CurrentPlayers()
    {
        var accounts=new List<(LocalPlayerConnectionBinding Binding,SessionSnapshot Snapshot,LocalAccountSnapshot Account,LocalChannelState Channel)>();
        foreach(var registration in Registrations())
        {
            if(registration.Binding is {} binding&&TryRead(binding,true,out var snapshot,out var account,out var channel))
                accounts.Add((binding,snapshot,account,channel));
        }
        // Resolve account ambiguity before filtering selected characters: an
        // unselected competing owner must never make an old selection current.
        var owners=accounts.GroupBy(row=>row.Account.Account,StringComparer.Ordinal)
            .SelectMany(group=>group.Where(row=>row.Account.Epoch==group.Max(value=>value.Account.Epoch)))
            .GroupBy(row=>row.Account.Account,StringComparer.Ordinal).Where(group=>group.Count()==1).Select(group=>group.Single());
        var players=owners.Where(row=>row.Account.Selected is {Id:>0}&&row.Channel.SelectionGeneration>0)
            .Select(row=>new LocalPlayerConnectionView(new(row.Binding.Session,row.Account.Account,row.Account.OwnerGuid,row.Account.Epoch,
                row.Account.Selected!.Id,row.Channel.SelectionGeneration,row.Binding.ChannelId,ChannelType(row.Channel.Kind,row.Channel.SpecialChannelId),row.Binding.Generation),
                row.Snapshot,row.Account,row.Channel));
        // Character UIDs are globally unique in the existing store, including other channels/accounts.
        return players.GroupBy(row=>row.Identity.Uid).Where(group=>group.Count()==1).Select(group=>group.Single()).ToArray();
    }
    public bool TryGet(GameSession session,out LocalPlayerConnectionView view)
    {
        view=CurrentPlayers().SingleOrDefault(row=>ReferenceEquals(row.Identity.Session,session))!;return view!=null;
    }
    public bool TryGetIdentity(GameSession session,out LocalPlayerIdentity identity)
    {if(TryGet(session,out var view)){identity=view.Identity;return true;}identity=null!;return false;}
    public bool TryGetIdentity(Guid sessionId,out LocalPlayerIdentity identity)
    {
        GameSession? session;lock(_gate)session=_sessions.TryGetValue(sessionId,out var registration)?registration.Session:null;
        if(session!=null)return TryGetIdentity(session,out identity);
        identity=null!;return false;
    }
    public LocalPlayerConnectionView? FindUid(ushort uid,int channelId)
        =>CurrentPlayers().SingleOrDefault(row=>row.Identity.Uid==uid&&row.Identity.ChannelId==channelId);
    public bool TryFindUid(ushort uid,int channelId,out LocalPlayerIdentity identity)
    {
        if(FindUid(uid,channelId) is {} found){identity=found.Identity;return true;}
        identity=null!;return false;
    }
    public bool IsCurrent(LocalPlayerIdentity identity)=>identity!=null&&TryGetIdentity(identity.Session,out var current)&&current==identity;
    /// <summary>Cancel this exact current connection without joining the caller's own delivery.</summary>
    public bool Close(LocalPlayerIdentity identity)
    {
        if(!IsCurrent(identity))return false;
        LocalPlayerConnectionBinding binding;
        lock(_gate)
        {
            if(!_sessions.TryGetValue(identity.Session.Id,out var row)||row.Binding is not {} current||current.Retired
                ||!ReferenceEquals(current.Session,identity.Session)||current.Generation!=identity.BindingGeneration)return false;
            binding=current;if(!ClaimRetirement(binding))return false;
        }
        CancelRetirement(binding);return true;
    }
    /// <summary>Legacy operator registrations remain supported; bound handles require Game admission.</summary>
    public IReadOnlyList<GameSession> OperatorSessions()
    {
        var owners=new List<(GameSession Session,LocalAccountSnapshot Account)>();
        foreach(var row in Registrations())
        {
            if(row.Binding is {} binding)
            {if(TryRead(binding,true,out _,out var account,out _))owners.Add((row.Session,account));}
            else
            {
                var snapshot=row.Session.Snapshot;
                if(snapshot.Active&&snapshot.Get<LocalAccountSnapshot>() is {} account&&LocalEntryRules.Owns(account,row.Session.Id))owners.Add((row.Session,account));
            }
        }
        return owners.GroupBy(row=>row.Account.Account,StringComparer.Ordinal)
            .SelectMany(group=>group.Where(row=>row.Account.Epoch==group.Max(value=>value.Account.Epoch)))
            .GroupBy(row=>row.Account.Account,StringComparer.Ordinal).Where(group=>group.Count()==1)
            .Select(group=>group.Single().Session).ToArray();
    }
    /// <summary>Awaited only by the recipient's worker, never by the shared business owner.</summary>
    public ValueTask SendCompletedAsync(LocalPlayerIdentity identity,byte[] raw,CancellationToken token)
        =>SendCompletedAsync(identity,raw,null,token);
    public async ValueTask SendCompletedAsync(LocalPlayerIdentity identity,byte[] raw,Func<bool>? projectionGuard,CancellationToken token)
    {
        if(!IsCurrent(identity))throw new LocalPlayerProjectionStaleException();
        LocalPlayerConnectionBinding binding;CancellationToken lifetime;
        lock(_gate)
        {
            if(_stopping||!_sessions.TryGetValue(identity.Session.Id,out var row)||row.Binding is not {} current
                ||current.Retired||!current.Admitted||current.Generation!=identity.BindingGeneration)
                throw new OperationCanceledException("Connection binding has retired");
            binding=current;lifetime=binding.Lifetime.Token;binding.Sending++;
        }
        try
        {
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime);
            await binding.Sender(raw,()=>IsCurrent(identity)&&(projectionGuard?.Invoke()??true),linked.Token);
        }
        finally
        {
            lock(_gate){binding.Sending--;FinishRetirement(binding);}
        }
    }
    private void RequireOwner(LocalPlayerConnectionBinding binding)
    {if(!ReferenceEquals(binding.Owner,this))throw new ArgumentException("Connection belongs to a different directory",nameof(binding));}
    public ValueTask RetireAsync(LocalPlayerConnectionBinding binding)
    {RequireOwner(binding);return RetireAsync(binding.Session,binding);}
    public ValueTask RetireAsync(GameSession session)=>RetireAsync(session,null);
    private async ValueTask RetireAsync(GameSession session,LocalPlayerConnectionBinding? binding)
    {
        Registration? registration=null;bool cancel=false;
        lock(_gate)
        {
            if(_sessions.TryGetValue(session.Id,out var row)&&ReferenceEquals(row.Session,session)
                &&(binding==null||ReferenceEquals(row.Binding,binding)))
            {registration=row;binding??=row.Binding;_sessions.Remove(session.Id);}
            if(binding!=null)cancel=ClaimRetirement(binding);
        }
        if(cancel)CancelRetirement(binding!);
        if(registration!=null)
        {
            try{registration.WatchStop.Cancel();}catch(ObjectDisposedException){}
            try{await registration.Watch;}catch(OperationCanceledException){}finally{registration.WatchStop.Dispose();}
        }
        if(binding!=null)await binding.RetiredCompletion.Task;
    }
    private void BeginRetire(LocalPlayerConnectionBinding binding)
    {
        lock(_gate)if(!ClaimRetirement(binding))return;
        CancelRetirement(binding);
    }
    private bool ClaimRetirement(LocalPlayerConnectionBinding binding)
    {
        if(binding.Retired)return false;
        binding.Retired=true;binding.Admitted=false;_retiring.Add(binding);return true;
    }
    private void CancelRetirement(LocalPlayerConnectionBinding binding)
    {
        Exception? failure=null;
        try{binding.Lifetime.Cancel();}catch(Exception error){failure=error;}
        try{binding.Close();}catch(Exception error){failure??=error;}
        lock(_gate)
        {binding.Failure=failure;binding.CancelFinished=true;FinishRetirement(binding);}
    }
    private void FinishRetirement(LocalPlayerConnectionBinding binding)
    {
        if(!binding.Retired||!binding.CancelFinished||binding.Sending!=0||binding.RetiredCompletion.Task.IsCompleted)return;
        _retiring.Remove(binding);binding.Lifetime.Dispose();
        if(binding.Failure is {} failure){_retirementFailure??=failure;binding.RetiredCompletion.TrySetException(failure);}
        else binding.RetiredCompletion.TrySetResult();
    }
    private void Completed(Registration registration)
    {
        bool cancel=false;
        lock(_gate)
        {
            if(registration.Binding is {} binding)cancel=ClaimRetirement(binding);
            if(_sessions.TryGetValue(registration.Session.Id,out var current)&&ReferenceEquals(current,registration))
                _sessions.Remove(registration.Session.Id);
        }
        if(cancel)CancelRetirement(registration.Binding!);
        registration.WatchStop.Dispose();
    }
    public Task StopAsync()
    {
        TaskCompletionSource? completion=null;Registration[] registrations=[];Task task;
        lock(_gate)
        {
            if(_stopTask==null)
            {
                _stopping=true;registrations=_sessions.Values.ToArray();_sessions.Clear();
                completion=new(TaskCreationOptions.RunContinuationsAsynchronously);_stopTask=completion.Task;
            }
            task=_stopTask;
        }
        if(completion!=null)_=CompleteStopAsync(registrations,completion);
        return task;
    }
    private async Task CompleteStopAsync(Registration[] registrations,TaskCompletionSource completion)
    {
        try
        {
            foreach(var row in registrations)
            {
                try{row.WatchStop.Cancel();}catch(ObjectDisposedException){}
                if(row.Binding is {} binding)BeginRetire(binding);
            }
            foreach(var row in registrations)
            {try{await row.Watch;}catch(OperationCanceledException){}finally{row.WatchStop.Dispose();}}
            Task[] pending;lock(_gate)pending=_retiring.Select(binding=>binding.RetiredCompletion.Task).ToArray();
            await Task.WhenAll(pending);
            if(_retirementFailure is {} failure)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            completion.TrySetResult();
        }
        catch(Exception error){completion.TrySetException(error);}
    }
    public ValueTask DisposeAsync()=>new(StopAsync());
}
