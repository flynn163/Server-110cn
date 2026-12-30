using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed partial class LocalDungeonCombatExecutor
{
    public const int MaximumBatchItems = 32;

    // A normal town entrance retains its positive gate number throughout combat.
    // Both the collector and the session owner must agree before merging reports.
    public static bool CanBatchDeaths(LocalDungeonState? run)
    {
        if (run is not { Phase: LocalDungeonPhase.Ready, InCinematicLayer: false, Death: null,
                DungeonCleared: false, PartyMemberCount: 1, GuildParty: null, WeiyangEntry: null,
                RubyEntry: null, AbaddonEntry: null, ExileEntry: null, BlackPurgatoryEntry: null,
                EvildomWarProof: null, EvildomChallengeProof: null, Client110SpecialLobbyEntry: false,
                Definition: { } definition }
            || run.RunId == Guid.Empty || run.SharedPartyGeneration != Guid.Empty
            || definition.Id is (>= 100003149u and <= 100003165u) or 100003219u or LocalWisdomRules.Dungeon
            || LocalOculusRewardRules.Supported(definition.Id) || definition.Tournament is not null
            || definition.Abaddon || run.Room is { MapId: 100008790u })
            return false;

        // Grandine and other ordinary maps may declare [hell dungeon] globally.
        // Actual hell-phase actors are delegated individually during planning.
        return run.Gate == 0
            || run.Gate is > 0 and < 1000 and not (LocalGuildDungeonRules.Gate or LocalOperationHopeAdmission.Gate)
                && !LocalWisdomRules.SupportedGate(run.Gate)
                && !definition.IsTrainingRoom
                && LocalOperationHopeAdmission.OrdinaryDungeonDefinition(definition, allowHellCapable: true)
                && !LocalStormLaneRules.Supported(definition.Id) && !LocalStormWrathWeeklyRules.Supports(definition.Id)
                && !LocalGuildDungeonRules.Supported(definition.Id) && !Client110AdvancedClearCards.IsBossOnlyDropDungeon(definition.Id);
    }

    private sealed record PlannedBatchStep(
        ushort Actor,
        LocalDungeonState NextRun,
        LocalCharacter NextCharacter,
        LocalAssetsSnapshot NextAssets,
        uint ActualExperience,
        bool QuestChanged,
        bool LeveledUp,
        bool DungeonClear,
        ImmutableArray<LocalDungeonGroundDrop> Drops,
        string DropRuleHash,
        string ProvenanceVersion);

    private static CommandEffect WrapSingleAsBatch(CommandEffect single) => single with
    {
        Name = "LocalDungeonCombatBatch",
        Outcome = single.Outcome is LocalDungeonCombatOutcome item
            ? new LocalDungeonDeathBatchOutcome([item], item.Account, item.Assets, item.Run, item.Apply)
            : single.Outcome,
        Prepared = single.Prepared is { } prepared ? new SingleAsBatchPrepared(prepared) : null
    };

    private sealed class SingleAsBatchPrepared(IPreparedCommandEffect inner) : IPreparedCommandEffect
    {
        public CommandEffect Success => WrapSingleAsBatch(inner.Success);
        public CommandEffect? Commit() => inner.Commit() is { } failed ? WrapSingleAsBatch(failed) : null;
        public void Dispose() => inner.Dispose();
    }

    private async ValueTask<CommandEffect> ExecuteBatchAsync(
        ImmutableArray<LocalDungeonDeathCommand> items,
        CommandContext context,
        CancellationToken token)
    {
        if (items.IsDefaultOrEmpty || items.Length > MaximumBatchItems)
            throw new InvalidDataException("Dungeon death batch exceeds its bounded command capacity");

        if (items.Length == 1)
            return WrapSingleAsBatch(await ExecuteSingleAsync(items[0], context, token));

        var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        var run = context.Snapshot.Get<LocalDungeonState>() ?? LocalDungeonState.Empty;
        var assets = context.Snapshot.Get<LocalAssetsSnapshot>();

        // Only coalesce ordinary solo non-cinematic combat runs; any special raid,
        // party, Weiyang, Wisdom, Oculus, Tournament or Abaddon run delegates to
        // the exact single-command path one frame at a time.
        if (!enabled
            || !LocalEntryRules.Owns(account, context.SessionId)
            || account.Selected is not { Gameplay.Initialized: true } initialCharacter
            || initialCharacter.Gameplay.Progression.Hp == 0
            || !run.Current(account)
            || !CanBatchDeaths(run)
            || LocalAbaddonMechanicsRules.Failed(run)
            || context.Snapshot.Get<LocalDungeonSettlementState>()?.Current(account, run) == true
            || run.Definition is not { } definition
            || definition.ResourceHash.Length != 64
            || experience.Hash.Length != 64
            || run.MonsterExperienceTotals.Length != 4)
        {
            return WrapSingleAsBatch(await ExecuteSingleAsync(items[0], context, token));
        }

        var room = LocalDungeonStoryLayers.Room(run);
        if (!run.InitializedRooms.Contains((room.X, room.Y)))
            return WrapSingleAsBatch(await ExecuteSingleAsync(items[0], context, token));

        bool stones = LocalGrandineStone.Applies(run, room, items[0].ActorKey);
        if (stones && (!LocalGrandineStone.Applies(run, room, items[1].ActorKey) || items[0].ActorKey == items[1].ActorKey))
            return WrapSingleAsBatch(await ExecuteSingleAsync(items[0], context, token));
        if (stones || assets is null || !assets.Current(account))
            assets = await store.ReadAssetsAsync(account, assets, token);

        token.ThrowIfCancellationRequested();
        try
        {
            LocalAssetsRules.Validate(assets, account);
            if (LocalStormLaneRules.Supported(definition.Id))
                LocalStormLaneRules.RequireEntry(assets, run);
            if (LocalRubyCurse.Supported(definition.Id))
                LocalRubyCurse.RequireEntry(assets, run);
            if (LocalStormWrathWeeklyRules.Supports(definition.Id))
                LocalStormWrathWeeklyRules.RequireAdmission(account, run);
            if (LocalWatcherRules.Supported(definition.Id))
                LocalWatcherRules.RequireEntry(assets, run);
        }
        catch (Exception error) when (error is InvalidDataException or JsonException)
        {
            return WrapSingleAsBatch(await ExecuteSingleAsync(items[0], context, token));
        }

        var workingAccount = account;
        var workingAssets = assets;
        var workingRun = run;
        var workingCharacter = initialCharacter;
        var steps = new List<PlannedBatchStep>(items.Length);
        var battlePassSteps = ImmutableArray.CreateBuilder<LocalBattlePassCombatStep>(items.Length);
        var pendingFirstHuntKeys = new HashSet<string>(StringComparer.Ordinal);
        var channelState = context.Snapshot.Get<LocalChannelState>();
        var nowUtc = _time.GetUtcNow();

        for (int i = 0; i < items.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var report = items[i];
            if (stones)
            {
                // A single contiguous prefix shares the checkpoint and transaction.
                // Stop at the first replay, quest, monster or invalid placement.
                var plan = LocalDungeonPassiveCombat.TryPlanGrandineBreak(
                    account, workingAssets, workingRun, room, report, quests, questItems);
                if (plan is null)
                    break;
                (workingAssets, workingRun) = plan.Value;
                steps.Add(new((ushort)report.ActorKey, workingRun, workingCharacter, workingAssets,
                    0, false, false, false, [], definition.ResourceHash, LocalDungeonCombatRules.GrandineGroundVersion));
                continue;
            }
            var planned = TryPlanMergeableKill(
                report,
                room,
                definition,
                channelState,
                nowUtc,
                workingAccount,
                workingAssets,
                workingRun,
                workingCharacter,
                context,
                pendingFirstHuntKeys,
                out var stepProof);
            if (planned is null)
                break;

            var stepAccount = workingAccount with
            {
                Selected = planned.NextCharacter,
                Characters = workingAccount.Characters
                    .Select(c => c.Id == planned.NextCharacter.Id ? planned.NextCharacter : c)
                    .ToImmutableArray()
            };
            if (stepProof is not null)
                battlePassSteps.Add(new(workingAccount, workingAssets, planned.NextAssets, stepProof));

            steps.Add(planned);
            workingAccount = stepAccount;
            workingAssets = planned.NextAssets;
            workingRun = planned.NextRun;
            workingCharacter = planned.NextCharacter;

            // Stop coalescing once the room or dungeon clears so post-clear hooks,
            // deferred boss cleanups, and settlement projections run at the exact boundary.
            if (planned.NextRun.ClearedRooms.Contains((room.X, room.Y)) || planned.DungeonClear)
                break;
        }

        if (steps.Count <= 1)
            return WrapSingleAsBatch(await ExecuteSingleAsync(items[0], context, token));

        var finalCharacter = LocalDungeonCheckpoint.Capture(workingCharacter, workingRun);
        LocalBattlePassCombatProof? batchCombatProof = battlePassSteps.Count == 0
            ? null
            : battlePassSteps[0].Proof with { BatchSteps = battlePassSteps.ToImmutable() };

        CommandEffect BatchRejected(string reason)
        {
            var rejected = steps
                .Select(s => new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Rejected, account, assets, run, s.Actor, Reason: reason))
                .ToImmutableArray();
            return new("LocalDungeonCombatBatch", new LocalDungeonDeathBatchOutcome(rejected, account, assets, run, Apply: false));
        }

        IPreparedLocalAssetsWrite write;
        try
        {
            if (stones)
            {
                write = await store.PrepareGameplayChangeAsync(account, assets, finalCharacter, workingAssets, token);
            }
            else if (batchCombatProof is not null)
            {
                try
                {
                    write = await store.PrepareBattlePassCombatAsync(account, assets, finalCharacter, workingAssets, batchCombatProof, null, token);
                }
                catch (InvalidDataException)
                {
                    write = await store.PrepareDungeonDeathAsync(account, assets, finalCharacter, workingAssets, token);
                }
            }
            else
            {
                write = await store.PrepareDungeonDeathAsync(account, assets, finalCharacter, workingAssets, token);
            }
        }
        catch (LocalEntryPersistenceException)
        {
            return BatchRejected("Preparation rolled back");
        }
        catch (InvalidDataException error)
        {
            return BatchRejected(error.Message);
        }

        try
        {
            LocalPreparedGameplayProof.Validate(write, account, assets, finalCharacter, workingAssets);
            var itemOutcomes = steps.Select((step, idx) =>
            {
                bool isLast = idx == steps.Count - 1;
                return new LocalDungeonCombatOutcome(
                    LocalDungeonCombatStatus.Accepted,
                    write.ProposedAccount,
                    write.ProposedAssets,
                    step.NextRun,
                    step.Actor,
                    step.ActualExperience,
                    step.QuestChanged,
                    step.LeveledUp,
                    Apply: isLast)
                {
                    Drops = step.Drops,
                    DropRuleHash = step.DropRuleHash,
                    PassiveObjectCode = stones ? step.Actor : null,
                    QuestItemsChanged = false,
                    DungeonClearCommitted = step.DungeonClear,
                    ProvenanceVersion = step.ProvenanceVersion
                };
            }).ToImmutableArray();

            var accepted = new CommandEffect(
                "LocalDungeonCombatBatch",
                new LocalDungeonDeathBatchOutcome(itemOutcomes, write.ProposedAccount, write.ProposedAssets, workingRun, Apply: true));
            return new("LocalDungeonCombatBatch",
                Prepared: new LocalDungeonPreparedEffect(write, accepted, BatchRejected("Commit rolled back")));
        }
        catch (InvalidDataException error)
        {
            write.Dispose();
            return BatchRejected(error.Message);
        }
        catch
        {
            write.Dispose();
            throw;
        }
    }

    private PlannedBatchStep? TryPlanMergeableKill(
        LocalDungeonDeathCommand report,
        LocalDungeonRoom room,
        LocalDungeonDefinition definition,
        LocalChannelState? channelState,
        DateTimeOffset nowUtc,
        LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,
        LocalDungeonState run,
        LocalCharacter character,
        CommandContext context,
        HashSet<string> pendingFirstHuntKeys,
        out LocalBattlePassCombatProof? stepProof)
    {
        stepProof = null;
        if (report.GmAuthorized
            || report.EvildomParty is not null
            || report.ActorKey is 0 or >= ushort.MaxValue
            || room.PassiveObjectCodes.Contains(report.ActorKey)
            || LocalDungeonCombatRules.IsStoryCompanionRemoval(run, room, report)
            || !LocalDungeonCombatRules.BodyMatches(report))
        {
            return null;
        }

        ushort actor = (ushort)report.ActorKey;
        if (run.GmApcs.Any(a => a.Actor == actor && LocalGmApcRules.InRoom(a, run)))
            return null;

        ushort first = LocalDungeonNavigation.ActorBase(run with { Room = room });
        int index = actor - first;
        if (index < 0 || index >= room.Monsters.Length)
            return null;

        var monster = room.Monsters[index];
        if (LocalClassicHellRules.HasLivingEarlierPhase(run,room,actor))
            return null;
        if (definition.Id == 100000177 && monster.Code == 0)
            return null;
        if (monster.HellPhase > 0 && !definition.ClassicHellActive && (run.Gate != 0 || definition.Id == LocalDungeonCombatRules.ArbitratorDungeonId || LocalMistHellpartyRules.IsMistDungeon(definition.Id)))
            return null;
        if (LocalStormLaneRules.Supported(definition.Id) && room.StormCleanup?.Index == index
            || LocalStormLaneRules.IsArrival(run, room, index, report))
            return null;
        if (index == 0 && LocalDungeonSettlementRules.IsGraveyardTerminal(run))
            return null;
        if (LocalDungeonCinematicDestroy.Rule(room, index) is not null
            || LocalDungeonCinematicDestroy.Matches(report, definition, room, index, character.Id)
            || LocalDungeonScriptTerminal.IsTarget(run, room, monster)
            || LocalOperationHopeMarker.Known(run, monster.Code))
            return null;

        ushort companion = LocalDungeonCombatRules.ReportedCompanion(run, report);
        bool directPlayer = companion == 0
            && report.ReportedOwnerKey == character.Id
            && report.ReportedOwnerKey is not (0 or ushort.MaxValue);
        bool assisted = companion == 0
            && !directPlayer
            && LocalDungeonCombatRules.PlayerAssistedKill(report, monster, character.Id);
        if (companion == 0 && !directPlayer && !assisted)
            return null;

        string key = LocalDungeonCombatRules.DeathKey(run, room, actor);
        if (run.DeadActors.Contains(actor) || assets.Receipts.ContainsKey(key))
            return null;

        if (LocalWatcherRules.Supported(definition.Id))
        {
            try
            {
                LocalWatcherRules.RequireIntruderReady(account, assets, run, room, monster);
            }
            catch (Exception error) when (error is InvalidDataException or JsonException)
            {
                return null;
            }
        }

        uint baseAward = definition.DisableExperience || monster.AiScriptIndex is not null || monster.HellPhase == 8
            ? 0
            : experience.Reward(definition, monster, run.RewardLevel);
        bool growthBonus = baseAward > 0 && LocalDungeonCombatRules.HasGrowthContractBonus(account, channelState, nowUtc);
        uint award = growthBonus ? LocalDungeonCombatRules.ApplyGrowthContractBonus(baseAward) : baseAward;
        string input = LocalDungeonCombatRules.Input(account, run, room, actor, monster, report, experience.Hash, award);

        LocalQuestDropPlan questDrop;
        try
        {
            questDrop = !enableServerQuestDropRolls
                || definition.Difficulty <= 4 && (!definition.AllowsOrdinaryMonsterDrops
                    || !LocalQuestDrops.HasSource(character, quests, definition.Id, monster.Code, monster.AiScriptIndex is null ? (byte)1 : (byte)2, definition.Difficulty))
                ? new([], null)
                : LocalQuestDrops.Plan(account, assets, run, key, monster.Code,
                    monster.AiScriptIndex is null ? (byte)1 : (byte)2, quests, questItems);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        // Any direct quest-item inventory grant or collection roll receipt uses the single-death path
        // so batch receipts remain pure ground/progression facts without shared inventory grants.
        if (!questDrop.Grants.IsEmpty || questDrop.Receipt is not null)
            return null;

        bool apcIndependent = drops is ILocalDungeonApcDropCatalog apcSource && apcSource.SupportsApcIndependent(run, monster);
        bool pillarReward = LocalDungeonCombatRules.IsArbitratorDropDummy(definition, monster)
            || LocalMistHellpartyRules.IsMistAnomalyDropDummy(definition, monster);
        bool noDrops = definition.DisableDrops
            || !pillarReward && (!definition.AllowsOrdinaryMonsterDrops
                || monster.AiScriptIndex is not null && !apcIndependent
                || monster.HellPhase == 8);
        bool hopeDrop = !definition.DisableDrops && LocalOperationHopeMission.GroundEligible(run, monster);
        string dropHash = hopeDrop ? operationHopeRewards?.Hash ?? "" : noDrops ? "" : drops?.Hash ?? "";
        if (!noDrops && drops is not null && (dropHash.Length != 64 || !dropHash.All(Uri.IsHexDigit)))
            return null;

        bool itemsRestricted = drops is ILocalDungeonItemDropRestrictionCatalog restrictionSource && restrictionSource.RestrictsItems(monster);
        bool materialEligible = definition.OperationHope is null
            && !itemsRestricted
            && !nativeDropOnly
            && companion == 0
            && report.ReportedOwnerKey == character.Id
            && materialDrops is not null
            && LocalAwakeningMaterialDropRules.Eligible(run, monster);
        if (materialEligible && (materialDrops!.Hash.Length != 64 || !materialDrops.Hash.All(Uri.IsHexDigit)))
            return null;

        var rewardRun = ReferenceEquals(room, run.Room ?? definition.Start) ? run : run with { Room = room };
        LocalDungeonDropPlan dropPlan;
        LocalDungeonFirstHuntProof? firstHunt;
        string? newFirstHuntIndexKey = null;
        try
        {
            firstHunt = LocalDungeonFirstHuntRules.Plan(account, assets, run, room, actor, monster, credited: true, drops?.FirstHuntPolicy);
            if (firstHunt is { Kind: not LocalDungeonHuntKind.None })
            {
                string fhKey = LocalDungeonFirstHuntRules.IndexKey(firstHunt.Kind, firstHunt.Code, firstHunt.Difficulty);
                if (pendingFirstHuntKeys.Contains(fhKey))
                    return null;
                if (!assets.Receipts.ContainsKey(fhKey))
                    newFirstHuntIndexKey = fhKey;
            }
            dropPlan = hopeDrop
                ? new((operationHopeRewards ?? throw new InvalidDataException("Operation Hope drops are unavailable")).PlanGround(run, actor, monster, character))
                : noDrops || drops is null ? new([]) : drops.Plan(rewardRun, actor, monster, character, firstHunt);
            LocalDungeonLuckRules.ValidateProof(dropPlan.Luck);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        if (dropPlan.Luck is { } luckProof && (luckProof.Before != character.Gameplay.Progression.LuckPoints || luckProof.CharacterLevel != character.Level))
            return null;

        ImmutableArray<LocalDungeonDropReward> rewards = dropPlan.Rewards;
        LocalAwakeningMaterialDropProof? materialProof = null;
        if (materialEligible)
        {
            if (rewards.Any(LocalAwakeningMaterialDropRules.IsSealReward))
                return null;
            ImmutableArray<LocalDungeonDropReward> seals;
            try
            {
                seals = materialDrops!.Roll(rewardRun, actor, monster);
                LocalAwakeningMaterialDropRules.ValidateSelection(seals);
            }
            catch (InvalidDataException)
            {
                return null;
            }
            materialProof = LocalAwakeningMaterialDropRules.CreateProof(dropHash, materialDrops.Hash, rewards.Length, seals);
            rewards = rewards.AddRange(seals);
            dropHash = LocalAwakeningMaterialDropRules.CombineHash(dropHash, materialDrops.Hash);
        }

        ImmutableArray<LocalDungeonGroundDrop> ground;
        bool arbitratorPity = pillarReward && LocalArbitratorGaugeRules.IsFull(character.Gameplay);
        try
        {
            ground = LocalDungeonDropRules.Freeze(run, room, actor, character.Id, rewards, nowUtc, growth110: growth110, monsterId: (int)monster.Code, arbitratorBalancePity: arbitratorPity);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        var (nextRun, clear, dungeonClear) = AdvanceDeath(run, character, ground, run.NativeSummon, room, monster, actor,
            removal: false, cinematic: false, report: report, elapsed: null);
        nextRun = nextRun with { Damage = LocalDungeonDamage.AfterKill(run, report) };

        LocalProgressionChange change;
        try
        {
            change = LocalProgressionRules.AddExperience(character.Job, character.Level, character.Stats, character.Gameplay.Progression, award, progression);
        }
        catch (InvalidDataException)
        {
            return null;
        }
        uint actual = checked((uint)(change.Progression.Experience - character.Gameplay.Progression.Experience));
        if (dropPlan.Luck is { } luck)
            change = change with { Progression = change.Progression with { LuckPoints = luck.After } };
        var totals = nextRun.MonsterExperienceTotals.ToArray();
        int kind = Math.Min(monster.Type, (byte)3);
        totals[kind] = (uint)Math.Min(uint.MaxValue, (ulong)totals[kind] + actual);
        nextRun = nextRun with { MonsterExperienceTotals = totals.ToImmutableArray() };

        var nextCharacter = character with
        {
            Level = change.Level,
            Stats = change.Stats,
            Gameplay = LocalSkillBuilds.ApplyProgression(character.Gameplay, change.Progression)
        };
        if (change.Level != character.Level && (change.Progression.GrowType & 15) != 0 && skills is not null)
            nextCharacter = nextCharacter with
            {
                Gameplay = LocalSkillsRules.Advance(character.Job, change.Level, nextCharacter.Gameplay, change.Progression.GrowType, skills)
            };

        LocalWatcherGaugeProof? watcherGauge = null;
        if (definition.Watcher is { } watcherSource && !monster.Dummy && monster.BlocksRoom
            && watcherSource.GaugeAwards.TryGetValue(monster.Code, out int gaugeAward) && gaugeAward > 0)
        {
            int beforeGauge = LocalWatcherGaugeRules.Read(nextCharacter.Gameplay);
            nextCharacter = LocalWatcherGaugeRules.Earn(nextCharacter, gaugeAward);
            watcherGauge = new(watcherSource.Hash, beforeGauge, gaugeAward, LocalWatcherGaugeRules.Read(nextCharacter.Gameplay));
        }

        if (dungeonClear && definition.Id == LocalDungeonCombatRules.ArbitratorDungeonId)
            nextCharacter = LocalArbitratorGaugeRules.AdvanceOnClear(nextCharacter, run.Seed);

        nextCharacter = LocalQuestsRules.AdvanceDungeon(
            nextCharacter,
            assets,
            new(key, checked((int)definition.Id), LocalQuestDungeonEventKind.MonsterKilled, checked((int)monster.Code),
                MonsterKind: monster.AiScriptIndex is null ? 1 : 2, MapId: room.MapId, Difficulty: definition.Difficulty)
            { MonsterType = monster.Type },
            quests);
        if (clear)
            nextCharacter = LocalDungeonCombatRules.AdvanceRoom(nextCharacter, assets, nextRun, room, quests);
        if (dungeonClear)
            nextCharacter = LocalQuestsRules.AdvanceDungeon(
                nextCharacter,
                assets,
                LocalQuestDungeonEvent.Cleared(run, room.MapId),
                quests);

        var deathResult = new LocalDungeonDeathReceiptResult(
            actor,
            actual,
            clear || dungeonClear,
            dungeonClear,
            LocalDungeonCombatRules.RoomMaps(room),
            nextRun.ClearElapsedMilliseconds,
            nextRun.MonsterExperienceTotals)
        {
            AdventureCredit = LocalAdventureExperienceCredit.For(account, character.Level, award),
            Drops = ground,
            DropRuleHash = dropHash,
            QuestDrop = null,
            MaterialPolicy = materialProof,
            Luck = dropPlan.Luck,
            FirstHunt = firstHunt,
            WatcherGauge = watcherGauge,
            ApcIndependentPolicy = apcIndependent ? LocalDungeonApcDropRules.Create(run, monster, dropHash, rewards) : null,
            WeiyangStaticChest = dropPlan.WeiyangStaticChest
        };
        string result = JsonSerializer.Serialize(deathResult);

        LocalAssetsSnapshot nextAssets;
        try
        {
            nextAssets = LocalAssetMutations.PlanChange(account, assets, [], [], new(), new(key, input, result), nextCharacter);
            if (dungeonClear && LocalStormWrathWeeklyRules.Supports(definition.Id))
                nextAssets = LocalStormWrathWeeklyRules.Attach(nextAssets, nextRun, key);
            if (dungeonClear && LocalRubyCurse.Supported(definition.Id))
                nextAssets = LocalRubyCurse.AttachClear(nextAssets, nextRun, key);
            nextAssets = LocalDungeonFirstHuntRules.Attach(nextAssets, key, firstHunt);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        // If room-clear would award pet growth, delegate the clearing hit to the single-death
        // path so LocalPetGrowthRules runs against already-materialized room history.
        if (clear && petGrowth is not null && run.Room is { } currentRoom && currentRoom.X == room.X && currentRoom.Y == room.Y)
        {
            ImmutableDictionary<Guid, LocalPetSatietyClock>? runtimeClocks = null;
            if (petGrowth.IsClient110 && context.Snapshot.Get<LocalPetRuntimeClockState>() is { } runtime
                && runtime.Owner == account.OwnerGuid && runtime.Epoch == account.Epoch && runtime.CharacterId == character.Id)
            {
                var valid = ImmutableDictionary.CreateBuilder<Guid, LocalPetSatietyClock>();
                foreach (var row in character.Gameplay.SpecialAssets.Items)
                    if (row.Pet is { } pet && petGrowth.Get(row.Template.TemplateId) is { Pet: var rule }
                        && runtime.Clocks.TryGetValue(row.InstanceId, out var entry)
                        && entry.PersistedSatiety == pet.Satiety && Equals(entry.PersistedClock, pet.SatietyClock)
                        && entry.Clock.ResourceHash == rule.CommonHash && entry.Clock.SpendSeconds == rule.SpendSeconds
                        && entry.Clock.RecoverSeconds == rule.RecoverSeconds && entry.Clock.Maximum == rule.MaximumSatiety)
                        valid[row.InstanceId] = entry.Clock;
                if (valid.Count > 0) runtimeClocks = valid.ToImmutable();
            }
            try
            {
                if (LocalPetGrowthRules.Plan(account, assets, nextCharacter, nextAssets, run, actor, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), petGrowth, runtimeClocks) is not null)
                    return null;
            }
            catch (InvalidDataException)
            {
                // Same policy as single death: auxiliary pet growth failure does not block clear.
            }
        }

        if (newFirstHuntIndexKey is not null)
            pendingFirstHuntKeys.Add(newFirstHuntIndexKey);

        if (directPlayer && !monster.Dummy && monster.AiScriptIndex is null)
            stepProof = new LocalBattlePassCombatProof(run, nextRun, room, actor, quests);

        bool questChanged = !LocalItemRules.SameProfile(
            character.Gameplay with
            {
                Progression = nextCharacter.Gameplay.Progression,
                DungeonCheckpoint = nextCharacter.Gameplay.DungeonCheckpoint,
                ArbitratorGauge = nextCharacter.Gameplay.ArbitratorGauge
            },
            nextCharacter.Gameplay);

        return new PlannedBatchStep(
            actor,
            nextRun,
            nextCharacter,
            nextAssets,
            actual,
            questChanged,
            change.Level != character.Level,
            dungeonClear,
            ground,
            dropHash,
            companion != 0 ? LocalDungeonCombatRules.CompanionVersion : LocalDungeonCombatRules.Version);
    }
}
