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
    private static async ValueTask BroadcastGaeBolgInfoAsync(
        MeisterScope scope,
        RouteContext senderContext,
        ushort sequence,
        CharacterState gbState,
        uint now,
        CancellationToken token,
        byte[]? rewardNoticeBefore = null,
        byte[]? rewardNoticeAfter = null)
    {
        byte[] senderInfo;
        var peerFrames = scope.OnlineMembers.Count > 1
            ? new List<(RouteContext Peer, byte[][] Frames)>(scope.OnlineMembers.Count - 1)
            : null;

        lock (gbState.SyncRoot)
        {
            senderInfo = BuildGaeBolgInfo(gbState, now, (uint)Math.Clamp(scope.SenderSlot, 0, 3));
            if (peerFrames is not null)
            {
                for (int i = 0; i < scope.OnlineMembers.Count; i++)
                {
                    var member = scope.OnlineMembers[i];
                    if (member.Peer.Session == senderContext.Session || member.Peer.TrySendBatch is null)
                        continue;
                    byte[] memberInfo = BuildGaeBolgInfo(gbState, now, (uint)Math.Clamp(member.PartySlot, 0, 3));
                    var list = new List<byte[]>(3);
                    if (rewardNoticeBefore is not null)
                        list.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, Client110AdvancedDungeonPackets.GaeBolgClearRewardNoticeOpcode, 0, rewardNoticeBefore));
                    list.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, Client110AdvancedDungeonPackets.GaeBolgInfoNoticeOpcode, 0, memberInfo));
                    if (rewardNoticeAfter is not null)
                        list.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, Client110AdvancedDungeonPackets.GaeBolgClearRewardNoticeOpcode, 0, rewardNoticeAfter));
                    peerFrames.Add((member.Peer, list.ToArray()));
                }
            }
        }

        if (rewardNoticeBefore is not null)
            await SendNoticeAsync(senderContext, Client110AdvancedDungeonPackets.GaeBolgClearRewardNoticeOpcode, sequence, rewardNoticeBefore, token);
        await SendNoticeAsync(senderContext, Client110AdvancedDungeonPackets.GaeBolgInfoNoticeOpcode, sequence, senderInfo, token);
        if (rewardNoticeAfter is not null)
            await SendNoticeAsync(senderContext, Client110AdvancedDungeonPackets.GaeBolgClearRewardNoticeOpcode, sequence, rewardNoticeAfter, token);

        if (peerFrames is not null)
        {
            for (int i = 0; i < peerFrames.Count; i++)
            {
                var (peer, frames) = peerFrames[i];
                peer.TrySendBatchChunked(frames, () => peer.Session.Snapshot.Active);
            }
        }
    }

    private static WirePacket TryRewriteGaeBolgEntryPacket(
        WirePacket packet,
        CharacterState gbState,
        uint now,
        uint charId)
    {
        if (packet.Opcode == 15 && packet.Body.Length is 4 or 6)
        {
            uint reqTarget = BinaryPrimitives.ReadUInt32LittleEndian(packet.Body);
            uint targetDungeon = reqTarget;
            lock (gbState.SyncRoot)
            {
                if (gbState.Active == ActiveKind.GaeBolg
                    && gbState.GaeBolgStage is >= 1 and <= 3
                    && reqTarget == GaeBolgStageDungeonIds[0])
                {
                    targetDungeon = GaeBolgStageDungeonIds[gbState.GaeBolgStage];
                }
            }
            if (targetDungeon != reqTarget)
            {
                byte[] rewritten = (byte[])packet.Body.Clone();
                BinaryPrimitives.WriteUInt32LittleEndian(rewritten, targetDungeon);
                return packet with { Body = rewritten };
            }
            return packet;
        }

        if (packet.Opcode == 16 && packet.Body.Length is 21 or 25)
        {
            uint reqDungeon = BinaryPrimitives.ReadUInt32LittleEndian(packet.Body);
            if (Array.IndexOf(GaeBolgStageDungeonIds, reqDungeon) < 0)
                return packet;

            byte reqDiff = packet.Body[4];
            uint targetDungeon = reqDungeon;
            byte targetDiff = reqDiff;
            lock (gbState.SyncRoot)
            {
                if (gbState.Active == ActiveKind.GaeBolg
                    && gbState.GaeBolgStage is >= 1 and <= 3
                    && reqDungeon == GaeBolgStageDungeonIds[0])
                {
                    targetDungeon = GaeBolgStageDungeonIds[gbState.GaeBolgStage];
                }

                if (gbState.GaeBolgDifficulty < GaeBolgUnselectedDifficulty)
                {
                    targetDiff = ResolveGaeBolgEffectiveDungeonDifficulty(targetDungeon, gbState.GaeBolgDifficulty);
                }
                else if (gbState.Active == ActiveKind.GaeBolg)
                {
                    // 仅计算目标难度与有效迷宫，切勿在 C16 真正入图前提前把 GaeBolgStage/GaeBolgState 改为 2，
                    // 避免入图失败污染状态机或导致入图后第 1622 行跳过 N2361 全队 HUD 广播。
                    uint fallbackDiff = Math.Min((uint)reqDiff, 3u);
                    targetDiff = ResolveGaeBolgEffectiveDungeonDifficulty(targetDungeon, fallbackDiff);
                }
            }

            if (targetDungeon != reqDungeon || targetDiff != reqDiff)
            {
                byte[] rewritten = (byte[])packet.Body.Clone();
                BinaryPrimitives.WriteUInt32LittleEndian(rewritten, targetDungeon);
                rewritten[4] = targetDiff;
                return packet with { Body = rewritten };
            }
        }

        return packet;
    }

    private static async ValueTask<RouteResult> HandleGaeBolgDirectMoveAsync(
        WirePacket packet,
        Client110DungeonDirectMoveRequest req,
        RouteContext context,
        uint charId,
        RuntimeState runtime,
        CancellationToken token)
    {
        async ValueTask<RouteResult> RejectAsync(string reason)
        {
            await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                Client110BakalRaidPackets.Ack2061DirectMoveRejected(4), token);
            return new("Client110GaeBolgDirectMoveRejected", reason);
        }

        var scope = runtime.ResolveMeisterScope(context, charId);
        var gbState = scope.State;
        if (Interlocked.CompareExchange(ref gbState.GaeBolgDirectMoveInProgress, 1, 0) != 0)
            return await RejectAsync("Another elevator admission is in progress");

        try
        {
            var senderSnapshot = context.Session.Snapshot;
            var senderRun = senderSnapshot.Get<LocalDungeonState>();
            uint targetDungeonId = LocalGaeBolgFloorTransition.NextDungeon(senderRun);
            if (senderRun is null || targetDungeonId == 0 || req.DungeonId != targetDungeonId)
                return await RejectAsync("The cleared elevator does not lead to the requested floor");

            int targetStageIdx = Array.IndexOf(GaeBolgStageDungeonIds, targetDungeonId);
            int prevStageIdx = targetStageIdx - 1;
            uint now = runtime.NowUnix();

            var members = scope.OnlineMembers.Select(member => (Member: member, Snapshot: member.Peer.Session.Snapshot)).ToArray();
            int currentStage;
            uint chosenDiff;
            lock (gbState.SyncRoot)
            {
                currentStage = gbState.GaeBolgStage;
                chosenDiff = currentStage == targetStageIdx
                    ? gbState.GaeBolgStageDiffs[targetStageIdx]
                    : gbState.GaeBolgDifficulty < GaeBolgUnselectedDifficulty
                        ? gbState.GaeBolgDifficulty
                        : Math.Min(req.Difficulty, 3u);
            }
            if (currentStage > targetStageIdx || chosenDiff >= GaeBolgUnselectedDifficulty)
                return await RejectAsync("The party no longer has this elevator destination");

            byte effectiveDiff = ResolveGaeBolgEffectiveDungeonDifficulty(targetDungeonId, chosenDiff);
            var destinationMembers = members
                .Where(row => row.Snapshot.Active && row.Snapshot.Get<LocalDungeonState>() is
                    { RunId: var runId, Definition: { Id: var id, Difficulty: var difficulty }, Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready }
                    && runId != Guid.Empty && id == targetDungeonId && difficulty == effectiveDiff)
                .Select(row => (Member: row.Member, Run: row.Snapshot.Get<LocalDungeonState>()!))
                .ToArray();

            LocalDungeonPlanningIdentity identity;
            bool retry = currentStage == targetStageIdx;
            if (retry)
            {
                if (destinationMembers.FirstOrDefault().Run is not { } existing
                    || destinationMembers.Any(row => row.Run.RunId != existing.RunId
                        || row.Run.Seed != existing.Seed || row.Run.ActorFirst != existing.ActorFirst))
                    return await RejectAsync("No single matching destination run is available to rejoin");

                identity = new(existing.RunId, existing.Seed, existing.ActorFirst, existing.StartedAtTimestamp);
            }
            else
            {
                if (destinationMembers.Length != 0)
                    return await RejectAsync("A different destination run is already active");
                int actorFirst = members.Max(row => row.Snapshot.Get<LocalDungeonActorSpace>()?.NextActor ?? 402);
                identity = new(Guid.NewGuid(), BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4)), actorFirst,
                    System.Diagnostics.Stopwatch.GetTimestamp());
            }

            var entered = new List<(MeisterScopeMember Member, LocalDungeonOutcome Outcome)>();
            bool sharedAdmission = senderRun.SharedPartyGeneration != Guid.Empty;
            if (sharedAdmission)
            {
                var player = LocalPartyIdentity.CaptureSelection(context.Session, context.ChannelId);
                var partyDungeons = runtime.PartyDungeons;
                var cohort = player is null ? null : partyDungeons?.For(player);
                if (player is null || partyDungeons is null || cohort is null
                    || cohort.Roster.Members.Any(member => members.All(row => row.Member.Peer.Session != member.Identity.Session)))
                    return await RejectAsync("The shared elevator requires the current online party");

                var result = await partyDungeons.ExecuteAsync(player,
                    new LocalDungeonEnterCommand(targetDungeonId, NormalOptions: true, QuestHint: 0)
                    {
                        Difficulty = effectiveDiff,
                        DirectMoveReplaceActive = true,
                        ExpectedPriorRun = senderRun
                    }, token);
                if (!result.Accepted || result.Status != "EntryStarted")
                    return await RejectAsync(result.Reason ?? $"Shared admission rejected for dungeon={targetDungeonId}");

                foreach (var projection in result.Members)
                {
                    var member = members.Single(row => row.Member.Peer.Session == projection.Identity.Session).Member;
                    entered.Add((member, (LocalDungeonOutcome)projection.Outcome));
                }
                context.ScheduleSharedDungeonLoading?.Invoke(context, entered[0].Outcome.Run.RunId);
            }
            else
            {
                var senderOutcome = await SubmitGaeBolgDirectEnterAsync(context.Session, senderRun, targetDungeonId,
                    effectiveDiff, identity, token);
                if (senderOutcome is null)
                    return await RejectAsync($"Admission rejected for dungeon={targetDungeonId}");
                entered.Add((scope.OnlineMembers.Single(member => member.Peer.Session == context.Session), senderOutcome));
            }

            if (!retry)
            {
                lock (gbState.SyncRoot)
                {
                    AwardGaeBolgStageScoreLocked(gbState, prevStageIdx);
                    gbState.Active = ActiveKind.GaeBolg;
                    gbState.GaeBolgStage = targetStageIdx;
                    gbState.GaeBolgState = 2;
                    gbState.GaeBolgSubState = 0;
                    gbState.GaeBolgStageCleared = false;
                    gbState.GaeBolgDifficulty = chosenDiff;
                    if (targetStageIdx == 3)
                        gbState.GaeBolgHerzCleared = false;
                    if (gbState.GaeBolgStartedAtUnix == 0)
                        gbState.GaeBolgStartedAtUnix = now;
                    bool needAssignDevices = gbState.GaeBolgStageDiffs[targetStageIdx] != chosenDiff
                        || gbState.GaeBolgSecurityDevices12[targetStageIdx * 3] < 0;
                    gbState.GaeBolgStageDiffs[targetStageIdx] = chosenDiff;
                    gbState.ClearGaeBolgAdviceCandidatesLocked();
                    if (needAssignDevices)
                        AssignGaeBolgStageSecurityDevicesLocked(gbState, targetStageIdx, chosenDiff,
                            now ^ charId ^ (uint)(targetStageIdx * 131));
                }
            }

            int pendingPeers = 0;
            foreach (var row in sharedAdmission ? [] : members)
            {
                var peer = row.Member.Peer.Session;
                if (peer == context.Session || destinationMembers.Any(destination => destination.Member.Peer.Session == peer))
                    continue;
                var peerRun = row.Snapshot.Get<LocalDungeonState>();
                if (!row.Snapshot.Active || peerRun is null || LocalGaeBolgFloorTransition.NextDungeon(peerRun) != targetDungeonId)
                {
                    pendingPeers++;
                    continue;
                }
                var peerOutcome = await SubmitGaeBolgDirectEnterAsync(peer, peerRun, targetDungeonId, effectiveDiff, identity, token);
                if (peerOutcome is null)
                    pendingPeers++;
                else
                    entered.Add((row.Member, peerOutcome));
            }

            // Release the native direct-move wait only after the sender's new run has committed.
            await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                Client110BakalRaidPackets.Ack2061DirectMoveAccepted(), token);
            var enteredMembers = entered.Select(row => row.Member).ToList();
            await BroadcastGaeBolgInfoAsync(scope with { OnlineMembers = enteredMembers }, context, packet.Sequence, gbState, now, token);
            var destinationRoster = enteredMembers.Concat(destinationMembers.Select(row => row.Member)).OrderBy(member => member.PartySlot).ToList();
            foreach (var (member, outcome) in entered)
            {
                var peerContext = Client110DungeonModule.WithBridgeFlag(member.Peer);
                ushort sequence = peerContext.Session == context.Session ? packet.Sequence : (ushort)0;
                // 电梯跨层属于副本内无缝跨图：严禁重发队友 N2 Mode0/PeerMode1（会重建 P2P 通道导致黑屏/闪退），
                // 首房 N29 尾字节固定为 0xFF（null），并在前后补发全员 N3 State，对齐巴卡尔跨图铁律。
                if (peerContext.Session == context.Session)
                {
                    await SendDirectMoveTeammateStatesAsync(peerContext, destinationRoster, sequence, token);
                    await SendNoticeAsync(peerContext, 27, sequence, Client110DungeonPackets.EmptyN27(), token);
                    await Client110DungeonModule.SendEntryCoreAsync(outcome, peerContext, sequence, acknowledgeEntry: false, token,
                        recipientSlot: null);
                    await SendDirectMoveTeammateStatesAsync(peerContext, destinationRoster, sequence, token);
                }
                else
                {
                    var peerFrames = new List<byte[]>();
                    var capture = peerContext with
                    {
                        SendAsync = (frame, _) =>
                        {
                            peerFrames.Add(frame);
                            return ValueTask.CompletedTask;
                        }
                    };
                    await SendDirectMoveTeammateStatesAsync(capture, destinationRoster, 0, token);
                    await SendNoticeAsync(capture, 27, 0, Client110DungeonPackets.EmptyN27(), token);
                    await Client110DungeonModule.SendEntryCoreAsync(outcome, capture, 0, acknowledgeEntry: false, token,
                        recipientSlot: null);
                    await SendDirectMoveTeammateStatesAsync(capture, destinationRoster, 0, token);
                    var targetRunId = outcome.Run.RunId;
                    if (peerContext.TrySendBatch is not null)
                    {
                        peerContext.TrySendBatchChunked(peerFrames, () => peerContext.Session.Snapshot.Active
                            && peerContext.Session.Snapshot.Get<LocalDungeonState>()?.RunId == targetRunId);
                    }
                    else if (peerContext.Session.Snapshot.Active)
                    {
                        try
                        {
                            foreach (var frame in peerFrames)
                                await peerContext.SendAsync(frame, CancellationToken.None);
                        }
                        catch { /* Isolate disconnected teammate socket failure from requester */ }
                    }
                }
            }

            return new(pendingPeers == 0 ? "Client110GaeBolgDirectMoved" : "Client110GaeBolgDirectMovePartial",
                $"stage={targetStageIdx},dungeon={targetDungeonId},diff={chosenDiff},effectiveDiff={effectiveDiff},pendingPeers={pendingPeers}");
        }
        finally
        {
            Volatile.Write(ref gbState.GaeBolgDirectMoveInProgress, 0);
        }
    }

    private static async ValueTask<LocalDungeonOutcome?> SubmitGaeBolgDirectEnterAsync(
        GameSession session,
        LocalDungeonState priorRun,
        uint targetDungeonId,
        byte effectiveDifficulty,
        LocalDungeonPlanningIdentity identity,
        CancellationToken token)
    {
        try
        {
            // The active floor retains the selector permissions. Submit only Enter so a rejected
            // destination can never replace the current run with a detached selector.
            var result = await session.SubmitAsync(
                new LocalDungeonEnterCommand(targetDungeonId, NormalOptions: true, QuestHint: 0)
                {
                    Difficulty = effectiveDifficulty,
                    DirectMoveReplaceActive = true,
                    ExpectedPriorRun = priorRun,
                    SharedIdentity = identity
                },
                token);
            return result.Outcome is LocalDungeonOutcome { Result: LocalDungeonStatus.EntryStarted } committed
                ? committed
                : null;
        }
        catch (Exception error) when (error is NotSupportedException or InvalidDataException or LocalEntryLeaseException
            || error is OperationCanceledException && !token.IsCancellationRequested)
        {
            return null;
        }
    }
    private static async ValueTask TryCommitGaeBolgF4ClearAsync(
        MeisterScope scope,
        RouteContext senderContext,
        ushort sequence,
        RuntimeState runtime,
        uint now,
        CancellationToken token)
    {
        var gbState = scope.State;
        byte[]? rewardN2362 = null;
        uint clearScore = 0;
        uint clearSeq = 0;
        var rewardsByCharacter = new Dictionary<uint, ImmutableArray<(uint ItemId, uint Count)>>();

        lock (gbState.SyncRoot)
        {
            if (gbState.GaeBolgF4Cleared)
                return;

            gbState.GaeBolgF4Cleared = true;
            gbState.Active = ActiveKind.GaeBolg;
            gbState.GaeBolgStage = 3;
            // DNF.exe 0xa93920 实证：state=3 + subState=1 播放胜利演出并触发客户端自动发送 C1645(1)
            gbState.GaeBolgState = 3;
            gbState.GaeBolgSubState = 1;
            AwardGaeBolgStageScoreLocked(gbState, 3);
            gbState.GaeBolgTotalScore = Math.Max(gbState.GaeBolgTotalScore, 400u);
            clearScore = gbState.GaeBolgTotalScore;
            gbState.GaeBolgClearCounter++;
            clearSeq = gbState.GaeBolgClearCounter;

            // 各成员单独抽取，通知、即时入包和失败重试共用本次结果。
            int tier = clearScore switch { >= 1100 => 3, >= 800 => 2, >= 600 => 1, _ => 0 };
            var memberRewards = new List<Client110GaeBolgMemberReward>(Math.Max(1, scope.OnlineMembers.Count));
            var seenSlots = new HashSet<byte>();
            for (int i = 0; i < scope.OnlineMembers.Count; i++)
            {
                byte slot = (byte)Math.Clamp(scope.OnlineMembers[i].PartySlot, 0, 3);
                if (!seenSlots.Add(slot))
                    continue;
                var member = scope.OnlineMembers[i];
                var actor = member.Peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
                var cards = runtime.ClearRewards?.Draw(Client110ClearContent.GaeBolg, tier,
                    actor?.Job ?? 0, actor?.Gameplay.Progression.GrowType ?? 0,
                    n => (uint)RandomNumberGenerator.GetInt32(checked((int)n)));
                ImmutableArray<(uint ItemId, uint Count)> items = cards is null
                    ? BuildGaeBolgClearRewards(clearScore)
                    : cards.Select(c => (c.Id, (uint)c.Count)).ToImmutableArray();
                rewardsByCharacter.Add(member.CharId, items);
                var category0 = items.Select(r => new Client110GaeBolgRewardItem(r.ItemId, r.Count)).ToImmutableArray();
                memberRewards.Add(new Client110GaeBolgMemberReward(
                    MemberSlotIndex: slot,
                    HasSpecialCardFlag: cards is null ? (byte)(tier > 0 ? 1 : 0) : cards.Max(c => c.Gold),
                    Categories: [category0, [], [], [], [], []]));
            }
            if (memberRewards.Count == 0)
            {
                memberRewards.Add(new Client110GaeBolgMemberReward(
                    MemberSlotIndex: 0,
                    HasSpecialCardFlag: 0,
                    Categories: [[], [], [], [], [], []]));
            }

            rewardN2362 = Client110AdvancedDungeonPackets.N2362GaeBolgClearReward(clearScore, memberRewards);
            gbState.LastGaeBolgRewardNotice = rewardN2362;
            gbState.GaeBolgTownRewardPushedChars.Clear();
        }

        // 全队每名成员在通关瞬间即原子直发入包落库 MySQL（彻底杜绝未回城前重启/掉线丢奖），
        // 若副本内提交因并发暂未成功，再退回 PendingGaeBolgRewards 等候区兜底重试。
        var deliveredChars = new HashSet<uint>();
        for (int i = 0; i < scope.OnlineMembers.Count; i++)
        {
            var member = scope.OnlineMembers[i];
            uint memberCharId = member.CharId;
            if (memberCharId == 0 || !deliveredChars.Add(memberCharId))
                continue;
            if (!rewardsByCharacter.TryGetValue(memberCharId, out var rewardItems)) continue;
            var immediateItems = rewardItems.Select(static r => (r.ItemId, r.Count, false)).ToImmutableArray();
            string deliveryKey = $"client110:gaebolg:{memberCharId}:{scope.StateKey}:{clearSeq}:{now}";
            ushort memberSeq = member.Peer.Session.Id == senderContext.Session.Id ? sequence : (ushort)0;
            bool ok = await TryDeliverDirectRewardImmediateAsync(
                member.Peer, memberSeq, deliveryKey,
                sender: "代号：盖波加",
                subject: "代号：盖波加通关奖励",
                body: $"恭喜完成代号：盖波加作战（总评分：{clearScore}），请查收能量核心奖励。",
                optionRuleContent: "gaebolg",
                difficulty: 0,
                items: immediateItems,
                runtime, token);
            if (!ok)
            {
                var ownState = runtime.GetOrCreate(memberCharId);
                lock (ownState.SyncRoot)
                    ownState.PendingGaeBolgRewards.Enqueue(new GaeBolgPendingReward(deliveryKey, clearScore, rewardItems));
            }
        }

        if (rewardN2362 is not null)
        {
            await BroadcastGaeBolgInfoAsync(scope, senderContext, sequence, gbState, now, token,
                rewardNoticeBefore: rewardN2362);
        }
        await RecordWeeklyUsageAndRefreshAsync(scope, senderContext, sequence, runtime, GaeBolgStageDungeonIds[3], isRewardClear: true, token);
    }

    private static async ValueTask ReturnPartyToGaeBolgWaitingAreaAsync(
        MeisterScope scope,
        RouteContext senderContext,
        ushort sequence,
        RuntimeState runtime,
        uint now,
        CancellationToken token)
    {
        var gbState = scope.State;
        byte[]? cachedN2362;
        lock (gbState.SyncRoot)
        {
            // DNF.exe 0xa93790 / 0xa94e36 实证：state=5 + subState=1 在等候区保活 0x22e 最终结算奖励窗口，绝不提前发 state=7 秒关弹窗
            gbState.Active = ActiveKind.None;
            gbState.GaeBolgState = 5;
            gbState.GaeBolgSubState = 1;
            cachedN2362 = gbState.LastGaeBolgRewardNotice;
        }

        for (int i = 0; i < scope.OnlineMembers.Count; i++)
        {
            var member = scope.OnlineMembers[i];
            var memberContext = member.Peer;
            var memberSession = memberContext.Session;
            if (!memberSession.Snapshot.Active)
                continue;

            bool isSender = memberSession == senderContext.Session;
            byte[] memberInfoN2361;
            lock (gbState.SyncRoot)
                memberInfoN2361 = BuildGaeBolgInfo(gbState, now, (uint)Math.Clamp(member.PartySlot, 0, 3));

            var memberRun = memberSession.Snapshot.Get<LocalDungeonState>();
            bool inGaeBolgF4 = memberRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var dgnId }
                && dgnId == GaeBolgStageDungeonIds[3];

            LocalCharacter? returnedChar = null;
            if (inGaeBolgF4)
            {
                try
                {
                    if (memberRun!.Phase == LocalDungeonPhase.Loading)
                        await memberSession.SubmitAsync(new LocalDungeonLoadedCommand(), token);
                    var returnEffect = await memberSession.SubmitAsync(new LocalDungeonReturnCommand(), token);
                    if (returnEffect.Outcome is LocalRevivalOutcome { Result: LocalRevivalStatus.Returned, Account.Selected: { } ch })
                        returnedChar = ch;
                }
                catch (NotSupportedException) { }
                catch (InvalidDataException) { }
            }

            if (isSender)
            {
                // 严格帧序：先 Area/Town 切回等候区 (170, 2)，再推 N2361(state=5, subState=1) 与 N2362；
                // 后续城镇落地 C35/C120/C143 会再补推一次 N2362，确保重建后的 0x22e 窗口切至 mode=4 翻牌结算页。
                if (returnedChar is not null)
                {
                    var waitingActor = LocalEntryModule.View(returnedChar) with
                    {
                        Town = (byte)CodeNameGaeBolgTownId,
                        Area = 2,
                        X = GaeBolgWaitingAreaX,
                        Y = GaeBolgWaitingAreaY,
                        Direction = 0
                    };
                    await SendNoticeAsync(senderContext, LocalEntryPackets.AreaOpcode, sequence, Client110EntryPackets.Area(waitingActor), token);
                    await SendNoticeAsync(senderContext, LocalEntryPackets.TownOpcode, sequence, Client110EntryPackets.Town(waitingActor), token);
                }
                await SendNoticeAsync(senderContext, Client110AdvancedDungeonPackets.GaeBolgInfoNoticeOpcode, sequence, memberInfoN2361, token);
                if (cachedN2362 is not null)
                    await SendNoticeAsync(senderContext, Client110AdvancedDungeonPackets.GaeBolgClearRewardNoticeOpcode, sequence, cachedN2362, token);
                await Client110DungeonModule.ProjectSpecialRewards110Async(senderContext, sequence, token);
                var ownState = runtime.GetOrCreate(member.CharId);
                await FlushPendingGaeBolgRewardsAsync(senderContext, sequence, ownState, runtime, token);
                continue;
            }

            if (memberContext.TrySendBatch is not null)
            {
                var frames = new List<byte[]>(4);
                if (returnedChar is not null)
                {
                    var waitingActor = LocalEntryModule.View(returnedChar) with
                    {
                        Town = (byte)CodeNameGaeBolgTownId,
                        Area = 2,
                        X = GaeBolgWaitingAreaX,
                        Y = GaeBolgWaitingAreaY,
                        Direction = 0
                    };
                    frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, LocalEntryPackets.AreaOpcode, 0, Client110EntryPackets.Area(waitingActor)));
                    frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, LocalEntryPackets.TownOpcode, 0, Client110EntryPackets.Town(waitingActor)));
                }
                frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, Client110AdvancedDungeonPackets.GaeBolgInfoNoticeOpcode, 0, memberInfoN2361));
                if (cachedN2362 is not null)
                    frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, Client110AdvancedDungeonPackets.GaeBolgClearRewardNoticeOpcode, 0, cachedN2362));
                memberContext.TrySendBatchChunked(frames, () => memberSession.Snapshot.Active);
            }
        }
    }

    private static async ValueTask HandleGaeBolgExitAsync(
        MeisterScope scope,
        RouteContext context,
        ushort sequence,
        uint exitedDungeonId,
        bool wasCleared,
        RuntimeState runtime,
        uint now,
        CancellationToken token)
    {
        var gbState = scope.State;
        int idx = Array.IndexOf(GaeBolgStageDungeonIds, exitedDungeonId);
        if (idx < 0)
            return;

        if (idx == 3 && wasCleared)
        {
            bool alreadyInWaitingRewardState;
            lock (gbState.SyncRoot)
                alreadyInWaitingRewardState = gbState.GaeBolgF4Cleared && gbState.GaeBolgState == 5;

            if (!alreadyInWaitingRewardState)
            {
                // 玩家通关 F4 后未走 C1645 而直接 C42/C72 退图：
                // 绝不可立即发 state=7 秒关 0x22e，必须进入 state=5, subState=1 并保留 N2362 供等候区弹出翻牌面板。
                await TryCommitGaeBolgF4ClearAsync(scope, context, sequence, runtime, now, token);
                byte[]? rewardN2362;
                lock (gbState.SyncRoot)
                {
                    gbState.Active = ActiveKind.None;
                    gbState.GaeBolgState = 5;
                    gbState.GaeBolgSubState = 1;
                    gbState.GaeBolgTownRewardPushedChars.Clear();
                    rewardN2362 = gbState.LastGaeBolgRewardNotice;
                }
                await BroadcastGaeBolgInfoAsync(scope, context, sequence, gbState, now, token,
                    rewardNoticeAfter: rewardN2362);
                await Client110DungeonModule.ProjectSpecialRewards110Async(context, sequence, token);
                return;
            }

            lock (gbState.SyncRoot)
            {
                gbState.ResetGaeBolgLocked();
                gbState.Active = ActiveKind.None;
            }
            await BroadcastGaeBolgInfoAsync(scope, context, sequence, gbState, now, token);
            await Client110DungeonModule.ProjectSpecialRewards110Async(context, sequence, token);
            return;
        }

        lock (gbState.SyncRoot)
        {
            if (idx < 3 && wasCleared)
            {
                AwardGaeBolgStageScoreLocked(gbState, idx);
                gbState.Active = ActiveKind.GaeBolg;
                gbState.GaeBolgStage = idx + 1;
                gbState.GaeBolgState = 2;
                gbState.GaeBolgSubState = 0;
                gbState.GaeBolgStageCleared = false;
                gbState.ClearGaeBolgAdviceCandidatesLocked();
            }
            else if (gbState.Active == ActiveKind.GaeBolg)
            {
                // 中途撤退/团灭回等候区：保留当前作战阶段供再次进门继续挑战当前区域，不退回第 1 区
                gbState.GaeBolgStage = Math.Max(gbState.GaeBolgStage, idx);
                gbState.GaeBolgState = 2;
                gbState.GaeBolgSubState = 0;
                gbState.GaeBolgStageCleared = false;
            }
        }
        await BroadcastGaeBolgInfoAsync(scope, context, sequence, gbState, now, token);
    }

    /// <summary>
    /// 映射盖波加阶段难度 (0..3) 为客户端 N28 / 服务端 LocalDungeonCatalog 一致的副本难度：
    /// F4 (100003325) PVF [difficulty maze] 0 0 0 1 1，且 codenamegaebolg.cos 规定 1/2 阶段打吉赛尔 (Maze 0)、
    /// 3/4 阶段打盖波加四面本体 (Maze 1)，故 F4 的 3 阶段(2)->3、4 阶段(3)->4 确保双端统一加载 Maze 1。
    /// </summary>
    internal static byte ResolveGaeBolgEffectiveDungeonDifficulty(uint dungeonId, uint gaeBolgDifficulty)
    {
        uint clamped = Math.Min(gaeBolgDifficulty, 3u);
        if (dungeonId == GaeBolgStageDungeonIds[3])
        {
            return clamped switch
            {
                0u => 0,
                1u => 1,
                2u => 3,
                _ => 4
            };
        }
        return (byte)clamped;
    }

    internal static uint ComputeGaeBolgStageScore(int stageIndex, uint difficulty)
    {
        int diffIdx = (int)Math.Min(difficulty, 3u);
        return stageIndex == 3 ? GaeBolgStageScoresF4[diffIdx] : GaeBolgStageScoresF1To3[diffIdx];
    }

    private static bool AwardGaeBolgStageScoreLocked(CharacterState state, int stageIndex)
    {
        if (stageIndex is < 0 or > 3 || state.GaeBolgStageScored[stageIndex])
            return false;
        state.GaeBolgStageScored[stageIndex] = true;
        uint recorded = state.GaeBolgStageDiffs[stageIndex];
        uint stageDiff = recorded < GaeBolgUnselectedDifficulty
            ? recorded
            : state.GaeBolgDifficulty < GaeBolgUnselectedDifficulty
                ? state.GaeBolgDifficulty
                : 0u;
        state.GaeBolgStageDiffs[stageIndex] = stageDiff;
        state.GaeBolgTotalScore += ComputeGaeBolgStageScore(stageIndex, stageDiff);
        return true;
    }

    private static void EnsureGaeBolgAdviceCandidatesLocked(CharacterState state, int partySlot, int stageSlot, uint seed)
    {
        int slotIdx = Math.Clamp(partySlot, 0, 3);
        int candBase = slotIdx * 3;
        if (state.GaeBolgAdviceCandidateStages[slotIdx] == stageSlot
            && state.GaeBolgAdviceCandidates[candBase] is >= 1u and <= 36u
            && state.GaeBolgAdviceCandidates[candBase + 1] is >= 1u and <= 36u
            && state.GaeBolgAdviceCandidates[candBase + 2] is >= 1u and <= 36u)
        {
            return;
        }

        // 收集该队员本人已选卡 ID 及其排斥的低阶同战神卡
        var blockedIds = new HashSet<uint>();
        var blockedMeisterLower = new Dictionary<int, byte>();
        for (int i = 0; i < 3; i++)
        {
            int chosen = state.GaeBolgMemberAdviceIds12[candBase + i];
            if (chosen <= 0)
                continue;
            blockedIds.Add((uint)chosen);
            for (int j = 0; j < GaeBolgAdvicePool.Length; j++)
            {
                if (GaeBolgAdvicePool[j].Id == (uint)chosen && GaeBolgAdvicePool[j].MeisterGroup >= 0)
                {
                    int group = GaeBolgAdvicePool[j].MeisterGroup;
                    byte grade = GaeBolgAdvicePool[j].Grade;
                    if (!blockedMeisterLower.TryGetValue(group, out byte prev) || grade > prev)
                        blockedMeisterLower[group] = grade;
                    break;
                }
            }
        }

        uint rng = seed == 0 ? 0x9E3779B9u : seed;
        uint NextRand()
        {
            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            return rng;
        }

        var usedIds = new HashSet<uint>();
        var usedMeisterGroups = new HashSet<int>();
        for (int slot = 0; slot < 3; slot++)
        {
            // 按 PVF [meister advice grade rate] 抽品级，再按 [creation rate] 加权抽取无冲突真实卡
            uint roll = NextRand() % 1_000_000u;
            byte preferredGrade = roll < GaeBolgAdviceGradeWeights[0] ? (byte)0
                : roll < GaeBolgAdviceGradeWeights[0] + GaeBolgAdviceGradeWeights[1] ? (byte)1
                : roll < GaeBolgAdviceGradeWeights[0] + GaeBolgAdviceGradeWeights[1] + GaeBolgAdviceGradeWeights[2] ? (byte)2
                : (byte)3;

            uint picked = PickAdviceFromPool(preferredGrade, usedIds, usedMeisterGroups, blockedIds, blockedMeisterLower, NextRand)
                ?? PickAdviceFromPool(null, usedIds, usedMeisterGroups, blockedIds, blockedMeisterLower, NextRand)
                ?? (uint)(slot + 1);

            state.GaeBolgAdviceCandidates[candBase + slot] = picked;
            usedIds.Add(picked);
            for (int j = 0; j < GaeBolgAdvicePool.Length; j++)
            {
                if (GaeBolgAdvicePool[j].Id == picked && GaeBolgAdvicePool[j].MeisterGroup >= 0)
                {
                    usedMeisterGroups.Add(GaeBolgAdvicePool[j].MeisterGroup);
                    break;
                }
            }
        }

        state.GaeBolgAdviceCandidateStages[slotIdx] = stageSlot;
        state.GaeBolgAdviceHighlightedIndices[slotIdx] = 0;
    }

    private static uint? PickAdviceFromPool(
        byte? gradeFilter,
        HashSet<uint> usedIds,
        HashSet<int> usedMeisterGroups,
        HashSet<uint> blockedIds,
        Dictionary<int, byte> blockedMeisterLower,
        Func<uint> nextRand)
    {
        uint totalWeight = 0;
        for (int i = 0; i < GaeBolgAdvicePool.Length; i++)
        {
            var e = GaeBolgAdvicePool[i];
            if (gradeFilter is { } g && e.Grade != g)
                continue;
            if (usedIds.Contains(e.Id) || blockedIds.Contains(e.Id))
                continue;
            if (e.MeisterGroup >= 0)
            {
                if (usedMeisterGroups.Contains(e.MeisterGroup))
                    continue;
                if (blockedMeisterLower.TryGetValue(e.MeisterGroup, out byte maxGrade) && e.Grade <= maxGrade)
                    continue;
            }
            totalWeight += e.Weight;
        }
        if (totalWeight == 0)
            return null;

        uint target = nextRand() % totalWeight;
        uint acc = 0;
        for (int i = 0; i < GaeBolgAdvicePool.Length; i++)
        {
            var e = GaeBolgAdvicePool[i];
            if (gradeFilter is { } g && e.Grade != g)
                continue;
            if (usedIds.Contains(e.Id) || blockedIds.Contains(e.Id))
                continue;
            if (e.MeisterGroup >= 0)
            {
                if (usedMeisterGroups.Contains(e.MeisterGroup))
                    continue;
                if (blockedMeisterLower.TryGetValue(e.MeisterGroup, out byte maxGrade) && e.Grade <= maxGrade)
                    continue;
            }
            acc += e.Weight;
            if (target < acc)
                return e.Id;
        }
        return null;
    }

    private static void AssignGaeBolgStageSecurityDevicesLocked(CharacterState state, int stageIndex, uint difficulty, uint seed)
    {
        if (stageIndex is < 0 or > 3)
            return;

        // PVF [difficulty info]: diff 0/1 -> 1 个, diff 2 -> 2 个, diff 3 -> 3 个安全装置，12 槽对应 4 阶段 × 3 槽
        int activeCount = difficulty switch
        {
            0u or 1u => 1,
            2u => 2,
            _ => 3
        };
        int baseOffset = stageIndex * 3;
        var used = new HashSet<int>();
        for (int i = 0; i < state.GaeBolgSecurityDevices12.Length; i++)
        {
            if (i >= baseOffset && i < baseOffset + 3)
                continue;
            if (state.GaeBolgSecurityDevices12[i] >= 0)
                used.Add(state.GaeBolgSecurityDevices12[i]);
        }

        int startCursor = (int)(seed % (uint)GaeBolgSecurityDevicePool.Length);
        for (int k = 0; k < 3; k++)
        {
            if (k >= activeCount)
            {
                state.GaeBolgSecurityDevices12[baseOffset + k] = -1;
                continue;
            }

            int chosen = GaeBolgSecurityDevicePool[(startCursor + k) % GaeBolgSecurityDevicePool.Length];
            for (int step = 0; step < GaeBolgSecurityDevicePool.Length; step++)
            {
                int candidate = GaeBolgSecurityDevicePool[(startCursor + k + step) % GaeBolgSecurityDevicePool.Length];
                if (used.Add(candidate))
                {
                    chosen = candidate;
                    break;
                }
            }
            state.GaeBolgSecurityDevices12[baseOffset + k] = chosen;
        }
    }

    internal static ImmutableArray<(uint ItemId, uint Count)> BuildGaeBolgClearRewards(uint totalScore)
    {
        var items = ImmutableArray.CreateBuilder<(uint ItemId, uint Count)>(2);
        uint coreCount = 100u + (Math.Clamp(totalScore, 400u, 1100u) / 100u) * 20u;
        items.Add((GaeBolgEnergyCoreItemId, coreCount));
        if (totalScore >= 1100u)
            items.Add((GaeBolgSuperCoreBoxItemId, 3u));
        else if (totalScore >= 800u)
            items.Add((GaeBolgSuperCoreBoxItemId, 2u));
        else if (totalScore >= 600u)
            items.Add((GaeBolgSuperCoreBoxItemId, 1u));
        return items.ToImmutable();
    }

    private static async ValueTask FlushPendingGaeBolgRewardsAsync(
        RouteContext context,
        ushort sequence,
        CharacterState state,
        RuntimeState runtime,
        CancellationToken token)
    {
        if (runtime.ItemTemplates is not { } templates)
            return;

        List<GaeBolgPendingReward>? batch = null;
        lock (state.SyncRoot)
        {
            if (state.PendingGaeBolgRewards.Count == 0 || !IsTownOrSpecialLobbyReadyForMail(context))
                return;
            batch = new List<GaeBolgPendingReward>(state.PendingGaeBolgRewards.Count);
            while (state.PendingGaeBolgRewards.Count > 0)
                batch.Add(state.PendingGaeBolgRewards.Dequeue());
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
                        tpl, count, now,
                        optionLevelRule: Client110LegionPreBakalModule.ResolveContentOptionLevelRule("gaebolg")));
                }

                if (attachments.Count > 0)
                {
                    var priorAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                    var draft = new LocalSystemMailDraft(
                        "代号：盖波加",
                        "代号：盖波加通关奖励",
                        $"恭喜完成代号：盖波加作战（总评分：{reward.TotalScore}），请查收能量核心奖励。",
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
                    state.PendingGaeBolgRewards.Enqueue(reward);
            }
        }
    }

    private static byte[] BuildGaeBolgInfo(CharacterState state, uint now, uint myPartySlot = 0)
    {
        bool running = state.GaeBolgState is 2 or 6;
        uint elapsed = 0u;
        uint remain = 0u;
        uint deadline = 0u;
        if (running)
        {
            if (state.GaeBolgStartedAtUnix > 0)
            {
                elapsed = now >= state.GaeBolgStartedAtUnix ? now - state.GaeBolgStartedAtUnix : 0u;
                remain = elapsed >= 1800u ? 0u : 1800u - elapsed;
                deadline = state.GaeBolgStartedAtUnix + 1800u;
            }
            else
            {
                remain = 1800u;
                deadline = now + 1800u;
            }
        }

        ReadOnlySpan<int> stageSecurityDevices = state.GaeBolgStage is >= 0 and <= 3
            ? state.GaeBolgSecurityDevices12.AsSpan(state.GaeBolgStage * 3, 3)
            : [-1, -1, -1];

        return Client110AdvancedDungeonPackets.N2361GaeBolgInfo(
            stageIndex: state.GaeBolgStage,
            state: state.GaeBolgState,
            subState: state.GaeBolgSubState,
            remainTimeSec: remain,
            currentDifficulty: state.GaeBolgDifficulty,
            totalScore: state.GaeBolgTotalScore,
            extraScoreOrRank: -1,
            retryCount: state.GaeBolgRetryCount,
            myPartySlot: Math.Min(myPartySlot, 3u),
            enterDeadlineTs: deadline,
            elapsedTimeSec: elapsed,
            isStageCleared: (byte)(state.GaeBolgStageCleared ? 1 : 0),
            isSpecialBossActive: (byte)(state.GaeBolgHerzCleared ? 1 : 0),
            stageDifficulties: state.GaeBolgStageDiffs,
            activeSecurityDevices: stageSecurityDevices,
            memberAdviceIds12: state.GaeBolgMemberAdviceIds12);
    }

    private static bool IsGaeBolgHerzDead(LocalDungeonState run, LocalDungeonDefinition def)
    {
        if (run.DeadActors.IsEmpty)
            return false;
        var bossRoom = def.Rooms.FirstOrDefault(r => r.X == def.BossX && r.Y == def.BossY);
        if (bossRoom is null || bossRoom.Monsters.IsDefaultOrEmpty)
            return false;
        ushort first = LocalDungeonNavigation.ActorBase(run with { Room = bossRoom });
        for (int i = 0; i < bossRoom.Monsters.Length; i++)
        {
            if (bossRoom.Monsters[i].Code == LocalDungeonCombatRules.GaeBolgHerzMonsterCode
                && run.DeadActors.Contains(checked((ushort)(first + i))))
            {
                return true;
            }
        }
        return false;
    }

    private static MeisterScopeMember? FindGaeBolgFameFailure(MeisterScope scope)
    {
        foreach (var member in scope.OnlineMembers)
        {
            var snapshot = member.Peer.Session.Snapshot;
            var account = snapshot.Get<LocalAccountSnapshot>();
            if (account?.Selected is not { } character
                || LocalActorProjection.ResolveClient110Fame(account, character, snapshot.Get<LocalAssetsSnapshot>()) < GaeBolgRequiredFame)
                return member;
        }
        return null;
    }

    private static async ValueTask<RouteResult> AnnounceGaeBolgFameFailureAsync(
        RouteContext context, ushort sequence, int memberSlot, CancellationToken token)
    {
        await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, sequence,
            LocalServerNoticePackets.Announcement($"队员名望不足，代号：盖波加需要冒险家名望 {GaeBolgRequiredFame:N0}。"), token);
        return new("Client110GaeBolgFameRejected", $"slot={memberSlot},required={GaeBolgRequiredFame}");
    }
}
