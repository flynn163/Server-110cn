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
        public async ValueTask<RouteResult> HandleRequestRaidInfoAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110BakalRaidPackets.ReadRequestRaidInfo(packet.Body);
            if (req.Mode == 1)
                await CaptureRecruitmentPreviewAsync(context, req.RaidId, token);
            else
                lock (_gate) _recruitmentPreviews.Remove(context.Session);
            await context.RecordResultAsync("Client110RaidInfoObserved", $"mode={req.Mode}; raidId={req.RaidId}");
            return new("Client110RaidInfoObserved", $"mode={req.Mode}; raidId={req.RaidId}");
        }

        private static bool IsExclusiveBakalDungeon(uint dungeonId)
            => dungeonId is >= 100003149u and <= 100003159u;

        private static bool IsCorridorDungeon(uint dungeonId)
            => dungeonId is >= 100003160u and <= 100003164u;

        private static bool IsDragonLadyDungeon(uint dungeonId)
            => dungeonId is 100003153u or 100003155u or 100003159u;

        private static bool IsGatekeeperDungeon(uint dungeonId)
            => dungeonId is 100003154u or 100003156u or 100003157u or 100003158u;

        private static bool IsDragonLordDungeon(uint dungeonId)
            => dungeonId is 100003150u or 100003151u or 100003152u;

        // 4 守门将(3154/3156/3157/3158)与 3 条龙(3150/3151/3152)在 PVF 中：
        // (0,0) 为击破后的安全补给通行房（内置补给 NPC 与跨格传送门），[LOCATION SPECIFIC XY] 为 Boss 战斗房；
        // 巴卡尔正殿(100003149)的 (0,0) 无意义，其入口为 (1,5)/(1,1)。
        private static bool HasSafeHubRoomAtOrigin(uint dungeonId)
            => IsGatekeeperDungeon(dungeonId) || IsDragonLordDungeon(dungeonId);

        private static bool IsSpecificEntryCoreBakalDungeon(uint dungeonId)
            => dungeonId is 100003149u or 100003150u or 100003151u or 100003152u
                or 100003154u or 100003156u or 100003157u or 100003158u;

        private static bool IsCoreBakalBossDefeatedLocked(BakalRaidInstance raid, uint dungeonId)
        {
            if (IsGatekeeperDungeon(dungeonId))
            {
                if (raid.PendingMiniBossRespawns.ContainsKey(dungeonId) || raid.ClearedDungeons.Contains(dungeonId))
                    return true;
                if (TryGetExistSymbolByDungeon(dungeonId, out uint existSym)
                    && raid.Symbols.TryGetValue(existSym, out uint existVal)
                    && existVal == 0u)
                {
                    return true;
                }
                return false;
            }
            if (IsDragonLordDungeon(dungeonId))
                return raid.ClearedDungeons.Contains(dungeonId);
            return false;
        }

        private static readonly (uint DungeonId, uint LocationId, uint AwakenSymbol)[] ThreeDragons =
        [
            (100003151u, 12u, SymbolSparazziAwaken), // 邪龙
            (100003150u, 26u, SymbolSkasaAwaken),    // 冰龙
            (100003152u, 40u, SymbolHismaAwaken)     // 狂龙
        ];

        private static readonly uint[] RevivalWaitSeconds = [15u, 30u, 45u, 60u];

        private const long LastBlowTimeoutSeconds = 180L;
        private static readonly (byte X, byte Y) LastBlowPresentationRoom = (1, 0);

        private static bool TryGetMemberParty(BakalRaidInstance raid, BakalMemberRecord? member, out BakalPartyState party)
        {
            if (member is { PartyIndex: >= 1 and <= 3 } && member.PartyIndex - 1 < raid.Parties.Length)
            {
                party = raid.Parties[member.PartyIndex - 1];
                return true;
            }
            party = null!;
            return false;
        }

        private static RouteContext? ResolveOnlineMemberContext(RouteContext anchor, Guid sessionId)
            => sessionId == anchor.Session.Id ? anchor : anchor.OnlinePeer(sessionId);

        private bool IsSlotOccupiedByActivePartyLocked(
            BakalRaidInstance raid,
            uint slot,
            Func<Guid, RouteContext?>? resolveMember = null)
        {
            if (HasPendingInvaderRoomLocked(raid, slot))
                return true;

            for (int i = 0; i < raid.Parties.Length; i++)
            {
                var party = raid.Parties[i];
                if (party.ActiveDungeonId != 0u && party.CurrentLocation == slot)
                    return true;
            }
            if (resolveMember is not null)
            {
                for (int i = 0; i < raid.Members.Count; i++)
                {
                    var peer = resolveMember(raid.Members[i].SessionId);
                    if (peer is null || !peer.Session.Snapshot.Active)
                        continue;
                    var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
                    if (peerRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Room.MapId: var roomMapId }
                        && MapIdToLocationSlot.TryGetValue(roomMapId, out uint peerSlot)
                        && peerSlot == slot)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static byte? ResolvePartyRecipientSlotLocked(BakalRaidInstance raid, BakalMemberRecord member)
        {
            if (member.PartyIndex is < 1 or > 3)
                return null;
            // 巴卡尔开团时会通过 N9 为 1~4 人有效分队统一建队（g_Party != null），
            // 因此即便是 1 人小队也必须写实际物理槽位，避免 N29 尾字节 0xFF 导致 0x49fbda0 拒发 C45。
            return member.PartySlot <= 3 ? member.PartySlot : null;
        }

        public async ValueTask ObserveGameplayTransitionAsync(
            WirePacket packet,
            RouteContext context,
            LocalDungeonState? beforeRun,
            RouteResult innerResult,
            CancellationToken token,
            bool hadTownRecoveryBefore = false,
            bool? partyLocationChanged = null)
        {
            switch (packet.Opcode)
            {
                case 2:
                    await OnPeerRegisteredAsync(context, token);
                    break;

                case 120 or 143:
                    await HandleTownEntrySyncAsync(packet.Sequence, context, token);
                    await FlushPendingRewardsIfReadyAsync(context, packet.Sequence, token);
                    break;

                case 16:
                    await HandleDungeonEnterObservedAsync(packet.Sequence, context, token);
                    break;

                case 37:
                    if (context.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Ready, Definition.Id: var loadedDungeonId }
                        && _dungeonsById.ContainsKey(loadedDungeonId))
                    {
                        await SyncPartyMemberLoadedN3Async(context, packet.Sequence, token);
                        if (innerResult.Outcome is "LocalDungeonLoaded" or "LocalDungeonLoadReplay")
                            ObserveLastStrikeLoaded(context);
                    }
                    break;

                case 45:
                    ReadOnlyMemory<byte> observedMoveRoomExt = packet.Body.Length >= Client110DungeonPackets.MoveRoomRequestBytes
                        ? packet.Body.AsMemory(100, Client110DungeonPackets.RoomExtensionBytes)
                        : default;
                    await HandleDungeonRoomMovedObservedAsync(packet.Sequence, context, token, partyLocationChanged, observedMoveRoomExt);
                    break;

                case 39 or 46 or 72 or 117:
                    if (packet.Opcode == 39)
                    {
                        if (beforeRun?.Definition?.Id == BakalPalaceDungeonId)
                        {
                            uint? obsActor = null;
                            try { obsActor = Client110DungeonPackets.ReadMonsterDeath(packet.Body).ActorKey; } catch { }
                            byte? callerSlot = null;
                            lock (_gate)
                            {
                                if (TryFindSessionRaidLocked(context.Session.Id, out var diagRaid)
                                    && diagRaid.FindMember(context.Session.Id) is { } diagMem)
                                    callerSlot = diagMem.PartySlot;
                            }
                            await context.RecordResultAsync("Client110BakalPalaceDiag",
                                $"stage=C39Observed; run={beforeRun.RunId:N}; room=({beforeRun.Room?.X ?? 255},{beforeRun.Room?.Y ?? 255}); slot={callerSlot}; actor={obsActor}; mod8={(obsActor is { } ak ? (int)(ak % ClientActorControlHostModulus) : -1)}; outcome={innerResult.Outcome}; detail={innerResult.Detail}");
                        }
                        if (innerResult.Outcome == "LocalDungeonCombatAccepted" && beforeRun is not null
                            && context.Session.Snapshot.Get<LocalDungeonState>() is { } committedRun
                            && Client110DungeonPackets.ReadMonsterDeath(packet.Body).ActorKey is <= ushort.MaxValue and var bossActor)
                        {
                            foreach (byte[] notice in BuildDragonLadyCleanupNotices(beforeRun, committedRun, (ushort)bossActor, packet.Sequence))
                                await context.SendAsync(notice, token);
                        }
                        await MirrorMonsterDeathToPartyPeersAsync(packet, context, beforeRun, innerResult, token);
                    }
                    await HandleDungeonProgressOrClearObservedAsync(packet.Sequence, context, beforeRun, innerResult, token);
                    if (packet.Opcode is 39 or 46)
                    {
                        await TryScheduleAutoEnterLastBlowAfterPalaceClearAsync(context, beforeRun, packet.Sequence, token);
                    }
                    if (packet.Opcode == 72)
                    {
                        if (innerResult.Outcome is ("LocalRevivalReturned" or "LocalDungeonSettlementExited")
                            && await TrySkipLastBlowByMemberExitAsync(context, beforeRun, packet.Sequence, token))
                            break;
                        await PropagateLeaderDungeonExitToFollowersAsync(context, beforeRun, token);
                        if (!await TryAutoEnterLastBlowOnPalaceExitAsync(context, beforeRun, packet.Sequence, token))
                        {
                            await HandleCampAreaSyncObservedAsync(packet.Sequence, context, token);
                            await FlushPendingRewardsIfReadyAsync(context, packet.Sequence, token);
                        }
                    }
                    break;

                case 40:
                    HandlePlayerDeathObserved(context, innerResult);
                    break;

                case 41:
                    if (innerResult.Outcome == "LocalRevivalRevived")
                        await HandleReviveUsedObservedAsync(packet.Sequence, context, token);
                    break;

                case 44:
                    if (innerResult.Outcome is "LocalPotionUsed" or "Client110PotionUsed")
                        await HandlePotionUsedObservedAsync(packet, context, token);
                    else
                        await RefreshEntryCostsIfChangedAsync(context, packet.Sequence, token);
                    break;

                case 18 or 21 or 22 or 26 or 95 or 160 or 510:
                    await RefreshEntryCostsIfChangedAsync(context, packet.Sequence, token);
                    break;

                case 35:
                    await HandleEndingCampReadyAsync(context, token);
                    if (hadTownRecoveryBefore)
                    {
                        var afterAcc = context.Session.Snapshot.Get<LocalAccountSnapshot>();
                        bool stillRecovering = afterAcc is not null
                            && context.Session.Snapshot.Get<LocalTownRecovery>()?.Current(afterAcc) == true;
                        if (!stillRecovering
                            && context.Session.Snapshot.Get<LocalChannelState>() is { Kind: LocalChannelKind.SpecialLobby, Position: { } campPos }
                            && campPos.Town == _options.TownId && campPos.Area is >= 2 and <= 4)
                        {
                            List<Guid> campRaidMembers = [];
                            byte campPartyIndex = 0;
                            lock (_gate)
                            {
                                if (TryFindSessionRaidLocked(context.Session.Id, out var campRaid)
                                    && campRaid.StateRaw is RaidStateRunning or RaidStateStandbyVote)
                                {
                                    campRaidMembers = campRaid.Members.Select(m => m.SessionId).ToList();
                                    if (campRaid.FindMember(context.Session.Id) is { PartyIndex: >= 1 and <= 3 } campMember)
                                        campPartyIndex = campMember.PartyIndex;
                                }
                            }
                            if (campRaidMembers.Count >= 2)
                                await BroadcastCampVisibilityAsync(context, campRaidMembers, campPos.Area, packet.Sequence, token);
                            if (campPartyIndex is >= 1 and <= 3)
                                await FlushPendingPartyRosterOnCampReturnAsync(context, campPartyIndex, packet.Sequence, token);
                        }
                    }
                    if (HasPendingRewards(context))
                        await FlushPendingRewardsIfReadyAsync(context, packet.Sequence, token);
                    await ReplayPendingClearResultIfReadyAsync(context, packet.Sequence, token);
                    break;

                case 36 or 42:
                    if (packet.Opcode == 42)
                    {
                        if (innerResult.Outcome == "LocalRevivalReturned"
                            && await TrySkipLastBlowByMemberExitAsync(context, beforeRun, packet.Sequence, token))
                            break;
                        await PropagateLeaderDungeonExitToFollowersAsync(context, beforeRun, token);
                        if (await TryAutoEnterLastBlowOnPalaceExitAsync(context, beforeRun, packet.Sequence, token))
                            break;
                    }
                    await HandleCampAreaSyncObservedAsync(packet.Sequence, context, token);
                    await FlushPendingRewardsIfReadyAsync(context, packet.Sequence, token);
                    await ReplayPendingClearResultIfReadyAsync(context, packet.Sequence, token);
                    break;
            }
        }

        private static (uint DungeonId, uint LocationId, uint AwakenSymbol)[] ResolveDragonAwakeOrder(BakalRaidInstance raid)
        {
            uint seed = raid.WireRaidId ^ unchecked((uint)raid.StartedAtUnixSec);
            return (seed % 6u) switch
            {
                0u => [ThreeDragons[0], ThreeDragons[1], ThreeDragons[2]],
                1u => [ThreeDragons[0], ThreeDragons[2], ThreeDragons[1]],
                2u => [ThreeDragons[1], ThreeDragons[0], ThreeDragons[2]],
                3u => [ThreeDragons[1], ThreeDragons[2], ThreeDragons[0]],
                4u => [ThreeDragons[2], ThreeDragons[0], ThreeDragons[1]],
                _ => [ThreeDragons[2], ThreeDragons[1], ThreeDragons[0]]
            };
        }
    }
}
