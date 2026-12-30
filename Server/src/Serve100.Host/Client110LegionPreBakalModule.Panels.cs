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
    private static async ValueTask BroadcastLegionPanelsAsync(
        LegionPartyScope scope,
        RouteContext senderContext,
        ushort sequence,
        int channelType,
        RuntimeState runtime,
        CancellationToken token,
        (ushort Opcode, byte[] Body)? leadingNotice = null,
        bool onlyInLobby = false)
    {
        byte[]? panelNotice = null;
        ushort panelOpcode = 0;
        if (channelType == runtime.Catalog.Ispins.ChannelType)
        {
            panelOpcode = Client110LegionPreBakalPackets.IspinsInfoNoticeOpcode;
            panelNotice = BuildNotice2263(scope.AuthoritativeState, runtime.Catalog);
        }
        else if (channelType == runtime.Catalog.DimensionCloister.ChannelType)
        {
            panelOpcode = Client110LegionPreBakalPackets.DimensionCloisterInfoNoticeOpcode;
            panelNotice = BuildNotice2322(scope.AuthoritativeState, runtime.Catalog);
        }
        else if (channelType == runtime.Catalog.DuskyIsland.ChannelType)
        {
            panelOpcode = Client110LegionPreBakalPackets.DuskyIslandInfoNoticeOpcode;
            panelNotice = BuildNotice2468(scope.AuthoritativeState, runtime.Catalog);
        }

        foreach (var member in scope.OnlineMembers)
        {
            if (onlyInLobby && member.Context.Session != senderContext.Session
                && member.Context.Session.Snapshot.Get<LocalDungeonState>() is { Phase: not LocalDungeonPhase.Idle })
                continue;

            byte[] n2262 = BuildNotice2262(member.OwnState, runtime.Catalog, runtime.StrictGates, scope.AuthoritativeState);
            if (member.Context.Session == senderContext.Session)
            {
                if (leadingNotice is { } lead)
                    await SendNoticeFrameAsync(senderContext, lead.Opcode, sequence, lead.Body, token);
                await SendNoticeFrameAsync(senderContext, Client110LegionPreBakalPackets.LegionEntryCharacInfoNoticeOpcode, sequence, n2262, token);
                if (panelNotice is not null)
                    await SendNoticeFrameAsync(senderContext, panelOpcode, sequence, panelNotice, token);
                continue;
            }

            if (member.Context.TrySendBatch is { } enqueue)
            {
                var frames = new List<byte[]>(3);
                if (leadingNotice is { } lead)
                    frames.Add(EncodeNoticeFrame(lead.Opcode, 0, lead.Body));
                frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.LegionEntryCharacInfoNoticeOpcode, 0, n2262));
                if (panelNotice is not null)
                    frames.Add(EncodeNoticeFrame(panelOpcode, 0, panelNotice));
                enqueue(frames, () => member.Context.Session.Snapshot.Active);
            }
        }
    }

    private static async ValueTask BroadcastPreBakalPanelsAsync(
        LegionPartyScope scope,
        RouteContext senderContext,
        ushort sequence,
        RuntimeState runtime,
        CancellationToken token,
        bool includeCounts = false,
        byte[]? clearRewardN2292 = null)
    {
        var (info2290, gauge2291) = BuildPreBakalNotices(scope.AuthoritativeState, runtime);
        foreach (var member in scope.OnlineMembers)
        {
            if (member.Context.Session == senderContext.Session)
            {
                await SendNoticeFrameAsync(senderContext, Client110LegionPreBakalPackets.PreBakalInfoNoticeOpcode, sequence, info2290, token);
                await SendNoticeFrameAsync(senderContext, Client110LegionPreBakalPackets.PreBakalLocalGaugeNoticeOpcode, sequence, gauge2291, token);
                if (includeCounts)
                    await SendPreBakalCountNoticesAsync(senderContext, sequence, member.OwnState, runtime, token);
                if (clearRewardN2292 is not null)
                    await SendNoticeFrameAsync(senderContext, Client110LegionPreBakalPackets.PreBakalClearRewardNoticeOpcode, sequence, clearRewardN2292, token);
                continue;
            }

            if (member.Context.TrySendBatch is { } enqueue)
            {
                var frames = new List<byte[]>(5)
                {
                    EncodeNoticeFrame(Client110LegionPreBakalPackets.PreBakalInfoNoticeOpcode, 0, info2290),
                    EncodeNoticeFrame(Client110LegionPreBakalPackets.PreBakalLocalGaugeNoticeOpcode, 0, gauge2291)
                };
                if (includeCounts)
                {
                    var (n537, n1434) = BuildPreBakalCountFrames(member.OwnState, runtime);
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.DungeonEntryCountNoticeOpcode, 0, n537));
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.RaidClearCountNoticeOpcode, 0, n1434));
                }
                if (clearRewardN2292 is not null)
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.PreBakalClearRewardNoticeOpcode, 0, clearRewardN2292));
                enqueue(frames, () => member.Context.Session.Snapshot.Active);
            }
        }
    }

    private static byte[] BuildLegionTimerNotice(CharacterContentState state, uint legionType, RuntimeState runtime, bool initialize = true)
    {
        DateTimeOffset startedUtc;
        lock (state.SyncRoot)
        {
            if (legionType == (uint)Client110LegionType.Ispins)
                {
                startedUtc = state.IspinsStartedAtUtc ?? runtime.Clock();
                if (initialize)
                    state.IspinsStartedAtUtc = startedUtc;
            }
            else if (legionType == (uint)Client110LegionType.DimensionCloister)
                {
                startedUtc = state.CloisterStartedAtUtc ?? runtime.Clock();
                if (initialize)
                    state.CloisterStartedAtUtc = startedUtc;
            }
            else if (legionType == (uint)Client110LegionType.DuskyIsland)
                {
                startedUtc = state.DuskyStartedAtUtc ?? runtime.Clock();
                if (initialize)
                    state.DuskyStartedAtUtc = startedUtc;
            }
            else
                startedUtc = runtime.Clock();
        }
        uint startUnix = checked((uint)Math.Max(0L, startedUtc.ToUnixTimeSeconds()));
        return Client110LegionPreBakalPackets.Notice1474(Client110LegionPreBakalPackets.DefaultLegionTimerDurationSeconds, startUnix);
    }

    // -------------------------------------------------------------------------
    // Packet Builders From State
    // -------------------------------------------------------------------------

    private static byte[] BuildNotice2262(
        CharacterContentState state,
        Client110LegionBakalCatalog catalog,
        bool strictGates,
        CharacterContentState? progressState = null)
    {
        var progress = progressState ?? state;
        uint ispinsState;
        uint cloisterState;
        uint duskyState;
        short[] cloisterOrder;
        lock (progress.SyncRoot)
        {
            ispinsState = progress.IspinsState;
            cloisterState = progress.CloisterState;
            duskyState = progress.DuskyState;
            cloisterOrder = [.. progress.CloisterWeeklyBossOrder];
        }

        Client110LegionEntrySlot ispinsSlot;
        Client110LegionEntrySlot cloisterSlot;
        Client110LegionEntrySlot duskySlot;
        short[] ispinsOrder;
        short[] duskyOrder;

        lock (state.SyncRoot)
        {
            bool hideIspinsRewards = !strictGates && ispinsState is LegionContentStateIdle or LegionContentStateFinished;
            ispinsSlot = new Client110LegionEntrySlot(
                WeeklyEntryUsed: strictGates ? state.IspinsWeeklyEntryUsed : (ushort)0,
                Phase0RewardUsed: hideIspinsRewards ? (ushort)0 : state.IspinsPhaseRewardUsed[0],
                Phase1RewardUsed: hideIspinsRewards ? (ushort)0 : state.IspinsPhaseRewardUsed[1],
                Phase2RewardUsed: hideIspinsRewards ? (ushort)0 : state.IspinsPhaseRewardUsed[2],
                Phase3RewardUsed: hideIspinsRewards ? (ushort)0 : state.IspinsPhaseRewardUsed[3]);

            bool hideCloisterRewards = !strictGates && cloisterState is LegionContentStateIdle or LegionContentStateFinished;
            cloisterSlot = new Client110LegionEntrySlot(
                WeeklyEntryUsed: strictGates ? state.CloisterWeeklyEntryUsed : (ushort)0,
                Phase0RewardUsed: hideCloisterRewards ? (ushort)0 : state.CloisterPhaseRewardUsed[0],
                Phase1RewardUsed: hideCloisterRewards ? (ushort)0 : state.CloisterPhaseRewardUsed[1],
                Phase2RewardUsed: hideCloisterRewards ? (ushort)0 : state.CloisterPhaseRewardUsed[2],
                Phase3RewardUsed: hideCloisterRewards ? (ushort)0 : state.CloisterPhaseRewardUsed[3]);

            bool hideDuskyRewards = !strictGates && duskyState is LegionContentStateIdle or LegionContentStateFinished;
            duskySlot = new Client110LegionEntrySlot(
                WeeklyEntryUsed: strictGates ? state.DuskyWeeklyEntryUsed : (ushort)0,
                Phase0RewardUsed: hideDuskyRewards ? (ushort)0 : state.DuskyPhaseRewardUsed[0],
                Phase1RewardUsed: hideDuskyRewards ? (ushort)0 : state.DuskyPhaseRewardUsed[1],
                Phase2RewardUsed: hideDuskyRewards ? (ushort)0 : state.DuskyPhaseRewardUsed[2],
                Phase3RewardUsed: hideDuskyRewards ? (ushort)0 : state.DuskyPhaseRewardUsed[3]);

            ispinsOrder = [.. catalog.Ispins.DefaultWeeklyBossOrder];
            duskyOrder = [.. catalog.DuskyIsland.DefaultWeeklyBossOrder];
        }

        return Client110LegionPreBakalPackets.Notice2262(
            entrySlots: [ispinsSlot, cloisterSlot, duskySlot],
            weeklyBossOrder: [ispinsOrder, cloisterOrder, duskyOrder]);
    }

    private static byte[] BuildNotice2263(CharacterContentState state, Client110LegionBakalCatalog catalog)
    {
        lock (state.SyncRoot)
        {
            var dragons = new Client110LegionBossSlot[4];
            for (int i = 0; i < 4; i++)
                dragons[i] = new Client110LegionBossSlot(i, state.IspinsDragonStates[i]);

            var cards = new Client110IspinsOperCard[3];
            for (int i = 0; i < 3; i++)
            {
                var (operIdx, operParam) = state.IspinsOperCards[i];
                cards[i] = new Client110IspinsOperCard(
                    OperIndex: operIdx,
                    OperParam: operParam,
                    Field04: (ushort)(state.IspinsSelectedOper == i ? 1 : 0),
                    Field06: 0,
                    Pad07: 0);
            }

            return Client110LegionPreBakalPackets.Notice2263(
                usedRerollOrRetryCount: 0,
                activeOperSlot: (sbyte)Math.Clamp(state.IspinsSelectedOper, (short)-1, (short)2),
                contentState: state.IspinsState,
                subState: state.IspinsSubState,
                phaseIndex: state.IspinsPhaseIndex,
                field0F: state.IspinsState == LegionContentStateInProgress ? state.IspinsPhaseIndex : -1,
                dragonSlots: dragons,
                operationCards: cards,
                field4D: (ushort)Math.Clamp(state.IspinsUsedReroll, (short)0, short.MaxValue));
        }
    }

    private static byte[] BuildNotice2322(CharacterContentState state, Client110LegionBakalCatalog catalog)
    {
        lock (state.SyncRoot)
        {
            // DNF.exe 0xe412f2 按 boss_slots[phase_index].BossId 索引当前关卡 Boss，前 3 槽须严格按本周轮换顺序写入。
            var bosses = new Client110LegionBossSlot[5];
            var placed = new bool[5];
            int cursor = 0;
            for (int i = 0; i < 3; i++)
            {
                short bossIdx = state.CloisterWeeklyBossOrder[i];
                if (bossIdx is >= 0 and < 5 && !placed[bossIdx])
                {
                    bosses[cursor++] = new Client110LegionBossSlot(bossIdx, state.CloisterBossStates[bossIdx]);
                    placed[bossIdx] = true;
                }
            }
            for (int i = 0; i < 5 && cursor < 5; i++)
            {
                if (!placed[i])
                    bosses[cursor++] = new Client110LegionBossSlot(i, state.CloisterBossStates[i]);
            }

            var opers = new Client110CloisterOperSlot[4];
            for (int i = 0; i < 4; i++)
            {
                var tier = catalog.DimensionCloister.OperationTiers[i];
                var (operIdx, operParam) = state.CloisterOperCards[i];
                // DNF.exe 0x140e3e66e..0x140e3e6f2 + 真实 myresdimensioncloister.etc 实证：
                // - card.type == 3/8（速战速决 8 [type=3] / 超越之战 9 [type=8]）从 [slot+0x02] (OperParam) 读取数值；
                // - 其余卡片（明晰知觉 1 / 记忆激活 3 / 记忆扭曲 4 / 暗黑扩张 5 / 健忘症 6 [type=6] / 无精打采 7）从 [slot+0x04] (Field04) 读取数值，[slot+0x02] 为属性/目标索引(0)。
                bool usesSlot02 = operIdx is 8 or 9;
                opers[i] = new Client110CloisterOperSlot(
                    OperIndex: operIdx,
                    OperParam: usesSlot02 ? operParam : (short)0,
                    Field04: usesSlot02 ? (ushort)0 : unchecked((ushort)operParam),
                    // 110CN 0xe4941c 检查槽位 +6 的小端 WORD 是否为 1，再按 BossId 读取 [allow coin]。
                    // 当前卡池仅明晰知觉启用此表（卡隆 0、其余 2），次数由客户端资源提供。
                    Field06: operIdx == 1 ? (byte)1 : (byte)0,
                    Field07: 0,
                    TranscendenceOrState: tier.IsTranscendence ? (byte)1 : (byte)0,
                    Pad09: 0);
            }

            return Client110LegionPreBakalPackets.Notice2322(
                usedRetryOrRerollCount: state.CloisterUsedRetry,
                activeOperSlot: (sbyte)Math.Clamp(state.CloisterSelectedOper, (short)-1, (short)3),
                contentState: state.CloisterState,
                subState: state.CloisterSubState,
                phaseIndex: state.CloisterPhaseIndex,
                field0F: state.CloisterState == LegionContentStateInProgress ? state.CloisterPhaseIndex : -1,
                field13: -1,
                bossSlots: bosses,
                operationDifficultySlots: opers,
                field69: state.CloisterUsedReroll);
        }
    }

    private static byte[] BuildNotice2468(
        CharacterContentState state,
        Client110LegionBakalCatalog catalog,
        int? projectedPhase = null,
        (short OperIndex, short OperParam)? projectedPhaseCard = null,
        bool entering = false)
    {
        lock (state.SyncRoot)
        {
            int effectivePhase = Math.Clamp(projectedPhase ?? state.DuskyPhaseIndex, 0, 2);
            uint effectiveState = entering ? LegionContentStateInProgress : state.DuskyState;

            var bosses = new Client110LegionBossSlot[3];
            for (int i = 0; i < 3; i++)
            {
                int bossState = entering && i == effectivePhase && state.DuskyBossStates[i] < 2
                    ? 1
                    : state.DuskyBossStates[i];
                bosses[i] = new Client110LegionBossSlot(i, bossState);
            }

            // DNF.exe 0xACF920 (ApplyInfo_N2468) + 0xACD620 (ApplyDungeonVars) + 0xACFEE7 实证：
            // 1) +0x2f..+0x4c stageSlots[3] 遍历非零 OperIndex 推入 m_activeOpers，进图/切房写 c:operation_1..k，
            //    并取 m_activeOpers.back()->IsUnshackled() (0xAD67A0) 写入 c:is_unshackled（三图拉尔戈靠此变量进因果浓缩态并变身因果毁灭之拉尔戈）；
            //    因此仅 i <= effectivePhase 的已通关/当前已选阶段可填真实卡片 ID，待选或未来未达阶段必须填 Empty(OperIndex=0)。
            // 2) ST_OPER_SLOT (10B): +0x00 u16 OperIndex, +0x02 u8 IsLocked(0), +0x04 i16 OperParam ([card+0x110]), +0x08 u8 IsLiberation。
            var stageSlots = new Client110CloisterOperSlot[3];
            for (int i = 0; i < 3; i++)
            {
                (short stageCardId, short stageParam) = i > effectivePhase
                    ? default
                    : (i == effectivePhase && projectedPhaseCard is { OperIndex: > 0 } projected
                        ? projected
                        : state.DuskyStageSelectedCards[i]);
                bool isLibStage = stageCardId is >= 15 and <= 17;
                stageSlots[i] = stageCardId > 0
                    ? new Client110CloisterOperSlot(
                        OperIndex: stageCardId,
                        OperParam: 0,
                        Field04: unchecked((ushort)stageParam),
                        Field06: 0,
                        Field07: 0,
                        TranscendenceOrState: isLibStage ? (byte)1 : (byte)0,
                        Pad09: 0)
                    : new Client110CloisterOperSlot(OperIndex: 0, OperParam: 0, Field04: 0);
            }

            var opers = new Client110CloisterOperSlot[4];
            for (int i = 0; i < 4; i++)
            {
                var tier = catalog.DuskyIsland.OperationTiers[i];
                var (operIdx, operParam) = state.DuskyOperCards[i];
                opers[i] = new Client110CloisterOperSlot(
                    OperIndex: operIdx,
                    OperParam: 0,
                    Field04: unchecked((ushort)operParam),
                    Field06: 0,
                    Field07: 0,
                    TranscendenceOrState: tier.IsLiberation ? (byte)1 : (byte)0,
                    Pad09: 0);
            }

            return Client110LegionPreBakalPackets.Notice2468(
                selectedOperOrRetry: state.DuskyUsedRetry,
                activeOperSlot: (sbyte)Math.Clamp(state.DuskySelectedOper, (short)-1, (short)3),
                contentState: effectiveState,
                subState: state.DuskySubState,
                phaseIndex: effectivePhase,
                field0F: effectiveState == LegionContentStateInProgress ? effectivePhase : -1,
                field13: -1,
                bossSlots: bosses,
                stageSlots: stageSlots,
                operationDifficultySlots: opers,
                field77: state.DuskyUsedReroll);
        }
    }

    private static (byte[] Info2290, byte[] Gauge2291) BuildPreBakalNotices(CharacterContentState state, RuntimeState runtime, bool entering = false)
    {
        lock (state.SyncRoot)
        {
            uint projectedState = entering ? PreBakalStateInProgress : state.PreBakalState;
            uint remainSec = runtime.Catalog.PreBakal.TimeLimitSeconds;
            if (projectedState == PreBakalStateStarting)
            {
                remainSec = state.PreBakalCountdownSeconds > 0 ? state.PreBakalCountdownSeconds : 6u;
            }
            else if (projectedState == PreBakalStateInProgress && state.PreBakalStartedAtUtc is { } started)
            {
                long elapsed = Math.Max(0, (long)(runtime.Clock() - started).TotalSeconds);
                remainSec = elapsed >= remainSec ? 0u : checked((uint)(remainSec - elapsed));
            }

            var dragons = new Client110PreBakalDragonState[3];
            for (int i = 0; i < 3; i++)
            {
                var def = runtime.Catalog.PreBakal.ThreeDragons[i];
                dragons[i] = new Client110PreBakalDragonState(
                    DragonId: def.DragonId,
                    DragonState: state.PreBakalDragonStates[i],
                    CurrentValue: state.PreBakalDragonHp[i],
                    MaxValue: def.MaxGauge);
            }

            byte[] info = Client110LegionPreBakalPackets.Notice2290(
                state: projectedState,
                subStateOrFlag: state.PreBakalSubState,
                remainTimeSec: remainSec,
                moraleOrBuffGauge: state.PreBakalMoraleGauge,
                mazeGrid49: state.PreBakalMaze,
                threeDragons: dragons,
                // DNF.exe 0xe19a30: 剩余复活币 = [+0x498] (fieldF3) - [+0x494] (fieldF2)
                fieldF2: (byte)Math.Clamp(state.PreBakalReviveCoinsUsed, 0, byte.MaxValue),
                fieldF3: (byte)Math.Clamp(state.PreBakalReviveCoins, 1, byte.MaxValue),
                fieldF4: (uint)state.CountPreBakalDragonsKilled(),
                reenterCooldownEndTime: state.PreBakalReenterCooldownEndUnix,
                dragonExtraFlags3: state.PreBakalDragonExtraFlags,
                fieldFF: 0);

            byte[] gauge = Client110LegionPreBakalPackets.Notice2291(
                Math.Min(PreBakalMaxLocalGauge, state.PreBakalLocalGauges[0]),
                Math.Min(PreBakalMaxLocalGauge, state.PreBakalLocalGauges[1]),
                Math.Min(PreBakalMaxLocalGauge, state.PreBakalLocalGauges[2]));

            return (info, gauge);
        }
    }

    // -------------------------------------------------------------------------
    // Initial Channel Sync Helper (Channels 81 / 83 / 84 / 91)
    // -------------------------------------------------------------------------

    private static async ValueTask SyncSpecialChannelAsync(
        RouteContext context,
        ushort sequence,
        int channelType,
        LegionPartyScope scope,
        CharacterContentState ownState,
        RuntimeState runtime,
        CancellationToken token)
    {
        var authState = scope.AuthoritativeState;
        if (!IsInManagedDungeon(context, runtime.Catalog, out _))
        {
            lock (authState.SyncRoot)
                authState.ResetFinishedLegionIfNeeded(channelType, runtime.Catalog);
        }

        // 1. 推送 N108 合并后的活动开关（保留常规活动、战令 2520 及其截止时间与全天候常驻团本/军团开关，避免互相覆盖）
        uint? battlePassEndsAt = Client110FestivalItemsModule.ResolveActiveBattlePassEndsAt(runtime.BattlePass, runtime.Clock());
        await SendNoticeFrameAsync(
            context,
            Client110LegionPreBakalPackets.EventInfoNoticeOpcode,
            sequence,
            Client110FestivalItemsPackets.EventVisibility108(
                Client110FateTown.OpenEventIds(runtime.OpenEventIds, context.Client110Fate), battlePassEndsAt),
            token);

        // 2. 推送 N2262 (84B) 军团周入场与每周轮换 Boss 顺序
        await SendNoticeFrameAsync(
            context,
            Client110LegionPreBakalPackets.LegionEntryCharacInfoNoticeOpcode,
            sequence,
            BuildNotice2262(ownState, runtime.Catalog, runtime.EnforceWeeklyQuotas, authState),
            token);

        // 3. 按当前特殊频道推送专属状态面板
        if (channelType == runtime.Catalog.Ispins.ChannelType)
        {
            await SendNoticeFrameAsync(
                context,
                Client110LegionPreBakalPackets.IspinsInfoNoticeOpcode,
                sequence,
                BuildNotice2263(authState, runtime.Catalog),
                token);
        }
        else if (channelType == runtime.Catalog.DimensionCloister.ChannelType)
        {
            await SendNoticeFrameAsync(
                context,
                Client110LegionPreBakalPackets.DimensionCloisterInfoNoticeOpcode,
                sequence,
                BuildNotice2322(authState, runtime.Catalog),
                token);
        }
        else if (channelType == runtime.Catalog.DuskyIsland.ChannelType)
        {
            await SendNoticeFrameAsync(
                context,
                Client110LegionPreBakalPackets.DuskyIslandInfoNoticeOpcode,
                sequence,
                BuildNotice2468(authState, runtime.Catalog),
                token);
        }
        else if (channelType == runtime.Catalog.PreBakal.ChannelType)
        {
            await SendPreBakalCountNoticesAsync(context, sequence, ownState, runtime, token);
            var (info2290, gauge2291) = BuildPreBakalNotices(authState, runtime);
            await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.PreBakalInfoNoticeOpcode, sequence, info2290, token);
            await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.PreBakalLocalGaugeNoticeOpcode, sequence, gauge2291, token);
        }

        await context.RecordResultAsync("Client110SpecialChannelSynced", $"channel={channelType}");
    }

    private static (byte[] Notice537, byte[] Notice1434) BuildPreBakalCountFrames(
        CharacterContentState state,
        RuntimeState runtime)
    {
        byte remainingEntries;
        uint rewardUsed;
        lock (state.SyncRoot)
        {
            int limit = Math.Clamp((int)runtime.Catalog.PreBakal.WeeklyEntryLimit, 1, byte.MaxValue);
            int used = runtime.EnforceWeeklyQuotas ? state.PreBakalWeeklyEntryUsed : 0;
            remainingEntries = (byte)Math.Clamp(limit - used, 0, byte.MaxValue);
            rewardUsed = runtime.EnforceWeeklyQuotas && state.PreBakalWeeklyRewardClaimed ? 1u : 0u;
        }

        byte[] n537 = LocalEvildomWarPackets.Counters(runtime.Catalog.PreBakal.DungeonId, remainingEntries, remainingEntries);
        byte[] n1434 = Client110LegionPreBakalPackets.Notice1434SingleRaid(
            raidType: Client110BakalRaidPackets.RaidType,
            dailyClearCount: rewardUsed,
            weeklyClearCount: rewardUsed,
            subType: 0,
            subKind0Used: rewardUsed,
            subKind1Used: rewardUsed);
        return (n537, n1434);
    }

    private static async ValueTask SendPreBakalCountNoticesAsync(
        RouteContext context,
        ushort sequence,
        CharacterContentState state,
        RuntimeState runtime,
        CancellationToken token)
    {
        var (n537, n1434) = BuildPreBakalCountFrames(state, runtime);

        // N537 (0x219, 6B): 写入客户端 g_DungeonMgr+0xfee8，驱动开战面板“每周入场次数 X/3”与建队本地校验 (0x140e0dd50 -> 0x1448511d0)。
        await SendNoticeFrameAsync(
            context,
            Client110LegionPreBakalPackets.DungeonEntryCountNoticeOpcode,
            sequence,
            n537,
            token);

        // N1434 (0x59a, 28B): 写入客户端 g_RaidMgr+0x380，驱动开战面板“每周奖励次数 1/1” (0x140e19ae0 -> 0x1439b2c50(8,0,1))，避免未初始化返回 -1 导致显示 2/1。
        await SendNoticeFrameAsync(
            context,
            Client110LegionPreBakalPackets.RaidClearCountNoticeOpcode,
            sequence,
            n1434,
            token);
    }
}
