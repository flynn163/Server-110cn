using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>110CN 聊天通道（C17）GM 指令桥接配置。</summary>
public sealed record Client110GmBridge(
    LocalGmPolicy Policy,
    ILocalQuestCatalog? Quests = null,
    Action<uint>? PrepareItem = null,
    bool UnlockSpecialChannelQuests = false);

/// <summary>
/// 110CN 原生 M5 社交、物品链接聊天、城镇同屏可见性与宠物饱食度 Host 业务适配器。
/// 独立包装城镇入口/移动/离场路由并注册 110CN 专用 C17/C416 处理器，绝不影响 100 级路由与单人进房零多余帧铁律。
/// </summary>
public static class Client110SocialModule
{
    private const ushort PositionCommandOpcode = 35;
    private const ushort RemoveActorNoticeOpcode = 6;

    private readonly record struct TownIdentity(ushort Character, long Epoch, long? Selection, Guid? OculusParty)
    {
        // CaptureReady has already verified ownership against this same immutable snapshot.
        public static TownIdentity Capture(SessionSnapshot snapshot, LocalCharacter actor)
            => new(actor.Id, snapshot.Get<LocalAccountSnapshot>()!.Epoch,
                snapshot.Get<LocalChannelState>()?.SelectionGeneration, OculusGroup(snapshot, actor));
    }

    // The public recruitment area is 81/1. In 81/2 a missing or stale party must fail closed.
    private static Guid? OculusGroup(SessionSnapshot snapshot, LocalCharacter actor)
    {
        if (actor is not { Town: 81, Area: 2 }
            || snapshot.Get<LocalChannelState>() is not { Kind: LocalChannelKind.Oculus } channel)
            return null;
        return snapshot.Get<LocalOculusState>() is { } party
            && snapshot.Get<LocalAccountSnapshot>() is { } account && party.Current(account, channel)
            ? party.PartyId : Guid.Empty;
    }

    private sealed record ReadyPeer(RouteContext Context, LocalCharacter Character, TownIdentity Identity);

    public static bool IsSeriaPrivateRoom(uint town, uint area) => town == 38 && area == 1;

    // 普通频道 38/0 是公共街道。特殊频道的 0 区才是独立房间，冥域时空 79 除外。
    private static bool HiddenTown(LocalChannelState? channel, LocalCharacter actor)
        => IsSeriaPrivateRoom(actor.Town, actor.Area) || channel is { PendingPlacement: true }
            || actor.Area == 0 && actor.Town != 79 && IsSpecialLobby(channel);

    public static bool IsClient110LegionWaitingArea(int channelId, uint area)
        => LocalSpecialChannelRules.IsClient110LegionOrPreBakal(channelId) && area is >= 2 and < byte.MaxValue - 1;

    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> entryRoutes,
        Client110GmBridge? gmBridge = null,
        LocalPartyWorld? parties = null,
        ILocalGuildStore? guilds = null,
        Action<uint>? prepareItem = null,
        Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid = null,
        LocalRaidRecruiting? raids = null)
    {
        ArgumentNullException.ThrowIfNull(entryRoutes);
        return BuildRoutes(entryRoutes, gmBridge, parties, guilds, prepareItem, bakalRaid, raids);
    }

    public static ValueTask SendPetSatietyAsync(
        RouteContext context,
        ushort sequence,
        uint nativeSerial,
        byte satiety,
        ushort actorId,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(context);
        byte[] body = Client110SocialPackets.PetSatiety(nativeSerial, satiety, actorId);
        return context.SendAsync(NoticeFrame(Client110SocialPackets.PetSatietyOpcode, body, sequence), token);
    }

    internal static readonly ushort[] NonEntryVisibilityOpcodes =
    [
        PositionCommandOpcode,
        LocalEntryPackets.TownChangeOpcode,
        LocalEntryPackets.RoomReturnOpcode,
        LocalEntryPackets.MotionOpcode,
        LocalEntryPackets.ReturnOpcode,
        LocalEntryPackets.ExitOpcode,
        Client110FestivalItemsPackets.TeleportOpcode,
        Client110FestivalItemsPackets.AuraTeleportOpcode
    ];

    internal static bool HandlesVisibilityOpcode(ushort opcode)
        => opcode is LocalEntryPackets.SyncOpcode
            or LocalEntryPackets.BootstrapOpcode
            or PositionCommandOpcode
            or LocalEntryPackets.TownChangeOpcode
            or LocalEntryPackets.RoomReturnOpcode
            or LocalEntryPackets.MotionOpcode
            or LocalEntryPackets.ReturnOpcode
            or LocalEntryPackets.ExitOpcode
            or Client110FestivalItemsPackets.TeleportOpcode
            or Client110FestivalItemsPackets.AuraTeleportOpcode;

    internal static IFrameHandler WrapVisibility(
        IFrameHandler inner,
        LocalPartyWorld? parties = null,
        Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid = null,
        LocalRaidRecruiting? raids = null)
        => new VisibilityHandler(inner, parties, bakalRaid, raids);

    internal static IFrameHandler WrapAvatarAppearance(IFrameHandler inner, LocalPartyWorld? parties = null,
        Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid = null, LocalRaidRecruiting? raids = null)
        => new AvatarAppearanceHandler(inner, parties, bakalRaid, raids);

    private sealed class AvatarAppearanceHandler(IFrameHandler inner, LocalPartyWorld? parties,
        Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid, LocalRaidRecruiting? raids) : IFrameHandler
    {
        private readonly TownAudience _audience = new(parties, bakalRaid, raids);

        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var priorMove = context.Session.Snapshot.Get<LocalSpecialMoveReplay>();
            var result = await inner.HandleAsync(packet, context, token);
            if (context.OnlinePeers is null)
                return result;
            var snapshot = context.Session.Snapshot;
            var move = snapshot.Get<LocalSpecialMoveReplay>();
            bool changedSuit = result.Outcome == "Client110SpecialAssetsMoved" && move != priorMove
                && move?.Request is { SourceList: 3, SourceSlot: < 8 } or { DestinationList: 3, DestinationSlot: < 8 };
            if (!changedSuit && result.Outcome != "LocalUniqueAvatarActionApplied")
                return result;
            _audience.Prepare(context, snapshot, actor =>
                NoticeFrame(2, LocalActorProjection.Client110Mode0(context, snapshot, BuildView(context, actor)), 0))?.Invoke();
            return result;
        }
    }

    internal sealed class TownAudience(LocalPartyWorld? parties = null,
        Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid = null, LocalRaidRecruiting? raids = null)
    {
        // Freeze both selections and the scene before awaiting self delivery.
        internal Action? Prepare(RouteContext context, SessionSnapshot snapshot, Func<LocalCharacter, byte[]> encode)
        {
            if (context.OnlinePeers is null)
                return null;
            var actor = CaptureReady(context, snapshot, requireTownScene: true);
            if (actor is null || AreaOf(context, snapshot, actor, parties, bakalRaid, raids) is not { } origin)
                return null;
            var actorIdentity = TownIdentity.Capture(snapshot, actor);
            bool StillHere(RouteContext participant, TownIdentity identity)
                => participant.ChannelId == context.ChannelId
                    && AreaOf(participant, parties, bakalRaid, raids, identity) == origin;

            var recipients = CollectOtherReadyTownPeers(context);
            recipients.RemoveAll(peer => peer.Character.Id == actor.Id || peer.Context.TrySendBatch is null
                || !StillHere(peer.Context, peer.Identity));
            if (recipients.Count == 0)
                return null;
            return () =>
            {
                if (!StillHere(context, actorIdentity))
                    return;
                byte[]? frame = null;
                foreach (var peer in recipients)
                {
                    var target = peer.Context;
                    if (target.TrySendBatch is not { } enqueue || !StillHere(target, peer.Identity))
                        continue;
                    frame ??= encode(actor);
                    enqueue([frame], () => StillHere(context, actorIdentity) && StillHere(target, peer.Identity));
                }
            };
        }
    }

    internal static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> CommandRoutes(
        Client110GmBridge? gmBridge = null,
        LocalPartyWorld? parties = null,
        ILocalGuildStore? guilds = null,
        Action<uint>? prepareItem = null,
        Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid = null,
        LocalRaidRecruiting? raids = null)
    {
        Action<uint>? itemPreparer = prepareItem ?? gmBridge?.PrepareItem;
        yield return GameRoute(Client110SocialPackets.ChatOpcode, new PlainChatHandler(gmBridge, parties, guilds, itemPreparer, bakalRaid, raids));
        yield return GameRoute(Client110SocialPackets.LinkedChatOpcode, new LinkedChatHandler(parties, guilds, itemPreparer, bakalRaid, raids));
    }

    private static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> BuildRoutes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> entryRoutes,
        Client110GmBridge? gmBridge,
        LocalPartyWorld? parties,
        ILocalGuildStore? guilds,
        Action<uint>? prepareItem,
        Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid,
        LocalRaidRecruiting? raids)
    {
        foreach (var route in entryRoutes)
        {
            if (route.Key is
                {
                    Transport: TransportKind.Game,
                    Direction: PacketDirection.ClientToServer,
                    Class: LocalEntryPackets.RequestClass,
                    Opcode: Client110SocialPackets.ChatOpcode or Client110SocialPackets.LinkedChatOpcode
                })
            {
                continue;
            }

            if (route.Key is
                {
                    Transport: TransportKind.Game,
                    Direction: PacketDirection.ClientToServer,
                    Class: LocalEntryPackets.RequestClass,
                    Opcode: LocalEntryPackets.SyncOpcode
                        or LocalEntryPackets.BootstrapOpcode
                        or PositionCommandOpcode
                        or LocalEntryPackets.TownChangeOpcode
                        or LocalEntryPackets.RoomReturnOpcode
                        or LocalEntryPackets.MotionOpcode
                        or LocalEntryPackets.ReturnOpcode
                        or LocalEntryPackets.ExitOpcode
                        or Client110FestivalItemsPackets.TeleportOpcode
                        or Client110FestivalItemsPackets.AuraTeleportOpcode
                })
            {
                yield return new(route.Key, new VisibilityHandler(route.Value, parties, bakalRaid, raids));
            }
            else
            {
                yield return route;
            }
        }

        foreach (var route in CommandRoutes(gmBridge, parties, guilds, prepareItem, bakalRaid, raids))
            yield return route;
    }

    private static KeyValuePair<RouteKey, IFrameHandler> GameRoute(ushort opcode, IFrameHandler handler)
        => new(new(TransportKind.Game, PacketDirection.ClientToServer, LocalEntryPackets.RequestClass, opcode), handler);

    private static byte[] AckFrame(ushort opcode, ushort sequence, ReadOnlySpan<byte> body)
        => PacketCodec.EncodeGame(PacketDirection.ServerToClient, LocalEntryPackets.RequestClass, opcode, sequence, body);

    private static byte[] NoticeFrame(ushort opcode, ReadOnlySpan<byte> body, ushort sequence)
        => PacketCodec.EncodeGame(PacketDirection.ServerToClient, LocalEntryPackets.NotificationClass, opcode, sequence, body);

    private static LocalCharacter? CaptureReady(RouteContext context, bool requireTownScene = false)
        => CaptureReady(context, context.Session.Snapshot, requireTownScene);

    internal static LocalCharacter? CaptureReady(RouteContext context, SessionSnapshot snapshot, bool requireTownScene = false)
        => CaptureTownActor(context, snapshot, requireActive: true, requireTownScene: requireTownScene);

    private static LocalCharacter? CaptureTownActor(
        RouteContext context,
        SessionSnapshot snapshot,
        bool requireActive,
        bool requireTownScene)
    {
        if (requireActive && !snapshot.Active)
            return null;

        var account = snapshot.Get<LocalAccountSnapshot>();
        if (account is null || account.Selected is not { } selected || account.OwnerGuid != context.Session.Id)
            return null;

        var channel = snapshot.Get<LocalChannelState>();
        bool isLegacyRaidLobby = channel is { Ready: true, Position: not null } && LocalRaidLobbyRules.TryGetType(channel.Kind, out _);
        bool isOculusLobby = channel is { Kind: LocalChannelKind.Oculus, Ready: true, Position: not null };
        if (account.Phase != LocalEntryPhase.TownReady)
        {
            if (!LocalSpecialChannelRules.CanProjectAssets(account, channel) && !isLegacyRaidLobby && !isOculusLobby)
                return null;
        }
        else if (channel is { Kind: not LocalChannelKind.Town, Ready: false })
        {
            return null;
        }

        if (requireTownScene && (channel is { PendingPlacement: true }
            || snapshot.Get<LocalDungeonState>() is { Phase: not LocalDungeonPhase.Idle }))
            return null;

        if ((channel is { Kind: LocalChannelKind.SpecialLobby, Ready: true, PendingPlacement: false }
                || (isLegacyRaidLobby && channel is { PendingPlacement: false })
                || (isOculusLobby && channel is { PendingPlacement: false }))
            && channel?.Position is { } lobbyPos)
            return selected with
            {
                Town = lobbyPos.Town,
                Area = lobbyPos.Area,
                X = lobbyPos.X,
                Y = lobbyPos.Y,
                Direction = lobbyPos.Direction
            };

        if (snapshot.Get<LocalTownLivePosition>() is { } livePos && livePos.Matches(account, selected))
            return selected with { X = livePos.X, Y = livePos.Y };

        return selected;
    }

    private static List<ReadyPeer> CollectOtherReadyTownPeers(RouteContext context)
    {
        var result = new List<ReadyPeer>();
        if (context.OnlinePeers is not { } peers)
            return result;

        var seen = new HashSet<GameSession>();
        foreach (var peer in peers())
        {
            if (peer.Session == context.Session
                || peer.ChannelId != context.ChannelId
                || !seen.Add(peer.Session))
                continue;

            var snapshot = peer.Session.Snapshot;
            if (CaptureReady(peer, snapshot, requireTownScene: true) is { } character
                && !HiddenTown(snapshot.Get<LocalChannelState>(), character))
                result.Add(new(peer, character, TownIdentity.Capture(snapshot, character)));
        }

        return result;
    }

    private static bool IsClient110BakalCampArea(int channelId, uint area)
        => channelId == Client110BakalRaidPackets.ChannelId && area is >= 2 and < byte.MaxValue - 1;

    private static bool IsLegacyRaidChannel(int channelId)
        => channelId is LocalChannelCatalog.AntonId or LocalChannelCatalog.LukeId or LocalChannelCatalog.FiendwarId
            or LocalChannelCatalog.PreyId or LocalChannelCatalog.SirocoId or LocalChannelCatalog.SirocoGuideId
            or LocalChannelCatalog.OzmaId or LocalChannelCatalog.OzmaGuideId;

    private static bool IsLegacyRaidIsolatedArea(int channelId, uint area)
    {
        if (!IsLegacyRaidChannel(channelId))
            return false;
        // 卢克(32)主招募大厅在 Area 3，其余 100 级团本主招募大厅在 Area 1；非招募大厅均视为攻坚等候/作战区，按团隔离。
        uint lobbyArea = channelId == LocalChannelCatalog.LukeId ? 3u : 1u;
        return area != lobbyArea && area != 0;
    }

    private static Guid? ResolveLegacyRaidId(LocalRaidRecruiting? raids, RouteContext context)
    {
        if (raids is not null && raids.TryGetIdentity(context.Session.Id, out var identity))
            return CurrentLegacyRaid(raids, identity)?.RaidId;
        var snapshot = context.Session.Snapshot;
        if (snapshot.Get<LocalAccountSnapshot>() is { Selected: not null } account
            && snapshot.Get<LocalChannelState>() is { } channel
            && snapshot.Get<LocalRaidState>() is { } raid
            && raid.RaidId != Guid.Empty
            && raid.Current(account, channel)
            && raid.Members.Contains(account.Selected.Id))
            return raid.RaidId;
        return null;
    }

    private static ushort? ResolvePartyId(LocalPartyWorld? parties, RouteContext context)
    {
        if (parties is null)
            return null;
        var identity = LocalPartyModule.CaptureScope(context.Session, context.ChannelId, ready: false);
        return identity is null ? null : parties.For(identity)?.Id;
    }

    private static uint? ResolveBakalRaidId(
        Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid,
        RouteContext context)
        => bakalRaid?.TryGetRaidId(context.Session.Id);

    private static bool IsSpecialLobby(LocalChannelState? ch)
        => ch is not null
            && (ch.Kind is LocalChannelKind.SpecialLobby or LocalChannelKind.Oculus || LocalRaidLobbyRules.TryGetType(ch.Kind, out _));

    private static bool IsInPublicTown(
        RouteContext context,
        TownIdentity expected,
        int channelId,
        ushort town,
        ushort area,
        LocalPartyWorld? parties = null,
        ushort? requiredPartyId = null,
        Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid = null,
        uint? requiredBakalRaidId = null,
        LocalRaidRecruiting? raids = null,
        Guid? requiredLegacyRaidId = null)
    {
        if (context.ChannelId != channelId)
            return false;

        var snapshot = context.Session.Snapshot;
        if (CaptureReady(context, snapshot, requireTownScene: true) is not { } current
            || HiddenTown(snapshot.Get<LocalChannelState>(), current)
            || TownIdentity.Capture(snapshot, current) != expected
            || current.Town != town
            || current.Area != area)
            return false;

        if (IsClient110LegionWaitingArea(channelId, area))
        {
            if (requiredPartyId is not { } expectedPartyId)
                return false;
            return ResolvePartyId(parties, context) == expectedPartyId;
        }

        if (IsClient110BakalCampArea(channelId, area) && bakalRaid is not null)
        {
            if (requiredBakalRaidId is not { } expectedRaidId)
                return false;
            return ResolveBakalRaidId(bakalRaid, context) == expectedRaidId;
        }

        if (IsLegacyRaidIsolatedArea(channelId, area) && raids is not null)
        {
            if (requiredLegacyRaidId is not { } expectedLegacyRaidId)
                return false;
            return ResolveLegacyRaidId(raids, context) == expectedLegacyRaidId;
        }

        return true;
    }

    private static bool CanSeePeerInScene(
        RouteContext viewerContext,
        LocalCharacter viewerChar,
        RouteContext targetContext,
        LocalCharacter targetChar,
        LocalPartyWorld? parties,
        Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid = null,
        LocalRaidRecruiting? raids = null)
    {
        if (viewerContext.ChannelId != targetContext.ChannelId
            || viewerChar.Id == targetChar.Id
            || viewerChar.Town != targetChar.Town
            || viewerChar.Area != targetChar.Area
            || HiddenTown(viewerContext.Session.Snapshot.Get<LocalChannelState>(), viewerChar)
            || HiddenTown(targetContext.Session.Snapshot.Get<LocalChannelState>(), targetChar))
            return false;

        if (IsClient110LegionWaitingArea(viewerContext.ChannelId, viewerChar.Area))
        {
            var viewerParty = ResolvePartyId(parties, viewerContext);
            if (viewerParty is null)
                return false;
            return ResolvePartyId(parties, targetContext) == viewerParty;
        }

        if (IsClient110BakalCampArea(viewerContext.ChannelId, viewerChar.Area) && bakalRaid is not null)
        {
            var viewerRaid = ResolveBakalRaidId(bakalRaid, viewerContext);
            if (viewerRaid is null)
                return false;
            return ResolveBakalRaidId(bakalRaid, targetContext) == viewerRaid;
        }

        if (IsLegacyRaidIsolatedArea(viewerContext.ChannelId, viewerChar.Area) && raids is not null)
        {
            var viewerLegacyRaid = ResolveLegacyRaidId(raids, viewerContext);
            if (viewerLegacyRaid is null)
                return false;
            return ResolveLegacyRaidId(raids, targetContext) == viewerLegacyRaid;
        }

        return true;
    }

    private static byte[] PeerAreaFrame110(LocalCharacterView view, LocalCharacter source, ushort sequence = 0)
        => NoticeFrame(
            LocalEntryPackets.AreaOpcode,
            Client110EntryPackets.Area(view with { AreaState = (byte)(source.State | 1) }),
            sequence);

    private static LocalCharacterView BuildView(RouteContext peerContext, LocalCharacter character)
    {
        byte channel = peerContext.ChannelId is >= 0 and <= byte.MaxValue
            ? (byte)peerContext.ChannelId
            : (byte)0;

        return LocalEntryModule.View(character) with
        {
            ServerGroup = (byte)Client110ChannelDirectoryPackets.DefaultServerGroup,
            Channel = channel
        };
    }

    internal static void NotifyTownDepartureIfNeeded(
        SessionSnapshot beforeSnapshot,
        RouteContext context,
        LocalPartyWorld? parties = null,
        Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid = null,
        LocalRaidRecruiting? raids = null,
        ushort? beforePartyId = null,
        uint? beforeBakalRaidId = null,
        Guid? beforeLegacyRaidId = null)
    {
        if (!context.Client110Bridge || context.OnlinePeers is null)
            return;

        var before = CaptureTownActor(context, beforeSnapshot, requireActive: false, requireTownScene: true);
        if (before is null || HiddenTown(beforeSnapshot.Get<LocalChannelState>(), before))
            return;

        var afterSnapshot = context.Session.Snapshot;
        var after = CaptureReady(context, afterSnapshot, requireTownScene: true);
        if (after is not null && after.Id == before.Id && after.Town == before.Town && after.Area == before.Area)
            return;

        var otherPeers = CollectOtherReadyTownPeers(context);
        if (otherPeers.Count == 0)
            return;

        NotifyLeave(
            otherPeers,
            context.ChannelId,
            before.Town,
            before.Area,
            before.Id,
            context,
            after,
            parties,
            beforePartyId ?? ResolvePartyId(parties, context),
            bakalRaid,
            beforeBakalRaidId ?? ResolveBakalRaidId(bakalRaid, context),
            raids,
            beforeLegacyRaidId ?? ResolveLegacyRaidId(raids, context),
            OculusGroup(beforeSnapshot, before),
            departedBefore: before);
    }

    internal static void NotifyDisconnected(
        RouteContext context,
        SessionSnapshot closingSnapshot,
        LocalPartyWorld? parties = null,
        Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid = null,
        LocalRaidRecruiting? raids = null,
        ushort? beforePartyId = null,
        uint? beforeBakalRaidId = null,
        Guid? beforeLegacyRaidId = null)
    {
        if (!context.Client110Bridge || context.OnlinePeers is null)
            return;

        var before = CaptureTownActor(context, closingSnapshot, requireActive: false, requireTownScene: true);
        if (before is null || HiddenTown(closingSnapshot.Get<LocalChannelState>(), before))
            return;

        var otherPeers = CollectOtherReadyTownPeers(context);
        if (otherPeers.Count == 0)
            return;

        NotifyLeave(
            otherPeers,
            context.ChannelId,
            before.Town,
            before.Area,
            before.Id,
            context,
            movedAfter: null,
            parties,
            beforePartyId,
            bakalRaid,
            beforeBakalRaidId,
            raids,
            beforeLegacyRaidId,
            OculusGroup(closingSnapshot, before),
            departedBefore: before,
            permanentDepartureOverride: true);
    }

    private static void NotifyLeave(
        IReadOnlyList<ReadyPeer> otherPeers,
        int channelId,
        ushort oldTown,
        ushort oldArea,
        ushort departedActorId,
        RouteContext departedContext,
        LocalCharacter? movedAfter = null,
        LocalPartyWorld? parties = null,
        ushort? departedPartyId = null,
        Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid = null,
        uint? departedBakalRaidId = null,
        LocalRaidRecruiting? raids = null,
        Guid? departedLegacyRaidId = null,
        Guid? departedOculusParty = null,
        LocalCharacter? departedBefore = null,
        bool permanentDepartureOverride = false)
    {
        byte[]? areaFrame = null;
        byte[]? removeFrame = null;
        bool waitingArea = IsClient110LegionWaitingArea(channelId, oldArea);
        bool bakalCampArea = IsClient110BakalCampArea(channelId, oldArea) && bakalRaid is not null;
        bool legacyRaidIsolated = IsLegacyRaidIsolatedArea(channelId, oldArea) && raids is not null;
        // 110CN 原生实证（DNF.exe 0x144a520d0..0x144a52116）：N6 RemoveActor 会调用 UserManager::RemoveUser，
        // 遍历队伍槽位 0..7 并将命中的队友直接清空（PartyManager::SetMember(slot, nullptr)）；
        // 而 N23 ChangeArea（0x14400ec5a..0x14400ee17）在目标 town/area 与当前房间不同时仅移出城镇渲染模型，保留 CUser 与队伍。
        // 因此：
        // 1) 同角色切换房间发目标房间的 N23；
        // 2) 同角色进图等暂时离场时，对仍在同队/同团的队友发异区 N23(38,1) 仅移出城镇模型以保留队伍，对非同队路人发 N6；
        // 3) 角色真正下线/退选角/断线（permanentDeparture）时，对同区域所有观者（含原队友）统一发 N6 彻底移除。
        // 进入私人房间时，向无队伍或攻坚关系的旁人发 N6，防止他们回房后看到该角色。
        bool areaTransition = movedAfter is not null && movedAfter.Id == departedActorId;
        var currentSnapshot = departedContext.Session.Snapshot;
        var currentAccount = currentSnapshot.Get<LocalAccountSnapshot>();
        bool permanentDeparture = permanentDepartureOverride
            || !currentSnapshot.Active
            || currentAccount is null
            || currentAccount.Selected is null
            || currentAccount.Selected.Id != departedActorId
            || currentAccount.Phase is LocalEntryPhase.CharacterList or LocalEntryPhase.Exited;
        ushort? currentDepartedPartyId = !permanentDeparture ? ResolvePartyId(parties, departedContext) : null;
        uint? currentDepartedBakalRaidId = !permanentDeparture ? ResolveBakalRaidId(bakalRaid, departedContext) : null;
        Guid? currentDepartedLegacyRaidId = !permanentDeparture ? ResolveLegacyRaidId(raids, departedContext) : null;

        bool InOriginalScene(RouteContext candidate)
        {
            // During disconnect the closing session may still be listed; a replacement must remain visible.
            if (permanentDepartureOverride && candidate.Session == departedContext.Session)
                return false;
            var snapshot = candidate.Session.Snapshot;
            if (candidate.ChannelId != channelId || snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id != departedActorId
                || snapshot.Get<LocalDungeonState>() is { Phase: not LocalDungeonPhase.Idle }
                || CaptureReady(candidate, snapshot, requireTownScene: true) is not { } actor)
                return false;
            var identity = TownIdentity.Capture(snapshot, actor);
            return identity.OculusParty == departedOculusParty
                && IsInPublicTown(candidate, identity, channelId, oldTown, oldArea, parties,
                    waitingArea ? departedPartyId : null, bakalRaid, bakalCampArea ? departedBakalRaidId : null,
                    raids, legacyRaidIsolated ? departedLegacyRaidId : null);
        }
        bool Returned()
        {
            if (InOriginalScene(departedContext)) return true;
            if (departedContext.Players is { } players)
                return players.FindUid(departedActorId, channelId) is { } replacement
                    && departedContext.OnlinePeer(replacement.Identity.Session.Id) is { } live && InOriginalScene(live);
            return departedContext.OnlinePeers?.Invoke().Any(InOriginalScene) == true;
        }
        for (int i = 0; i < otherPeers.Count; i++)
        {
            var peer = otherPeers[i];
            if (peer.Character.Town != oldTown
                || peer.Character.Area != oldArea
                || departedOculusParty is { } oculusParty
                    && (oculusParty == Guid.Empty || peer.Identity.OculusParty != oculusParty)
                || peer.Character.Id == departedActorId
                || peer.Context.TrySendBatch is not { } enqueue)
                continue;
            ushort? peerPartyId = (departedPartyId is not null || currentDepartedPartyId is not null) ? ResolvePartyId(parties, peer.Context) : null;
            uint? peerBakalRaidId = (departedBakalRaidId is not null || currentDepartedBakalRaidId is not null) ? ResolveBakalRaidId(bakalRaid, peer.Context) : null;
            Guid? peerLegacyRaidId = (departedLegacyRaidId is not null || currentDepartedLegacyRaidId is not null) ? ResolveLegacyRaidId(raids, peer.Context) : null;
            if (waitingArea && (departedPartyId is null || peerPartyId != departedPartyId))
                continue;
            if (bakalCampArea && (departedBakalRaidId is null || peerBakalRaidId != departedBakalRaidId))
                continue;
            if (legacyRaidIsolated && (departedLegacyRaidId is null || peerLegacyRaidId != departedLegacyRaidId))
                continue;

            bool keepGroupMember = !permanentDeparture
                && ((currentDepartedPartyId is not null && peerPartyId == currentDepartedPartyId)
                    || (currentDepartedBakalRaidId is not null && peerBakalRaidId == currentDepartedBakalRaidId)
                    || (currentDepartedLegacyRaidId is not null && peerLegacyRaidId == currentDepartedLegacyRaidId));

            byte[] sendFrame;
            if (areaTransition && keepGroupMember)
            {
                if (areaFrame is null)
                {
                    var movedView = BuildView(departedContext, movedAfter!) with
                    {
                        AreaState = (byte)(movedAfter!.State | 1)
                    };
                    areaFrame = PeerAreaFrame110(movedView, movedAfter, 0);
                }
                sendFrame = areaFrame;
            }
            else if (keepGroupMember)
            {
                if (areaFrame is null)
                {
                    var sourceChar = departedBefore ?? currentAccount?.Selected;
                    if (sourceChar is null)
                        continue;
                    var hiddenChar = sourceChar with { Town = 38, Area = 1 };
                    var hiddenView = BuildView(departedContext, hiddenChar) with
                    {
                        AreaState = (byte)(hiddenChar.State | 1)
                    };
                    areaFrame = PeerAreaFrame110(hiddenView, hiddenChar, 0);
                }
                sendFrame = areaFrame;
            }
            else
            {
                removeFrame ??= NoticeFrame(RemoveActorNoticeOpcode, LocalSocialPresencePackets.Remove(departedActorId), 0);
                sendFrame = removeFrame;
            }

            var targetPeer = peer.Context;
            // Removal carries only a UID. Never remove a character already visible again.
            var targetIdentity = peer.Identity;
            enqueue([sendFrame], () => IsInPublicTown(targetPeer, targetIdentity, channelId, oldTown, oldArea, parties,
                waitingArea ? departedPartyId : null, bakalRaid, bakalCampArea ? departedBakalRaidId : null,
                raids, legacyRaidIsolated ? departedLegacyRaidId : null) && !Returned());
        }
    }

    // FindRaid validates recruiting lobbies only. Once admission finishes the runtime owns the roster.
    private static LocalSharedRaid? CurrentLegacyRaid(LocalRaidRecruiting raids, LocalPlayerIdentity member)
    {
        var state = raids.Snapshot;
        if (!state.Memberships.TryGetValue(member.Account, out var binding) || binding.Identity != member
            || !state.Raids.TryGetValue(binding.RaidId, out var raid))
            return null;
        if (raid.Phase == LocalRaidPhase.Recruiting)
            return raids.FindRaid(member);
        return raid.Phase == LocalRaidPhase.Running && state.Runtimes.TryGetValue(raid.RaidId, out var runtime)
            && runtime.Phase == LocalRaidSharedRuntimePhase.Running && !runtime.RetiredBindings.Contains(member)
            && !runtime.DisconnectedMembers.ContainsKey(member.Account)
            && raid.Members.Any(row => row.Identity == member)
            && raids.TryGetIdentity(member.Session.Id, out var current) && current == member ? raid : null;
    }

    private static LocalSharedRaidParty? ChatParty(LocalRaidRecruiting raids, LocalPlayerIdentity speaker)
        => raids.ConfirmedCombatParty(speaker) ?? raids.PreyCombatParty(speaker) ?? raids.FindParty(speaker);

    // Resolve the roster before writing the sender ACK. A transport queue may run much later.
    private static List<(RouteContext Peer, Func<bool> Current)> CapturePartyChat110(
        LocalPartyWorld? parties,
        Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid,
        LocalRaidRecruiting? raids,
        byte chatKind,
        ChatPeer sender)
    {
        var context = sender.Context;
        var recipients = new List<(RouteContext Peer, Func<bool> Current)>();
        var seen = new HashSet<Guid> { context.Session.Id };
        void Include(Guid session, Func<bool> sameGroup)
        {
            if (!seen.Add(session) || context.OnlinePeer(session) is not { TrySendBatch: not null } peer
                || peer.ChannelId != context.ChannelId || CaptureChatPeer(peer) is not { } recipient)
                return;
            recipients.Add((peer, () => sender.Current() && recipient.Current() && sameGroup()));
        }

        if (parties is not null)
        {
            var identity = LocalPartyModule.CaptureScope(context.Session, context.ChannelId, ready: false);
            var party = identity is null ? null : parties.For(identity);
            var speakerMember = party?.Members.FirstOrDefault(m => m.Identity == identity);
            if (party is not null && speakerMember is not null)
            {
                foreach (var member in party.Members)
                    Include(member.Identity.Session.Id, () => parties.For(speakerMember.Identity) is { } current
                        && current.Generation == party.Generation
                        && current.Members.Any(row => ReferenceEquals(row, speakerMember))
                        && current.Members.Any(row => ReferenceEquals(row, member))
                        && member.Identity.IsCurrent(false));
                return recipients;
            }
        }

        if (bakalRaid is not null && bakalRaid.TryGetActivePartyWireId(context.Session.Id) is { } wireId
            && bakalRaid.TryGetRaidId(context.Session.Id) is { } camp)
        {
            foreach (var session in bakalRaid.GetActivePartyPeerSessionIds(context.Session.Id))
                Include(session, () => bakalRaid.TryGetRaidId(context.Session.Id) == camp
                    && bakalRaid.TryGetActivePartyWireId(context.Session.Id) == wireId
                    && bakalRaid.AreSamePartyPeers(context.Session.Id, session));
            return recipients;
        }

        if (raids is not null && raids.TryGetIdentity(context.Session.Id, out var speaker))
        {
            var party = chatKind == 9 ? null : ChatParty(raids, speaker);
            if (party is not null)
            {
                foreach (var member in party.Members)
                    Include(member.Identity.Session.Id, () => ChatParty(raids, speaker) is { } current
                        && current.PartyId == party.PartyId && current.RaidId == party.RaidId
                        && current.Members.Any(row => row.Identity == member.Identity));
            }
            else if (CurrentLegacyRaid(raids, speaker) is { } raid && (chatKind == 9 || raid.Phase == LocalRaidPhase.Recruiting)
                && raid.Members.FirstOrDefault(row => row.Identity == speaker) is { } origin)
            {
                foreach (var member in raid.Members)
                    Include(member.Identity.Session.Id, () => CurrentLegacyRaid(raids, speaker) is { } current
                        && current.RaidId == raid.RaidId && (chatKind == 9 || current.Phase == LocalRaidPhase.Recruiting)
                        && CurrentLegacyRaid(raids, member.Identity)?.RaidId == current.RaidId
                        && current.Members.Any(row => row.Identity == speaker && row.ApprovalId == origin.ApprovalId)
                        && current.Members.Any(row => row.Identity == member.Identity && row.ApprovalId == member.ApprovalId));
            }
        }

        return recipients;
    }

    private static int DeliverChat110(List<(RouteContext Peer, Func<bool> Current)> recipients, byte[] frame)
    {
        int delivered = 0;
        foreach (var (peer, current) in recipients)
            if (current() && peer.TrySendBatch!([frame], current))
                delivered++;
        return delivered;
    }

    private static readonly object MegaphonePrepareLock = new();

    private sealed record ChatPeer(RouteContext Context, LocalCharacter Character, string Account, long Epoch, long? Selection)
    {
        public bool Current(uint? guildId = null)
        {
            var snapshot = Context.Session.Snapshot;
            return snapshot.Get<LocalAccountSnapshot>() is { } owner && owner.Account == Account && owner.Epoch == Epoch
                && snapshot.Get<LocalChannelState>()?.SelectionGeneration == Selection
                && CaptureReady(Context, snapshot) is { } current && current.Id == Character.Id && current.Created == Character.Created
                && (guildId is null || current.Gameplay.Guild?.Id == guildId);
        }
    }

    private static ChatPeer? CaptureChatPeer(RouteContext context)
    {
        var snapshot = context.Session.Snapshot;
        return CaptureReady(context, snapshot) is { } character && snapshot.Get<LocalAccountSnapshot>() is { } owner
            ? new(context, character, owner.Account, owner.Epoch, snapshot.Get<LocalChannelState>()?.SelectionGeneration)
            : null;
    }

    // The speaker can reselect while the ACK, private echo or inventory update waits.
    // Guard only personal replies. A paid broadcast still belongs to its original listeners.
    private static RouteContext BindSpeakerReplies(ChatPeer speaker)
    {
        var context = speaker.Context;
        bool Current() => speaker.Current();
        async ValueTask Send(byte[] frame, CancellationToken token)
        {
            if (!Current()) return;
            if (context.SendCompletedAsync is not { } send)
            {
                await context.SendAsync(frame, token);
                return;
            }
            try { await send(frame, Current, token); }
            catch (LocalPlayerProjectionStaleException) { }
        }
        return context with { SendAsync = Send };
    }

    private readonly record struct PublicArea(ushort Town, ushort Area, Guid? Group, uint? Bakal);

    // A private lobby can share its map coordinates with other parties or raids.
    // Freeze the original audience for chat and appearance updates and check both ends at delivery.
    private static PublicArea? AreaOf(RouteContext context, LocalPartyWorld? parties,
        Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid, LocalRaidRecruiting? raids,
        TownIdentity? expected = null)
    {
        var snapshot = context.Session.Snapshot;
        if (CaptureReady(context, snapshot, requireTownScene: true) is not { } actor
            || expected is { } identity && TownIdentity.Capture(snapshot, actor) != identity)
            return null;
        return AreaOf(context, snapshot, actor, parties, bakalRaid, raids);
    }

    private static PublicArea? AreaOf(RouteContext context, SessionSnapshot snapshot, LocalCharacter actor,
        LocalPartyWorld? parties, Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid, LocalRaidRecruiting? raids)
    {
        var channel = snapshot.Get<LocalChannelState>();
        if (HiddenTown(channel, actor))
            return null;
        if (OculusGroup(snapshot, actor) is { } oculus)
            return oculus == Guid.Empty ? null : new(actor.Town, actor.Area, oculus, null);
        if (IsClient110LegionWaitingArea(context.ChannelId, actor.Area))
        {
            var member = LocalPartyModule.CaptureScope(context.Session, context.ChannelId, ready: false);
            return member is not null && parties?.For(member) is { } party
                ? new(actor.Town, actor.Area, party.Generation, null) : null;
        }
        if (IsClient110BakalCampArea(context.ChannelId, actor.Area))
            return ResolveBakalRaidId(bakalRaid, context) is { } camp
                ? new(actor.Town, actor.Area, null, camp) : null;
        if (IsLegacyRaidIsolatedArea(context.ChannelId, actor.Area))
        {
            var raid = raids is not null ? ResolveLegacyRaidId(raids, context)
                : channel is null ? null : LocalTownVisibility.RaidAudience(snapshot,
                    snapshot.Get<LocalAccountSnapshot>()!, channel, context.ChannelId);
            return raid is { } id && id != Guid.Empty ? new(actor.Town, actor.Area, id, null) : null;
        }
        return new(actor.Town, actor.Area, null, null);
    }

    // C17 and C416 must agree on who was present before the sender's ACK and echo.
    private static List<(RouteContext Peer, Func<bool> Current)> CaptureChat110(ChatPeer sender, byte kind,
        LocalPartyWorld? parties, Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid, LocalRaidRecruiting? raids)
    {
        if (kind is 2 or 9)
            return CapturePartyChat110(parties, bakalRaid, raids, kind, sender);

        var context = sender.Context;
        bool channelWide = kind is 7 or 8;
        var origin = channelWide ? null : AreaOf(context, parties, bakalRaid, raids);
        if ((!channelWide && origin is null) || context.OnlinePeers is not { } peers)
            return [];
        var recipients = new List<(RouteContext Peer, Func<bool> Current)>();
        var seen = new HashSet<GameSession>();
        foreach (var peer in peers())
        {
            if (peer.Session == context.Session || peer.ChannelId != context.ChannelId
                || peer.TrySendBatch is null || !seen.Add(peer.Session)
                || CaptureChatPeer(peer) is not { } recipient
                || !channelWide && AreaOf(peer, parties, bakalRaid, raids) != origin)
                continue;
            bool Current() => sender.Current() && recipient.Current()
                && (channelWide || (AreaOf(context, parties, bakalRaid, raids) == origin
                    && AreaOf(peer, parties, bakalRaid, raids) == origin));
            recipients.Add((peer, Current));
        }
        return recipients;
    }

    private static List<ChatPeer> CaptureGuildChat(ChatPeer sender)
    {
        if (sender.Character.Gameplay.Guild is not { } guild)
            return [];
        var peers = CollectAllOnlineReadyPeers(sender.Context);
        peers.RemoveAll(peer => peer.Character.Gameplay.Guild?.Id != guild.Id);
        return peers;
    }

    private static async ValueTask<int> DeliverGuildChatAsync(ChatPeer sender, List<ChatPeer> peers,
        uint guildId, HashSet<ushort>? verifiedMembers, byte[] frame, CancellationToken token)
    {
        int delivered = 0;
        foreach (var peer in peers)
        {
            if (verifiedMembers is not null && !verifiedMembers.Contains(peer.Character.Id))
                continue;
            if (await DeliverPeerFrameAsync(peer.Context, frame,
                () => sender.Current(guildId) && peer.Current(guildId), token))
                delivered++;
        }
        return delivered;
    }

    private static List<ChatPeer> CollectAllOnlineReadyPeers(RouteContext context)
    {
        var result = new List<ChatPeer>();
        if (context.OnlinePeers is not { } peers)
            return result;

        var seen = new HashSet<GameSession>();
        foreach (var peer in peers())
        {
            if (peer.Session == context.Session || !seen.Add(peer.Session))
                continue;
            if (CaptureChatPeer(peer) is { } captured)
                result.Add(captured);
        }
        return result;
    }

    private static async ValueTask<bool> DeliverPeerFrameAsync(
        RouteContext recipient,
        byte[] frame,
        Func<bool> guard,
        CancellationToken token)
    {
        if (!guard())
            return false;
        if (recipient.TrySendBatch is { } enqueue)
            return enqueue([frame], guard);
        await LocalSocialDelivery.SendFramesAsync(recipient, [frame], token);
        return true;
    }

    private static async ValueTask RejectChatAsync(
        RouteContext context,
        ushort opcode,
        ushort sequence,
        string message,
        CancellationToken token)
    {
        await context.SendAsync(AckFrame(opcode, sequence, LocalChatPackets.Reply(false)), token);
        await context.SendAsync(NoticeFrame(LocalServerNoticePackets.Opcode, LocalServerNoticePackets.Announcement(message), sequence), token);
    }

    private static async ValueTask<bool> AuthorizePeerChatAsync(RouteContext peer, CancellationToken token)
    {
        try
        {
            var result = await peer.Session.SubmitAsync(new LocalChatAuthorizeCommand(), token);
            return result.Outcome is LocalChatOutcome { Accepted: true } || result.Outcome is null;
        }
        catch (LocalEntryLeaseException)
        {
            peer.Session.Cancel();
            return false;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return false;
        }
    }

    private static async ValueTask<ChatPeer?> ResolvePrivateTargetAsync(
        ChatPeer sender,
        ushort requestedTarget,
        string? requestedName,
        byte? requestedServer,
        CancellationToken token)
    {
        string targetName = requestedName ?? "";
        if (requestedServer is not (null or 0 or 1))
            return null;

        var senderContext = sender.Context;
        var allPeers = CollectAllOnlineReadyPeers(senderContext);
        allPeers.Add(sender);

        string key = LocalEntryRules.NameKey(targetName);
        var matches = allPeers
            .Where(p => LocalEntryRules.NameKey(p.Character.Name) == key)
            .Take(2)
            .ToArray();
        ChatPeer? target = matches.Length == 1 ? matches[0] : null;
        if (target is not null && requestedTarget is not (0 or ushort.MaxValue) && requestedTarget != target.Character.Id)
            target = null;

        if (target is not null && target.Context.Session != senderContext.Session)
        {
            if (!await AuthorizePeerChatAsync(target.Context, token) || !target.Current())
                target = null;
        }

        return target;
    }

    private static async ValueTask<(bool Ok, string? Error, HashSet<ushort>? VerifiedMembers, uint GuildId)> ResolveGuildAudienceAsync(
        RouteContext context,
        LocalCharacter speaker,
        ILocalGuildStore? guilds,
        CancellationToken token)
    {
        if (speaker.Gameplay.Guild is not { } membership)
            return (false, "当前角色尚未加入公会，无法发送公会聊天。", null, 0);

        if (guilds is null)
            return (true, null, null, membership.Id);

        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account is null || !LocalEntryRules.Owns(account, context.Session.Id) || account.Selected?.Gameplay.Guild?.Id != membership.Id)
            return (false, "公会成员资格已变化，请重新发送。", null, 0);

        try
        {
            var members = (await guilds.ReadGuildChatMembersAsync(account, token)).ToHashSet();
            if (!members.Contains(speaker.Id))
                return (false, "公会成员资格已变化，请重新发送。", null, 0);
            return (true, null, members, membership.Id);
        }
        catch (Exception ex) when (ex is LocalEntryLeaseException or LocalEntryPersistenceException or InvalidDataException)
        {
            return (false, "暂时无法核实公会成员资格，请稍后重试。", null, 0);
        }
    }

    private static async ValueTask<RouteResult> HandleMegaphoneAsync(
        WirePacket packet,
        RouteContext context,
        ChatPeer sender,
        byte kind,
        uint slot,
        string text,
        byte[]? linksBlob,
        byte linkCount,
        Action<uint>? prepareItem,
        string successOutcome,
        CancellationToken token)
    {
        var speaker = sender.Character;
        if (context.ChannelId is < 0 or > byte.MaxValue)
        {
            await RejectChatAsync(context, packet.Opcode, packet.Sequence, "当前频道不允许使用喇叭。", token);
            return new("Client110ChatRejected", $"megaphone_channel={context.ChannelId}");
        }
        if (speaker.Name.Length >= 30)
        {
            await RejectChatAsync(context, packet.Opcode, packet.Sequence, "角色名称超过喇叭显示长度，暂时无法发送。", token);
            return new("Client110ChatRejected", "speaker_name_too_long");
        }
        if (!LocalChatRules.ValidMessage(text, linkCount))
        {
            await RejectChatAsync(context, packet.Opcode, packet.Sequence, "聊天内容为空、过长或包含无效字符。", token);
            return new("Client110ChatRejected", "invalid_megaphone_text");
        }

        uint megaphoneItemId = LocalChatRules.MegaphoneItem(kind);
        if (megaphoneItemId != 0 && prepareItem is not null)
        {
            try
            {
                lock (MegaphonePrepareLock)
                    prepareItem(megaphoneItemId);
            }
            catch (Exception ex) when (ex is InvalidDataException or KeyNotFoundException or FileNotFoundException or OverflowException)
            {
                // Let LocalChatExecutor surface standard rejection feedback cleanly.
            }
        }

        byte channel = (byte)context.ChannelId;
        string guildName = speaker.Gameplay.Guild?.Name ?? "";
        byte[] noticeBody = linksBlob is null
            ? LocalChatPackets.Megaphone(kind, channel, speaker.Id, speaker.Name, text, links: null)
            : Client110SocialPackets.LinkedMegaphoneNotice(kind, channel, speaker.Id, speaker.Name, linksBlob, text, guildName);
        ushort noticeOpcode = linksBlob is null
            ? LocalChatPackets.MegaphoneOpcode
            : Client110SocialPackets.LinkedMegaphoneOpcode;
        byte[] selfFrame = NoticeFrame(noticeOpcode, noticeBody, packet.Sequence);
        byte[] peerFrame = NoticeFrame(noticeOpcode, noticeBody, 0);

        var submit = await context.Session.SubmitAsync(
            new LocalChatMegaphoneCommand(
                packet.Sequence,
                kind,
                slot,
                text,
                linksBlob is null ? "" : Convert.ToBase64String(linksBlob),
                linkCount)
            {
                Speaker = new LocalChatSpeakerIdentity(sender.Account, sender.Epoch, speaker.Id, speaker.Created, sender.Selection)
            },
            token);
        var outcome = submit.Outcome as LocalChatOutcome
            ?? throw new ProtocolException("Missing chat owner result");
        if (!outcome.Accepted)
        {
            await RejectChatAsync(context, packet.Opcode, packet.Sequence, outcome.Reason ?? "无法使用喇叭。", token);
            return new("Client110ChatRejected", outcome.Reason ?? "megaphone_rejected");
        }

        // Only confirmed consumption creates a broadcast. A retry remains ACK-only.
        var audience = outcome.Status == "Replay" ? null : CollectAllOnlineReadyPeers(context);
        int recipients = 1;
        bool serverWide = LocalChatRules.ServerWide(kind);
        try
        {
            await context.SendAsync(AckFrame(packet.Opcode, packet.Sequence, LocalChatPackets.Reply(true)), token);
            if (audience is null)
                return new("Client110ChatReplay");
            await context.SendAsync(selfFrame, token);
            await context.SendAsync(
                NoticeFrame(14, Client110AssetsSkillsModule.ConsumableSlotPacket110(outcome.Assets!, checked((ushort)slot)), packet.Sequence),
                token);
        }
        finally
        {
            // A lost reply cannot undo the debit. Use each listener's own bounded
            // transport even if the speaker has disconnected or cancelled its request.
            if (audience is not null)
            {
                foreach (var peer in audience)
                {
                    if (!serverWide && peer.Context.ChannelId != context.ChannelId)
                        continue;
                    try
                    {
                        if (await DeliverPeerFrameAsync(peer.Context, peerFrame,
                            () => peer.Current() && (serverWide || peer.Context.ChannelId == context.ChannelId),
                            CancellationToken.None))
                            recipients++;
                    }
                    catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException
                        or System.Net.Sockets.SocketException or System.Threading.Channels.ChannelClosedException)
                    {
                        // A failed listener cannot suppress delivery to the remaining audience.
                    }
                }
            }
        }

        await context.RecordResultAsync(
            successOutcome,
            $"kind={kind}; actor={speaker.Id}; slot={slot}; serverWide={serverWide}; recipients={recipients}; links={linkCount}; chars={text.Length}");
        return new(successOutcome, $"kind={kind}; links={linkCount}");
    }

    private sealed class PlainChatHandler(
        Client110GmBridge? gmBridge,
        LocalPartyWorld? parties,
        ILocalGuildStore? guilds,
        Action<uint>? prepareItem,
        Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid = null,
        LocalRaidRecruiting? raids = null) : IFrameHandler
    {
        private readonly object _gmPrepareLock = new();

        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = LocalChatPackets.Read(packet.Body, linked: false);
            if (CaptureChatPeer(context) is not { } sender)
            {
                await context.SendAsync(AckFrame(packet.Opcode, packet.Sequence, Client110EntryPackets.Failure(0)), token);
                return new("Client110ChatNoCharacter");
            }
            var speaker = sender.Character;

            if (req.Kind >= Client110SocialPackets.MaxChatKindExclusive)
            {
                await context.SendAsync(AckFrame(packet.Opcode, packet.Sequence, Client110EntryPackets.Failure(0)), token);
                return new("Client110ChatRejected", $"kind={req.Kind}");
            }

            if (gmBridge is not null && req.Text.StartsWith("//", StringComparison.Ordinal))
                return await HandleGmChatAsync(packet, req, speaker, context, gmBridge, token);

            context = BindSpeakerReplies(sender);
            // 1. Megaphone (standard consumable deduction + 188B N14 + N118 server/channel broadcast)
            if (LocalChatRules.MegaphoneItem(req.Kind) != 0)
            {
                return await HandleMegaphoneAsync(
                    packet, context, sender, req.Kind, req.Slot, req.Text,
                    linksBlob: null, linkCount: 0, prepareItem, "Client110ChatMegaphoneDelivered", token);
            }

            // 2. Private chat (N65, cross-channel lookup + offline notice)
            if (LocalChatPackets.NamesTarget(req.Kind))
            {
                if (!LocalChatRules.ValidMessage(req.Text, 0))
                {
                    await RejectChatAsync(context, packet.Opcode, packet.Sequence, "聊天内容为空、过长或包含无效字符。", token);
                    return new("Client110ChatRejected", "invalid_private_text");
                }
                bool conversation = req.Kind is 38 or 42;
                string targetName = req.TargetName ?? "";
                var target = await ResolvePrivateTargetAsync(sender, req.Target, targetName, req.Server, token);
                if (target is null)
                {
                    if (targetName.Length is 0 or > 30 || targetName.Any(char.IsControl))
                    {
                        await RejectChatAsync(context, packet.Opcode, packet.Sequence, "私聊对象名称无效。", token);
                        return new("Client110ChatRejected", "invalid_private_target");
                    }
                    byte[] offlineBody = LocalChatPackets.Private(conversation ? (byte)38 : (byte)1, 1, targetName, "", conversation ? targetName : null);
                    await context.SendAsync(AckFrame(packet.Opcode, packet.Sequence, LocalChatPackets.Reply(true)), token);
                    await context.SendAsync(NoticeFrame(LocalChatPackets.PrivateOpcode, offlineBody, packet.Sequence), token);
                    return new("Client110ChatTargetOffline", targetName);
                }

                string speakerName = speaker.Name;
                string peerName = target.Character.Name;
                byte[] outgoing = NoticeFrame(
                    LocalChatPackets.PrivateOpcode,
                    LocalChatPackets.Private(conversation ? (byte)38 : (byte)7, 0, conversation ? speakerName : peerName, req.Text, conversation ? peerName : null),
                    packet.Sequence);
                byte[] incoming = NoticeFrame(
                    LocalChatPackets.PrivateOpcode,
                    LocalChatPackets.Private(conversation ? (byte)38 : (byte)1, 0, speakerName, req.Text, conversation ? speakerName : null),
                    0);
                await context.SendAsync(AckFrame(packet.Opcode, packet.Sequence, LocalChatPackets.Reply(true)), token);
                await context.SendAsync(outgoing, token);
                if (target.Context.Session != context.Session)
                {
                    var targetPeer = target.Context;
                    await DeliverPeerFrameAsync(targetPeer, incoming, () => sender.Current() && target.Current(), token);
                }
                await context.RecordResultAsync("Client110ChatPrivateDelivered", $"kind={req.Kind}; actor={speaker.Id}; target={target.Character.Id}");
                return new("Client110ChatPrivateDelivered", $"kind={req.Kind}");
            }

            // 3. Guild chat (N65 guild notice, scoped strictly to guild members across channels)
            if (req.Kind == 6)
            {
                if (!LocalChatRules.ValidMessage(req.Text, 0))
                {
                    await RejectChatAsync(context, packet.Opcode, packet.Sequence, "聊天内容为空、过长或包含无效字符。", token);
                    return new("Client110ChatRejected", "invalid_guild_text");
                }
                var guildPeers = CaptureGuildChat(sender);
                var guildCheck = await ResolveGuildAudienceAsync(context, speaker, guilds, token);
                if (!guildCheck.Ok)
                {
                    await RejectChatAsync(context, packet.Opcode, packet.Sequence, guildCheck.Error!, token);
                    return new("Client110GuildChatRejected", guildCheck.Error);
                }

                byte[] guildBody = LocalChatPackets.Guild(speaker.Name, req.Text);
                byte[] selfGuildFrame = NoticeFrame(LocalChatPackets.PrivateOpcode, guildBody, packet.Sequence);
                byte[] peerGuildFrame = NoticeFrame(LocalChatPackets.PrivateOpcode, guildBody, 0);
                await context.SendAsync(AckFrame(packet.Opcode, packet.Sequence, LocalChatPackets.Reply(true)), token);
                await context.SendAsync(selfGuildFrame, token);

                int guildRecipients = 1 + await DeliverGuildChatAsync(sender, guildPeers,
                    guildCheck.GuildId, guildCheck.VerifiedMembers, peerGuildFrame, token);

                await context.RecordResultAsync("Client110GuildChatDelivered", $"guild={guildCheck.GuildId}; actor={speaker.Id}; recipients={guildRecipients}");
                return new("Client110GuildChatDelivered", $"guild={guildCheck.GuildId}");
            }

            // 4. Party & area/channel ordinary chat (N12 with 110CN trailing U32)
            if (!LocalChatRules.ValidMessage(req.Text, 0))
            {
                await RejectChatAsync(context, packet.Opcode, packet.Sequence, "聊天内容为空、过长或包含无效字符。", token);
                return new("Client110ChatRejected", "invalid_text");
            }

            var audience = CaptureChat110(sender, req.Kind, parties, bakalRaid, raids);
            byte[] notice = Client110SocialPackets.ChatNotice(req.Kind, speaker.Id, req.Text, speaker.Gameplay.Guild?.Name ?? "");
            byte[] selfFrame = NoticeFrame(Client110SocialPackets.ChatNoticeOpcode, notice, packet.Sequence);
            byte[] peerFrame = NoticeFrame(Client110SocialPackets.ChatNoticeOpcode, notice, 0);
            await context.SendAsync(AckFrame(packet.Opcode, packet.Sequence, LocalChatPackets.Reply(true)), token);
            await context.SendAsync(selfFrame, token);
            int recipients = 1 + DeliverChat110(audience, peerFrame);

            await context.RecordResultAsync(
                "Client110ChatDelivered",
                $"kind={req.Kind}; actor={speaker.Id}; recipients={recipients}; chars={req.Text.Length}");
            return new("Client110ChatDelivered", $"kind={req.Kind}");
        }

        private async ValueTask<RouteResult> HandleGmChatAsync(
            WirePacket packet,
            LocalChatRequest req,
            LocalCharacter speaker,
            RouteContext context,
            Client110GmBridge bridge,
            CancellationToken token)
        {
            var gate = LocalSessionProjectionGate.For(context.Session);
            await gate.WaitAsync(token);
            try
            {
                await context.SendAsync(AckFrame(packet.Opcode, packet.Sequence, LocalChatPackets.Reply(true)), token);

                ValueTask SendFeedbackAsync(string text)
                    => context.SendAsync(
                        NoticeFrame(Client110SocialPackets.ChatNoticeOpcode,
                            Client110SocialPackets.ChatNotice(req.Kind, speaker.Id, text),
                            packet.Sequence),
                        token);

                var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
                if (account is null || !LocalEntryRules.Owns(account, context.Session.Id))
                    throw new ProtocolException("GM account lease lost");

                if (!bridge.Policy.CanUse(account.Account))
                {
                    await context.RecordResultAsync("Client110GmForbidden", JsonSerializer.Serialize(new
                    {
                        Account = account.Account,
                        Character = speaker.Id,
                        Text = req.Text
                    }));
                    await SendFeedbackAsync("[GM] 当前账号没有GM命令权限");
                    return new("Client110GmForbidden", "Account is not authorized for GM commands");
                }

                string commandText = req.Text.Trim();
                if (!LocalGmParser.TryParse(commandText, out var parsed, out string? parseIssue))
                {
                    await context.RecordResultAsync("Client110GmRejected", JsonSerializer.Serialize(new
                    {
                        Account = account.Account,
                        Text = commandText,
                        Reason = parseIssue
                    }));
                    await SendFeedbackAsync($"[GM] 命令无效：{parseIssue}");
                    return new("Client110GmRejected", parseIssue);
                }

                if (parsed!.Operation is not (LocalGmOperation.Item or LocalGmOperation.Quest or LocalGmOperation.QuestClear2 or LocalGmOperation.Level))
                {
                    string verb = commandText.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
                    await context.RecordResultAsync("Client110GmUnsupported", JsonSerializer.Serialize(new
                    {
                        Account = account.Account,
                        parsed.Operation,
                        Text = commandText
                    }));
                    await SendFeedbackAsync($"[GM] 110CN 暂不支持 {verb} 命令");
                    return new("Client110GmUnsupported", $"Unsupported 110CN GM operation: {parsed.Operation}");
                }

                if (parsed.Operation == LocalGmOperation.Item && bridge.PrepareItem is { } prepareItem)
                {
                    try
                    {
                        lock (_gmPrepareLock)
                            prepareItem(parsed.Id);
                    }
                    catch (Exception ex) when (ex is InvalidDataException or KeyNotFoundException or FileNotFoundException or OverflowException)
                    {
                        await context.RecordResultAsync("Client110GmResourceRejected", JsonSerializer.Serialize(new
                        {
                            parsed.Id,
                            Reason = ex.Message
                        }));
                        await SendFeedbackAsync($"[GM] 物品准备失败：{ex.Message}");
                        return new("Client110GmResourceRejected", ex.Message);
                    }
                }

                var beforeGmAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                var effect = await context.Session.SubmitAsync(
                    new LocalGmCommand(commandText, Guid.NewGuid().ToString("N")),
                    token);
                var outcome = effect.Outcome as LocalGmOutcome
                    ?? throw new ProtocolException("Unexpected GM owner result");

                await context.RecordResultAsync("Client110Gm" + outcome.Result, JsonSerializer.Serialize(new
                {
                    outcome.Operation,
                    outcome.Id,
                    outcome.Count,
                    outcome.Reason,
                    Account = outcome.Account.Account,
                    Character = outcome.Account.Selected?.Id,
                    Revision = outcome.Account.Selected?.Revision,
                    ClientUI = "NOT_OBSERVED"
                }));

                if (outcome.Result == LocalGmStatus.LeaseLost)
                    throw new ProtocolException("GM account lease lost");

                if (outcome.Result == LocalGmStatus.Granted
                    && outcome.Operation == LocalGmOperation.Item
                    && outcome.Assets is { } grantedAssets)
                {
                    await Client110AssetsSkillsModule.ProjectBagAsync(context, packet.Sequence, grantedAssets, token);
                    bool premiumChanged = beforeGmAssets is null
                        ? grantedAssets.Premium != LocalAccountPremium.Empty
                        : beforeGmAssets.Premium != grantedAssets.Premium;
                    if (premiumChanged)
                    {
                        await Client110MallGiftModule.ProjectPremiumContractsAsync(
                            context, packet.Sequence, grantedAssets.Premium, DateTimeOffset.UtcNow,
                            includeZeroCharSlots: false, token,
                            previousSkillMasterExpiresAt: beforeGmAssets?.Premium.SkillMasterExpiresAt);
                    }
                    await SendFeedbackAsync($"[GM] 已发放物品 {outcome.Id} x{outcome.Count}");
                }
                else if (outcome.Result is LocalGmStatus.QuestAccepted or LocalGmStatus.QuestCleared
                    && outcome.Account.Selected is { } updatedChar)
                {
                    await ProjectQuests110Async(context, packet.Sequence, updatedChar, bridge.Quests, outcome.Assets, token, bridge.UnlockSpecialChannelQuests);
                    string actionLabel = outcome.Result == LocalGmStatus.QuestAccepted ? "已接取任务" : "已完成任务";
                    await SendFeedbackAsync($"[GM] {actionLabel} {outcome.Id}");
                }
                else if (outcome.Result == LocalGmStatus.LevelSet
                    && outcome.Account.Selected is { } leveledChar)
                {
                    var actor = LocalEntryModule.View(leveledChar);
                    await context.SendAsync(NoticeFrame(37, LocalEntryModule.CharacterState(leveledChar), packet.Sequence), token);
                    await context.SendAsync(NoticeFrame(2, LocalActorProjection.Mode0(context, actor), packet.Sequence), token);
                    if (outcome.Assets is { } leveledAssets)
                    {
                        await context.SendAsync(NoticeFrame(2, LocalActorProjection.Mode1(context, actor, true, leveledAssets), packet.Sequence), token);
                        await Client110AssetsSkillsModule.ProjectAllWorn188Async(context, packet.Sequence, leveledChar, leveledAssets, token);
                    }
                    await Client110AssetsSkillsModule.ProjectSkillsAsync(context, packet.Sequence, leveledChar, token);
                    await ProjectQuests110Async(context, packet.Sequence, leveledChar, bridge.Quests, outcome.Assets, token, bridge.UnlockSpecialChannelQuests);
                    await SendFeedbackAsync($"[GM] 已将角色等级调整为 Lv.{leveledChar.Level}（可直接前往频道切换进入巴卡尔攻坚战）");
                }
                else if (outcome.Result == LocalGmStatus.Unchanged && outcome.Operation == LocalGmOperation.Level)
                {
                    await SendFeedbackAsync($"[GM] 角色当前已经是 Lv.{outcome.Id}");
                }
                else
                {
                    string message = outcome.Result == LocalGmStatus.Forbidden
                        ? "当前账号没有GM命令权限"
                        : outcome.Reason ?? outcome.Result.ToString();
                    await SendFeedbackAsync($"[GM] {message}");
                }

                return new("Client110Gm" + outcome.Result, outcome.Reason);
            }
            finally
            {
                gate.Release();
            }
        }

        private static async ValueTask ProjectQuests110Async(
            RouteContext context,
            ushort sequence,
            LocalCharacter character,
            ILocalQuestCatalog? quests,
            LocalAssetsSnapshot? assets,
            CancellationToken token,
            bool unlockSpecialChannelQuests = false)
        {
            var activeRows = BuildActiveQuestRows(context, character, quests, assets);
            await context.SendAsync(
                NoticeFrame(Client110QuestPackets.ActiveQuestsOpcode, Client110QuestPackets.ActiveQuests(activeRows), sequence),
                token);

            if (quests is not null && character.Level > 0 && character.Gameplay.Initialized)
            {
                var available = Client110QuestsCommerceModule.BuildAvailableQuestIds(character, quests, assets, context.PreparedQuestTicket);
                await context.SendAsync(
                    NoticeFrame(Client110QuestPackets.AvailableQuestsOpcode, Client110QuestPackets.AvailableQuests(character.Level, available), sequence),
                    token);
            }

            var cleared = Client110QuestsCommerceModule.BuildClearedQuestIds(character, unlockSpecialChannelQuests, quests);
            await context.SendAsync(
                NoticeFrame(Client110QuestPackets.ClearedQuestsOpcode, Client110QuestPackets.ClearedQuests(cleared), sequence),
                token);
        }

        private static (ushort QuestId, uint Remaining)[] BuildActiveQuestRows(
            RouteContext context,
            LocalCharacter character,
            ILocalQuestCatalog? quests,
            LocalAssetsSnapshot? assets)
        {
            var active = character.Gameplay.Quests.Active;
            if (active.IsEmpty)
                return [];

            assets ??= context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            bool inDungeon = context.Session.Snapshot.Get<LocalDungeonState>() is
            {
                Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready
            };

            var rows = new List<(ushort QuestId, uint Remaining)>(active.Count);
            foreach (var entry in active.OrderBy(kvp => kvp.Key))
            {
                if (entry.Key == 0 || entry.Key >= Client110QuestPackets.MaxClearedQuestId)
                    continue;

                uint remaining = entry.Value.Remaining.IsDefaultOrEmpty ? 0u : entry.Value.Remaining[0];
                if (quests is not null && assets is not null && quests.Get(entry.Key) is { } definition)
                {
                    try
                    {
                        remaining = LocalQuestsRules.Remaining(character, assets, definition, quests, inDungeon);
                    }
                    catch (InvalidDataException)
                    {
                        // Fall back to persisted active counter when catalog/asset projection is partial.
                    }
                }
                rows.Add((entry.Key, remaining));
            }
            return rows.ToArray();
        }
    }

    private sealed class LinkedChatHandler(
        LocalPartyWorld? parties,
        ILocalGuildStore? guilds,
        Action<uint>? prepareItem,
        Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid = null,
        LocalRaidRecruiting? raids = null) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110SocialPackets.ReadLinkedChatRequest(packet.Body);
            if (req.Links.Count is 0 or > byte.MaxValue)
                throw new ProtocolException("110CN linked chat requires 1 to 255 item links");

            for (int i = 0; i < req.Links.Count; i++)
                Client110SocialPackets.ValidateItemLink(req.Links[i]);

            if (CaptureChatPeer(context) is not { } sender)
            {
                await context.SendAsync(AckFrame(packet.Opcode, packet.Sequence, Client110EntryPackets.Failure(0)), token);
                return new("Client110LinkedChatNoCharacter");
            }
            var speaker = sender.Character;

            if (req.Kind >= Client110SocialPackets.MaxChatKindExclusive || context.ChannelId is < 0 or > byte.MaxValue)
            {
                await context.SendAsync(AckFrame(packet.Opcode, packet.Sequence, Client110EntryPackets.Failure(0)), token);
                return new("Client110LinkedChatRejected", $"kind={req.Kind}; channel={context.ChannelId}");
            }

            context = BindSpeakerReplies(sender);
            byte[] linksBlob = req.PackLinksBlob();
            byte linkCount = (byte)req.Links.Count;
            string guildName = speaker.Gameplay.Guild?.Name ?? "";

            // 1. Linked megaphone (N358 + standard consumable deduction + 188B N14 + server/channel broadcast)
            if (LocalChatRules.MegaphoneItem(req.Kind) != 0)
            {
                return await HandleMegaphoneAsync(
                    packet, context, sender, req.Kind, req.Slot, req.Text,
                    linksBlob, linkCount, prepareItem, "Client110LinkedChatDelivered", token);
            }

            // Validate before looking up other players or writing a bounded N356/N357 string.
            if (!LocalChatRules.ValidMessage(req.Text, linkCount))
            {
                await RejectChatAsync(context, packet.Opcode, packet.Sequence, "聊天内容或物品链接无效。", token);
                return new("Client110LinkedChatRejected", "invalid_linked_text");
            }

            // 2. Linked private chat (N357, no trailing peer DSTR, no trailing U32)
            if (LocalChatPackets.NamesTarget(req.Kind))
            {
                bool conversation = req.Kind is 38 or 42;
                string targetName = req.TargetName ?? "";
                var target = await ResolvePrivateTargetAsync(sender, req.Target, targetName, req.Server, token);
                if (target is null)
                {
                    if (targetName.Length is 0 or > 30 || targetName.Any(char.IsControl))
                    {
                        await RejectChatAsync(context, packet.Opcode, packet.Sequence, "私聊对象名称无效。", token);
                        return new("Client110LinkedChatRejected", "invalid_private_target");
                    }
                    byte[] offlineNotice = Client110SocialPackets.LinkedPrivateNotice(
                        conversation ? (byte)38 : (byte)1, 1, targetName, linksBlob, "");
                    await context.SendAsync(AckFrame(packet.Opcode, packet.Sequence, LocalChatPackets.Reply(true)), token);
                    await context.SendAsync(NoticeFrame(Client110SocialPackets.LinkedPrivateChatNoticeOpcode, offlineNotice, packet.Sequence), token);
                    return new("Client110LinkedChatTargetOffline", targetName);
                }

                string speakerName = speaker.Name;
                string peerName = target.Character.Name;
                byte[] outgoing = NoticeFrame(
                    Client110SocialPackets.LinkedPrivateChatNoticeOpcode,
                    Client110SocialPackets.LinkedPrivateNotice(
                        conversation ? (byte)38 : (byte)7, 0, conversation ? speakerName : peerName, linksBlob, req.Text, guildName),
                    packet.Sequence);
                byte[] incoming = NoticeFrame(
                    Client110SocialPackets.LinkedPrivateChatNoticeOpcode,
                    Client110SocialPackets.LinkedPrivateNotice(
                        conversation ? (byte)38 : (byte)1, 0, speakerName, linksBlob, req.Text, guildName),
                    0);
                await context.SendAsync(AckFrame(packet.Opcode, packet.Sequence, LocalChatPackets.Reply(true)), token);
                await context.SendAsync(outgoing, token);
                if (target.Context.Session != context.Session)
                {
                    var targetPeer = target.Context;
                    await DeliverPeerFrameAsync(targetPeer, incoming, () => sender.Current() && target.Current(), token);
                }

                await context.RecordResultAsync(
                    "Client110LinkedChatDelivered",
                    $"kind={req.Kind}; actor={speaker.Id}; target={target.Character.Id}; links={linkCount}; chars={req.Text.Length}");
                return new("Client110LinkedChatDelivered", $"kind={req.Kind}; links={linkCount}");
            }

            // 3. Linked guild chat (N357 kind=6, strictly scoped to guild members across channels)
            if (req.Kind == 6)
            {
                var guildPeers = CaptureGuildChat(sender);
                var guildCheck = await ResolveGuildAudienceAsync(context, speaker, guilds, token);
                if (!guildCheck.Ok)
                {
                    await RejectChatAsync(context, packet.Opcode, packet.Sequence, guildCheck.Error!, token);
                    return new("Client110LinkedChatRejected", guildCheck.Error);
                }

                byte[] guildNotice = Client110SocialPackets.LinkedPrivateNotice(6, 0, speaker.Name, linksBlob, req.Text, guildName);
                byte[] selfGuildFrame = NoticeFrame(Client110SocialPackets.LinkedPrivateChatNoticeOpcode, guildNotice, packet.Sequence);
                byte[] peerGuildFrame = NoticeFrame(Client110SocialPackets.LinkedPrivateChatNoticeOpcode, guildNotice, 0);
                await context.SendAsync(AckFrame(packet.Opcode, packet.Sequence, LocalChatPackets.Reply(true)), token);
                await context.SendAsync(selfGuildFrame, token);

                int guildRecipients = 1 + await DeliverGuildChatAsync(sender, guildPeers,
                    guildCheck.GuildId, guildCheck.VerifiedMembers, peerGuildFrame, token);

                await context.RecordResultAsync(
                    "Client110LinkedChatDelivered",
                    $"kind=6; guild={guildCheck.GuildId}; actor={speaker.Id}; links={linkCount}; recipients={guildRecipients}; chars={req.Text.Length}");
                return new("Client110LinkedChatDelivered", $"kind=6; links={linkCount}");
            }

            // 4. Linked party & ordinary/area chat (N356, no trailing U32)
            var audience = CaptureChat110(sender, req.Kind, parties, bakalRaid, raids);
            byte[] areaNotice = Client110SocialPackets.LinkedAreaNotice(req.Kind, speaker.Id, linksBlob, req.Text, guildName);
            byte[] selfFrame = NoticeFrame(Client110SocialPackets.LinkedAreaChatNoticeOpcode, areaNotice, packet.Sequence);
            byte[] peerFrame = NoticeFrame(Client110SocialPackets.LinkedAreaChatNoticeOpcode, areaNotice, 0);

            await context.SendAsync(AckFrame(packet.Opcode, packet.Sequence, LocalChatPackets.Reply(true)), token);
            await context.SendAsync(selfFrame, token);

            int recipients = 1;
            recipients += DeliverChat110(audience, peerFrame);

            await context.RecordResultAsync(
                "Client110LinkedChatDelivered",
                $"kind={req.Kind}; actor={speaker.Id}; links={linkCount}; recipients={recipients}; chars={req.Text.Length}");
            return new("Client110LinkedChatDelivered", $"kind={req.Kind}; links={linkCount}");
        }
    }

    private sealed class VisibilityHandler(
        IFrameHandler inner,
        LocalPartyWorld? parties = null,
        Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid = null,
        LocalRaidRecruiting? raids = null) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            // 110CN 军团/开战（81/83/84/91）准备房间强制组队；巴卡尔（82）营地（Area >= 2）强制已入攻坚队。
            if (packet.Opcode == LocalEntryPackets.TownChangeOpcode && context.Client110Bridge)
            {
                if (LocalSpecialChannelRules.IsClient110LegionOrPreBakal(context.ChannelId) && parties is not null)
                {
                    var req = Client110EntryPackets.ReadTownChangeRequest(packet.Body);
                    if (IsClient110LegionWaitingArea(context.ChannelId, req.Area)
                        && ResolvePartyId(parties, context) is null)
                    {
                        await context.SendAsync(
                            AckFrame(LocalEntryPackets.TownChangeOpcode, packet.Sequence,
                                Client110EntryPackets.TownChangeRejected(req.Town, req.Area)),
                            token);
                        await context.SendAsync(
                            NoticeFrame(LocalServerNoticePackets.Opcode,
                                LocalServerNoticePackets.Announcement("请先创建或加入队伍后再进入作战准备房间。"),
                                packet.Sequence),
                            token);
                        await context.RecordResultAsync("Client110LegionWaitingAreaRequiresParty",
                            $"ch={context.ChannelId}; town={req.Town}; area={req.Area}");
                        return new("Client110LegionWaitingAreaRequiresParty");
                    }
                }
                else if (context.ChannelId == Client110BakalRaidPackets.ChannelId && bakalRaid is not null)
                {
                    var req = Client110EntryPackets.ReadTownChangeRequest(packet.Body);
                    if (IsClient110BakalCampArea(context.ChannelId, req.Area)
                        && ResolveBakalRaidId(bakalRaid, context) is null)
                    {
                        await context.SendAsync(
                            AckFrame(LocalEntryPackets.TownChangeOpcode, packet.Sequence,
                                Client110EntryPackets.TownChangeRejected(req.Town, req.Area)),
                            token);
                        await context.SendAsync(
                            NoticeFrame(LocalServerNoticePackets.Opcode,
                                LocalServerNoticePackets.Announcement("请先创建或加入巴卡尔攻坚队后再进入作战营地。"),
                                packet.Sequence),
                            token);
                        await context.RecordResultAsync("Client110BakalCampRequiresRaid",
                            $"ch={context.ChannelId}; town={req.Town}; area={req.Area}");
                        return new("Client110BakalCampRequiresRaid");
                    }
                }
            }

            var beforeAccount = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            bool hadTownRecovery = beforeAccount is not null
                && context.Session.Snapshot.Get<LocalTownRecovery>() is { } beforeRecovery
                && beforeRecovery.Current(beforeAccount);
            var beforeSnapshot = context.Session.Snapshot;
            var before = CaptureReady(context, beforeSnapshot, requireTownScene: true);
            var beforePartyId = before is not null ? ResolvePartyId(parties, context) : null;
            var beforeBakalRaidId = before is not null ? ResolveBakalRaidId(bakalRaid, context) : null;
            var beforeLegacyRaidId = before is not null ? ResolveLegacyRaidId(raids, context) : null;
            var result = await inner.HandleAsync(packet, context, token);

            // 单人零干扰铁律：无在线同频道其他已 TownReady 角色时绝不发送任何额外可见性包。
            if (context.OnlinePeers is null)
                return result;

            var otherPeers = CollectOtherReadyTownPeers(context);
            if (otherPeers.Count == 0)
                return result;

            var afterSnapshot = context.Session.Snapshot;
            var afterAccount = afterSnapshot.Get<LocalAccountSnapshot>();
            bool stillInTownRecovery = afterAccount is not null
                && afterSnapshot.Get<LocalTownRecovery>() is { } afterRecovery
                && afterRecovery.Current(afterAccount);
            bool recoveredToTown = hadTownRecovery && !stillInTownRecovery;
            var after = CaptureReady(context, afterSnapshot, requireTownScene: true);

            // 只向原公共场景里的玩家移除角色，避免私人房间相互广播。
            if (before is not null
                && !HiddenTown(beforeSnapshot.Get<LocalChannelState>(), before)
                && (after is null || after.Id != before.Id || after.Town != before.Town || after.Area != before.Area))
            {
                NotifyLeave(otherPeers, context.ChannelId, before.Town, before.Area, before.Id,
                    context, after, parties, beforePartyId, bakalRaid, beforeBakalRaidId, raids, beforeLegacyRaidId,
                    OculusGroup(beforeSnapshot, before), departedBefore: before);
            }

            if (after is null
                || HiddenTown(afterSnapshot.Get<LocalChannelState>(), after)
                || (!recoveredToTown
                    && result.Outcome is "LocalEntryRejected" or "LocalEntryPositionIgnored" or "LocalEntryLobbyMovementIgnored"
                        or "Client110TeleportRejected" or "Client110TeleportPersistenceFailure"
                        or "Client110AuraTeleportRejected" or "Client110AuraTeleportPersistenceFailure"))
                return result;

            var afterPartyId = IsClient110LegionWaitingArea(context.ChannelId, after.Area)
                ? ResolvePartyId(parties, context)
                : null;
            var afterBakalRaidId = IsClient110BakalCampArea(context.ChannelId, after.Area)
                ? ResolveBakalRaidId(bakalRaid, context)
                : null;
            var afterLegacyRaidId = IsLegacyRaidIsolatedArea(context.ChannelId, after.Area)
                ? ResolveLegacyRaidId(raids, context)
                : null;

            var actorIdentity = TownIdentity.Capture(afterSnapshot, after);
            var sameScenePeers = otherPeers
                .Where(peer => actorIdentity.OculusParty != Guid.Empty && peer.Identity.OculusParty == actorIdentity.OculusParty
                    && CanSeePeerInScene(context, after, peer.Context, peer.Character, parties, bakalRaid, raids))
                .DistinctBy(static peer => peer.Character.Id)
                .ToArray();
            if (sameScenePeers.Length == 0)
                return result;

            ushort targetTown = after.Town;
            ushort targetArea = after.Area;
            bool specialLobby = IsSpecialLobby(afterSnapshot.Get<LocalChannelState>());
            bool StillHere(RouteContext participant, TownIdentity identity)
                => IsInPublicTown(participant, identity, context.ChannelId, targetTown, targetArea,
                    parties, afterPartyId, bakalRaid, afterBakalRaidId, raids, afterLegacyRaidId);

            // 选图退出(C132)或副本回城(C42/C72/死亡超时)后，客户端由 N23+N24(仅自己) 回到城镇并经首次 C35/C623 解除
            // LocalTownRecovery 屏障；此时必须与进城/切区同等触发双向同屏重投影，防止队友/同图玩家隐身消失。
            // An inventory request can finish recovery before the first lobby movement confirms placement.
            bool placedInLobby = packet.Opcode is PositionCommandOpcode or LocalEntryPackets.MotionOpcode
                && beforeSnapshot.Get<LocalChannelState>() is { Kind: LocalChannelKind.SpecialLobby, PendingPlacement: true }
                && afterSnapshot.Get<LocalChannelState>() is { Kind: LocalChannelKind.SpecialLobby, PendingPlacement: false };
            if (recoveredToTown || placedInLobby
                || packet.Opcode is LocalEntryPackets.SyncOpcode
                or LocalEntryPackets.BootstrapOpcode
                or LocalEntryPackets.TownChangeOpcode
                or LocalEntryPackets.RoomReturnOpcode
                or Client110FestivalItemsPackets.TeleportOpcode
                or Client110FestivalItemsPackets.AuraTeleportOpcode)
            {
                bool incrementalSelf = specialLobby || recoveredToTown;
                bool ViewerCurrent() => StillHere(context, actorIdentity);
                bool Visible(ReadyPeer peer) => StillHere(peer.Context, peer.Identity);
                LocalCharacterView? PositionNow(ReadyPeer peer, LocalCharacterView view)
                {
                    // A peer may have moved while this connection waited for roster writes.
                    var snapshot = peer.Context.Session.Snapshot;
                    if (CaptureReady(peer.Context, snapshot, requireTownScene: true) is not { } latest
                        || TownIdentity.Capture(snapshot, latest) != peer.Identity
                        || latest.Town != targetTown || latest.Area != targetArea || !Visible(peer))
                        return null;
                    return view with { X = latest.X, Y = latest.Y, Direction = latest.Direction, AreaState = (byte)(latest.State | 1) };
                }
                async ValueTask<bool> SendViewAsync(byte[] frame, Func<bool> current)
                {
                    if (!current()) return false;
                    if (context.SendCompletedAsync is not { } send)
                    {
                        await context.SendAsync(frame, token);
                        return true;
                    }
                    try { await send(frame, current, token); return true; }
                    catch (LocalPlayerProjectionStaleException) { return false; }
                }

                var shown = new List<(ReadyPeer Peer, LocalCharacterView View)>(sameScenePeers.Length);
                foreach (var peer in sameScenePeers)
                {
                    bool Current() => ViewerCurrent() && Visible(peer);
                    var snapshot = peer.Context.Session.Snapshot;
                    if (!Current() || CaptureReady(peer.Context, snapshot, requireTownScene: true) is not { } current
                        || TownIdentity.Capture(snapshot, current) != peer.Identity)
                        continue;
                    var otherView = BuildView(peer.Context, current) with
                    {
                        // Bit0 enables the native town actor click/menu guard (0x143ffd6b9 / 0x14400ecd4).
                        AreaState = (byte)(current.State | 1)
                    };
                    var roster = NoticeFrame(LocalEntryPackets.RosterOpcode,
                        LocalActorProjection.Client110Mode0(context, snapshot, otherView), packet.Sequence);
                    if (!await SendViewAsync(roster, Current)) continue;
                    if (incrementalSelf)
                    {
                        // Recovery and special lobbies use incremental N23 to preserve open windows.
                        if (PositionNow(peer, otherView) is { } area)
                            await SendViewAsync(NoticeFrame(LocalEntryPackets.AreaOpcode,
                                Client110EntryPackets.Area(area), packet.Sequence), Current);
                    }
                    else shown.Add((peer, otherView));
                }

                // A stale member must not cancel other actors' positions. Each retry removes
                // at least one original member and never admits a late arrival.
                while (shown.Count > 0 && ViewerCurrent())
                {
                    var views = new List<LocalCharacterView>(shown.Count);
                    for (int index = 0; index < shown.Count;)
                    {
                        var row = shown[index];
                        if (PositionNow(row.Peer, row.View) is not { } position)
                        {
                            shown.RemoveAt(index);
                            continue;
                        }
                        views.Add(position);
                        index++;
                    }
                    if (views.Count == 0) break;
                    var town = NoticeFrame(LocalEntryPackets.TownOpcode,
                        Client110SocialPackets.TownSnapshot(targetTown, targetArea, views), packet.Sequence);
                    if (await SendViewAsync(town, () => ViewerCurrent() && shown.All(row => Visible(row.Peer)))
                        || shown.RemoveAll(row => !Visible(row.Peer)) == 0)
                        break;
                }

                var selfView = BuildView(context, after) with
                {
                    AreaState = (byte)(after.State | 1)
                };
                byte[] selfMode0Frame = NoticeFrame(
                    LocalEntryPackets.RosterOpcode,
                    LocalActorProjection.Client110Mode0(context, afterSnapshot, selfView),
                    0);
                // 对已在同区域内的其他玩家必须始终发送 N23 (ENUM_NOTIPACKET_USER_AREA) 单人增量入场：
                // 110CN DNF.exe 收到 N24 (0x143ffcc30, ENUM_NOTIPACKET_AREA_USERS) 会执行全量区域重载并强行关闭所有已打开 UI 窗口。
                byte[] selfEnterFrame = PeerAreaFrame110(selfView, after, 0);

                foreach (var peer in sameScenePeers)
                {
                    if (peer.Context.TrySendBatch is not { } enqueue)
                        continue;

                    var targetPeer = peer.Context;
                    var targetIdentity = peer.Identity;
                    enqueue(
                        [selfMode0Frame, selfEnterFrame],
                        () => StillHere(context, actorIdentity) && StillHere(targetPeer, targetIdentity));
                }

                return result;
            }

            if (packet.Opcode is PositionCommandOpcode or LocalEntryPackets.MotionOpcode)
            {
                // 110CN DNF.exe 实证：
                // - N22 (0x400f500, 9B) 与 N546 (0x400f9c0, 15B) 均调用 actor->vtable[+0x960](x, y, grid[1..9], speed) 推演移动；
                // - C35 必须透传真实 1..9 运动方向与移速 speed（绝不硬编码 100 或误填静态朝向 after.Direction）；
                // - C623 对应 15B 原生 N546 (ENUM_NOTIPACKET_USER_STATE_MOTION)，完整同步移动方向、移速与视觉动作状态。
                byte[] moveFrame;
                if (packet.Opcode == LocalEntryPackets.MotionOpcode && packet.Body.Length == 13)
                {
                    var motionReq = LocalEntryPackets.ReadMotionRequest(packet.Body);
                    moveFrame = NoticeFrame(
                        Client110SocialPackets.MotionNoticeOpcode,
                        Client110SocialPackets.MotionNotice(
                            after.Id,
                            after.X,
                            after.Y,
                            motionReq.GridDirection,
                            motionReq.Speed,
                            motionReq.VisualState,
                            motionReq.StateParameter),
                        0);
                }
                else if (packet.Opcode == PositionCommandOpcode && packet.Body.Length == 7)
                {
                    var posReq = LocalEntryPackets.ReadPositionRequest(packet.Body);
                    moveFrame = NoticeFrame(
                        LocalEntryPackets.PositionOpcode,
                        LocalEntryPackets.Position(after.Id, after.X, after.Y, posReq.GridDirection, posReq.Speed),
                        0);
                }
                else
                {
                    moveFrame = NoticeFrame(
                        LocalEntryPackets.PositionOpcode,
                        LocalEntryPackets.Position(after.Id, after.X, after.Y, after.Direction, after.WireTail),
                        0);
                }

                foreach (var peer in sameScenePeers)
                {
                    if (peer.Context.TrySendBatch is not { } enqueue)
                        continue;

                    var targetPeer = peer.Context;
                    var targetIdentity = peer.Identity;
                    enqueue(
                        [moveFrame],
                        () => StillHere(context, actorIdentity) && StillHere(targetPeer, targetIdentity));
                }
            }

            return result;
        }
    }
}
