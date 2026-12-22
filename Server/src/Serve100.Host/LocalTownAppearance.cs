using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

// Owned by one connection's serial dispatcher. A burst holds only the latest
// sequence and scene identity. No timer callback can race a MOVE or outlive the socket.
internal sealed class LocalTownAppearance(TimeProvider clock)
{
    private static readonly TimeSpan BurstWindow=TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan QuietDelay=TimeSpan.FromMilliseconds(300);
    private sealed record Scene(LocalPartyIdentity Identity,ushort Town,ushort Area);
    private Scene? _scene;
    private long _lastChange;
    private long? _moveStart;
    private ushort _sequence;
    private bool _pending;
    private bool _sendSelf;
    private bool _changedThisMove;

    internal static ValueTask SendMoveAsync(RouteContext source,LocalAssetMove move,LocalCharacter? prior,LocalCharacterView view,bool replay,CancellationToken token)
    {
        // Different visible templates normally prove a change without building
        // the old projection. A pet skin can be hidden by an empty pet slot.
        bool pet=move.SourceList==3&&move.SourceSlot is 26 or 33||move.DestinationList==3&&move.DestinationSlot is 26 or 33;
        if(!replay&&prior?.Id==view.Id&&(pet||move.SourceTemplate==move.DestinationTemplate))
        {
            var old=LocalEntryModule.View(prior);
            if(pet?LocalEntryPackets.TownPetAppearance(old)==LocalEntryPackets.TownPetAppearance(view)
                :(source.Client110Bridge
                    ?Client110EntryPackets.Mode0(old).AsSpan().SequenceEqual(Client110EntryPackets.Mode0(view))
                    :LocalEntryPackets.Mode0(old).AsSpan().SequenceEqual(LocalEntryPackets.Mode0(view))))
                return ValueTask.CompletedTask;
        }
        return SendAsync(source,move.Sequence,view,replay,token);
    }

    internal static ValueTask SendAsync(RouteContext source,ushort sequence,LocalCharacterView view,bool replay,CancellationToken token)
        =>source.MoveAppearance is {} refresh?refresh(source,sequence,view,replay,token)
            :source.SendAsync(Frame(sequence,LocalActorProjection.Mode0(source,view)),token);

    private static Scene? Capture(RouteContext context)
    {
        var identity=LocalPartyModule.CaptureScope(context.Session,context.ChannelId);
        var snapshot=context.Session.Snapshot;
        if(identity is null||snapshot.Get<LocalAccountSnapshot>()?.Selected is not {} character)return null;
        var point=LocalPartyModule.VisiblePoint(snapshot,character);
        return new(identity,point.Town,point.Area);
    }

    // Scope is checked after dispatch too, so passing through another scene
    // invalidates the pending projection even if the player returns immediately.
    internal void CheckScene(RouteContext context)
    {
        if(_scene is not {} scene)return;
        if(!_pending&&clock.GetElapsedTime(_lastChange)>=BurstWindow){_scene=null;return;}
        if(Current(context,scene))return;
        _scene=null;
        bool owedSelf=_pending&&_sendSelf;
        _pending=false;
        // New-area observers receive their entry snapshot. The mover keeps
        // their own actor across a town warp and may still need the final look.
        if(owedSelf&&Capture(context) is {} next&&next.Identity==scene.Identity
            &&context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} character)
            context.TrySendBatch?.Invoke([Frame(_sequence,LocalActorProjection.Mode0(context,LocalEntryModule.View(character)))],()=>Current(context,next));
    }

    internal async ValueTask ChangedAsync(RouteContext source,ushort sequence,LocalCharacterView view,bool replay,CancellationToken token)
    {
        var scene=Capture(source);
        if(scene is null)
        {
            _scene=null;_pending=false;
            await source.SendAsync(Frame(sequence,LocalActorProjection.Mode0(source,view)),token);
            return;
        }
        long now=clock.GetTimestamp();
        if(replay)
        {
            // Repair this specific ACK sequence for its requester; the replay
            // makes no public change and cannot cancel a pending peer update.
            await source.SendAsync(Frame(sequence,LocalActorProjection.Mode0(source,view)),token);
            if(_pending&&scene==_scene)_sendSelf=false;
            return;
        }
        _changedThisMove=true;
        if(scene==_scene&&(_pending||clock.GetElapsedTime(_lastChange,_moveStart??now)<BurstWindow))
        {
            _sequence=sequence;_lastChange=now;_pending=true;_sendSelf=true;
            return;
        }
        _pending=false;_scene=scene;_lastChange=now;
        await source.SendAsync(Frame(sequence,LocalActorProjection.Mode0(source,view)),token);
        PublishPeers(source,scene,view);
    }

    internal TimeSpan? Remaining=>_pending?QuietDelay-clock.GetElapsedTime(_lastChange):null;
    internal void BeginMove()=>_moveStart=clock.GetTimestamp();
    internal void MoveCompleted()
    {
        if(_pending||_changedThisMove)_lastChange=clock.GetTimestamp();
        _changedThisMove=false;_moveStart=null;
    }

    internal void Flush(RouteContext source)
    {
        if(!_pending)return;
        _pending=false;
        var scene=_scene;
        if(scene is null||!Current(source,scene))return;
        var snapshot=source.Session.Snapshot;
        if(snapshot.Get<LocalAccountSnapshot>()?.Selected is not {} character||character.Id!=scene.Identity.Character)return;
        var view=LocalEntryModule.View(character);
        if(_sendSelf)source.TrySendBatch?.Invoke([Frame(_sequence,LocalActorProjection.Mode0(source,snapshot,view))],()=>Current(source,scene));
        PublishPeers(source,scene,view);
    }

    private static void PublishPeers(RouteContext source,Scene scene,LocalCharacterView view)
    {
        var snapshot=source.Session.Snapshot;
        PublishPeers(source,scene,peer=>Frame(0,LocalActorProjection.Mode0(peer,snapshot,view)));
    }
    internal static void PublishGrowthEffect(RouteContext source,ushort actor,byte[] notice)
    {
        if(Capture(source) is not {} scene||scene.Identity.Character!=actor)return;
        PublishPeers(source,scene,_=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
            Client110PreferencePackets.GrowthEffectNoticeOpcode,0,notice));
    }
    private static void PublishPeers(RouteContext source,Scene scene,Func<RouteContext,byte[]> buildFrame)
    {
        byte[]? body=null;
        foreach(var peer in source.OnlinePeers?.Invoke()??[])
        {
            if(peer.Session==source.Session||peer.ChannelId!=source.ChannelId||peer.TrySendBatch is null)continue;
            var target=Capture(peer);
            if(target is null||!LocalTownVisibility.SharedArea(scene.Town,scene.Area,target.Town,target.Area))continue;
            // All connections on a listener use the same native channel/header profile.
            body??=buildFrame(peer);
            peer.TrySendBatch([body],()=>Current(source,scene)&&Current(peer,target));
        }
    }
    private static bool Current(RouteContext context,Scene scene)
    {
        var snapshot=context.Session.Snapshot;
        if(!scene.Identity.IsCurrent()||snapshot.Get<LocalAccountSnapshot>()?.Selected is not {} character)return false;
        return snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.SpecialLobby,Position:{} point}
            ?point.Town==scene.Town&&point.Area==scene.Area:character.Town==scene.Town&&character.Area==scene.Area;
    }
    private static byte[] Frame(ushort sequence,byte[] body)=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,sequence,body);
}
