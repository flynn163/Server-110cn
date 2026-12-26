using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>
/// Wave 6C-2 tests covering Tier 3 semi-raid native 110CN protocol and host projection:
/// 1) N1661 Build110 (+4B U32 extra110 between elapsedMilliseconds and memberCount) &amp; 100-cap regression,
///    plus C1645/C1735/C1736/C1816/C1851 110CN padding/length codec rules;
/// 2) Oculus (Channel 63) under Client110Bridge=true: 3 C12 110CN variants -&gt; 88B (+14B) N9 + 22B N1769,
///    12B Remove110, C1736 start -&gt; 15B N1771, SendEntry110Async (44B N27 + 1B ACK16 + Mode0/Mode1 +
///    188B N14(list=3) anti-naked + 360B N1770 + 41B N28 + 110CN N29 + 11B N36 + 15B N1771 + 22B N1769),
///    C1735 fail &amp; retreat lobby 16B N23 / 19B N24, with Client110Bridge=false 100-cap zero regression;
/// 3) Exile (Channel 72) under Client110Bridge=true vs false: C1816 start (N1948 + 3B N1947),
///    selector (44B vs 47B N27), entry (44B N27 + 1B ACK16 + 188B N14(list=3) + 41B N28 + 110CN N29),
///    84B (70+14*1) C39 boss kills (9B N38 + 16B N23 / 19B N24 sub-dungeon return),
///    final clear + C1645 settlement (+4B N1661 + 188B N14(list=0) + 188B N13(list=0)), and 110CN rejection ACKs;
/// 4) Black Purgatory (Channel 73) under Client110Bridge=true vs false: C1851 start (39B N2002 + N2003..2005
///    wire parity), countdown admission (44B N27 + 188B N14(list=3) + 41B N28 + 110CN N29),
///    4B/6B C40 player death &amp; C41 revival (3B ACK41 + 4B N32 + 191B N14 coin update),
///    C72 retreat (16B N23 / 19B N24) + C16 resume + C37 dead actor 9B N38 restore,
///    118B C45 room move, 39B C117 boss confirmation (4B N115), and C1645 (+4B N1661 + 188B N14/N13).
/// </summary>
public static class Client110HostSemiRaidTests
{
    private static readonly string HashA = new('A', 64);
    private const uint WornWeaponTemplateId = 100200u;

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN N1661 Build110 inserts U32 extra110 after elapsedMs while keeping 100-cap Rewards and C1645/1735/1736/1816/1851 intact",
            RewardPacketN1661Build110AndLegacyRegression);
        yield return ("110CN Oculus (Ch63) handles 3 C12 variants with +14B N9 + 22B N1769, 360B N1770, 188B worn N14 and 16B/19B N23/N24 with 100-cap regression",
            OculusChannel63BridgeLifecycleAndLegacyRegression);
        yield return ("110CN Exile (Ch72) projects 44B N27, 41B N28, 188B worn/reward N14, 84B C39, 16B/19B N23/N24 and +4B N1661 with 100-cap regression",
            ExileChannel72BridgeFullClearAndLegacyRegression);
        yield return ("110CN Black Purgatory (Ch73) projects N2002..2005, 4B C40, 3B ACK41 + 191B N14, 118B C45, 39B C117 and +4B N1661 with 100-cap regression",
            BlackPurgatoryChannel73BridgeMoveReviveRetreatAndReward);
    }

    public static async Task RunAsync()
    {
        foreach (var (_, test) in Cases())
            await test();
    }

    // -------------------------------------------------------------------------
    // Case 1: N1661 Build110 (+4B) & 100-cap Rewards regression + C2S codec
    // -------------------------------------------------------------------------

    private static Task RewardPacketN1661Build110AndLegacyRegression()
    {
        LocalBlackExileRewardMemberView[] twoMembers =
        [
            new(0, [new(0, 500u, 2u, 0u), new(1, 501u, 15u, 7u)]),
            new(2, [new(4, 502u, 1u, 99u)])
        ];
        uint elapsed = 123_456u;

        byte[] legacy = LocalBlackExileRewardPackets.Rewards(elapsed, twoMembers);
        byte[] v110Default = LocalBlackExileRewardPackets.Build110(elapsed, twoMembers);
        byte[] v110Custom = LocalBlackExileRewardPackets.Build110(elapsed, twoMembers, extra110: 0x11223344u);

        // Expected legacy size: U32(4) + U8(1) + [U8+U8+2*13=28] + [U8+U8+1*13=15] = 48B; 110CN adds exactly 4B = 52B.
        Check.Equal(48, legacy.Length);
        Check.Equal(legacy.Length + 4, v110Default.Length);
        Check.Equal(legacy.Length + 4, v110Custom.Length);

        // Offset 0..3: elapsedMilliseconds unchanged.
        Check.Equal(elapsed, BinaryPrimitives.ReadUInt32LittleEndian(legacy.AsSpan(0, 4)));
        Check.Equal(elapsed, BinaryPrimitives.ReadUInt32LittleEndian(v110Default.AsSpan(0, 4)));
        Check.Equal(elapsed, BinaryPrimitives.ReadUInt32LittleEndian(v110Custom.AsSpan(0, 4)));

        // Offset 4..7: 110CN extra110 U32 (default 0 or caller-supplied).
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(v110Default.AsSpan(4, 4)));
        Check.Equal(0x11223344u, BinaryPrimitives.ReadUInt32LittleEndian(v110Custom.AsSpan(4, 4)));

        // Offset 8..end in 110CN is byte-for-byte identical to legacy offset 4..end (memberCount + rows).
        Check.Bytes(legacy[4..], v110Default[8..]);
        Check.Bytes(legacy[4..], v110Custom[8..]);
        Check.Equal((byte)2, v110Default[8]);

        // Empty-item single member: legacy = 4 + 1 + 2 = 7B; 110CN = 11B.
        LocalBlackExileRewardMemberView[] emptyMember = [new(0, Array.Empty<LocalBlackExileRewardItemView>())];
        byte[] legacyEmpty = LocalBlackExileRewardPackets.Rewards(999u, emptyMember);
        byte[] v110Empty = LocalBlackExileRewardPackets.Build110(999u, emptyMember);
        Check.Equal(7, legacyEmpty.Length);
        Check.Equal(11, v110Empty.Length);
        Check.Bytes(legacyEmpty[0..4], v110Empty[0..4]);
        Check.Bytes([0, 0, 0, 0], v110Empty[4..8]);
        Check.Bytes(legacyEmpty[4..], v110Empty[8..]);

        // Fail-closed validation matches 100-cap rules.
        Check.Throws<ProtocolException>(() => LocalBlackExileRewardPackets.Build110(0, []));
        Check.Throws<ProtocolException>(() => LocalBlackExileRewardPackets.Build110(0, [new(0, []), new(0, [])]));
        Check.Throws<ProtocolException>(() => LocalBlackExileRewardPackets.Build110(0, [new(4, [])]));
        Check.Throws<ProtocolException>(() => LocalBlackExileRewardPackets.Build110(0, [new(0, [new(5, 500u, 1u, 0u)])]));
        Check.Throws<ProtocolException>(() => LocalBlackExileRewardPackets.Build110(0, [new(0, [new(0, 0u, 1u, 0u)])]));
        Check.Throws<ProtocolException>(() => LocalBlackExileRewardPackets.Build110(0, [new(0, [new(0, 500u, 0u, 0u)])]));

        // Client110PacketCodec C2S padding trim: C1645 trims 8B zero-padded [1, 0..0] to 1B [1]; 0B semi-raid ops pass cleanly.
        Check.Bytes([1], Client110PacketCodec.TrimKnownC2SPadding(1, 1645, [1, 0, 0, 0, 0, 0, 0, 0]));
        foreach (ushort emptyOp in new ushort[] { 1735, 1736, 1816, 1851 })
            Check.Bytes([], Client110PacketCodec.TrimKnownC2SPadding(1, emptyOp, []));

        return Task.CompletedTask;
    }

    // -------------------------------------------------------------------------
    // Case 2: Oculus (Channel 63) 110CN Host Lifecycle & 100-cap Regression
    // -------------------------------------------------------------------------

    private static async Task OculusChannel63BridgeLifecycleAndLegacyRegression()
    {
        await RunOculusFlowAsync(client110Bridge: true);
        await RunOculusFlowAsync(client110Bridge: false);
    }

    private static async Task RunOculusFlowAsync(bool client110Bridge)
    {
        var clock = new LocalPartyDungeonCoordinatorTests.ManualClock();
        var now = new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.FromHours(8));
        var store = new LocalPartyDungeonCoordinatorTests.MemoryStore();
        var catalog = new OculusPartyTests.Catalog(sceneRooms: true);

        var player = await LocalPartyDungeonCoordinatorTests.Player.Create(
            1,
            store,
            channel: 63,
            decorate: inner => new LocalOculusExecutor(store, catalog, inner, enabled: true, clock: () => now, assetsStore: store, timeProvider: clock));
        await using var session = player.Session;
        await BlackExileHostTests.WirePlayer(player, store);

        // Qualify character for Oculus (level 100, quest 12167 cleared, fatigue 156, worn weapon at slot 12).
        await player.Change(c => c with
        {
            Level = 100,
            Gameplay = c.Gameplay with
            {
                Initialized = true,
                Progression = c.Gameplay.Progression with { Hp = 100, Mp = 100, Fatigue = 156, FatigueDay = LocalProgressionRules.DayKey(now) },
                Quests = c.Gameplay.Quests with { Cleared = ImmutableDictionary<ushort, byte>.Empty.Add(LocalOculusLobbyRules.RequiredQuestId, 1) }
            }
        }, store);
        var wornWeapon = MakeWornWeapon(12);
        var fundedAssets = store.Accounts[player.Account.Account].Assets with
        {
            Gold = 5000,
            Coin = 10,
            Items = [wornWeapon]
        };
        store.Accounts[player.Account.Account] = new(player.Account, fundedAssets);
        var recruitChannel = new LocalChannelState(LocalChannelKind.Oculus, true, new(81, 1, 990, 328, 5)) { SelectionGeneration = 1 };
        await player.Publish(fundedAssets, recruitChannel);

        var routes = new RouteRegistry(LocalOculusModule.Routes([], catalog));
        var sent = new List<WirePacket>();
        var context = new RouteContext(
            session,
            (raw, _) =>
            {
                sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = 63,
            Client110Bridge = client110Bridge,
            NativeChannelInformation = true,
            NativePartyNotices = true
        };

        async Task DispatchAsync(ushort opcode, byte[] body, ushort seq)
        {
            sent.Clear();
            var key = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode);
            Check.True(routes.TryGet(key, out var handler), $"Oculus route 1/{opcode} missing");
            var packet = PacketCodec.Decode(
                PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, opcode, seq, body),
                TransportKind.Game,
                PacketDirection.ClientToServer);
            await handler!.HandleAsync(packet, context, CancellationToken.None);
        }

        if (client110Bridge)
        {
            // Variant 3 (22+t: no options byte + 0xFFFFFFFF) -> normal mode 0 (capacity 4).
            byte[] c12Var3 = BuildOculusC12_110(semiRaidMode: 0, capacity: 4, variant: 3);
            Check.Equal(22 + 3, c12Var3.Length);
            await DispatchAsync(12, c12Var3, seq: 10);
            Check.Bytes([1], sent.Single(p => p is { Class: 1, Opcode: 12 }).Body);
            var n9Var3 = sent.Single(p => p is { Class: 0, Opcode: 9 }).Body;
            Check.Equal(88, n9Var3.Length);
            Check.Equal((byte)Client110ChannelDirectoryPackets.DefaultServerGroup, n9Var3[6]);
            Check.Equal((byte)63, n9Var3[7]);
            Check.Equal((byte)6, n9Var3[28]);
            Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(n9Var3.AsSpan(29, 2)));
            Check.Equal(LocalOculusPackets.CountersBytes, sent.Single(p => p is { Class: 0, Opcode: 1769 }).Body.Length);

            await DispatchAsync(1735, [], seq: 11);
            Check.Bytes([1], sent.Single(p => p is { Class: 1, Opcode: 1735 }).Body);
            Check.Equal(LocalOculusPackets.StateBytes, sent.Single(p => p is { Class: 0, Opcode: 1771 }).Body.Length);

            // Variant 2 (30+t: 8B slot role config + 0xFFFFFFFF) -> single mode 6 (capacity 1).
            byte[] c12Var2 = BuildOculusC12_110(semiRaidMode: 6, capacity: 1, variant: 2);
            Check.Equal(30 + 3, c12Var2.Length);
            await DispatchAsync(12, c12Var2, seq: 12);
            Check.Bytes([1], sent.Single(p => p is { Class: 1, Opcode: 12 }).Body);
            var n9Var2 = sent.Single(p => p is { Class: 0, Opcode: 9 }).Body;
            Check.Equal(88, n9Var2.Length);
            Check.Equal((ushort)6, BinaryPrimitives.ReadUInt16LittleEndian(n9Var2.AsSpan(29, 2)));
            Check.Equal(LocalOculusPackets.CountersBytes, sent.Single(p => p is { Class: 0, Opcode: 1769 }).Body.Length);

            await DispatchAsync(1735, [], seq: 13);
            Check.Bytes([1], sent.Single(p => p is { Class: 1, Opcode: 1735 }).Body);

            // Variant 1 (23+t: options byte + 0xFFFFFFFF) -> guide mode 2 (capacity 1).
            byte[] c12Var1 = BuildOculusC12_110(semiRaidMode: 2, capacity: 1, variant: 1);
            Check.Equal(23 + 3, c12Var1.Length);
            await DispatchAsync(12, c12Var1, seq: 14);
            Check.Bytes([1], sent.Single(p => p is { Class: 1, Opcode: 12 }).Body);
            var n9Var1 = sent.Single(p => p is { Class: 0, Opcode: 9 }).Body;
            Check.Equal(88, n9Var1.Length);
            Check.Equal((byte)Client110ChannelDirectoryPackets.DefaultServerGroup, n9Var1[6]);
            Check.Equal((byte)63, n9Var1[7]);
            Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(n9Var1.AsSpan(29, 2)));
            Check.Equal(LocalOculusPackets.CountersBytes, sent.Single(p => p is { Class: 0, Opcode: 1769 }).Body.Length);

            // PartyRemove emits 12B Remove110 with group=1 and channel=63.
            byte[] remove = LocalOculusModule.PartyRemove(context, session.Snapshot.Get<LocalOculusState>()!.PartyIndex);
            Check.Equal(12, remove.Length);
            Check.Equal((byte)Client110ChannelDirectoryPackets.DefaultServerGroup, remove[6]);
            Check.Equal((byte)63, remove[7]);
        }
        else
        {
            // 100-cap legacy C12 (no trailing 0xFFFFFFFF sentinel).
            byte[] legacyC12 = BuildOculusC12Legacy(semiRaidMode: 2, capacity: 1);
            await DispatchAsync(12, legacyC12, seq: 14);
            Check.Bytes([1], sent.Single(p => p is { Class: 1, Opcode: 12 }).Body);
            var n9Legacy = sent.Single(p => p is { Class: 0, Opcode: 9 }).Body;
            Check.Equal(74, n9Legacy.Length);
            Check.Equal((byte)0, n9Legacy[6]);
            Check.Equal((byte)63, n9Legacy[7]);
            Check.True(sent.All(p => p.Opcode != 1769), "100-cap C12 must not emit extra N1769");

            byte[] removeLegacy = LocalOculusModule.PartyRemove(context, session.Snapshot.Get<LocalOculusState>()!.PartyIndex);
            Check.Equal(12, removeLegacy.Length);
            Check.Equal((byte)0, removeLegacy[6]);
            Check.Equal((byte)63, removeLegacy[7]);
        }

        // Move to waiting area (81, 2, 700, 260) and trigger C1736 start.
        await player.Publish(recruitChannel with { Position = new(81, 2, 700, 260, 5) });
        await DispatchAsync(1736, [], seq: 20);
        Check.Bytes([1], sent.Single(p => p is { Class: 1, Opcode: 1736 }).Body);
        var stateArmed = sent.Single(p => p is { Class: 0, Opcode: 1771 }).Body;
        Check.Equal(LocalOculusPackets.StateBytes, stateArmed.Length);
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(stateArmed.AsSpan(0, 4)));

        var armedParty = session.Snapshot.Get<LocalOculusState>()!;
        var modeDef = catalog.Get(2)!;

        if (client110Bridge)
        {
            // Verify 110CN Oculus dungeon entry projection:
            // 44B N27 -> 1B ACK16 -> N5 -> Mode0 -> Mode1 -> 188B N14(list=3) -> 360B N1770 -> 41B N28 -> 110CN N29 -> 11B N36 -> N120 -> 15B N1771 -> 22B N1769.
            var run = new LocalDungeonState(
                player.Account.OwnerGuid, player.Account.Epoch, player.Account.Selected!.Id,
                LocalDungeonPhase.Loading, -63, [modeDef.Dungeon.Id], modeDef.Dungeon, 777u)
            {
                RunId = armedParty.PartyId,
                Room = modeDef.Dungeon.Start,
                ActorFirst = 402
            };
            var layout = new LocalOculusLayout(
                armedParty.PartyId,
                modeDef.SourceHash,
                modeDef.Rules.ShopOpenMonsterId,
                modeDef.Dungeon,
                [
                    new(new(0, 0), LocalOculusCellKind.GrimSeeker, 70u),
                    new(new(5, 3), LocalOculusCellKind.Soryun, 50u)
                ]);
            var runningParty = armedParty with
            {
                Phase = LocalOculusPhase.Running,
                Coins = LocalOculusCoinRules.Start(modeDef),
                Layout = layout,
                Scenes = LocalOculusSceneRules.Start(run)
            };
            var entryOutcome = new LocalDungeonOutcome(LocalDungeonStatus.EntryStarted, player.Account, run, Apply: true)
            {
                Assets = fundedAssets,
                Oculus = runningParty,
                OculusEntryCounts = new LocalOculusEntryCounts(20261119L, 20261119L, 1, 1)
            };

            sent.Clear();
            await LocalOculusModule.SendEntry110Async(entryOutcome, context, sequence: 21, acknowledgeEntry: true, CancellationToken.None, sendPreparationN27: true);

            Check.Equal(Client110DungeonPackets.EmptyPartyMonstersBytes, sent.Single(p => p is { Class: 0, Opcode: 27 }).Body.Length);
            Check.Bytes([1], sent.Single(p => p is { Class: 1, Opcode: 16 }).Body);
            int mode1Index = sent.FindIndex(p => p is { Class: 0, Opcode: 2 } && p.Body[0] == 1);
            int wornN14Index = sent.FindIndex(p => p is { Class: 0, Opcode: 14 } && p.Body[0] == 3);
            int n1770Index = sent.FindIndex(p => p is { Class: 0, Opcode: 1770 });
            int n28Index = sent.FindIndex(p => p is { Class: 0, Opcode: 28 });
            int n29Index = sent.FindIndex(p => p is { Class: 0, Opcode: 29 });
            Check.True(mode1Index >= 0 && wornN14Index > mode1Index && wornN14Index < n28Index,
                "110CN Oculus entry must send 188B N14(list=3) immediately after N2 Mode1 and before N28");
            Check.True(n1770Index > wornN14Index && n1770Index < n28Index,
                "110CN Oculus entry must project 360B N1770 before N28/N29");
            Check.True(n29Index > n28Index);

            var wornN14 = sent[wornN14Index].Body;
            Client110M2Tests.AssertOrdinaryWornRestore(wornN14);
            // Verify worn weapon slot 12 is preserved inside 188B N14(list=3).
            bool foundWeapon = false;
            for (int i = 0; i < 14; i++)
            {
                var row = wornN14.AsSpan(3 + i * Client110AssetsPackets.ItemRowBytes, Client110AssetsPackets.ItemRowBytes);
                if (BinaryPrimitives.ReadUInt16LittleEndian(row[0..2]) == 12)
                {
                    Check.Equal(WornWeaponTemplateId, BinaryPrimitives.ReadUInt32LittleEndian(row[2..6]));
                    foundWeapon = true;
                }
            }
            Check.True(foundWeapon, "188B N14(list=3) must preserve equipped weapon at slot 12");

            Check.Equal(LocalOculusPackets.RoomsBytes, sent[n1770Index].Body.Length);
            Check.Equal(Client110DungeonPackets.EmptyDungeonStateBytes, sent[n28Index].Body.Length);
            Assert110N29CreateRoom(sent[n29Index].Body, modeDef.Dungeon.Start.Monsters.Length);
            Check.Equal(11, sent.Single(p => p is { Class: 0, Opcode: 36 }).Body.Length);
            Check.Equal(LocalOculusPackets.StateBytes, sent.Single(p => p is { Class: 0, Opcode: 1771 }).Body.Length);
            Check.Equal(LocalOculusPackets.CountersBytes, sent.Single(p => p is { Class: 0, Opcode: 1769 }).Body.Length);
        }

        // C1735 fail while armed emits ACK1735 [1] + N1771(15B, state=5, subtype=2).
        await DispatchAsync(1735, [], seq: 22);
        Check.Bytes([1], sent.Single(p => p is { Class: 1, Opcode: 1735 }).Body);
        var stateFailed = sent.Single(p => p is { Class: 0, Opcode: 1771 }).Body;
        Check.Equal(LocalOculusPackets.StateBytes, stateFailed.Length);
        Check.Equal(5u, BinaryPrimitives.ReadUInt32LittleEndian(stateFailed.AsSpan(0, 4)));
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(stateFailed.AsSpan(4, 4)));

        // Retreat lobby projection: 16B N23 + 19B N24 under 110CN, 13B N23 + 12B N24 under 100-cap.
        sent.Clear();
        var retreatOutcome = new LocalOculusOutcome(LocalOculusStatus.Retreated, player.Account, armedParty, Apply: false)
        {
            LobbyPoint = new(81, 1, 990, 328, 5)
        };
        await LocalOculusModule.SendRetreatAsync(retreatOutcome, context, sequence: 23, option: 2, CancellationToken.None);
        Check.Bytes(LocalDungeonSettlementPackets.Exit(1, 2), sent.Single(p => p is { Class: 1, Opcode: 72 }).Body);
        var n23 = sent.Single(p => p is { Class: 0, Opcode: 23 }).Body;
        var n24 = sent.Single(p => p is { Class: 0, Opcode: 24 }).Body;
        if (client110Bridge)
        {
            Check.Equal(16, n23.Length);
            Check.Equal(19, n24.Length);
            Check.Equal(81u, BinaryPrimitives.ReadUInt32LittleEndian(n23.AsSpan(2, 4)));
            Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n23.AsSpan(6, 4)));
            Check.Equal(81u, BinaryPrimitives.ReadUInt32LittleEndian(n24.AsSpan(0, 4)));
            Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n24.AsSpan(4, 4)));
        }
        else
        {
            Check.Equal(13, n23.Length);
            Check.Equal(12, n24.Length);
        }
    }

    // -------------------------------------------------------------------------
    // Case 3: Exile (Channel 72) 110CN Full Clear + N1661(+4B) & 100-cap Regression
    // -------------------------------------------------------------------------

    private static async Task ExileChannel72BridgeFullClearAndLegacyRegression()
    {
        await RunExileFlowAsync(client110Bridge: true);
        await RunExileFlowAsync(client110Bridge: false);
    }

    private static async Task RunExileFlowAsync(bool client110Bridge)
    {
        var clock = new LocalPartyDungeonCoordinatorTests.ManualClock();
        await using var f = await ExileCoordinatorTests.Fixture.Create(0, 1, combat: true, rewards: true, timeProvider: clock);
        var player = f.Players[0];
        await BlackExileHostTests.WirePlayer(player, f.Memory);

        // Equip a worn weapon so entry N14(list=3) and Assets projection can be strictly verified.
        var wornWeapon = MakeWornWeapon(12);
        var saved = f.Memory.Accounts[player.Account.Account];
        var fundedAssets = LocalItemRules.WithItems(saved.Assets with { Gold = 2000, Coin = 10 }, LocalItemRules.All(saved.Assets).Append(wornWeapon)) with { Revision = saved.Assets.Revision + 1 };
        var fundedAccount = LocalAssetsRules.ProposedGameplayAccount(saved.Account, saved.Assets, saved.Account.Selected!, fundedAssets);
        LocalAssetsRules.Validate(fundedAssets, fundedAccount);
        f.Memory.Accounts[player.Account.Account] = new(fundedAccount, fundedAssets);
        await player.Publish(fundedAccount, fundedAssets);

        var blackCatalog = new BlackExileHostTests.EmptyBlackCatalog();
        var black = new LocalBlackPurgatoryCoordinator(f.World, f.Memory, f.Memory, new EmptyBlackStore(), blackCatalog);
        var module = new LocalBlackExileModule(f.World, f.Coordinator, black, f.Catalog, blackCatalog, new BlackExileHostTests.Quests(), f.Memory, clock);

        var sent = new List<WirePacket>();
        var context = new RouteContext(
            player.Session,
            (raw, _) =>
            {
                sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = 72,
            Client110Bridge = client110Bridge,
            NativeChannelInformation = true,
            NativePartyNotices = true
        };

        async Task<RouteResult?> SendAsync(ushort opcode, byte[] body, ushort seq)
        {
            sent.Clear();
            var packet = PacketCodec.Decode(
                PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, opcode, seq, body),
                TransportKind.Game,
                PacketDirection.ClientToServer);
            return await module.HandleAsync(packet, context, CancellationToken.None);
        }

        // 1) C1816 start -> ACK1816 [1] + N1948(state=1) + 3B N1947.
        await SendAsync(1816, [], seq: 1);
        Check.Bytes([1], sent.Single(p => p is { Class: 1, Opcode: 1816 }).Body);
        var startState = LocalExilePackets.ReadState(sent.Single(p => p is { Class: 0, Opcode: 1948 }).Body);
        Check.Equal((byte)1, startState.StateRaw);
        Check.Equal(3, sent.Single(p => p is { Class: 0, Opcode: 1947 }).Body.Length);

        // 2) Advance 3s countdown -> TickAsync emits N1948(state=2) + 3B N1947.
        sent.Clear();
        clock.Advance(TimeSpan.FromSeconds(3));
        await module.TickAsync(context, CancellationToken.None);
        var runningState = LocalExilePackets.ReadState(sent.Single(p => p is { Class: 0, Opcode: 1948 }).Body);
        Check.Equal((byte)2, runningState.StateRaw);
        Check.Equal(3, sent.Single(p => p is { Class: 0, Opcode: 1947 }).Body.Length);

        // 3) Run 3-dungeon direct route (slots 0 -> 3 -> 4 final).
        var mode = f.Catalog.Get(0)!;
        uint[] route = mode.Dungeons.Where(d => d.Slot is 0 or 3 or 4).Select(d => d.Dungeon.Id).ToArray();
        ushort seq = 10;
        foreach (uint dungeon in route)
        {
            // Open selector C15(0) -> ACK15 [1] + N3 + N26 + N1948 + N27 (44B in 110CN, 47B in 100-cap) + N5 + N36 (11B vs 5B).
            await SendAsync(15, new byte[4], seq++);
            Check.Bytes([1], sent.Single(p => p is { Class: 1, Opcode: 15 }).Body);
            Check.Equal(client110Bridge ? 44 : 47, sent.Single(p => p is { Class: 0, Opcode: 27 }).Body.Length);
            Check.Equal(client110Bridge ? 11 : 10, sent.Single(p => p is { Class: 0, Opcode: 36 }).Body.Length);
            int idx3 = sent.FindIndex(p => p is { Class: 0, Opcode: 3 });
            int idx26 = sent.FindIndex(p => p is { Class: 0, Opcode: 26 });
            int idx1948 = sent.FindIndex(p => p is { Class: 0, Opcode: 1948 });
            int idx27 = sent.FindIndex(p => p is { Class: 0, Opcode: 27 });
            Check.True(idx3 >= 0 && idx3 < idx26 && idx26 < idx1948 && idx1948 < idx27);

            // Select target dungeon C15(dungeon).
            await SendAsync(15, new PacketWriter().U32(dungeon).Bytes(), seq++);
            Check.Bytes([1], sent.Single(p => p is { Class: 1, Opcode: 15 }).Body);

            // Enter dungeon C16 -> 44B N27 + 1B ACK16 + Mode0/Mode1 + 188B N14(list=3) + 41B N28 + 110CN N29 + 11B N36.
            await SendAsync(16, BlackExileHostTests.Entry(dungeon, 4), seq++);
            Check.Equal(client110Bridge ? 44 : 47, sent.Single(p => p is { Class: 0, Opcode: 27 }).Body.Length);
            var ack16 = sent.Single(p => p is { Class: 1, Opcode: 16 }).Body;
            Check.Equal(client110Bridge ? 1 : 4, ack16.Length);
            Check.Equal((byte)1, ack16[0]);
            var n28 = sent.Single(p => p is { Class: 0, Opcode: 28 }).Body;
            Check.Equal(client110Bridge ? 41 : 36, n28.Length);
            Check.Equal(client110Bridge ? 11 : 10, sent.Single(p => p is { Class: 0, Opcode: 36 }).Body.Length);

            if (client110Bridge)
            {
                int mode1Idx = sent.FindIndex(p => p is { Class: 0, Opcode: 2 } && p.Body[0] == 1);
                int wornN14Idx = sent.FindIndex(p => p is { Class: 0, Opcode: 14 } && p.Body[0] == 3);
                int n28Idx = sent.FindIndex(p => p is { Class: 0, Opcode: 28 });
                Check.True(mode1Idx >= 0 && wornN14Idx > mode1Idx && wornN14Idx < n28Idx,
                    "110CN Exile entry must emit 188B N14(list=3) after Mode1 and before N28");
                Client110M2Tests.AssertOrdinaryWornRestore(sent[wornN14Idx].Body);
                var runNow = f.Coordinator.For(f.Leader)!.Run;
                Assert110N29CreateRoom(sent.Single(p => p is { Class: 0, Opcode: 29 }).Body, runNow.Room!.Monsters.Length);
            }

            // Load room C37 -> ACK37 [1] + N37 + N36.
            await SendAsync(37, new byte[8], seq++);
            Check.Bytes([1], sent.Single(p => p is { Class: 1, Opcode: 37 }).Body);
            Check.Equal(client110Bridge ? 11 : 10, sent.Single(p => p is { Class: 0, Opcode: 36 }).Body.Length);

            // Kill boss C39: 84B (70+14*1) under 110CN, 88B (74+14*1) under 100-cap.
            var run = f.Coordinator.For(f.Leader)!.Run;
            ushort bossActor = LocalDungeonNavigation.ActorBase(run);
            byte[] deathBody = BuildMonsterDeathBody(bossActor, f.Leader.Character, client110Bridge);
            await SendAsync(39, deathBody, seq++);

            var n38 = sent.Single(p => p is { Class: 0, Opcode: 38 }).Body;
            Check.Equal(client110Bridge ? Client110DungeonPackets.EmptyDropBytes : 8, n38.Length);
            Check.Equal(bossActor, BinaryPrimitives.ReadUInt16LittleEndian(n38.AsSpan(0, 2)));

            if (dungeon != mode.FinalDungeon.Dungeon.Id)
            {
                // Sub-dungeon clear returns to Exile waiting lobby: 16B N23 + 19B N24 under 110CN, 13B + 12B under 100-cap.
                var n23 = sent.Single(p => p is { Class: 0, Opcode: 23 }).Body;
                var n24 = sent.Single(p => p is { Class: 0, Opcode: 24 }).Body;
                Check.Equal(client110Bridge ? 16 : 13, n23.Length);
                Check.Equal(client110Bridge ? 19 : 12, n24.Length);
                await BlackExileHostTests.ConfirmRecovery(player, f.Memory);
            }
            else
            {
                // Final clear commits rewards immediately and projects bag update.
                Check.Equal(LocalExilePhase.Cleared, f.Coordinator.For(f.Leader)!.Phase);
                Check.True(f.Coordinator.For(f.Leader)!.RewardsClaimed);
                if (client110Bridge)
                {
                    var n14Bag = sent.Single(p => p is { Class: 0, Opcode: 14 } && p.Body[0] == 0).Body;
                    Assert110BagUpdateN14(n14Bag, expectedTemplateId: 500u, expectedCount: 2u);
                    var n13Bag = sent.Single(p => p is { Class: 0, Opcode: 13 } && p.Body[0] == 0).Body;
                    Check.Equal(0, (n13Bag.Length - 5) % Client110AssetsPackets.ItemRowBytes);
                }
                else
                {
                    Check.True(sent.Any(p => p is { Class: 0, Opcode: 13 }));
                }
            }
        }

        // 4) C1645 movie completion emits N14/N13 + N1661 (+4B under 110CN, original length under 100-cap) + N1948 + N1947.
        await SendAsync(1645, [1], seq++);
        var n1661 = sent.Single(p => p is { Class: 0, Opcode: 1661 }).Body;
        if (client110Bridge)
        {
            // 1 member with 1 grouped item (template 500, count 2): 4(elapsed) + 4(extra110=0) + 1(cnt) + 1(slot) + 1(items) + 13 = 24B.
            Check.Equal(24, n1661.Length);
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n1661.AsSpan(4, 4)));
            Check.Equal((byte)1, n1661[8]);
            Check.Equal((byte)0, n1661[9]);
            Check.Equal((byte)1, n1661[10]);
            Check.Equal(500u, BinaryPrimitives.ReadUInt32LittleEndian(n1661.AsSpan(12, 4)));
            Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(n1661.AsSpan(16, 4)));

            var n14Bag = sent.Single(p => p is { Class: 0, Opcode: 14 } && p.Body[0] == 0).Body;
            Assert110BagUpdateN14(n14Bag, expectedTemplateId: 500u, expectedCount: 2u);
            var n13Bag = sent.Single(p => p is { Class: 0, Opcode: 13 } && p.Body[0] == 0).Body;
            Check.Equal(0, (n13Bag.Length - 5) % Client110AssetsPackets.ItemRowBytes);
        }
        else
        {
            // 100-cap N1661 without +4B extra110: 4 + 1 + 1 + 1 + 13 = 20B.
            Check.Equal(20, n1661.Length);
            Check.Equal((byte)1, n1661[4]);
            Check.Equal(500u, BinaryPrimitives.ReadUInt32LittleEndian(n1661.AsSpan(8, 4)));
            Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(n1661.AsSpan(12, 4)));
        }

        // 5) Rejection ACKs after clear: C39 returns 5B ACK39 under 110CN (3B under 100-cap); C15 returns 3B ACK15.
        await SendAsync(39, BuildMonsterDeathBody(402, f.Leader.Character, client110Bridge), seq++);
        var rej39 = sent.Single(p => p is { Class: 1, Opcode: 39 }).Body;
        if (client110Bridge)
            Check.Bytes(Client110DungeonPackets.MonsterDeathRejected(4, 402), rej39);
        else
            Check.Bytes(LocalDungeonPackets.DeathRejected(402), rej39);

        await SendAsync(15, new byte[4], seq++);
        var rej15 = sent.Single(p => p is { Class: 1, Opcode: 15 }).Body;
        if (client110Bridge)
            Check.Bytes(Client110DungeonPackets.SelectRejected(4), rej15);
        else
            Check.Bytes(LocalEntryPackets.Failure(4), rej15);
    }

    // -------------------------------------------------------------------------
    // Case 4: Black Purgatory (Channel 73) 110CN Full Flow & 100-cap Regression
    // -------------------------------------------------------------------------

    private static async Task BlackPurgatoryChannel73BridgeMoveReviveRetreatAndReward()
    {
        // Verify N2003 (5B), N2004 (dual pair lists) & N2005 (APC list) byte-exact parity (identical between 100-cap and 110CN).
        byte[] n2003 = LocalBlackPurgatoryPackets.MonsterBreakin([1, 0, 1, 0, 1]);
        Check.Equal(LocalBlackPurgatoryPackets.MonsterBreakinBytes, n2003.Length);
        Check.Bytes([1, 0, 1, 0, 1], LocalBlackPurgatoryPackets.ReadMonsterBreakin(n2003));

        byte[] n2004 = LocalBlackPurgatoryPackets.ApcEnter([new(10, 1)], [new(20, 2), new(30, 3)]);
        var parsed2004 = LocalBlackPurgatoryPackets.ReadApcEnter(n2004);
        Check.Equal(1, parsed2004.FirstRawEntries.Count);
        Check.Equal(2, parsed2004.SecondRawEntries.Count);

        byte[] n2005 = LocalBlackPurgatoryPackets.ObtainApc(new(7, 1, [new(1, 7, 1, 3)]));
        var parsed2005 = LocalBlackPurgatoryPackets.ReadObtainApc(n2005);
        Check.Equal(7, parsed2005.ActiveApcIndexRaw);
        Check.Equal(1, parsed2005.Entries.Count);

        await RunBlackPurgatoryFlowAsync(client110Bridge: true);
        await RunBlackPurgatoryFlowAsync(client110Bridge: false);
    }

    private static async Task RunBlackPurgatoryFlowAsync(bool client110Bridge)
    {
        var now = new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.FromHours(8));
        await using var root = await LocalPartyDungeonCoordinatorTests.Fixture.Create(1, 73);
        var player = root.Players[0];
        await BlackExileHostTests.WirePlayer(player, root.Store);

        var character = player.Account.Selected! with
        {
            Gameplay = player.Account.Selected!.Gameplay with
            {
                Progression = player.Account.Selected.Gameplay.Progression with
                {
                    Fatigue = 60,
                    FatigueDay = LocalProgressionRules.DayKey(now)
                },
                Quests = player.Account.Selected.Gameplay.Quests with
                {
                    Cleared = player.Account.Selected.Gameplay.Quests.Cleared.SetItem(12392, 1)
                }
            }
        };
        var account = player.Account with { Phase = LocalEntryPhase.Selected, Selected = character, Characters = [character] };
        var wornWeapon = MakeWornWeapon(12);
        var beforeAssets = root.Store.Accounts[account.Account].Assets;
        var assets = LocalItemRules.WithItems(beforeAssets with { Gold = 3000, Coin = 10 }, [wornWeapon]) with { Revision = beforeAssets.Revision + 1 };
        account = LocalAssetsRules.ProposedGameplayAccount(account, beforeAssets, character, assets);
        LocalAssetsRules.Validate(assets, account);
        root.Store.Accounts[account.Account] = new(account, assets);
        await player.Publish(account, assets,
            new LocalChannelState(LocalChannelKind.SpecialLobby, true, new(85, 2, 350, 220, 5)) { SpecialChannelId = 73, SelectionGeneration = 1 });

        var partySet = await root.World.SetAsync(root.Leader, LocalPartyPreferences.Default with
        {
            SemiRaidType = 8,
            SemiRaidMode = 2,
            Difficulty = 5,
            Capacity = 1
        });
        Check.True(partySet.Accepted, partySet.Reason ?? "Black Purgatory party rejected");

        var bpStore = new MemoryBlackStore(root.Store);
        var bpCatalog = new BlackPurgatoryEntryTests.MemoryCatalog(mode: 2);
        var bpRewards = new MemoryBlackRewards();
        var bpCoordinator = new LocalBlackPurgatoryCoordinator(
            root.World, root.Store, root.Store, bpStore, bpCatalog,
            eventPlannerFactory: capture => new LocalDungeonCombatExecutor(
                capture,
                new BlackExileHostTests.Quests(),
                new TestProgression(),
                new TestExperience(),
                new LocalDungeonExecutor(root.Store, new LocalPartyDungeonCoordinatorTests.Towns(),
                    new LocalPartyDungeonCoordinatorTests.DungeonCatalog(),
                    new LocalRevivalExecutor(capture, new FoundationExecutor()), capture),
                true,
                timeProvider: root.Clock),
            timeProvider: root.Clock,
            clock: () => now,
            rewardCatalog: bpRewards);

        var exCatalog = ExileResourceTests.Catalog();
        var exCoordinator = new LocalExileCoordinator(root.World, root.Store, root.Store,
            new ExileCoordinatorTests.AtomicStore(root.Store), exCatalog, _ => throw new NotSupportedException());
        var module = new LocalBlackExileModule(root.World, exCoordinator, bpCoordinator, exCatalog, bpCatalog,
            new BlackExileHostTests.Quests(), root.Store, root.Clock);

        var sent = new List<WirePacket>();
        var context = new RouteContext(
            player.Session,
            (raw, _) =>
            {
                sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = 73,
            Client110Bridge = client110Bridge,
            NativeChannelInformation = true,
            NativePartyNotices = true
        };

        async Task<RouteResult?> SendAsync(ushort opcode, byte[] body, ushort seq)
        {
            sent.Clear();
            var packet = PacketCodec.Decode(
                PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, opcode, seq, body),
                TransportKind.Game,
                PacketDirection.ClientToServer);
            return await module.HandleAsync(packet, context, CancellationToken.None);
        }

        ushort seq = 100;

        // 1) C1851 start -> ACK1851 [1] + 39B N2002 (phase=1).
        await SendAsync(1851, [], seq++);
        Check.Bytes([1], sent.Single(p => p is { Class: 1, Opcode: 1851 }).Body);
        var stateArm = sent.Single(p => p is { Class: 0, Opcode: 2002 }).Body;
        Check.Equal(LocalBlackPurgatoryPackets.StateBytes, stateArm.Length);
        Check.Equal((byte)1, stateArm[0]);

        // 2) Advance 5s countdown -> TickAsync admits into room (0,0):
        //    44B N27 + Mode0/Mode1 + 188B N14(list=3) + 41B N28 + 110CN N29 + 11B N36 + 39B N2002(phase=2).
        sent.Clear();
        root.Clock.Advance(TimeSpan.FromSeconds(5));
        await module.TickAsync(context, CancellationToken.None);
        Check.Equal(client110Bridge ? 44 : 47, sent.Single(p => p is { Class: 0, Opcode: 27 }).Body.Length);
        Check.Equal(client110Bridge ? 41 : 36, sent.Single(p => p is { Class: 0, Opcode: 28 }).Body.Length);
        Check.Equal(client110Bridge ? 11 : 10, sent.Single(p => p is { Class: 0, Opcode: 36 }).Body.Length);
        var stateRun = sent.Single(p => p is { Class: 0, Opcode: 2002 }).Body;
        Check.Equal(LocalBlackPurgatoryPackets.StateBytes, stateRun.Length);
        Check.Equal((byte)2, stateRun[0]);

        if (client110Bridge)
        {
            int mode1Idx = sent.FindIndex(p => p is { Class: 0, Opcode: 2 } && p.Body[0] == 1);
            int wornN14Idx = sent.FindIndex(p => p is { Class: 0, Opcode: 14 } && p.Body[0] == 3);
            int n28Idx = sent.FindIndex(p => p is { Class: 0, Opcode: 28 });
            Check.True(mode1Idx >= 0 && wornN14Idx > mode1Idx && wornN14Idx < n28Idx,
                "110CN Black Purgatory admission must emit 188B N14(list=3) after Mode1 and before N28");
            Client110M2Tests.AssertOrdinaryWornRestore(sent[wornN14Idx].Body);
            Assert110N29CreateRoom(sent.Single(p => p is { Class: 0, Opcode: 29 }).Body, expectedMonsters: 1);
        }

        // 3) C37 load start room.
        await SendAsync(37, new byte[8], seq++);
        Check.Bytes([1], sent.Single(p => p is { Class: 1, Opcode: 37 }).Body);

        // 4) Player death C40 (4B under 110CN, 6B under 100-cap) -> 4B N32 (alive=0);
        //    Revive C41 -> 3B ACK41 (4B in 100-cap) + 4B N32 (alive=1) + 191B N14 coin update (coin=9).
        byte[] death40 = client110Bridge
            ? new PacketWriter(4).U16(10).U16(20).Bytes()
            : new PacketWriter(6).U16(10).U16(20).U16(root.Leader.Character).Bytes();
        await SendAsync(40, death40, seq++);
        Check.Bytes(LocalRevivalPackets.State(root.Leader.Character, false), sent.Single(p => p is { Class: 0, Opcode: 32 }).Body);

        await SendAsync(41, new PacketWriter(2).U16(root.Leader.Character).Bytes(), seq++);
        var ack41 = sent.Single(p => p is { Class: 1, Opcode: 41 }).Body;
        var n14Coin = sent.Single(p => p is { Class: 0, Opcode: 14 }).Body;
        Check.Bytes(LocalRevivalPackets.State(root.Leader.Character, true), sent.Single(p => p is { Class: 0, Opcode: 32 }).Body);
        if (client110Bridge)
        {
            Check.Bytes(Client110DungeonPackets.ReviveAccepted(root.Leader.Character), ack41);
            Check.Equal(3, ack41.Length);
            Check.Bytes(Client110DungeonPackets.ReviveCoinUpdate(9u), n14Coin);
            Check.Equal(Client110DungeonPackets.ReviveCoinUpdateBytes, n14Coin.Length);
        }
        else
        {
            Check.Bytes(LocalRevivalPackets.Accepted(root.Leader.Character), ack41);
            Check.Bytes(LocalRevivalPackets.Coin(9u), n14Coin);
        }

        // 5) Kill room (0,0) monster with C39 (84B under 110CN, 88B under 100-cap) -> 9B vs 8B N38.
        var startRun = bpCoordinator.For(root.Leader)!.Run;
        ushort room0Actor = LocalDungeonNavigation.ActorBase(startRun);
        await SendAsync(39, BuildMonsterDeathBody(room0Actor, root.Leader.Character, client110Bridge), seq++);
        Check.Equal(client110Bridge ? Client110DungeonPackets.EmptyDropBytes : 8, sent.Single(p => p is { Class: 0, Opcode: 38 }).Body.Length);

        // 6) C72 retreat -> ACK72 [1,1,2] + 16B N23 / 19B N24 (13B / 12B under 100-cap);
        //    ConfirmRecovery -> C16 resume -> C37 restores dead room0Actor with 9B vs 8B N38.
        await SendAsync(72, [1, 2, 1], seq++);
        Check.Bytes([1, 1, 2], sent.Single(p => p is { Class: 1, Opcode: 72 }).Body);
        Check.Equal(client110Bridge ? 16 : 13, sent.Single(p => p is { Class: 0, Opcode: 23 }).Body.Length);
        Check.Equal(client110Bridge ? 19 : 12, sent.Single(p => p is { Class: 0, Opcode: 24 }).Body.Length);

        await BlackExileHostTests.ConfirmRecovery(player, root.Store);

        await SendAsync(16, BlackExileHostTests.Entry(bpCatalog.Mode.DungeonId, 2), seq++);
        Check.Equal(client110Bridge ? 44 : 47, sent.Single(p => p is { Class: 0, Opcode: 27 }).Body.Length);
        Check.Equal(client110Bridge ? 1 : 4, sent.Single(p => p is { Class: 1, Opcode: 16 }).Body.Length);
        Check.Equal(client110Bridge ? 41 : 36, sent.Single(p => p is { Class: 0, Opcode: 28 }).Body.Length);

        await SendAsync(37, new byte[8], seq++);
        Check.Bytes([1], sent.Single(p => p is { Class: 1, Opcode: 37 }).Body);
        var restoredN38 = sent.Single(p => p is { Class: 0, Opcode: 38 }).Body;
        if (client110Bridge)
            Check.Bytes(Client110DungeonPackets.DropsN38(room0Actor), restoredN38);
        else
            Check.Bytes(LocalDungeonPackets.DeathNotice(room0Actor), restoredN38);

        // 7) Move to boss room (1,0) via C45 (118B under 110CN, 100B under 100-cap) -> ACK45 [1] + N29 + N36.
        byte[] move45 = new byte[client110Bridge ? Client110DungeonPackets.MoveRoomRequestBytes : 100];
        move45[0] = 1;
        move45[1] = 0;
        if (client110Bridge)
            Client110DungeonPackets.DefaultRoomExtension.CopyTo(move45.AsSpan(100, Client110DungeonPackets.RoomExtensionBytes));
        await SendAsync(45, move45, seq++);
        Check.Bytes([1], sent.Single(p => p is { Class: 1, Opcode: 45 }).Body);
        Check.Equal(client110Bridge ? 11 : 10, sent.Single(p => p is { Class: 0, Opcode: 36 }).Body.Length);
        if (client110Bridge)
            Assert110N29CreateRoom(sent.Single(p => p is { Class: 0, Opcode: 29 }).Body, expectedMonsters: 1);

        // 8) C37 load boss room + C39 kill boss -> Cleared.
        await SendAsync(37, new byte[8], seq++);
        var bossRun = bpCoordinator.For(root.Leader)!.Run;
        ushort bossActor = LocalDungeonNavigation.ActorBase(bossRun);
        await SendAsync(39, BuildMonsterDeathBody(bossActor, root.Leader.Character, client110Bridge), seq++);
        Check.Equal(LocalBlackPurgatoryPhase.Cleared, bpCoordinator.For(root.Leader)!.Phase);
        Check.Equal(client110Bridge ? Client110DungeonPackets.EmptyDropBytes : 8, sent.Single(p => p is { Class: 0, Opcode: 38 }).Body.Length);

        // 9) C117 (39B) boss confirmation -> N115 [1, 1, bossLo, bossHi].
        byte[] confirm117 = new byte[Client110DungeonPackets.BossConfirmationRequestBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(confirm117.AsSpan(0, 2), root.Leader.Character);
        BinaryPrimitives.WriteUInt16LittleEndian(confirm117.AsSpan(2, 2), bossActor);
        await SendAsync(117, confirm117, seq++);
        Check.Bytes(LocalDungeonSettlementPackets.BossConfirmed(bossActor), sent.Single(p => p is { Class: 0, Opcode: 115 }).Body);

        // 10) C1645 movie completion claims rewards and sends 188B N14/N13 + N1661 (+4B under 110CN) + 39B N2002(phase=3).
        await SendAsync(1645, [1], seq++);
        Check.Equal(1, bpRewards.Draws);
        var stateCleared = sent.Single(p => p is { Class: 0, Opcode: 2002 }).Body;
        Check.Equal(LocalBlackPurgatoryPackets.StateBytes, stateCleared.Length);
        Check.Equal((byte)3, stateCleared[0]);

        var n1661 = sent.Single(p => p is { Class: 0, Opcode: 1661 }).Body;
        if (client110Bridge)
        {
            Check.Equal(24, n1661.Length);
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n1661.AsSpan(4, 4)));
            Check.Equal((byte)1, n1661[8]);
            Check.Equal(500u, BinaryPrimitives.ReadUInt32LittleEndian(n1661.AsSpan(12, 4)));
            Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n1661.AsSpan(16, 4)));

            var n14Bag = sent.Single(p => p is { Class: 0, Opcode: 14 } && p.Body[0] == 0).Body;
            Assert110BagUpdateN14(n14Bag, expectedTemplateId: 500u, expectedCount: 1u);
            var n13Bag = sent.Single(p => p is { Class: 0, Opcode: 13 } && p.Body[0] == 0).Body;
            Check.Equal(0, (n13Bag.Length - 5) % Client110AssetsPackets.ItemRowBytes);
        }
        else
        {
            Check.Equal(20, n1661.Length);
            Check.Equal((byte)1, n1661[4]);
            Check.Equal(500u, BinaryPrimitives.ReadUInt32LittleEndian(n1661.AsSpan(8, 4)));
            Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n1661.AsSpan(12, 4)));
        }
    }

    // -------------------------------------------------------------------------
    // Helpers & In-Memory Doubles
    // -------------------------------------------------------------------------

    private static byte[] BuildOculusC12_110(ushort semiRaidMode, byte capacity, int variant)
    {
        var w = new PacketWriter()
            .U8(8)                    // kind
            .U8(0)                    // titleStyle = 0
            .Block([65, 66, 67])      // "ABC" (4B len + 3B)
            .U8(capacity)             // capacity
            .U32(0)                   // dungeon
            .U8(5)                    // difficulty
            .U16(0)                   // detailRaw6
            .U8(0)                    // detailRaw8
            .U8(6)                    // semiRaidType = 6 (Oculus)
            .U16(semiRaidMode);       // semiRaidMode (0 / 2 / 6)

        if (variant == 1) w.U8(7);
        else if (variant == 2) w.Raw(new byte[Client110PartyPackets.SlotRoleConfigBytes]);
        else if (variant != 3) throw new ArgumentOutOfRangeException(nameof(variant));

        return w.U32(0xFFFF_FFFFu).Bytes();
    }

    private static byte[] BuildOculusC12Legacy(ushort semiRaidMode, byte capacity)
        => new PacketWriter()
            .U8(8).U8(0).Block([65, 66, 67])
            .U8(capacity).U32(0).U8(5).U16(0).U8(0)
            .U8(6).U16(semiRaidMode).U8(7)
            .Bytes();

    private static byte[] BuildMonsterDeathBody(ushort actor, ushort owner, bool client110Bridge)
    {
        // 110CN C39: 70 + 14*1 = 84B (no 4B trailer); 100-cap C39: 74 + 14*1 = 88B.
        byte[] body = new byte[client110Bridge ? 84 : 88];
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0, 4), actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4, 2), owner);
        body[30] = 1;
        return body;
    }

    private static LocalItemAsset MakeWornWeapon(ushort slot = 12) => new(
        Guid.NewGuid(),
        new LocalItemTemplate(WornWeaponTemplateId, LocalItemKind.Weapon, 9, 64, 12, 1, 35, 1, ushort.MaxValue, HashA)
        {
            WeaponQualification = LocalWeaponQualification.None
        },
        1,
        3,
        slot,
        new LocalItemAttributes(55555, 35),
        ImmutableArray.Create(new byte[119]),
        []);

    private static void Assert110N29CreateRoom(byte[] body, int expectedMonsters)
    {
        Check.Equal(Client110DungeonPackets.RoomCreateBaseBytes + expectedMonsters * Client110DungeonPackets.RoomSpawnEntryBytes, body.Length);
        Check.Equal((byte)1, body[31]); // CreateRoom = 1
        Check.Equal((byte)expectedMonsters, body[36]);
        for (int i = 0; i < expectedMonsters; i++)
        {
            int offset = 37 + i * Client110DungeonPackets.RoomSpawnEntryBytes;
            Check.Equal((byte)0xFF, body[offset + 16]);
        }
    }

    private static void Assert110BagUpdateN14(byte[] body, uint expectedTemplateId, uint expectedCount)
    {
        Check.Equal((byte)0, body[0]);
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1, 2));
        Check.True(count >= 3, "110CN reward N14(list=0) must include gold, coin and granted item row");
        Check.Equal(3 + count * Client110AssetsPackets.ItemRowBytes, body.Length);
        bool found = false;
        for (int i = 0; i < count; i++)
        {
            var row = body.AsSpan(3 + i * Client110AssetsPackets.ItemRowBytes, Client110AssetsPackets.ItemRowBytes);
            ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(row[0..2]);
            uint itemId = BinaryPrimitives.ReadUInt32LittleEndian(row[2..6]);
            uint qty = BinaryPrimitives.ReadUInt32LittleEndian(row[6..10]);
            if (slot >= 3 && itemId == expectedTemplateId)
            {
                Check.Equal(expectedCount, qty);
                found = true;
            }
        }
        Check.True(found, $"110CN reward N14(list=0) did not contain template {expectedTemplateId}");
    }

    private sealed class EmptyBlackStore : ILocalBlackPurgatoryStore
    {
        public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareBlackPurgatoryAsync(
            ImmutableArray<LocalBlackPurgatoryMemberCommit> members, CancellationToken token)
            => throw new NotSupportedException();
    }

    private sealed class MemoryBlackStore(LocalPartyDungeonCoordinatorTests.MemoryStore source) : ILocalBlackPurgatoryStore
    {
        public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareBlackPurgatoryAsync(
            ImmutableArray<LocalBlackPurgatoryMemberCommit> members, CancellationToken token)
        {
            foreach (var member in members) LocalBlackPurgatoryStorageRules.Validate(member);
            var proposed = members.Select(member =>
            {
                var assets = LocalItemRules.WithItems(member.Assets, LocalItemRules.All(member.Assets)
                    .Select(item => item.InstanceId == Guid.Empty ? item with { InstanceId = Guid.NewGuid() } : item));
                var grants = LocalAssetMutations.Granted(member.Before, assets);
                assets = LocalReceiptChanges.MapNewReceipts(member.Before, assets, receipt => receipt with
                {
                    Revision = member.Before.Revision + 1,
                    Grants = LocalReceiptChanges.MaterializedGrants(receipt, assets, grants)
                }) with { Revision = member.Before.Revision + 1 };
                return new LocalPartyDungeonMemberResult(
                    LocalAssetsRules.ProposedGameplayAccount(member.Expected, member.Before, member.Character, assets),
                    assets);
            }).ToImmutableArray();
            return ValueTask.FromResult<IPreparedLocalPartyDungeonWrite>(new Write(source, proposed));
        }

        private sealed class Write(LocalPartyDungeonCoordinatorTests.MemoryStore source, ImmutableArray<LocalPartyDungeonMemberResult> members)
            : IPreparedLocalPartyDungeonWrite
        {
            public ImmutableArray<LocalPartyDungeonMemberResult> ProposedMembers => members;
            public void Commit()
            {
                foreach (var member in members) source.Accounts[member.Account.Account] = member;
            }
            public void Dispose() { }
        }
    }

    private sealed class MemoryBlackRewards : ILocalBlackExileRewardCatalog
    {
        public int Draws { get; private set; }
        public ImmutableArray<LocalBlackExileRewardPrepared> Prepared => [];
        public LocalBlackExileRewardPrepared? Get(uint id) => null;
        public LocalBlackExileRewardPlan Plan(LocalDungeonDefinition dungeon, int stage, Func<uint, uint> random, DateTimeOffset now)
            => Plan(dungeon.Id, stage, random, now);
        public LocalBlackExileRewardPlan Plan(uint id, int stage, Func<uint, uint> random, DateTimeOffset now)
        {
            Draws++;
            var item = new LocalItemTemplate(500u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 9999, 0, 1, ushort.MaxValue, HashA)
            {
                PvfGiftItem = true,
                WeaponQualification = LocalWeaponQualification.None
            };
            var grant = new LocalAssetGrant(item, 1, new(0, 0), new byte[119].ToImmutableArray(), []);
            var round = new LocalBlackExileRewardRound(0, 100, [grant], []) { SourceColumns = [100, 0, -1, 2, stage, 10000, 0, 1] };
            return new(LocalBlackExileRewardRules.Policy, HashA, id, 100000521u, 1, 1, stage, 1, [round]) { Difficulty = 2 };
        }
    }

    private sealed class TestProgression : ILocalProgressionCatalog
    {
        public long ThresholdForNext(byte level) => long.MaxValue;
        public ushort SkillPointsAtLevel(byte level) => 0;
        public LocalCharacterStats Growth(byte job, byte level, byte growType, LocalCharacterStats saved) => saved;
    }

    private sealed class TestExperience : ILocalDungeonExperienceCatalog
    {
        public string Hash => new('B', 64);
        public uint Reward(uint monsterLevel, uint playerLevel, uint type, decimal multiplier) => 0;
    }
}
