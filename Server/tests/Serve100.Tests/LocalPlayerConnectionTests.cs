using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

// Real GameSession owners. These synthetic identities are not a durable lease or native UI test.
internal static class LocalPlayerConnectionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("players two accounts read current real session snapshots",TwoAccounts);
        yield return("players authenticated and opened boundaries exclude failed admission and Channel",Admission);
        yield return("110CN B14 party channel completion retires binding before TCP cancellation reaches admission",ClosedChannelAdmission);
        yield return("110CN B14 party channel normal opening rejects duplicate admission and active binding retirement",StrictChannelAdmission);
        yield return("110CN B14 party channel cancellation rule excludes invalid or retired game owners",StrictGameAdmission);
        yield return("players newer account owner fences old binding and late cleanup",Replacement);
        yield return("players duplicate UID and equal epoch owner ambiguity fail closed",Ambiguous);
        yield return("players identity fence rejects selection channel owner epoch and principal changes",Fences);
        yield return("players Completion retires registered and admitted handles",Completion);
        yield return("players connection quota includes unbound registrations",Capacity);
        yield return("players retirement cancels and joins actual pending delivery",RetirementJoins);
        yield return("players stop joins delivery and duplicate stop is safe",StopJoins);
        yield return("players GM bound selected and unselected equal epoch owners are excluded before selection",OperatorBoundAmbiguity);
        yield return("players GM legacy unbound selected and unselected equal epoch owners are excluded before selection",OperatorLegacyAmbiguity);
        yield return("players GM legacy unique highest epoch owner is returned before selection",OperatorLegacyEpoch);
        yield return("players GM bound registrations require Game admission and legacy completion retires",OperatorAdmissionAndCompletion);
    }
    private sealed record Publish(LocalAccountSnapshot Account,LocalChannelState Channel):SessionCommand;
    private sealed record Published(LocalAccountSnapshot Account,LocalChannelState Channel):IModuleOutcome
    {public string Status=>"Seeded";public ImmutableArray<IModuleState> StateChanges=>[Account,Channel];}
    private sealed class Executor:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            var seed=(Publish)command;
            return ValueTask.FromResult(new CommandEffect("DirectoryFixture",new Published(seed.Account,seed.Channel)));
        }
    }
    private sealed class Owner: IAsyncDisposable
    {
        public GameSession Session {get;}=new(4,new Executor());
        public LocalAccountSnapshot Account=null!;
        public LocalChannelState Channel=null!;
        public static async Task<Owner> New(string account,ushort uid,long epoch=1,int channelId=50)
        {
            var row=new Owner();
            var character=new LocalCharacter(uid,0,"Player"+uid,0,100,1,1,
                new(ImmutableDictionary<string,long>.Empty),1,0,100,200,1,0,"synthetic");
            row.Account=new(account,row.Session.Id,epoch,LocalEntryPhase.TownReady,[character],character);
            row.Channel=new(channelId==50?LocalChannelKind.Prey:LocalChannelKind.Siroco,true){SelectionGeneration=1};
            await row.Publish();return row;
        }
        public Task Publish()=>Session.SubmitAsync(new Publish(Account,Channel));
        public ValueTask DisposeAsync()=>Session.DisposeAsync();
    }
    private static LocalPlayerConnectionBinding Bind(LocalPlayerConnections directory,Owner owner,int channelId=50,
        TransportKind transport=TransportKind.Game,string? principal=null,
        Func<byte[],Func<bool>?,CancellationToken,ValueTask>? send=null,Action? close=null)
    {
        directory.Register(owner.Session);
        return directory.BindAuthenticated(owner.Session,transport,principal??owner.Account.Account,channelId,
            send??((_,guard,token)=>{token.ThrowIfCancellationRequested();if(guard?.Invoke()==false)throw new OperationCanceledException("stale frame");return ValueTask.CompletedTask;}),close??(()=>{}));
    }
    private static async Task TwoAccounts()
    {
        await using var directory=new LocalPlayerConnections(4);
        await using var a=await Owner.New("cloud:1",101);await using var b=await Owner.New("cloud:2",102);
        var ba=Bind(directory,a);var bb=Bind(directory,b);directory.Admit(ba);directory.Admit(bb);
        Equal(2,directory.CurrentPlayers().Count);True(directory.TryGet(a.Session,out var first));
        True(ReferenceEquals(a.Session,first.Identity.Session));True(ReferenceEquals(a.Account,first.Account));
        Equal("cloud:1",directory.FindUid(101,50)!.Identity.Account);True(directory.FindUid(101,67) is null);
        a.Account=a.Account with {Selected=a.Account.Selected! with {Name="Changed"}};await a.Publish();
        Equal("Changed",directory.FindUid(101,50)!.Account.Selected!.Name);
        Equal((byte)50,first.Identity.ChannelType);
        ILocalRaidParticipants participants=directory;True(participants.TryGetIdentity(a.Session.Id,out var identity));
        Equal(first.Identity,identity);True(!participants.TryGetIdentity(Guid.NewGuid(),out _));
    }
    private static async Task Admission()
    {
        await using var directory=new LocalPlayerConnections(4);
        await using var owner=await Owner.New("cloud:1",101);directory.Register(owner.Session);
        Equal(0,directory.CurrentPlayers().Count); // Before HMAC; a snapshot alone cannot make a player live.
        var binding=directory.BindAuthenticated(owner.Session,TransportKind.Game,"cloud:1",50,(_,_,_)=>ValueTask.CompletedTask,()=>{});
        Equal(0,directory.CurrentPlayers().Count);await directory.RetireAsync(binding);Equal(0,directory.CurrentPlayers().Count);
        await using var channel=await Owner.New("cloud:2",102);var channelBinding=Bind(directory,channel,0,TransportKind.Channel);
        directory.Admit(channelBinding);Equal(0,directory.CurrentPlayers().Count);
        await using var mismatch=await Owner.New("cloud:3",103);var wrong=Bind(directory,mismatch,principal:"cloud:4");
        Throws<InvalidOperationException>(()=>directory.Admit(wrong));Equal(0,directory.CurrentPlayers().Count);
    }
    // Exercise the previous host's Admit at the same boundary when running against a baseline binary.
    private static bool AdmitOpened(LocalPlayerConnections directory,LocalPlayerConnectionBinding binding)
    {
        var method=typeof(LocalPlayerConnections).GetMethod("TryAdmitOpened",
            System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
        if(method!=null)return method.CreateDelegate<Func<LocalPlayerConnectionBinding,bool>>(directory)(binding);
        directory.Admit(binding);
        return true;
    }
    private static async Task ClosedChannelAdmission()
    {
        await using var directory=new LocalPlayerConnections(1);
        await using var other=new LocalPlayerConnections(1);
        await using var owner=await Owner.New("cloud:1",101);
        using var tcpClosed=new CancellationTokenSource();
        var retired=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var binding=Bind(directory,owner,0,TransportKind.Channel,close:()=>retired.TrySetResult());
        tcpClosed.Token.ThrowIfCancellationRequested();
        // Connection.Cancel closes the session before canceling the TCP token. The completion
        // watcher runs independently and claims retirement before invoking the close callback.
        owner.Session.Cancel();
        await retired.Task.WaitAsync(TimeSpan.FromSeconds(5));
        True(!tcpClosed.IsCancellationRequested&&!owner.Session.Snapshot.Active);
        True(!AdmitOpened(directory,binding));
        Equal(0,directory.RegisteredSessions().Count);
        Equal(0,directory.CurrentPlayers().Count);
        Throws<InvalidOperationException>(()=>directory.Admit(binding));
        Throws<ArgumentException>(()=>AdmitOpened(other,binding));
    }
    private static async Task StrictChannelAdmission()
    {
        await using var directory=new LocalPlayerConnections(2);
        await using var owner=await Owner.New("cloud:1",101);
        var binding=Bind(directory,owner,0,TransportKind.Channel);
        True(AdmitOpened(directory,binding));
        Throws<InvalidOperationException>(()=>AdmitOpened(directory,binding));
        Equal(0,directory.CurrentPlayers().Count);
        await using var pending=await Owner.New("cloud:2",102);
        var detached=Bind(directory,pending,0,TransportKind.Channel);
        await directory.RetireAsync(detached);
        True(pending.Session.Snapshot.Active);
        Throws<InvalidOperationException>(()=>AdmitOpened(directory,detached));
    }
    private static async Task StrictGameAdmission()
    {
        await using var directory=new LocalPlayerConnections(2);
        await using var owner=await Owner.New("cloud:1",101);
        var wrong=Bind(directory,owner,principal:"cloud:2");
        Throws<InvalidOperationException>(()=>AdmitOpened(directory,wrong));
        await using var pending=await Owner.New("cloud:3",103);
        var retired=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var binding=Bind(directory,pending,close:()=>retired.TrySetResult());
        pending.Session.Cancel();
        await retired.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Throws<InvalidOperationException>(()=>AdmitOpened(directory,binding));
        Equal(0,directory.CurrentPlayers().Count);
    }
    private static async Task Replacement()
    {
        await using var directory=new LocalPlayerConnections(4);
        await using var old=await Owner.New("cloud:1",101);var oldBinding=Bind(directory,old);directory.Admit(oldBinding);
        var before=directory.FindUid(101,50)!.Identity;
        await using var next=await Owner.New("cloud:1",101,2);var nextBinding=Bind(directory,next);directory.Admit(nextBinding);
        True(!directory.IsCurrent(before));Equal(next.Session,directory.FindUid(101,50)!.Identity.Session);
        await directory.RetireAsync(oldBinding);old.Session.Cancel();await old.Session.Completion;
        Equal(next.Session,directory.FindUid(101,50)!.Identity.Session);
        await directory.RetireAsync(nextBinding);True(directory.FindUid(101,50) is null);
        Throws<InvalidOperationException>(()=>directory.Admit(oldBinding)); // An old binding cannot be resurrected.
    }
    private static async Task Ambiguous()
    {
        await using var directory=new LocalPlayerConnections(5);
        await using var a=await Owner.New("cloud:1",101);await using var b=await Owner.New("cloud:2",101);
        var ba=Bind(directory,a);var bb=Bind(directory,b);directory.Admit(ba);directory.Admit(bb);
        True(directory.FindUid(101,50) is null);True(!directory.TryGet(a.Session,out _));
        await directory.RetireAsync(bb);True(directory.TryGet(a.Session,out _));
        await using var cross=await Owner.New("cloud:3",101,channelId:67);var bc=Bind(directory,cross,67);directory.Admit(bc);
        True(directory.FindUid(101,50) is null);True(directory.FindUid(101,67) is null);
        await directory.RetireAsync(bc);
        await using var same=await Owner.New("cloud:1",102);var bs=Bind(directory,same);directory.Admit(bs);
        True(directory.FindUid(101,50) is null);True(directory.FindUid(102,50) is null);
        same.Account=same.Account with {Selected=null};await same.Publish();
        True(directory.FindUid(101,50) is null); // Unselected owners still make the account ambiguous.
    }
    private static async Task Fences()
    {
        await using var directory=new LocalPlayerConnections(2);await using var owner=await Owner.New("cloud:1",101);
        var binding=Bind(directory,owner);directory.Admit(binding);var original=directory.FindUid(101,50)!.Identity;
        True(directory.IsCurrent(original));
        owner.Channel=owner.Channel with {SelectionGeneration=2};await owner.Publish();True(!directory.IsCurrent(original));
        True(!directory.Close(original));
        var selected=directory.FindUid(101,50)!.Identity;True(directory.IsCurrent(selected));
        owner.Channel=owner.Channel with {Kind=LocalChannelKind.Siroco};await owner.Publish();True(directory.FindUid(101,50) is null);
        owner.Channel=owner.Channel with {Kind=LocalChannelKind.Prey};owner.Account=owner.Account with {Epoch=2};await owner.Publish();True(!directory.IsCurrent(selected));
        owner.Account=owner.Account with {OwnerGuid=Guid.NewGuid()};await owner.Publish();True(directory.FindUid(101,50) is null);
        owner.Account=owner.Account with {OwnerGuid=owner.Session.Id,Account="cloud:2"};await owner.Publish();True(directory.FindUid(101,50) is null);
    }
    private static async Task Completion()
    {
        await using var directory=new LocalPlayerConnections(2);await using var owner=await Owner.New("cloud:1",101);
        int closed=0;var binding=Bind(directory,owner,close:()=>Interlocked.Increment(ref closed));directory.Admit(binding);
        owner.Session.Cancel();await owner.Session.Completion;await Until(()=>directory.RegisteredSessions().Count==0);
        Equal(0,directory.CurrentPlayers().Count);Equal(1,closed);await directory.RetireAsync(binding);Equal(1,closed);
    }
    private static async Task Capacity()
    {
        await using var directory=new LocalPlayerConnections(1);await using var a=await Owner.New("cloud:1",101);await using var b=await Owner.New("cloud:2",102);
        directory.Register(a.Session);Throws<InvalidOperationException>(()=>directory.Register(b.Session));
        Throws<InvalidOperationException>(()=>directory.Register(a.Session));
        a.Session.Cancel();await a.Session.Completion;await Until(()=>directory.RegisteredSessions().Count==0);
        directory.Register(b.Session);Equal(1,directory.RegisteredSessions().Count);
    }
    private static async Task RetirementJoins()
    {
        await using var directory=new LocalPlayerConnections(2);await using var owner=await Owner.New("cloud:1",101);
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);int closed=0;
        var binding=Bind(directory,owner,send:async(_,_,token)=>
        {
            started.TrySetResult();
            try {await Task.Delay(Timeout.Infinite,token);}catch(OperationCanceledException){canceled.TrySetResult();await release.Task;throw;}
        },close:()=>Interlocked.Increment(ref closed));directory.Admit(binding);
        var identity=directory.FindUid(101,50)!.Identity;
        var sending=directory.SendCompletedAsync(identity,[1],default).AsTask();await started.Task;
        var retiring=directory.RetireAsync(binding).AsTask();await canceled.Task;
        True(!retiring.IsCompleted);release.TrySetResult();await Canceled(sending);await retiring;
        Equal(1,closed);True(!directory.IsCurrent(identity));
        Equal(0,directory.RegisteredSessions().Count);
    }
    private static async Task StopJoins()
    {
        await using var directory=new LocalPlayerConnections(2);await using var owner=await Owner.New("cloud:1",101);
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var binding=Bind(directory,owner,send:async(_,_,token)=>{started.TrySetResult();await Task.Delay(Timeout.Infinite,token);});directory.Admit(binding);
        var sending=directory.SendCompletedAsync(directory.FindUid(101,50)!.Identity,[1],default).AsTask();await started.Task;
        await directory.StopAsync();await Canceled(sending);await directory.StopAsync();
        Equal(0,directory.RegisteredSessions().Count);Throws<ObjectDisposedException>(()=>directory.Register(owner.Session));
    }
    private static async Task OperatorBoundAmbiguity()
    {
        await using var directory=new LocalPlayerConnections(3);
        await using var selected=await Owner.New("cloud:1",101);await using var unselected=await Owner.New("cloud:1",102);
        unselected.Account=unselected.Account with {Selected=null};await unselected.Publish();
        var selectedBinding=Bind(directory,selected);directory.Admit(selectedBinding);
        var unselectedBinding=Bind(directory,unselected);directory.Admit(unselectedBinding);
        Equal(0,directory.CurrentPlayers().Count);
        Equal(0,directory.OperatorSessions().Count); // The caller must not recover one owner by filtering Selected.
        await directory.RetireAsync(unselectedBinding);
        Equal(selected.Session,directory.OperatorSessions().Single());
    }
    private static async Task OperatorLegacyAmbiguity()
    {
        await using var directory=new LocalPlayerConnections(3);
        await using var selected=await Owner.New("cloud:1",101);await using var unselected=await Owner.New("cloud:1",102);
        unselected.Account=unselected.Account with {Selected=null};await unselected.Publish();
        directory.Register(selected.Session);directory.Register(unselected.Session);
        Equal(0,directory.OperatorSessions().Count);
        await directory.RetireAsync(unselected.Session);
        Equal(selected.Session,directory.OperatorSessions().Single());
        Equal(0,directory.CurrentPlayers().Count); // A legacy GM registration is not an authenticated TCP player.
    }
    private static async Task OperatorLegacyEpoch()
    {
        await using var directory=new LocalPlayerConnections(4);
        await using var old=await Owner.New("cloud:1",101);await using var next=await Owner.New("cloud:1",102,2);
        await using var other=await Owner.New("cloud:2",103);
        next.Account=next.Account with {Selected=null};await next.Publish();
        directory.Register(old.Session);directory.Register(next.Session);directory.Register(other.Session);
        var owners=directory.OperatorSessions();Equal(2,owners.Count);
        True(owners.Contains(next.Session));True(owners.Contains(other.Session));True(!owners.Contains(old.Session));
        // Selection is the GM caller's policy: the directory preserves the sole current unselected owner.
        next.Account=next.Account with {Selected=next.Account.Characters.Single()};await next.Publish();
        True(directory.OperatorSessions().Contains(next.Session));
    }
    private static async Task OperatorAdmissionAndCompletion()
    {
        await using var directory=new LocalPlayerConnections(4);
        await using var game=await Owner.New("cloud:1",101);var pending=Bind(directory,game);
        await using var channel=await Owner.New("cloud:2",102);var control=Bind(directory,channel,0,TransportKind.Channel);
        directory.Admit(control);Equal(0,directory.OperatorSessions().Count);
        directory.Admit(pending);Equal(game.Session,directory.OperatorSessions().Single());
        await using var legacy=await Owner.New("cloud:3",103);directory.Register(legacy.Session);
        Equal(2,directory.OperatorSessions().Count);
        legacy.Session.Cancel();await legacy.Session.Completion;
        await Until(()=>!directory.RegisteredSessions().Contains(legacy.Session));
        Equal(game.Session,directory.OperatorSessions().Single());
    }
    private static async Task Canceled(Task task){try{await task;}catch(OperationCanceledException){return;}throw new Exception("Expected cancellation");}
    private static void True(bool value){if(!value)throw new Exception("Expected true");}
    private static void Equal<T>(T expected,T actual){if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new Exception($"Expected {expected}, actual {actual}");}
    private static void Throws<T>(Action action) where T:Exception {try{action();}catch(T){return;}throw new Exception("Expected "+typeof(T).Name);}
    private static async Task Until(Func<bool> condition){using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(2));while(!condition()){timeout.Token.ThrowIfCancellationRequested();await Task.Delay(5,timeout.Token);}}
}
