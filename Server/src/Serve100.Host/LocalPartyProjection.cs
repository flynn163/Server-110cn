using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalPartyModule
{
    private sealed record InstalledParty(Guid Generation,long Version,byte[] Endpoints);
    private sealed class PartyPublication { public InstalledParty? Installed; public Guid ReboundDungeonGeneration; public long ReboundDungeonVersion; }
    private readonly ConditionalWeakTable<GameSession,PartyPublication> _partyPublications=new();
    private readonly ConcurrentDictionary<Guid,long> _needsTownRosterRebind=new();
    internal TimeSpan TownEnterRetryDelay {get;init;}=TimeSpan.FromMilliseconds(120);
    private const int MaxTownEnterRetries=2;

    private void Publish(LocalPartyChange change,RouteContext source)
    {
        if(change.Events.IsDefaultOrEmpty)return;
        udpRelay?.RetireStale();
        foreach(var delta in change.Events)
        {
            if(delta.Before is {} before)
                foreach(var removed in before.Members.Where(member=>delta.After?.Members.Any(next=>next.Identity==member.Identity)!=true))
                {
                    // Publication can trail the sender's ACK. A player already readmitted elsewhere
                    // may have disconnected in the meantime. Only retire tickets from an older login.
                    var key=(removed.Identity.Account,removed.Identity.Character);
                    if(!string.Equals(change.Status,"Closed",StringComparison.OrdinalIgnoreCase)
                        &&_disconnectedTickets.TryGetValue(key,out var ticket)&&ticket.DisconnectEpoch<removed.Identity.Epoch)
                        _disconnectedTickets.TryRemove(new(key,ticket));
                    var recipient=Find(source,removed.Identity);
                    if(recipient?.TrySendBatch is {} send)
                    {
                        byte[] remove=recipient.Client110Bridge
                            ?Client110PartyPackets.Remove110(before.Id,(byte)Client110ChannelDirectoryPackets.DefaultServerGroup,checked((byte)removed.Identity.Channel))
                            :LocalPartyPackets.Remove(before.Id,0,checked((byte)removed.Identity.Channel));
                        send([Frame(9,remove)],()=>removed.Identity.IsCurrent(false)&&world.For(removed.Identity) is null);
                    }
                }
            if(delta.After is {} after)
            {
                // 110CN 铁律（DNF.exe 0x3ff3900 / 0x3ff853c / 0x3ff8662 实证）：
                // 副本战斗（Loading/Ready）期间严禁向剩余在线队友重发 N9(kind=0) FullSync 或 N11（会覆写元信息/重跑 C2115）；
                // 但在发生减员或队长移交时，必须按「[N10] -> N9(kind=2, 保留原稳定槽位) -> N26(newHostSlot)」精准下发，
                // 客户端会保留所有存活队友 PeerTransport，同时安全摘除离队者 CDungeonCharacter 并单槽 removePeer(leftSlot)。
                if(!source.Client110Bridge||!HasAnyOnlineMemberInActiveDungeon(after,source))
                    Roster(after,source);
                else if(delta.Before is {} priorRoster)
                    SendActiveDungeonMemberUpdate110(priorRoster,after,source,change.Status);
            }
        }
    }

    private void SendActiveDungeonMemberUpdate110(LocalPartyRoster before,LocalPartyRoster after,RouteContext source,string? status)
    {
        var departed=before.Members.Where(m=>after.Members.All(next=>next.Identity!=m.Identity)).ToArray();
        var joined=after.Members.Where(m=>before.Members.All(prev=>prev.Identity!=m.Identity)).ToArray();
        bool leaderChanged=before.Leader!=after.Leader;
        if(departed.Length==0&&joined.Length==0&&!leaderChanged)return;
        _needsTownRosterRebind[after.Generation]=after.Version;
        byte walkoutReason=string.Equals(status,"Kicked",StringComparison.OrdinalIgnoreCase)?(byte)1:(byte)0;
        byte leaderSlot=after.Members.Single(m=>m.Identity.Session.Id==after.Leader).Slot;
        var endpoints=joined.Length>0?PeerLists(after,source):null;
        var realtime=joined.Length>0?BuildRealtimeViews110(after,source):null;
        foreach(var member in after.Members)
        {
            if(joined.Any(j=>j.Identity==member.Identity))continue;
            var recipient=Find(source,member.Identity);
            if(recipient is not {Client110Bridge:true,TrySendBatch:{} send})continue;
            var frames=new List<byte[]>(departed.Length+joined.Length*3+4);
            foreach(var left in departed)
                frames.Add(Frame(Client110PartyPackets.WalkoutNoticeOpcode,Client110PartyPackets.Walkout110(left.Slot,walkoutReason)));
            foreach(var newcomer in joined)
            {
                var newcomerPeer=Find(source,newcomer.Identity);
                var newcomerChar=newcomerPeer?.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
                if(newcomerPeer is not null&&newcomerChar is not null)
                {
                    var view=LocalEntryModule.View(newcomerChar);
                    frames.Add(Frame(2,LocalActorProjection.Client110Mode0(recipient,newcomerPeer.Session.Snapshot,view)));
                    frames.Add(Frame(2,LocalActorProjection.Client110PeerMode1(recipient,newcomerPeer.Session.Snapshot,newcomerPeer.Session.Id,view)));
                }
            }
            if(endpoints?.GetValueOrDefault(member.Identity.Session.Id) is {} peerList)
                frames.Add(peerList.Frame);
            frames.Add(Frame(9,MemberUpdateBody110(after,member.Identity.Channel)));
            frames.Add(Frame(26,LocalPartyP2pPackets.Host(leaderSlot,after.Settings.Client110UnknownForest)));
            foreach(var newcomer in joined)
                frames.Add(Frame(3,LocalDungeonPackets.State(newcomer.Identity.Character)));
            if(realtime is {Count:>0})
                frames.Add(Frame(153,LocalPartyPeerPackets.Realtime(realtime,after.Settings.Client110UnknownForest)));
            var receiver=member.Identity;
            send(frames,()=>receiver.IsCurrent(false)&&world.For(receiver) is {} live
                &&live.Generation==after.Generation&&live.Version==after.Version);
        }
    }

    private List<LocalPartyRealtimeView> BuildRealtimeViews110(LocalPartyRoster roster,RouteContext source)
    {
        var list=new List<LocalPartyRealtimeView>(roster.Members.Length);
        foreach(var member in roster.Members)
        {
            var peer=Find(source,member.Identity);
            var character=peer?.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
            byte hp=100;
            if(character is not null)
            {
                var run=peer?.Session.Snapshot.Get<LocalDungeonState>();
                if(run is {Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready})
                {
                    if(run.Death is not null)hp=0;
                    else
                    {
                        long maxHp=Math.Max(1L,character.Stats.Get("hp_max"));
                        long curHp=character.Gameplay.Progression.Hp;
                        hp=(byte)Math.Clamp((curHp*100L+maxHp-1)/maxHp,curHp>0?1:0,100);
                    }
                }
                else hp=LocalEntryModule.View(character).Stats[84];
            }
            list.Add(new(member.Identity.Character,hp,0,0,0));
        }
        return list;
    }

    private byte[] MemberUpdateBody110(LocalPartyRoster roster,int channel)
    {
        var preferences=roster.Settings;
        var leader=roster.Members.Single(member=>member.Identity.Session.Id==roster.Leader);
        byte group=(byte)Client110ChannelDirectoryPackets.DefaultServerGroup;
        var detail=new LocalOculusPartySelfView(9999,roster.Id,group,checked((byte)channel),0,leader.Identity.Character,
            preferences.Dungeon,preferences.Difficulty,preferences.TitleStyle,preferences.SemiRaidType,preferences.SemiRaidMode,new(0,0,0),
            new(preferences.KindRaw,0,preferences.Capacity,preferences.DetailRaw6,preferences.DetailRaw8,0,0,0,0,0,0,0,preferences.OptionsRaw,0,0),
            new(0,0,0,0,0,0,0),new(0,leader.Slot,0,0,0,0,0,0,0)) {TitleBytes=preferences.TitleBytes.ToArray()};
        var members=roster.Members.Select(member=>new LocalPartyMemberView(member.Slot,member.Identity.Character,new(0,0,0,0,0,0,0))).ToArray();
        return Client110PartyPackets.MembersUpdate110(detail,members,leader.Slot,LegionRows110(roster,channel),MemberFatigues110(roster));
    }

    private static Client110PartyFatigueRow[]? MemberFatigues110(LocalPartyRoster roster)
    {
        var rows=new Client110PartyFatigueRow[roster.Members.Length];
        var now=DateTimeOffset.UtcNow;
        int index=0;
        foreach(var member in roster.Members.OrderBy(m=>m.Slot))
        {
            var character=member.Identity.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
            if(character is null||character.Id!=member.Identity.Character)
                return null;
            var refreshed=LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression,now);
            ushort limit=refreshed.FatigueLimit;
            ushort remaining=Math.Min(refreshed.Fatigue,limit);
            ushort used=(ushort)(limit-remaining);
            rows[index++]=new(member.Slot,used,limit);
        }
        return rows;
    }

    private Client110LegionPartyRow[]? LegionRows110(LocalPartyRoster roster,int channel)
    {
        if(channel is not (81 or 84 or 91) || world.ReadLegionProgress is not {} read)return null;
        var rows=new Client110LegionPartyRow[roster.Members.Length];
        int index=0;
        foreach(var member in roster.Members.OrderBy(m=>m.Slot))
        {
            var identity=member.Identity;
            var snapshot=identity.Session.Snapshot;
            if(identity.RaidChannel!=channel||snapshot.Get<LocalAccountSnapshot>()?.Selected is not {} character
                ||character.Id!=identity.Character||snapshot.Get<LocalAssetsSnapshot>() is not {} assets
                ||assets.CharacterId!=identity.Character||assets.Owner!=identity.Owner||assets.Epoch!=identity.Epoch)
                return null;
            var progress=character.Gameplay.Progression;
            ushort used=(ushort)Math.Max(0,progress.FatigueLimit-progress.Fatigue);
            var (entries,mask)=read(identity,channel);
            rows[index++]=new(member.Slot,used,progress.FatigueLimit,entries,
                (mask&1)!=0,(mask&2)!=0,(mask&4)!=0,channel==81&&(mask&8)!=0);
        }
        return rows;
    }

    private static bool HasAnyOnlineMemberInActiveDungeon(LocalPartyRoster roster,RouteContext source)
    {
        foreach(var member in roster.Members)
        {
            var peer=Find(source,member.Identity);
            var phase=peer?.Session.Snapshot.Get<LocalDungeonState>()?.Phase;
            if(phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
                return true;
        }
        return false;
    }

    private void Roster(LocalPartyRoster roster,RouteContext source,LocalPartyIdentity? onlyReceiver=null,bool skipInstalled=false)
    {
        var endpoints=PeerLists(roster,source);
        // N9 constructs a new peer transport from fields installed by N11.
        // Never publish a multi-member roster with default endpoint/key data.
        if(roster.Members.Length>1&&endpoints is null)return;
        foreach(var member in roster.Members)
            if(onlyReceiver is null||member.Identity==onlyReceiver)
                SendRoster(roster,source,member.Identity,endpoints?.GetValueOrDefault(member.Identity.Session.Id),skipInstalled);
    }

    private void SendRoster(LocalPartyRoster roster,RouteContext source,LocalPartyIdentity receiver,(byte[] Frame,Func<bool> Guard)? endpoints,bool skipInstalled)
    {
        var recipient=Find(source,receiver);
        if(recipient?.TrySendBatch is null)return;
        var receipt=_partyPublications.GetValue(receiver.Session,static _=>new());
        var installed=Volatile.Read(ref receipt.Installed);
        if(skipInstalled&&installed is not null&&installed.Generation==roster.Generation&&installed.Version==roster.Version
            &&endpoints is {} candidate&&candidate.Frame.AsSpan().SequenceEqual(installed.Endpoints))return;
        var frames=new List<byte[]>();
        var realtime=recipient.Client110Bridge?new List<LocalPartyRealtimeView>(roster.Members.Length):null;
        foreach(var member in roster.Members)
        {
            var peer=member.Identity.Session==receiver.Session?recipient:Find(source,member.Identity);
            if(member.Identity.Session!=receiver.Session)
            {
                if(peer is null||!member.Identity.IsCurrent(false))return;
                frames.AddRange(Actor(peer,recipient));
            }
            if(realtime is not null)
            {
                var character=peer?.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
                byte hp=character is null?(byte)100:LocalEntryModule.View(character).Stats[84];
                realtime.Add(new(member.Identity.Character,hp,0,0,0));
            }
        }
        if(endpoints is {} initialized)frames.Add(initialized.Frame);
        frames.Add(Frame(9,RosterBody(roster,receiver.Channel,recipient.Client110Bridge,
            recipient.Client110Bridge?LegionRows110(roster,receiver.Channel):null,
            recipient.Client110Bridge?MemberFatigues110(roster):null)));
        if(endpoints is {} refreshed)frames.Add(refreshed.Frame);
        if(recipient.Client110Bridge)
        {
            byte leaderSlot=roster.Members.Single(member=>member.Identity.Session.Id==roster.Leader).Slot;
            frames.Add(Frame(26,LocalPartyP2pPackets.Host(leaderSlot,roster.Settings.Client110UnknownForest)));
        }
        if(realtime is {Count:>0})frames.Add(Frame(153,LocalPartyPeerPackets.Realtime(realtime,roster.Settings.Client110UnknownForest)));
        // Keep the dependency prefix and roster atomic. A C2 update replaces
        // this entire unsent batch, including the required initial N9.
        bool Current()=>receiver.IsCurrent(false)&&world.For(receiver) is {} current
            &&current.Generation==roster.Generation&&current.Version==roster.Version
            &&roster.Members.All(member=>member.Identity.IsCurrent(false))
            &&(endpoints is null||endpoints.Value.Guard());
        Volatile.Write(ref receipt.Installed,null);
        if(recipient.TrySendProjection is {} publish&&endpoints is {} actual)
            publish(frames,Current,()=>Volatile.Write(ref receipt.Installed,new(roster.Generation,roster.Version,actual.Frame)));
        else recipient.TrySendBatch(frames,Current);
    }

    private static byte[] RosterBody(LocalPartyRoster roster,int channel,bool client110Bridge=false,
        Client110LegionPartyRow[]? legion=null,Client110PartyFatigueRow[]? fatigues=null)
    {
        var preferences=roster.Settings;
        var leader=roster.Members.Single(member=>member.Identity.Session.Id==roster.Leader);
        byte group=client110Bridge?(byte)Client110ChannelDirectoryPackets.DefaultServerGroup:(byte)0;
        var detail=new LocalOculusPartySelfView(9999,roster.Id,group,checked((byte)channel),0,leader.Identity.Character,
            preferences.Dungeon,preferences.Difficulty,preferences.TitleStyle,preferences.SemiRaidType,preferences.SemiRaidMode,new(0,0,0),
            new(preferences.KindRaw,0,preferences.Capacity,preferences.DetailRaw6,preferences.DetailRaw8,0,0,0,0,0,0,0,preferences.OptionsRaw,0,0),
            new(0,0,0,0,0,0,0),new(0,leader.Slot,0,0,0,0,0,0,0)) {TitleBytes=preferences.TitleBytes.ToArray()};
        var members=roster.Members.Select(member=>new LocalPartyMemberView(member.Slot,member.Identity.Character,new(0,0,0,0,0,0,0))).ToArray();
        if(!client110Bridge)return LocalPartyPackets.Members(detail,members,leader.Slot);
        return legion is null&&members.Length==1&&members[0].Slot==0&&leader.Slot==0
            ?Client110PartyPackets.Self110(detail,fatigues)
            :Client110PartyPackets.Members110(detail,members,leader.Slot,legion:legion,fatigues:fatigues);
    }

    private bool TryQueueInvitation(LocalPartyInvitation invitation,RouteContext source)
    {
        var sender=Find(source,invitation.Inviter);var recipient=Find(source,invitation.Invitee);
        if(sender is null||recipient?.TrySendBatch is null)return false;
        var frames=Actor(sender,recipient).ToList();
        var character=sender.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
        if(character is null)return false;
        // N7 writes this same native town-condition cache after Mode0. Do not
        // clear the real value or reinterpret it as independent HP/MP.
        ushort condition=LocalEntryModule.View(character).Stats[84];
        uint partyId=world.For(invitation.Inviter)?.Id??0;
        byte[] inviteBody=recipient.Client110Bridge
            ?Client110PartyPackets.Invite110(invitation.Inviter.Character,invitation.Peer,partyId,condition)
            :LocalPartyPeerPackets.Invite(invitation.Inviter.Character,invitation.Peer,partyId,condition);
        frames.Add(Frame(7,inviteBody));
        return recipient.TrySendBatch(frames,()=>world.Pending(invitation));
    }

    private void Decline(LocalPartyInvitation invitation,uint rawValue,RouteContext source)
    {
        var recipient=Find(source,invitation.Inviter);
        if(recipient?.TrySendBatch is not {} send)return;
        send([Frame(8,LocalPartyPeerPackets.Declined(invitation.Invitee.Character,rawValue))],
            ()=>recipient.Client110Bridge?world.CanSendDecline(invitation)
                :invitation.Inviter.IsCurrent(false)&&invitation.Invitee.IsCurrent(false));
    }

    private static IEnumerable<byte[]> Actor(RouteContext peer,RouteContext? recipient=null)
    {
        var character=peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
        if(character is null)yield break;
        var view=ActorView(peer.Session.Snapshot,character);
        var target=recipient??peer;
        if(target.Client110Bridge)
        {
            // Spec 3.3: Under Client110Bridge, Client110SocialModule exclusively owns town N2/N6/N23/N24
            // visibility and 110CN N2 Mode1 clears worn slots when count==0. Supply only 110CN N2 Mode0
            // so cross-area invite/roster UID lookups resolve the peer without 100-cap or Mode1 leakage.
            yield return Frame(2,LocalActorProjection.Mode0(target,peer.Session.Snapshot,view));
            yield break;
        }
        yield return Frame(2,LocalActorProjection.Mode0(peer,view));
        yield return Frame(2,LocalActorProjection.Mode1(peer,view,full:true));
        // N13/list46 and N14/worn contain no actor identity: they update the
        // recipient's own inventory. Foreign actors carry their worn talismans
        // in N2 instead; never broadcast another owner's inventory refresh.
    }

    private static LocalCharacterView ActorView(SessionSnapshot snapshot,LocalCharacter character)
    {
        var view=LocalEntryModule.View(character);
        return snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.SpecialLobby,Position:{} point}
            ?view with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),X=point.X,Y=point.Y,Direction=point.Direction}:view;
    }

    // Bit0 enables the authorized native actor click/menu guard.
    private static byte[] PeerArea(LocalCharacter character,LocalTownPoint point)=>Frame(23,LocalEntryPackets.Area(
        character.Id,checked((byte)point.Town),checked((byte)point.Area),point.X,point.Y,point.Direction,(byte)(character.State|1)));

    private static List<byte[]> TownPeerFrames(RouteContext peer,SessionSnapshot before,LocalCharacter character,LocalTownPoint point,
        bool entering,bool mayChange,bool moved,ushort opcode)
    {
        var frames=new List<byte[]>();
        if(entering||mayChange)
        {
            var after=peer.Session.Snapshot;
            var view=ActorView(after,character);
            var prior=before.Get<LocalAccountSnapshot>()?.Selected;
            bool compare=!entering&&prior is not null&&opcode is not (19 or 35 or LocalEntryPackets.MotionOpcode);
            var old=compare?ActorView(before,prior!):null;
            // A C19 appearance is delivered through the outfit coalescer.
            if(entering||opcode!=19)
            {
                var body=LocalActorProjection.Mode0(peer,after,view);
                if(old is null||!body.AsSpan().SequenceEqual(LocalActorProjection.Mode0(peer,before,old)))frames.Add(Frame(2,body));
            }
            var details=LocalActorProjection.TownMode1(peer,after,peer.Session.Id,view);
            if(old is null||!details.AsSpan().SequenceEqual(LocalActorProjection.TownMode1(peer,before,peer.Session.Id,old)))frames.Add(Frame(2,details));
        }
        if(entering)frames.Add(PeerArea(character,point));
        else if(moved)frames.Add(Frame(22,LocalEntryPackets.Position(character.Id,point.X,point.Y,point.Direction)));
        return frames;
    }

    private static bool MayChangeActor(SessionSnapshot before,SessionSnapshot after,LocalCharacter? prior,LocalCharacter current,ushort opcode)
    {
        if(prior is null)return true;
        if(opcode is 19 or 35 or LocalEntryPackets.MotionOpcode)
        {
            if(prior.Stats==current.Stats)return false;
            // Another revision during a move can also contain a quest reward.
            return current.Revision-prior.Revision is <0 or >1||!prior.Stats.HasSameValues(current.Stats);
        }
        return !prior.Stats.HasSameValues(current.Stats)||prior.Name!=current.Name||prior.Job!=current.Job||prior.Level!=current.Level
            ||prior.Weapon!=current.Weapon||prior.Worn!=current.Worn||ProfileChanged(prior,current)
            ||before.Get<LocalDisguiseState>()!=after.Get<LocalDisguiseState>()
            ||before.Get<LocalUniqueAvatarActionState>()!=after.Get<LocalUniqueAvatarActionState>();
    }

    // Only inputs consumed by the town actor need wire comparison. In
    // particular, a mailbox, wallet or shortcut change has no actor payload.
    private static bool ProfileChanged(LocalCharacter prior,LocalCharacter current)
    {
        var a=prior.Gameplay;var b=current.Gameplay;
        if(ReferenceEquals(a,b))return false;
        return a.Progression.GrowType!=b.Progression.GrowType||a.Progression.Present(prior.Level).Experience!=b.Progression.Present(current.Level).Experience
            ||a.Guild!=b.Guild||a.NameTag!=b.NameTag||a.Skills!=b.Skills||a.SkillStyles!=b.SkillStyles||a.BuffRegistration?.Skill!=b.BuffRegistration?.Skill
            ||a.AuraSkinUnlocked!=b.AuraSkinUnlocked||a.PetSkinUnlocked!=b.PetSkinUnlocked
            ||a.SpecialAssets.Items!=b.SpecialAssets.Items||LocalEquipmentSlotRules.UnlockMask(a.Quests)!=LocalEquipmentSlotRules.UnlockMask(b.Quests);
    }

    private void RefreshTownPeers(SessionSnapshot before,RouteContext context,ushort opcode=0)
    {
        // Spec 3.3: Under Client110Bridge, Client110SocialModule exclusively owns town & special lobby
        // N2/N6/N23/N24 visibility; never emit 100-cap 13B PeerArea (N23) or legacy Mode1 here.
        if(context.Client110Bridge)
        {
            if(!Client110SocialModule.HandlesVisibilityOpcode(opcode))
                Client110SocialModule.NotifyTownDepartureIfNeeded(before,context,world,bakalRaid,raids:null);
            RefreshClient110CrossAreaPartyPeers(before,context,opcode);
            return;
        }
        if(context.Session.Snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.SpecialLobby,SpecialChannelId:72 or 73}
            ||before.Get<LocalChannelState>() is {Kind:LocalChannelKind.SpecialLobby,SpecialChannelId:72 or 73})
        {RefreshRaidPeers(before,context,opcode);return;}
        var previous=before.Get<LocalAccountSnapshot>();var prior=previous?.Selected;
        var after=context.Session.Snapshot;var account=after.Get<LocalAccountSnapshot>();
        bool retired=prior is not null&&(account?.Selected?.Id!=prior.Id||account.OwnerGuid!=previous!.OwnerGuid
            ||account.Epoch!=previous.Epoch||before.Get<LocalChannelState>()?.SelectionGeneration!=after.Get<LocalChannelState>()?.SelectionGeneration);
        var identity=CaptureScope(context.Session,context.ChannelId);
        var previousPosition=prior is null?null:VisiblePoint(before,prior);
        var position=account?.Selected is {} selected?VisiblePoint(after,selected):null;
        // Update even for read-only routes: readiness/selection may have changed
        // on another owner before this connection's next packet.
        _townPeers.Observe(context);
        if(identity is null)
        {
            if(prior is not null&&(retired||ScopeReady(before,context.ChannelId)))Depart(prior.Id,context);
            return;
        }
        if(retired)Depart(prior!.Id,context);
        var character=account!.Selected!;
        position=VisiblePoint(after,character);
        bool ready=retired||!ScopeReady(before,context.ChannelId);
        bool changedArea=previousPosition is null||previousPosition.Town!=position.Town||previousPosition.Area!=position.Area;
        bool moved=previousPosition?.X!=position.X||previousPosition?.Y!=position.Y||previousPosition?.Direction!=position.Direction;
        bool condition=MayChangeActor(before,after,prior,character,opcode);
        if(!ready&&!changedArea&&!moved&&!condition)return;
        var neighbours=_townPeers.Neighbours(context,previousPosition,position);
        List<byte[]>? frames=null;
        byte[]? areaFrame=null;
        foreach(var peer in neighbours)
        {
            if(peer.Session==context.Session||peer.ChannelId!=context.ChannelId||peer.Client110Bridge)continue;
            var other=CaptureScope(peer.Session,peer.ChannelId);
            var otherCharacter=peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
            if(other is null||otherCharacter is null)continue;
            var otherPosition=VisiblePoint(peer.Session.Snapshot,otherCharacter);
            if(!LocalTownVisibility.SharedArea(otherPosition,position))
            {
                if(changedArea&&previousPosition is not null&&LocalTownVisibility.SharedArea(otherPosition,previousPosition))
                    peer.TrySendBatch?.Invoke([areaFrame??=PeerArea(character,position)],()=>LeftArea(identity,other,previousPosition));
                continue;
            }
            bool Guard()=>identity.IsCurrent()&&other.IsCurrent()
                &&context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} current
                &&peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} target
                &&VisiblePoint(context.Session.Snapshot,current) is {} here&&VisiblePoint(peer.Session.Snapshot,target) is {} there
                &&here.Town==position.Town&&here.Area==position.Area&&there.Town==position.Town&&there.Area==position.Area;
            bool entering=ready||changedArea;
            // The regular Mode0 projection carries the native town-condition
            // ratio. N153's other raw fields have not been proved and are not fabricated.
            frames??=TownPeerFrames(context,before,character,position,entering,condition,moved,opcode);
            if(frames.Count>0)
            {
                if(entering)SendTownEnterBatch(peer,context,frames,Guard);
                else peer.TrySendBatch?.Invoke(frames,Guard);
            }
            if(entering)
                SendTownEnterBatch(context,peer,[..Actor(peer),PeerArea(otherCharacter,otherPosition)],Guard);
        }
    }

    private void SendTownEnterBatch(RouteContext receiver,RouteContext subject,IReadOnlyList<byte[]> frames,Func<bool> guard,int attempt=0)
    {
        if(receiver.Client110Bridge||subject.Client110Bridge||receiver.TrySendBatch is not {} send)return;
        int scheduled=0;
        void RetryOnce()
        {
            if(attempt>=MaxTownEnterRetries||TownEnterRetryDelay<=TimeSpan.Zero)return;
            if(Interlocked.CompareExchange(ref scheduled,1,0)!=0)return;
            if(!receiver.Session.Snapshot.Active||!subject.Session.Snapshot.Active)return;
            ScheduleTownEnterRetry(receiver,subject,attempt+1);
        }
        bool GuardWithRetry()
        {
            if(guard())return true;
            RetryOnce();
            return false;
        }
        if(!send(frames,GuardWithRetry))RetryOnce();
    }

    private void ScheduleTownEnterRetry(RouteContext receiver,RouteContext subject,int attempt)
    {
        var delay=TimeSpan.FromMilliseconds(TownEnterRetryDelay.TotalMilliseconds*attempt);
        _=Task.Run(async()=>
        {
            try
            {
                await Task.Delay(delay);
                RetryTownEnter(receiver,subject,attempt);
            }
            catch { }
        });
    }

    private void RetryTownEnter(RouteContext receiver,RouteContext subject,int attempt)
    {
        if(receiver.Client110Bridge||subject.Client110Bridge||receiver.Session==subject.Session||receiver.ChannelId!=subject.ChannelId)return;
        if(!receiver.Session.Snapshot.Active||!subject.Session.Snapshot.Active)return;
        var receiverId=CaptureScope(receiver.Session,receiver.ChannelId);
        var subjectId=CaptureScope(subject.Session,subject.ChannelId);
        var receiverSnapshot=receiver.Session.Snapshot;
        var subjectSnapshot=subject.Session.Snapshot;
        var receiverChar=receiverSnapshot.Get<LocalAccountSnapshot>()?.Selected;
        var subjectChar=subjectSnapshot.Get<LocalAccountSnapshot>()?.Selected;
        if(receiverId is null||subjectId is null||receiverChar is null||subjectChar is null)return;
        var receiverPos=VisiblePoint(receiverSnapshot,receiverChar);
        var subjectPos=VisiblePoint(subjectSnapshot,subjectChar);
        if(!LocalTownVisibility.SharedArea(receiverPos,subjectPos))return;
        var view=ActorView(subjectSnapshot,subjectChar);
        var frames=new List<byte[]>
        {
            Frame(2,LocalActorProjection.Mode0(subject,subjectSnapshot,view)),
            Frame(2,LocalActorProjection.TownMode1(subject,subjectSnapshot,subject.Session.Id,view)),
            PeerArea(subjectChar,subjectPos)
        };
        bool Guard()=>receiverId.IsCurrent()&&subjectId.IsCurrent()
            &&receiver.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} current
            &&subject.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} target
            &&VisiblePoint(receiver.Session.Snapshot,current) is {} here&&VisiblePoint(subject.Session.Snapshot,target) is {} there
            &&here.Town==subjectPos.Town&&here.Area==subjectPos.Area&&there.Town==subjectPos.Town&&there.Area==subjectPos.Area;
        SendTownEnterBatch(receiver,subject,frames,Guard,attempt);
    }

    private void Depart(ushort uid,RouteContext source)
    {
        if(source.Client110Bridge)return;
        foreach(var peer in _townPeers.Channel(source))
        {
            if(peer.Session==source.Session||peer.ChannelId!=source.ChannelId||peer.Client110Bridge)continue;
            var receiver=CaptureScope(peer.Session,peer.ChannelId);
            if(receiver is null||receiver.Character==uid)continue;
            bool Guard()=>receiver.IsCurrent(false)&&!_townPeers.HasCharacter(source.ChannelId,uid)
                &&world.For(receiver)?.Members.Any(member=>member.Identity.Character==uid)!=true;
            peer.TrySendBatch?.Invoke([Frame(6,LocalPartyPeerPackets.LeaveActor(uid))],Guard);
        }
    }
    // A rapid A -> B -> C must still remove the actor from A even if the
    // first departure waits in that observer's send queue until after C.
    private static bool LeftArea(LocalPartyIdentity source,LocalPartyIdentity receiver,LocalTownPoint previous)
    {
        var from=source.Session.Snapshot;var to=receiver.Session.Snapshot;
        return source.IsCurrent()&&receiver.IsCurrent()
            &&from.Get<LocalAccountSnapshot>()?.Selected is {} actor&&to.Get<LocalAccountSnapshot>()?.Selected is {} viewer
            &&!LocalTownRules.SameArea(VisiblePoint(from,actor),previous)&&LocalTownVisibility.SharedArea(VisiblePoint(to,viewer),previous);
    }

    private void RefreshClient110CrossAreaPartyPeers(SessionSnapshot before,RouteContext context,ushort opcode)
    {
        var after=context.Session.Snapshot;
        var identity=CaptureScope(context.Session,context.ChannelId);
        if(identity is null||after.Get<LocalAccountSnapshot>()?.Selected is not {} character)return;
        if(world.For(identity) is not {} roster)return;

        // 1) 副本内发生过 N9(kind=2) 增量减员的队伍，在成员退回城镇落地后单次重绑完整 SendRoster (N11+N9(kind=0)+N11+N26+N153)。
        var dungeon=after.Get<LocalDungeonState>();
        if((dungeon is null||dungeon.Phase==LocalDungeonPhase.Idle)
            &&_needsTownRosterRebind.TryGetValue(roster.Generation,out long rebindVersion))
        {
            var pub=_partyPublications.GetValue(context.Session,static _=>new());
            if(pub.ReboundDungeonGeneration!=roster.Generation||pub.ReboundDungeonVersion!=rebindVersion)
            {
                pub.ReboundDungeonGeneration=roster.Generation;
                pub.ReboundDungeonVersion=rebindVersion;
                Roster(roster,context,onlyReceiver:identity,skipInstalled:false);
            }
            if(!HasAnyOnlineMemberInActiveDungeon(roster,context)
                &&roster.Members.All(m=>_partyPublications.TryGetValue(m.Identity.Session,out var p)
                    &&p.ReboundDungeonGeneration==roster.Generation&&p.ReboundDungeonVersion==rebindVersion))
            {
                _needsTownRosterRebind.TryRemove(new KeyValuePair<Guid,long>(roster.Generation,rebindVersion));
            }
        }

        // 2) 当玩家在赛丽亚房或异区域换装/变更名望属性时（跳过纯走步移动 C35/C19/Motion），向不在同屏可见集内的同队队友单播最新 110CN Mode0。
        if(roster.Members.Length<2||opcode is 19 or 35 or LocalEntryPackets.MotionOpcode)return;
        var prior=before.Get<LocalAccountSnapshot>()?.Selected;
        if(prior is null||prior.Id!=character.Id||!MayChangeActor(before,after,prior,character,opcode))return;
        var myPos=VisiblePoint(after,character);
        var view=ActorView(after,character);
        var oldView=ActorView(before,prior);
        var sender=roster.Members.Single(m=>m.Identity==identity);
        foreach(var member in roster.Members)
        {
            if(member.Identity==identity)continue;
            var peer=Find(context,member.Identity);
            if(peer is not {Client110Bridge:true,TrySendBatch:{} send})continue;
            var peerChar=peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
            if(peerChar is null)continue;
            var peerPos=VisiblePoint(peer.Session.Snapshot,peerChar);
            if(LocalTownVisibility.SharedArea(peerPos,myPos))continue;
            byte[] nextMode0=LocalActorProjection.Mode0(peer,after,view);
            if(nextMode0.AsSpan().SequenceEqual(LocalActorProjection.Mode0(peer,before,oldView)))continue;
            // A player can leave and rejoin the same slot without changing selection.
            // Keep both original memberships, while allowing unrelated roster updates.
            send([Frame(2,nextMode0)],()=>member.Identity.IsCurrent(false)&&identity.IsCurrent(false)
                &&world.FindById(roster.Id) is {} live&&live.Generation==roster.Generation
                &&live.Members.Any(m=>ReferenceEquals(m,sender))&&live.Members.Any(m=>ReferenceEquals(m,member)));
        }
    }

    internal static LocalTownPoint VisiblePoint(SessionSnapshot snapshot,LocalCharacter character)
        =>snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.SpecialLobby,Position:{} position}?position:LocalTownRules.Point(character);
    private static bool ScopeReady(SessionSnapshot snapshot,int channel)=>channel switch
    {54=>LocalEvildomWarPartyRules.Ready(snapshot,channel),66=>LocalEvildomChallengePartyRules.Ready(snapshot,channel),_=>LocalPartyAuthority.Ready(snapshot)};
}
