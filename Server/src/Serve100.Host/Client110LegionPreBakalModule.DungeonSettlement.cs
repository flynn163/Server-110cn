using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110LegionPreBakalModule
{
    private sealed partial class PassThroughSyncWrapper
    {
        private async ValueTask HandleManagedDungeonClearedAsync(
            RouteContext context,
            ushort sequence,
            uint dungeonId,
            LocalDungeonState run,
            LegionPartyScope scope,
            Guid settleKey,
            CancellationToken token)
        {
            var state = scope.AuthoritativeState;
            ulong clearMs = run.ClearElapsedMilliseconds > 0 ? run.ClearElapsedMilliseconds : 60_000ul;

            if (runtime.Catalog.Ispins.IsLegionDungeon(dungeonId))
            {
                Client110IspinsOperationTier tier;
                int clearedPhase;
                bool allFourCleared;
                bool authAlreadyClaimedPhase;
                uint runSeq;
                long weekKey;

                lock (state.SyncRoot)
                {
                    if (state.LastSettledRunId == settleKey && settleKey != Guid.Empty)
                        return;
                    state.LastSettledRunId = settleKey;

                    clearedPhase = runtime.Catalog.Ispins.TryGetDragonByDungeon(dungeonId, out var dragon)
                        ? dragon.DragonIndex
                        : Math.Clamp(state.IspinsPhaseIndex, 0, 3);

                    tier = runtime.Catalog.Ispins.TryGetOperationTier(state.IspinsSelectedOper, out var found)
                        ? found
                        : runtime.Catalog.Ispins.OperationTiers[0];
                    authAlreadyClaimedPhase = state.IspinsPhaseRewardUsed[clearedPhase] != 0;
                    state.IspinsDragonStates[clearedPhase] = 2;
                    state.IspinsPhaseRewardUsed[clearedPhase] = 1;
                    allFourCleared = state.IspinsDragonStates.All(s => s >= 2);
                    if (allFourCleared)
                    {
                        state.IspinsState = LegionContentStateFinished;
                        state.IspinsSubState = 0;
                        state.IspinsOperPromptArmed = false;
                        state.IspinsOperSelectDeadlineUnix = 0;
                        state.IspinsOperPromptDeliveredSessions.Clear();
                    }
                    else
                    {
                        state.IspinsPhaseIndex = Math.Min(3, clearedPhase + 1);
                        state.IspinsDragonStates[state.IspinsPhaseIndex] = 1;
                        state.IspinsSelectedOper = -1;
                        state.IspinsSelectedCardId = -1;
                        state.IspinsState = LegionContentStateWaitOperSelect;
                        state.IspinsOperPromptArmed = true;
                        state.IspinsOperSelectDeadlineUnix = 0;
                        state.IspinsOperPromptDeliveredSessions.Clear();
                        state.RollIspinsOperCards();
                    }

                    runSeq = ++state.IspinsRunCounter;
                    weekKey = state.WeekKey;
                }

                // 严格对齐 PVF stolenlandispins.etc + legionsystem.etc (10332470 / 10334098 / 10334659 / 10332483)：
                // 1阶: 分裂龙息60(40+20) + 金绿25 + 炉岩核100；2阶: 分裂54(34+20) + 融合6 + 金绿37 + 炉岩核100；3阶: 分裂48(28+20) + 融合12 + 金绿50 + 炉岩核100
                // 装备(原版×3): 1/2阶 0史诗 + 3.75%(1.25%×3)贴膜；3阶 60%(20%×3)定制史诗 + 3.75%贴膜；全通仅勇者光迹，无保底贴膜
                uint splitBreathCount = tier.TierIndex switch { >= 2 => 48u, 1 => 54u, _ => 60u };
                uint fusedBreathCount = tier.TierIndex switch { >= 2 => 12u, 1 => 6u, _ => 0u };
                uint berylCount = tier.TierIndex switch { >= 2 => 50u, 1 => 37u, _ => 25u };
                string ispinsRunToken = settleKey != Guid.Empty ? settleKey.ToString("N") : runSeq.ToString();

                var basicLists = new List<Client110LegionRewardItem>?[4];
                var additionalLists = new List<Client110LegionRewardItem>?[4];
                byte[] noRewardFlags = [1, 1, 1, 1];
                bool[] goldCardFlags = new bool[4];

                foreach (var member in scope.OnlineMembers)
                {
                    int slot = Math.Clamp((int)member.Slot, 0, 3);
                    bool alreadyClaimedPhase;
                    if (ReferenceEquals(member.OwnState, state))
                        alreadyClaimedPhase = authAlreadyClaimedPhase;
                    else
                        lock (member.OwnState.SyncRoot)
                            alreadyClaimedPhase = member.OwnState.IspinsPhaseRewardUsed[clearedPhase] != 0;
                    if (runtime.EnforceWeeklyQuotas && alreadyClaimedPhase)
                        continue;
                    noRewardFlags[slot] = 0;

                    string memberSeed = $"ispins:{weekKey}:{clearedPhase}:{runSeq}:{ispinsRunToken}:{member.Account.Account}:{member.Character.Id}";
                    var grantItems = ImmutableArray.CreateBuilder<(uint, uint)>();
                    ImmutableArray<LocalClient110OptionLevelRule?> rules = default;
                    if (runtime.ClearRewards is { } catalog)
                    {
                        int step = 0;
                        var cards = catalog.Draw(Client110ClearContent.Ispins, tier.TierIndex, member.Character.Job,
                            member.Character.Gameplay.Progression.GrowType, bound => DeterministicDraw(memberSeed, step++, bound));
                        (basicLists[slot], additionalLists[slot], goldCardFlags[slot]) = PrepareLegionCards(
                            cards, runtime.Catalog.Ispins.TotalRewardItemId, runtime.ItemTemplates, grantItems, out rules);
                    }
                    else
                    {
                        var bonus = Client110LegionRewards.Draw(Client110WeeklyContent.Ispins, tier.TierIndex,
                            DeterministicDraw($"{memberSeed}:bonus", 0, 10_000u));
                        var (basicEquips, additionalEquips) = RollLegionStageEquipments(
                            runtime.Catalog.EquipmentRewards, Client110WeeklyContent.Ispins, tier.TierIndex, bonus, memberSeed);

                        var memberBasic = new List<Client110LegionRewardItem>();
                        var memberAdditional = new List<Client110LegionRewardItem>();


                        void AddBasic(uint id, uint cnt)
                        {
                            if (id == 0 || cnt == 0) return;
                            grantItems.Add((id, cnt));
                            memberBasic.Add(new(id, cnt));
                        }
                        void AddAdditional(uint id, uint cnt, ushort goldFlag = 0)
                        {
                            if (id == 0 || cnt == 0) return;
                            grantItems.Add((id, cnt));
                            memberAdditional.Add(new(id, cnt, Field0C: goldFlag));
                        }

                        // 基础材料写入 N2260 独立槽位 {0,1,6,10}（最多 4 项，避免踩入 {2..5,7..9} 合并槽被覆盖）
                        AddBasic(ItemIspinsSplitBreath, splitBreathCount);
                        if (fusedBreathCount > 0) AddBasic(ItemIspinsFusedBreath, fusedBreathCount);
                        AddBasic(ItemBeryl, berylCount);
                        AddBasic(ItemFlawlessCore, 100u);

                        // 勇者光迹一关一个（全通 4 龙共 4 个）+ 定制史诗/融合贴膜放入 N2261 独立槽位并触发金牌(Field0C=1)
                        AddAdditional(runtime.Catalog.Ispins.TotalRewardItemId, 1u);
                        bool gotGoldItem = false;
                        foreach (uint equipId in basicEquips)
                        {
                            AddAdditional(equipId, 1u, goldFlag: 1);
                            gotGoldItem = true;
                        }
                        foreach (uint equipId in additionalEquips)
                        {
                            AddAdditional(equipId, 1u, goldFlag: 1);
                            gotGoldItem = true;
                        }
                        goldCardFlags[slot] = gotGoldItem;

                        basicLists[slot] = memberBasic;
                        additionalLists[slot] = memberAdditional;
                    }

                    lock (member.OwnState.SyncRoot)
                    {
                        member.OwnState.IspinsPhaseRewardUsed[clearedPhase] = 1;
                        member.OwnState.PendingRewards.Enqueue(new Client110LegionRewardGrant(
                            DeliveryKey: $"ispins:{weekKey}:{clearedPhase}:{ispinsRunToken}:{member.Account.Account}:{member.Character.Id}",
                            ContentCode: "ispins",
                            MailSender: "失落之地：伊斯大陆",
                            MailTitle: "伊斯大陆作战通关奖励",
                            MailBody: $"已完成伊斯大陆阶段 {clearedPhase + 1} 作战，请查收通关奖励。",
                            Items: grantItems.ToImmutable()) { FlipRules = rules });
                    }
                }

                FinalizeLegionPopupMatrices(
                    basicLists,
                    additionalLists,
                    extraHasSeparatorHeader: true,
                    goldCardFlags,
                    out var basicMatrix,
                    out var additionalMatrix,
                    out bool anyAdditional);

                byte[] n2260 = Client110LegionPreBakalPackets.Notice2260(basicMatrix, clearMs, noRewardFlags);
                byte[] n2261 = Client110LegionPreBakalPackets.Notice2261(anyAdditional, additionalMatrix, noRewardFlags);
                lock (state.SyncRoot)
                {
                    state.LastClearNoticeRunId = settleKey;
                    state.LastBasicRewardNotice = n2260;
                    state.LastAdditionalRewardNotice = n2261;
                    state.LastCloisterOperRewardNotice = null;
                }

                await BroadcastNoticesToPartyAsync(scope, context, sequence,
                [
                    (Client110LegionPreBakalPackets.LegionBasicClearRewardNoticeOpcode, n2260),
                    (Client110LegionPreBakalPackets.LegionAdditionalClearRewardNoticeOpcode, n2261)
                ], token);
                await BroadcastLegionPanelsAsync(scope, context, sequence, runtime.Catalog.Ispins.ChannelType, runtime, token);
                if (allFourCleared)
                {
                    if (runtime.EnforceWeeklyQuotas)
                    {
                        foreach (var member in scope.OnlineMembers)
                            await runtime.PersistWeeklyUsageAsync(member.Account.Account, member.Character.Id,
                                Client110AdvancedDungeonWeeklyRules.IspinsBucketDungeonId, isRewardClear: true, token);
                    }
                    await NotifyContentClearedToPartyAsync(scope, sequence, runtime.Catalog.Ispins.RewardDungeonId, settleKey, 40, token);
                }
                await context.RecordResultAsync("Client110IspinsCleared", $"dungeon={dungeonId}; phase={clearedPhase}; allCleared={allFourCleared}; members={scope.OnlineMembers.Count}");
                return;
            }

            if (runtime.Catalog.DimensionCloister.IsCloisterDungeon(dungeonId))
            {
                Client110CloisterOperationTier tier;
                int clearedPhase;
                bool allThreeCleared;
                bool authAlreadyClaimedPhase;
                uint runSeq;
                long weekKey;

                lock (state.SyncRoot)
                {
                    if (state.LastSettledRunId == settleKey && settleKey != Guid.Empty)
                        return;
                    state.LastSettledRunId = settleKey;

                    clearedPhase = Math.Clamp(state.CloisterPhaseIndex, 0, 2);
                    if (runtime.Catalog.DimensionCloister.TryGetBossByDungeon(dungeonId, out var boss))
                    {
                        state.CloisterBossStates[boss.BossIndex] = 2;
                        for (int i = 0; i < 3; i++)
                        {
                            if (state.CloisterWeeklyBossOrder[i] == boss.BossIndex)
                            {
                                clearedPhase = i;
                                break;
                            }
                        }
                    }
                    else
                    {
                        short fallbackBoss = state.CloisterWeeklyBossOrder[clearedPhase];
                        if (fallbackBoss is < 0 or >= 5)
                            fallbackBoss = (short)clearedPhase;
                        state.CloisterBossStates[fallbackBoss] = 2;
                    }

                    tier = runtime.Catalog.DimensionCloister.TryGetOperationTier(state.CloisterSelectedOper, out var found)
                        ? found
                        : runtime.Catalog.DimensionCloister.OperationTiers[0];
                    authAlreadyClaimedPhase = state.CloisterPhaseRewardUsed[clearedPhase] != 0;
                    state.CloisterPhaseRewardUsed[clearedPhase] = 1;
                    allThreeCleared = state.AreAllCloisterBossesCleared();
                    if (allThreeCleared)
                    {
                        state.CloisterState = LegionContentStateFinished;
                        state.CloisterSubState = 0;
                        state.CloisterOperPromptArmed = false;
                        state.CloisterOperSelectDeadlineUnix = 0;
                        state.CloisterOperPromptDeliveredSessions.Clear();
                    }
                    else
                    {
                        state.CloisterPhaseIndex = Math.Min(2, clearedPhase + 1);
                        short nextBoss = state.CloisterWeeklyBossOrder[state.CloisterPhaseIndex];
                        if (nextBoss is >= 0 and < 5)
                            state.CloisterBossStates[nextBoss] = 1;
                        state.CloisterSelectedOper = -1;
                        state.CloisterSelectedCardId = -1;
                        state.CloisterState = LegionContentStateWaitOperSelect;
                        state.CloisterOperPromptArmed = true;
                        state.CloisterOperSelectDeadlineUnix = 0;
                        state.CloisterOperPromptDeliveredSessions.Clear();
                        state.RollCloisterOperCards();
                    }

                    runSeq = ++state.CloisterRunCounter;
                    weekKey = state.WeekKey;
                }

                // 严格对齐 PVF myresdimensioncloister.etc + legionsystem.etc (10338472 / 10338477..10338493)
                uint hazyCount = tier.TierIndex switch { >= 2 => 48u, 1 => 54u, _ => 60u };
                uint radiantCount = tier.TierIndex switch { >= 2 => 12u, 1 => 6u, _ => 0u };
                uint berylCount = tier.TierIndex switch { >= 3 => 116u, 2 => 67u, 1 => 50u, _ => 33u };
                string cloisterRunToken = settleKey != Guid.Empty ? settleKey.ToString("N") : runSeq.ToString();

                var basicLists = new List<Client110LegionRewardItem>?[4];
                var operLists = new List<Client110LegionRewardItem>?[4];
                byte[] noRewardFlags = [1, 1, 1, 1];
                bool[] goldCardFlags = new bool[4];

                foreach (var member in scope.OnlineMembers)
                {
                    int slot = Math.Clamp((int)member.Slot, 0, 3);
                    bool alreadyClaimedPhase;
                    if (ReferenceEquals(member.OwnState, state))
                        alreadyClaimedPhase = authAlreadyClaimedPhase;
                    else
                        lock (member.OwnState.SyncRoot)
                            alreadyClaimedPhase = member.OwnState.CloisterPhaseRewardUsed[clearedPhase] != 0;
                    if (runtime.EnforceWeeklyQuotas && alreadyClaimedPhase)
                        continue;
                    noRewardFlags[slot] = 0;

                    string memberSeed = $"cloister:{weekKey}:{clearedPhase}:{runSeq}:{cloisterRunToken}:{member.Account.Account}:{member.Character.Id}";
                    var grantItems = ImmutableArray.CreateBuilder<(uint, uint)>();
                    ImmutableArray<LocalClient110OptionLevelRule?> rules = default;
                    if (runtime.ClearRewards is { } catalog)
                    {
                        int step = 0;
                        var cards = catalog.Draw(Client110ClearContent.Cloister, tier.TierIndex, member.Character.Job,
                            member.Character.Gameplay.Progression.GrowType, bound => DeterministicDraw(memberSeed, step++, bound));
                        (basicLists[slot], operLists[slot], goldCardFlags[slot]) = PrepareLegionCards(
                            cards, ItemCloisterValorTrace, runtime.ItemTemplates, grantItems, out rules);
                    }
                    else
                    {
                        var bonus = Client110LegionRewards.Draw(Client110WeeklyContent.DimensionCloister, tier.TierIndex,
                            DeterministicDraw($"{memberSeed}:bonus", 0, 10_000u));
                        var (basicEquips, additionalEquips) = RollLegionStageEquipments(
                            runtime.Catalog.EquipmentRewards, Client110WeeklyContent.DimensionCloister, tier.TierIndex, bonus, memberSeed);

                        var memberBasic = new List<Client110LegionRewardItem>();
                        var memberOper = new List<Client110LegionRewardItem>();


                        void AddBasic(uint id, uint cnt)
                        {
                            if (id == 0 || cnt == 0) return;
                            grantItems.Add((id, cnt));
                            memberBasic.Add(new(id, cnt));
                        }
                        void AddOper(uint id, uint cnt, ushort goldFlag = 0)
                        {
                            if (id == 0 || cnt == 0) return;
                            grantItems.Add((id, cnt));
                            memberOper.Add(new(id, cnt, Field0C: goldFlag));
                        }

                        // 基础材料写入 N2260 独立槽位 {0,1,6,10}（最多 4 项）；勇者光迹(一关一个)与高价值装备/晶体/贴膜写入 N2324
                        AddBasic(ItemCloisterHazyFragment, hazyCount);
                        if (radiantCount > 0)
                            AddBasic(ItemCloisterRadiantFragment, radiantCount);
                        AddBasic(ItemBeryl, berylCount);
                        AddBasic(ItemFlawlessCore, 200u);

                        AddOper(ItemCloisterValorTrace, 1u);
                        bool gotGoldItem = false;
                        if (bonus.Cubes != 0)
                        {
                            AddOper(ItemWarpedCube, bonus.Cubes, goldFlag: 1);
                            gotGoldItem = true;
                        }
                        foreach (uint equipId in basicEquips)
                        {
                            AddOper(equipId, 1u, goldFlag: 1);
                            gotGoldItem = true;
                        }
                        foreach (uint equipId in additionalEquips)
                        {
                            AddOper(equipId, 1u, goldFlag: 1);
                            gotGoldItem = true;
                        }
                        goldCardFlags[slot] = gotGoldItem;

                        basicLists[slot] = memberBasic;
                        operLists[slot] = memberOper;
                    }

                    // Q21099 ([大魔法师的次元回廊] 落星字体)：超越记忆通关时按对应领主发放落星字体任务道具
                    if (tier.IsTranscendence && member.Character.Gameplay.Quests.Active.ContainsKey(21099))
                    {
                        uint starFontItemId = dungeonId switch
                        {
                            100003180u => 10338758u, // 太初之惧·摩罗斯
                            100003185u => 10338759u, // 门之主人·卡隆
                            100003190u => 10338760u, // 黑暗之眼根源
                            100003195u => 10338761u, // 隐藏露滴者
                            100003200u => 10338762u, // 光之女
                            _ => 0u
                        };
                        if (starFontItemId != 0)
                        {
                            grantItems.Add((starFontItemId, 1u));
                            if (!rules.IsDefault)
                                rules = rules.Add(null);
                        }
                    }

                    lock (member.OwnState.SyncRoot)
                    {
                        member.OwnState.CloisterPhaseRewardUsed[clearedPhase] = 1;
                        member.OwnState.PendingRewards.Enqueue(new Client110LegionRewardGrant(
                            DeliveryKey: $"cloister:{weekKey}:{clearedPhase}:{cloisterRunToken}:{member.Account.Account}:{member.Character.Id}",
                            ContentCode: "dimension_cloister",
                            MailSender: "大魔法师的次元回廊",
                            MailTitle: tier.IsTranscendence ? "次元回廊超越难度通关奖励" : "次元回廊通关奖励",
                            MailBody: $"已完成大魔法师的次元回廊阶段 {clearedPhase + 1}（{tier.Name}），请查收奖励。",
                            Items: grantItems.ToImmutable()) { FlipRules = rules });
                    }
                }

                FinalizeLegionPopupMatrices(
                    basicLists,
                    operLists,
                    extraHasSeparatorHeader: false,
                    goldCardFlags,
                    out var basicMatrix,
                    out var operMatrix,
                    out bool anyOper);

                byte[] n2260 = Client110LegionPreBakalPackets.Notice2260(basicMatrix, clearMs, noRewardFlags);
                byte[] n2324 = Client110LegionPreBakalPackets.Notice2324(anyOper, operMatrix, noRewardFlags);
                lock (state.SyncRoot)
                {
                    state.LastClearNoticeRunId = settleKey;
                    state.LastBasicRewardNotice = n2260;
                    state.LastAdditionalRewardNotice = null;
                    state.LastCloisterOperRewardNotice = n2324;
                }

                await BroadcastNoticesToPartyAsync(scope, context, sequence,
                [
                    (Client110LegionPreBakalPackets.LegionBasicClearRewardNoticeOpcode, n2260),
                    (Client110LegionPreBakalPackets.DimensionCloisterOperationRewardNoticeOpcode, n2324)
                ], token);
                await BroadcastLegionPanelsAsync(scope, context, sequence, runtime.Catalog.DimensionCloister.ChannelType, runtime, token);
                if (allThreeCleared)
                {
                    if (runtime.EnforceWeeklyQuotas)
                    {
                        foreach (var member in scope.OnlineMembers)
                            await runtime.PersistWeeklyUsageAsync(member.Account.Account, member.Character.Id,
                                Client110AdvancedDungeonWeeklyRules.CloisterBucketDungeonId, isRewardClear: true, token);
                    }
                    await NotifyContentClearedToPartyAsync(scope, sequence, runtime.Catalog.DimensionCloister.RewardDungeonId, settleKey, 40, token);
                }
                await context.RecordResultAsync("Client110CloisterCleared", $"dungeon={dungeonId}; phase={clearedPhase}; tier={tier.Code}; members={scope.OnlineMembers.Count}");
                return;
            }

            if (runtime.Catalog.DuskyIsland.IsDuskyDungeon(dungeonId))
            {
                Client110DuskyOperationTier tier;
                int clearedPhase;
                bool allThreeCleared;
                bool authAlreadyClaimedPhase;
                uint runSeq;
                long weekKey;

                lock (state.SyncRoot)
                {
                    if (state.LastSettledRunId == settleKey && settleKey != Guid.Empty)
                        return;
                    state.LastSettledRunId = settleKey;

                    clearedPhase = runtime.Catalog.DuskyIsland.TryGetBossByDungeon(dungeonId, out var boss)
                        ? boss.BossIndex
                        : Math.Clamp(state.DuskyPhaseIndex, 0, 2);

                    tier = runtime.Catalog.DuskyIsland.TryGetOperationTier(state.DuskySelectedOper, out var found)
                        ? found
                        : runtime.Catalog.DuskyIsland.OperationTiers[0];
                    authAlreadyClaimedPhase = state.DuskyPhaseRewardUsed[clearedPhase] != 0;
                    state.DuskyBossStates[clearedPhase] = 2;
                    state.DuskyPhaseRewardUsed[clearedPhase] = 1;
                    allThreeCleared = state.DuskyBossStates.All(s => s >= 2);
                    if (allThreeCleared)
                    {
                        state.DuskyState = LegionContentStateFinished;
                        state.DuskySubState = 0;
                        state.DuskyOperPromptArmed = false;
                        state.DuskyOperSelectDeadlineUnix = 0;
                        state.DuskyOperPromptDeliveredSessions.Clear();
                    }
                    else
                    {
                        state.DuskyPhaseIndex = Math.Min(2, clearedPhase + 1);
                        state.DuskyBossStates[state.DuskyPhaseIndex] = 1;
                        state.DuskyStageSelectedCards[state.DuskyPhaseIndex] = default;
                        state.DuskySelectedOper = -1;
                        state.DuskySelectedCardId = -1;
                        state.DuskyState = LegionContentStateWaitOperSelect;
                        state.DuskyOperPromptArmed = true;
                        state.DuskyOperSelectDeadlineUnix = 0;
                        state.DuskyOperPromptDeliveredSessions.Clear();
                        state.RollDuskyOperCards(state.DuskyPhaseIndex);
                    }

                    runSeq = ++state.DuskyRunCounter;
                    weekKey = state.WeekKey;
                }

                int rewardTier = Client110LegionRewards.DuskyRewardTier(tier.TierIndex, clearedPhase);
                bool finalLiberation = rewardTier == 3;
                uint settledAura = rewardTier switch { >= 3 => 29u, 2 => 35u, 1 => 37u, _ => 39u };
                uint floatingAura = rewardTier switch { >= 3 => 10u, 2 => 4u, 1 => 2u, _ => 0u };
                uint berylCount = rewardTier switch { >= 3 => 266u, 2 => 167u, 1 => 150u, _ => 134u };
                uint coreCount = rewardTier switch { >= 3 => 366u, 2 => 267u, 1 => 250u, _ => 234u };
                string duskyRunToken = settleKey != Guid.Empty ? settleKey.ToString("N") : runSeq.ToString();

                var basicLists = new List<Client110LegionRewardItem>?[4];
                var additionalLists = new List<Client110LegionRewardItem>?[4];
                byte[] noRewardFlags = [1, 1, 1, 1];
                bool[] goldCardFlags = new bool[4];

                foreach (var member in scope.OnlineMembers)
                {
                    int slot = Math.Clamp((int)member.Slot, 0, 3);
                    bool alreadyClaimedPhase;
                    if (ReferenceEquals(member.OwnState, state))
                        alreadyClaimedPhase = authAlreadyClaimedPhase;
                    else
                        lock (member.OwnState.SyncRoot)
                            alreadyClaimedPhase = member.OwnState.DuskyPhaseRewardUsed[clearedPhase] != 0;
                    if (runtime.EnforceWeeklyQuotas && alreadyClaimedPhase)
                        continue;
                    noRewardFlags[slot] = 0;

                    string memberSeed = $"dusky:{weekKey}:{clearedPhase}:{runSeq}:{duskyRunToken}:{member.Account.Account}:{member.Character.Id}";
                    var grantItems = ImmutableArray.CreateBuilder<(uint, uint)>();
                    ImmutableArray<LocalClient110OptionLevelRule?> rules = default;
                    if (runtime.ClearRewards is { } catalog)
                    {
                        int step = 0;
                        var cards = catalog.Draw(Client110ClearContent.Dusky, rewardTier, member.Character.Job,
                            member.Character.Gameplay.Progression.GrowType, bound => DeterministicDraw(memberSeed, step++, bound));
                        (basicLists[slot], additionalLists[slot], goldCardFlags[slot]) = PrepareLegionCards(
                            cards, runtime.Catalog.DuskyIsland.TotalRewardItemId, runtime.ItemTemplates, grantItems, out rules);
                    }
                    else
                    {
                        var bonus = Client110LegionRewards.Draw(Client110WeeklyContent.DuskyIsland, rewardTier,
                            DeterministicDraw($"{memberSeed}:bonus", 0, 10_000u));
                        var (basicEquips, additionalEquips) = RollLegionStageEquipments(
                            runtime.Catalog.EquipmentRewards, Client110WeeklyContent.DuskyIsland, rewardTier, bonus, memberSeed);

                        var memberBasic = new List<Client110LegionRewardItem>();
                        var memberAdditional = new List<Client110LegionRewardItem>();


                        void AddBasic(uint id, uint cnt)
                        {
                            if (id == 0 || cnt == 0) return;
                            grantItems.Add((id, cnt));
                            memberBasic.Add(new(id, cnt));
                        }
                        void AddAdditional(uint id, uint cnt, ushort goldFlag = 0)
                        {
                            if (id == 0 || cnt == 0) return;
                            grantItems.Add((id, cnt));
                            memberAdditional.Add(new(id, cnt, Field0C: goldFlag));
                        }

                        // 基础材料写入 N2260 独立槽位 {0,1,6,10}（按核心材料优先排序，若溢出则低价值材料让位给装备/贴膜/光迹，邮件仍 100% 全额发放）
                        AddBasic(ItemDuskySettledAura, settledAura);
                        if (floatingAura > 0) AddBasic(ItemDuskyFloatingAura, floatingAura);
                        AddBasic(ItemBeryl, berylCount);
                        AddBasic(ItemFlawlessCore, coreCount);
                        AddBasic(ItemDimFloatingStone, 10u);

                        // 勇者光迹一关一个（全通 3 关共 3 个）+ 装备/定制/贴膜/制胜者奖章放入 N2261 独立槽位
                        AddAdditional(runtime.Catalog.DuskyIsland.TotalRewardItemId, 1u);
                        bool gotGoldItem = false;
                        if (bonus.Cubes != 0)
                        {
                            AddAdditional(ItemWarpedCube, bonus.Cubes, goldFlag: 1);
                            gotGoldItem = true;
                        }
                        if (allThreeCleared && finalLiberation)
                        {
                            AddAdditional(ItemDuskyVictorMedal, 1u, goldFlag: 1);
                            gotGoldItem = true;
                        }
                        foreach (uint equipId in basicEquips)
                        {
                            bool isHighValue = runtime.Catalog.EquipmentRewards.CustomEpics.Contains(equipId)
                                || finalLiberation;
                            AddAdditional(equipId, 1u, goldFlag: isHighValue ? (ushort)1 : (ushort)0);
                            if (isHighValue)
                                gotGoldItem = true;
                        }
                        foreach (uint equipId in additionalEquips)
                        {
                            AddAdditional(equipId, 1u, goldFlag: 1);
                            gotGoldItem = true;
                        }
                        goldCardFlags[slot] = gotGoldItem;

                        basicLists[slot] = memberBasic;
                        additionalLists[slot] = memberAdditional;
                    }

                    // Q22481 ([幽暗岛] 五行残片)：因果毁灭难度通关最终关 (100003433) 发放流动的五行残片
                    if (tier.IsLiberation && dungeonId == 100003433u && member.Character.Gameplay.Quests.Active.ContainsKey(22481))
                    {
                        grantItems.Add((10350713u, 1u));
                        if (!rules.IsDefault)
                            rules = rules.Add(null);
                    }

                    lock (member.OwnState.SyncRoot)
                    {
                        member.OwnState.DuskyPhaseRewardUsed[clearedPhase] = 1;
                        member.OwnState.PendingRewards.Enqueue(new Client110LegionRewardGrant(
                            DeliveryKey: $"dusky:{weekKey}:{clearedPhase}:{duskyRunToken}:{member.Account.Account}:{member.Character.Id}",
                            ContentCode: "dusky_island",
                            MailSender: "幽暗岛",
                            MailTitle: tier.IsLiberation ? "幽暗岛因果毁灭通关奖励" : "幽暗岛作战通关奖励",
                            MailBody: $"已完成幽暗岛阶段 {clearedPhase + 1}（{tier.Name}），请查收奖励。",
                            Items: grantItems.ToImmutable()) { FlipRules = rules });
                    }
                }

                FinalizeLegionPopupMatrices(
                    basicLists,
                    additionalLists,
                    extraHasSeparatorHeader: true,
                    goldCardFlags,
                    out var basicMatrix,
                    out var additionalMatrix,
                    out bool anyAdditional);

                byte[] n2260 = Client110LegionPreBakalPackets.Notice2260(basicMatrix, clearMs, noRewardFlags);
                byte[] n2261 = Client110LegionPreBakalPackets.Notice2261(anyAdditional, additionalMatrix, noRewardFlags);
                lock (state.SyncRoot)
                {
                    state.LastClearNoticeRunId = settleKey;
                    state.LastBasicRewardNotice = n2260;
                    state.LastAdditionalRewardNotice = n2261;
                    state.LastCloisterOperRewardNotice = null;
                }

                await BroadcastNoticesToPartyAsync(scope, context, sequence,
                [
                    (Client110LegionPreBakalPackets.LegionBasicClearRewardNoticeOpcode, n2260),
                    (Client110LegionPreBakalPackets.LegionAdditionalClearRewardNoticeOpcode, n2261)
                ], token);
                await BroadcastLegionPanelsAsync(scope, context, sequence, runtime.Catalog.DuskyIsland.ChannelType, runtime, token);
                if (allThreeCleared)
                {
                    if (runtime.EnforceWeeklyQuotas)
                    {
                        foreach (var member in scope.OnlineMembers)
                            await runtime.PersistWeeklyUsageAsync(member.Account.Account, member.Character.Id,
                                Client110AdvancedDungeonWeeklyRules.DuskyIslandBucketDungeonId, isRewardClear: true, token);
                    }
                    await CreditDumplingPartyAsync(scope, settleKey, 40, token);
                }
                if (allThreeCleared && runtime.OpenEventIds.Contains(Client110DuskyEvent.Id))
                {
                    foreach (var member in scope.OnlineMembers)
                    {
                        if (!member.Context.Session.Snapshot.Active) continue;
                        var credit = new Dusky2666Clear(member.Account.OwnerGuid, member.Account.Epoch,
                            member.Character.Id, tier.IsLiberation, scope.OnlineMembers.Count);
                        var result = await member.Context.Session.SubmitAsync(credit, token);
                        if (result.Outcome is Dusky2666Result { Account.Selected: {} saved })
                            await Client110FestivalItemsModule.SendNoticeAsync(member.Context, 2339, sequence,
                                Client110DuskyEventModule.Notice(saved.Gameplay.Dusky2666), token);
                    }
                }
                await context.RecordResultAsync("Client110DuskyCleared", $"dungeon={dungeonId}; phase={clearedPhase}; allCleared={allThreeCleared}; tier={tier.Code}; members={scope.OnlineMembers.Count}");
                return;
            }

            if (dungeonId == runtime.Catalog.PreBakal.DungeonId)
            {
                bool grantClearReward = false;
                uint clearSec = (uint)Math.Max(1ul, clearMs / 1000ul);
                uint runSeq;
                long weekKey;

                lock (state.SyncRoot)
                {
                    if (state.LastSettledRunId == settleKey && settleKey != Guid.Empty)
                        return;
                    state.LastSettledRunId = settleKey;

                    // 标记三龙全部击杀并清除三龙域（byte[0]=1），地域能量归零，进入胜利演出态 (state=3, subState=1)
                    state.SyncPreBakalProgressFromRun(run, runtime.Catalog.PreBakal);
                    for (int i = 0; i < 3; i++)
                    {
                        state.PreBakalDragonStates[i] = 2;
                        state.PreBakalDragonHp[i] = 0;
                        state.PreBakalLocalGauges[i] = 0;
                        state.MarkPreBakalDragonZoneCleared(i);
                    }

                    state.PreBakalState = PreBakalStateCleared;
                    state.PreBakalSubState = PreBakalSubStateVictory;
                    runSeq = ++state.PreBakalRunCounter;
                    weekKey = state.WeekKey;

                    if (state.CountPreBakalDragonsKilled() >= runtime.Catalog.PreBakal.MinimumDragonKillsForReward
                        && !state.PreBakalClearRewardSent)
                    {
                        state.PreBakalClearRewardSent = true;
                        grantClearReward = true;
                    }
                }

                byte[]? n2292 = null;
                if (grantClearReward)
                {
                    string preBakalRunToken = settleKey != Guid.Empty ? settleKey.ToString("N") : runSeq.ToString();
                    var memberRewards = new List<Client110PreBakalMemberReward>(scope.OnlineMembers.Count);

                    foreach (var member in scope.OnlineMembers)
                    {
                        string memberKey = BuildPreBakalMemberKey(member.Account, member.Character);
                        int memberDragonKills;
                        lock (state.SyncRoot)
                        {
                            memberDragonKills = state.PreBakalMemberDragonKills.GetValueOrDefault(memberKey);
                        }

                        bool alreadyClaimedWeekly;
                        lock (member.OwnState.SyncRoot)
                        {
                            alreadyClaimedWeekly = member.OwnState.PreBakalWeeklyRewardClaimed;
                        }

                        // 独立周次数限制（EnforceWeeklyQuotas）拦截重复领奖；国服严格门禁（StrictGates）额外校验个人击杀 >= 2 条龙
                        bool ineligible = (runtime.EnforceWeeklyQuotas && alreadyClaimedWeekly)
                            || (runtime.StrictGates
                                && state.PreBakalMemberDragonKills.Count > 0
                                && memberDragonKills < runtime.Catalog.PreBakal.MinimumDragonKillsForReward);

                        if (ineligible)
                        {
                            memberRewards.Add(new Client110PreBakalMemberReward(
                                MemberSlotIndex: member.Slot,
                                NoRewardFlag: 1,
                                Categories: [null, null, null, null, null, null]));
                            continue;
                        }

                        string memberSeed = $"prebakal:{weekKey}:{runSeq}:{preBakalRunToken}:{member.Account.Account}:{member.Character.Id}";
                        var grantItems = ImmutableArray.CreateBuilder<(uint, uint)>();
                        ImmutableArray<LocalClient110OptionLevelRule?> rules = default;
                        if (runtime.ClearRewards is { } catalog)
                        {
                            int step = 0;
                            var cards = catalog.Draw(Client110ClearContent.PreBakal, 0, member.Character.Job,
                                member.Character.Gameplay.Progression.GrowType, bound => DeterministicDraw(memberSeed, step++, bound));
                            grantItems.AddRange(cards.Select(c => (c.Id, (uint)c.Count)));
                            rules = cards.Select(c => c.Rule).ToImmutableArray();
                        }
                        else
                        {
                            var preBakalEquips = RollPreBakalEquipments(runtime.Catalog.EquipmentRewards, memberSeed);

                            grantItems.Add((runtime.Catalog.PreBakal.ClearRewardBoxItemId, 88u));      // 爆龙王印章 x88 (约巴卡尔普通一半)
                            grantItems.Add((ItemBurningBakalSeal, 14u));                               // 燃烧的爆龙王印章 x14
                            grantItems.Add((runtime.Catalog.PreBakal.ClearRewardMaterialItemId, 33u)); // 龙之业火 x33
                            grantItems.Add((ItemBeryl, 100u));                                         // 金绿柱石 x100
                            foreach (uint equipId in preBakalEquips)
                                grantItems.Add((equipId, 1u));
                        }

                        lock (member.OwnState.SyncRoot)
                        {
                            member.OwnState.PreBakalWeeklyRewardClaimed = true;
                            member.OwnState.PendingRewards.Enqueue(new Client110LegionRewardGrant(
                                DeliveryKey: $"prebakal:{weekKey}:{preBakalRunToken}:{member.Account.Account}:{member.Character.Id}",
                                ContentCode: "pre_bakal",
                                MailSender: "机械崛起：开战",
                                MailTitle: "机械崛起：开战通关奖励",
                                MailBody: "已成功讨伐三龙并完成机械崛起：开战，请查收通关奖励。",
                                Items: grantItems.ToImmutable()) { FlipRules = rules });
                        }
                        if (runtime.EnforceWeeklyQuotas)
                            await runtime.PersistWeeklyUsageAsync(member.Account.Account, member.Character.Id,
                                Client110AdvancedDungeonWeeklyRules.PreBakalBucketDungeonId, isRewardClear: true, token);

                        var display = grantItems.Select(i => new Client110PreBakalRewardItem(i.Item1, i.Item2)).ToArray();
                        memberRewards.Add(new Client110PreBakalMemberReward(
                            MemberSlotIndex: member.Slot,
                            NoRewardFlag: 0,
                            Categories: [display.Take(4).ToArray(), display.Skip(4).ToArray(), null, null, null, null]));
                    }

                    n2292 = Client110LegionPreBakalPackets.Notice2292(clearSec, memberRewards);
                    lock (state.SyncRoot)
                    {
                        state.LastClearNoticeRunId = settleKey;
                        state.LastBasicRewardNotice = null;
                        state.LastAdditionalRewardNotice = null;
                        state.LastCloisterOperRewardNotice = null;
                        state.LastPreBakalRewardNotice = n2292;
                    }
                }

                await BroadcastPreBakalPanelsAsync(scope, context, sequence, runtime, token, includeCounts: true, clearRewardN2292: n2292);
                await NotifyContentClearedToPartyAsync(scope, sequence, runtime.Catalog.PreBakal.DungeonId, settleKey, 60, token);
                await context.RecordResultAsync("Client110PreBakalCleared", $"clearSec={clearSec}; rewarded={grantClearReward}; members={scope.OnlineMembers.Count}");
            }
        }

        private async ValueTask CreditDumplingPartyAsync(LegionPartyScope scope, Guid runId, int count, CancellationToken token)
        {
            if (runtime.Dumplings is not {} store || runId == Guid.Empty) return;
            foreach (var member in scope.OnlineMembers)
            {
                if (!member.Context.Session.Snapshot.Active) continue;
                try
                {
                    await store.CreditCompletionAsync(member.Account, $"managed:{runId:N}", count, token);
                }
                catch (Exception ex) when (ex is LocalEntryLeaseException or LocalEntryPersistenceException)
                {
                    await member.Context.RecordResultAsync("DumplingCreditDeferred", ex.GetType().Name);
                }
            }
        }

        private async ValueTask NotifyContentClearedToPartyAsync(
            LegionPartyScope scope,
            ushort sequence,
            uint clearedDungeonId, Guid runId, int count,
            CancellationToken token)
        {
            await CreditDumplingPartyAsync(scope, runId, count, token);
            var callback = runtime.OnContentCleared;
            if (callback is null || clearedDungeonId == 0u)
                return;

            foreach (var member in scope.OnlineMembers)
            {
                if (!member.Context.Session.Snapshot.Active)
                    continue;
                try
                {
                    await callback(member.Context, sequence, clearedDungeonId, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // 单成员活动进度同步失败绝不能阻断军团/开战主结算流程
                }
            }
        }

        private static (List<Client110LegionRewardItem>, List<Client110LegionRewardItem>, bool) PrepareLegionCards(
            Client110FlipItem[] cards, uint traceId, ILocalItemTemplates? templates,
            ImmutableArray<(uint, uint)>.Builder grantItems, out ImmutableArray<LocalClient110OptionLevelRule?> rules)
        {
            cards = EnsureLegionValorTrace(cards, traceId);
            grantItems.AddRange(cards.Select(c => (c.Id, (uint)c.Count)));
            rules = cards.Select(c => c.Rule).ToImmutableArray();

            // 仅展示时合并材料。光迹固定在额外区首槽，避免普通关卡被分到基础区或奖励较多时被截掉。
            uint traces = checked((uint)cards.Where(c => c.Id == traceId).Sum(c => (long)c.Count));
            var visible = cards.Where(c => c.Id != traceId).GroupBy(c => c.Id).SelectMany(group =>
                templates?.Get(group.Key) is { Kind: LocalItemKind.Stackable }
                    ? new[] { new Client110LegionRewardItem(group.Key, checked((uint)group.Sum(c => (long)c.Count))) }
                    : group.Select(c => new Client110LegionRewardItem(c.Id, c.Count, Field0C: c.Gold))).ToList();
            bool gold = cards.Any(c => c.Gold != 0);
            int split = Math.Clamp(visible.Count - (gold ? 1 : 0), 0, 4);
            return (visible.Take(split).ToList(), [new(traceId, traces), .. visible.Skip(split)], gold);
        }

        private static void FinalizeLegionPopupMatrices(
            List<Client110LegionRewardItem>?[] basicLists,
            List<Client110LegionRewardItem>?[] extraLists,
            bool extraHasSeparatorHeader,
            ReadOnlySpan<bool> goldCardFlags,
            out IReadOnlyList<Client110LegionRewardItem>?[] basicMatrix,
            out IReadOnlyList<Client110LegionRewardItem>?[] extraMatrix,
            out bool hasAnyExtra)
        {
            hasAnyExtra = false;
            for (int s = 0; s < 4; s++)
            {
                if (extraLists[s] is { Count: > 0 })
                {
                    hasAnyExtra = true;
                    break;
                }
            }

            basicMatrix = new IReadOnlyList<Client110LegionRewardItem>?[4];
            extraMatrix = new IReadOnlyList<Client110LegionRewardItem>?[4];
            int[] independentSlots = Client110LegionPreBakalPackets.BasicIndependentSlotIndices; // {0, 1, 6, 10}
            int maxExtraSlots = extraHasSeparatorHeader ? 10 : 5;

            for (int s = 0; s < 4; s++)
            {
                var b = basicLists[s];
                var e = extraLists[s];
                if (b is null && e is null)
                    continue;

                b ??= [];
                e ??= [];
                // DNF.exe 0x1411c2be2 / 0x1411b9eef / 0x1411bdc60 / 0x1411badab 实证：
                // 1) N2260 仅槽位 {0, 1, 6, 10} 为独立展示槽；槽位 {2..5, 7..9} 会被客户端合并覆盖为 1 个加成槽并错乱累加数量；
                //    严禁写入合并槽后，N2260 精确产出 B (<=4) 个元素，不再产生多余的合并项。
                // 2) N2261 (伊斯/幽暗岛) 在 hasAnyExtra==true 时会额外插入 1 个分隔头 (flag=1)，故安全总展示上限为 B + 1 + E <= 7 (即 B + E <= 6)；
                //    N2324 (次元回廊) 不插分隔头，安全总展示上限为 B + E <= 7 (且 E <= 5)。
                // 3) 优先保留全部额外区高价值奖励（光迹/史诗/定制/贴膜/晶体/奖章），剩余名额全给基础材料；邮件 grantItems 始终 100% 全额发放。
                // 4) 金牌特效 (0x1411bdae0) 由 N2261/N2324 条目的 Field0C != 0 触发，且 0x1411badb5 循环覆写，故金牌时确保最后一项额外奖励 Field0C=1。
                int maxTotalItems = hasAnyExtra && extraHasSeparatorHeader ? 6 : 7;
                if (!hasAnyExtra)
                {
                    if (b.Count > independentSlots.Length)
                        b.RemoveRange(independentSlots.Length, b.Count - independentSlots.Length);
                    e.Clear();
                }
                else
                {
                    int extraCap = Math.Min(maxExtraSlots, maxTotalItems - 1);
                    if (e.Count > extraCap)
                    {
                        // 优先保留尾部高价值装备/贴膜/奖章，必要时保留第 0 项光迹 + 尾部高价值项
                        var kept = new List<Client110LegionRewardItem>(extraCap);
                        kept.Add(e[0]);
                        int tailCount = extraCap - 1;
                        kept.AddRange(e.GetRange(e.Count - tailCount, tailCount));
                        e = kept;
                    }

                    int basicCap = Math.Clamp(maxTotalItems - e.Count, 1, independentSlots.Length);
                    if (b.Count > basicCap)
                        b.RemoveRange(basicCap, b.Count - basicCap);

                    bool isGold = s < goldCardFlags.Length && goldCardFlags[s];
                    if (isGold && e.Count > 0)
                    {
                        // 保证最后一项可见额外奖励带 Field0C=1，避免被 0x1411badb5 后续项覆写回 0
                        e[^1] = e[^1] with { Field0C = 1 };
                    }
                }

                // 精确映射到 N2260 的 11 槽数组，仅填独立槽位 {0, 1, 6, 10}
                var sparseBasic = new Client110LegionRewardItem[11];
                for (int i = 0; i < sparseBasic.Length; i++)
                    sparseBasic[i] = Client110LegionRewardItem.Empty;
                for (int i = 0; i < b.Count && i < independentSlots.Length; i++)
                    sparseBasic[independentSlots[i]] = b[i];

                basicMatrix[s] = sparseBasic;
                extraMatrix[s] = e.ToArray();
            }
        }
    }
}
