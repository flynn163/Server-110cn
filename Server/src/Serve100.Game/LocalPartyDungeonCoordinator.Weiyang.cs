using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public sealed partial class LocalPartyDungeonCoordinator
{
    private static bool SameEntrance(Participant leader,Participant member,LocalCharacter character,bool weiyangRun)
    {
        if(weiyangRun&&leader.Member.Identity.RaidChannel==69)
            return member.Member.Identity.RaidChannel==69&&LocalWeiyangEntryScene.PartyLobby(member.Account,member.Snapshot.Get<LocalChannelState>())
                &&LocalWeiyangEntryScene.ChannelEntrance(member.Snapshot.Get<LocalChannelState>()?.Position);
        if(leader.Member.Identity.RaidChannel is 87 or 88)
        {
            var leaderPoint=leader.Snapshot.Get<LocalChannelState>()?.Position;
            var channel=member.Snapshot.Get<LocalChannelState>();
            ushort expectedTown=leader.Member.Identity.RaidChannel==87?(ushort)183:(ushort)170;
            return member.Member.Identity.RaidChannel==leader.Member.Identity.RaidChannel&&LocalSpecialChannelRules.IsClient110PartyLobby(member.Account,channel)
                &&leaderPoint is {Area:2}&&leaderPoint.Town==expectedTown&&channel?.Position is {Area:2} point&&point.Town==expectedTown;
        }
        return member.Account!.Phase==LocalEntryPhase.TownReady&&character.Town==leader.Account!.Selected!.Town
            &&character.Area==leader.Account.Selected.Area;
    }

    private async Task<LocalPartyDungeonResult> EnterWeiyangReservedAsync(LocalPartyIdentity sender,LocalWeiyangDungeonCommand command,
        Participant[] participants,List<SessionReservation> reservations,SessionReservation owner,LocalPartyDungeonWorldState state,
        LocalPartyRoster roster,LocalPartyDungeonCohort? previous,CancellationToken token)
    {
        if(weiyang is null||guildEventPlannerFactory is null)return Rejected(roster,"Weiyang party combat is unavailable");
        bool publishing=false;
        try
        {
            LocalWeiyangPartyEntryRules.RequireRequest(command);
            var leader=participants.Single(p=>p.Member.Identity==sender);
            bool clearedWeiyangChain=previous is not null
                &&previous.Run.WeiyangEntry is not null
                &&previous.Run.Phase==LocalDungeonPhase.Ready
                &&previous.Run.DungeonCleared
                &&participants.All(p=>LocalWeiyangEntryScene.IsClearedWeiyangRun(p.Account,p.Run));
            if(previous is not null&&!clearedWeiyangChain)
            {
                if(previous.Run.WeiyangEntry is null||previous.Run.Phase is not (LocalDungeonPhase.Loading or LocalDungeonPhase.Ready))
                    return Rejected(roster,"Another shared dungeon is already active");
                foreach(var member in participants)
                {
                    var assets=await assetsStore.ReadAssetsAsync(member.Account!,token);
                    var receipt=LocalWeiyangEntryRules.RequireCommitted(member.Account!,assets,member.Run);
                    if(receipt.Body!=Convert.ToHexString(command.Body.AsSpan())||receipt.Compass.Slot!=command.CompassSlot)
                        return Rejected(roster,"The active party run has a different compass confirmation");
                }
                var replay=new LocalWeiyangDungeonOutcome(LocalWeiyangDungeonStatus.Replayed,leader.Account!,null,leader.Run);
                return new(true,"Replayed",null,roster,[new(sender,replay)]);
            }
            if(participants.Any(p=>(!clearedWeiyangChain&&p.Run.Phase!=LocalDungeonPhase.Idle)||!PeerReady(p.Member.Identity)))
                return Rejected(roster,"Every Weiyang member must be idle or in a cleared Weiyang boss room with a current P2P registration");

            var party=LocalWeiyangPartyProof.From(roster);
            var now=_clock.GetUtcNow();
            var before=await assetsStore.ReadAssetsAsync(leader.Account!,token);
            var compass=LocalWeiyangEntryRules.Compass(leader.Account!,before,command.CompassSlot,weiyang.Templates);
            uint seed=seedSource?.Invoke()??BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));
            var plan=LocalWeiyangRunPlanner.Production(weiyang.Dungeons,compass.Template.TemplateId,Guid.NewGuid(),seed,
                RandomNumberGenerator.GetInt32,weiyang.Runtime.GetStaticProjection,weiyang.Runtime.IsKnownMonster,compass.Attributes.WeiyangCompass);
            LocalWeiyangPartyEntryRules.RequirePartyTicket(plan,participants.Length);
            var fundingSnapshot=world.SnapshotWeiyangFunding(roster.Generation);
            long leaderFundingReceive=0;
            var memberFundingPay=new Dictionary<Guid,long>();
            foreach(var member in participants)
            {
                if(member==leader)continue;
                int pledge=fundingSnapshot.TryGetValue(member.Member.Identity.Session.Id,out int value)&&value>0?value:0;
                if(pledge>0)
                {
                    memberFundingPay[member.Member.Identity.Session.Id]=pledge;
                    leaderFundingReceive=checked(leaderFundingReceive+pledge);
                }
            }
            var drafts=ImmutableArray.CreateBuilder<LocalWeiyangPartyMemberEntry>(participants.Length);
            var spaces=new List<LocalDungeonActorSpace>(participants.Length);
            foreach(var member in participants)
            {
                var account=member.Account!;
                var id=member.Member.Identity.Session.Id;
                var point=LocalWeiyangEntryScene.Require(new(id,member.Snapshot),account,towns);
                var assets=member==leader?before:await assetsStore.ReadAssetsAsync(account,token);
                bool relaxedClient110=member.Snapshot.Get<LocalChannelState>()?.RelaxedClient110Admission==true;
                long fundingDelta=member==leader?leaderFundingReceive:memberFundingPay.TryGetValue(id,out long pay)?-pay:0L;
                var entry=LocalWeiyangEntryRules.Freeze(account,assets,compass,command.Body,plan,weiyang.Dungeons,weiyang.Odd,now,point,party,relaxedClient110,fundingDelta);
                drafts.Add(new(account,assets,entry));
                var space=member.Snapshot.Get<LocalDungeonActorSpace>()??new(id);
                if(space.Owner!=id||space.NextActor is <402 or >ushort.MaxValue)
                    return Rejected(roster,"Invalid Weiyang member actor allocator");
                spaces.Add(space);
            }
            var entries=drafts.MoveToImmutable();
            int firstAvailable=spaces.Max(s=>s.NextActor);
            var allocations=spaces.Select(s=>(s with {NextActor=firstAvailable}).Reserve(s.Owner,plan.Definition)).ToArray();
            using var write=await partyStore.PrepareWeiyangPartyEntryAsync(roster,command,entries,weiyang,token);
            if(write.ProposedMembers.Length!=entries.Length)throw new InvalidDataException("Weiyang party writer omitted a member");
            var projections=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberProjection>(participants.Length);
            LocalDungeonProgress? progress=null;
            long startedAt=Stopwatch.GetTimestamp();
            for(int i=0;i<participants.Length;i++)
            {
                var id=participants[i].Member.Identity;
                var result=write.ProposedMembers[i];
                var entry=entries[i];
                LocalPreparedGameplayProof.Validate(new ProposedWrite(result),entry.Expected,entry.Before,entry.Plan.Character,entry.Plan.Assets);
                var run=LocalWeiyangEntryExecutor.Start(result.Account,entry.Plan,allocations[i].First,startedAt);
                _=LocalWeiyangEntryRules.RequireCommitted(result.Account,result.Assets,run);
                progress??=run.Progress;
                if(!progress.SameFacts(run.Progress))throw new InvalidDataException("Weiyang admission produced different shared instances");
                run=run with {Progress=progress};
                var outcome=new LocalWeiyangDungeonOutcome(LocalWeiyangDungeonStatus.Admitted,result.Account,result.Assets,run,
                    id==sender?compass:null,true)
                {
                    ActorSpace=allocations[i].Next,
                    SelectorPrepared=LocalWeiyangEntryScene.ReservedExit(participants[i].Snapshot)?.WeiyangSelectorPrepared==true
                };
                projections.Add(new(id,outcome));
            }
            if(participants.Any(p=>!PeerReady(p.Member.Identity)))return Rejected(roster,"A party member endpoint changed before admission");
            var results=projections.MoveToImmutable();
            var leaderRun=((LocalWeiyangDungeonOutcome)results.Single(p=>p.Identity==sender).Outcome).Run;
            var cohort=new LocalPartyDungeonCohort(roster,leaderRun,[],1,_clock.GetTimestamp());
            publishing=true;
            if(!Publish(reservations,owner,state with {Cohorts=state.Cohorts.SetItem(roster.Generation,cohort)},results,write,token))
                return Rejected(roster,"The Weiyang party transaction rolled back");
            world.ClearWeiyangFunding(roster.Generation);
            return new(true,"Admitted",null,roster,results);
        }
        catch(LocalEntryPersistenceException) when(!publishing){return Rejected(roster,"The Weiyang party preparation rolled back");}
        catch(LocalEntryLeaseException) when(!publishing)
        {
            foreach(var p in participants)
            {
                try{await entryStore.ValidateLocalCharacterAsync(p.Account!,token);}
                catch(LocalEntryLeaseException)
                {
                    p.Member.Identity.Session.Cancel();
                    if(p.Member.Identity==sender)throw;
                    await p.Reservation.DisposeAsync();reservations.Remove(p.Reservation);
                }
            }
            return previous is null?Rejected(roster,"A Weiyang member lost its character lease")
                :(await AbortReservedAsync(previous,owner,state,reservations,"PeerLeaseLost",token)) with
                    {Accepted=false,Reason="A Weiyang member lost its character lease"};
        }
        catch(Exception error) when(!publishing&&error is (InvalidDataException or OverflowException or JsonException))
        {return Rejected(roster,error.Message);}
    }
}
