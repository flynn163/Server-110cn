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
    private static async ValueTask CommitMeisterClearRewardsAsync(
        MeisterScope scope,
        RouteContext senderContext,
        ushort sequence,
        RuntimeState runtime,
        uint now,
        CancellationToken token)
    {
        var meisterState = scope.State;
        lock (meisterState.SyncRoot)
        {
            if (meisterState.MeisterPhase2RewardGranted)
                return;
            meisterState.MeisterPhase2RewardGranted = true;
            meisterState.MeisterClearCounter++;
        }
        // 机械七战神 2 阶段 (400001392) 通关奖励已统一并入官方 4 选 1 真实翻牌 (Client110AdvancedClearCardPlanner / N35 + C71)，
        // 此处仅推进幂等标记并刷新周次统计，杜绝与翻牌重复双发。
        await RecordWeeklyUsageAndRefreshAsync(scope, senderContext, sequence, runtime, MeisterPhase1DungeonId, isRewardClear: true, token);
    }

    private static async ValueTask ReturnMeisterPhase1MembersToTownAsync(
        MeisterScope scope,
        RouteContext senderContext,
        ushort sequence,
        CancellationToken token)
    {
        for (int i = 0; i < scope.OnlineMembers.Count; i++)
        {
            var member = scope.OnlineMembers[i];
            var memberContext = member.Peer;
            var memberSession = memberContext.Session;
            if (!memberSession.Snapshot.Active)
                continue;

            var memberRun = memberSession.Snapshot.Get<LocalDungeonState>();
            if (memberRun is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: MeisterPhase1DungeonId })
                continue;

            LocalCharacter? returnedChar = null;
            try
            {
                if (memberRun.Phase == LocalDungeonPhase.Loading)
                    await memberSession.SubmitAsync(new LocalDungeonLoadedCommand(), token);
                var returnEffect = await memberSession.SubmitAsync(new LocalDungeonReturnCommand(), token);
                if (returnEffect.Outcome is LocalRevivalOutcome { Result: LocalRevivalStatus.Returned, Account.Selected: { } ch })
                    returnedChar = ch;
            }
            catch (NotSupportedException) { }
            catch (InvalidDataException) { }

            if (returnedChar is null)
                continue;

            var townActor = LocalEntryModule.View(returnedChar);
            byte[] areaBody = Client110EntryPackets.Area(townActor);
            byte[] townBody = Client110EntryPackets.Town(townActor);
            if (memberSession == senderContext.Session)
            {
                await SendNoticeAsync(senderContext, LocalEntryPackets.AreaOpcode, sequence, areaBody, token);
                await SendNoticeAsync(senderContext, LocalEntryPackets.TownOpcode, sequence, townBody, token);
            }
            else if (memberContext.TrySendBatch is not null)
            {
                byte[][] frames =
                [
                    PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, LocalEntryPackets.AreaOpcode, 0, areaBody),
                    PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, LocalEntryPackets.TownOpcode, 0, townBody)
                ];
                memberContext.TrySendBatchChunked(frames, () => memberSession.Snapshot.Active);
            }
        }
    }

    private static async ValueTask HandleMeisterExitAsync(
        MeisterScope scope,
        RouteContext context,
        ushort sequence,
        uint exitedDungeonId,
        bool wasCleared,
        RuntimeState runtime,
        uint now,
        CancellationToken token)
    {
        var meisterState = scope.State;
        switch (exitedDungeonId)
        {
            case MeisterPhase1DungeonId:
            {
                byte[]? info = null;
                lock (meisterState.SyncRoot)
                {
                    if (wasCleared)
                    {
                        if (!(meisterState.Active == ActiveKind.Meister && meisterState.MeisterPhase == 1 && meisterState.MeisterState == 2))
                        {
                            meisterState.Active = ActiveKind.Meister;
                            meisterState.MeisterPhase = 1;
                            meisterState.MeisterState = 2;
                            meisterState.MeisterPhase1Completed = true;
                            meisterState.MeisterPhase2RewardGranted = false;
                            if (meisterState.MeisterStartedAtUnix == 0)
                                meisterState.MeisterStartedAtUnix = now;
                            info = BuildMeisterInfo(meisterState, stateOverride: 2, now);
                        }
                    }
                    else if (meisterState.Active == ActiveKind.Meister && meisterState.MeisterPhase == 0)
                    {
                        // 1 阶段未击杀退图（非 C1735 主动放弃）：平稳推进至 2 阶段
                        meisterState.MeisterPhase = 1;
                        meisterState.MeisterState = 2;
                        meisterState.MeisterPhase1Completed = true;
                        meisterState.MeisterPhase2RewardGranted = false;
                        if (meisterState.MeisterStartedAtUnix == 0)
                            meisterState.MeisterStartedAtUnix = now;
                        info = BuildMeisterInfo(meisterState, stateOverride: 2, now);
                    }
                }
                if (info is not null)
                {
                    await BroadcastNoticesAsync(scope, context, sequence,
                        [(Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, info)], token);
                }
                break;
            }

            case MeisterPhase2DungeonId when wasCleared:
            {
                bool alreadyEnded;
                byte[]? info = null;
                lock (meisterState.SyncRoot)
                {
                    alreadyEnded = meisterState.Active == ActiveKind.None
                        && meisterState.MeisterPhase == 1
                        && meisterState.MeisterState == SemiRaidEndState;
                }
                if (!alreadyEnded)
                    await CommitMeisterClearRewardsAsync(scope, context, sequence, runtime, now, token);

                lock (meisterState.SyncRoot)
                {
                    alreadyEnded = meisterState.Active == ActiveKind.None
                        && meisterState.MeisterPhase == 1
                        && meisterState.MeisterState == SemiRaidEndState;
                    meisterState.MeisterPhase = 1;
                    meisterState.MeisterState = SemiRaidEndState;
                    meisterState.Active = ActiveKind.None;
                    // 注意：不可在此处重置 MeisterPhase2RewardGranted（由下次 C1986 / C2062 / 1->2 阶段切换负责复位），
                    // 避免多人依次发 C42/C72 退图时重复入队发放第二份通关奖励。
                    meisterState.ResetMeisterVoteLocked();
                    if (!alreadyEnded)
                        info = BuildMeisterInfo(meisterState, stateOverride: SemiRaidEndState, now, phaseOverride: 1, subStateOverride: SemiRaidClearSubState);
                }
                if (info is not null)
                {
                    await BroadcastNoticesAsync(scope, context, sequence,
                        [(Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, info)], token);
                }
                break;
            }

            case MeisterPhase2DungeonId when !wasCleared:
            {
                byte[]? info = null;
                lock (meisterState.SyncRoot)
                {
                    if (meisterState.Active == ActiveKind.Meister)
                    {
                        meisterState.Active = ActiveKind.None;
                        meisterState.MeisterPhase = -1;
                        meisterState.MeisterState = SemiRaidEndState;
                        meisterState.ResetMeisterVoteLocked();
                        info = BuildMeisterInfo(meisterState, stateOverride: SemiRaidEndState, now, phaseOverride: -1, subStateOverride: SemiRaidAbortSubState);
                    }
                }
                if (info is not null)
                {
                    await BroadcastNoticesAsync(scope, context, sequence,
                        [(Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, info)], token);
                }
                break;
            }
        }
    }

    private static byte[] BuildMeisterInfo(CharacterState state, int? stateOverride, uint now, int? phaseOverride = null, uint? remainTimeOverride = null, uint subStateOverride = 0u)
    {
        int effectiveState = stateOverride ?? state.MeisterState;
        int effectivePhase = phaseOverride ?? state.MeisterPhase;
        uint elapsed = 0u;
        uint remain = 0u;
        uint deadline = 0u;
        // DNF.exe 0x1415e0698 / 0x1415e288f / 0x1415e4607 实证：
        // N2181[+0x14] ([mgr+0x24]) 是「退图恢复惩罚截止 Unix 时间戳」，若 > GetServerUnixTime() 会立即触发黑白灰屏、
        // NPC 头顶「恢复时间 29:xx」且拦截进图弹窗「恢复期间，无法再次进入地下城」；正常作战必须始终为 0！
        if (remainTimeOverride is { } overrideRemain)
        {
            remain = overrideRemain;
            elapsed = 0u;
        }
        else if (effectiveState is not (4 or SemiRaidEndState or 6))
        {
            if (state.MeisterStartedAtUnix > 0 && effectiveState is 2 or 3)
            {
                elapsed = now >= state.MeisterStartedAtUnix ? now - state.MeisterStartedAtUnix : 0u;
                remain = elapsed >= 1800u ? 0u : 1800u - elapsed;
            }
            else
            {
                remain = 1800u;
                elapsed = 0u;
            }
        }

        return Client110AdvancedDungeonPackets.N2181MeisterInfo(
            phase: effectivePhase,
            state: effectiveState,
            subState: subStateOverride,
            remainTimeSec: remain,
            elapsedTimeSec: elapsed,
            enterDeadlineTs: deadline,
            flagA: (byte)(effectivePhase >= 1 ? 2 : 1),
            driverRole: 4,
            flagB: 0,
            memberRoles: state.MeisterMemberRoles,
            partProgress: state.MeisterPartProgress,
            clearedGrids: state.MeisterClearedGrids.ToArray(),
            securityLevel: state.MeisterSecurityLevel);
    }

    internal static ImmutableArray<(uint ItemId, uint Count)> BuildMeisterClearRewards(uint clearedBossCount)
        =>
        [
            (MeisterGoldenBerylItemId, 120u + clearedBossCount * 20u),
            (MeisterHarmoniousCrystalItemId, 80u + clearedBossCount * 15u),
            (MeisterMistCoreItemId, 100u)
        ];

    private static async ValueTask FlushPendingMeisterRewardsAsync(
        RouteContext context,
        ushort sequence,
        CharacterState state,
        RuntimeState runtime,
        CancellationToken token)
    {
        if (runtime.ItemTemplates is not { } templates)
            return;

        List<MeisterPendingReward>? batch = null;
        lock (state.SyncRoot)
        {
            if (state.PendingMeisterRewards.Count == 0 || !IsTownOrSpecialLobbyReadyForMail(context))
                return;
            batch = new List<MeisterPendingReward>(state.PendingMeisterRewards.Count);
            while (state.PendingMeisterRewards.Count > 0)
                batch.Add(state.PendingMeisterRewards.Dequeue());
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
                foreach (var (itemId, count) in reward.Items)
                {
                    if (itemId == 0 || count == 0 || templates.Get(itemId) is not { } tpl)
                        continue;
                    attachments.Add(Client110LegionPreBakalModule.BuildDirectRewardGrant(
                        tpl, count, now, optionLevelRule: null));
                }

                if (attachments.Count > 0)
                {
                    var priorAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                    var draft = new LocalSystemMailDraft(
                        "机械七战神实验室",
                        "机械七战神实验室通关奖励",
                        $"恭喜通关机械七战神实验室（击破领主：{reward.ClearedBossCount}/4），请查收材料奖励。",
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
                    // 模板库不包含任何候选材料时直接结束本批次，避免死循环重入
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
                    state.PendingMeisterRewards.Enqueue(reward);
            }
        }
    }
}
