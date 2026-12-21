using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110BakalRaidModule
{
    public sealed partial class Client110BakalRaidCoordinator
    {
        /// <summary>
        /// 巴卡尔正殿转二阶段（C2069 -> (1,5)）延后过场发布：
        /// 等本小队所有共同迁入 (1,5) 的在线成员全部完成 FadeOut/CreateRoom 并上报 C37/C2072 进入 Ready（或 3 秒超时兜底）后，
        /// 再幂等广播 N570(Symbol 230 = 1) 与二阶段全团公告，避免过场视频抢跑慢端成员的房间加载。
        /// </summary>
        private async ValueTask PublishPendingPhase2TransitionIfReadyAsync(RouteContext context, ushort sequence, CancellationToken token)
        {
            var cur = context.Session.Snapshot.Get<LocalDungeonState>();
            if (cur is not { Phase: LocalDungeonPhase.Ready, Definition.Id: BakalPalaceDungeonId, Room: { X: 1, Y: 5 } })
                return;

            byte[]? phase2N570 = null;
            List<Guid> phase2BroadcastMembers = [];
            string? readyDiag = null;
            string? waitingDiag = null;
            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote
                    && raid.FindMember(context.Session.Id) is { } member
                    && TryGetMemberParty(raid, member, out var party)
                    && party.PendingPhase2PublishRunId == cur.RunId)
                {
                    var partyMembers = raid.GetPartyMembers(member.PartyIndex);
                    var readySlots = new List<string>(partyMembers.Count);
                    var waitingSlots = new List<string>(partyMembers.Count);

                    for (int i = 0; i < partyMembers.Count; i++)
                    {
                        var pm = partyMembers[i];
                        if (party.PendingPhase2ExpectedSessions.Count > 0
                            && !party.PendingPhase2ExpectedSessions.Contains(pm.SessionId))
                        {
                            continue;
                        }

                        if (pm.SessionId == context.Session.Id)
                        {
                            readySlots.Add($"slot{pm.PartySlot}:ch{pm.CharacterId}");
                            continue;
                        }

                        var peer = context.OnlinePeer(pm.SessionId);
                        if (peer is null || !peer.Session.Snapshot.Active)
                            continue;

                        var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
                        if (peerRun is null || peerRun.RunId != cur.RunId || peerRun.Phase == LocalDungeonPhase.Idle)
                            continue;

                        if (peerRun is { Phase: LocalDungeonPhase.Ready, Definition.Id: BakalPalaceDungeonId, Room: { X: 1, Y: 5 } })
                        {
                            readySlots.Add($"slot{pm.PartySlot}:ch{pm.CharacterId}");
                        }
                        else
                        {
                            waitingSlots.Add($"slot{pm.PartySlot}:ch{pm.CharacterId}({peerRun.Phase}@({peerRun.Room?.X ?? 255},{peerRun.Room?.Y ?? 255}))");
                        }
                    }

                    if (waitingSlots.Count == 0)
                    {
                        party.ClearPendingPhase2Publish();
                        raid.BakalPhase = 2;
                        readyDiag = string.Join(",", readySlots);
                        if (raid.Symbols.GetValueOrDefault(SymbolBakalPhase) == 0u)
                        {
                            raid.Symbols[SymbolBakalPhase] = 1u;
                            phase2N570 = BuildChangedSymbolsN570Locked(raid);
                            phase2BroadcastMembers = raid.Members.Select(m => m.SessionId).ToList();
                        }
                    }
                    else
                    {
                        waitingDiag = $"callerSlot={member.PartySlot}; ready=[{string.Join(",", readySlots)}]; waiting=[{string.Join(",", waitingSlots)}]";
                    }
                }
            }

            if (waitingDiag is not null)
            {
                await context.RecordResultAsync("Client110BakalPalaceDiag",
                    $"stage=Phase2WaitPeers; run={cur.RunId:N}; {waitingDiag}");
                return;
            }

            if (phase2N570 is not null)
            {
                await SendNoticeAsync(context, Client110BakalRaidPackets.SymbolsNoticeOpcode, sequence, phase2N570, token);
                BroadcastNoticeToMembers(context, phase2BroadcastMembers, Client110BakalRaidPackets.SymbolsNoticeOpcode, phase2N570);
                await context.RecordResultAsync("Client110BakalPhase2Published",
                    $"run={cur.RunId:N}; room=(1,5); trigger=all_ready; ready=[{readyDiag}]; members={phase2BroadcastMembers.Count}; n570Hex={Convert.ToHexString(phase2N570)}");
            }
        }

        private void SchedulePendingPhase2Timeout(
            RouteContext anchorContext,
            uint wireRaidId,
            byte partyIndex,
            Guid expectedRunId,
            CancellationTokenSource delayCts)
        {
            var ct = delayCts.Token;
            uint timeoutMs = Math.Max(1u, _options.Phase2PublishTimeoutMs);
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(timeoutMs), _clock, ct).ConfigureAwait(false);
                    byte[]? phase2N570 = null;
                    List<Guid> memberIds = [];
                    string timedOutSummary = string.Empty;
                    RouteContext? recordAnchor = null;

                    lock (_gate)
                    {
                        if (_raidsByWireId.TryGetValue(wireRaidId, out var raid)
                            && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote
                            && partyIndex is >= 1 and <= 3)
                        {
                            var party = raid.Parties[partyIndex - 1];
                            if (party.PendingPhase2PublishRunId == expectedRunId
                                && ReferenceEquals(party.PendingPhase2TimeoutCts, delayCts))
                            {
                                var partyMembers = raid.GetPartyMembers(partyIndex);
                                var pendingDesc = new List<string>(partyMembers.Count);
                                for (int i = 0; i < partyMembers.Count; i++)
                                {
                                    var pm = partyMembers[i];
                                    var peer = ResolveOnlinePeer(anchorContext, null, pm.SessionId);
                                    var peerRun = peer?.Session.Snapshot.Get<LocalDungeonState>();
                                    if (peerRun is not { Phase: LocalDungeonPhase.Ready, Definition.Id: BakalPalaceDungeonId, Room: { X: 1, Y: 5 } })
                                        pendingDesc.Add($"slot{pm.PartySlot}:ch{pm.CharacterId}");
                                }
                                timedOutSummary = string.Join(",", pendingDesc);
                                party.ClearPendingPhase2Publish();
                                raid.BakalPhase = 2;
                                if (raid.Symbols.GetValueOrDefault(SymbolBakalPhase) == 0u)
                                {
                                    raid.Symbols[SymbolBakalPhase] = 1u;
                                    phase2N570 = BuildChangedSymbolsN570Locked(raid);
                                    memberIds = raid.Members.Select(m => m.SessionId).ToList();
                                }
                                recordAnchor = ResolveOnlinePeer(anchorContext, null, anchorContext.Session.Id);
                            }
                        }
                    }

                    if (phase2N570 is not null && memberIds.Count > 0)
                    {
                        byte[][] frames =
                        [
                            EncodeNotice(Client110BakalRaidPackets.SymbolsNoticeOpcode, 0, phase2N570)
                        ];
                        for (int i = 0; i < memberIds.Count; i++)
                        {
                            var peer = ResolveOnlinePeer(anchorContext, null, memberIds[i]);
                            if (peer is null || !peer.Session.Snapshot.Active)
                                continue;
                            recordAnchor ??= peer;
                            if (peer.TrySendBatch is not null)
                            {
                                peer.TrySendBatchChunked(frames, () => peer.Session.Snapshot.Active);
                            }
                            else
                            {
                                for (int f = 0; f < frames.Length; f++)
                                    await peer.SendAsync(frames[f], CancellationToken.None).ConfigureAwait(false);
                            }
                        }
                        if (recordAnchor is not null)
                        {
                            await recordAnchor.RecordResultAsync("Client110BakalPhase2Published",
                                $"run={expectedRunId:N}; room=(1,5); trigger=timeout_3s; timedOut=[{timedOutSummary}]; members={memberIds.Count}; n570Hex={Convert.ToHexString(phase2N570)}").ConfigureAwait(false);
                        }
                    }
                }
                catch (OperationCanceledException) { }
                catch { }
            }, CancellationToken.None);
        }

        // N570 仅投递给正在进入正殿的队员。256 是客户端补丁使用的临时开场标记，不写入全团快照。
        private static byte[] HardOpeningNotice(bool enabled) =>
            Client110BakalRaidPackets.Symbols([new(SymbolHardOpening, enabled ? 1u : 0u)]);

        private async ValueTask<RouteResult?> TryDirectMovePartyToPalacePhase2Async(
            WirePacket packet,
            RouteContext context,
            LocalDungeonState currentRun,
            Client110BakalDungeonSyncRequest req,
            uint targetMapId,
            List<(RouteContext Peer, byte? Slot, LocalDungeonState Run, bool AlreadyOnTarget, bool AlreadyVisited)> onlinePeers,
            bool hardOpening,
            CancellationToken token)
        {
            BakalPartyProjectionSnapshot? partySnap = null;
            ImmutableDictionary<uint, ImmutableArray<LocalDungeonMonster>>? extraInvadersByMapId = null;
            byte? selfRecipientSlot = null;
            byte hostSlot = 0;
            int alignModulus = ClientActorControlHostModulus;
            int alignLeaderSlot = 0;

            lock (_gate)
            {
                if (!TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    || raid.StateRaw is not (RaidStateRunning or RaidStateStandbyVote)
                    || raid.FindMember(context.Session.Id) is not { PartyIndex: >= 1 and <= 3 } selfMember
                    || !TryGetMemberParty(raid, selfMember, out _))
                {
                    return null;
                }

                selfRecipientSlot = ResolvePartyRecipientSlotLocked(raid, selfMember);
                partySnap = CapturePartyProjectionLocked(raid, selfMember.PartyIndex);
                extraInvadersByMapId = BuildActiveInvaderExtraMonstersByMapIdLocked(raid);
                if (partySnap is { Members.Length: > 0 })
                {
                    var alignLeader = partySnap.Members.FirstOrDefault(m => m.PartySlot == partySnap.LeaderSlot)
                        ?? partySnap.Members[0];
                    hostSlot = partySnap.LeaderSlot;
                    alignLeaderSlot = alignLeader.PartySlot % ClientActorControlHostModulus;
                }
            }

            if (partySnap is null)
                return null;

            byte curDifficulty = currentRun.Definition?.Difficulty ?? 0;
            byte senderKeepStateMask = Client110DungeonPackets.DirectMoveKeepAllStateMask;
            if (currentRun.Phase == LocalDungeonPhase.Loading)
            {
                try { await context.Session.SubmitAsync(new LocalDungeonLoadedCommand(), token); }
                catch { }
            }
            if (TryGetSelectedCharacter(context) is { Gameplay.Initialized: true, Gameplay.Progression.Hp: 0 })
            {
                try
                {
                    await context.Session.SubmitAsync(new LocalRestoreTownVitalsCommand(), token);
                    senderKeepStateMask = (byte)(Client110DungeonPackets.DirectMoveKeepAllStateMask & ~0x02);
                }
                catch (NotSupportedException) { }
            }

            var ctx110 = Client110DungeonModule.WithBridgeFlag(context);
            await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(
                ctx110, packet.Sequence, quests: null, token, triggerLabel: "C2069 PalacePhase2Leader");

            LocalDungeonOutcome? enterOutcome = null;
            try
            {
                var selectEffect = await context.Session.SubmitAsync(
                    new LocalDungeonSelectCommand(BakalPalaceDungeonId) { DirectMoveReplaceActive = true },
                    token);
                if (selectEffect.Outcome is LocalDungeonOutcome
                    {
                        Result: LocalDungeonStatus.SelectorOpened or LocalDungeonStatus.SelectorAcknowledged
                    })
                {
                    var enterEffect = await context.Session.SubmitAsync(
                        new LocalDungeonEnterCommand(BakalPalaceDungeonId, NormalOptions: true, QuestHint: 0)
                        {
                            Difficulty = curDifficulty,
                            DirectMoveReplaceActive = true,
                            StartRoomOverride = ((byte)1, (byte)5),
                            AllowUnreachableStartRoom = true,
                            ExtraMonstersByMapId = extraInvadersByMapId,
                            ReplaceBossCode = BakalPalacePhase2MonsterCode,
                            ActorFirstAlignModulus = alignModulus,
                            ActorFirstAlignRemainder = alignLeaderSlot
                        },
                        token);
                    if (enterEffect.Outcome is LocalDungeonOutcome
                        {
                            Result: LocalDungeonStatus.EntryStarted or LocalDungeonStatus.EntryResumed
                        } committed)
                    {
                        enterOutcome = committed;
                    }
                }
            }
            catch (NotSupportedException)
            {
                return null;
            }

            if (enterOutcome is null)
            {
                if (context.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Selecting })
                {
                    try { await context.Session.SubmitAsync(new LocalDungeonSelectionReturnCommand(), token); }
                    catch { }
                }
                return null;
            }

            byte[] entryRoomExtension = req.Arg3 > 0 || req.Arg4 > 0
                ? Client110DungeonPackets.BuildRoomExtensionForSpawn(req.Arg3, req.Arg4, req.Arg5, req.Arg6)
                : [];

            var onlinePartyMembers = new List<(RouteContext Context, LocalCharacter Character)>(1 + onlinePeers.Count);
            if (TryGetSelectedCharacter(context) is { } senderChar)
                onlinePartyMembers.Add((context, senderChar));
            for (int i = 0; i < onlinePeers.Count; i++)
            {
                var peer = onlinePeers[i].Peer;
                if (peer.Session.Snapshot.Active && TryGetSelectedCharacter(peer) is { } peerChar)
                    onlinePartyMembers.Add((peer, peerChar));
            }
            bool multiPartyEntry = onlinePartyMembers.Count >= 2;

            if (multiPartyEntry)
            {
                for (int i = 0; i < onlinePartyMembers.Count; i++)
                {
                    await SendNoticeAsync(
                        ctx110,
                        3,
                        packet.Sequence,
                        LocalDungeonPackets.State(onlinePartyMembers[i].Character.Id),
                        token);
                }
            }
            await SendNoticeAsync(ctx110, 26, packet.Sequence, LocalPartyP2pPackets.Host(hostSlot), token);
            if (hardOpening)
                await SendNoticeAsync(ctx110, Client110BakalRaidPackets.SymbolsNoticeOpcode, packet.Sequence, HardOpeningNotice(true), token);
            await SendNoticeAsync(ctx110, 27, packet.Sequence, Client110DungeonPackets.DirectMoveN27(senderKeepStateMask), token);
            await Client110DungeonModule.SendEntryCoreAsync(
                enterOutcome,
                ctx110,
                packet.Sequence,
                acknowledgeEntry: false,
                token,
                recipientSlot: null,
                roomExtension: entryRoomExtension);
            if (multiPartyEntry)
            {
                for (int i = 0; i < onlinePartyMembers.Count; i++)
                {
                    await SendNoticeAsync(
                        ctx110,
                        3,
                        packet.Sequence,
                        LocalDungeonPackets.State(onlinePartyMembers[i].Character.Id),
                        token);
                }
            }

            var leaderRun = enterOutcome.Run;
            var sharedIdentity = new LocalDungeonPlanningIdentity(
                leaderRun.RunId, leaderRun.Seed, leaderRun.ActorFirst, leaderRun.StartedAtTimestamp);
            var admittedSessions = new List<Guid>(1 + onlinePeers.Count) { context.Session.Id };
            int movedPeers = 0;

            for (int i = 0; i < onlinePeers.Count; i++)
            {
                var peer = onlinePeers[i].Peer;
                if (!peer.Session.Snapshot.Active || peer.TrySendBatch is null)
                    continue;

                await DirectMoveFollowerIntoDungeonAsync(
                    context,
                    peer,
                    BakalPalaceDungeonId,
                    curDifficulty,
                    startRoomOverride: ((byte)1, (byte)5),
                    allowUnreachableStartRoom: true,
                    hostSlot: hostSlot,
                    peerRecipientSlot: null,
                    sharedIdentity: sharedIdentity,
                    extraInvadersByMapId: extraInvadersByMapId,
                    roomMapIdOverrides: null,
                    replaceBossCode: BakalPalacePhase2MonsterCode,
                    onlinePartyMembers: multiPartyEntry ? onlinePartyMembers : null,
                    isBakalKeepStateTarget: true,
                    token: token,
                    reservation: null,
                    entryRoomExtension: entryRoomExtension,
                    hardOpening: hardOpening ? true : null);

                if (peer.Session.Snapshot.Get<LocalDungeonState>() is { RunId: var pRunId } && pRunId == leaderRun.RunId)
                {
                    admittedSessions.Add(peer.Session.Id);
                    movedPeers++;
                }
            }

            byte[]? movedN2293 = null;
            List<Guid> raidMemberSessions = [];
            List<(Guid SessionId, uint RemainingPotionCount)> partyPotionSync = [];
            bool phase2Pending = false;
            uint phase2TimeoutWireRaidId = 0;
            byte phase2TimeoutPartyIndex = 0;
            CancellationTokenSource? phase2TimeoutCts = null;
            int diagPartySize = Math.Max(1, admittedSessions.Count);
            byte[]? diagActiveSlots = null;

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote
                    && raid.FindMember(context.Session.Id) is { } selfMember
                    && TryGetMemberParty(raid, selfMember, out var party))
                {
                    var pMembers = raid.GetPartyMembers(selfMember.PartyIndex);
                    diagPartySize = Math.Max(1, pMembers.Count);
                    diagActiveSlots = pMembers.Select(m => m.PartySlot).ToArray();

                    party.ActiveDungeonId = BakalPalaceDungeonId;
                    party.ResetCreatedRoomsForRun(leaderRun.RunId, ((byte)1, (byte)5), admittedSessions);
                    party.RoomGeneration++;
                    party.PendingPeerMovesBySession.Clear();
                    if (MapIdToLocationSlot.TryGetValue(targetMapId, out uint nextLoc))
                        party.CurrentLocation = nextLoc;

                    for (int i = 0; i < pMembers.Count; i++)
                    {
                        var pm = pMembers[i];
                        partyPotionSync.Add((pm.SessionId, pm.RemainingPotionCount));
                    }

                    if (raid.BakalPhase < 2
                        || raid.Symbols.GetValueOrDefault(SymbolBakalPhase) == 0u)
                    {
                        raid.BakalPhase = 2;
                        party.ClearPendingPhase2Publish();
                        party.PendingPhase2PublishRunId = leaderRun.RunId;
                        for (int i = 0; i < admittedSessions.Count; i++)
                            party.PendingPhase2ExpectedSessions.Add(admittedSessions[i]);
                        phase2TimeoutCts = new CancellationTokenSource();
                        party.PendingPhase2TimeoutCts = phase2TimeoutCts;
                        phase2TimeoutWireRaidId = raid.WireRaidId;
                        phase2TimeoutPartyIndex = selfMember.PartyIndex;
                        phase2Pending = true;
                    }

                    movedN2293 = BuildPartyInfoN2293(raid);
                    raidMemberSessions = raid.Members.Select(m => m.SessionId).ToList();
                }
            }

            if (phase2TimeoutCts is not null)
            {
                SchedulePendingPhase2Timeout(
                    context, phase2TimeoutWireRaidId, phase2TimeoutPartyIndex, leaderRun.RunId, phase2TimeoutCts);
            }

            if (partyPotionSync.Count > 0)
                await SyncPartyPotionCountsAsync(context, packet.Sequence, partyPotionSync, token);

            if (movedN2293 is not null)
            {
                await SendNoticeAsync(context, Client110BakalRaidPackets.PartyInfoNoticeOpcode, packet.Sequence, movedN2293, token);
                BroadcastNoticeToMembers(context, raidMemberSessions, Client110BakalRaidPackets.PartyInfoNoticeOpcode, movedN2293);
            }

            string p1Diag = FormatRunActorDiag(currentRun, diagPartySize, activePartySlots: diagActiveSlots);
            string p2Diag = FormatRunActorDiag(leaderRun, diagPartySize, activePartySlots: diagActiveSlots);
            await context.RecordResultAsync("Client110BakalPalaceDiag",
                $"stage=C2069Phase2DirectMove; hardOpening={hardOpening}; oldRun={currentRun.RunId:N}; newRun={leaderRun.RunId:N}; from=({currentRun.Room?.X ?? 255},{currentRun.Room?.Y ?? 255}); to=(1,5); spawn=({req.Arg3},{req.Arg4}); keepMask=0x{senderKeepStateMask:X2}; admitted={admittedSessions.Count}{p1Diag}{p2Diag}");
            await context.RecordResultAsync("Client110BakalAfterMoveMap",
                $"dgn={BakalPalaceDungeonId}; target=(1,5); slot={selfRecipientSlot}; peers={movedPeers}; phase2=True; phase2Pending={phase2Pending}; phase2Published=False; directMove=True{p2Diag}");
            return new("Client110BakalAfterMoveMap", $"dgn={BakalPalaceDungeonId}; target=(1,5); peers={movedPeers}");
        }

        /// <summary>
        /// 国服 bakal.etc [MOVE LAST BAKAL DUNGEON]：
        /// 100003149.dgn 配置了 [ignore default dungeon clear] + [reward card] 0，客户端击杀巴卡尔 2 阶段后只发 C46 不会自动发 C72。
        /// 收到 C39/C46 解锁 LastBlowPending 后安排宽容延迟（等待正殿同队全员收齐 C46 或最多 4500ms 兜底；单测设为 0 立即执行），
        /// 将攻坚团全部在线小队（红/黄/绿）无缝切入 100003165 最后一击演出副本，让全团都能共同观看过场。
        /// </summary>
        private async ValueTask TryScheduleAutoEnterLastBlowAfterPalaceClearAsync(
            RouteContext context,
            LocalDungeonState? beforeRun,
            ushort sequence,
            CancellationToken token)
        {
            uint dgnId = beforeRun?.Definition?.Id ?? context.Session.Snapshot.Get<LocalDungeonState>()?.Definition?.Id ?? 0u;
            if (dgnId != BakalPalaceDungeonId || !UsesLastBlowTransition)
                return;

            uint wireRaidId = 0;
            CancellationTokenSource? delayCts = null;
            uint delayMs = _options.LastBlowAutoEnterDelayMs;
            uint effectiveDelayMs = delayMs;
            bool shouldSchedule = false;

            lock (_gate)
            {
                if (!TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    || raid.StateRaw != RaidStateRunning
                    || !raid.LastBlowPending
                    || raid.ClearedDungeons.Contains(BakalFinalStrikeDungeonId))
                {
                    return;
                }

                raid.PalaceClearSettledSessions.Add(context.Session.Id);

                // 判断正殿击杀小队在线成员是否均已上报 C46，避免队长晚到 2s 的 C46 因提前切图而被拒
                bool allPalaceOnlineSettled = true;
                if (raid.FindMember(context.Session.Id) is { PartyIndex: >= 1 and <= 3 } selfMember)
                {
                    var partyMembers = raid.GetPartyMembers(selfMember.PartyIndex);
                    for (int i = 0; i < partyMembers.Count; i++)
                    {
                        var pm = partyMembers[i];
                        if (raid.PalaceClearSettledSessions.Contains(pm.SessionId))
                            continue;
                        var peer = ResolveOnlineMemberContext(context, pm.SessionId);
                        if (peer is not null
                            && peer.Session.Snapshot.Active
                            && peer.Session.Snapshot.Get<LocalDungeonState>() is { Definition.Id: BakalPalaceDungeonId, Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready })
                        {
                            allPalaceOnlineSettled = false;
                            break;
                        }
                    }
                }

                if (raid.LastBlowAutoEnterTriggered)
                {
                    // 若延迟任务仍在等待且此刻正殿小队已收齐全部 C46，缩短至 1000ms 尽快全团切入最后一击
                    if (delayMs > 0 && allPalaceOnlineSettled && raid.LastBlowTransitionCts is { } existingCts)
                    {
                        raid.LastBlowTransitionCts = null;
                        try { existingCts.Cancel(); } catch { }
                        try { existingCts.Dispose(); } catch { }
                        wireRaidId = raid.WireRaidId;
                        effectiveDelayMs = Math.Min(delayMs, 1000u);
                        delayCts = new CancellationTokenSource();
                        raid.LastBlowTransitionCts = delayCts;
                        shouldSchedule = true;
                    }
                    else
                    {
                        return;
                    }
                }
                else
                {
                    raid.LastBlowAutoEnterTriggered = true;
                    wireRaidId = raid.WireRaidId;
                    shouldSchedule = true;
                    if (delayMs > 0)
                    {
                        if (raid.LastBlowTransitionCts is { } oldCts)
                        {
                            try { oldCts.Cancel(); } catch { }
                            try { oldCts.Dispose(); } catch { }
                        }
                        effectiveDelayMs = allPalaceOnlineSettled
                            ? Math.Min(delayMs, 1200u)
                            : Math.Max(delayMs, 4500u);
                        delayCts = new CancellationTokenSource();
                        raid.LastBlowTransitionCts = delayCts;
                    }
                }
            }

            if (!shouldSchedule)
                return;

            if (delayMs == 0)
            {
                await TryAutoEnterLastBlowOnPalaceExitAsync(context, beforeRun, sequence, token, ignoreTriggeredGuard: true);
                return;
            }

            var ct = delayCts!.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(effectiveDelayMs), _clock, ct).ConfigureAwait(false);
                    RouteContext? anchor = null;
                    lock (_gate)
                    {
                        if (_raidsByWireId.TryGetValue(wireRaidId, out var activeRaid)
                            && activeRaid.StateRaw == RaidStateRunning
                            && activeRaid.LastBlowPending
                            && !activeRaid.ClearedDungeons.Contains(BakalFinalStrikeDungeonId))
                        {
                            if (ReferenceEquals(activeRaid.LastBlowTransitionCts, delayCts))
                                activeRaid.LastBlowTransitionCts = null;
                            anchor = ResolveOnlineMemberContext(context, context.Session.Id);
                            if (anchor is null)
                            {
                                foreach (var m in activeRaid.Members)
                                {
                                    var peer = ResolveOnlineMemberContext(context, m.SessionId);
                                    if (peer is not null)
                                    {
                                        anchor = peer;
                                        break;
                                    }
                                }
                            }
                        }
                    }
                    if (anchor is not null)
                    {
                        await TryAutoEnterLastBlowOnPalaceExitAsync(
                            anchor, beforeRun, sequence: 0, CancellationToken.None, ignoreTriggeredGuard: true).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) { }
                catch { }
            }, CancellationToken.None);
        }

        /// <summary>
        /// 任意攻坚队成员在最后一击（100003165）中按 ESC 返回城镇（发送 C42）时，
        /// 全团跳过副本内的最后一击演出，回到主营地后进入通关影片及后续奖励流程。
        /// </summary>
        private async ValueTask<bool> TrySkipLastBlowByMemberExitAsync(
            RouteContext context,
            LocalDungeonState? beforeRun,
            ushort sequence,
            CancellationToken token)
        {
            if (beforeRun?.Definition?.Id != BakalFinalStrikeDungeonId || !UsesLastBlowTransition)
                return false;

            var outbound = new List<(ushort Opcode, byte[] Body)>();
            List<Guid> memberSessions = [];
            uint clearedWireRaidId = 0;
            string actorName = "队员";

            lock (_gate)
            {
                if (!TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    || raid.StateRaw != RaidStateRunning
                    || !raid.LastBlowPending
                    || raid.ClearedDungeons.Contains(BakalFinalStrikeDungeonId))
                {
                    return false;
                }

                if (raid.FindMember(context.Session.Id) is { } selfMember && !string.IsNullOrWhiteSpace(selfMember.Name))
                    actorName = selfMember.Name;

                raid.LastBlowUnlockedUnixSec = 0;
                raid.ClearedDungeons.Add(BakalFinalStrikeDungeonId);
                raid.DungeonStates[BakalFinalStrikeDungeonId] = DungeonStateCleared;
                for (int i = 0; i < raid.Parties.Length; i++)
                {
                    if (raid.Parties[i].ActiveDungeonId == BakalFinalStrikeDungeonId)
                        raid.Parties[i].ActiveDungeonId = 0;
                }

                outbound.Add((Client110BakalRaidPackets.DungeonStatesNoticeOpcode, BuildDungeonStatesN572(raid)));
                CompleteRaidAndOpenAuctionLocked(raid, outbound, waitForEndingMovie: _options.EventDrivenEndingEnabled);

                clearedWireRaidId = raid.WireRaidId;
                memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                // 触发 C42 的当前成员刚刚由内层退图模块发出了 N23+N24，尚未发送 C35 落地营地 Stage==3，
                // 必须同步登记 PendingClearResultReplaySessions，确保其落地营地首个 C35 必弹翻牌界面。
                if (_options.EventDrivenEndingEnabled)
                {
                    if (IsEndingCampLocation(context.Session.Snapshot))
                        MarkEndingCampReturnSent(context);
                }
                else
                {
                    raid.PendingClearResultReplaySessions.Add(context.Session.Id);
                }
            }

            // 若触发者在非主营地区域（如待机室），确保其落点对齐主营地 Area 2
            var selfPos = context.Session.Snapshot.Get<LocalChannelState>()?.Position;
            if (!_options.EventDrivenEndingEnabled
                && (selfPos is null || selfPos.Town != _options.TownId || selfPos.Area != Client110BakalRaidPackets.MainBaseAreaId))
                await TeleportToCampAsync(context, Client110BakalRaidPackets.MainBaseAreaId, sequence, token);

            await FinishDungeonClearBroadcastAsync(
                context,
                sequence,
                outbound,
                memberSessions,
                raidJustCleared: true,
                clearedWireRaidId,
                killerPartySessions: null,
                kickKillerPartyFirst: true,
                token);

            await context.RecordResultAsync("Client110BakalLastBlowSkipped",
                $"actor={actorName}; raid={clearedWireRaidId}; members={memberSessions.Count}");
            return true;
        }

        /// <summary>
        /// 国服 bakal.etc [MOVE LAST BAKAL DUNGEON]：
        /// 当正殿小队击杀巴卡尔 (100003149) 解锁最后一击 (100003165) 后（由 C46 宽容延迟触发，或由 C72/C42 退图兜底），
        /// 将攻坚团全部有在线成员的小队（红/黄/绿，无论在正殿、营地还是其他副本）各自切入独立的 100003165 最后一击演出实例，
        /// 确保全团所有队伍均能看到过场动画。
        /// </summary>
        private async ValueTask<bool> TryAutoEnterLastBlowOnPalaceExitAsync(
            RouteContext context,
            LocalDungeonState? beforeRun,
            ushort sequence,
            CancellationToken token,
            bool ignoreTriggeredGuard = false)
        {
            uint dgnId = beforeRun?.Definition?.Id ?? context.Session.Snapshot.Get<LocalDungeonState>()?.Definition?.Id ?? 0u;
            if (dgnId != BakalPalaceDungeonId)
                return false;

            List<byte> targetParties = [];
            byte primaryPartyIndex = 0;

            lock (_gate)
            {
                if (!TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    || raid.StateRaw != RaidStateRunning
                    || !raid.LastBlowPending
                    || raid.ClearedDungeons.Contains(BakalFinalStrikeDungeonId)
                    || raid.FindMember(context.Session.Id) is not { } selfMember
                    || selfMember.PartyIndex is < 1 or > 3)
                {
                    return false;
                }

                primaryPartyIndex = selfMember.PartyIndex;
                if (!ignoreTriggeredGuard && raid.LastBlowAutoEnterTriggered)
                {
                    // 若延迟任务尚未落地，玩家主动按 C72/C42 退出时取消延迟并立即执行全团切图
                    if (raid.LastBlowTransitionCts is { } pendingCts)
                    {
                        raid.LastBlowTransitionCts = null;
                        try { pendingCts.Cancel(); } catch { }
                        try { pendingCts.Dispose(); } catch { }
                    }
                    else
                    {
                        return false;
                    }
                }
                else
                {
                    raid.LastBlowAutoEnterTriggered = true;
                }

                // 优先正殿击杀队，再把其余所有有在线成员且尚未进入 100003165 的攻坚小队（红/黄/绿）一并拉入
                byte[] orderedParties = primaryPartyIndex switch
                {
                    2 => [2, 1, 3],
                    3 => [3, 1, 2],
                    _ => [1, 2, 3]
                };
                for (int i = 0; i < orderedParties.Length; i++)
                {
                    byte pIdx = orderedParties[i];
                    var ps = raid.Parties[pIdx - 1];
                    if (ps.ActiveDungeonId == BakalFinalStrikeDungeonId)
                        continue;
                    if (raid.GetPartyMembers(pIdx).Count > 0)
                        targetParties.Add(pIdx);
                }
            }

            if (targetParties.Count == 0)
                return false;

            int enteredParties = 0;
            int totalFollowers = 0;
            byte? primaryLeaderSlot = null;
            for (int i = 0; i < targetParties.Count; i++)
            {
                byte pIdx = targetParties[i];
                ushort partySeq = pIdx == primaryPartyIndex ? sequence : (ushort)0;
                var (entered, followers, leaderSlot) = await EnterSinglePartyIntoLastBlowAsync(context, pIdx, partySeq, token);
                if (entered)
                {
                    enteredParties++;
                    totalFollowers += followers;
                    if (pIdx == primaryPartyIndex)
                        primaryLeaderSlot = leaderSlot;
                }
            }

            if (enteredParties == 0)
                return false;

            await context.RecordResultAsync("Client110BakalLastBlowAutoEntered",
                $"parties={enteredParties}; followers={totalFollowers}; slot={primaryLeaderSlot}");
            return true;
        }

        private async ValueTask<(bool Entered, int Followers, byte? LeaderSlot)> EnterSinglePartyIntoLastBlowAsync(
            RouteContext anchorContext,
            byte partyIndex,
            ushort sequence,
            CancellationToken token)
        {
            BakalPartyProjectionSnapshot? partySnap = null;
            List<(Guid SessionId, byte PartySlot)> followerPartySessions = [];
            Guid leaderSessionId = Guid.Empty;
            byte leaderPartySlot = 0;

            lock (_gate)
            {
                if (!TryFindSessionRaidLocked(anchorContext.Session.Id, out var raid)
                    || raid.StateRaw != RaidStateRunning
                    || !raid.LastBlowPending
                    || raid.ClearedDungeons.Contains(BakalFinalStrikeDungeonId)
                    || partyIndex is < 1 or > 3)
                {
                    return (false, 0, null);
                }

                var partyState = raid.Parties[partyIndex - 1];
                if (partyState.ActiveDungeonId == BakalFinalStrikeDungeonId)
                    return (false, 0, null);

                var partyMembers = raid.GetPartyMembers(partyIndex);
                if (partyMembers.Count == 0)
                    return (false, 0, null);

                partySnap = CapturePartyProjectionLocked(raid, partyIndex);
                BakalMemberRecord? leaderMember = partyMembers.FirstOrDefault(m => raid.IsPartyLeader(m));
                if (leaderMember is null || ResolveOnlineMemberContext(anchorContext, leaderMember.SessionId) is null)
                {
                    leaderMember = partyMembers.FirstOrDefault(m => ResolveOnlineMemberContext(anchorContext, m.SessionId) is not null);
                }
                if (leaderMember is null)
                    return (false, 0, null);

                leaderSessionId = leaderMember.SessionId;
                leaderPartySlot = leaderMember.PartySlot;
                for (int i = 0; i < partyMembers.Count; i++)
                {
                    if (partyMembers[i].SessionId != leaderSessionId)
                        followerPartySessions.Add((partyMembers[i].SessionId, partyMembers[i].PartySlot));
                }
            }

            var leaderCtx = ResolveOnlineMemberContext(anchorContext, leaderSessionId);
            if (leaderCtx is null || !leaderCtx.Session.Snapshot.Active)
                return (false, 0, null);

            bool useDirectAnchorSend = sequence != 0 && leaderCtx.Session == anchorContext.Session;
            ushort leaderSeq = useDirectAnchorSend ? sequence : (ushort)0;
            bool leaderCapturedMode = !useDirectAnchorSend && leaderCtx.TrySendBatch is not null;
            List<byte[]>? leaderBatch = leaderCapturedMode ? [] : null;
            RouteContext leaderSendCtx = leaderCapturedMode
                ? Client110DungeonModule.WithBridgeFlag(leaderCtx) with
                {
                    SendAsync = (frame, _) =>
                    {
                        leaderBatch!.Add(frame);
                        return ValueTask.CompletedTask;
                    }
                }
                : Client110DungeonModule.WithBridgeFlag(leaderCtx);

            if (leaderCtx.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading })
            {
                try { await leaderCtx.Session.SubmitAsync(new LocalDungeonLoadedCommand(), token); }
                catch { }
            }

            await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(
                leaderSendCtx, leaderSeq, quests: null, token, triggerLabel: "Bakal LastBlow AutoEnter");

            LocalDungeonOutcome? enterOutcome = null;
            try
            {
                var selectEffect = await leaderCtx.Session.SubmitAsync(
                    new LocalDungeonSelectCommand(BakalFinalStrikeDungeonId) { DirectMoveReplaceActive = true },
                    token);
                if (selectEffect.Outcome is LocalDungeonOutcome
                    {
                        Result: LocalDungeonStatus.SelectorOpened or LocalDungeonStatus.SelectorAcknowledged
                    })
                {
                    var enterEffect = await leaderCtx.Session.SubmitAsync(
                        new LocalDungeonEnterCommand(BakalFinalStrikeDungeonId, NormalOptions: true, QuestHint: 0)
                        {
                            Difficulty = 0,
                            DirectMoveReplaceActive = true,
                            StartRoomOverride = LastBlowPresentationRoom
                        },
                        token);
                    if (enterEffect.Outcome is LocalDungeonOutcome
                        {
                            Result: LocalDungeonStatus.EntryStarted or LocalDungeonStatus.EntryResumed
                        } committed)
                    {
                        enterOutcome = committed;
                    }
                }
            }
            catch (NotSupportedException)
            {
                return (false, 0, null);
            }

            if (enterOutcome is null)
                return (false, 0, null);

            var onlinePartyMembers = new List<(RouteContext Context, LocalCharacter Character)>(followerPartySessions.Count + 1);
            if (TryGetSelectedCharacter(leaderCtx) is { } leaderChar)
                onlinePartyMembers.Add((leaderCtx, leaderChar));
            for (int i = 0; i < followerPartySessions.Count; i++)
            {
                var peer = ResolveOnlineMemberContext(leaderCtx, followerPartySessions[i].SessionId);
                if (peer is null || !peer.Session.Snapshot.Active || TryGetSelectedCharacter(peer) is not { } peerChar)
                    continue;
                onlinePartyMembers.Add((peer, peerChar));
            }
            bool multiPartyEntry = followerPartySessions.Count > 0 && onlinePartyMembers.Count >= 2;
            byte? leaderRecipientSlot = null;

            if (partySnap is { Members.Length: >= 2 })
                await SendNoticeAsync(leaderSendCtx, 26, leaderSeq, LocalPartyP2pPackets.Host(partySnap.LeaderSlot), token);
            await SendNoticeAsync(leaderSendCtx, 27, leaderSeq, Client110DungeonPackets.EmptyN27(), token);
            await Client110DungeonModule.SendEntryCoreAsync(
                enterOutcome, leaderSendCtx, leaderSeq, acknowledgeEntry: false, token, recipientSlot: leaderRecipientSlot);
            if (multiPartyEntry)
            {
                for (int i = 0; i < onlinePartyMembers.Count; i++)
                    await SendNoticeAsync(leaderSendCtx, 3, leaderSeq, LocalDungeonPackets.State(onlinePartyMembers[i].Character.Id), token);
            }
            if (leaderCapturedMode && leaderBatch is { Count: > 0 })
                leaderCtx.TrySendBatchChunked(leaderBatch, () => leaderCtx.Session.Snapshot.Active);

            if (partySnap is not null)
            {
                lock (_gate)
                {
                    if (_raidsByWireId.TryGetValue(partySnap.WireRaidId, out var rAfter)
                        && partySnap.PartyIndex is >= 1 and <= 3)
                    {
                        var ps = rAfter.Parties[partySnap.PartyIndex - 1];
                        ps.ActiveDungeonId = BakalFinalStrikeDungeonId;
                        var initRoom = enterOutcome.Run.Room is { } ir ? ((byte X, byte Y)?)(ir.X, ir.Y) : null;
                        ps.ResetCreatedRoomsForRun(enterOutcome.Run.RunId, initRoom, onlinePartyMembers.Select(m => m.Context.Session.Id));
                    }
                }
            }

            if (followerPartySessions.Count > 0)
            {
                byte hostSlot = partySnap?.LeaderSlot ?? 0;
                var leaderRun = enterOutcome.Run;
                (byte X, byte Y)? leaderStartRoom = leaderRun.Room is { } room ? (room.X, room.Y) : null;
                var sharedIdentity = new LocalDungeonPlanningIdentity(
                    leaderRun.RunId, leaderRun.Seed, leaderRun.ActorFirst, leaderRun.StartedAtTimestamp);
                for (int i = 0; i < followerPartySessions.Count; i++)
                {
                    var (followerSessionId, followerPartySlot) = followerPartySessions[i];
                    var peer = ResolveOnlineMemberContext(leaderCtx, followerSessionId);
                    if (peer is null || !peer.Session.Snapshot.Active || peer.TrySendBatch is null)
                        continue;
                    await NormalizeMemberBeforeDirectMoveAsync(peer, sequence: 0, token, "BakalLastBlow FollowerPrecheck");
                    byte? peerRecipientSlot = null;
                    await DirectMoveFollowerIntoDungeonAsync(
                        leaderCtx, peer, BakalFinalStrikeDungeonId, difficulty: 0, startRoomOverride: leaderStartRoom,
                        allowUnreachableStartRoom: false,
                        hostSlot, peerRecipientSlot, sharedIdentity, extraInvadersByMapId: null,
                        roomMapIdOverrides: null,
                        replaceBossCode: null, onlinePartyMembers: multiPartyEntry ? onlinePartyMembers : null,
                        isBakalKeepStateTarget: false, token: token);
                }
            }

            await PublishBakalDungeonEnteredAsync(BakalFinalStrikeDungeonId, leaderSeq, leaderCtx, token);
            return (true, followerPartySessions.Count, leaderRecipientSlot);
        }
    }
}
