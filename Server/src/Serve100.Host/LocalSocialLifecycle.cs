using System.Runtime.ExceptionServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Joins independent trade and guild-certification cleanup before releasing account admission.</summary>
public sealed class LocalSocialLifecycle(IConnectionLifecycle inner,LocalPlayerTradeModule trades,
    Func<IReadOnlyList<RouteContext>> peers,LocalGuildCreationModule? guildCreation=null,Func<Guid,RouteContext?>? findPeer=null,
    Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid=null,
    IClient110AccountFriendStore? accountFriendStore=null) : IConnectionLifecycle
{
    public ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        =>inner.OpenedAsync(transport,context,token);
    public async ValueTask ClosedAsync(TransportKind transport,GameSession session)
    {
        ExceptionDispatchInfo? failure=null;
        var closingAccount=session.Snapshot.Get<LocalAccountSnapshot>();
        try
        {
            if(transport==TransportKind.Game)
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try {await trades.ClosedAsync(session,findPeer??(id=>peers().FirstOrDefault(peer=>peer.Session.Id==id)),deadline.Token);}
                catch(OperationCanceledException) when(deadline.IsCancellationRequested) { }
                catch(Exception error){failure=ExceptionDispatchInfo.Capture(error);}
                if(guildCreation is not null)
                {
                    using var guildDeadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    try{await guildCreation.ClosedAsync(session,peers(),guildDeadline.Token);}
                    catch(OperationCanceledException) when(guildDeadline.IsCancellationRequested){ }
                }
                if(bakalRaid is not null)
                {
                    using var bakalDeadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    try{await bakalRaid.ClosedAsync(session,peers(),bakalDeadline.Token);}
                    catch(OperationCanceledException) when(bakalDeadline.IsCancellationRequested){ }
                }
            }
        }
        catch(Exception error){failure??=ExceptionDispatchInfo.Capture(error);}
        finally
        {
            try{await inner.ClosedAsync(transport,session);}
            catch(Exception error){failure??=ExceptionDispatchInfo.Capture(error);}
            if(transport==TransportKind.Game&&closingAccount?.Selected is not null)
            {
                using var friendDeadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try{await Client110FriendModule.PublishDepartureAsync(closingAccount,session.Id,peers,friendDeadline.Token);}
                catch(OperationCanceledException) when(friendDeadline.IsCancellationRequested){ }
                catch(Exception error){failure??=ExceptionDispatchInfo.Capture(error);}
                if(accountFriendStore is not null)
                {
                    using var acctFriendDeadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    try{await Client110AccountFriendModule.RecordDepartureAsync(accountFriendStore,closingAccount,session.Id,peers,acctFriendDeadline.Token);}
                    catch(OperationCanceledException) when(acctFriendDeadline.IsCancellationRequested){ }
                    catch(Exception error){failure??=ExceptionDispatchInfo.Capture(error);}
                }
            }
        }
        failure?.Throw();
    }
}
