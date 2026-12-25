using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>The original roster, ticket pool and clock for one party entry. Legion owns its quota separately.</summary>
public sealed record Client110PartyEndgameAdmission(
    LocalPartyRoster Roster, uint? WeeklyDungeonId, long MinimumFame, DateTimeOffset At, LocalEndgameAdmissionCommand Cost)
{
    internal LocalEndgameAdmissionPlan Plan(LocalAccountSnapshot account, LocalAssetsSnapshot before)
        => LocalEndgameAdmissionRules.Plan(account, before, Cost with
            { DeliveryKey = $"{Cost.DeliveryKey}:{before.CharacterId}" }, At);

    public void Validate(ImmutableArray<LocalPartyDungeonMemberCommit> members)
    {
        if (Roster.Generation == Guid.Empty || Roster.Members.Length is < 2 or > 4
            || members.IsDefault || members.Length != Roster.Members.Length
            || WeeklyDungeonId is not (null or Client110AdvancedDungeonWeeklyRules.DcodDungeonId
                or Client110AdvancedDungeonWeeklyRules.MeisterPhase1DungeonId
                or Client110AdvancedDungeonWeeklyRules.NoblesseSemiDungeonId
                or Client110AdvancedDungeonWeeklyRules.WhiteCloudValleyDungeonId
                or Client110AdvancedDungeonWeeklyRules.SolidarisDungeonId
                or Client110AdvancedDungeonWeeklyRules.GaeBolgF1DungeonId)
            || WeeklyDungeonId is null && (!Cost.DeliveryKey.StartsWith("legion:",StringComparison.Ordinal)
                || !Cost.OptionalTicketIds.IsDefaultOrEmpty || !Cost.RequiredTicketIds.IsDefaultOrEmpty)
            || Cost.FatigueCost != 30)
            throw new InvalidDataException("Invalid advanced dungeon admission cohort");
        for (int i = 0; i < members.Length; ++i)
        {
            var member = members[i];
            var identity = Roster.Members[i].Identity;
            var account = member.Expected;
            if (!LocalEntryRules.Owns(account, identity.Session.Id) || account.OwnerGuid != identity.Owner
                || account.Epoch != identity.Epoch || account.Account != identity.Account
                || account.Selected?.Id != identity.Character || member.Character.Id != identity.Character)
                throw new LocalEntryLeaseException();
            LocalAssetsRules.Validate(member.Before, account);
            var frozen = Plan(account, member.Before);
            if (frozen.Replay || frozen.Error != 0 || frozen.Character != member.Character
                || !LocalItemRules.SameAssets(frozen.Assets, member.Assets))
                throw new InvalidDataException("Advanced party cost differs from the authorized ticket or fatigue plan");
        }
    }
}

public sealed partial class LocalPartyDungeonCoordinator
{
    public async Task<LocalPartyDungeonResult> AdmitEndgamePartyAsync(LocalPartyIdentity sender,
        Client110PartyEndgameAdmission admission, CancellationToken token)
    {
        var roster = admission.Roster;
        if (roster.Leader != sender.Session.Id || roster.Members.Length is < 2 or > 4
            || !SameRoster(roster, world.For(sender)))
            return Rejected(roster, "入场队伍或队长已变化。");

        var reservations = new List<SessionReservation>();
        bool OutcomeKnown() => reservations.All(r => r.Session.UncertainCommit is null);
        try
        {
            // Freeze the team owner as well as all player owners before reading a single cost.
            foreach (var session in roster.Members.Select(m => m.Identity.Session).Append(world.Owner).OrderBy(s => s.Id))
                reservations.Add(await session.ReserveAsync(token));
            var owner = reservations.Single(r => r.Session == world.Owner);
            var state = owner.Snapshot.Get<LocalPartyDungeonWorldState>() ?? LocalPartyDungeonWorldState.Empty;
            if (!SameRoster(roster, owner.Snapshot.Get<LocalPartyWorldState>()?.For(sender))
                || state.Cohorts.ContainsKey(roster.Generation))
                return Rejected(roster, "队伍发生变化或已在副本中。");

            var commits = ImmutableArray.CreateBuilder<LocalPartyDungeonMemberCommit>(roster.Members.Length);
            var costs = new List<LocalEndgameAdmissionPlan>();
            foreach (var member in roster.Members)
            {
                var id = member.Identity;
                var snapshot = reservations.Single(r => r.Session == id.Session).Snapshot;
                if (!id.IsCurrent() || snapshot.Get<LocalAccountSnapshot>() is not { Selected: { } character } account
                    || snapshot.Get<LocalDungeonState>() is { Phase: not LocalDungeonPhase.Idle })
                    return Rejected(roster, "队员角色或入场状态已变化。");
                var before = await assetsStore.ReadAssetsAsync(account, token);
                LocalAssetsRules.Validate(before, account);
                long fame = admission.WeeklyDungeonId is null ? LocalFarmingDungeonRules.Fame(character)
                    : client110Fame?.Invoke(account, character, before) ?? LocalFarmingDungeonRules.Fame(character);
                if (fame < admission.MinimumFame)
                    return Rejected(roster, $"成员「{character.Name}」名望不足。");
                var plan = admission.Plan(account, before);
                if (plan.Error != 0 || plan.Replay)
                    return Rejected(roster, plan.Error == 19 ? $"成员「{character.Name}」疲劳值不足。" : "入场券不足或本次入场已扣费。");
                costs.Add(plan);
                commits.Add(new(account, before, plan.Character, plan.Assets));
            }

            using var write = await partyStore.PreparePartyEndgameEntryAsync(admission, commits.ToImmutable(), token);
            if (write.ProposedMembers.Length != commits.Count)
                throw new InvalidDataException("Missing advanced party admission participant");
            var projections = ImmutableArray.CreateBuilder<LocalPartyDungeonMemberProjection>(commits.Count);
            for (int i = 0; i < commits.Count; i++)
            {
                var request = commits[i];
                var result = write.ProposedMembers[i];
                LocalPreparedGameplayProof.Validate(new ProposedWrite(result), request.Expected, request.Before,
                    request.Character, request.Assets);
                projections.Add(new(roster.Members[i].Identity,
                    new LocalCommerceOutcome(LocalCommerceStatus.EndgameAdmitted, result.Account, result.Assets, Apply: true)
                    { ConsumedTicketId = costs[i].ConsumedTicketId, ChargedFatigue = costs[i].ChargedFatigue }));
            }
            var changes = projections.MoveToImmutable();
            if (!Publish(reservations, owner, state, changes, write, token))
                return Rejected(roster, "全队入场扣费已回滚。");
            return new(true, "AdvancedPartyAdmitted", null, roster, changes);
        }
        catch (LocalEntryPersistenceException) when (OutcomeKnown()) { return Rejected(roster, "全队入场扣费已回滚。"); }
        catch (LocalEntryLeaseException) when (OutcomeKnown()) { return Rejected(roster, "队员角色状态已变化。"); }
        catch (InvalidDataException) when (OutcomeKnown()) { return Rejected(roster, "队伍入场条件或剩余次数已变化。"); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && OutcomeKnown())
        { return Rejected(roster, "队员已离线。"); }
        finally
        {
            foreach (var reservation in reservations) await reservation.DisposeAsync();
        }
    }
}
