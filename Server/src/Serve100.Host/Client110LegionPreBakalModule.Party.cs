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
    // -------------------------------------------------------------------------
    // Party Scope & Multi-Member Synchronization Helpers
    // -------------------------------------------------------------------------

    private sealed record LegionPartyMemberContext(
        byte Slot,
        RouteContext Context,
        LocalAccountSnapshot Account,
        LocalCharacter Character,
        CharacterContentState OwnState);

    private sealed record LegionPartyScope(
        LocalPartyRoster? Roster,
        byte LeaderSlot,
        bool IsSenderLeader,
        CharacterContentState AuthoritativeState,
        List<LegionPartyMemberContext> OnlineMembers)
    {
        public bool IsMultiMemberParty => Roster is { Members.Length: > 1 };
    }

    private static LegionPartyScope ResolvePartyScope(
        RuntimeState runtime,
        RouteContext context,
        LocalAccountSnapshot account,
        LocalCharacter character)
    {
        var ownState = runtime.GetOrCreateState(account.Account, character.Id);
        if (runtime.Parties is { } parties
            && LocalPartyModule.CaptureScope(context.Session, context.ChannelId, ready: false) is { } identity
            && parties.For(identity) is { } roster)
        {
            var leaderMember = roster.Members.FirstOrDefault(m => m.Identity.Session.Id == roster.Leader);
            byte leaderSlot = leaderMember?.Slot ?? 0;
            var authoritativeState = runtime.GetOrCreatePartyState(roster.Generation);
            bool isSenderLeader = roster.Leader == context.Session.Id;

            var members = new List<LegionPartyMemberContext>(roster.Members.Length);
            foreach (var member in roster.Members.OrderBy(m => m.Slot))
            {
                if (member.Identity.Session == context.Session)
                {
                    members.Add(new(member.Slot, context, account, character, ownState));
                    continue;
                }

                var peer = context.OnlinePeer(member.Identity.Session.Id);
                if (peer is null || !peer.Session.Snapshot.Active || peer.ChannelId != context.ChannelId)
                    continue;
                var peerAccount = peer.Session.Snapshot.Get<LocalAccountSnapshot>();
                if (peerAccount is not { Selected: { } peerChar }
                    || !member.Identity.IsCurrent(ready: false))
                    continue;
                var peerState = runtime.GetOrCreateState(peerAccount.Account, peerChar.Id);
                members.Add(new(member.Slot, peer, peerAccount, peerChar, peerState));
            }

            if (members.Count == 0)
                members.Add(new(0, context, account, character, ownState));

            return new LegionPartyScope(roster, leaderSlot, isSenderLeader, authoritativeState, members);
        }

        lock (ownState.SyncRoot)
        {
            if (ownState.PreBakalState == PreBakalStateStarting
                && ownState.PreBakalSoloCountdownOwner is { } previousOwner
                && previousOwner != context.Session && !previousOwner.Snapshot.Active)
            {
                ownState.CancelPreBakalStartCountdownLocked();
                ownState.PreBakalState = PreBakalStateIdle;
                ownState.PreBakalSubState = 0;
            }
        }

        return new LegionPartyScope(
            Roster: null,
            LeaderSlot: 0,
            IsSenderLeader: true,
            AuthoritativeState: ownState,
            OnlineMembers: [new(0, context, account, character, ownState)]);
    }

    private static byte[] EncodeNoticeFrame(ushort opcode, ushort sequence, byte[] body)
        => PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, opcode, sequence, body);

    private static byte[] EncodeAckFrame(ushort opcode, ushort sequence, byte[] wireBody)
        => PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, sequence, wireBody);

    private static async ValueTask BroadcastAckToPartyAsync(
        LegionPartyScope scope,
        RouteContext senderContext,
        ushort senderSequence,
        ushort opcode,
        byte[] wireBody,
        CancellationToken token,
        bool onlyInLobby = false)
    {
        foreach (var member in scope.OnlineMembers)
        {
            if (onlyInLobby && member.Context.Session != senderContext.Session
                && member.Context.Session.Snapshot.Get<LocalDungeonState>() is { Phase: not LocalDungeonPhase.Idle })
                continue;

            if (member.Context.Session == senderContext.Session)
            {
                await SendAckFrameAsync(senderContext, opcode, senderSequence, wireBody, token);
                continue;
            }

            if (member.Context.TrySendBatch is { } enqueue)
            {
                byte[] frame = EncodeAckFrame(opcode, 0, wireBody);
                enqueue([frame], () => member.Context.Session.Snapshot.Active);
            }
        }
    }

    private static async ValueTask BroadcastNoticesToPartyAsync(
        LegionPartyScope scope,
        RouteContext senderContext,
        ushort sequence,
        IReadOnlyList<(ushort Opcode, byte[] Body)> notices,
        CancellationToken token)
    {
        if (notices.Count == 0)
            return;

        foreach (var member in scope.OnlineMembers)
        {
            if (member.Context.Session == senderContext.Session)
            {
                for (int i = 0; i < notices.Count; i++)
                    await SendNoticeFrameAsync(senderContext, notices[i].Opcode, sequence, notices[i].Body, token);
                continue;
            }

            if (member.Context.TrySendBatch is { } enqueue)
            {
                var frames = new byte[notices.Count][];
                for (int i = 0; i < notices.Count; i++)
                    frames[i] = EncodeNoticeFrame(notices[i].Opcode, 0, notices[i].Body);
                enqueue(frames, () => member.Context.Session.Snapshot.Active);
            }
        }
    }

    private static async ValueTask SyncPartyMemberLoadedN3Async(
        LegionPartyScope scope,
        RouteContext senderContext,
        ushort sequence,
        LocalCharacter senderCharacter,
        uint dungeonId,
        CancellationToken token)
    {
        if (!scope.IsMultiMemberParty || dungeonId == 0)
            return;

        byte[] selfStateFrame = EncodeNoticeFrame(3, 0, LocalDungeonPackets.State(senderCharacter.Id));
        foreach (var member in scope.OnlineMembers)
        {
            var peer = member.Context;
            if (peer.Session == senderContext.Session || !peer.Session.Snapshot.Active)
                continue;
            var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
            if (peerRun is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var peerDungeonId }
                || peerDungeonId != dungeonId)
                continue;

            await SendNoticeFrameAsync(senderContext, 3, sequence, LocalDungeonPackets.State(member.Character.Id), token);
            if (peer.TrySendBatch is not null)
                peer.TrySendBatchChunked([selfStateFrame], () => peer.Session.Snapshot.Active);
        }
    }

    private static async ValueTask MirrorRoomMoveToPartyPeersAsync(
        LegionPartyScope scope,
        RouteContext senderContext,
        uint dungeonId,
        byte roomX,
        byte roomY,
        CancellationToken token,
        ReadOnlyMemory<byte> roomExtension = default,
        (byte X, byte Y)? clearedSourceRoom = null)
    {
        if (!scope.IsMultiMemberParty || dungeonId == 0)
            return;

        foreach (var member in scope.OnlineMembers)
        {
            var peer = member.Context;
            if (peer.Session == senderContext.Session || !peer.Session.Snapshot.Active)
                continue;
            var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
            if (peerRun is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var peerDungeonId, Room: { X: var px, Y: var py } }
                || peerDungeonId != dungeonId
                || (px == roomX && py == roomY))
                continue;

            try
            {
                if (peerRun.Phase == LocalDungeonPhase.Loading)
                {
                    await peer.Session.SubmitAsync(new LocalDungeonLoadedCommand(), token);
                    peerRun = peer.Session.Snapshot.Get<LocalDungeonState>() ?? peerRun;
                }
                // 发起方所在旧房已清但队友服务端 ClearedRooms 滞后时先补齐清房状态，避免队友被 LocalDungeonNavigation.Destination 拒掉而裂房。
                if (clearedSourceRoom is { } clearedRoom
                    && peerRun.Room is { X: var curX, Y: var curY }
                    && curX == clearedRoom.X && curY == clearedRoom.Y
                    && !peerRun.ClearedRooms.Contains(clearedRoom))
                {
                    await peer.Session.SubmitAsync(new LocalDungeonSyncClearedRoomsCommand([clearedRoom], MarkDungeonCleared: false), token);
                    peerRun = peer.Session.Snapshot.Get<LocalDungeonState>() ?? peerRun;
                }
                var moveEffect = await peer.Session.SubmitAsync(
                    new LocalDungeonMoveCommand(roomX, roomY)
                    {
                        PartyFollower = peerRun.Death is not null,
                        ExtraRoomMonsters = senderContext.Client110RoomMonsters
                    },
                    token);
                if (moveEffect.Outcome is LocalDungeonOutcome { Result: LocalDungeonStatus.RoomStarted } movedOutcome
                    && peer.TrySendBatch is { } enqueue)
                {
                    var roomFrames = new List<byte[]>(4);
                    var capturePeer = Client110DungeonModule.WithBridgeFlag(peer) with
                    {
                        SendAsync = (frame, _) =>
                        {
                            var decoded = PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient);
                            if (!(decoded.Class == 1 && decoded.Opcode == 45))
                                roomFrames.Add(frame);
                            return ValueTask.CompletedTask;
                        }
                    };
                    byte? recipientSlot = member.Slot <= 3 ? member.Slot : null;
                    await Client110DungeonModule.SendRoomAsync(
                        movedOutcome,
                        capturePeer,
                        sequence: 0,
                        token,
                        recipientSlot: recipientSlot,
                        roomExtension: roomExtension);
                    if (roomFrames.Count > 0)
                        enqueue(roomFrames, () => peer.Session.Snapshot.Active);
                }
                else if (moveEffect.Outcome is LocalDungeonOutcome { Result: LocalDungeonStatus.Rejected } rejectedOutcome)
                {
                    await peer.RecordResultAsync(
                        "Client110LegionPartyMoveMirrorRejected",
                        $"dgn={dungeonId}; from=({px},{py}); to=({roomX},{roomY}); reason={rejectedOutcome.Reason}");
                }
            }
            catch (NotSupportedException) { }
            catch (InvalidDataException ex)
            {
                await peer.RecordResultAsync(
                    "Client110LegionPartyMoveMirrorFailed",
                    $"dgn={dungeonId}; from=({px},{py}); to=({roomX},{roomY}); err={ex.Message}");
            }
        }
    }

    private static async ValueTask<(RouteResult? Result, bool HandledIndividual, ReadOnlyMemory<byte> RoomExtension, (byte X, byte Y)? ClearedSourceRoom)> TryHandleManagedPartyMoveRoomAsync(
        LegionPartyScope scope,
        WirePacket packet,
        RouteContext context,
        CancellationToken token)
    {
        if (!scope.IsMultiMemberParty)
            return default;

        var runBefore = context.Session.Snapshot.Get<LocalDungeonState>();
        if (runBefore is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition: { } definition })
            return default;

        Client110MoveRoomRequest move;
        try
        {
            move = Client110DungeonPackets.ReadMoveRoom(packet.Body);
        }
        catch (ProtocolException)
        {
            return default;
        }

        ReadOnlyMemory<byte> moveRoomExtension = move.RoomExtension.Length == Client110DungeonPackets.RoomExtensionBytes
            ? move.RoomExtension.AsMemory()
            : default;

        byte? selfSlot = null;
        foreach (var member in scope.OnlineMembers)
        {
            if (member.Context.Session == context.Session)
            {
                if (member.Slot <= 3)
                    selfSlot = member.Slot;
                break;
            }
        }
        if (selfSlot is not { } moverSlot)
            return default;

        (byte X, byte Y)? clearedSourceRoom = runBefore.Room is { } beforeRoom
            && (runBefore.ClearedRooms.Contains((beforeRoom.X, beforeRoom.Y))
                || !beforeRoom.Monsters.Any(m => m.BlocksRoom))
            ? (beforeRoom.X, beforeRoom.Y)
            : null;

        var ctx110 = Client110DungeonModule.WithBridgeFlag(context);
        try
        {
            await Client110AvatarAutoPickup.SweepBeforeRoomMoveLockedAsync(ctx110, token);
            var effect = await context.Session.SubmitAsync(
                new LocalDungeonMoveCommand(move.X, move.Y)
                {
                    Layer = move.Layer,
                    Sequence = packet.Sequence,
                    ExtraRoomMonsters = context.Client110RoomMonsters
                },
                token);
            if (effect.Outcome is not LocalDungeonOutcome outcome)
                return default;

            switch (outcome.Result)
            {
                case LocalDungeonStatus.RoomStarted:
                    if (!definition.IndividualMapMovement)
                    {
                        await Client110DungeonModule.SendRoomAsync(
                            outcome,
                            ctx110,
                            packet.Sequence,
                            token,
                            recipientSlot: moverSlot,
                            roomExtension: moveRoomExtension);
                        return (new RouteResult("LocalDungeonRoomStarted"), false, moveRoomExtension, clearedSourceRoom);
                    }

                    // [individual map movement] 军团本（伊斯大陆四小龙 / 次元回廊）独立切房铁律：
                    // 对齐 DNF.exe 0x143fbf77f / 0x143fc0735..0x143fc0917 / 0x144a01740 / 0x143fb8502 及巴卡尔正殿实证：
                    // 1) 仅推进切房者本人房间态，绝不对队友提交 LocalDungeonMoveCommand 或下发队友自身槽位 N29；
                    // 2) 按每名成员各自的 CreatedRoomsBySession 判定 CreateRoom=1/0，防止 0x1446be050 重复建房覆盖崩溃；
                    // 3) 向同副本其余在线队友转发 N29(recipientSlot=moverSlot) + 5B N30，仅迁移过门者模型并立即清零切房锁 byte[0x14b4d0ec1]。
                    var state = scope.AuthoritativeState;
                    bool createForSelf;
                    lock (state.SyncRoot)
                    {
                        if (state.ActiveIndividualRunId != outcome.Run.RunId)
                        {
                            var initRoom = runBefore.Room is { } prevRoom ? ((byte X, byte Y)?)(prevRoom.X, prevRoom.Y) : null;
                            state.ResetCreatedRoomsForRun(
                                outcome.Run.RunId,
                                initRoom,
                                scope.OnlineMembers.Select(m => m.Context.Session.Id));
                        }
                        createForSelf = !state.IsRoomCreatedForSession(context.Session.Id, move.X, move.Y);
                        state.MarkRoomCreatedForSession(context.Session.Id, move.X, move.Y);
                    }

                    await Client110DungeonModule.SendRoomAsync(
                        outcome,
                        ctx110,
                        packet.Sequence,
                        token,
                        recipientSlot: moverSlot,
                        roomExtension: moveRoomExtension,
                        createRoomOverride: createForSelf);

                    byte[] createPeerN29 = EncodeNoticeFrame(29, 0,
                        Client110DungeonPackets.RoomStateSharedN29(
                            Client110DungeonModule.BuildRoomWireRun(outcome.Run, createRoomOverride: true),
                            moverSlot,
                            moveRoomExtension.Span));
                    byte[] cachedPeerN29 = EncodeNoticeFrame(29, 0,
                        Client110DungeonPackets.RoomStateSharedN29(
                            Client110DungeonModule.BuildRoomWireRun(outcome.Run, createRoomOverride: false),
                            moverSlot,
                            moveRoomExtension.Span));
                    byte[] unlockN30 = EncodeNoticeFrame(30, 0, new byte[5]);
                    byte[][] createBatch = [createPeerN29, unlockN30];
                    byte[][] cachedBatch = [cachedPeerN29, unlockN30];

                    int syncedPeers = 0;
                    foreach (var member in scope.OnlineMembers)
                    {
                        var peer = member.Context;
                        if (peer.Session == context.Session || !peer.Session.Snapshot.Active || peer.TrySendBatch is null)
                            continue;
                        var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
                        if (peerRun is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready }
                            || peerRun.RunId != outcome.Run.RunId)
                            continue;

                        bool createForPeer;
                        lock (state.SyncRoot)
                        {
                            if (state.ActiveIndividualRunId != outcome.Run.RunId)
                                continue;
                            createForPeer = !state.IsRoomCreatedForSession(peer.Session.Id, move.X, move.Y);
                            if (peer.TrySendBatch(createForPeer ? createBatch : cachedBatch, () =>
                                peer.Session.Snapshot.Active
                                && peer.Session.Snapshot.Get<LocalDungeonState>()?.RunId == outcome.Run.RunId))
                            {
                                state.MarkRoomCreatedForSession(peer.Session.Id, move.X, move.Y);
                                syncedPeers++;
                            }
                        }
                    }

                    await context.RecordResultAsync(
                        "Client110LegionIndividualMoveRoomSync",
                        $"dgn={definition.Id}; room=({move.X},{move.Y}); slot={moverSlot}; createSelf={createForSelf}; syncedPeers={syncedPeers}");
                    return (new RouteResult("LocalDungeonRoomStarted"), true, moveRoomExtension, clearedSourceRoom);

                case LocalDungeonStatus.RoomReplay:
                    await SendAckFrameAsync(ctx110, 45, packet.Sequence, [1], token);
                    return (new RouteResult("LocalDungeonRoomReplay"), definition.IndividualMapMovement, moveRoomExtension, clearedSourceRoom);

                case LocalDungeonStatus.Rejected:
                    await SendAckFrameAsync(ctx110, 45, packet.Sequence, [0, 4, 0], token);
                    return (new RouteResult("LocalDungeonRejected", outcome.Reason), definition.IndividualMapMovement, moveRoomExtension, clearedSourceRoom);

                default:
                    return default;
            }
        }
        catch (NotSupportedException)
        {
            return default;
        }
    }

    private static async ValueTask MirrorExitToPartyPeersAsync(
        LegionPartyScope scope,
        RouteContext leaderContext,
        uint exitedDungeonId,
        int channelType,
        RuntimeState runtime,
        CancellationToken token,
        bool preBakalClearedOrReward = false,
        byte[]? preBakalRewardNotice = null)
    {
        if (!scope.IsMultiMemberParty || !scope.IsSenderLeader || exitedDungeonId == 0)
            return;

        var state = scope.AuthoritativeState;
        foreach (var member in scope.OnlineMembers)
        {
            var peer = member.Context;
            if (peer.Session == leaderContext.Session || !peer.Session.Snapshot.Active || peer.TrySendBatch is null)
                continue;
            var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
            if (peerRun is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var peerDungeonId }
                || peerDungeonId != exitedDungeonId)
                continue;

            try
            {
                if (peerRun.Phase == LocalDungeonPhase.Loading)
                    await peer.Session.SubmitAsync(new LocalDungeonLoadedCommand(), token);
                var returnEffect = await peer.Session.SubmitAsync(new LocalDungeonReturnCommand(), token);
                if (returnEffect.Outcome is not LocalRevivalOutcome { Result: LocalRevivalStatus.Returned, Account.Selected: { } returnedChar })
                    continue;

                LocalCharacterView returnedActor;
                if (preBakalClearedOrReward && exitedDungeonId == runtime.Catalog.PreBakal.DungeonId)
                {
                    returnedActor = BuildPreBakalWaitingAreaActor(returnedChar);
                }
                else
                {
                    returnedActor = LocalEntryModule.View(returnedChar);
                    if (peer.Session.Snapshot.Get<LocalChannelState>() is { Kind: LocalChannelKind.SpecialLobby, Position: { } lobbyPos })
                    {
                        returnedActor = returnedActor with
                        {
                            Town = checked((byte)lobbyPos.Town),
                            Area = checked((byte)lobbyPos.Area),
                            X = lobbyPos.X,
                            Y = lobbyPos.Y,
                            Direction = lobbyPos.Direction,
                            AreaState = 0
                        };
                    }
                }

                var frames = new List<byte[]>(8);
                if (preBakalClearedOrReward && preBakalRewardNotice is not null)
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.PreBakalClearRewardNoticeOpcode, 0, preBakalRewardNotice));
                frames.Add(EncodeNoticeFrame(LocalEntryPackets.AreaOpcode, 0, Client110EntryPackets.Area(returnedActor)));
                frames.Add(EncodeNoticeFrame(LocalEntryPackets.TownOpcode, 0, Client110EntryPackets.Town(returnedActor)));
                frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.LegionEntryCharacInfoNoticeOpcode, 0,
                    BuildNotice2262(member.OwnState, runtime.Catalog, runtime.StrictGates, state)));
                if (channelType == runtime.Catalog.Ispins.ChannelType)
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.IspinsInfoNoticeOpcode, 0, BuildNotice2263(state, runtime.Catalog)));
                else if (channelType == runtime.Catalog.DimensionCloister.ChannelType)
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.DimensionCloisterInfoNoticeOpcode, 0, BuildNotice2322(state, runtime.Catalog)));
                else if (channelType == runtime.Catalog.DuskyIsland.ChannelType)
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.DuskyIslandInfoNoticeOpcode, 0, BuildNotice2468(state, runtime.Catalog)));
                else if (channelType == runtime.Catalog.PreBakal.ChannelType)
                {
                    var (info2290, gauge2291) = BuildPreBakalNotices(state, runtime);
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.PreBakalInfoNoticeOpcode, 0, info2290));
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.PreBakalLocalGaugeNoticeOpcode, 0, gauge2291));
                }

                peer.TrySendBatchChunked(frames, () => peer.Session.Snapshot.Active);
            }
            catch (NotSupportedException) { }
            catch (InvalidDataException) { }
        }
    }

    private static void BroadcastLifeStateToPartyPeers(
        LegionPartyScope scope,
        RouteContext senderContext,
        byte[] n32Body)
    {
        if (!scope.IsMultiMemberParty)
            return;
        var senderRun = senderContext.Session.Snapshot.Get<LocalDungeonState>();
        Guid runId = senderRun?.RunId ?? Guid.Empty;
        if (runId == Guid.Empty)
            return;
        byte[] frame = EncodeNoticeFrame(32, 0, n32Body);
        foreach (var member in scope.OnlineMembers)
        {
            var peer = member.Context;
            if (peer.Session == senderContext.Session || !peer.Session.Snapshot.Active || peer.TrySendBatch is null)
                continue;
            var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
            if (peerRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready } && peerRun.RunId == runId)
                peer.TrySendBatch([frame], () => peer.Session.Snapshot.Active);
        }
    }

    private static bool MatchesPreBakalDragon(LocalDungeonState? run, ushort? actor, uint? code)
    {
        if (run is not { Definition: { } definition, Room: { } room } || actor is null || code is null
            || !LocalDungeonSettlementRules.IsPreBakalDragonRoom(definition, room)
            || !PreBakalDragonMonsterCodes.Contains(code.Value))
            return false;
        int index = actor.Value - LocalDungeonNavigation.SceneActorBase(run);
        return (uint)index < (uint)room.Monsters.Length && room.Monsters[index].Code == code.Value;
    }

    private static async ValueTask<LocalDungeonState?> MirrorMonsterDeathToPartyPeersAsync(
        LegionPartyScope scope,
        WirePacket packet,
        RouteContext senderContext,
        uint dungeonId,
        LocalDungeonState? afterRun,
        RouteResult innerResult,
        CancellationToken token)
    {
        if (!scope.IsMultiMemberParty || dungeonId == 0
            || innerResult.Outcome is not ("LocalDungeonCombatAccepted" or "LocalDungeonCombatReplay"))
            return null;

        uint actorKey;
        ImmutableArray<byte> canonicalBody;
        try
        {
            var report = Client110DungeonPackets.ReadMonsterDeath(packet.Body);
            if (report.ActorKey == 0)
                return null;
            actorKey = report.ActorKey;
            if (!report.OpaqueTrailer.IsEmpty)
            {
                canonicalBody = report.CompleteBody;
            }
            else
            {
                byte[] extended = new byte[report.CompleteBody.Length + 4];
                report.CompleteBody.CopyTo(extended);
                canonicalBody = extended.ToImmutableArray();
            }
        }
        catch (ProtocolException)
        {
            return null;
        }

        var currentRoom = afterRun?.Room;
        LocalDungeonState? confirmedPeer = null;
        foreach (var member in scope.OnlineMembers)
        {
            var peer = member.Context;
            if (peer.Session == senderContext.Session || !peer.Session.Snapshot.Active)
                continue;
            var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
            if (peerRun is not { Definition.Id: var peerDungeonId } || peerDungeonId != dungeonId)
                continue;
            if (peerRun.Phase == LocalDungeonPhase.Idle)
                continue;
            if (dungeonId == 100003219 && (peerRun.RunId != afterRun?.RunId
                || peerRun.Room?.MapId != currentRoom?.MapId))
                continue;
            if (currentRoom is not null && peerRun.Room is { } peerRoom
                && (peerRoom.X != currentRoom.X || peerRoom.Y != currentRoom.Y))
                continue;
            if (actorKey <= ushort.MaxValue && peerRun.DeadActors.Contains((ushort)actorKey))
                continue;

            try
            {
                if (peerRun.Phase == LocalDungeonPhase.Loading)
                    await peer.Session.SubmitAsync(new LocalDungeonLoadedCommand(), token);
                // 活着的队友击杀 Boss 通关时，阵亡观战中的队友在服务端静默解除死亡锁，确保其合法拿到 DungeonCleared=true、N31 与后续 C117/C46/C72 结算。
                if (afterRun is { DungeonCleared: true } && peerRun.Death is not null)
                    await peer.Session.SubmitAsync(new LocalPhaseRevivalCommand(member.Character.Id), token);
                byte[] peerBody = canonicalBody.ToArray();
                if (peerBody.Length >= 6)
                    BinaryPrimitives.WriteUInt16LittleEndian(peerBody.AsSpan(4, 2), member.Character.Id);
                var effect = await peer.Session.SubmitAsync(
                    new LocalDungeonDeathCommand(actorKey, member.Character.Id, peerBody.ToImmutableArray()),
                    token);
                if (effect.Outcome is LocalDungeonCombatOutcome peerCombat
                    && peerCombat.Result is LocalDungeonCombatStatus.Accepted or LocalDungeonCombatStatus.Replay)
                {
                    if (peerCombat.Actor == actorKey && peerCombat.Run.RunId == peerRun.RunId
                        && peerCombat.Run.DeadActors.Contains(peerCombat.Actor)
                        && peerCombat.Run.Room is { } confirmedRoom && currentRoom is not null
                        && (confirmedRoom.X, confirmedRoom.Y, confirmedRoom.MapId) == (currentRoom.X, currentRoom.Y, currentRoom.MapId))
                        confirmedPeer ??= peerCombat.Run;
                    if (peer.TrySendBatch is null) continue;
                    var peerNotices = new List<byte[]>(2);
                    bool widePassive = peerCombat.Actor == 0 || LocalDungeonCombatRules.IsWidePassiveWire(peerCombat);
                    if (!widePassive && actorKey <= ushort.MaxValue)
                    {
                        // 对齐巴卡尔团本与 110CN 原生过门铁律：向同房队友同步下发 9B 空掉落 N38，
                        // 否则非击杀方（尤其是 Host 队长）缺少服务端死亡回执会判定房内仍有活怪而不开门/不发 C45。
                        peerNotices.Add(EncodeNoticeFrame(
                            38,
                            0,
                            Client110DungeonPackets.DropsN38((ushort)actorKey, [], member.Character.Id)));
                    }
                    if (peerCombat.DungeonClearCommitted
                        && !Client110DungeonModule.SuppressDungeonClearNoticeN31(peerCombat.Run.Definition?.Id))
                    {
                        peerNotices.Add(EncodeNoticeFrame(31, 0, Client110DungeonPackets.DungeonClearedNoticeN31()));
                    }
                    if (peerNotices.Count > 0)
                        peer.TrySendBatchChunked(peerNotices, () => peer.Session.Snapshot.Active);
                }
            }
            catch
            {
                // 单名队员镜像失败绝不中断主战斗流程
            }
        }
        return confirmedPeer;
    }
}
