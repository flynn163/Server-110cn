using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110AdvancedDungeonModule
{
    /// <summary>
    /// 贵族机要：暮色 PVF 词条等级规则（randomoptiondropvalue.etc gid=27）：
    /// - 普通(0): c0 33~43（强化券 c3 保底 38）；
    /// - 冒险(1): c1 43~57（强化券 c4 保底 48）；
    /// - 勇士(2): c2 55~70（强化券 c5 保底 60）。
    /// </summary>
    public static LocalClient110OptionLevelRule ResolveNoblesseSemiOptionLevelRule(int difficulty, bool usedEnhancedTicket = false)
    {
        int diff = Math.Clamp(difficulty, 0, 2);
        return new LocalClient110OptionLevelRule(27, 4, usedEnhancedTicket ? 3 + diff : diff);
    }

    /// <summary>
    /// 按 110CN 真实 PVF 结算包 10339730/10339733/10339736 & 10339732/10339735/10339738 [booster info]
    /// 构建「贵族机要：暮色」分难度通关奖励（黑暗之眼储能器 ×10、金绿柱石、风暴逆鳞普通入场券、概率卡片，
    /// 以及强化入场券额外高词条 105 史诗 / 博尔特脚本自毁史诗补偿）。
    /// </summary>
    public static ImmutableArray<(uint ItemId, uint Count, bool UseEnhancedOptionRule)> BuildNoblesseSemiClearRewards(
        int difficulty,
        string seedKey,
        bool usedEnhancedTicket = false,
        bool compensateVoltEpic = false,
        Client110LegionEquipmentRewardPool? equipmentPool = null)
    {
        int diff = Math.Clamp(difficulty, 0, 2);
        int step = 0;
        var items = ImmutableArray.CreateBuilder<(uint ItemId, uint Count, bool UseEnhancedOptionRule)>(7);

        // 1. 黑暗之眼储能器 (10333178) & 高效黑暗之眼储能器 (10333179)（PVF 原版权重 ×10 倍率）：
        //    普通: 1(30%)/2(70%)；冒险: 2(90%)/3(10%)；勇士: 2(20%)/3(80%)
        uint baseDarkEye = diff switch
        {
            0 => RollSemiWeighted(seedKey, ref step, [(3000u, 1u), (7000u, 2u)]),
            1 => RollSemiWeighted(seedKey, ref step, [(9000u, 2u), (1000u, 3u)]),
            _ => RollSemiWeighted(seedKey, ref step, [(2000u, 2u), (8000u, 3u)])
        };
        uint effDarkEye = diff switch
        {
            0 => RollSemiWeighted(seedKey, ref step, [(3000u, 1u), (7000u, 2u)]),
            1 => RollSemiWeighted(seedKey, ref step, [(9000u, 2u), (1000u, 3u)]),
            _ => RollSemiWeighted(seedKey, ref step, [(2000u, 2u), (8000u, 3u)])
        };
        items.Add((Client110NoblesseCodeModule.DarkEyeBatteryItemId, baseDarkEye * Client110NoblesseCodeModule.DarkEyeBatteryMultiplier, false));
        items.Add((Client110NoblesseCodeModule.EfficientDarkEyeBatteryItemId, effDarkEye * Client110NoblesseCodeModule.DarkEyeBatteryMultiplier, false));

        // 2. 风暴逆鳞 (普通) 入场券 (10348586) × 1
        items.Add((Client110NoblesseCodeModule.StormWrathNormalTicketItemId, 1u, false));

        // 3. 金绿柱石 (10327283)（严格对齐 10339732/10339735/10339738 PVF 权重）
        uint berylCount = diff switch
        {
            0 => RollSemiWeighted(seedKey, ref step, [(90361u, 50u), (6024u, 500u), (3614u, 1250u)]),
            1 => RollSemiWeighted(seedKey, ref step, [(60241u, 50u), (30120u, 100u), (5120u, 500u), (3313u, 1250u), (1205u, 2500u)]),
            _ => RollSemiWeighted(seedKey, ref step, [(60241u, 50u), (18072u, 100u), (12048u, 150u), (4819u, 500u), (3012u, 1250u), (1205u, 2500u), (602u, 5000u)])
        };
        items.Add((Client110NoblesseCodeModule.GoldenBerylItemId, berylCount, false));

        // 4. 贵族机要怪物卡片概率（15% 神器卡 / 3% 传说卡破坏之王后）
        uint cardRoll = DeterministicSemiDraw(seedKey, step++, 10_000u);
        if (cardRoll < 300u)
            items.Add((Client110NoblesseCodeModule.NoblesseLegendCardItemId, 1u, false));
        else if (cardRoll < 1800u)
            items.Add((Client110NoblesseCodeModule.NoblesseRareCardItemIds[(int)DeterministicSemiDraw(seedKey, step++, (uint)Client110NoblesseCodeModule.NoblesseRareCardItemIds.Length)], 1u, false));

        // 5. 消耗「强化之贵族机要 : 暮色」入场券：额外必得 1 件高词条 105 史诗/自定义史诗
        if (usedEnhancedTicket)
        {
            uint enhancedEpic = Client110NoblesseCodeModule.RollNoblesseBoardEpicItemId(
                diff, Client110NoblesseCodeModule.FinalBossDungeonId, $"{seedKey}:enhanced", preferCustom: true, equipmentPool);
            items.Add((enhancedEpic, 1u, true));
        }

        // 6. 若博尔特MX-3 (map 100008790) 走脚本自毁零地面掉落路径：按暮色领主爆率补偿 1 次 105 史诗 Roll
        if (compensateVoltEpic)
        {
            uint voltChance = diff switch { 0 => 3500u, 1 => 4500u, _ => 5500u };
            if (DeterministicSemiDraw(seedKey, step++, 10_000u) < voltChance)
            {
                uint voltEpic = Client110NoblesseCodeModule.RollNoblesseBoardEpicItemId(
                    diff, 400001974u, $"{seedKey}:volt", preferCustom: false, equipmentPool);
                items.Add((voltEpic, 1u, false));
            }
        }

        return items.ToImmutable();
    }

    private static byte[] BuildNoblesseSemiInfo(CharacterState state, int? stateOverride, uint now, uint? remainTimeOverride = null, uint subStateOverride = 0u)
    {
        int effectiveState = stateOverride ?? state.NoblesseSemiState;
        uint elapsed = 0u;
        uint remain = 0u;
        uint deadline = 0u;
        // DNF.exe 0x140e5652f..0x140e5655e 实证：
        // N2325[+0x10] 是「恢复时间」惩罚截止 Unix 时间戳，若 != 0 且 state==2 会触发恢复惩罚计时器并禁止进图；正常作战必须为 0！
        if (remainTimeOverride is { } overrideRemain)
        {
            remain = overrideRemain;
            elapsed = 0u;
        }
        else if (effectiveState is 1 or 2)
        {
            if (state.NoblesseSemiStartedAtUnix > 0 && effectiveState == 2)
            {
                elapsed = now >= state.NoblesseSemiStartedAtUnix ? now - state.NoblesseSemiStartedAtUnix : 0u;
                remain = elapsed >= 1800u ? 0u : 1800u - elapsed;
            }
            else
            {
                remain = 1800u;
                elapsed = 0u;
            }
        }

        return Client110AdvancedDungeonPackets.N2325NoblesseSemiInfo(
            state: effectiveState,
            subState: subStateOverride,
            elapsedOrRemainSec: remain,
            extraParam: elapsed,
            enterDeadlineTs: deadline,
            gridNodes: state.NoblesseSemiNodes.ToArray());
    }

    private static async ValueTask CommitNoblesseSemiClearRewardsAsync(
        MeisterScope scope,
        RouteContext senderContext,
        ushort sequence,
        RuntimeState runtime,
        uint now,
        CancellationToken token)
    {
        var semiState = scope.State;
        lock (semiState.SyncRoot)
        {
            if (semiState.NoblesseSemiRewardGranted)
                return;
            semiState.NoblesseSemiRewardGranted = true;
        }
        // 贵族机要：暮色 (100003315) 通关奖励已统一并入官方 4 选 1 真实翻牌 (Client110AdvancedClearCardPlanner / N35 + C71)，
        // 此处仅推进幂等标记并刷新周次统计，杜绝与翻牌重复双发。
        await RecordWeeklyUsageAndRefreshAsync(scope, senderContext, sequence, runtime, NoblesseSemiDungeonId, isRewardClear: true, token);
    }

    private static async ValueTask HandleNoblesseSemiExitAsync(
        MeisterScope scope,
        RouteContext context,
        ushort sequence,
        bool wasCleared,
        RuntimeState runtime,
        uint now,
        CancellationToken token)
    {
        var semiState = scope.State;
        if (wasCleared)
            await CommitNoblesseSemiClearRewardsAsync(scope, context, sequence, runtime, now, token);

        byte[]? info = null;
        lock (semiState.SyncRoot)
        {
            bool alreadyClearedEnded = wasCleared
                && semiState.NoblesseSemiState == SemiRaidEndState
                && semiState.Active == ActiveKind.None;
            semiState.NoblesseSemiEnteredDungeon = false;
            semiState.Active = ActiveKind.None;
            if (wasCleared)
            {
                semiState.NoblesseSemiState = SemiRaidEndState;
                for (int i = 0; i < semiState.NoblesseSemiNodes.Count; i++)
                    semiState.NoblesseSemiNodes[i] = semiState.NoblesseSemiNodes[i] with { Cleared = 1 };
                if (!alreadyClearedEnded)
                    info = BuildNoblesseSemiInfo(semiState, stateOverride: SemiRaidEndState, now, subStateOverride: SemiRaidClearSubState);
            }
            else
            {
                semiState.NoblesseSemiState = SemiRaidEndState;
                info = BuildNoblesseSemiInfo(semiState, stateOverride: SemiRaidEndState, now, subStateOverride: SemiRaidAbortSubState);
            }
        }

        if (info is not null)
        {
            await BroadcastNoticesAsync(scope, context, sequence,
                [(Client110AdvancedDungeonPackets.NoblesseSemiInfoNoticeOpcode, info)], token);
        }
    }

    private static async ValueTask FlushPendingNoblesseSemiRewardsAsync(
        RouteContext context,
        ushort sequence,
        CharacterState state,
        RuntimeState runtime,
        CancellationToken token)
    {
        if (runtime.ItemTemplates is not { } templates)
            return;

        List<NoblesseSemiPendingReward>? batch = null;
        lock (state.SyncRoot)
        {
            if (state.PendingNoblesseSemiRewards.Count == 0 || !IsTownOrSpecialLobbyReadyForMail(context))
                return;
            batch = new List<NoblesseSemiPendingReward>(state.PendingNoblesseSemiRewards.Count);
            while (state.PendingNoblesseSemiRewards.Count > 0)
                batch.Add(state.PendingNoblesseSemiRewards.Dequeue());
        }

        foreach (var reward in batch)
        {
            bool delivered = false;
            try
            {
                var ids = reward.Items.Where(i => i.ItemId != 0 && i.Count != 0).Select(i => i.ItemId).Distinct().ToArray();
                if (ids.Length > 0 && runtime.PrepareItems is { } prepare)
                {
                    lock (runtime.PrepareLock)
                        prepare(ids);
                }

                var now = runtime.Clock();
                var attachments = ImmutableArray.CreateBuilder<LocalAssetGrant>();
                int eqIdx = 0;
                foreach (var (itemId, count, useEnhancedRule) in reward.Items)
                {
                    if (itemId == 0 || count == 0 || templates.Get(itemId) is not { } tpl)
                        continue;
                    if (tpl.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment)
                    {
                        var optRule = ResolveNoblesseSemiOptionLevelRule(reward.Difficulty, useEnhancedRule);
                        int localIdx = eqIdx++;
                        uint qSeed = DeterministicSemiDraw($"{reward.DeliveryKey}:q:{localIdx}", 0, 999_999_998u) + 1u;
                        ulong OptRoll(ulong bound)
                            => bound <= 1 ? 0 : DeterministicSemiDraw($"{reward.DeliveryKey}:opt:{localIdx}", 0, (uint)Math.Min(bound, uint.MaxValue)) % bound;
                        attachments.Add(Client110LegionPreBakalModule.BuildDirectRewardGrant(
                            tpl, 1u, now, qSeed, optRule, random: OptRoll));
                    }
                    else
                    {
                        uint stackLimit = Math.Max(1u, tpl.StackLimit);
                        uint remaining = count;
                        while (remaining > 0)
                        {
                            uint take = Math.Min(remaining, stackLimit);
                            attachments.Add(Client110LegionPreBakalModule.BuildDirectRewardGrant(tpl, take, now, optionLevelRule: null));
                            remaining -= take;
                        }
                    }
                }

                if (attachments.Count > 0)
                {
                    string diffLabel = reward.Difficulty switch { 0 => "普通", 1 => "冒险", _ => "勇士" };
                    var priorAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                    var draft = new LocalSystemMailDraft(
                        "贵族机要：暮色",
                        $"贵族机要：暮色({diffLabel})通关奖励",
                        $"恭喜通关贵族机要：暮色（击破领主：{reward.ClearedLordCount}/4），请查收通关结算奖励。",
                        Gold: 0,
                        attachments.ToImmutable());
                    uint createdUnix = checked((uint)Math.Clamp(now.ToUnixTimeSeconds(), 1, uint.MaxValue));
                    var res = await context.Session.SubmitAsync(
                        new LocalSystemMailCommand(reward.DeliveryKey, draft, createdUnix, PreferDirectBag: true),
                        token);
                    if (res.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.MailDelivered } deliveredOutcome)
                    {
                        await Client110LegionPreBakalModule.ProjectDirectRewardDeliveryAsync(context, sequence, priorAssets, deliveredOutcome, token);
                        delivered = true;
                    }
                }
                else
                {
                    delivered = true;
                }
            }
            catch (Exception)
            {
                delivered = false;
            }

            if (!delivered)
            {
                lock (state.SyncRoot)
                    state.PendingNoblesseSemiRewards.Enqueue(reward);
            }
        }
    }
}
