using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class LocalGuildLifecycleModule(ILocalGuildLifecycleStore guilds,ILocalSocialTransferStore social,TimeProvider? clock=null,
    Client110GuildStateStore? guildState110=null)
{
    private readonly TimeProvider _clock=clock??TimeProvider.System;
    private long Now=>_clock.GetUtcNow().ToUnixTimeSeconds();
    private ValueTask<LocalGuildSnapshot?> ReadGuild(LocalAccountSnapshot account,CancellationToken token)=>guilds.ReadGuildAsync(account,token);
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)yield return route.Key is{Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143}
            ?new(route.Key,new StateHandler(this,route.Value)):route;
        foreach(var route in Routes())yield return route;
    }
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        foreach(ushort op in new ushort[]{126,151,152,153,155,303,350})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler(this));
    }
    private sealed class Handler(LocalGuildLifecycleModule module):IFrameHandler
    {public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)=>module.Handle(packet,context,token);}
    internal async ValueTask RestoreTownGuildAsync(RouteContext context,ushort sequence,CancellationToken token)
    {
        if(context.Session.Snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected.Gameplay.Guild:not null})
            return;
        await using var owners=await LocalSocialOwners.AcquireAsync([context],token);
        var participant=await ReadOwner(context,owners.Snapshot(context),token);
        var guild=await ReadGuild(participant.Account,token)??throw new InvalidDataException("Guild town restoration lost its durable membership");
        byte grade=participant.Account.Selected!.Gameplay.Guild!.Grade;
        var frames=new List<byte[]>
        {
            Frame(0,70,sequence,LocalGuildPackets.Info(View(guild,new Dictionary<string,RouteContext>{{participant.Account.Account,context}}),grade,context.Client110Bridge)),
            Frame(0,127,sequence,[grade])
        };
        if(guild.Hall is {} hall)frames.Add(LocalGuildModule.HallFrame(hall,sequence));
        await owners.ReleaseReservationsAsync();
        await LocalSocialDelivery.SendFramesAsync(context,frames,token);
    }
    private sealed class StateHandler(LocalGuildLifecycleModule module,IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            await module.RestoreTownGuildAsync(context,packet.Sequence,token);
            return result;
        }
    }
    private sealed record Publication(LocalSocialParticipant Participant,LocalGuildInvitation? Invitation=null):IModuleOutcome
    {
        public string Status=>"GuildMembership";
        public ImmutableArray<IModuleState> StateChanges
        {
            get
            {
                ImmutableArray<IModuleState> result=Participant.Assets is null?[Participant.Account]:[Participant.Account,Participant.Assets];
                return Invitation is null?result:result.Add(Invitation);
            }
        }
    }
    private static LocalGuildInvitation Cleared=>new(Guid.Empty,0,0,Guid.Empty,0,0,0,0);
    private async ValueTask<RouteResult> Handle(WirePacket packet,RouteContext context,CancellationToken token)
    {
        LocalSocialOwners? owners=null;bool commitInvoked=false,sendingSuccess=false;
        try
        {
            var request=LocalGuildPackets.ReadMembership(packet.Opcode,packet.Body);
            LocalGuildApplicant? application=null;
            if(packet.Opcode==350&&context.NativeRequestIsNew==false)throw new InvalidDataException("Old guild approval frame");
            var peers=new[]{context}.Concat(context.OnlinePeers?.Invoke()??[]).DistinctBy(p=>p.Session).ToArray();
            RouteContext actorContext=context;LocalGuildInvitation? invitation=null;
            if(packet.Opcode==152)
            {
                invitation=context.Session.Snapshot.Get<LocalGuildInvitation>();
                if(invitation is null||invitation.Expires<=Now||invitation.Recipient!=context.Session.Id)
                    throw new InvalidDataException("Guild invitation expired or absent");
                actorContext=peers.SingleOrDefault(p=>p.Session.Id==invitation.Inviter)
                    ??throw new InvalidDataException("Guild inviter is no longer online");
            }
            var actorExpected=actorContext.Session.Snapshot.Get<LocalAccountSnapshot>()??throw new LocalEntryLeaseException();
            var guild=await guilds.ReadGuildAsync(actorExpected,token)??throw new InvalidDataException("Guild actor is no longer a member");
            var actor=actorExpected.Selected??throw new LocalEntryLeaseException();
            LocalSocialCharacter target;
            if(packet.Opcode==152)
            {
                var own=context.Session.Snapshot.Get<LocalAccountSnapshot>()??throw new LocalEntryLeaseException();
                target=new(own,own.Selected??throw new LocalEntryLeaseException());
            }
            else if(packet.Opcode==350)
            {
                if(request.Server!=1||request.Target is 0 or >ushort.MaxValue)throw new InvalidDataException("Invalid guild applicant identity");
                var shown=LocalGuildApplicantList.Require(context.Session.Snapshot.Get<LocalGuildApplicantList>(),actorExpected,request.Target);
                var applicants=await guilds.ReadApplicationsAsync(actorExpected,352,token);
                application=applicants.Rows.FirstOrDefault(a=>a.Character==request.Target&&a.Request==shown)??throw new InvalidDataException("Guild applicant is absent");
                target=await social.FindSocialCharacterAsync(application.Name,token)??throw new InvalidDataException("Guild applicant character is absent");
                if(target.Character.Id!=request.Target)throw new InvalidDataException("Guild applicant identity changed");
            }
            else if(packet.Opcode==303||packet.Opcode==153&&request.Name.Length==0)
            {
                if(packet.Opcode==153&&request.Server!=0)throw new InvalidDataException("Native self leave requires the empty local identity");
                target=new(actorExpected,actor);
            }
            else
            {
                if(request.Server!=1||string.IsNullOrWhiteSpace(request.Name))throw new InvalidDataException("Guild target must use the current server identity");
                target=await social.FindSocialCharacterAsync(request.Name,token)??throw new InvalidDataException("Guild target character is absent");
            }
            var expected=new Dictionary<string,LocalAccountSnapshot>(StringComparer.Ordinal){{actorExpected.Account,actorExpected}};
            expected[target.Account.Account]=target.Account;
            if(packet.Opcode==303)
                foreach(var member in guild.Members)
                {
                    var found=await social.FindSocialCharacterAsync(member.Name,token)??throw new InvalidDataException("Guild dissolution member is absent");
                    if(found.Character.Id!=member.Id)throw new InvalidDataException("Guild member identity changed");
                    expected[found.Account.Account]=found.Account;
                }
            // Reserve current online guild observers too, so membership and the
            // native roster notifications cannot overtake another publication.
            foreach(var peer in peers)
                if(peer.Session.Snapshot.Get<LocalAccountSnapshot>() is {} online&&online.Selected?.Gameplay.Guild?.Id==guild.Id)
                    expected[online.Account]=online;
            var contexts=new Dictionary<string,RouteContext>(StringComparer.Ordinal);
            foreach(var account in expected.Values)
            {
                if(account.OwnerGuid==Guid.Empty||account.Phase==LocalEntryPhase.Exited)continue;
                var peer=peers.SingleOrDefault(p=>p.Session.Id==account.OwnerGuid&&p.Session.Snapshot.Active
                    &&p.Session.Snapshot.Get<LocalAccountSnapshot>()?.Account==account.Account)
                    ??throw new InvalidDataException("Guild participant current account owner is unavailable");
                contexts.Add(account.Account,peer);
            }
            if(!contexts.ContainsKey(actorExpected.Account)||!contexts.ContainsKey(context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Account??""))
                throw new LocalEntryLeaseException();
            owners=await LocalSocialOwners.AcquireAsync(contexts.Values,token);
            var participants=ImmutableArray.CreateBuilder<LocalSocialParticipant>();
            foreach(var account in expected.Values)
            {
                LocalSocialParticipant participant;
                if(contexts.TryGetValue(account.Account,out var peer))participant=await ReadOwner(peer,owners.Snapshot(peer),token);
                else participant=await social.ReadSocialParticipantAsync(account,token);
                participants.Add(participant);
            }
            var actorBefore=participants.Single(p=>p.Account.Account==actorExpected.Account);
            var targetBefore=participants.Single(p=>p.Account.Account==target.Account.Account);
            actor=actorBefore.Account.Selected??throw new LocalEntryLeaseException();
            if(actor.Id!=actorExpected.Selected?.Id)throw new LocalEntryLeaseException();
            target=new(targetBefore.Account,targetBefore.Account.Characters.Single(c=>c.Id==target.Character.Id));
            RequireTown(actorContext,owners.Snapshot(actorContext),actorBefore);
            var fresh=await guilds.ReadGuildAsync(actorBefore.Account,token);
            if(fresh is null||!LocalGuildLifecycleRules.SameGuild(guild,fresh))throw new InvalidDataException("Guild roster changed while waiting for current owners");
            var targetContext=contexts.GetValueOrDefault(target.Account.Account);
            if(packet.Opcode is 151 or 152)
            {
                if(targetContext is null||target.Account.Selected?.Id!=target.Character.Id)throw new InvalidDataException("Guild invitation requires the online selected recipient");
                RequireTown(targetContext,owners.Snapshot(targetContext),targetBefore);
                if(actor.Gameplay.Guild?.Grade is not (1 or 2)||target.Character.Gameplay.Guild is not null||actor.Id==target.Character.Id||guild.Members.Length>=guild.Progress.MemberCapacity)
                    throw new InvalidDataException("Guild invitation eligibility changed");
                if(packet.Opcode==151)
                {
                    if(owners.Snapshot(targetContext).Get<LocalGuildInvitation>() is { } pending&&pending.Expires>Now
                        &&pending.Recipient==targetContext.Session.Id&&pending.RecipientEpoch==target.Account.Epoch&&pending.RecipientCharacter==target.Character.Id)
                        throw new InvalidDataException("Guild recipient already has an outstanding invitation");
                    var pendingInvite=new LocalGuildInvitation(actorContext.Session.Id,actorBefore.Account.Epoch,actor.Id,
                        targetContext.Session.Id,target.Account.Epoch,target.Character.Id,guild.Id,checked(Now+120));
                    var frames=new Dictionary<RouteContext,byte[][]>{{context,[Frame(1,151,packet.Sequence,[1])]},
                        {targetContext,[Frame(0,147,packet.Sequence,LocalGuildPackets.Invitation(View(guild,contexts),actor.Name))]}};
                    var effects=contexts.Values.ToDictionary(p=>p.Session,p=>new CommandEffect("LocalGuildInvite",new Publication(
                        participants.Single(x=>x.Account.Account==p.Session.Snapshot.Get<LocalAccountSnapshot>()!.Account),
                        SameOwner(p,targetContext)?pendingInvite:null)));
                    if(owners.TryCommit(effects,()=>true,token) is null)throw new LocalEntryLeaseException();
                    await owners.ReleaseReservationsAsync();sendingSuccess=true;await Deliver(frames,context,token);return new("LocalGuildInvited");
                }
                var currentInvite=owners.Snapshot(context).Get<LocalGuildInvitation>();
                if(currentInvite!=invitation||invitation!.Expires<=Now||invitation.Guild!=guild.Id
                    ||invitation.InviterEpoch!=actorBefore.Account.Epoch||invitation.InviterCharacter!=actor.Id
                    ||invitation.RecipientEpoch!=target.Account.Epoch||invitation.RecipientCharacter!=target.Character.Id)
                    throw new InvalidDataException("Guild invitation identity changed or expired");
                if(request.Accept==0)
                {
                    var effects=contexts.Values.ToDictionary(p=>p.Session,p=>new CommandEffect("LocalGuildInviteDeclined",new Publication(
                        participants.Single(x=>x.Account.Account==p.Session.Snapshot.Get<LocalAccountSnapshot>()!.Account),SameOwner(p,context)?Cleared:null)));
                    var frames=new Dictionary<RouteContext,byte[][]>{{context,[Frame(1,152,packet.Sequence,[1])]},
                        {actorContext,[Frame(0,148,packet.Sequence,LocalGuildPackets.InvitationReply(false,target.Character.Name))]}};
                    if(owners.TryCommit(effects,()=>true,token) is null)throw new LocalEntryLeaseException();
                    await owners.ReleaseReservationsAsync();sendingSuccess=true;await Deliver(frames,context,token);return new("LocalGuildInviteDeclined");
                }
            }
            var operation=packet.Opcode switch
            {
                126=>LocalGuildLifecycleOperation.Grade,152=>LocalGuildLifecycleOperation.Join,
                153 when request.Name.Length==0=>LocalGuildLifecycleOperation.Leave,153=>LocalGuildLifecycleOperation.Kick,
                155=>LocalGuildLifecycleOperation.Delegate,303=>LocalGuildLifecycleOperation.Dissolve,350=>LocalGuildLifecycleOperation.Approve,
                _=>throw new InvalidDataException("Guild membership command is invalid")
            };
            var plan=new LocalGuildLifecyclePlan(guild,actor.Id,target.Character.Id,operation,request.Grade,participants.ToImmutable())
                {Application=application?.Request??Guid.Empty};
            _=LocalGuildLifecycleRules.Changes(plan);
            Dictionary<RouteContext,byte[][]> replies;
            using(var prepared=await guilds.PrepareGuildLifecycleAsync(plan,token))
            {
                replies=Success(packet,context,actorContext,contexts,plan,prepared);
                var effects=contexts.Select(pair=>new KeyValuePair<GameSession,CommandEffect>(pair.Value.Session,
                    new("LocalGuildMembership",new Publication(prepared.ProposedParticipants.Single(p=>p.Account.Account==pair.Key),
                        packet.Opcode==152&&SameOwner(pair.Value,context)?Cleared:null)))).ToDictionary();
                var committed=owners.TryCommit(effects,()=>{commitInvoked=true;try{prepared.Commit();return true;}catch(LocalEntryPersistenceException){return false;}},token);
                if(committed is null)return await Reject("Guild membership transaction rolled back");
            }
            await owners.ReleaseReservationsAsync();sendingSuccess=true;await Deliver(replies,context,token);
            if(packet.Opcode==350)await LocalGuildApplicationHandler.RefreshListAsync(context,packet.Sequence,token);
            if(guildState110!=null && operation is LocalGuildLifecycleOperation.Join or LocalGuildLifecycleOperation.Approve)
                foreach(var peer in contexts.Values)
                {
                    if(!peer.Client110Bridge || peer.Session.Snapshot.Get<LocalAccountSnapshot>() is not
                        {Selected:{} joined} live || joined.Id!=plan.Target || joined.Gameplay.Guild?.Id!=plan.Guild.Id)continue;
                    var core=await ReadGuild(live,token);
                    if(core?.Id!=plan.Guild.Id)continue;
                    var now=_clock.GetUtcNow();
                    await Client110GuildManageModule.ProjectTownEntryAsync(peer,core,guildState110,packet.Sequence,token,now,sendPrevGuildChat:false);
                    await Client110GuildHallModule.ProjectTownHallAsync(peer,core,guildState110,packet.Sequence,token,now);
                    await Client110GuildManageModule.ProjectPrevGuildChatAsync(peer,core,guildState110,packet.Sequence,token,now);
                    await Client110GuildSocialExtModule.ProjectTownEntryAsync(peer,core,guildState110,packet.Sequence,token,now);
                }
            return new("LocalGuildMembershipCommitted");
        }
        catch(Exception error)when(!commitInvoked&&!sendingSuccess&&error is ProtocolException or InvalidDataException or OverflowException or LocalEntryLeaseException or LocalEntryPersistenceException)
        {return await Reject(error.Message);}
        finally{if(owners is not null)await owners.DisposeAsync();}
        async ValueTask<RouteResult> Reject(string reason)
        {
            if(owners is not null)await owners.ReleaseReservationsAsync();
            byte[] rejection=packet.Opcode==350?[..LocalGuildPackets.Rejected(),..(packet.Body.Length==5?packet.Body:new byte[5])]:LocalGuildPackets.Rejected();
            await context.SendAsync(Frame(1,packet.Opcode,packet.Sequence,rejection),token);
            if(packet.Opcode==350)await LocalGuildApplicationHandler.RefreshListAsync(context,packet.Sequence,token);
            await context.RecordResultAsync("LocalGuildMembershipRejected",reason);return new("LocalGuildMembershipRejected",reason);
        }
    }
    private async Task<LocalSocialParticipant> ReadOwner(RouteContext context,SessionSnapshot snapshot,CancellationToken token)
    {
        var account=snapshot.Get<LocalAccountSnapshot>()??throw new LocalEntryLeaseException();
        if(!snapshot.Active||!LocalEntryRules.Owns(account,context.Session.Id))throw new LocalEntryLeaseException();
        var actual=await social.ReadSocialParticipantAsync(account,token);
        if(!LocalAssetsRules.SameAccountFacts(actual.Account,account)||(actual.Assets is null)!=(snapshot.Get<LocalAssetsSnapshot>() is null)
            ||actual.Assets is {} assets&&!LocalItemRules.SameAssets(assets,snapshot.Get<LocalAssetsSnapshot>()!))throw new LocalEntryLeaseException();
        return actual;
    }
    private static void RequireTown(RouteContext context,SessionSnapshot snapshot,LocalSocialParticipant participant)
    {
        if(participant.Account.Selected is null||participant.Assets is null
            ||!LocalAssetsRules.CanMove(participant.Account,snapshot.Get<LocalDungeonState>(),snapshot.Get<LocalTownRecovery>())
            ||snapshot.Get<LocalPlayerTradeState>() is {Active:true})throw new InvalidDataException("Guild membership requires a current ready town owner without an active trade");
    }
    private static LocalGuildView View(LocalGuildSnapshot guild,IReadOnlyDictionary<string,RouteContext> contexts)
        =>LocalGuildModule.Decorate(new(guild.Id,guild.Name,guild.Mark,guild.Members.Select(m=>new LocalGuildMemberView(m.Id,m.Name,m.Job,m.GrowType,m.Level,m.Grade,
            contexts.Values.FirstOrDefault(p=>p.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id==m.Id) is {} peer?LocalActorProjection.Channel(peer):(byte)255)
                {Memo=guild.MemberMemos.GetValueOrDefault(m.Id,"")}).ToArray()){Notice=guild.Notice},guild);
    private static Dictionary<RouteContext,byte[][]> Success(WirePacket packet,RouteContext requester,RouteContext actor,
        IReadOnlyDictionary<string,RouteContext> contexts,LocalGuildLifecyclePlan plan,IPreparedLocalGuildLifecycleWrite prepared)
    {
        var result=new Dictionary<RouteContext,byte[][]>();var changes=LocalGuildLifecycleRules.Changes(plan);
        var oldView=View(plan.Guild,contexts);var target=LocalGuildLifecycleRules.Character(plan,plan.Target);
        foreach(var pair in contexts)
        {
            var peer=pair.Value;var participant=prepared.ProposedParticipants.Single(p=>p.Account.Account==pair.Key);var frames=new List<byte[]>();
            if(SameOwner(peer,requester))frames.Add(Frame(1,packet.Opcode,packet.Sequence,plan.Operation switch
            {LocalGuildLifecycleOperation.Leave=>LocalGuildPackets.Seceded(1,plan.Guild.Name,target.Name),
                LocalGuildLifecycleOperation.Kick=>LocalGuildPackets.Seceded(2,plan.Guild.Name,target.Name),
                LocalGuildLifecycleOperation.Grade=>LocalGuildPackets.GradeChanged(target.Name,plan.Grade),
                LocalGuildLifecycleOperation.Approve=>[1,..packet.Body],_=>[1]}));
            if(participant.Account.Selected is not {} current||current.Gameplay.Guild?.Id!=plan.Guild.Id&&!changes.ContainsKey(current.Id))
            {result.Add(peer,frames.ToArray());continue;}
            if(plan.Operation is LocalGuildLifecycleOperation.Join or LocalGuildLifecycleOperation.Approve)
            {
                frames.Add(Frame(0,58,packet.Sequence,LocalGuildPackets.MemberJoined(oldView,target.Id,target.Name)));
                if(plan.Operation==LocalGuildLifecycleOperation.Join&&SameOwner(peer,actor))
                    frames.Add(Frame(0,148,packet.Sequence,LocalGuildPackets.InvitationReply(true,target.Name)));
            }
            if(plan.Operation is LocalGuildLifecycleOperation.Leave or LocalGuildLifecycleOperation.Kick)
                frames.Add(Frame(0,59,packet.Sequence,LocalGuildPackets.MemberLeft(oldView,target.Id,target.Name,plan.Operation==LocalGuildLifecycleOperation.Leave?(byte)1:(byte)2,peer.Client110Bridge)));
            if(plan.Operation==LocalGuildLifecycleOperation.Delegate)
            {frames.Add(Frame(0,149,packet.Sequence,LocalGuildPackets.Delegated(target.Name)));if(participant.Account.Selected?.Id==target.Id)frames.Add(Frame(0,150,packet.Sequence,[]));}
            if(participant.Account.Selected is {} selected)
            {
                if(changes.TryGetValue(selected.Id,out var membership))
                {
                    if(membership is null)frames.Add(Frame(0,151,packet.Sequence,[]));
                    else if(plan.Operation is LocalGuildLifecycleOperation.Grade or LocalGuildLifecycleOperation.Delegate)
                        frames.Add(Frame(0,140,packet.Sequence,[membership.Grade]));
                    frames.Add(Frame(0,2,packet.Sequence,LocalActorProjection.Mode0(peer,LocalEntryModule.View(selected))));
                }
                if(selected.Gameplay.Guild is {} own&&own.Id==plan.Guild.Id&&prepared.Guild is {} guild)
                {
                    frames.Add(Frame(0,70,packet.Sequence,LocalGuildPackets.Info(View(guild,contexts),own.Grade,peer.Client110Bridge)));
                    frames.Add(Frame(0,127,packet.Sequence,[own.Grade]));
                    if(plan.Operation==LocalGuildLifecycleOperation.Approve&&current.Id==plan.Target)frames.Add(Frame(0,308,packet.Sequence,[0]));
                    if(guild.Hall is {} hall)frames.Add(LocalGuildModule.HallFrame(hall,packet.Sequence));
                }
            }
            result.Add(peer,frames.ToArray());
        }
        return result;
    }
    private static byte[] Frame(byte cls,ushort opcode,ushort sequence,byte[] body)=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,sequence,body);
    private static bool SameOwner(RouteContext a,RouteContext b)=>ReferenceEquals(a.Session,b.Session);
    private static async Task Deliver(IReadOnlyDictionary<RouteContext,byte[][]> frames,RouteContext requester,CancellationToken token)
        =>await Task.WhenAll(frames.Select(pair=>LocalSocialDelivery.SendFramesAsync(pair.Key,pair.Value,SameOwner(pair.Key,requester)?token:CancellationToken.None).AsTask()));
}
