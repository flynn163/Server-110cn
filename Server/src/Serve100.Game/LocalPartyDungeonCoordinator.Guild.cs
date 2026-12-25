using System.Collections.Immutable;
using System.Text.Json;
using System.Diagnostics;

namespace Serve100.Game;

public sealed partial class LocalPartyDungeonCoordinator
{
    internal static bool PersonalEvent(SessionCommand command)=>command is LocalPlayerDeathCommand or LocalCoinRevivalCommand {IsPeerAssist:false}
        or LocalDeathExpiryCommand or LocalDungeonPickupCommand or LocalDungeonPickupBatchCommand or LocalDungeonFreeCardCommand
        or LocalDungeonPaidCardCommand or LocalDungeonCardTimeoutCommand or LocalDungeonCardScrollCommand or LocalDungeonCardLayoutCommand
        or LocalDungeonCardSkipCommand or LocalDungeonSettlementExitCommand {Action:2} or LocalDungeonLuckTickCommand;
    private static bool GuildEvent(SessionCommand command)=>command is LocalDungeonDeathCommand or LocalDungeonDrainCleanupCommand
        or LocalDungeonBossConfirmationCommand or LocalDungeonTryConfirmPendingCommand or LocalDungeonPlayResultCommand or LocalDungeonDrainWeiyangResultCommand
        or LocalDungeonCardScrollCommand or LocalDungeonCardLayoutCommand or LocalDungeonCardSkipCommand or LocalDungeonFreeCardCommand
        or LocalDungeonPaidCardCommand or LocalDungeonCardTimeoutCommand or LocalDungeonSettlementExitCommand
        or LocalDungeonPickupCommand or LocalDungeonPickupBatchCommand or LocalPlayerDeathCommand or LocalCoinRevivalCommand or LocalDeathExpiryCommand or LocalDungeonLuckTickCommand;
    private static bool SameGuildSource(LocalDungeonState a,LocalDungeonState b)=>a.RunId==b.RunId&&a.Gate==b.Gate&&a.Seed==b.Seed
        &&a.Definition?.ResourceHash==b.Definition?.ResourceHash&&a.Definition?.Id==b.Definition?.Id&&a.Definition?.MazeIndex==b.Definition?.MazeIndex
        &&a.ActorFirst==b.ActorFirst&&a.StormWrathWeek==b.StormWrathWeek&&a.GuildParty==b.GuildParty&&a.WeiyangEntry?.RunPlan.Hash==b.WeiyangEntry?.RunPlan.Hash
        &&a.PartyMemberCount==b.PartyMemberCount&&a.PartyCombatMembers.SequenceEqual(b.PartyCombatMembers)
        &&a.PartyCombatSlots.SequenceEqual(b.PartyCombatSlots)&&a.SharedPartyGeneration==b.SharedPartyGeneration
        &&(!LocalOperationHopeAdmission.IsOrdinaryPartyRun(a)||LocalOperationHopeAdmission.IsOrdinaryPartyRun(b)
            &&LocalOperationHopeAdmission.SameOrdinaryDefinition(a.Definition,b.Definition))
        &&(a.Definition?.Id!=LocalWisdomRules.Dungeon||a.Definition.ResourceVariant==b.Definition!.ResourceVariant
            &&a.Definition.Difficulty==b.Definition.Difficulty&&a.Definition.WisdomReward?.Pool==b.Definition.WisdomReward?.Pool);
    private static bool SameGuildWorld(LocalDungeonState a,LocalDungeonState b)=>SameGuildSource(a,b)
        &&a.VillageElevator==b.VillageElevator
        &&a.Phase==b.Phase&&a.Scene?.MapId==b.Scene?.MapId&&a.InCinematicLayer==b.InCinematicLayer
        &&a.Progress.SameFacts(b.Progress)&&a.InCinematicInterlude==b.InCinematicInterlude&&a.CinematicLayerIndex==b.CinematicLayerIndex
        &&a.Room?.X==b.Room?.X&&a.Room?.Y==b.Room?.Y&&a.Scene?.X==b.Scene?.X&&a.Scene?.Y==b.Scene?.Y
        &&a.Visited.SetEquals(b.Visited)&&a.InitializedRooms.SetEquals(b.InitializedRooms)&&a.InitializedLayers.SetEquals(b.InitializedLayers)
        &&(a.Definition?.Id!=LocalWisdomRules.Dungeon&&a.WeiyangEntry is null&&!LocalOperationHopeAdmission.IsOrdinaryPartyRun(a)
            ||a.PendingBossCleanup.Count==b.PendingBossCleanup.Count&&a.PendingBossCleanup.All(pair=>
                b.PendingBossCleanup.TryGetValue(pair.Key,out var other)&&pair.Value.X==other.X&&pair.Value.Y==other.Y
                &&pair.Value.MapId==other.MapId&&pair.Value.CompleteBody.AsSpan().SequenceEqual(other.CompleteBody.AsSpan())));
    private async Task<LocalPartyDungeonResult> ExecuteGuildEventReservedAsync(LocalPartyIdentity sender,SessionCommand command,Participant[] participants,
        List<SessionReservation> reservations,SessionReservation owner,LocalPartyDungeonWorldState state,LocalPartyDungeonCohort previous,CancellationToken token)
    {
        bool guild=previous.Run.GuildParty is not null;
        if(guildEventPlannerFactory is null||guild&&(guildStore is null||guildPartyStore is null||guildCatalog is null))
            return Rejected(previous.Roster,"Guild party event transaction resources are unavailable");
        if(previous.Run.Phase is not (LocalDungeonPhase.Loading or LocalDungeonPhase.Ready))return Rejected(previous.Roster,"No admitted guild party scene is active");
        bool weiyang=LocalOperationHopeAdmission.IsWeiyangPartyRun(previous.Run);
        if(command is LocalDungeonDrainWeiyangResultCommand&&!weiyang)
            return Rejected(previous.Roster,"No shared Weiyang result is pending");
        if(weiyang&&command is LocalDungeonSettlementExitCommand {Action:1}&&participants.Any(member=>!HasWeiyangResult(member.Snapshot,previous.Run.RunId)))
            return Rejected(previous.Roster,"等待全体队员完成未央结算后再返回城镇。");
        if(weiyang&&command is LocalDungeonPickupCommand pickup)
            return await PickupWeiyangAsync(sender,pickup,participants.Single(p=>p.Member.Identity==sender),reservations,previous.Roster,token);
        LocalGuildPartyDungeonReturnCommand? expiryReturn=null;
        Participant? peerReviveTarget=null;
        if(command is LocalDeathExpiryCommand or LocalCoinRevivalCommand)
        {
            var producer=participants.Single(p=>p.Member.Identity==sender);var death=producer.Run;long now=Stopwatch.GetTimestamp();
            if(command is LocalCoinRevivalCommand assistCoin&&assistCoin.Target!=producer.Member.Identity.Character)
            {
                peerReviveTarget=participants.FirstOrDefault(p=>p.Member.Identity.Character==assistCoin.Target);
                if(peerReviveTarget is null||peerReviveTarget.Run.Death is null
                    ||(!assistCoin.AllowExpiredWindow&&LocalRevivalRules.Due(peerReviveTarget.Run,now,Stopwatch.Frequency)))
                    return Rejected(previous.Roster,"Target teammate is not awaiting coin revival");
                command=assistCoin with {IsPeerAssist=true};
            }
            else
            {
                if(weiyang&&death.DungeonCleared&&death.Death is not null)
                    return new(true,"Ignored",null,previous.Roster,[new(sender,new LocalRevivalOutcome(LocalRevivalStatus.Ignored,
                        producer.Account!,producer.Snapshot.Get<LocalAssetsSnapshot>(),death))]);
                if(command is LocalDeathExpiryCommand expiry&&(expiry.Run!=death.RunId||expiry.Cycle!=death.DeathCycle||!LocalRevivalRules.Due(death,now,Stopwatch.Frequency)))
                    return new(true,"Ignored",null,previous.Roster,[new(sender,new LocalRevivalOutcome(LocalRevivalStatus.Ignored,producer.Account!,producer.Snapshot.Get<LocalAssetsSnapshot>(),death))]);
                if(death.Death is not null&&LocalRevivalRules.Due(death,now,Stopwatch.Frequency))
                {
                    if(command is LocalCoinRevivalCommand coin&&coin.Target!=producer.Member.Identity.Character)return Rejected(previous.Roster,"Late revival target differs from its actual source member");
                    if(participants.Any(p=>p.Run.DungeonCleared||p.Run.Phase!=LocalDungeonPhase.Ready
                        ||!LocalRevivalRules.Due(p.Run,now,Stopwatch.Frequency)||p.Snapshot.Get<LocalAssetsSnapshot>() is not {} inventory
                        ||!LocalGuildPartyDungeonCombatRules.DefeatedMember(p.Account!,inventory,p.Run)))
                        return command is LocalDeathExpiryCommand?new(true,"Ignored",null,previous.Roster,[])
                            :Rejected(previous.Roster,"This member's revival window expired");
                    expiryReturn=new(death.RunId,producer.Member.Identity.Character,death.DeathCycle,now,command);
                }
            }
        }
        LocalRevivalAllowance? sharedAllowance=null;
        bool checkSharedSpend=command is LocalCoinRevivalCommand&&expiryReturn is null
            &&participants.Single(p=>p.Member.Identity==sender).Run.Death is not null;
        if(weiyang&&(checkSharedSpend||command is LocalPlayerDeathCommand)
            &&LocalWeiyangRevivalRules.SharedLimit(previous.Run) is {} sharedCoinLimit)
        {
            try
            {
                long spent=0;
                foreach(var participant in participants)
                {
                    var inventory=await assetsStore.ReadAssetsAsync(participant.Account!,token);
                    spent=checked(spent+LocalWeiyangRevivalRules.Used(participant.Account!,inventory,participant.Run));
                }
                sharedAllowance=new(sharedCoinLimit,spent);
                if(checkSharedSpend&&sharedAllowance.Value.Remaining==0)
                    return Rejected(previous.Roster,"The shared Weiyang revival coin budget is exhausted");
            }
            catch(InvalidDataException error){if(checkSharedSpend)return Rejected(previous.Roster,error.Message);}
        }
        if(command is LocalDungeonLoadedCommand)
        {
            if(previous.Run.Phase==LocalDungeonPhase.Ready||previous.Loaded.Contains(sender.Session.Id)&&previous.Loaded.Count<participants.Length)
                return Replay(sender,participants,previous.Roster,LocalDungeonStatus.LoadReplay);
            var loaded=previous.Loaded.Add(sender.Session.Id);
            if(loaded.Count<participants.Length)
            {
                var pending=previous with{Loaded=loaded};
                Publish(reservations,owner,state with{Cohorts=state.Cohorts.SetItem(previous.Roster.Generation,pending)},[],null,token);
                return Replay(sender,participants,previous.Roster,LocalDungeonStatus.LoadReplay,"LoadingPending");
            }
        }
        if(!guild&&command is LocalDungeonMoveCommand {Layer:false} repeat&&previous.Run is {Phase:LocalDungeonPhase.Loading,Room:{} room}
            &&repeat.X==room.X&&repeat.Y==room.Y)
            return Replay(sender,participants,previous.Roster,LocalDungeonStatus.RoomReplay);
        if(command is LocalDungeonMoveCommand&&(previous.Run.Phase!=LocalDungeonPhase.Ready||previous.Loaded.Count!=participants.Length))
            return Rejected(previous.Roster,"All guild party members must finish loading before a shared move");
        if(command is LocalDungeonDeathCommand report)
        {
            if((weiyang||LocalOperationHopeAdmission.IsWisdomPartyRun(previous.Run))&&
                (previous.Run.Phase!=LocalDungeonPhase.Ready||previous.Loaded.Count!=participants.Length))
                return Rejected(previous.Roster,"Every member must load the current room before reporting a death");
            var producer=participants.SingleOrDefault(p=>p.Member.Identity.Character==report.ReportedOwnerKey)
                ??participants.Single(p=>p.Member.Identity==sender);
            bool replay=report.ActorKey<ushort.MaxValue&&previous.Run.DeadActors.Contains((ushort)report.ActorKey);
            bool anyLivingInParty=participants.Any(p=>p.Run.Death is null&&p.Account?.Selected?.Gameplay.Progression.Hp>0);
            bool recentSelfDeath=producer.Run.Death is not null||producer.Account!.Selected!.Gameplay.Progression.Hp==0;
            // 允许脱手/持续技能在队员阵亡瞬间（队内有人存活或本局尚未全灭超时关闭）合法入账，防止回发 ACK39 拒绝造成客户端幽灵白怪锁门。
            if(!LocalDungeonCombatRules.BodyMatches(report)||(!replay&&recentSelfDeath&&!anyLivingInParty&&previous.Run.Phase!=LocalDungeonPhase.Ready))
                return Rejected(previous.Roster,"Guild death report lacks its complete native body and living source");
        }
        bool peerAssist=peerReviveTarget is not null&&command is LocalCoinRevivalCommand {IsPeerAssist:true};
        bool personal=PersonalEvent(command)||peerAssist||command is LocalDungeonBossConfirmationCommand&&LocalOperationHopeAdmission.IsWisdomPartyRun(previous.Run)
            ||weiyang&&(command is LocalDungeonPlayResultCommand or LocalDungeonTryConfirmPendingCommand or LocalDungeonDrainWeiyangResultCommand
                ||command is LocalDungeonBossConfirmationCommand confirmation&&!LocalWeiyangCompletion.IsFinalBoss(previous.Run,confirmation.Actor));
        if(expiryReturn is not null)personal=false;
        var projections=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberProjection>();
        var commits=ImmutableArray.CreateBuilder<LocalGuildPartyDungeonMemberCommit>();
        LocalGuildDungeonSnapshot? rebasedGuild=null;
        if(previous.PendingGuildEvent is {} frozen)
        {
            bool same=frozen.Plan.Command is LocalDungeonPlayResultCommand original&&command is LocalDungeonPlayResultCommand retry
                ?original.RankPoint==retry.RankPoint&&original.CompleteBody.AsSpan().SequenceEqual(retry.CompleteBody.AsSpan())
                :frozen.Plan.Command.GetType()==command.GetType()&&JsonSerializer.Serialize(frozen.Plan.Command,frozen.Plan.Command.GetType())==JsonSerializer.Serialize(command,command.GetType());
            if(!same)
                return Rejected(previous.Roster,"Guild pending reward changed its original complete request");
            foreach(var member in frozen.Plan.Members)
            {
                var current=participants.Single(p=>p.Account!.OwnerGuid==member.Expected.OwnerGuid);
                if(!LocalAssetsRules.SameAccountFacts(current.Account!,member.Expected)||current.Snapshot.Get<LocalAssetsSnapshot>() is not {} assets
                    ||!LocalItemRules.SameAssets(assets,member.Before))return Rejected(previous.Roster,"Guild pending reward lost its original owner or complete revision");
            }
            var currentGuild=!guild?null:await guildStore!.ReadGuildDungeonAsync(frozen.Plan.Members[0].Expected,token);
            rebasedGuild=currentGuild;
            foreach(var member in frozen.Plan.Members)
            {
                var projection=frozen.Projections.Single(p=>p.Identity.Character==member.Character.Id);
                if(member.Clear is {} clear)
                {
                    LocalGuildDungeonRebasedClear rebased;
                    try{rebased=LocalGuildDungeonProgressRules.RebaseClear(member.Expected,member.Before,currentGuild??throw new InvalidDataException("Unexpected guild qualification in Operation Hope"),clear,member.Assets);}
                    catch(InvalidDataException error){return Rejected(previous.Roster,error.Message);}
                    commits.Add(member with{Clear=rebased.Plan,Assets=rebased.Assets});
                    if(projection.Outcome is not LocalDungeonSettlementOutcome settlement)throw new InvalidDataException("Guild pending clear lost its settlement projection");
                    projections.Add(projection with{Outcome=settlement with{Receipt=rebased.Result}});
                }
                else{commits.Add(member);projections.Add(projection);}
            }
        }
        else foreach(var participant in participants)
        {
            if(personal&&participant.Member.Identity!=sender&&(!peerAssist||participant.Member.Identity!=peerReviveTarget!.Member.Identity))continue;
            var capture=new LocalPartyDungeonPlanningStore(assetsStore,guildStore);
            var executor=guildEventPlannerFactory(capture,capture);
            var localCommand=expiryReturn is not null?new LocalDungeonReturnCommand(Expired:true)
                :peerAssist&&command is LocalCoinRevivalCommand peerCoin
                    ?(participant.Member.Identity==sender
                        ?peerCoin with {Target=sender.Character,PeerSponsorDebitOnly=true,SponsorTargetActor=peerReviveTarget!.Member.Identity.Character,
                            SponsoredDeathCycle=peerReviveTarget.Run.DeathCycle,SponsoredDeathInput=peerReviveTarget.Run.Death?.Input}
                        :peerCoin with {PeerSponsoredTarget=true})
                :command is LocalDungeonMoveCommand move&&participant.Run.Death is not null?move with {PartyFollower=true}
                :!guild&&command is LocalDungeonBossConfirmationCommand boss&&participant.Member.Identity!=sender?boss with {Sequence=0,PartyMirror=weiyang}:command;
            var effect=await executor.ExecuteAsync(localCommand,new(participant.Member.Identity.Session.Id,participant.Snapshot),token);
            using var prepared=effect.Prepared;var outcome=(prepared?.Success??effect).Outcome;
            if(expiryReturn is null&&command is LocalCoinRevivalCommand&&outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned})
                return Rejected(previous.Roster,"The revival window expired while processing the request");
            if(outcome is null||outcome.Status is "Rejected" or "PersistenceFailure" or "LeaseLost")
                return Rejected(previous.Roster,outcome switch
                {
                    LocalDungeonOutcome dungeon=>dungeon.Reason,
                    LocalDungeonCombatOutcome combat=>combat.Reason,
                    LocalDungeonSettlementOutcome settlement=>settlement.Reason,
                    _=>null
                }??"Shared party event failed: "+outcome?.Status);
            var nextRun=GuildRun(outcome)??participant.Run;
            bool returned=(command is LocalDungeonSettlementExitCommand {Action:1}||expiryReturn is not null)&&nextRun.Phase==LocalDungeonPhase.Idle;
            if(!personal&&!returned&&!SameGuildSource(previous.Run,nextRun))
                return Rejected(previous.Roster,"Guild event changed the immutable shared dungeon source");
            if(capture.Plan is {} plan)
                commits.Add(new(plan.Expected,plan.Before,plan.Character,plan.Assets,participant.Run,nextRun)
                    {Admission=capture.Admission,Clear=capture.Clear,BattlePassCombat=capture.BattlePassCombat,PetGrowth=capture.PetGrowth});
            if(outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Dead} deathOutcome&&sharedAllowance is not null)
                outcome=deathOutcome with {SharedCoinAllowance=sharedAllowance};
            projections.Add(new(participant.Member.Identity,outcome));
        }
        // Validate the entire proposed transition before freezing a reward or opening
        // the shared write. Retried settlements must pass the same world check.
        var source=projections.FirstOrDefault(p=>p.Identity.Session.Id==previous.Roster.Leader)??projections[0];
        var canonical=personal?previous.Run:(GuildRun(source.Outcome)??previous.Run) with {Death=null,DeathCycle=0,LastRevived=false};
        if(!personal)
        {
            if(!TryBindSharedProgress(previous,command,ref canonical,projections,commits))
                return Rejected(previous.Roster,"Guild party members produced conflicting shared scene progression");
        }
        var results=projections.ToImmutable();
        if(command is LocalDungeonPlayResultCommand&&commits.Count!=0&&previous.PendingGuildEvent is null)
        {
            var planned=new LocalGuildPartyDungeonWritePlan(previous.Roster,command,commits.ToImmutable());
            if(guild)planned=planned with {Resources=guildCatalog!.Resources};
            var pendingCohort=previous with{PendingGuildEvent=new(planned,results)};
            if(!Publish(reservations,owner,state with{Cohorts=state.Cohorts.SetItem(previous.Roster.Generation,pendingCohort)},[],null,token))
                return Rejected(previous.Roster,"Guild complete reward planning was cancelled before publication");
            return new(true,"GuildEventPlanned",null,previous.Roster,[]);
        }
        IPreparedLocalPartyDungeonWrite? write=null;
        try
        {
            if(commits.Count!=0)
            {
                if(!personal&&commits.Count!=participants.Length)
                {
                    var committedOwners=commits.Select(c=>c.Expected.OwnerGuid).ToHashSet();
                    foreach(var participant in participants)
                    {
                        if(committedOwners.Contains(participant.Account!.OwnerGuid))continue;
                        LocalAssetsSnapshot before;
                        try{before=await assetsStore.ReadAssetsAsync(participant.Account!,token);}
                        catch(LocalEntryLeaseException){return Rejected(previous.Roster,"A member's durable lease changed while finalizing the shared event");}
                        var outcome=results.FirstOrDefault(p=>p.Identity==participant.Member.Identity)?.Outcome;
                        var nextRun=outcome is null?participant.Run:GuildRun(outcome)??participant.Run;
                        commits.Add(new(participant.Account!,before,participant.Account!.Selected!,before,participant.Run,nextRun));
                    }
                }
                var plan=new LocalGuildPartyDungeonWritePlan(previous.Roster,expiryReturn??command,commits.ToImmutable());
                // Validate exactly the baseline used for this frozen rebase.
                // A later guild change belongs to the writer's locked compare
                // and its explicit retryable progress-change result.
                try
                {
                    if(!guild)write=await partyStore.PrepareSharedPartyGameplayAsync(previous.Roster,plan.Command,plan.Members,token);
                    else
                    {
                        plan=plan with {Resources=guildCatalog!.Resources};
                        var snapshot=rebasedGuild??await guildStore!.ReadGuildDungeonAsync(commits[0].Expected,token);
                        LocalGuildPartyDungeonWriteRules.Validate(plan,snapshot);
                        write=await guildPartyStore!.PrepareGuildPartyDungeonAsync(plan,token);
                    }
                }
                catch(LocalEntryPersistenceException){return Rejected(previous.Roster,"Guild party preparation rolled back; the original frozen event is retained");}
                catch(LocalGuildProgressChangedException){return Rejected(previous.Roster,"Guild progress advanced during commit; retry preserves the original frozen reward");}
                catch(InvalidDataException error){return Rejected(previous.Roster,error.Message);}
                if(write.ProposedMembers.Length!=commits.Count)return Rejected(previous.Roster,"Guild party writer omitted a committed member");
                try
                {
                    results=results.Select(projection=>
                    {
                        int index=Enumerable.Range(0,commits.Count).SingleOrDefault(i=>commits[i].Expected.OwnerGuid==projection.Identity.Session.Id,-1);
                        if(index<0)return projection;
                        var result=write.ProposedMembers[index];var request=commits[index];
                        LocalPreparedGameplayProof.Validate(new ProposedWrite(result),request.Expected,request.Before,request.Character,request.Assets);
                        return projection with
                        {
                            Outcome=GuildOutcome(projection.Outcome,result.Account,result.Assets),
                            ClearProgress=result.ClearProgress
                        };
                    }).ToImmutableArray();
                }
                catch(InvalidDataException error){return Rejected(previous.Roster,error.Message);}
            }
            var cohort=previous with {Run=canonical,PendingGuildEvent=null,Loaded=command is LocalDungeonLoadedCommand
                ?participants.Select(p=>p.Member.Identity.Session.Id).ToImmutableHashSet():command is LocalDungeonMoveCommand?ImmutableHashSet<Guid>.Empty:previous.Loaded,
                RoomGeneration=command is LocalDungeonMoveCommand?checked(previous.RoomGeneration+1):previous.RoomGeneration,
                LoadingStarted=command is LocalDungeonMoveCommand?_clock.GetTimestamp():previous.LoadingStarted};
            if(!Publish(reservations,owner,state with {Cohorts=canonical.Phase==LocalDungeonPhase.Idle?state.Cohorts.Remove(previous.Roster.Generation):state.Cohorts.SetItem(previous.Roster.Generation,cohort)},results,write,token))
                return Rejected(previous.Roster,"Guild party complete event transaction was rolled back");
            return new(true,source.Outcome.Status,null,previous.Roster,results);
        }
        finally{write?.Dispose();}
    }
    // A ground pickup changes only its recipient. Keep the roster reserved while the
    // original pickup writer verifies that character's death receipt and materializes the item UID.
    private async Task<LocalPartyDungeonResult> PickupWeiyangAsync(LocalPartyIdentity sender,LocalDungeonPickupCommand pickup,
        Participant member,List<SessionReservation> reservations,LocalPartyRoster roster,CancellationToken token)
    {
        var executor=guildEventPlannerFactory!(assetsStore,guildStore??new LocalPartyDungeonPlanningStore(assetsStore));
        var effect=await executor.ExecuteAsync(pickup,new(sender.Session.Id,member.Snapshot),token);
        using var prepared=effect.Prepared;
        var success=prepared?.Success??effect;
        if(success.Outcome is not LocalDungeonPickupOutcome outcome)
            throw new InvalidDataException("Weiyang pickup did not return a personal result");
        if(outcome.Result is not (LocalDungeonPickupStatus.Accepted or LocalDungeonPickupStatus.Replay))
            return Rejected(roster,outcome.Reason??"Weiyang pickup failed");
        var effects=reservations.Select(r=>r.Session==sender.Session?success:new CommandEffect("LocalPartyDungeon")).ToArray();
        if(SessionCoordination.TryCommit(reservations,effects,()=>prepared?.Commit() is null,token) is null)
            return Rejected(roster,"Weiyang pickup rolled back");
        return new(true,outcome.Status,null,roster,[new(sender,outcome)]);
    }

    private static LocalDungeonState? GuildRun(IModuleOutcome outcome)=>outcome switch
    {LocalDungeonOutcome o=>o.Run,LocalDungeonCombatOutcome o=>o.Run,LocalDungeonSettlementOutcome o=>o.Run,
        LocalDungeonPickupOutcome o=>o.Run,LocalDungeonPickupBatchOutcome o=>o.Run,LocalRevivalOutcome o=>o.Run,_=>null};
    private static IModuleOutcome GuildOutcome(IModuleOutcome outcome,LocalAccountSnapshot account,LocalAssetsSnapshot assets)=>outcome switch
    {LocalDungeonOutcome o=>o with{Account=account,Assets=assets},LocalDungeonCombatOutcome o=>o with{Account=account,Assets=assets},
        LocalDungeonSettlementOutcome o=>o with{Account=account,Assets=assets,Return=o.Return is {} returned?returned with{Account=account,Assets=assets}:null},LocalDungeonPickupOutcome o=>MaterializePickup(o,account,assets),
        LocalDungeonPickupBatchOutcome o=>o with{Account=account,Assets=assets,Items=o.Items.Select(p=>MaterializePickup(p,account,assets)).ToImmutableArray()},LocalRevivalOutcome o=>o with{Account=account,Assets=assets},
        LocalDungeonLuckTickOutcome o=>o with{Account=account,Assets=assets},
        _=>throw new InvalidDataException("Guild party outcome has no complete gameplay projection")};
    private static LocalDungeonPickupOutcome MaterializePickup(LocalDungeonPickupOutcome outcome,LocalAccountSnapshot account,LocalAssetsSnapshot assets)
    {
        if(outcome.Drop is not {} drop)return outcome with{Account=account,Assets=assets};
        string key=LocalDungeonDropRules.PickupKey(outcome.Run,outcome.Run.Room??outcome.Run.Definition!.Start,drop.ObjectKey);
        var receipt=assets.Receipts[key];var grant=LocalDungeonDropRules.ReadPickupReceipt(receipt,key,receipt.Input,drop,assets.Revision);
        return outcome with{Account=account,Assets=assets,Granted=grant,GrantedRows=receipt.Grants,
            SpecialGranted=receipt.SpecialGrants.IsDefaultOrEmpty?null:receipt.SpecialGrants.Single()};
    }
}
