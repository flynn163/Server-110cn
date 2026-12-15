using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial class LocalPartyDungeonCoordinator
{
    // Members still plan their own quests, receipts, loot and card eligibility.
    // A disagreement cannot be fixed by blindly unioning a player's kill set.
    // No draft becomes visible before SessionCoordination commits all reservations.
    private static bool TryBindSharedProgress(
        LocalPartyDungeonCohort previous, SessionCommand command, ref LocalDungeonState canonical,
        ImmutableArray<LocalPartyDungeonMemberProjection>.Builder views,
        ImmutableArray<LocalGuildPartyDungeonMemberCommit>.Builder writes)
    {
        var prior = previous.Run.Progress;
        var progress = canonical.Progress;
        if (canonical.Phase != LocalDungeonPhase.Idle)
        {
            if (progress.RunId != prior.RunId || prior.DungeonCleared && !progress.DungeonCleared)
                return false;
            if (!ReferenceEquals(prior, progress))
            {
                if (!prior.DeadActors.IsSubsetOf(progress.DeadActors)) return false;
                if (prior.SameFacts(progress))
                {
                    progress = prior;
                    canonical = canonical with { Progress = prior };
                }
            }
            // Settlement cannot create a clear. Boss confirmation and scripted
            // terminal events still run their existing validated completion rules.
            if (command is LocalDungeonPlayResultCommand && !prior.SameFacts(progress))
                return false;
        }

        for (int i = 0; i < views.Count; ++i)
        {
            var view = views[i];
            if (GuildRun(view.Outcome) is not { } member) continue;
            if (!SameGuildWorld(canonical, member)) return false;
            if (ReferenceEquals(member.Progress, progress)) continue;
            var projected = member with { Progress = progress };
            IModuleOutcome bound = view.Outcome switch
            {
                LocalDungeonOutcome o => o with { Run = projected },
                LocalDungeonCombatOutcome o => o with { Run = projected },
                LocalDungeonSettlementOutcome o => o with { Run = projected },
                LocalRevivalOutcome o => o with { Run = projected },
                LocalDungeonPickupOutcome o => o with { Run = projected },
                LocalDungeonPickupBatchOutcome o => o with { Run = projected },
                _ => throw new InvalidDataException("Unsupported shared world outcome")
            };
            views[i] = view with { Outcome = bound };
        }
        for (int i = 0; i < writes.Count; ++i)
        {
            var write = writes[i];
            if (!write.NextRun.Progress.SameFacts(progress)) return false;
            if (!ReferenceEquals(write.NextRun.Progress, progress))
                writes[i] = write with { NextRun = write.NextRun with { Progress = progress } };
        }
        return true;
    }
}
