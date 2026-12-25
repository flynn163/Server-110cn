using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110AdvancedDungeonModule
{
    public const ushort UnknownForestChannelId = 87;
    public const ushort UnknownForestTownId = 183;
    public const uint UnknownForestNormalDungeonId = 100003392u;
    public const uint UnknownForestEvilDungeonId = 100003393u;
    public const uint UnknownForestNormalRewardBoxId = 10348851u; // 森林的生命之息礼盒 (20个)
    public const uint UnknownForestEvilRewardBoxId = 10348852u;   // 隐秘森林礼盒 (250个)
    private const uint UnknownForestLimitTimeSec = 2100u;

    // 110CN PVF etc/dungeonetc/antievilinfo.etc 实证普通/最低难度名望门槛
    internal const uint MeisterMinFame = 26933u;
    internal const uint DcodMinFame = 17612u;
    internal const uint NoblesseSemiMinFame = 12656u;
    internal const uint WhiteCloudValleyMinFame = 36132u;
    internal const uint SolidarisMinFame = 36132u;
    internal const uint UnknownForestNormalMinFame = 4176u;
    internal const uint UnknownForestEvilMinFame = 45142u;

    // 白云溪谷 / 索利达里斯 PVF 实证通关结算材料与礼盒
    internal const uint SeonCustomExchangeMatId = 10345834u; // 百变怪材料 (PVF 固定 20 个)
    internal const uint SeonThinMistItemId = 10344910u;      // 稀薄迷雾
    internal const uint DcodNormalEnergyItemId = 10326939u;  // 黑暗之眼储能器
    internal const uint DcodHighEnergyItemId = 10337705u;    // 高效黑暗之眼储能器

    private static bool IsEnhancedDcodTicket(uint itemId)
        => Client110EndgameEntryCostHelper.IsEnhancedTicket(Client110HigherDungeonKind.DestroyedCastleOfDead, itemId);
    private static bool IsEnhancedMeisterTicket(uint itemId)
        => Client110EndgameEntryCostHelper.IsEnhancedTicket(Client110HigherDungeonKind.MeisterLaboratory, itemId);

    // 白云溪谷 PVF 悬赏任务目标表（contents/2023/seon/whitecloudvalley/etc/missions.cos）
    private static readonly (uint MissionNo, uint TargetCount)[] WcvMissionDefs =
    [
        (1u, 50u), (2u, 40u), (3u, 30u), (4u, 20u),
        (5u, 1u), (6u, 1u), (7u, 1u), (8u, 1u), (9u, 1u)
    ];

    private static uint ResolveWcvMaxScore(int difficulty) => difficulty switch
    {
        0 => 570u,
        1 => 660u,
        _ => 750u
    };

    private static uint ComputeRemainingSeconds(uint startedAtUnix, uint nowUnix, uint limitSec)
    {
        if (startedAtUnix == 0 || nowUnix <= startedAtUnix)
            return limitSec;
        uint elapsed = nowUnix - startedAtUnix;
        return elapsed >= limitSec ? 0u : limitSec - elapsed;
    }

    // -------------------------------------------------------------------------
    // 1. 强名望预检 + MySQL 周次数校验与原子扣减
    // -------------------------------------------------------------------------

    private static (int PartySlot, string Name, uint CurrentFame)? FindAdvancedMinFameFailure(
        MeisterScope scope,
        uint requiredFame,
        bool requireEvenWithoutAssets = false)
    {
        if (requiredFame == 0)
            return null;
        foreach (var member in scope.OnlineMembers)
        {
            var assets = member.Peer.Session.Snapshot.Get<LocalAssetsSnapshot>();
            if (!requireEvenWithoutAssets && assets is null)
                continue;
            var account = member.Peer.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (account?.Selected is not { } selected)
                continue;
            uint fame = LocalActorProjection.ResolveClient110Fame(account, selected, assets);
            if (fame < requiredFame)
                return (Math.Clamp(member.PartySlot, 0, 7), selected.Name, fame);
        }
        return null;
    }

    private const ushort SemiRaidStartGateErrorCode = 0x155; // DNF.exe 0x5983fd0 / 0xe6fbf0 / 0x15df6a6 实证：触发原生 0x631 门槛失败弹窗

    private static byte[] BuildStartFailureAck(ushort opcode, ushort errorCode, int failedPartySlot = -1)
    {
        if (opcode == Client110AdvancedDungeonPackets.UnknownForestStartOpcode)
        {
            int[] memberErrs = [-1, -1, -1, -1, -1, -1, -1, -1];
            uint subErr = 0;
            if (failedPartySlot is >= 0 and < 8)
            {
                subErr = 0xD9u;
                memberErrs[failedPartySlot] = 0xDD;
            }
            return Client110AdvancedDungeonPackets.AckUnknownForestStartFailure(errorCode, subErr, memberErrs);
        }
        // DNF.exe 实证：C1986(0x15df530) / C2007(0x1411160) / C2083(0xe563e0) / C2095 / C2129(0x5983e30) / C2131(0xe6fa60)
        // 失败分支均固定读取 0x14(20B) 额外负载（总 23B），发 3B 会触发客户端 C217 报包错并吞掉拒绝提示。
        if (opcode is Client110AdvancedDungeonPackets.MeisterStartOpcode
            or Client110AdvancedDungeonPackets.DcodStartOpcode
            or Client110AdvancedDungeonPackets.NoblesseSemiStartOpcode
            or Client110AdvancedDungeonPackets.WhiteCloudValleyStartOpcode
            or Client110AdvancedDungeonPackets.SolidarisStartOpcode
            or Client110AdvancedDungeonPackets.GaeBolgStartOpcode)
        {
            ushort semiErr = errorCode == 4 ? SemiRaidStartGateErrorCode : errorCode;
            return failedPartySlot >= 0
                ? Client110AdvancedDungeonPackets.AckSemiRaidStartFailure(semiErr, failedSlots: [failedPartySlot])
                : Client110AdvancedDungeonPackets.AckSemiRaidStartFailure(semiErr);
        }
        return Client110LegionPreBakalPackets.WrapClass1AckFailure(errorCode);
    }

    /// <summary>
    /// 全部高级本 Start 包统一前置守卫：在扣疲劳/门票前预检全员名望与每周剩余次数，彻底杜绝白扣资源。
    /// </summary>
    private static async ValueTask<bool> CheckStartFameAndWeeklyQuotaAsync(
        MeisterScope scope,
        RouteContext context,
        WirePacket packet,
        RuntimeState runtime,
        uint quotaDungeonId,
        string contentName,
        uint minFame,
        CancellationToken token,
        bool requireFameEvenWithoutAssets = false)
    {
        if (FindAdvancedMinFameFailure(scope, minFame, requireFameEvenWithoutAssets) is { } fameFail)
        {
            await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                BuildStartFailureAck(packet.Opcode, 4, fameFail.PartySlot), token);
            await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                LocalServerNoticePackets.Announcement($"{fameFail.Name} 的冒险家名望不足（需要 {minFame:N0}），无法开启{contentName}。"), token);
            return false;
        }

        var store = runtime.AdvancedStore;
        if (store is null)
            return true;

        long currentWeek = Client110AdvancedDungeonWeeklyRules.CurrentWeek(runtime.Clock());
        foreach (var member in scope.OnlineMembers)
        {
            var acc = member.Peer.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (acc is not { Selected: { } selected } || string.IsNullOrWhiteSpace(acc.Account))
                continue;
            var weekly = await store.ReadWeeklyAsync(acc.Account, token);
            if (!Client110AdvancedDungeonWeeklyRules.HasEntryRemaining(weekly, currentWeek, selected.Id, quotaDungeonId))
            {
                await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                    BuildStartFailureAck(packet.Opcode, 4, member.PartySlot), token);
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement($"{selected.Name} 本周的{contentName}入场次数已用尽。"), token);
                return false;
            }
        }
        return true;
    }

    private static async ValueTask RecordWeeklyUsageAndRefreshAsync(
        MeisterScope scope,
        RouteContext senderContext,
        ushort sequence,
        RuntimeState runtime,
        uint dungeonId,
        bool isRewardClear,
        CancellationToken token)
    {
        var store = runtime.AdvancedStore;
        if (store is null)
            return;
        long currentWeek = Client110AdvancedDungeonWeeklyRules.CurrentWeek(runtime.Clock());
        var now = runtime.Clock();
        var visited = new HashSet<(string Account, ushort CharId)>();

        foreach (var member in scope.OnlineMembers)
        {
            var acc = member.Peer.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (acc is not { Selected: { } selected } || string.IsNullOrWhiteSpace(acc.Account))
                continue;
            if (!visited.Add((acc.Account, selected.Id)))
                continue;
            // The shared entry writer already committed entry usage, but callers
            // still need the normal post-commit count projection.
            if (isRewardClear || !scope.IsMultiMemberParty || scope.AdmissionDungeon == 0)
            {
                try
                {
                    await store.MutateWeeklyAsync(
                        acc.Account,
                        prev => isRewardClear
                            ? Client110AdvancedDungeonWeeklyRules.RecordClearReward(prev, currentWeek, selected.Id, dungeonId)
                            : Client110AdvancedDungeonWeeklyRules.RecordEntry(prev, currentWeek, selected.Id, dungeonId),
                        token);
                }
                catch
                {
                    // 持久化异常不阻断当前帧流程
                }
            }

            ushort memberSeq = member.Peer.Session.Id == senderContext.Session.Id ? sequence : (ushort)0;
            try
            {
                await Client110DungeonModule.ProjectSpecialRewards110Async(
                    member.Peer, memberSeq, token, advancedStoreOverride: store, nowOverride: now);
            }
            catch
            {
                // 成员已断线时忽略投影
            }
        }
    }

    // -------------------------------------------------------------------------
    // 2. 统一 C16 激活守卫（防绕过 Start 包免费进图）与 3 难度钳位
    // -------------------------------------------------------------------------

    private static async ValueTask<(bool Allowed, WirePacket EffectivePacket, RouteResult? Rejection)> CheckAdvancedC16EntryGuardAsync(
        WirePacket packet,
        RouteContext context,
        uint charId,
        RuntimeState runtime,
        CancellationToken token)
    {
        if (packet.Opcode != 16 || charId == 0 || packet.Body.Length is not (21 or 25))
            return (true, packet, null);

        uint dungeonId = BinaryPrimitives.ReadUInt32LittleEndian(packet.Body);
        bool hasRealAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>() is not null;

        ActiveKind? requiredKind = dungeonId switch
        {
            MeisterPhase1DungeonId or MeisterPhase2DungeonId => ActiveKind.Meister,
            DcodDungeonId => ActiveKind.Dcod,
            NoblesseSemiDungeonId => ActiveKind.NoblesseSemi,
            WhiteCloudValleyDungeonId => ActiveKind.WhiteCloudValley,
            SolidarisDungeonId => ActiveKind.Solidaris,
            100003322u or 100003323u or 100003324u or 100003325u => ActiveKind.GaeBolg,
            UnknownForestNormalDungeonId or UnknownForestEvilDungeonId => ActiveKind.UnknownForest,
            _ => null
        };
        if (requiredKind is null)
            return (true, packet, null);

        var scope = runtime.ResolveMeisterScope(context, charId);
        var state = scope.State;

        if (hasRealAssets)
        {
            bool activeMatch;
            lock (state.SyncRoot)
                activeMatch = state.Active == requiredKind.Value;
            if (!activeMatch)
            {
                string label = requiredKind.Value switch
                {
                    ActiveKind.Meister => "机械七战神实验室",
                    ActiveKind.Dcod => "毁坏的寂静城",
                    ActiveKind.NoblesseSemi => "贵族机要：暮色",
                    ActiveKind.WhiteCloudValley => "白云溪谷",
                    ActiveKind.Solidaris => "索利达里斯",
                    ActiveKind.GaeBolg => "代号：盖波加",
                    ActiveKind.UnknownForest => "未知之森",
                    _ => "高级地下城"
                };
                await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                    Client110DungeonPackets.EnterRejected(4, 0), token);
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement($"请先点击【开始任务】后再进入{label}。"), token);
                string outcomeName = requiredKind.Value == ActiveKind.NoblesseSemi
                    ? "Client110NoblesseSemiEntryRejected"
                    : "Client110AdvancedEntryRejected";
                return (false, packet, new RouteResult(outcomeName, $"{requiredKind.Value} not activated"));
            }
        }

        // 未知之森分本名望校验：隐秘之林 (100003393) 需要 45142 名望，未知之林 (100003392) 需要 4176 名望
        if (dungeonId is UnknownForestNormalDungeonId or UnknownForestEvilDungeonId)
        {
            uint reqFame = dungeonId == UnknownForestEvilDungeonId ? UnknownForestEvilMinFame : UnknownForestNormalMinFame;
            if (FindAdvancedMinFameFailure(scope, reqFame) is { } ufFail)
            {
                await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                    Client110DungeonPackets.EnterRejected(4, (byte)ufFail.PartySlot), token);
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement($"{ufFail.Name} 的冒险家名望不足（需要 {reqFame:N0}），无法进入。"), token);
                return (false, packet, new RouteResult("Client110UnknownForestFameRejected", $"slot={ufFail.PartySlot}"));
            }
        }

        // 3 难度高级本（寂静城 / 机械七战神 / 暮色 / 白云溪谷 / 索利达里斯）将难度钳位在 0..2（普通/冒险/勇士）
        if (dungeonId is MeisterPhase1DungeonId or MeisterPhase2DungeonId or DcodDungeonId
                or NoblesseSemiDungeonId or WhiteCloudValleyDungeonId or SolidarisDungeonId
            && packet.Body[4] > 2)
        {
            byte[] clamped = (byte[])packet.Body.Clone();
            clamped[4] = 2;
            return (true, packet with { Body = clamped }, null);
        }

        return (true, packet, null);
    }

    // -------------------------------------------------------------------------
    // 3. 通关瞬间原子直发入包（落库 MySQL，失败时自动降级回内存队列重试）
    // -------------------------------------------------------------------------

    private sealed record SimpleAdvancedPendingReward(
        string DeliveryKey,
        string Sender,
        string Subject,
        string Body,
        string OptionRuleContent,
        int Difficulty,
        ImmutableArray<(uint ItemId, uint Count, bool UseEnhancedOptionRule)> Items);

    private static async ValueTask<bool> TryDeliverDirectRewardImmediateAsync(
        RouteContext memberContext,
        ushort sequence,
        string deliveryKey,
        string sender,
        string subject,
        string body,
        string optionRuleContent,
        int difficulty,
        ImmutableArray<(uint ItemId, uint Count, bool UseEnhancedOptionRule)> items,
        RuntimeState runtime,
        CancellationToken token)
    {
        if (runtime.ItemTemplates is not { } templates)
            return false;
        if (items.IsDefaultOrEmpty)
            return true;

        try
        {
            var ids = items.Where(i => i.ItemId != 0 && i.Count != 0).Select(i => i.ItemId).Distinct().ToArray();
            if (ids.Length > 0 && runtime.PrepareItems is { } prepare)
            {
                lock (runtime.PrepareLock)
                    prepare(ids);
            }

            var now = runtime.Clock();
            var baseRule = Client110LegionPreBakalModule.ResolveContentOptionLevelRule(optionRuleContent);
            var enhancedRule = ResolveNoblesseSemiOptionLevelRule(difficulty, usedEnhancedTicket: true);
            var attachments = ImmutableArray.CreateBuilder<LocalAssetGrant>();
            int eqIndex = 0;

            foreach (var (itemId, count, useEnhanced) in items)
            {
                if (itemId == 0 || count == 0 || templates.Get(itemId) is not { } tpl)
                    continue;
                if (tpl.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment)
                {
                    for (uint q = 0; q < count; q++)
                    {
                        int step = eqIndex++;
                        uint seed = DeterministicRollRange($"{deliveryKey}:q:{step}", 999_999_998u) + 1u;
                        int rollIdx = 0;
                        ulong OptionRoll(ulong bound)
                            => bound <= 1 ? 0 : DeterministicRollRange($"{deliveryKey}:opt:{step}:{rollIdx++}", (uint)Math.Min(bound, uint.MaxValue)) % bound;
                        attachments.Add(Client110LegionPreBakalModule.BuildDirectRewardGrant(
                            tpl, 1u, now, seed,
                            optionLevelRule: useEnhanced ? enhancedRule : baseRule,
                            random: OptionRoll));
                    }
                }
                else
                {
                    uint stackLimit = Math.Max(1u, tpl.StackLimit);
                    ulong rem = count;
                    while (rem > 0)
                    {
                        uint take = (uint)Math.Min(rem, stackLimit);
                        attachments.Add(Client110LegionPreBakalModule.BuildDirectRewardGrant(tpl, take, now));
                        rem -= take;
                    }
                }
            }

            if (attachments.Count == 0)
                return true;

            var priorAssets = memberContext.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var draft = new LocalSystemMailDraft(sender, subject, body, Gold: 0, attachments.ToImmutable());
            uint createdUnix = checked((uint)Math.Clamp(now.ToUnixTimeSeconds(), 1, int.MaxValue));
            var res = await memberContext.Session.SubmitAsync(
                new LocalSystemMailCommand(deliveryKey, draft, createdUnix, PreferDirectBag: true),
                token);
            if (res.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.MailDelivered } deliveredOutcome)
            {
                await Client110LegionPreBakalModule.ProjectDirectRewardDeliveryAsync(
                    memberContext, sequence, priorAssets, deliveredOutcome, token);
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static async ValueTask FlushPendingSimpleAdvancedRewardsAsync(
        RouteContext context,
        ushort sequence,
        CharacterState state,
        RuntimeState runtime,
        CancellationToken token)
    {
        List<SimpleAdvancedPendingReward>? batch = null;
        lock (state.SyncRoot)
        {
            if (state.PendingSimpleRewards.Count == 0 || !IsTownOrSpecialLobbyReadyForMail(context))
                return;
            batch = new List<SimpleAdvancedPendingReward>(state.PendingSimpleRewards.Count);
            while (state.PendingSimpleRewards.Count > 0)
                batch.Add(state.PendingSimpleRewards.Dequeue());
        }

        foreach (var reward in batch)
        {
            bool delivered = await TryDeliverDirectRewardImmediateAsync(
                context, sequence, reward.DeliveryKey, reward.Sender, reward.Subject, reward.Body,
                reward.OptionRuleContent, reward.Difficulty, reward.Items, runtime, token);
            if (!delivered)
            {
                lock (state.SyncRoot)
                    state.PendingSimpleRewards.Enqueue(reward);
            }
        }
    }

    // -------------------------------------------------------------------------
    // 4. 毁坏的寂静城 / 白云溪谷 / 索利达里斯 专属通关奖励与即时 state=3
    // -------------------------------------------------------------------------

    private static ImmutableArray<(uint ItemId, uint Count, bool UseEnhancedOptionRule)> BuildDcodClearRewards(
        int difficulty,
        bool usedEnhancedTicket,
        string seedKey,
        Client110LegionEquipmentRewardPool? equipmentPool)
    {
        int diff = Math.Clamp(difficulty, 0, 2);
        uint berylCount = 60u + (uint)diff * 30u;
        var list = ImmutableArray.CreateBuilder<(uint, uint, bool)>(4);
        list.Add((DcodNormalEnergyItemId, 10u, false));
        list.Add((DcodHighEnergyItemId, 10u, false));
        list.Add((MeisterGoldenBerylItemId, berylCount, false));
        if (usedEnhancedTicket)
        {
            uint epicId = RollAdvancedEnhancedEpicItemId(equipmentPool, $"{seedKey}:dcod-enhanced");
            if (epicId != 0)
                list.Add((epicId, 1u, true));
        }
        return list.ToImmutable();
    }

    private static ImmutableArray<(uint ItemId, uint Count, bool UseEnhancedOptionRule)> BuildWcvOrSolidarisClearRewards(
        bool isSolidaris,
        int difficulty,
        bool bonusMissionCompleted,
        string seedKey)
    {
        int diff = Math.Clamp(difficulty, 0, 2);
        uint boxId = isSolidaris
            ? RollSolidarisClearBox(diff, seedKey)
            : RollWcvClearBox(diff, seedKey);
        uint mistCount = 10u + (uint)diff * 5u + (bonusMissionCompleted ? 5u : 0u);
        var list = ImmutableArray.CreateBuilder<(uint, uint, bool)>(4);
        list.Add((SeonCustomExchangeMatId, 20u, false));
        if (boxId != 0)
            list.Add((boxId, 1u, false));
        list.Add((SeonThinMistItemId, mistCount, false));
        return list.ToImmutable();
    }

    private static uint RollWcvClearBox(int difficulty, string seedKey)
    {
        uint roll = DeterministicRollRange($"{seedKey}:wcv-box", 1_000_000u);
        return difficulty switch
        {
            0 => roll < 1380u ? 10348941u : roll < 51380u ? 10343409u : roll < 151380u ? 10343407u : 10343406u,
            1 => roll < 2760u ? 10348942u : roll < 52760u ? 10344904u : roll < 102760u ? 10344844u : roll < 152760u ? 10344843u : 10344842u,
            _ => roll < 2760u ? 10348943u : roll < 52760u ? 10344905u : roll < 57760u ? 10348949u : roll < 157760u ? 10344848u : 10344847u
        };
    }

    private static uint RollSolidarisClearBox(int difficulty, string seedKey)
    {
        uint roll = DeterministicRollRange($"{seedKey}:sol-box", 1_000_000u);
        return difficulty switch
        {
            0 => roll < 1380u ? 10348944u : roll < 51380u ? 10343415u : roll < 151380u ? 10344901u : 10343411u,
            1 => roll < 2760u ? 10348945u : roll < 52760u ? 10343418u : roll < 97760u ? 10343417u : roll < 197760u ? 10343416u : 10343426u,
            _ => roll < 2760u ? 10348946u : roll < 52760u ? 10343421u : roll < 53760u ? 10348949u : roll < 103760u ? 10343420u : roll < 203760u ? 10343419u : 10343427u
        };
    }

    private static uint RollAdvancedEnhancedEpicItemId(Client110LegionEquipmentRewardPool? equipmentPool, string seedKey)
    {
        if (equipmentPool is not null && !equipmentPool.CustomEpics.IsDefaultOrEmpty)
            return equipmentPool.CustomEpics[(int)DeterministicRollRange(seedKey, (uint)equipmentPool.CustomEpics.Length)];
        if (equipmentPool is not null && !equipmentPool.FixedEpics.IsDefaultOrEmpty)
            return equipmentPool.FixedEpics[(int)DeterministicRollRange(seedKey, (uint)equipmentPool.FixedEpics.Length)];
        return 0u;
    }

    private static uint DeterministicRollRange(string seedKey, uint bound)
    {
        if (bound <= 1)
            return 0;
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(seedKey));
        return BinaryPrimitives.ReadUInt32LittleEndian(hash) % bound;
    }

    // -------------------------------------------------------------------------
    // 5. 索利达里斯 11 槽飞空艇节点构建与实时同步 (PVF solidaris.cos 实证)
    // -------------------------------------------------------------------------

    private static List<Client110SolidarisShipNode> BuildSolidarisInitialNodes(int difficulty)
    {
        int diff = Math.Clamp(difficulty, 0, 2);
        // PVF [layout gen] 9 阶段 + Boss 2 阶段 (0,2) 映射到 N2424 11 个飞空艇节点：
        // 0: Start (0,0) -> 1: Col1 -> 2: Elite (6,0) -> 3: Col2 -> 4: Elite (6,1)
        // -> 5: Col3 -> 6: Elite (6,2) -> 7: Col5 -> 8: Elite (6,3) -> 9: Boss1 (0,3) -> 10: Boss2 (0,2)
        int midSlots = diff == 2 ? 2 : 3;
        static Client110SolidarisSubSlot MakeSlot(int x, int y, byte cleared = 0)
            => new(Flag: 1, GridX: x, GridY: y, StateA: 1, Cleared: cleared);
        static Client110SolidarisShipNode MakeNode(uint nodeType, params Client110SolidarisSubSlot[] slots)
        {
            var arr = ImmutableArray.CreateBuilder<Client110SolidarisSubSlot>(3);
            for (int i = 0; i < 3; i++)
                arr.Add(i < slots.Length ? slots[i] : Client110SolidarisSubSlot.Empty);
            return new Client110SolidarisShipNode(nodeType, arr.MoveToImmutable());
        }

        return
        [
            MakeNode(1u, MakeSlot(0, 0, cleared: 1)),
            MakeNode(2u, midSlots >= 3 ? [MakeSlot(1, 0), MakeSlot(1, 1), MakeSlot(1, 2)] : [MakeSlot(1, 0), MakeSlot(1, 1)]),
            MakeNode(3u, MakeSlot(6, 0)),
            MakeNode(2u, diff == 0 ? [MakeSlot(2, 0), MakeSlot(2, 1), MakeSlot(2, 2)] : [MakeSlot(2, 0), MakeSlot(2, 1)]),
            MakeNode(3u, MakeSlot(6, 1)),
            MakeNode(2u, midSlots >= 3 ? [MakeSlot(3, 0), MakeSlot(3, 1), MakeSlot(3, 2)] : [MakeSlot(3, 0), MakeSlot(3, 1)]),
            MakeNode(3u, MakeSlot(6, 2)),
            MakeNode(2u, diff == 0 ? [MakeSlot(5, 0), MakeSlot(5, 1), MakeSlot(5, 2)] : [MakeSlot(5, 0), MakeSlot(5, 1)]),
            MakeNode(3u, MakeSlot(6, 3)),
            MakeNode(4u, MakeSlot(0, 3)),
            MakeNode(4u, MakeSlot(0, 2))
        ];
    }

    private static bool MarkSolidarisNodeClearedLocked(CharacterState solState, int gridX, int gridY)
    {
        bool changed = false;
        for (int i = 0; i < solState.SolidarisNodes.Count; i++)
        {
            var node = solState.SolidarisNodes[i];
            var sub = node.SubSlots;
            bool nodeDirty = false;
            var builder = sub.ToBuilder();
            for (int s = 0; s < builder.Count; s++)
            {
                if (builder[s].GridX == gridX && builder[s].GridY == gridY && builder[s].Cleared == 0)
                {
                    builder[s] = builder[s] with { Cleared = 1 };
                    nodeDirty = true;
                }
            }
            if (nodeDirty)
            {
                solState.SolidarisNodes[i] = node with { SubSlots = builder.ToImmutable() };
                changed = true;
            }
        }
        return changed;
    }

    private static byte[] BuildSolidarisInfoLocked(CharacterState solState, int? stateOverride, uint now, uint? remainTimeOverride = null, uint subStateOverride = 0u)
    {
        int effectiveState = stateOverride ?? solState.SolidarisState;
        uint remain = remainTimeOverride ?? (effectiveState is 3 or 4 or SemiRaidEndState or 7
            ? 0u
            : ComputeRemainingSeconds(solState.SolidarisStartedAtUnix, now, 1800u));
        return Client110AdvancedDungeonPackets.N2424SolidarisInfo(
            state: effectiveState,
            subState: subStateOverride,
            timeOrFlags: remain,
            paramA: 0,
            enterDeadlineTs: 0,
            paramB: 0,
            currentNodeX: checked((ushort)Math.Clamp(solState.SolidarisCurrentX, 0, ushort.MaxValue)),
            currentNodeY: checked((ushort)Math.Clamp(solState.SolidarisCurrentY, 0, ushort.MaxValue)),
            nodes: solState.SolidarisNodes,
            shipBuffLevels: solState.SolidarisBuffLevels);
    }

    // -------------------------------------------------------------------------
    // 6. 白云溪谷 / 毁坏的寂静城 / 索利达里斯 通关瞬间处理（state=5, subState=1 + 即时发奖）
    // -------------------------------------------------------------------------

    private static async ValueTask HandleSimpleSemiRaidInDungeonProgressAsync(
        LocalDungeonState afterRun,
        MeisterScope scope,
        RouteContext context,
        ushort sequence,
        RuntimeState runtime,
        uint now,
        CancellationToken token)
    {
        uint dungeonId = afterRun.Definition?.Id ?? 0u;
        var state = scope.State;

        if (dungeonId == DcodDungeonId && afterRun.DungeonCleared)
        {
            bool shouldReward = false;
            int diff;
            uint clearSeq;
            byte[]? clearNotice = null;
            HashSet<uint> enhancedMembers;
            lock (state.SyncRoot)
            {
                state.DcodDifficulty = Math.Clamp((int)(afterRun.Definition?.Difficulty ?? 0), 0, 2);
                diff = state.DcodDifficulty;
                if (!state.DcodRewardGranted)
                {
                    state.DcodRewardGranted = true;
                    state.DcodClearCounter++;
                    shouldReward = true;
                }
                clearSeq = state.DcodClearCounter;
                enhancedMembers = [..state.DcodEnhancedMembers];
                if (state.DcodState != SemiRaidEndState || state.Active == ActiveKind.Dcod)
                {
                    state.DcodState = SemiRaidEndState;
                    state.Active = ActiveKind.None;
                    clearNotice = Client110AdvancedDungeonPackets.N2192DcodInfo(
                        SemiRaidEndState, SemiRaidClearSubState, 0, 0, 0, 0, state.DcodAttributes);
                }
            }

            if (clearNotice is not null)
            {
                await BroadcastNoticesAsync(scope, context, sequence,
                    [(Client110AdvancedDungeonPackets.DcodInfoNoticeOpcode, clearNotice)], token);
            }
            if (shouldReward)
            {
                await DeliverSimpleAdvancedClearRewardsAsync(
                    scope, context, sequence, runtime, now,
                    dungeonId: DcodDungeonId,
                    contentKey: "dcod",
                    sender: "毁坏的寂静城",
                    subject: "毁坏的寂静城通关奖励",
                    body: $"恭喜通关毁坏的寂静城（{DifficultyLabel(diff)}），请查收通关奖励。",
                    optionRuleContent: "noblesse",
                    difficulty: diff,
                    clearSeq: clearSeq,
                    buildMemberItems: (cid, seed) => BuildDcodClearRewards(diff, enhancedMembers.Contains(cid), seed, runtime.EquipmentPool),
                    token);
            }
            return;
        }

        if (dungeonId == WhiteCloudValleyDungeonId && afterRun.DungeonCleared)
        {
            bool shouldReward = false;
            int diff;
            uint clearSeq;
            bool missionDone;
            byte[]? clearNotice = null;
            lock (state.SyncRoot)
            {
                state.WcvDifficulty = (sbyte)Math.Clamp((int)(afterRun.Definition?.Difficulty ?? 0), 0, 2);
                diff = state.WcvDifficulty;
                missionDone = state.WcvMissionCompleted;
                if (!state.WcvRewardGranted)
                {
                    state.WcvRewardGranted = true;
                    state.WcvClearCounter++;
                    shouldReward = true;
                }
                clearSeq = state.WcvClearCounter;
                // DNF.exe 0x5984471 + 0x18493d0 + 0xe021d0 实证：
                // state=3 会触发 0x4602f40 退图锁且 state∈{1,2,3,4,6} 均使 UI 0xa0 F10/F12 全灰；
                // 必须下发 state=5, subState=1（跳过退图锁、执行 0x45e9fc0(1) 清理并立刻解锁 F12 返回城镇）。
                if (state.WcvState != SemiRaidEndState || state.Active == ActiveKind.WhiteCloudValley)
                {
                    state.WcvState = SemiRaidEndState;
                    state.Active = ActiveKind.None;
                    clearNotice = Client110AdvancedDungeonPackets.N2422WhiteCloudValleyInfo(
                        SemiRaidEndState, SemiRaidClearSubState, 0, 0, state.WcvProgressScore, 0, 0,
                        progressGauge: state.WcvProgressScore, difficulty: state.WcvDifficulty);
                }
            }

            if (clearNotice is not null)
            {
                await BroadcastNoticesAsync(scope, context, sequence,
                    [(Client110AdvancedDungeonPackets.WhiteCloudValleyInfoNoticeOpcode, clearNotice)], token);
            }
            if (shouldReward)
            {
                await DeliverSimpleAdvancedClearRewardsAsync(
                    scope, context, sequence, runtime, now,
                    dungeonId: WhiteCloudValleyDungeonId,
                    contentKey: "wcv",
                    sender: "白云溪谷",
                    subject: "白云溪谷通关奖励",
                    body: $"恭喜通关白云溪谷（{DifficultyLabel(diff)}），请查收专属通关奖励。",
                    optionRuleContent: "seon",
                    difficulty: diff,
                    clearSeq: clearSeq,
                    buildMemberItems: (_, seed) => BuildWcvOrSolidarisClearRewards(isSolidaris: false, diff, missionDone, seed),
                    token);
            }
            return;
        }

        if (dungeonId == SolidarisDungeonId)
        {
            bool shouldReward = false;
            int diff;
            uint clearSeq;
            byte[]? liveNotice = null;
            lock (state.SyncRoot)
            {
                state.SolidarisDifficulty = Math.Clamp((int)(afterRun.Definition?.Difficulty ?? 0), 0, 2);
                diff = state.SolidarisDifficulty;
                if (state.SolidarisNodes.Count == 0)
                    state.SolidarisNodes.AddRange(BuildSolidarisInitialNodes(diff));

                bool changed = false;
                if (afterRun.Room is { } room)
                {
                    if (state.SolidarisCurrentX != room.X || state.SolidarisCurrentY != room.Y)
                    {
                        state.SolidarisCurrentX = room.X;
                        state.SolidarisCurrentY = room.Y;
                        changed = true;
                    }
                    if (IsRoomCleared(afterRun, room) && MarkSolidarisNodeClearedLocked(state, room.X, room.Y))
                        changed = true;
                }
                foreach (var (cx, cy) in afterRun.ClearedRooms)
                {
                    if (MarkSolidarisNodeClearedLocked(state, cx, cy))
                        changed = true;
                }

                if (afterRun.DungeonCleared)
                {
                    changed |= MarkSolidarisNodeClearedLocked(state, 0, 3);
                    changed |= MarkSolidarisNodeClearedLocked(state, 0, 2);
                    if (!state.SolidarisRewardGranted)
                    {
                        state.SolidarisRewardGranted = true;
                        state.SolidarisClearCounter++;
                        shouldReward = true;
                    }
                    // 同白云溪谷：通关瞬间推 state=5, subState=1，绕过 state=3 退图锁并立刻解锁 UI 0xa0 F12 返回城镇。
                    if (state.SolidarisState != SemiRaidEndState || state.Active == ActiveKind.Solidaris)
                    {
                        state.SolidarisState = SemiRaidEndState;
                        state.Active = ActiveKind.None;
                        liveNotice = BuildSolidarisInfoLocked(state, stateOverride: SemiRaidEndState, now, subStateOverride: SemiRaidClearSubState);
                    }
                }
                else if (changed && state.SolidarisState == 2)
                {
                    liveNotice = BuildSolidarisInfoLocked(state, stateOverride: 2, now);
                }
                clearSeq = state.SolidarisClearCounter;
            }

            if (liveNotice is not null)
            {
                await BroadcastNoticesAsync(scope, context, sequence,
                    [(Client110AdvancedDungeonPackets.SolidarisInfoNoticeOpcode, liveNotice)], token);
            }
            if (shouldReward)
            {
                await DeliverSimpleAdvancedClearRewardsAsync(
                    scope, context, sequence, runtime, now,
                    dungeonId: SolidarisDungeonId,
                    contentKey: "solidaris",
                    sender: "索利达里斯",
                    subject: "索利达里斯通关奖励",
                    body: $"恭喜通关索利达里斯（{DifficultyLabel(diff)}），请查收专属通关奖励。",
                    optionRuleContent: "seon",
                    difficulty: diff,
                    clearSeq: clearSeq,
                    buildMemberItems: (_, seed) => BuildWcvOrSolidarisClearRewards(isSolidaris: true, diff, bonusMissionCompleted: false, seed),
                    token);
            }
        }
    }

    private static async ValueTask DeliverSimpleAdvancedClearRewardsAsync(
        MeisterScope scope,
        RouteContext senderContext,
        ushort sequence,
        RuntimeState runtime,
        uint now,
        uint dungeonId,
        string contentKey,
        string sender,
        string subject,
        string body,
        string optionRuleContent,
        int difficulty,
        uint clearSeq,
        Func<uint, string, ImmutableArray<(uint ItemId, uint Count, bool UseEnhancedOptionRule)>> buildMemberItems,
        CancellationToken token)
    {
        // 毁坏的寂静城 / 白云溪谷 / 索利达里斯通关奖励已统一并入官方 4 选 1 真实翻牌 (Client110AdvancedClearCardPlanner / N35 + C71)，
        // 仅非翻牌高级本走此处兜底直发，杜绝与翻牌重复双发。
        if (!Client110AdvancedClearCards.SupportsClearCards(dungeonId))
        {
            var deliveredChars = new HashSet<uint>();
            foreach (var member in scope.OnlineMembers)
            {
                if (member.CharId == 0 || !deliveredChars.Add(member.CharId))
                    continue;
                string deliveryKey = $"client110:{contentKey}:{member.CharId}:{scope.StateKey}:{clearSeq}:{now / 60u}";
                var items = buildMemberItems(member.CharId, deliveryKey);
                ushort memberSeq = member.Peer.Session.Id == senderContext.Session.Id ? sequence : (ushort)0;
                bool ok = await TryDeliverDirectRewardImmediateAsync(
                    member.Peer, memberSeq, deliveryKey, sender, subject, body,
                    optionRuleContent, difficulty, items, runtime, token);
                if (!ok)
                {
                    var ownState = runtime.GetOrCreate(member.CharId);
                    lock (ownState.SyncRoot)
                    {
                        ownState.PendingSimpleRewards.Enqueue(new SimpleAdvancedPendingReward(
                            deliveryKey, sender, subject, body, optionRuleContent, difficulty, items));
                    }
                }
            }
        }
        await RecordWeeklyUsageAndRefreshAsync(scope, senderContext, sequence, runtime, dungeonId, isRewardClear: true, token);
    }

    // -------------------------------------------------------------------------
    // 7. 未知之森（Channel 87 / Town 183 / Gate 358 / 100003392 & 100003393）完整闭环
    // -------------------------------------------------------------------------

    private static async ValueTask<RouteResult> HandleUnknownForestStartAsync(
        WirePacket packet,
        RouteContext context,
        uint charId,
        RuntimeState runtime,
        uint now,
        CancellationToken token)
    {
        var scope = runtime.ResolveMeisterScope(context, charId);
        uint targetDungeon=scope.Roster?.Settings.SemiRaidMode==1?UnknownForestEvilDungeonId:UnknownForestNormalDungeonId;
        if(scope.Roster is {} roster&&roster.Leader!=context.Session.Id)
        {
            await SendReplyAsync(context,packet.Opcode,packet.Sequence,Client110AdvancedDungeonPackets.AckUnknownForestStartFailure(4),token);
            return new("Client110UnknownForestStartRejected","Only the party leader may start");
        }
        lock(scope.State.SyncRoot)
            if(scope.State.Active==ActiveKind.UnknownForest&&scope.State.UnknownForestState is 1 or 2)
                targetDungeon=0;
        if(targetDungeon==0)
        {
            await SendReplyAsync(context,packet.Opcode,packet.Sequence,Client110AdvancedDungeonPackets.AckUnknownForestStartFailure(4),token);
            return new("Client110UnknownForestStartRejected","Already starting or active");
        }
        if (!await CheckStartFameAndWeeklyQuotaAsync(
            scope, context, packet, runtime,
            targetDungeon, "未知之森", targetDungeon==UnknownForestEvilDungeonId?UnknownForestEvilMinFame:UnknownForestNormalMinFame, token))
        {
            return new("Client110UnknownForestStartRejected", "Fame or weekly quota unavailable");
        }

        var ufState = scope.State;
        Guid runToken=Guid.NewGuid();
        bool countdown=runtime.StartCountdownMs>0;
        byte[] startNotice;
        lock (ufState.SyncRoot)
        {
            ufState.Active = ActiveKind.UnknownForest;
            ufState.ActiveStartToken=runToken;
            ufState.UnknownForestState = 1;
            ufState.UnknownForestSubState = 0;
            ufState.UnknownForestStartedAtUnix = now;
            ufState.UnknownForestCleared = false;
            ufState.UnknownForestDungeonId = targetDungeon;
            ufState.LastUnknownForestRewardNotice = null;
            ufState.UnknownForestTownRewardPushedChars.Clear();
            startNotice = Client110AdvancedDungeonPackets.N2418UnknownForestInfo(1, 0,
                countdown?(uint)Math.Max(1,(runtime.StartCountdownMs+999)/1000):UnknownForestLimitTimeSec);
        }

        await RecordWeeklyUsageAndRefreshAsync(scope, context, packet.Sequence, runtime, targetDungeon, isRewardClear: false, token);
        await SendReplyAsync(context, packet.Opcode, packet.Sequence,
            Client110AdvancedDungeonPackets.AckUnknownForestStartSuccess(), token);
        await BroadcastNoticesAsync(scope, context, packet.Sequence,
            [(Client110AdvancedDungeonPackets.UnknownForestInfoNoticeOpcode, startNotice)], token);
        if(countdown)
            ScheduleAdvancedStartCountdown(scope,context,runToken,ActiveKind.UnknownForest,targetDungeon,0,
                Client110AdvancedDungeonPackets.UnknownForestInfoNoticeOpcode,
                (s,t)=>Client110AdvancedDungeonPackets.N2418UnknownForestInfo(2,0,UnknownForestLimitTimeSec),
                (s,t)=>{s.UnknownForestState=2;s.UnknownForestStartedAtUnix=t;},runtime);
        return new("Client110UnknownForestStarted", "Unknown Forest started");
    }

    private static async ValueTask TryCommitUnknownForestClearAsync(
        MeisterScope scope,
        RouteContext senderContext,
        ushort sequence,
        uint clearedDungeonId,
        RuntimeState runtime,
        uint now,
        CancellationToken token)
    {
        var ufState = scope.State;
        uint rewardBoxId = clearedDungeonId == UnknownForestEvilDungeonId
            ? UnknownForestEvilRewardBoxId
            : UnknownForestNormalRewardBoxId;
        string dungeonLabel = clearedDungeonId == UnknownForestEvilDungeonId ? "隐秘之林" : "未知之林";
        byte[]? rewardN2419 = null;
        byte[]? clearBannerN2418 = null;
        uint clearSeq;

        lock (ufState.SyncRoot)
        {
            if (ufState.UnknownForestCleared)
                return;
            ufState.UnknownForestCleared = true;
            ufState.UnknownForestDungeonId = clearedDungeonId;
            ufState.UnknownForestState = 3;
            ufState.UnknownForestSubState = 0;
            ufState.UnknownForestClearCounter++;
            clearSeq = ufState.UnknownForestClearCounter;

            var memberRewards = new List<Client110UnknownForestMemberReward>(Math.Max(1, scope.OnlineMembers.Count));
            var seenSlots = new HashSet<byte>();
            foreach (var member in scope.OnlineMembers)
            {
                byte slot = (byte)Math.Clamp(member.PartySlot, 0, 7);
                if (!seenSlots.Add(slot))
                    continue;
                memberRewards.Add(new Client110UnknownForestMemberReward(
                    slot,
                    [new Client110UnknownForestRewardSlot(RewardType: 1, ItemId: checked((int)rewardBoxId), ItemCount: 1)]));
            }
            if (memberRewards.Count == 0)
            {
                memberRewards.Add(new Client110UnknownForestMemberReward(
                    0,
                    [new Client110UnknownForestRewardSlot(RewardType: 1, ItemId: checked((int)rewardBoxId), ItemCount: 1)]));
            }

            rewardN2419 = Client110AdvancedDungeonPackets.N2419UnknownForestClearReward(1u, memberRewards);
            ufState.LastUnknownForestRewardNotice = rewardN2419;
            ufState.UnknownForestTownRewardPushedChars.Clear();
            uint remain = ComputeRemainingSeconds(ufState.UnknownForestStartedAtUnix, now, UnknownForestLimitTimeSec);
            clearBannerN2418 = Client110AdvancedDungeonPackets.N2418UnknownForestInfo(3, 0, remain);
        }

        await BroadcastNoticesAsync(scope, senderContext, sequence,
        [
            (Client110AdvancedDungeonPackets.UnknownForestClearRewardNoticeOpcode, rewardN2419!),
            (Client110AdvancedDungeonPackets.UnknownForestInfoNoticeOpcode, clearBannerN2418!)
        ], token);

        await DeliverSimpleAdvancedClearRewardsAsync(
            scope, senderContext, sequence, runtime, now,
            dungeonId: clearedDungeonId,
            contentKey: "unknownforest",
            sender: "未知之森",
            subject: $"{dungeonLabel}通关奖励",
            body: $"恭喜通关{dungeonLabel}，请查收森林的生命之息奖励礼盒。",
            optionRuleContent: "seon",
            difficulty: clearedDungeonId == UnknownForestEvilDungeonId ? 1 : 0,
            clearSeq: clearSeq,
            buildMemberItems: (_, _) => [(rewardBoxId, 1u, false)],
            token);
    }

    private static async ValueTask HandleUnknownForestExitAsync(
        MeisterScope scope,
        RouteContext context,
        ushort sequence,
        uint exitedDungeonId,
        bool wasCleared,
        RuntimeState runtime,
        uint now,
        CancellationToken token)
    {
        if (wasCleared)
            await TryCommitUnknownForestClearAsync(scope, context, sequence, exitedDungeonId, runtime, now, token);

        var ufState = scope.State;
        byte[] endNotice;
        byte[]? rewardN2419 = null;
        lock (ufState.SyncRoot)
        {
            if (wasCleared || ufState.UnknownForestCleared)
            {
                ufState.UnknownForestState = 5;
                ufState.UnknownForestSubState = 0; // subState!=2 触发客户端弹出 0x247 结算奖励窗口
                ufState.Active = ActiveKind.None;
                rewardN2419 = ufState.LastUnknownForestRewardNotice;
                endNotice = Client110AdvancedDungeonPackets.N2418UnknownForestInfo(5, 0, 0);
            }
            else
            {
                ufState.UnknownForestState = 5;
                ufState.UnknownForestSubState = 2; // subState==2 失败/撤退横幅并清状态
                ufState.Active = ActiveKind.None;
                ufState.LastUnknownForestRewardNotice = null;
                endNotice = Client110AdvancedDungeonPackets.N2418UnknownForestInfo(5, 2, 0);
            }
        }

        var notices = new List<(ushort Opcode, byte[] Body)>(2);
        if (rewardN2419 is not null)
            notices.Add((Client110AdvancedDungeonPackets.UnknownForestClearRewardNoticeOpcode, rewardN2419));
        notices.Add((Client110AdvancedDungeonPackets.UnknownForestInfoNoticeOpcode, endNotice));
        await BroadcastNoticesAsync(scope, context, sequence, notices, token);
    }

    private static async ValueTask SyncUnknownForestTownStateAsync(
        RouteContext context,
        WirePacket packet,
        uint charId,
        RuntimeState runtime,
        uint now,
        CancellationToken token)
    {
        if (ResolveSpecialChannelId(context) != UnknownForestChannelId)
            return;

        var scope = runtime.ResolveMeisterScope(context, charId);
        var ufState = scope.State;
        ushort currentArea = ResolveCurrentArea(context);
        bool resetFinished = packet.Opcode is 4 or 12 or 13 || (packet.Opcode == 36 && currentArea != 2);

        byte[] infoN2418;
        byte[]? replayN2419 = null;
        lock (ufState.SyncRoot)
        {
            if (resetFinished && ufState.UnknownForestState == 5)
            {
                ufState.UnknownForestState = 7;
                ufState.UnknownForestSubState = 0;
                ufState.UnknownForestCleared = false;
                ufState.LastUnknownForestRewardNotice = null;
                ufState.UnknownForestTownRewardPushedChars.Clear();
                ufState.Active = ActiveKind.None;
            }
            uint remain = ufState.UnknownForestState == 1
                ? ComputeRemainingSeconds(ufState.UnknownForestStartedAtUnix, now, UnknownForestLimitTimeSec)
                : 0u;
            infoN2418 = Client110AdvancedDungeonPackets.N2418UnknownForestInfo(
                ufState.UnknownForestState, ufState.UnknownForestSubState, remain);
            if (packet.Opcode is 35 or 120 or 143
                && ufState.UnknownForestState == 5
                && ufState.UnknownForestSubState != 2
                && ufState.LastUnknownForestRewardNotice is { } cached
                && ufState.UnknownForestTownRewardPushedChars.Add(charId))
            {
                replayN2419 = cached;
            }
        }

        if (replayN2419 is not null)
            await SendNoticeAsync(context, Client110AdvancedDungeonPackets.UnknownForestClearRewardNoticeOpcode, packet.Sequence, replayN2419, token);
        await SendNoticeAsync(context, Client110AdvancedDungeonPackets.UnknownForestInfoNoticeOpcode, packet.Sequence, infoN2418, token);
    }

    private static string DifficultyLabel(int difficulty) => difficulty switch
    {
        0 => "普通",
        1 => "冒险",
        _ => "勇士"
    };
}
