using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

public static class Client110HostM5Tests
{
    private static readonly Encoding Gb18030 = CreateGb18030();
    private static readonly string ResourceHash = new('A', 64);

    private static readonly string[] StatKeys =
    [
        "hp_max", "mp_max", "strength", "vitality", "intelligence", "spirit",
        "fire_resistance", "water_resistance", "dark_resistance", "light_resistance",
        "inventory_limit", "hp_regen_speed", "mp_regen_speed", "move_speed",
        "attack_speed", "cast_speed", "hit_recovery", "jump_power", "weight"
    ];

    private static readonly LocalCharacterStats DefaultStats = new(
        StatKeys.ToImmutableDictionary(static key => key, static key => key == "inventory_limit" ? 10000L : 100L));

    private static Encoding CreateGb18030()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN B140 town pending entry snapshot uses the latest coordinates after movement",()=>EntryPosition(false,true));
        yield return ("110CN B140 town special lobby entry uses the updated temporary position",()=>EntryPosition(true,true));
        yield return ("110CN B140 town a stationary actor retains its original entry position",()=>EntryPosition(false,false));
        yield return ("110CN B139 town stale removal cannot erase a same-scene reconnect",()=>QueuedTownDeparture(false,38));
        yield return ("110CN B139 town stale area exit cannot hide a returning actor",()=>QueuedTownDeparture(true,38));
        yield return ("110CN B139 town a reconnect in another town still clears the previous model",()=>QueuedTownDeparture(false,39));
        yield return ("110CN B120 town entry drops reselected actors during roster delivery",()=>TownEntryDelivery(2));
        yield return ("110CN B120 town entry rebuilds the pending snapshot without departed actors",()=>TownEntryDelivery(24));
        yield return ("110CN B120 town entry keeps both actors across normal revisions",()=>TownEntryDelivery(0));
        yield return ("110CN B119 town Weiyang first placement restores both peers after early recovery",()=>WeiyangPlacement(true));
        yield return ("110CN B119 town Weiyang subsequent movement does not repeat lobby rosters",()=>WeiyangPlacement(false));
        yield return ("110CN B119 town special channel private gate hides movement and departures",()=>LobbyVisibility(0,false));
        yield return ("110CN B119 town pending lobby placement cannot receive persisted-town movement",()=>LobbyVisibility(1,true));
        yield return ("110CN B119 town public lobby still receives movement and departure",()=>LobbyVisibility(1,false));
        yield return ("110CN Host M5 C17 plain chat broadcasts +4B N12 to self and same-scene peers without cross-scene leakage", PlainChatBroadcastsPlus4ByteN12);
        yield return ("110CN B7 social C17 area excludes a same-character reselection during ACK", () => ChatBeforeSelf(3, false));
        yield return ("110CN B7 social C416 area excludes late arrivals during self echo", () => ChatBeforeSelf(3, true));
        yield return ("110CN B7 social C416 channel excludes a new selection but keeps distant listeners", () => ChatBeforeSelf(8, true));
        yield return ("110CN B7 social C17 guild excludes a replacement selection across channels", () => ChatBeforeSelf(6, false));
        yield return ("110CN B7 social C416 guild excludes a replacement selection across channels", () => ChatBeforeSelf(6, true));
        yield return ("110CN B7 social C17 queued guild message expires when the sender leaves", () => QueuedGuildChat(false));
        yield return ("110CN B7 social C416 queued guild message expires when the sender leaves", () => QueuedGuildChat(true));
        yield return ("110CN B10 social C17 channel megaphone excludes a reselection during the ACK", () => MegaphoneBeforeSelf(false));
        yield return ("110CN B10 social C416 server megaphone excludes a reselection during inventory refresh", () => MegaphoneBeforeSelf(true));
        yield return ("110CN Host M5 C416 linked chat validates 240B reversed links, emits N358 and rejects legacy 206B links", LinkedChatC416Validates240BAndRejects206B);
        yield return ("110CN Host M5 Seria private room (38,1) isolates dual-player visibility with zero extra frames", SeriaPrivateRoomIsolatesVisibility);
        yield return ("110CN Host M5 town entrant receives N24 while existing peers receive only N2 Mode 0 and N23", PublicTownEntryUsesIncrementalUpdates);
        yield return ("110CN Host M5 public town C35 and C623 movement sends N22 and N546 to same-scene peers", PublicTownMovementBroadcastsCoordinates);
        yield return ("110CN Host M5 solo entry/movement emits zero extra visibility frames and SendPetSatietyAsync emits 10B N103", SoloZeroExtraFramesAndPetSatiety10B);
        yield return ("110CN Host M5 public town departure via C1418/C7 sends N6 removal to previous scene peers", PublicTownDepartureSendsN6Removal);
        yield return ("110CN Host M5 queued town updates reject stale actors, owners and selections without losing leave", DeferredTownAudience);
        yield return ("110CN Host M5 queued avatar refresh stays with both original selections and owners", DeferredAvatarAudience);
        yield return ("110CN Host M5 skin notices respect selections and isolated waiting rooms", DeferredSkinNotices);
        yield return ("110CN Host M5 skin spray uses the live Oculus lobby position", LobbySprayPosition);
        yield return ("110CN Host M5 skin notices stay with the original Oculus party", OculusAudience);
        yield return ("110CN Host M5 skin notices freeze recipients before self delivery", SkinRecipientBeforeSelf);
        yield return ("110CN Host M5 emoticons require current ownership even before preload and after switching characters", EmoticonOwnership);
        yield return ("110CN Host M5 queued avatar refresh excludes pending lobby placement on either side", DeferredAvatarPlacement);
        yield return ("110CN Host M5 legion channel uses incremental N23 (no N24), blocks solo C36 into waiting area and isolates waiting area by party", LegionLobbyUsesIncrementalN23AndWaitingAreaEnforcesPartyIsolation);
        yield return ("110CN Host M5 selector-return C35 recovery re-projects same-scene peers and transient town motion skips MySQL save", SelectorReturnTownRecoveryRestoresMutualVisibilityAndSkipsTransientMotionPersistence);
    }

    private static byte[] MakeLink(int length, byte seed)
    {
        byte[] data = new byte[length];
        for (int i = 0; i < length; i++)
            data[i] = (byte)((i * 17 + seed) & 0xFF);
        return data;
    }

    private static LocalCharacter MakeCharacter(
        ushort id,
        string name,
        ushort town,
        ushort area,
        ushort x = 450,
        ushort y = 234,
        byte direction = 5,
        byte job = 0,
        byte level = 110)
        => new(id, 0, name, job, level, 1700000000u, 1, DefaultStats, town, area, x, y, direction, 3, ResourceHash)
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = LocalProgressionState.Empty with { Hp = 100, Mp = 100 }
            }
        };

    private static WirePacket ClientPacket(ushort opcode, byte[] body, ushort sequence = 1)
        => PacketCodec.Decode(
            PacketCodec.EncodeGame(PacketDirection.ClientToServer, LocalEntryPackets.RequestClass, opcode, sequence, body),
            TransportKind.Game,
            PacketDirection.ClientToServer);

    private static byte[] C17Body(byte kind, string text)
        => new PacketWriter()
            .U8(kind)
            .U16(ushort.MaxValue)
            .U32(0)
            .Block(Gb18030.GetBytes(text))
            .Bytes();

    private static byte[] C416ReversedBody(byte kind, uint slot, IReadOnlyList<byte[]> links, string text)
    {
        var writer = new PacketWriter()
            .U8(kind)
            .U16(0)
            .U32(slot)
            .U8(checked((byte)links.Count));
        for (int i = 0; i < links.Count; i++)
            writer.Raw(links[i]);
        return writer.Block(Gb18030.GetBytes(text)).Bytes();
    }

    private static byte[] C35Body(ushort x, ushort y, byte gridDirection = 5, ushort speed = 100)
        => new PacketWriter(7).U16(x).U16(y).U8(gridDirection).U16(speed).Bytes();

    private static byte[] C623Body(ushort x, ushort y, byte gridDirection = 5, ushort speed = 100, byte visualState = 0, ushort param = 0)
        => new PacketWriter(13)
            .U16(x).U16(y).U8(gridDirection).U16(speed)
            .U8(visualState).U16(param).U8(0).U16(0)
            .Bytes();

    private static byte[] C36Body110(uint town, uint area, ushort x, ushort y, byte direction, uint prevTown, ushort prevArea)
        => new PacketWriter(Client110EntryPackets.TownChangeRequestBytes)
            .U32(town).U32(area).U16(x).U16(y).U8(direction)
            .U32(prevTown).U16(prevArea)
            .U32(0).U8(0).U8(0)
            .Bytes();

    private static LocalCharacterView ExpectedView(RouteContext peer, LocalCharacter character)
        => LocalEntryModule.View(character) with
        {
            ServerGroup = (byte)Client110ChannelDirectoryPackets.DefaultServerGroup,
            Channel = (byte)peer.ChannelId
        };

    private static void AssertN358ReversedWireLayout(
        byte[] body,
        byte expectedKind,
        byte expectedChannel,
        ushort expectedSenderId,
        string expectedSenderName,
        IReadOnlyList<byte[]> expectedLinks,
        string expectedMessage,
        string expectedGuildName)
    {
        var reader = new PacketReader(body);
        Check.Equal(expectedKind, reader.U8());
        Check.Equal((byte)1, reader.U8());
        Check.Equal((byte)0, reader.U8());
        Check.Equal(expectedChannel, reader.U8());
        Check.Equal(expectedSenderId, reader.U16());
        Check.Equal(expectedSenderName, Gb18030.GetString(reader.Block(120)));
        Check.Equal(checked((byte)expectedLinks.Count), reader.U8());
        for (int i = 0; i < expectedLinks.Count; i++)
            Check.Bytes(expectedLinks[i], reader.Raw(Client110SocialPackets.ItemLinkBytes).ToArray());
        Check.Equal(expectedMessage, Gb18030.GetString(reader.Block(2048)));
        Check.Equal(expectedGuildName, Gb18030.GetString(reader.Block(68)));
        reader.End();
    }

    private sealed record SetStateCommand(LocalAccountSnapshot Account, LocalChannelState? Channel = null, LocalAssetsSnapshot? Assets = null, LocalTownRecovery? Recovery = null, LocalOculusState? Oculus = null, Client110SkinStorageSnapshot? Skins = null) : SessionCommand;

    private sealed class StateExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken cancellationToken)
        {
            if (command is SetStateCommand set)
            {
                var builder = ImmutableArray.CreateBuilder<IModuleState>();
                builder.Add(set.Account);
                if (set.Channel is { } channel) builder.Add(channel);
                if (set.Assets is { } assets) builder.Add(assets);
                if (set.Recovery is { } recovery) builder.Add(recovery);
                if (set.Oculus is { } oculus) builder.Add(oculus);
                if (set.Skins is { } skins) builder.Add(skins);
                return ValueTask.FromResult(new CommandEffect("SetState", new LocalSocialOutcome("Updated", builder.ToImmutable())));
            }
            if (command is LocalChatAuthorizeCommand)
            {
                var acc = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
                return ValueTask.FromResult(new CommandEffect("LocalChat", new LocalChatOutcome("Authorized", acc)));
            }
            if (command is LocalChatMegaphoneCommand mega)
            {
                var acc = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
                var assets = context.Snapshot.Get<LocalAssetsSnapshot>();
                uint itemId = LocalChatRules.MegaphoneItem(mega.Kind);
                var item = assets?.Items.FirstOrDefault(i => i.Location == 0 && i.Slot == mega.Slot && i.Template.TemplateId == itemId && i.Count > 0);
                if (assets is null || item is null)
                    return ValueTask.FromResult(new CommandEffect("LocalChat", new LocalChatOutcome("Rejected", acc, Reason: "喇叭不足")));
                var remaining = item.Count > 1
                    ? assets.Items.Replace(item, item with { Count = item.Count - 1 })
                    : assets.Items.Remove(item);
                var nextAssets = assets with { Revision = assets.Revision + 1, Items = remaining };
                return ValueTask.FromResult(new CommandEffect("LocalChat", new LocalChatOutcome("Consumed", acc, nextAssets, Apply: true)));
            }
            return ValueTask.FromResult(new CommandEffect("Observe"));
        }
    }

    private sealed class StubEntryHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>()
                ?? throw new InvalidOperationException("Test session missing account snapshot");
            var selected = account.Selected;

            switch (packet.Opcode)
            {
                case 1786:
                    return new("LocalUniqueAvatarActionApplied");

                case LocalEntryPackets.SyncOpcode:
                case LocalEntryPackets.BootstrapOpcode:
                    if (selected is null)
                        return new("LocalEntryRejected");
                    await context.Session.SubmitAsync(
                        new SetStateCommand(
                            account with { Phase = LocalEntryPhase.TownReady },
                            new LocalChannelState(LocalChannelKind.Town, Ready: true)),
                        token);
                    return new("LocalEntryTownEntered");

                case 35:
                    if (selected is null)
                        return new("LocalEntryPositionIgnored");
                    var pos = LocalEntryPackets.ReadPositionRequest(packet.Body);
                    // 对齐真实 LocalEntry.cs：C35 不覆盖静态朝向 Direction，且解除 LocalTownRecovery 屏障。
                    var moved = selected with { X = pos.X, Y = pos.Y, WireTail = pos.Speed };
                    var clearPosRecovery = context.Session.Snapshot.Get<LocalTownRecovery>()?.Current(account) == true
                        ? LocalTownRecovery.Empty : null;
                    await context.Session.SubmitAsync(
                        new SetStateCommand(account with { Selected = moved, Characters = [moved] }, Recovery: clearPosRecovery),
                        token);
                    return new("LocalEntryPositionSaved");

                case LocalEntryPackets.MotionOpcode:
                    if (selected is null)
                        return new("LocalEntryPositionIgnored");
                    var motion = LocalEntryPackets.ReadMotionRequest(packet.Body);
                    // 对齐真实 LocalEntry.cs：C623 不覆盖静态朝向 Direction，且解除 LocalTownRecovery 屏障。
                    var movedMotion = selected with { X = motion.X, Y = motion.Y, WireTail = motion.Speed };
                    var clearMotionRecovery = context.Session.Snapshot.Get<LocalTownRecovery>()?.Current(account) == true
                        ? LocalTownRecovery.Empty : null;
                    await context.Session.SubmitAsync(
                        new SetStateCommand(account with { Selected = movedMotion, Characters = [movedMotion] }, Recovery: clearMotionRecovery),
                        token);
                    return new("LocalEntryMotionSaved");

                case LocalEntryPackets.TownChangeOpcode:
                    if (selected is null)
                        return new("LocalEntryRejected");
                    var req = Client110EntryPackets.ReadTownChangeRequest(packet.Body);
                    var currentChannel = context.Session.Snapshot.Get<LocalChannelState>();
                    if (currentChannel is { Kind: LocalChannelKind.SpecialLobby } lobbyChannel)
                    {
                        var nextPos = new LocalTownPoint(checked((ushort)req.Town), req.Area, req.X, req.Y, req.Direction);
                        await context.Session.SubmitAsync(
                            new SetStateCommand(account, lobbyChannel with { Ready = true, PendingPlacement = false, Position = nextPos }),
                            token);
                        return new("LocalEntrySpecialLobbyAreaChanged");
                    }
                    var changed = selected with
                    {
                        Town = checked((ushort)req.Town),
                        Area = req.Area,
                        X = req.X,
                        Y = req.Y,
                        Direction = req.Direction
                    };
                    await context.Session.SubmitAsync(
                        new SetStateCommand(
                            account with { Phase = LocalEntryPhase.TownReady, Selected = changed, Characters = [changed] },
                            new LocalChannelState(LocalChannelKind.Town, Ready: true)),
                        token);
                    return new("LocalEntryTownAreaChanged");

                case LocalEntryPackets.RoomReturnOpcode:
                    if (selected is null)
                        return new("LocalEntryRejected");
                    LocalEntryPackets.ReadRoomReturnRequest(packet.Body);
                    var inRoom = selected with { Town = 38, Area = 1, X = 450, Y = 234, Direction = 5 };
                    await context.Session.SubmitAsync(
                        new SetStateCommand(
                            account with { Phase = LocalEntryPhase.TownReady, Selected = inRoom, Characters = [inRoom] },
                            new LocalChannelState(LocalChannelKind.Town, Ready: true)),
                        token);
                    return new("LocalEntryRoomReturned");

                case LocalEntryPackets.ReturnOpcode:
                    await context.Session.SubmitAsync(
                        new SetStateCommand(
                            account with { Phase = LocalEntryPhase.CharacterList, Selected = null },
                            new LocalChannelState(LocalChannelKind.Town, Ready: false)),
                        token);
                    return new("LocalEntryReturned");

                case LocalEntryPackets.ExitOpcode:
                    await context.Session.SubmitAsync(
                        new SetStateCommand(
                            account with { Phase = LocalEntryPhase.Exited, Selected = null },
                            new LocalChannelState(LocalChannelKind.Town, Ready: false)),
                        token);
                    return new("LocalEntryExited");

                default:
                    throw new InvalidOperationException($"Unexpected stub opcode {packet.Opcode}");
            }
        }
    }

    private sealed class HostM5Fixture : IAsyncDisposable
    {
        private readonly List<GameSession> _sessions = [];
        public readonly List<RouteContext> Online = [];
        public readonly Dictionary<GameSession, List<WirePacket>> Frames = [];
        public readonly Dictionary<GameSession, List<(string Outcome, string? Detail)>> Records = [];
        public readonly RouteRegistry Registry;

        public HostM5Fixture(LocalPartyWorld? parties = null)
        {
            var stub = new StubEntryHandler();
            var entryRoutes = new List<KeyValuePair<RouteKey, IFrameHandler>>();
            foreach (ushort op in new ushort[] { 120, 143, 35, 36, 1418, 623, 7, 3 })
            {
                entryRoutes.Add(new(
                    new(TransportKind.Game, PacketDirection.ClientToServer, LocalEntryPackets.RequestClass, op),
                    stub));
            }
            // Include a stale C17 route to prove Client110SocialModule.Routes replaces it without duplicate key errors.
            entryRoutes.Add(new(
                new(TransportKind.Game, PacketDirection.ClientToServer, LocalEntryPackets.RequestClass, Client110SocialPackets.ChatOpcode),
                stub));

            Registry = new RouteRegistry(Client110SocialModule.Routes(entryRoutes, parties: parties));
        }

        public async Task<RouteContext> AddPeerAsync(
            ushort id,
            string name,
            ushort town,
            ushort area,
            int channelId = 19,
            LocalEntryPhase phase = LocalEntryPhase.TownReady,
            ushort x = 450,
            ushort y = 234,
            byte direction = 5,
            byte job = 0,
            bool attachOnlinePeers = true,
            LocalChannelState? customChannel = null)
        {
            var session = new GameSession(16, new StateExecutor());
            _sessions.Add(session);
            var sent = new List<WirePacket>();
            var logs = new List<(string, string?)>();
            Frames[session] = sent;
            Records[session] = logs;

            var character = MakeCharacter(id, name, town, area, x, y, direction, job);
            var account = new LocalAccountSnapshot(
                "cloud:" + id,
                session.Id,
                1,
                phase,
                [character],
                phase is LocalEntryPhase.CharacterList or LocalEntryPhase.Exited ? null : character);
            var channel = customChannel ?? new LocalChannelState(LocalChannelKind.Town, Ready: phase == LocalEntryPhase.TownReady);
            await session.SubmitAsync(new SetStateCommand(account, channel));

            RouteContext context = new(
                session,
                (raw, _) =>
                {
                    sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return ValueTask.CompletedTask;
                },
                (outcome, detail) =>
                {
                    logs.Add((outcome, detail));
                    return ValueTask.CompletedTask;
                })
            {
                ChannelId = channelId,
                Client110Bridge = true,
                NativeChannelInformation = true,
                OnlinePeers = attachOnlinePeers ? () => Online.ToArray() : null,
                TrySendBatch = (batch, guard) =>
                {
                    if (!guard())
                        return false;
                    foreach (var frame in batch)
                        sent.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient));
                    return true;
                }
            };

            if (attachOnlinePeers)
                Online.Add(context);
            return context;
        }

        public async Task<RouteResult> DispatchAsync(RouteContext context, ushort opcode, byte[] body, ushort sequence = 1)
        {
            var packet = ClientPacket(opcode, body, sequence);
            Check.True(Registry.TryGet(packet.Key, out var handler), $"Missing route for opcode {opcode}");
            return await handler.HandleAsync(packet, context, CancellationToken.None);
        }

        public void ClearFrames()
        {
            foreach (var list in Frames.Values)
                list.Clear();
            foreach (var logs in Records.Values)
                logs.Clear();
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var session in _sessions)
                await session.DisposeAsync();
        }
    }

    private static async Task SetChatGuild(RouteContext peer, uint id)
    {
        var account = peer.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var actor = account.Selected!;
        actor = actor with { Gameplay = actor.Gameplay with { Guild = id == 0 ? null : new LocalGuildMembership(id, "远征", 1, 1) } };
        await peer.Session.SubmitAsync(new SetStateCommand(account with { Selected = actor, Characters = [actor] }));
    }

    private static Task<RouteResult> SendChat(HostM5Fixture f, RouteContext sender, byte kind, bool linked)
        => linked
            ? f.DispatchAsync(sender, Client110SocialPackets.LinkedChatOpcode,
                C416ReversedBody(kind, 0, [MakeLink(Client110SocialPackets.ItemLinkBytes, 5)], "\u007f\u007f[武器]\u007f"))
            : f.DispatchAsync(sender, Client110SocialPackets.ChatOpcode, C17Body(kind, "集合"));

    private static async Task ChatBeforeSelf(byte kind, bool linked)
    {
        await using var f = new HostM5Fixture();
        var actor = await f.AddPeerAsync(61, "发言甲", 38, 0);
        int channel = kind == 6 ? 20 : 19;
        bool lateArrival = linked && kind == 3;
        var viewer = await f.AddPeerAsync(62, "接收乙", (ushort)(lateArrival ? 39 : 38), 0, channel);
        var stable = await f.AddPeerAsync(63, "接收丙", (ushort)(kind == 3 ? 38 : 39), 0, channel);
        if (kind == 6)
            foreach (var peer in new[] { actor, viewer, stable })
                await SetChatGuild(peer, 7001);
        var sender = actor with
        {
            SendAsync = async (raw, token) =>
            {
                await actor.SendAsync(raw, token);
                if (f.Frames[actor.Session].Count != (linked ? 2 : 1))
                    return;
                var account = viewer.Session.Snapshot.Get<LocalAccountSnapshot>()!;
                var state = viewer.Session.Snapshot.Get<LocalChannelState>()!;
                var current = account.Selected! with { Town = 38 };
                await viewer.Session.SubmitAsync(new SetStateCommand(
                    account with { Selected = current, Characters = [current] },
                    lateArrival ? state : state with { SelectionGeneration = state.SelectionGeneration + 1 }), token);
            }
        };
        await SendChat(f, sender, kind, linked);
        Check.Equal(2, f.Frames[actor.Session].Count);
        Check.Equal(f.Frames[actor.Session][1].Opcode, f.Frames[stable.Session].Single().Opcode);
        Check.Equal(0, f.Frames[viewer.Session].Count);
    }

    private static async Task QueuedGuildChat(bool linked)
    {
        await using var f = new HostM5Fixture();
        var actor = await f.AddPeerAsync(61, "发言甲", 38, 0);
        var viewer = await f.AddPeerAsync(62, "接收乙", 39, 0, 20);
        await SetChatGuild(actor, 7001);
        await SetChatGuild(viewer, 7001);
        var pending = new List<Func<bool>>();
        f.Online[f.Online.IndexOf(viewer)] = viewer with { TrySendBatch = (_, guard) => { pending.Add(guard); return true; } };
        await SendChat(f, actor, 6, linked);
        var guard = pending.Single();
        Check.True(guard());
        await SetChatGuild(actor, 0);
        Check.True(!guard(), "A departed sender must not publish queued guild chat");
    }

    private static async Task MegaphoneBeforeSelf(bool linked)
    {
        await using var f = new HostM5Fixture();
        var speaker = await f.AddPeerAsync(21, "发言人", 38, 0);
        var viewer = await f.AddPeerAsync(22, "重选人", 38, 0);
        var nearby = await f.AddPeerAsync(23, "听众甲", 39, 0);
        var remote = await f.AddPeerAsync(24, "听众乙", 39, 0, 20);
        var account = speaker.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        byte kind = linked ? (byte)61 : (byte)13;
        var template = new LocalItemTemplate(LocalChatRules.MegaphoneItem(kind), LocalItemKind.Stackable, 65, 120, 0, 100, 0, 1, 0xFFFF, ResourceHash);
        var item = new LocalItemAsset(Guid.NewGuid(), template, 2, 0, 68, new LocalItemAttributes(0, 0),
            ImmutableArray.Create(new byte[119]), ImmutableArray<byte>.Empty);
        var assets = new LocalAssetsSnapshot(account.OwnerGuid, account.Epoch, 21, 1, []) { Items = [item] };
        await speaker.Session.SubmitAsync(new SetStateCommand(account, Assets: assets));
        var sender = speaker with
        {
            SendAsync = async (raw, token) =>
            {
                await speaker.SendAsync(raw, token);
                if (f.Frames[speaker.Session].Count != (linked ? 3 : 1))
                    return;
                var snapshot = viewer.Session.Snapshot;
                var channel = snapshot.Get<LocalChannelState>()!;
                await viewer.Session.SubmitAsync(new SetStateCommand(snapshot.Get<LocalAccountSnapshot>()!,
                    channel with { SelectionGeneration = channel.SelectionGeneration + 1 }), token);
            }
        };
        if (linked)
            await f.DispatchAsync(sender, Client110SocialPackets.LinkedChatOpcode,
                C416ReversedBody(kind, 68, [MakeLink(Client110SocialPackets.ItemLinkBytes, 5)], "\u007f\u007f[武器]\u007f"));
        else
            await f.DispatchAsync(sender, Client110SocialPackets.ChatOpcode,
                new PacketWriter().U8(kind).U16(0).U32(68).Block(Gb18030.GetBytes("集合")).Bytes());
        Check.Equal(3, f.Frames[speaker.Session].Count);
        Check.Equal((ushort)14, f.Frames[speaker.Session][2].Opcode);
        Check.Equal(1u, speaker.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single().Count);
        Check.Equal(f.Frames[speaker.Session][1].Opcode, f.Frames[nearby.Session].Single().Opcode);
        Check.Equal(linked ? 1 : 0, f.Frames[remote.Session].Count);
        Check.Equal(0, f.Frames[viewer.Session].Count);
    }

    private static async Task PlainChatBroadcastsPlus4ByteN12()
    {
        await using var fixture = new HostM5Fixture();
        var speaker = await fixture.AddPeerAsync(11, "剑魂A", town: 38, area: 0, channelId: 19);
        var sameTown = await fixture.AddPeerAsync(12, "红眼B", town: 38, area: 0, channelId: 19);
        var otherTown = await fixture.AddPeerAsync(13, "奶爸C", town: 39, area: 0, channelId: 19);
        var otherChannel = await fixture.AddPeerAsync(14, "跨频D", town: 38, area: 0, channelId: 20);
        var inRoom1 = await fixture.AddPeerAsync(15, "房主E", town: 38, area: 1, channelId: 19);
        var inRoom2 = await fixture.AddPeerAsync(16, "房主F", town: 38, area: 1, channelId: 19);

        const string areaText = "你好110城镇";
        var areaResult = await fixture.DispatchAsync(speaker, Client110SocialPackets.ChatOpcode, C17Body(3, areaText), sequence: 7);
        Check.Equal("Client110ChatDelivered", areaResult.Outcome);
        Check.True(fixture.Records[speaker.Session].Any(r => r.Outcome == "Client110ChatDelivered"), "Plain chat diagnostic record missing");

        byte[] expectedLegacy = LocalChatPackets.Area(3, 11, areaText);
        byte[] expected110 = Client110SocialPackets.ChatNotice(3, 11, areaText);
        Check.Equal(expectedLegacy.Length + 4, expected110.Length);
        Check.Bytes([0, 0, 0, 0], expected110[^4..]);

        // Speaker receives ACK17 [1] + 110CN N12 (+4B tail)
        var speakerFrames = fixture.Frames[speaker.Session];
        Check.Equal(2, speakerFrames.Count);
        Check.Equal(LocalEntryPackets.RequestClass, speakerFrames[0].Class);
        Check.Equal(Client110SocialPackets.ChatOpcode, speakerFrames[0].Opcode);
        Check.Bytes([1], speakerFrames[0].Body);
        Check.Equal(LocalEntryPackets.NotificationClass, speakerFrames[1].Class);
        Check.Equal(Client110SocialPackets.ChatNoticeOpcode, speakerFrames[1].Opcode);
        Check.Bytes(expected110, speakerFrames[1].Body);

        // Same-channel same-(Town,Area) peer receives exact same +4B N12
        var sameTownFrames = fixture.Frames[sameTown.Session];
        Check.Equal(1, sameTownFrames.Count);
        Check.Equal(Client110SocialPackets.ChatNoticeOpcode, sameTownFrames[0].Opcode);
        Check.Bytes(expected110, sameTownFrames[0].Body);

        // Cross-town, cross-channel and Seria room peers receive zero frames
        Check.Equal(0, fixture.Frames[otherTown.Session].Count);
        Check.Equal(0, fixture.Frames[otherChannel.Session].Count);
        Check.Equal(0, fixture.Frames[inRoom1.Session].Count);
        Check.Equal(0, fixture.Frames[inRoom2.Session].Count);

        // Seria private room ordinary chat never leaks to another player in (38,1)
        fixture.ClearFrames();
        await fixture.DispatchAsync(inRoom1, Client110SocialPackets.ChatOpcode, C17Body(3, "房内私语"), sequence: 8);
        Check.Equal(2, fixture.Frames[inRoom1.Session].Count);
        Check.Equal(0, fixture.Frames[inRoom2.Session].Count);

        // Channel-wide shout (kind=8) reaches all same-channel TownReady peers, never cross-channel
        fixture.ClearFrames();
        const string shoutText = "全频道喊话";
        byte[] expectedShout = Client110SocialPackets.ChatNotice(8, 11, shoutText);
        await fixture.DispatchAsync(speaker, Client110SocialPackets.ChatOpcode, C17Body(8, shoutText), sequence: 9);
        Check.Equal(2, fixture.Frames[speaker.Session].Count);
        Check.Bytes(expectedShout, fixture.Frames[speaker.Session][1].Body);
        Check.Equal(1, fixture.Frames[sameTown.Session].Count);
        Check.Bytes(expectedShout, fixture.Frames[sameTown.Session][0].Body);
        Check.Equal(1, fixture.Frames[otherTown.Session].Count);
        Check.Bytes(expectedShout, fixture.Frames[otherTown.Session][0].Body);
        Check.Equal(1, fixture.Frames[inRoom1.Session].Count);
        Check.Bytes(expectedShout, fixture.Frames[inRoom1.Session][0].Body);
        Check.Equal(0, fixture.Frames[otherChannel.Session].Count);
    }

    private static async Task LinkedChatC416Validates240BAndRejects206B()
    {
        await using var fixture = new HostM5Fixture();
        var speaker = await fixture.AddPeerAsync(21, "旅人A", town: 38, area: 0, channelId: 19, job: 16);
        var sameChannel = await fixture.AddPeerAsync(22, "队友B", town: 39, area: 0, channelId: 19);
        var otherChannel = await fixture.AddPeerAsync(23, "外频C", town: 38, area: 0, channelId: 20);

        // Give speaker a real server-wide megaphone item (kind=61 -> item 490709218) at slot 68 to verify standard deduction.
        var speakerAcc = speaker.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var megaphoneTemplate = new LocalItemTemplate(490709218u, LocalItemKind.Stackable, 65, 120, 0, 100, 0, 1, 0xFFFF, ResourceHash);
        var megaphoneAsset = new LocalItemAsset(Guid.NewGuid(), megaphoneTemplate, 2, 0, 68, new LocalItemAttributes(0, 0), ImmutableArray.Create(new byte[119]), ImmutableArray<byte>.Empty);
        var speakerAssets = new LocalAssetsSnapshot(speakerAcc.OwnerGuid, speakerAcc.Epoch, 21, 1, []) { Items = [megaphoneAsset], Gold = 1000 };
        await speaker.Session.SubmitAsync(new SetStateCommand(speakerAcc, Assets: speakerAssets));

        byte[] link1 = MakeLink(Client110SocialPackets.ItemLinkBytes, 5);
        byte[] link2 = MakeLink(Client110SocialPackets.ItemLinkBytes, 19);
        const string linkedText = "\u007f\u007f[+15 史诗长弓]\u007f 出售 \u007f\u007f[+12 护石]\u007f";
        byte[] c416Body = C416ReversedBody(kind: 61, slot: 68, [link1, link2], linkedText);

        var result = await fixture.DispatchAsync(speaker, Client110SocialPackets.LinkedChatOpcode, c416Body, sequence: 12);
        Check.Equal("Client110LinkedChatDelivered", result.Outcome);
        Check.True(
            fixture.Records[speaker.Session].Any(r => r.Outcome == "Client110LinkedChatDelivered"),
            "Linked chat diagnostic log Client110LinkedChatDelivered missing");

        byte[] expectedN358 = Client110SocialPackets.LinkedMegaphoneNotice(
            kind: 61,
            channel: 19,
            senderId: 21,
            senderName: "旅人A",
            links240: [link1, link2],
            message: linkedText,
            guildName: "");

        var speakerFrames = fixture.Frames[speaker.Session];
        Check.Equal(3, speakerFrames.Count);
        Check.Equal(LocalEntryPackets.RequestClass, speakerFrames[0].Class);
        Check.Equal(Client110SocialPackets.LinkedChatOpcode, speakerFrames[0].Opcode);
        Check.Bytes([1], speakerFrames[0].Body);
        Check.Equal(LocalEntryPackets.NotificationClass, speakerFrames[1].Class);
        Check.Equal(Client110SocialPackets.LinkedMegaphoneOpcode, speakerFrames[1].Opcode);
        Check.Bytes(expectedN358, speakerFrames[1].Body);
        // Frame 2 must be 188B N14 consumable slot update (3B header + 188B row = 191B)
        Check.Equal((ushort)14, speakerFrames[2].Opcode);
        Check.Equal(3 + Client110AssetsPackets.ItemRowBytes, speakerFrames[2].Body.Length);
        Check.Equal(1u, speaker.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single(i => i.Slot == 68).Count);

        // Verify N358 reversed wire layout (senderName -> count + 2*240B links -> message -> guildName)
        AssertN358ReversedWireLayout(speakerFrames[1].Body, 61, 19, 21, "旅人A", [link1, link2], linkedText, "");

        // Kind 61 is server-wide: both same-channel and cross-channel peers receive N358
        Check.Equal(1, fixture.Frames[sameChannel.Session].Count);
        Check.Equal(Client110SocialPackets.LinkedMegaphoneOpcode, fixture.Frames[sameChannel.Session][0].Opcode);
        Check.Bytes(expectedN358, fixture.Frames[sameChannel.Session][0].Body);
        Check.Equal(1, fixture.Frames[otherChannel.Session].Count);
        Check.Equal(Client110SocialPackets.LinkedMegaphoneOpcode, fixture.Frames[otherChannel.Session][0].Opcode);
        Check.Bytes(expectedN358, fixture.Frames[otherChannel.Session][0].Body);

        // Reject legacy 206B links (reversed layout), 100-cap text-before-links layout, and 0 links with zero emitted frames
        fixture.ClearFrames();
        byte[] legacy206 = MakeLink(Client110SocialPackets.LegacyItemLinkBytes, 9);
        byte[] reversed206Body = C416ReversedBody(61, 68, [legacy206], "旧206链接");
        byte[] legacy100OrderBody = new PacketWriter()
            .U8(61).U16(0).U32(68)
            .Block(Gb18030.GetBytes("100顺序"))
            .U8(1).Raw(legacy206)
            .Bytes();
        byte[] zeroLinksBody = new PacketWriter()
            .U8(61).U16(0).U32(68)
            .U8(0)
            .Block(Gb18030.GetBytes("空链接"))
            .Bytes();

        await Check.ThrowsAsync<ProtocolException>(() => fixture.DispatchAsync(speaker, Client110SocialPackets.LinkedChatOpcode, reversed206Body));
        await Check.ThrowsAsync<ProtocolException>(() => fixture.DispatchAsync(speaker, Client110SocialPackets.LinkedChatOpcode, legacy100OrderBody));
        await Check.ThrowsAsync<ProtocolException>(() => fixture.DispatchAsync(speaker, Client110SocialPackets.LinkedChatOpcode, zeroLinksBody));
        Check.Equal(0, fixture.Frames[speaker.Session].Count);
        Check.Equal(0, fixture.Frames[sameChannel.Session].Count);
    }

    private static async Task SeriaPrivateRoomIsolatesVisibility()
    {
        await using var fixture = new HostM5Fixture();
        Check.True(Client110SocialModule.IsSeriaPrivateRoom(38, 1), "(38,1) must be recognized as Seria private room");
        Check.True(!Client110SocialModule.IsSeriaPrivateRoom(38, 0), "(38,0) must be treated as public town");

        var playerA = await fixture.AddPeerAsync(31, "玩家A", town: 38, area: 1, phase: LocalEntryPhase.Selected);
        var playerB = await fixture.AddPeerAsync(32, "玩家B", town: 38, area: 1, phase: LocalEntryPhase.Selected);

        await fixture.DispatchAsync(playerA, LocalEntryPackets.SyncOpcode, [], sequence: 1);
        await fixture.DispatchAsync(playerB, LocalEntryPackets.SyncOpcode, [], sequence: 2);
        await fixture.DispatchAsync(playerB, LocalEntryPackets.BootstrapOpcode, [0, 31, 0, 0, 0, 1], sequence: 3);
        await fixture.DispatchAsync(playerA, 35, C35Body(460, 240, 3), sequence: 4);
        await fixture.DispatchAsync(playerB, LocalEntryPackets.MotionOpcode, C623Body(470, 245, 7), sequence: 5);
        await fixture.DispatchAsync(playerA, LocalEntryPackets.RoomReturnOpcode, [], sequence: 6);

        Check.Equal(0, fixture.Frames[playerA.Session].Count);
        Check.Equal(0, fixture.Frames[playerB.Session].Count);
    }

    private static async Task PublicTownEntryUsesIncrementalUpdates()
    {
        await using var fixture = new HostM5Fixture();
        var playerA = await fixture.AddPeerAsync(41, "剑帝A", town: 38, area: 0, x: 500, y: 210, direction: 5, phase: LocalEntryPhase.Selected);
        var playerB = await fixture.AddPeerAsync(42, "旅人B", town: 38, area: 0, x: 640, y: 225, direction: 1, job: 16, phase: LocalEntryPhase.Selected);
        var playerC = await fixture.AddPeerAsync(43, "气功C", town: 38, area: 1, x: 450, y: 234, direction: 5, phase: LocalEntryPhase.TownReady);
        var otherTown = await fixture.AddPeerAsync(44, "他城D", town: 39, area: 0, x: 300, y: 200, direction: 5, phase: LocalEntryPhase.TownReady);
        var otherChannel = await fixture.AddPeerAsync(45, "他频E", town: 38, area: 0, channelId: 20, phase: LocalEntryPhase.TownReady);

        // Player A enters (38,0) first while no other peer is in (38,0) -> zero extra visibility frames
        await fixture.DispatchAsync(playerA, LocalEntryPackets.SyncOpcode, [], sequence: 10);
        Check.Equal(0, fixture.Frames[playerA.Session].Count);
        Check.Equal(0, fixture.Frames[otherTown.Session].Count);
        Check.Equal(0, fixture.Frames[otherChannel.Session].Count);

        // 新到的 B 收到 N24 快照，已在街道的 A 只收到 B 的 N2 和 N23。
        await fixture.DispatchAsync(playerB, LocalEntryPackets.SyncOpcode, [], sequence: 11);

        var viewA = ExpectedView(playerA, playerA.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!);
        var viewB = ExpectedView(playerB, playerB.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!);

        var framesForB = fixture.Frames[playerB.Session];
        Check.Equal(2, framesForB.Count);
        Check.Equal(LocalEntryPackets.RosterOpcode, framesForB[0].Opcode);
        Check.Equal((byte)0, framesForB[0].Body[0]);
        Check.Bytes(LocalActorProjection.Client110Mode0(playerB, playerA.Session.Snapshot, viewA), framesForB[0].Body);

        Check.Equal(LocalEntryPackets.TownOpcode, framesForB[1].Opcode);
        Check.Bytes(Client110SocialPackets.TownSnapshot(38, 0, [viewA]), framesForB[1].Body);

        var framesForA = fixture.Frames[playerA.Session];
        Check.Equal(2, framesForA.Count);
        Check.Equal(LocalEntryPackets.RosterOpcode, framesForA[0].Opcode);
        Check.Equal((byte)0, framesForA[0].Body[0]);
        Check.Bytes(LocalActorProjection.Client110Mode0(playerA, playerB.Session.Snapshot, viewB), framesForA[0].Body);

        Check.Equal(LocalEntryPackets.AreaOpcode, framesForA[1].Opcode);
        Check.Bytes(Client110EntryPackets.Area(viewB), framesForA[1].Body);

        Check.Equal(0, fixture.Frames[playerC.Session].Count);
        Check.Equal(0, fixture.Frames[otherTown.Session].Count);
        Check.Equal(0, fixture.Frames[otherChannel.Session].Count);

        // Player C transitions from Seria room (38,1) to public town (38,0) via C36 -> receives 2x Mode 0 + 2-actor batch N24 (28B)
        fixture.ClearFrames();
        await fixture.DispatchAsync(playerC, LocalEntryPackets.TownChangeOpcode, C36Body110(38, 0, 710, 260, 3, 38, 1), sequence: 12);

        var viewC = ExpectedView(playerC, playerC.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!);
        var framesForC = fixture.Frames[playerC.Session];
        Check.Equal(3, framesForC.Count);
        Check.Equal(LocalEntryPackets.RosterOpcode, framesForC[0].Opcode);
        Check.Equal(LocalEntryPackets.RosterOpcode, framesForC[1].Opcode);
        Check.Equal((byte)0, framesForC[0].Body[0]);
        Check.Equal((byte)0, framesForC[1].Body[0]);
        Check.Equal(LocalEntryPackets.TownOpcode, framesForC[2].Opcode);
        Check.Equal(10 + 2 * Client110SocialPackets.TownActorEntryBytes, framesForC[2].Body.Length);
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(framesForC[2].Body.AsSpan(8, 2)));
        Check.Bytes(Client110SocialPackets.TownSnapshot(38, 0, [viewA, viewB]), framesForC[2].Body);

        foreach (var peer in new[] { playerA, playerB })
        {
            var received = fixture.Frames[peer.Session];
            Check.Equal(2, received.Count);
            Check.Bytes(LocalActorProjection.Client110Mode0(peer, playerC.Session.Snapshot, viewC), received[0].Body);
            Check.Equal(LocalEntryPackets.AreaOpcode, received[1].Opcode);
            Check.Bytes(Client110EntryPackets.Area(viewC), received[1].Body);
        }
        Check.Equal(0, fixture.Frames[otherTown.Session].Count);
        Check.Equal(0, fixture.Frames[otherChannel.Session].Count);
    }

    private sealed class WeiyangMove : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var snapshot = context.Session.Snapshot;
            var account = snapshot.Get<LocalAccountSnapshot>()!;
            var channel = snapshot.Get<LocalChannelState>()!;
            CommandEffect effect;
            if (packet.Opcode == 35)
            {
                var pos = LocalEntryPackets.ReadPositionRequest(packet.Body);
                effect = LocalSpecialChannelRules.Move(account, channel, pos.X, pos.Y, null, placement: pos.GridDirection == 5);
            }
            else
            {
                var motion = LocalEntryPackets.ReadMotionRequest(packet.Body);
                effect = LocalSpecialChannelRules.Move(account, channel, motion.X, motion.Y, null);
            }
            var move = (LocalEntryOutcome)effect.Outcome!;
            Check.Equal(LocalEntryStatus.SpecialLobbyMovement, move.Status);
            await context.Session.SubmitAsync(new SetStateCommand(account, move.Channel), token);
            return new("LocalEntrySpecialLobbyMovement");
        }
    }

    private static async Task WeiyangPlacement(bool pending)
    {
        foreach (ushort opcode in new ushort[] { 35, LocalEntryPackets.MotionOpcode })
        {
            await using var fixture = new HostM5Fixture();
            var lobby = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true,
                Position: new LocalTownPoint(126, 2, 500, 220, 5))
            {
                SpecialChannelId = 69, RelaxedClient110Admission = true, SelectionGeneration = 1
            };
            // Inventory actions can clear LocalTownRecovery while the channel still awaits placement.
            var actor = await fixture.AddPeerAsync(53, "未央甲", 38, 1, 69, LocalEntryPhase.Selected,
                customChannel: lobby with { PendingPlacement = pending });
            var peer = await fixture.AddPeerAsync(54, "未央乙", 38, 1, 69, LocalEntryPhase.Selected, customChannel: lobby);
            var body = opcode == 35 ? C35Body(512, 221, 3) : C623Body(512, 221, 3);
            var handler = Client110SocialModule.WrapVisibility(new WeiyangMove());
            await handler.HandleAsync(ClientPacket(opcode, body), actor, default);
            Check.True(actor.Session.Snapshot.Get<LocalChannelState>() is { PendingPlacement: false });
            if (pending)
            {
                foreach (var session in new[] { actor.Session, peer.Session })
                    Check.True(fixture.Frames[session].Select(p => p.Opcode).SequenceEqual(new ushort[] { 2, 23 }));
            }
            else
            {
                Check.Equal(0, fixture.Frames[actor.Session].Count);
                Check.Equal(opcode == 35 ? (ushort)22 : (ushort)546, fixture.Frames[peer.Session].Single().Opcode);
            }
        }
    }

    private static async Task LobbyVisibility(ushort area,bool pending)
    {
        await using var fixture = new HostM5Fixture();
        var lobby = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true,
            Position: new LocalTownPoint(146, area, 500, 220, 5))
        {
            SpecialChannelId = 81, RelaxedClient110Admission = true, SelectionGeneration = 1
        };
        var viewerState = pending ? lobby with
        {
            PendingPlacement = true, Position = new LocalTownPoint(146, 0, 562, 234, 5)
        } : lobby;
        var actor = await fixture.AddPeerAsync(51, "军团甲", 146, area, 81, LocalEntryPhase.Selected, customChannel: lobby);
        var viewer = await fixture.AddPeerAsync(52, "军团乙", 146, area, 81, LocalEntryPhase.Selected, customChannel: viewerState);
        await fixture.DispatchAsync(actor, 35, C35Body(512, 221, 3));
        await fixture.DispatchAsync(actor, LocalEntryPackets.ReturnOpcode, []);
        var frames = fixture.Frames[viewer.Session];
        Check.Equal(area == 0 || pending ? 0 : 2, frames.Count);
        if (frames.Count > 0)
        {
            Check.Equal(LocalEntryPackets.PositionOpcode, frames[0].Opcode);
            Check.Equal((ushort)6, frames[1].Opcode);
        }
    }

    private static async Task TownEntryDelivery(ushort staleAt)
    {
        await using var fixture = new HostM5Fixture();
        var first = await fixture.AddPeerAsync(61, "留守甲", 38, 0);
        var second = await fixture.AddPeerAsync(62, "留守乙", 38, 0);
        var viewer = await fixture.AddPeerAsync(63, "进城者", 38, 0, phase: LocalEntryPhase.Selected);
        bool changed = false;
        async ValueTask Write(byte[] raw, Func<bool>? guard, CancellationToken ct)
        {
            var message = PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient);
            if (!changed && message.Opcode == (staleAt == 24 ? 24 : 2))
            {
                changed = true;
                var snapshot = second.Session.Snapshot;
                var owner = snapshot.Get<LocalAccountSnapshot>()!;
                var channel = snapshot.Get<LocalChannelState>()!;
                var updated = owner.Selected! with { Revision = owner.Selected!.Revision + 1 };
                await second.Session.SubmitAsync(new SetStateCommand(
                    owner with { Selected = updated, Characters = [updated] },
                    channel with { SelectionGeneration = channel.SelectionGeneration + (staleAt == 0 ? 0 : 1) }), ct);
            }
            if (guard is not null && !guard()) throw new LocalPlayerProjectionStaleException();
            await viewer.SendAsync(raw, ct);
        }
        var entering = viewer with { SendAsync = (frame, ct) => Write(frame, null, ct), SendCompletedAsync = Write };
        await fixture.DispatchAsync(entering, LocalEntryPackets.SyncOpcode, []);
        Check.True(changed);
        var sent = fixture.Frames[viewer.Session];
        Check.Equal(staleAt == 2 ? 1 : 2, sent.Count(p => p.Opcode == LocalEntryPackets.RosterOpcode));
        var town = sent.Single(p => p.Opcode == LocalEntryPackets.TownOpcode);
        Check.Equal((ushort)(staleAt == 0 ? 2 : 1), BinaryPrimitives.ReadUInt16LittleEndian(town.Body.AsSpan(8)));
        Check.Equal((ushort)61, BinaryPrimitives.ReadUInt16LittleEndian(town.Body.AsSpan(10)));
        Check.Equal(2, fixture.Frames[first.Session].Count);
        Check.Equal(staleAt == 0 ? 2 : 0, fixture.Frames[second.Session].Count);
    }

    private static async Task QueuedTownDeparture(bool room, ushort returnTown)
    {
        var parties = new LocalPartyWorld();
        await using var fixture = new HostM5Fixture(parties);
        var actor = await fixture.AddPeerAsync(51, "离开甲", 38, 0);
        var viewer = await fixture.AddPeerAsync(52, "留守乙", 38, 0);
        if (room)
        {
            // A private-room transition uses N23 only for teammates. Bystanders receive N6.
            var leader = LocalPartyModule.CaptureScope(actor.Session, actor.ChannelId, ready: true)!;
            var member = LocalPartyModule.CaptureScope(viewer.Session, viewer.ChannelId, ready: true)!;
            Check.True((await parties.SetAsync(leader, LocalPartyPreferences.Default)).Accepted);
            Check.True((await parties.InviteAsync(leader, member, member.Character)).Accepted);
            Check.True((await parties.AnswerAsync(member, leader.Character, accepted: true)).Accepted);
        }
        var pending = new List<(ushort Opcode, Func<bool> Current)>();
        fixture.Online[fixture.Online.IndexOf(viewer)] = viewer with
        {
            TrySendBatch = (batch, guard) =>
            {
                var packet = PacketCodec.Decode(batch.First(), TransportKind.Game, PacketDirection.ServerToClient);
                pending.Add((packet.Opcode, guard));
                return true;
            }
        };
        await fixture.DispatchAsync(actor, room ? LocalEntryPackets.RoomReturnOpcode : LocalEntryPackets.ReturnOpcode, []);
        var departure = pending.Single();
        Check.Equal(room ? LocalEntryPackets.AreaOpcode : (ushort)6, departure.Opcode);
        Check.True(departure.Current());
        if (room)
            await fixture.DispatchAsync(actor, LocalEntryPackets.TownChangeOpcode, C36Body110(38, 0, 510, 202, 5, 38, 1));
        else
        {
            var next = await fixture.AddPeerAsync(51, "离开甲", returnTown, 0, phase: LocalEntryPhase.Selected);
            await fixture.DispatchAsync(next, LocalEntryPackets.SyncOpcode, []);
        }
        Check.Equal(returnTown != 38, departure.Current());
        Check.Equal(returnTown == 38 ? 1 : 0, pending.Count(row => row.Opcode == LocalEntryPackets.RosterOpcode && row.Current()));
    }

    private static async Task EntryPosition(bool special, bool move)
    {
        await using var fixture = new HostM5Fixture();
        var lobby = new LocalChannelState(LocalChannelKind.SpecialLobby, true, new LocalTownPoint(146, 1, 500, 220, 5))
        {
            SpecialChannelId = 81, RelaxedClient110Admission = true, SelectionGeneration = 1
        };
        var actor = special
            ? await fixture.AddPeerAsync(53, "走动甲", 146, 1, 81, LocalEntryPhase.Selected, customChannel: lobby)
            : await fixture.AddPeerAsync(53, "走动甲", 38, 0, x: 500, y: 220);
        var viewer = special
            ? await fixture.AddPeerAsync(54, "进城乙", 146, 0, 81, LocalEntryPhase.Selected,
                customChannel: lobby with { Position = new LocalTownPoint(146, 0, 562, 234, 5) })
            : await fixture.AddPeerAsync(54, "进城乙", 38, 0, phase: LocalEntryPhase.Selected);
        var entering = viewer with
        {
            SendAsync = async (raw, ct) =>
            {
                await viewer.SendAsync(raw, ct);
                if (!move || fixture.Frames[viewer.Session].Last().Opcode != LocalEntryPackets.RosterOpcode) return;
                var owner = actor.Session.Snapshot.Get<LocalAccountSnapshot>()!;
                var moved = owner.Selected! with { X = 620, Y = 245 };
                await actor.Session.SubmitAsync(special
                    ? new SetStateCommand(owner, lobby with { Position = new LocalTownPoint(146, 1, 620, 245, 5) })
                    : new SetStateCommand(owner with { Selected = moved, Characters = [moved] }), ct);
            }
        };
        if (special)
            await fixture.DispatchAsync(entering, LocalEntryPackets.TownChangeOpcode, C36Body110(146, 1, 510, 202, 5, 146, 0));
        else
            await fixture.DispatchAsync(entering, LocalEntryPackets.SyncOpcode, []);
        var frames = fixture.Frames[viewer.Session];
        Check.Equal(2, frames.Count);
        Check.Equal(LocalEntryPackets.RosterOpcode, frames[0].Opcode);
        Check.Equal(special ? LocalEntryPackets.AreaOpcode : LocalEntryPackets.TownOpcode, frames[1].Opcode);
        int offset = special ? 10 : 12;
        Check.Equal((ushort)(move ? 620 : 500), BinaryPrimitives.ReadUInt16LittleEndian(frames[1].Body.AsSpan(offset)));
        Check.Equal((ushort)(move ? 245 : 220), BinaryPrimitives.ReadUInt16LittleEndian(frames[1].Body.AsSpan(offset + 2)));
    }

    private static async Task DeferredTownAudience()
    {
        await using var fixture = new HostM5Fixture();
        var actor = await fixture.AddPeerAsync(53, "甲玩家", 38, 0, phase: LocalEntryPhase.Selected);
        var viewer = await fixture.AddPeerAsync(54, "乙玩家", 38, 0);
        // Hold the real routing guards until the recipient's send pump would check them.
        var pending = new List<Func<bool>>();
        fixture.Online[fixture.Online.IndexOf(viewer)] = viewer with { TrySendBatch = (_, guard) => { pending.Add(guard); return true; } };
        await fixture.DispatchAsync(actor, LocalEntryPackets.SyncOpcode, []);
        await fixture.DispatchAsync(actor, 35, C35Body(555, 255, 3));
        Check.Equal(2, pending.Count);
        Check.True(pending.All(current => current()), "Same-scene movement must not cancel entry");
        await fixture.DispatchAsync(actor, LocalEntryPackets.ReturnOpcode, []);
        Check.Equal(3, pending.Count);
        Check.True(!pending[0]() && !pending[1](), "A departed actor must not reappear from the queue");
        Check.True(pending[2](), "Departure must still clear the original viewer");

        var target = viewer.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var channel = viewer.Session.Snapshot.Get<LocalChannelState>()!;
        await viewer.Session.SubmitAsync(new SetStateCommand(target, channel with { SelectionGeneration = 1 }));
        Check.True(!pending[2](), "Old removal must not reach a new selection in the same town");

        pending.Clear();
        var other = await fixture.AddPeerAsync(55, "丙玩家", 38, 0);
        await fixture.DispatchAsync(other, 35, C35Body(605, 265, 3));
        Check.True(pending.Single()(), "A new actor can still move");
        var source = other.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        await other.Session.SubmitAsync(new SetStateCommand(source with { Epoch = source.Epoch + 1 }));
        Check.True(!pending[0](), "Old owner movement must not reach the same scene");
        await fixture.DispatchAsync(other, 35, C35Body(610, 270, 3));
        Check.True(pending[1](), "New owner can still move");
        await viewer.Session.SubmitAsync(new SetStateCommand(target with { Epoch = target.Epoch + 1 }));
        Check.True(!pending[1](), "Movement must be addressed to the original viewer owner");
    }

    private static async Task<Func<bool>> QueueAvatar(HostM5Fixture fixture, RouteContext actor, RouteContext viewer)
    {
        var guards = new List<Func<bool>>();
        int index = fixture.Online.FindIndex(peer => peer.Session == viewer.Session);
        fixture.Online[index] = viewer with
        {
            TrySendBatch = (frames, current) =>
            {
                var frame = PacketCodec.Decode(frames.Single(), TransportKind.Game, PacketDirection.ServerToClient);
                Check.Equal(LocalEntryPackets.RosterOpcode, frame.Opcode);
                Check.Equal((byte)0, frame.Body[0]);
                guards.Add(current);
                return true;
            }
        };
        var handler = Client110SocialModule.WrapAvatarAppearance(new StubEntryHandler());
        await handler.HandleAsync(ClientPacket(1786, new byte[20]), actor, default);
        fixture.Online[index] = viewer;
        var guard = guards.Single();
        Check.True(guard(), "The original viewer must receive the current avatar");
        return guard;
    }

    private static async Task DeferredAvatarAudience()
    {
        await using var fixture = new HostM5Fixture();
        var actor = await fixture.AddPeerAsync(61, "换装甲", 38, 0);
        var viewer = await fixture.AddPeerAsync(62, "换装乙", 38, 0);
        var elsewhere = await fixture.AddPeerAsync(63, "换装丙", 38, 0, channelId: 20);
        foreach (var participant in new[] { viewer, actor })
        {
            var guard = await QueueAvatar(fixture, actor, viewer);
            await fixture.DispatchAsync(actor, 35, C35Body(605, 265, 3));
            Check.True(guard(), "Ordinary movement must not invalidate a pending appearance change");
            var snapshot = participant.Session.Snapshot;
            var account = snapshot.Get<LocalAccountSnapshot>()!;
            var channel = snapshot.Get<LocalChannelState>()!;
            await participant.Session.SubmitAsync(new SetStateCommand(account,
                channel with { SelectionGeneration = channel.SelectionGeneration + 1 }));
            Check.True(!guard(), "Reselecting the same character must reject the old appearance");
            guard = await QueueAvatar(fixture, actor, viewer);
            await participant.Session.SubmitAsync(new SetStateCommand(account with { Epoch = account.Epoch + 1 }));
            Check.True(!guard(), "A new account owner must reject the old appearance");
        }
        Check.Equal(0, fixture.Frames[elsewhere.Session].Count);
    }

    private static async Task GrantEmoticon(RouteContext actor, ushort? character = null, long expiry = 0)
    {
        var account = actor.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var skins = Client110SkinStorageSnapshot.Empty(character ?? account.Selected!.Id) with
        {
            Account = new() { Owned = [new(Client110SkinStorageRules.TypeEmoticon, 10000, expiry)] }
        };
        await actor.Session.SubmitAsync(new SetStateCommand(account, Skins: skins));
    }

    private static async Task EmoticonOwnership()
    {
        await using var f = new HostM5Fixture();
        var actor = await f.AddPeerAsync(61, "表情甲", 38, 0);
        var viewer = await f.AddPeerAsync(62, "表情乙", 38, 0);
        var handler = Client110SkinStorageModule.BuildCommandRoutes()[1551];
        var packet = ClientPacket(1551, new PacketWriter(4).U32(10000).Bytes());
        async Task Reject()
        {
            var result = await handler.HandleAsync(packet, actor, default);
            Check.Equal("Client110SendEmoticonRejected", result.Outcome);
            Check.Equal(0, f.Frames[actor.Session].Count);
            Check.Equal(0, f.Frames[viewer.Session].Count);
        }
        await Reject();
        await GrantEmoticon(actor, 62);
        await Reject();
        await GrantEmoticon(actor, expiry: 1);
        await Reject();
        await GrantEmoticon(actor);
        await handler.HandleAsync(packet, actor, default);
        Check.Equal((ushort)1523, f.Frames[actor.Session].Single().Opcode);
        Check.Equal((ushort)1523, f.Frames[viewer.Session].Single().Opcode);
    }

    private static async Task DeferredSkinNotices()
    {
        await using var fixture = new HostM5Fixture();
        var actor = await fixture.AddPeerAsync(61, "表情甲", 38, 0);
        var viewer = await fixture.AddPeerAsync(62, "表情乙", 38, 0);
        await GrantEmoticon(actor);
        var handler = Client110SkinStorageModule.BuildCommandRoutes()[1551];
        var packet = ClientPacket(1551, new PacketWriter(4).U32(10000).Bytes());
        var guards = new List<Func<bool>>();
        int index = fixture.Online.FindIndex(peer => peer.Session == viewer.Session);
        fixture.Online[index] = viewer with
        {
            TrySendBatch = (frames, guard) =>
            {
                Check.Equal((ushort)1523, PacketCodec.Decode(frames.Single(), TransportKind.Game, PacketDirection.ServerToClient).Opcode);
                guards.Add(guard);
                return true;
            }
        };
        foreach (var participant in new[] { viewer, actor })
        {
            await handler.HandleAsync(packet, actor, default);
            var guard = guards.Single();
            Check.True(guard());
            var snapshot = participant.Session.Snapshot;
            var channel = snapshot.Get<LocalChannelState>()!;
            await participant.Session.SubmitAsync(new SetStateCommand(snapshot.Get<LocalAccountSnapshot>()!,
                channel with { SelectionGeneration = channel.SelectionGeneration + 1 }));
            Check.True(!guard(), "Emoticons must stay with the original selections");
            guards.Clear();
        }

        var first = await fixture.AddPeerAsync(63, "等候甲", 146, 2, channelId: 81);
        var second = await fixture.AddPeerAsync(64, "等候乙", 146, 2, channelId: 81);
        await GrantEmoticon(first);
        await handler.HandleAsync(packet, first, default);
        Check.Equal((ushort)1523, fixture.Frames[first.Session].Single().Opcode);
        Check.Equal(0, fixture.Frames[second.Session].Count);
    }

    private static async Task LobbySprayPosition()
    {
        await using var f = new HostM5Fixture();
        var lobby = new LocalChannelState(LocalChannelKind.Oculus, Ready: true, Position: new LocalTownPoint(81, 1, 500, 220, 5));
        var actor = await f.AddPeerAsync(61, "喷漆甲", 38, 0, 63, customChannel: lobby);
        var viewer = await f.AddPeerAsync(62, "喷漆乙", 38, 0, 63, customChannel: lobby);
        var spray = new byte[22];
        BinaryPrimitives.WriteInt32LittleEndian(spray.AsSpan(13), 500);
        BinaryPrimitives.WriteInt32LittleEndian(spray.AsSpan(17), 220);
        spray[21] = 1;
        await Client110SkinStorageModule.BuildCommandRoutes()[2139].HandleAsync(ClientPacket(2139, spray), actor, default);
        foreach (var peer in new[] { actor, viewer })
        {
            var body = f.Frames[peer.Session].Single(frame => frame.Opcode == 2434).Body;
            Check.Equal(81, BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(14)));
            Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(18)));
        }
    }

    private static async Task OculusAudience()
    {
        await using var f = new HostM5Fixture();
        var lobby = new LocalChannelState(LocalChannelKind.Oculus, Ready: true, Position: new LocalTownPoint(81, 2, 500, 220, 5));
        var actor = await f.AddPeerAsync(61, "等候甲", 38, 0, 63, customChannel: lobby);
        var viewer = await f.AddPeerAsync(62, "等候乙", 38, 0, 63, customChannel: lobby);
        async Task Join(RouteContext peer, Guid partyId)
        {
            var account = peer.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            await peer.Session.SubmitAsync(new SetStateCommand(account, lobby, Oculus: LocalOculusState.Empty with
            {
                Owner = peer.Session.Id, Epoch = account.Epoch, CharacterId = account.Selected!.Id,
                SelectionGeneration = lobby.SelectionGeneration, PartyId = partyId, Phase = LocalOculusPhase.Recruiting
            }));
        }
        var handler = Client110SkinStorageModule.BuildCommandRoutes()[1551];
        var packet = ClientPacket(1551, new PacketWriter(4).U32(10000).Bytes());
        var party = Guid.NewGuid();
        await Join(actor, party);
        await GrantEmoticon(actor);
        await handler.HandleAsync(packet, actor, default);
        Check.Equal(0, f.Frames[viewer.Session].Count);
        await Join(viewer, Guid.NewGuid());
        await handler.HandleAsync(packet, actor, default);
        Check.Equal(0, f.Frames[viewer.Session].Count);
        await Join(viewer, party);
        await handler.HandleAsync(packet, actor, default);
        Check.Equal((ushort)1523, f.Frames[viewer.Session].Single().Opcode);
        var guard = await QueueAvatar(f, actor, viewer);
        await Join(actor, Guid.NewGuid());
        Check.True(!guard());
    }

    private static async Task SkinRecipientBeforeSelf()
    {
        await using var f = new HostM5Fixture();
        var actor = await f.AddPeerAsync(61, "表情甲", 38, 0);
        var viewer = await f.AddPeerAsync(62, "表情乙", 38, 0);
        await GrantEmoticon(actor);
        var sender = actor with
        {
            SendAsync = async (raw, token) =>
            {
                await actor.SendAsync(raw, token);
                var snapshot = viewer.Session.Snapshot;
                var channel = snapshot.Get<LocalChannelState>()!;
                await viewer.Session.SubmitAsync(new SetStateCommand(snapshot.Get<LocalAccountSnapshot>()!,
                    channel with { SelectionGeneration = channel.SelectionGeneration + 1 }), token);
            }
        };
        var handler = Client110SkinStorageModule.BuildCommandRoutes()[1551];
        await handler.HandleAsync(ClientPacket(1551, new PacketWriter(4).U32(10000).Bytes()), sender, default);
        Check.Equal((ushort)1523, f.Frames[actor.Session].Single().Opcode);
        Check.Equal(0, f.Frames[viewer.Session].Count);
    }

    private static async Task DeferredAvatarPlacement()
    {
        await using var fixture = new HostM5Fixture();
        var lobby = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(146, 1, 500, 220, 5))
        {
            SpecialChannelId = 81, RelaxedClient110Admission = true, SelectionGeneration = 1
        };
        var actor = await fixture.AddPeerAsync(64, "大厅甲", 146, 1, 81, LocalEntryPhase.Selected, customChannel: lobby);
        var viewer = await fixture.AddPeerAsync(65, "大厅乙", 146, 1, 81, LocalEntryPhase.Selected, customChannel: lobby);
        var handler = Client110SocialModule.WrapAvatarAppearance(new StubEntryHandler());
        await handler.HandleAsync(ClientPacket(1786, new byte[20]), actor, default);
        Check.Equal(LocalEntryPackets.RosterOpcode, fixture.Frames[viewer.Session].Single().Opcode);
        fixture.ClearFrames();
        var pending = lobby with { PendingPlacement = true, Position = new LocalTownPoint(146, 0, 562, 234, 5) };
        foreach (var participant in new[] { viewer, actor })
        {
            var guard = await QueueAvatar(fixture, actor, viewer);
            var account = participant.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            await participant.Session.SubmitAsync(new SetStateCommand(account, pending));
            Check.True(!guard(), "The persisted town is not proof of current lobby placement");
            await handler.HandleAsync(ClientPacket(1786, new byte[20]), actor, default);
            Check.Equal(0, fixture.Frames[viewer.Session].Count);
            await participant.Session.SubmitAsync(new SetStateCommand(account, lobby));
        }
        // The special channel's area-zero Seria gate remains private even after placement.
        foreach (var participant in new[] { viewer, actor })
            await participant.Session.SubmitAsync(new SetStateCommand(
                participant.Session.Snapshot.Get<LocalAccountSnapshot>()!, pending with { PendingPlacement = false }));
        await handler.HandleAsync(ClientPacket(1786, new byte[20]), actor, default);
        Check.Equal(0, fixture.Frames[viewer.Session].Count);
    }

    private static async Task PublicTownMovementBroadcastsCoordinates()
    {
        await using var fixture = new HostM5Fixture();
        var mover = await fixture.AddPeerAsync(51, "跑图A", town: 38, area: 0, x: 400, y: 200, direction: 5);
        var watcher = await fixture.AddPeerAsync(52, "站街B", town: 38, area: 0, x: 520, y: 200, direction: 5);
        var otherTown = await fixture.AddPeerAsync(53, "别城C", town: 39, area: 0);
        var inRoom = await fixture.AddPeerAsync(54, "房内D", town: 38, area: 1);

        // C35 move in public town (38,0) emits 9B N22 preserving exact gridDirection (3) and speed (120) even when Direction stays 5
        await fixture.DispatchAsync(mover, 35, C35Body(720, 310, gridDirection: 3, speed: 120), sequence: 20);
        Check.Equal(0, fixture.Frames[mover.Session].Count);
        Check.Equal(0, fixture.Frames[otherTown.Session].Count);
        Check.Equal(0, fixture.Frames[inRoom.Session].Count);

        var watcherAfterC35 = fixture.Frames[watcher.Session];
        Check.Equal(1, watcherAfterC35.Count);
        Check.Equal(LocalEntryPackets.PositionOpcode, watcherAfterC35[0].Opcode);
        Check.Bytes(LocalEntryPackets.Position(51, 720, 310, 3, 120), watcherAfterC35[0].Body);

        // C623 motion in public town (38,0) emits 15B native N546 preserving gridDirection (7), speed (140) and visualState/param
        fixture.ClearFrames();
        await fixture.DispatchAsync(mover, LocalEntryPackets.MotionOpcode, C623Body(780, 325, gridDirection: 7, speed: 140), sequence: 21);
        Check.Equal(0, fixture.Frames[mover.Session].Count);
        Check.Equal(0, fixture.Frames[otherTown.Session].Count);
        Check.Equal(0, fixture.Frames[inRoom.Session].Count);

        var watcherAfterC623 = fixture.Frames[watcher.Session];
        Check.Equal(1, watcherAfterC623.Count);
        Check.Equal(Client110SocialPackets.MotionNoticeOpcode, watcherAfterC623[0].Opcode);
        Check.Bytes(Client110SocialPackets.MotionNotice(51, 780, 325, 7, 140, 0, 0), watcherAfterC623[0].Body);
    }

    private static async Task SoloZeroExtraFramesAndPetSatiety10B()
    {
        // Part 1: OnlinePeers == null solo session produces zero extra visibility frames across all wrapped opcodes
        await using var nullPeersFixture = new HostM5Fixture();
        var soloNull = await nullPeersFixture.AddPeerAsync(
            61, "单人A", town: 38, area: 0, phase: LocalEntryPhase.Selected, attachOnlinePeers: false);

        await nullPeersFixture.DispatchAsync(soloNull, LocalEntryPackets.SyncOpcode, [], sequence: 1);
        await nullPeersFixture.DispatchAsync(soloNull, LocalEntryPackets.BootstrapOpcode, [0, 31, 0, 0, 0, 1], sequence: 2);
        await nullPeersFixture.DispatchAsync(soloNull, 35, C35Body(500, 240, 5), sequence: 3);
        await nullPeersFixture.DispatchAsync(soloNull, LocalEntryPackets.MotionOpcode, C623Body(520, 245, 5), sequence: 4);
        await nullPeersFixture.DispatchAsync(soloNull, LocalEntryPackets.TownChangeOpcode, C36Body110(39, 0, 300, 200, 5, 38, 0), sequence: 5);
        await nullPeersFixture.DispatchAsync(soloNull, LocalEntryPackets.RoomReturnOpcode, [], sequence: 6);
        await nullPeersFixture.DispatchAsync(soloNull, LocalEntryPackets.ReturnOpcode, [], sequence: 7);
        await nullPeersFixture.DispatchAsync(soloNull, LocalEntryPackets.ExitOpcode, [0], sequence: 8);
        Check.Equal(0, nullPeersFixture.Frames[soloNull.Session].Count);

        // Part 2: OnlinePeers populated only with self, non-TownReady same-channel peer, and cross-channel peer -> zero extra frames
        await using var soloChannelFixture = new HostM5Fixture();
        var solo = await soloChannelFixture.AddPeerAsync(62, "单人B", town: 38, area: 0, channelId: 19, phase: LocalEntryPhase.Selected);
        var notReadySameChannel = await soloChannelFixture.AddPeerAsync(63, "未就绪C", town: 38, area: 0, channelId: 19, phase: LocalEntryPhase.Selected);
        var otherChannelReady = await soloChannelFixture.AddPeerAsync(64, "他频D", town: 38, area: 0, channelId: 20, phase: LocalEntryPhase.TownReady);

        await soloChannelFixture.DispatchAsync(solo, LocalEntryPackets.SyncOpcode, [], sequence: 1);
        await soloChannelFixture.DispatchAsync(solo, 35, C35Body(540, 250, 5), sequence: 2);
        await soloChannelFixture.DispatchAsync(solo, LocalEntryPackets.TownChangeOpcode, C36Body110(39, 0, 310, 210, 5, 38, 0), sequence: 3);
        await soloChannelFixture.DispatchAsync(solo, LocalEntryPackets.RoomReturnOpcode, [], sequence: 4);
        await soloChannelFixture.DispatchAsync(solo, LocalEntryPackets.ReturnOpcode, [], sequence: 5);

        Check.Equal(0, soloChannelFixture.Frames[solo.Session].Count);
        Check.Equal(0, soloChannelFixture.Frames[notReadySameChannel.Session].Count);
        Check.Equal(0, soloChannelFixture.Frames[otherChannelReady.Session].Count);

        // Part 3: SendPetSatietyAsync emits exact 10B N103 (U32 serial + U32 satiety + U16 actorId) and rejects invalid bounds
        await Client110SocialModule.SendPetSatietyAsync(
            soloNull,
            sequence: 42,
            nativeSerial: 0x11223344u,
            satiety: 85,
            actorId: 0x0507,
            CancellationToken.None);

        var satietyFrames = nullPeersFixture.Frames[soloNull.Session];
        Check.Equal(1, satietyFrames.Count);
        Check.Equal(LocalEntryPackets.NotificationClass, satietyFrames[0].Class);
        Check.Equal(Client110SocialPackets.PetSatietyOpcode, satietyFrames[0].Opcode);
        Check.Equal((ushort)42, satietyFrames[0].Sequence);
        Check.Equal(Client110SocialPackets.PetSatietyNoticeBytes, satietyFrames[0].Body.Length);
        Check.Bytes(Convert.FromHexString("44332211550000000705"), satietyFrames[0].Body);

        nullPeersFixture.ClearFrames();
        await Check.ThrowsAsync<ProtocolException>(async () =>
            await Client110SocialModule.SendPetSatietyAsync(soloNull, 43, 0u, 50, 1, CancellationToken.None));
        await Check.ThrowsAsync<ProtocolException>(async () =>
            await Client110SocialModule.SendPetSatietyAsync(soloNull, 44, 1u, 101, 1, CancellationToken.None));
        await Check.ThrowsAsync<ProtocolException>(async () =>
            await Client110SocialModule.SendPetSatietyAsync(soloNull, 45, 1u, 50, 0, CancellationToken.None));
        Check.Equal(0, nullPeersFixture.Frames[soloNull.Session].Count);
    }

    private static async Task PublicTownDepartureSendsN6Removal()
    {
        var parties = new LocalPartyWorld();
        await using var fixture = new HostM5Fixture(parties);
        var playerA = await fixture.AddPeerAsync(71, "离场A", town: 38, area: 0, x: 500, y: 200);
        var playerB = await fixture.AddPeerAsync(72, "留守B", town: 38, area: 0, x: 560, y: 200);
        var member = await fixture.AddPeerAsync(73, "队友C", town: 38, area: 0);
        var idA = LocalPartyModule.CaptureScope(playerA.Session, playerA.ChannelId, ready: true)!;
        var idC = LocalPartyModule.CaptureScope(member.Session, member.ChannelId, ready: true)!;
        Check.True((await parties.SetAsync(idA, LocalPartyPreferences.Default)).Accepted);
        Check.True((await parties.InviteAsync(idA, idC, idC.Character)).Accepted);
        Check.True((await parties.AnswerAsync(idC, idA.Character, accepted: true)).Accepted);

        // 同一批观察者中，路人清除缓存，队友只收到切区，不能误删队伍槽位。
        await fixture.DispatchAsync(playerA, LocalEntryPackets.RoomReturnOpcode, [], sequence: 30);
        Check.Equal(0, fixture.Frames[playerA.Session].Count);
        Check.Equal(1, fixture.Frames[playerB.Session].Count);
        Check.Equal((ushort)6, fixture.Frames[playerB.Session][0].Opcode);
        Check.Bytes(LocalSocialPresencePackets.Remove(71), fixture.Frames[playerB.Session][0].Body);
        var area = fixture.Frames[member.Session].Single();
        Check.Equal(LocalEntryPackets.AreaOpcode, area.Opcode);
        Check.Equal((ushort)71, BinaryPrimitives.ReadUInt16LittleEndian(area.Body));
        Check.Equal(38u, BinaryPrimitives.ReadUInt32LittleEndian(area.Body.AsSpan(2, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(area.Body.AsSpan(6, 4)));

        fixture.ClearFrames();
        await fixture.DispatchAsync(playerB, LocalEntryPackets.RoomReturnOpcode, [], sequence: 31);
        Check.Equal(0, fixture.Frames[playerA.Session].Count);
        Check.Equal(0, fixture.Frames[playerB.Session].Count);
        await fixture.DispatchAsync(playerB, LocalEntryPackets.TownChangeOpcode, C36Body110(38, 0, 560, 200, 5, 38, 1), sequence: 32);
        Check.Equal(0, fixture.Frames[playerA.Session].Count);
        await fixture.DispatchAsync(member, LocalEntryPackets.ReturnOpcode, [], sequence: 33);

        // A returns to public town (38,0), then returns to roster via C7 -> B gets N6 Remove(71)
        fixture.ClearFrames();
        await fixture.DispatchAsync(playerA, LocalEntryPackets.TownChangeOpcode, C36Body110(38, 0, 500, 200, 5, 38, 1), sequence: 31);
        fixture.ClearFrames();
        await fixture.DispatchAsync(playerA, LocalEntryPackets.ReturnOpcode, [], sequence: 32);
        Check.Equal(0, fixture.Frames[playerA.Session].Count);
        Check.Equal(1, fixture.Frames[playerB.Session].Count);
        Check.Equal((ushort)6, fixture.Frames[playerB.Session][0].Opcode);
        Check.Bytes(LocalSocialPresencePackets.Remove(71), fixture.Frames[playerB.Session][0].Body);

        // B exits via C3 while no other TownReady peer remains -> zero frames
        fixture.ClearFrames();
        await fixture.DispatchAsync(playerB, LocalEntryPackets.ExitOpcode, [0], sequence: 33);
        Check.Equal(0, fixture.Frames[playerB.Session].Count);
        Check.Equal(0, fixture.Frames[playerA.Session].Count);
    }

    private static async Task LegionLobbyUsesIncrementalN23AndWaitingAreaEnforcesPartyIsolation()
    {
        var parties = new LocalPartyWorld();
        await using var fixture = new HostM5Fixture(parties);

        static LocalChannelState IspinsLobby(ushort area, ushort x = 500, ushort y = 220) => new(
            LocalChannelKind.SpecialLobby,
            Ready: true,
            Position: new LocalTownPoint(146, area, x, y, 5))
        {
            SpecialChannelId = 81,
            PendingPlacement = false,
            RelaxedClient110Admission = true
        };

        // 1. 军团频道 81 公开大厅 (Town=146, Area=1)：B 进入大厅时，A 和 B 互相收到 N2 Mode 0 + N23 (Area)，绝不发 N24 覆盖整个大厅
        var playerA = await fixture.AddPeerAsync(81, "伊斯A", town: 146, area: 1, channelId: 81, phase: LocalEntryPhase.Selected, customChannel: IspinsLobby(1, 500, 220));
        var playerB = await fixture.AddPeerAsync(82, "伊斯B", town: 146, area: 0, channelId: 81, phase: LocalEntryPhase.Selected, customChannel: IspinsLobby(0, 562, 234));
        var playerC = await fixture.AddPeerAsync(83, "他队C", town: 146, area: 2, channelId: 81, phase: LocalEntryPhase.Selected, customChannel: IspinsLobby(2, 420, 220));
        var privatePeer = await fixture.AddPeerAsync(84, "房间D", town: 146, area: 0, channelId: 81, phase: LocalEntryPhase.Selected, customChannel: IspinsLobby(0, 562, 234));

        fixture.ClearFrames();
        await fixture.DispatchAsync(playerB, 35, C35Body(552, 230, gridDirection: 5, speed: 320), sequence: 39);
        Check.Equal(0, fixture.Frames[privatePeer.Session].Count);

        fixture.ClearFrames();
        await fixture.DispatchAsync(playerB, LocalEntryPackets.TownChangeOpcode, C36Body110(146, 1, 520, 220, 5, 146, 0), sequence: 40);
        Check.Equal(0, fixture.Frames[privatePeer.Session].Count);
        var bLobbyFrames = fixture.Frames[playerB.Session];
        var aLobbyFrames = fixture.Frames[playerA.Session];
        Check.Equal(2, bLobbyFrames.Count);
        Check.Equal(LocalEntryPackets.RosterOpcode, bLobbyFrames[0].Opcode);
        Check.Equal(LocalEntryPackets.AreaOpcode, bLobbyFrames[1].Opcode);
        Check.True(bLobbyFrames.All(f => f.Opcode != LocalEntryPackets.TownOpcode), "Legion lobby must not emit N24 TownSnapshot");
        Check.Equal(2, aLobbyFrames.Count);
        Check.Equal(LocalEntryPackets.RosterOpcode, aLobbyFrames[0].Opcode);
        Check.Equal(LocalEntryPackets.AreaOpcode, aLobbyFrames[1].Opcode);
        Check.True(aLobbyFrames.All(f => f.Opcode != LocalEntryPackets.TownOpcode), "Existing legion lobby peer must not receive N24");

        // 2. 准备房间门禁：未建队/未入队的 B 尝试切入 Area=2 必须被 ACK36 + N488 系统公告拒绝，且位置留在 Area=1
        fixture.ClearFrames();
        await fixture.DispatchAsync(playerB, LocalEntryPackets.TownChangeOpcode, C36Body110(146, 2, 400, 220, 5, 146, 1), sequence: 41);
        var bRejectFrames = fixture.Frames[playerB.Session];
        Check.Equal(2, bRejectFrames.Count);
        Check.Equal(LocalEntryPackets.RequestClass, bRejectFrames[0].Class);
        Check.Equal(LocalEntryPackets.TownChangeOpcode, bRejectFrames[0].Opcode);
        Check.Equal(LocalServerNoticePackets.Opcode, bRejectFrames[1].Opcode);
        Check.Equal((ushort)1, playerB.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);

        // 3. 准备房间严格按队伍隔离：A 与 B 组成队伍 1，C 属于队伍 2；A 先进入 Area=2，B 进入 Area=2 时仅同队 A 互见，不同队的 C 收到 0 帧
        var idA = LocalPartyModule.CaptureScope(playerA.Session, 81, ready: true)!;
        var idB = LocalPartyModule.CaptureScope(playerB.Session, 81, ready: true)!;
        var idC = LocalPartyModule.CaptureScope(playerC.Session, 81, ready: true)!;
        var setA = await parties.SetAsync(idA, LocalPartyPreferences.Default);
        Check.True(setA.Accepted, setA.Reason ?? "create party1");
        var inviteB = await parties.InviteAsync(idA, idB, idB.Character);
        Check.True(inviteB.Accepted, inviteB.Reason ?? "invite B");
        var answerB = await parties.AnswerAsync(idB, idA.Character, accepted: true);
        Check.True(answerB.Accepted, answerB.Reason ?? "join party1");
        var setC = await parties.SetAsync(idC, LocalPartyPreferences.Default);
        Check.True(setC.Accepted, setC.Reason ?? "create party2");

        fixture.ClearFrames();
        await fixture.DispatchAsync(playerA, LocalEntryPackets.TownChangeOpcode, C36Body110(146, 2, 380, 220, 5, 146, 1), sequence: 42);
        Check.Equal((ushort)2, playerA.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);
        Check.Equal(0, fixture.Frames[playerC.Session].Count);

        fixture.ClearFrames();
        await fixture.DispatchAsync(playerB, LocalEntryPackets.TownChangeOpcode, C36Body110(146, 2, 410, 220, 5, 146, 1), sequence: 43);
        Check.Equal((ushort)2, playerB.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);
        Check.Equal(2, fixture.Frames[playerA.Session].Count);
        Check.Equal(LocalEntryPackets.RosterOpcode, fixture.Frames[playerA.Session][0].Opcode);
        Check.Equal(LocalEntryPackets.AreaOpcode, fixture.Frames[playerA.Session][1].Opcode);
        Check.Equal(2, fixture.Frames[playerB.Session].Count);
        Check.Equal(LocalEntryPackets.RosterOpcode, fixture.Frames[playerB.Session][0].Opcode);
        Check.Equal(LocalEntryPackets.AreaOpcode, fixture.Frames[playerB.Session][1].Opcode);
        Check.Equal(0, fixture.Frames[playerC.Session].Count);
    }

    private static async Task SelectorReturnTownRecoveryRestoresMutualVisibilityAndSkipsTransientMotionPersistence()
    {
        // 1) 组队打开选图后不进图直接退出(C132 -> LocalTownRecovery SelectorOnly=true)，客户端落地发首条 C35 解除屏障时，
        // 必须双向补发同场景队友的 N2 Mode0 + N23 (Area) 增量入场，既避免只发 N22 导致队友消失，也不发 N24 误关窗口。
        await using var fixture = new HostM5Fixture();
        var leader = await fixture.AddPeerAsync(91, "队长A", town: 38, area: 0, x: 500, y: 220, direction: 5);
        var follower = await fixture.AddPeerAsync(92, "队员B", town: 38, area: 0, x: 540, y: 220, direction: 5);

        var leaderAcc = leader.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var followerAcc = follower.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        await leader.Session.SubmitAsync(
            new SetStateCommand(leaderAcc, Recovery: new LocalTownRecovery(leaderAcc.OwnerGuid, leaderAcc.Epoch, leaderAcc.Selected!.Id, Guid.NewGuid()) { SelectorOnly = true }),
            default);
        await follower.Session.SubmitAsync(
            new SetStateCommand(followerAcc, Recovery: new LocalTownRecovery(followerAcc.OwnerGuid, followerAcc.Epoch, followerAcc.Selected!.Id, Guid.NewGuid()) { SelectorOnly = true }),
            default);

        fixture.ClearFrames();
        await fixture.DispatchAsync(leader, 35, C35Body(505, 220, gridDirection: 5, speed: 320), sequence: 50);

        var leaderFrames = fixture.Frames[leader.Session];
        Check.Equal(2, leaderFrames.Count);
        Check.Equal(LocalEntryPackets.RosterOpcode, leaderFrames[0].Opcode);
        Check.Equal(LocalEntryPackets.AreaOpcode, leaderFrames[1].Opcode);
        var expectedFollowerView = ExpectedView(follower, follower.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!);
        Check.Bytes(Client110EntryPackets.Area(expectedFollowerView), leaderFrames[1].Body);

        var followerFrames = fixture.Frames[follower.Session];
        Check.Equal(2, followerFrames.Count);
        Check.Equal(LocalEntryPackets.RosterOpcode, followerFrames[0].Opcode);
        Check.Equal(LocalEntryPackets.AreaOpcode, followerFrames[1].Opcode);

        // 2) 队员随后落地发首条 C35 解除自身屏障时，同样为队员补发队长的 N2 Mode0 + N23，确保先后落地均互见且不关窗。
        fixture.ClearFrames();
        await fixture.DispatchAsync(follower, 35, C35Body(545, 220, gridDirection: 5, speed: 320), sequence: 51);
        var followerOwnFrames = fixture.Frames[follower.Session];
        Check.Equal(2, followerOwnFrames.Count);
        Check.Equal(LocalEntryPackets.RosterOpcode, followerOwnFrames[0].Opcode);
        Check.Equal(LocalEntryPackets.AreaOpcode, followerOwnFrames[1].Opcode);

        // 3) 110CN 普通城镇中途连续走步 (SkipTransientPersistence=true, grid=6) 不触发存储落盘、不递增 Revision，
        // 仅更新纯内存 LocalTownLivePosition；停步 (SkipTransientPersistence=false, grid=5) 正常落盘并清除 LivePosition。
        var moveOwner = Guid.NewGuid();
        var moveChar = MakeCharacter(93, "实时跑图", town: 38, area: 0, x: 400, y: 200, direction: 5);
        var moveAcc = new LocalAccountSnapshot("local", moveOwner, 1, LocalEntryPhase.TownReady, [moveChar], moveChar);
        var countingStore = new CountingLocalEntryStore(moveAcc);
        var executor = new LocalEntryExecutor(countingStore, new LocalEntryTests.SyntheticTemplates());
        var moveCtx = new CommandContext(
            moveOwner,
            new SessionSnapshot(true, 1, null, new IModuleState[] { moveAcc, new LocalChannelState(LocalChannelKind.Town, Ready: true) }.ToImmutableDictionary(s => s.GetType())));

        var transientEffect = await executor.ExecuteAsync(
            new LocalPositionCommand(480, 200, 6, 350) { SkipTransientPersistence = true },
            moveCtx,
            default);
        Check.True(transientEffect.Prepared is null, "Transient mid-walk motion must not prepare a MySQL write");
        Check.Equal(0, countingStore.SaveCalls);
        var transientOutcome = (LocalEntryOutcome)transientEffect.Outcome!;
        Check.Equal(LocalEntryStatus.PositionSaved, transientOutcome.Status);
        Check.True(!transientOutcome.ApplyState, "Transient mid-walk motion must not mutate LocalAccountSnapshot");
        Check.True(transientOutcome.LivePosition is { X: 480, Y: 200, Town: 38, Area: 0 }, "Transient mid-walk motion must publish LocalTownLivePosition");

        var stopEffect = await executor.ExecuteAsync(
            new LocalPositionCommand(520, 200, 5, 350) { SkipTransientPersistence = false },
            moveCtx,
            default);
        using var stopPrepared = stopEffect.Prepared ?? throw new InvalidOperationException("Stop frame (grid=5) must prepare durable MySQL write");
        var stopOutcome = (LocalEntryOutcome)stopPrepared.Success.Outcome!;
        Check.Equal(LocalEntryStatus.PositionSaved, stopOutcome.Status);
        Check.Equal((ushort)520, stopOutcome.State.Selected!.X);
        Check.Equal(LocalTownLivePosition.Empty, stopOutcome.LivePosition!);
        Check.Equal(1, countingStore.SaveCalls);
    }

    private sealed class CountingLocalEntryStore(LocalAccountSnapshot current) : ILocalEntryStore
    {
        public int SaveCalls { get; private set; }
        public Task InitializeLocalEntryAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid ownerGuid, long epoch, CancellationToken cancellationToken) => Task.FromResult(current);
        public Task<bool> IsLocalEntryCurrentAsync(LocalAccountSnapshot expected, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task ValidateLocalCharacterAsync(LocalAccountSnapshot expected, CancellationToken cancellationToken) => Task.CompletedTask;
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid ownerGuid, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected, string name, LocalCharacterTemplate template, uint created, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected, LocalAccountSnapshot next, bool releaseOwner, CancellationToken cancellationToken)
        {
            SaveCalls++;
            return ValueTask.FromResult<IPreparedLocalEntryWrite>(new StubPreparedEntryWrite(next));
        }
        public ValueTask<IPreparedLocalEntryWrite> PrepareTownArrivalAsync(LocalAccountSnapshot expected, LocalAccountSnapshot next, ImmutableArray<LocalQuestDefinition> definitions, CancellationToken cancellationToken)
        {
            SaveCalls++;
            return ValueTask.FromResult<IPreparedLocalEntryWrite>(new StubPreparedEntryWrite(next));
        }
        public Task ReleaseOwnerAsync(Guid ownerGuid, CancellationToken cancellationToken) => Task.CompletedTask;

        private sealed class StubPreparedEntryWrite(LocalAccountSnapshot proposed) : IPreparedLocalEntryWrite
        {
            public LocalAccountSnapshot Proposed { get; } = proposed;
            public void Commit() { }
            public void Dispose() { }
        }
    }
}
