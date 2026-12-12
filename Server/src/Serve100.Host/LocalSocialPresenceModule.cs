using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Bounded projection intentions over actual connections; GameSession remains the only player owner.</summary>
public sealed class LocalSocialPresenceModule(bool includeOrdinaryTown=true)
{
    private sealed record Visible(RouteContext Context,Guid Owner,long Epoch,long Selection,ushort Id,Guid? Raid,ushort Town,ushort Area,ushort X,ushort Y,byte Direction);
    private sealed record Intent(long Version,Visible? Peer)
    {
        public bool Retry;
    }
    private sealed class SceneMember(RouteContext context,long revision,Visible? actor)
    {
        public readonly RouteContext Context=context;
        public long Revision=revision;
        public Visible? Actor=actor;
        public bool Unique;
    }
    private sealed class Projection
    {
        public readonly object Gate=new();
        public readonly Dictionary<ushort,Visible> Sent=[];
        public readonly Dictionary<ushort,Intent> Pending=[];
        public long Version;
        public Guid Owner;
        public long Epoch,Selection;
        public ushort Character;
        public ushort Town,Area;
        public int RetryScheduled;
    }
    internal TimeSpan RetryDelay {get;init;}=TimeSpan.FromMilliseconds(100);
    private readonly object _refreshGate=new();
    private readonly ConditionalWeakTable<GameSession,Projection> _projections=new();
    // Rebuilt from the transport directory on topology changes. Keep only session revisions,
    // never whole old account snapshots. Receiver membership includes ambiguous character IDs.
    private sealed class ChannelIndex
    {
        public readonly Dictionary<GameSession,SceneMember> Members=[];
        public ILookup<(int,Guid?,ushort,ushort),SceneMember>? Scenes;
        public int RefreshNeeded;
        public void Invalidate()=>Volatile.Write(ref RefreshNeeded,1);
    }
    private readonly Dictionary<int,ChannelIndex> _raidIndices =
        LocalTownVisibility.RaidChannelIds.ToDictionary(id => id, _ => new ChannelIndex());
    private ChannelIndex? RaidIndex(int channelId)=>_raidIndices.GetValueOrDefault(channelId);

    internal void ConnectionOpened(int channelId)=>RaidIndex(channelId)?.Invalidate();

    public void Refresh(RouteContext source)=>Refresh(source,movement:false);

    internal int Refresh(RouteContext source,bool movement)
    {
        var index=RaidIndex(source.ChannelId);
        if(!includeOrdinaryTown&&index is null)return 0;
        lock(_refreshGate)
        {
            if(index is not null&&movement&&Volatile.Read(ref index.RefreshNeeded)==0&&index.Members.ContainsKey(source.Session)
                &&RefreshMovedActors(index) is {} checks)return checks;
            if(index is not null)Interlocked.Exchange(ref index.RefreshNeeded,0);
            var peers=(source.OnlinePeers?.Invoke()??[source]).Where(peer=>peer.ChannelId==source.ChannelId).ToArray();
            return ReconcileAll(peers,index);
        }
    }
    public void RefreshAll(IReadOnlyList<RouteContext> peers)
    {
        lock(_refreshGate)
        {
            var channels=peers.ToLookup(peer=>peer.ChannelId);
            foreach(var (channel,index) in _raidIndices)
                ReconcileAll(channels[channel].ToArray(),index);
            foreach(var channel in channels.Where(group=>!LocalTownVisibility.IndexedRaidChannel(group.Key)))
                ReconcileAll(channel.ToArray(),null);
        }
    }

    private int? RefreshMovedActors(ChannelIndex index)
    {
        if(index.Scenes is null)return null;
        List<SceneMember>? moved=null;
        foreach(var member in index.Members.Values)
        {
            // A shared raid clock can teleport a different connection between its requests.
            var snapshot=member.Context.Session.Snapshot;
            if(!snapshot.Active)return null;
            if(member.Revision==snapshot.ProcessedCommands)continue;
            var current=Capture(member.Context,snapshot);
            if(!SameScene(member.Actor,current))return null;
            if(current is not null&&!Same(member.Actor,current)&&member.Unique)(moved??=[]).Add(member);
            member.Actor=current;
            member.Revision=snapshot.ProcessedCommands;
        }
        int checks=0;
        if(moved is not null)
            foreach(var member in moved)
            {
                var actor=member.Actor!;
                foreach(var viewer in index.Scenes[Scene(actor)])
                {
                    if(viewer==member||viewer.Context.TrySendProjection is null)continue;
                    var projection=_projections.GetValue(viewer.Context.Session,static _=>new());
                    lock(projection.Gate)Project(viewer.Actor!,projection,actor.Id,actor);
                    checks++;
                }
            }
        return checks;
    }

    private int ReconcileAll(IReadOnlyList<RouteContext> peers,ChannelIndex? index)
    {
        var members=peers.Select(peer=>
        {
            var snapshot=peer.Session.Snapshot;
            return new SceneMember(peer,snapshot.ProcessedCommands,Capture(peer,snapshot));
        }).ToArray();
        var candidates=members.Where(member=>member.Actor?.Raid is not null);
        foreach(var group in candidates.GroupBy(member=>member.Actor!.Id))
            if(group.Count()==1)group.First().Unique=true;
        var visible=candidates.Where(member=>member.Unique).Select(member=>member.Actor!).ToLookup(Scene);
        if(index is not null)
        {
            index.Members.Clear();
            foreach(var member in members)
                index.Members.TryAdd(member.Context.Session,member);
            index.Scenes=index.Members.Values.Where(member=>member.Actor?.Raid is not null).ToLookup(member=>Scene(member.Actor!));
        }
        int checks=0;
        foreach(var member in members.DistinctBy(m=>m.Context.Session))
        {
            var receiver=member.Context;
            if(receiver.TrySendProjection is null||!includeOrdinaryTown&&index is null)continue;
            var projection=_projections.GetValue(receiver.Session,static _=>new());
            var current=member.Actor;
            lock(projection.Gate)
            {
                if(current is null)
                {projection.Sent.Clear();projection.Pending.Clear();projection.Character=0;continue;}
                if(projection.Owner!=current.Owner||projection.Epoch!=current.Epoch||projection.Character!=current.Id
                    ||projection.Selection!=current.Selection||projection.Town!=current.Town||projection.Area!=current.Area)
                {
                    projection.Sent.Clear();projection.Pending.Clear();
                    projection.Owner=current.Owner;projection.Epoch=current.Epoch;projection.Character=current.Id;
                    projection.Selection=current.Selection;projection.Town=current.Town;projection.Area=current.Area;
                }
                var desired=visible[Scene(current)].Where(peer=>peer.Context.Session!=receiver.Session).ToDictionary(peer=>peer.Id);
                foreach(ushort id in desired.Keys.Concat(projection.Sent.Keys).Concat(projection.Pending.Keys).Distinct().ToArray())
                {
                    checks++;
                    if(!Project(current,projection,id,desired.GetValueOrDefault(id))&&!receiver.Session.Snapshot.Active)break;
                }
            }
        }
        return checks;
    }

    // Called with the receiver's projection gate held. Only the completed final frame advances Sent.
    private bool Project(Visible current,Projection projection,ushort id,Visible? next)
    {
        var receiver=current.Context;
        bool hadPending=projection.Pending.TryGetValue(id,out var pending);
        if(pending is {Retry:false}&&Same(pending.Peer,next))return true;
        var previous=projection.Sent.GetValueOrDefault(id);
        if(!hadPending&&Same(previous,next))return true;
        var frames=new List<byte[]>();
        bool replacing=next is not null&&previous is not null&&!Identity(previous,next);
        if(next is null||replacing)
        {
            frames.Add(Frame(6,LocalSocialPresencePackets.Remove(id)));
            if(next is null&&previous is not null&&LocalTownVisibility.IndexedRaidChannel(receiver.ChannelId)
                &&TryBuildRaidTeammateInfo(current,previous,id,out var teammateMode0,out var teammateMode1))
            {
                frames.Add(Frame(2,teammateMode0));
                frames.Add(Frame(2,teammateMode1));
            }
        }
        if(next is not null)
        {
            bool entering=previous is null||replacing||hadPending||previous.Raid!=next.Raid;
            if(entering)
            {
                var subject=next.Context.Session.Snapshot;
                var source=subject.Get<LocalAccountSnapshot>()?.Selected;
                if(source?.Id!=next.Id)
                {
                    RaidIndex(receiver.ChannelId)?.Invalidate();
                    return true;
                }
                var view=LocalEntryModule.View(source);
                if(LocalTownVisibility.IndexedRaidChannel(receiver.ChannelId))view=view with {Town=checked((byte)next.Town),Area=checked((byte)next.Area),
                    X=next.X,Y=next.Y,Direction=next.Direction};
                frames.Add(Frame(2,LocalActorProjection.Mode0(receiver,subject,view)));
                if(LocalTownVisibility.IndexedRaidChannel(receiver.ChannelId))
                {
                    frames.Add(Frame(2,LocalActorProjection.TownMode1(receiver,subject,next.Owner,view)));
                    frames.Add(Frame(23,receiver.Client110Bridge
                        ? Client110EntryPackets.Area(view with {AreaState=(byte)(source.State|1)})
                        : LocalEntryPackets.Area(next.Id,view.Town,view.Area,next.X,next.Y,next.Direction,(byte)(source.State|1))));
                }
            }
            if(!entering||!LocalTownVisibility.IndexedRaidChannel(receiver.ChannelId))frames.Add(Frame(22,LocalEntryPackets.Position(next.Id,next.X,next.Y,next.Direction)));
        }
        // A queued position-only update must still describe the actor's latest coordinates.
        // Keep full entry batches deliverable while the newly visible actor is moving.
        bool positionOnly=next is not null&&frames.Count==1;
        var intent=new Intent(checked(++projection.Version),next);
        projection.Pending[id]=intent;
        void Retry()
        {
            intent.Retry=true;
            RaidIndex(receiver.ChannelId)?.Invalidate();
            ScheduleRetry(receiver,projection);
        }
        bool Guard()
        {
            bool valid=SameScene(current,Capture(receiver))
                &&(next is null||(positionOnly?Same(next,Capture(next.Context)):SameScene(next,Capture(next.Context))));
            lock(projection.Gate)
            {
                if(!projection.Pending.TryGetValue(id,out var latest)||latest.Version!=intent.Version||intent.Retry)return false;
                if(!valid)Retry();
                return valid;
            }
        }
        void Sent()
        {
            lock(projection.Gate)
            {
                if(!projection.Pending.TryGetValue(id,out var latest)||latest.Version!=intent.Version)return;
                if(next is null)projection.Sent.Remove(id);else projection.Sent[id]=next;
                projection.Pending.Remove(id);
            }
        }
        if(receiver.TrySendProjection!(frames,Guard,Sent))return true;
        Retry();return false;
    }

    private void ScheduleRetry(RouteContext receiver,Projection projection)
    {
        if(RetryDelay<=TimeSpan.Zero||receiver.OnlinePeers is null||!receiver.Session.Snapshot.Active)return;
        if(Interlocked.CompareExchange(ref projection.RetryScheduled,1,0)!=0)return;
        var delay=RetryDelay;
        _=Task.Run(async()=>
        {
            try
            {
                await Task.Delay(delay);
                Volatile.Write(ref projection.RetryScheduled,0);
                if(!receiver.Session.Snapshot.Active)return;
                bool hasRetry;
                lock(projection.Gate)hasRetry=projection.Pending.Values.Any(item=>item.Retry);
                if(hasRetry)Refresh(receiver,movement:false);
            }
            catch {Volatile.Write(ref projection.RetryScheduled,0);}
        });
    }

    private static (int,Guid?,ushort,ushort) Scene(Visible actor)=>(actor.Context.ChannelId,actor.Raid,actor.Town,actor.Area);
    private static bool SameScene(Visible? first,Visible? second)=>first is null?second is null:
        second is not null&&Identity(first,second)&&Scene(first)==Scene(second);
    private Visible? Capture(RouteContext context)=>Capture(context,context.Session.Snapshot);
    private Visible? Capture(RouteContext context,SessionSnapshot snapshot)
    {
        var account=snapshot.Get<LocalAccountSnapshot>();
        if(!snapshot.Active||account is not {Phase:LocalEntryPhase.TownReady,Selected:{}}||account.OwnerGuid!=context.Session.Id
            ||snapshot.Get<LocalChannelState>() is not {Ready:true} channel
            ||snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||snapshot.Get<LocalRaidSharedPlayerProjection>() is {IsAreaTransitioning:true} sharedProjection
                &&sharedProjection.Current(account,channel))return null;
        var character=account.Selected;
        if(channel.Kind==LocalChannelKind.Town&&includeOrdinaryTown)
            return new(context,account.OwnerGuid,account.Epoch,channel.SelectionGeneration,character.Id,Guid.Empty,
                character.Town,character.Area,character.X,character.Y,character.Direction);
        if(!LocalTownVisibility.IndexedRaidChannel(context.ChannelId)||channel.Position is not {} point)return null;
        var raidId=LocalTownVisibility.RaidAudience(snapshot,account,channel,context.ChannelId);
        return new(context,account.OwnerGuid,account.Epoch,channel.SelectionGeneration,character.Id,raidId,
            point.Town,point.Area,point.X,point.Y,point.Direction);
    }
    private static bool Identity(Visible first,Visible second)=>first.Context.Session.Id==second.Context.Session.Id
        &&first.Owner==second.Owner&&first.Epoch==second.Epoch&&first.Selection==second.Selection&&first.Id==second.Id;
    private static bool Same(Visible? first,Visible? second)=>first is null?second is null:second is not null&&Identity(first,second)
        &&first.Raid==second.Raid&&first.Town==second.Town&&first.Area==second.Area
        &&first.X==second.X&&first.Y==second.Y&&first.Direction==second.Direction;
    private static bool TryBuildRaidTeammateInfo(Visible viewer,Visible departed,ushort id,out byte[] mode0,out byte[] mode1)
    {
        mode0=null!;mode1=null!;
        var viewerRaid=viewer.Context.Session.Snapshot.Get<LocalRaidState>();
        if(viewerRaid is null||viewerRaid.RaidId==Guid.Empty
            ||viewerRaid.Phase is not (LocalRaidPhase.Recruiting or LocalRaidPhase.Preparing or LocalRaidPhase.Running)
            ||!viewerRaid.Members.Contains(id))return false;
        var peerSnapshot=departed.Context.Session.Snapshot;
        if(!peerSnapshot.Active||peerSnapshot.Get<LocalAccountSnapshot>() is not {Selected:{} source} peerAccount
            ||source.Id!=id||peerAccount.OwnerGuid!=departed.Owner||peerAccount.Epoch!=departed.Epoch)return false;
        var peerRaid=peerSnapshot.Get<LocalRaidState>();
        if(peerRaid is null||peerRaid.RaidId!=viewerRaid.RaidId
            ||peerRaid.Phase is not (LocalRaidPhase.Recruiting or LocalRaidPhase.Preparing or LocalRaidPhase.Running))return false;
        var view=LocalEntryModule.View(source);
        if(peerSnapshot.Get<LocalChannelState>()?.Position is {} point)
            view=view with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),
                X=point.X,Y=point.Y,Direction=point.Direction};
        mode0=LocalActorProjection.Mode0(viewer.Context,peerSnapshot,view);
        mode1=LocalActorProjection.TownMode1(viewer.Context,peerSnapshot,departed.Owner,view);
        return true;
    }
    private static byte[] Frame(ushort opcode,byte[] body)=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,0,body);
}
