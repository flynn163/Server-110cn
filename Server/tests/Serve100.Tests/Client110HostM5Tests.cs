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
        yield return ("110CN Host M5 C17 plain chat broadcasts +4B N12 to self and same-scene peers without cross-scene leakage", PlainChatBroadcastsPlus4ByteN12);
        yield return ("110CN Host M5 C416 linked chat validates 240B reversed links, emits N358 and rejects legacy 206B links", LinkedChatC416Validates240BAndRejects206B);
        yield return ("110CN Host M5 Seria private room (38,1) isolates dual-player visibility with zero extra frames", SeriaPrivateRoomIsolatesVisibility);
        yield return ("110CN Host M5 public town (38,0) entry exchanges N2 Mode 3 (67B header) and batch N24 snapshot", PublicTownEntryExchangesMode3AndBatchN24);
        yield return ("110CN Host M5 public town (38,0) C35 and C623 movement pushes updated N24 coordinates to same-scene peers", PublicTownMovementBroadcastsUpdatedN24);
        yield return ("110CN Host M5 solo entry/movement emits zero extra visibility frames and SendPetSatietyAsync emits 10B N103", SoloZeroExtraFramesAndPetSatiety10B);
        yield return ("110CN Host M5 public town departure via C1418/C7 sends N6 removal to previous scene peers", PublicTownDepartureSendsN6Removal);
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

    private sealed record SetStateCommand(LocalAccountSnapshot Account, LocalChannelState? Channel = null, LocalAssetsSnapshot? Assets = null, LocalTownRecovery? Recovery = null) : SessionCommand;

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

    private static async Task PublicTownEntryExchangesMode3AndBatchN24()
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

        // Player B (job 16 Archer) enters (38,0) via C120 -> A and B mutually receive full 110CN N2 Mode 0 and N24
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

        Check.Equal(LocalEntryPackets.TownOpcode, framesForA[1].Opcode);
        Check.Bytes(Client110EntryPackets.Town(viewB), framesForA[1].Body);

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
            Check.Bytes(Client110EntryPackets.Town(viewC), received[1].Body);
        }
        Check.Equal(0, fixture.Frames[otherTown.Session].Count);
        Check.Equal(0, fixture.Frames[otherChannel.Session].Count);
    }

    private static async Task PublicTownMovementBroadcastsUpdatedN24()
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
        await using var fixture = new HostM5Fixture();
        var playerA = await fixture.AddPeerAsync(71, "离场A", town: 38, area: 0, x: 500, y: 200);
        var playerB = await fixture.AddPeerAsync(72, "留守B", town: 38, area: 0, x: 560, y: 200);

        // A returns to Seria private room (38,1) via C1418 -> B gets N23 Area(71, 38, 1) to hide town model
        // without calling UserManager::RemoveUser (N6 would evict party members in DNF.exe 0x144a520d0).
        await fixture.DispatchAsync(playerA, LocalEntryPackets.RoomReturnOpcode, [], sequence: 30);
        Check.Equal(0, fixture.Frames[playerA.Session].Count);
        Check.Equal(1, fixture.Frames[playerB.Session].Count);
        Check.Equal(LocalEntryPackets.AreaOpcode, fixture.Frames[playerB.Session][0].Opcode);
        Check.Equal((ushort)71, BinaryPrimitives.ReadUInt16LittleEndian(fixture.Frames[playerB.Session][0].Body.AsSpan(0, 2)));
        Check.Equal(38u, BinaryPrimitives.ReadUInt32LittleEndian(fixture.Frames[playerB.Session][0].Body.AsSpan(2, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(fixture.Frames[playerB.Session][0].Body.AsSpan(6, 4)));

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

        fixture.ClearFrames();
        await fixture.DispatchAsync(playerB, LocalEntryPackets.TownChangeOpcode, C36Body110(146, 1, 520, 220, 5, 146, 0), sequence: 40);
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
        // 必须双向补发同场景队友的 N2 Mode0 + N24 TownSnapshot，不能只发一条 N22 导致队友在城镇消失。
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
        Check.Equal(LocalEntryPackets.TownOpcode, leaderFrames[1].Opcode);
        var expectedFollowerView = ExpectedView(follower, follower.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!);
        Check.Bytes(Client110SocialPackets.TownSnapshot(38, 0, [expectedFollowerView]), leaderFrames[1].Body);

        var followerFrames = fixture.Frames[follower.Session];
        Check.Equal(2, followerFrames.Count);
        Check.Equal(LocalEntryPackets.RosterOpcode, followerFrames[0].Opcode);
        Check.Equal(LocalEntryPackets.TownOpcode, followerFrames[1].Opcode);

        // 2) 队员随后落地发首条 C35 解除自身屏障时，同样为队员补发队长的 N2 Mode0 + N24，确保先后落地均互见。
        fixture.ClearFrames();
        await fixture.DispatchAsync(follower, 35, C35Body(545, 220, gridDirection: 5, speed: 320), sequence: 51);
        var followerOwnFrames = fixture.Frames[follower.Session];
        Check.Equal(2, followerOwnFrames.Count);
        Check.Equal(LocalEntryPackets.RosterOpcode, followerOwnFrames[0].Opcode);
        Check.Equal(LocalEntryPackets.TownOpcode, followerOwnFrames[1].Opcode);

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
