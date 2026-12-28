using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

public static class Client110RouteArchitectureTests
{
    private static readonly string SampleHash = new('B', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN GameplayRoutes with raidLobbies=true and client110Bridge=true builds RouteRegistry with zero duplicate routes",
            BridgeRoutesWithRaidLobbiesHaveZeroDuplicateKeys);
        yield return ("110CN N705 encodes level, profession, advancement and awakening", ServerCharacterListWire);
        yield return ("110CN C6 consumes the counted confirmation and emits native ACK6 bodies", CharacterDeletionWire);
        yield return ("110CN C857 projects the committed slot flags, native ACK, and 188-byte inventory rows",
            SkinUnlockProjectsCommitted110State);
        yield return ("110CN C120/C143 entry sync pipeline preserves exact 7-layer post-entry frame order and projection gate boundary",
            EntrySyncPipelinePreservesExactSevenLayerOrder);
        yield return ("110CN C507 action=245 Battle Pass exp item emits ACK507 + 188B N14 + N1850/419B N1851/25B N1852",
            FestivalC507Action245RestoresBattlePassNotices);
    }

    private static async Task BridgeRoutesWithRaidLobbiesHaveZeroDuplicateKeys()
    {
        var store = new MinimalEntryStore();
        byte[] script = Encoding.ASCII.GetBytes("[server]\n0\n19 `#ch.19` 22 `local` 0 0 0 0 0 0 0 0 0 0 0 ``\n[/server]\n");
        using var entry = new LocalEntryModule(store, script, () => 28019);
        var players = new LocalPlayerConnections(16);
        await using var recruiting = new LocalRaidRecruiting(new EmptyRaidLobbyCatalog(), new EmptyRaidParticipants(), 16);
        await using var delivery = new LocalRaidRecruitDelivery(players, recruiting, new NoopLifecycle());
        var rewards = new LocalRaidRewardsModule(delivery);
        var quests = new EmptyQuestCatalog();
        using var resources = new PvfResourceProvider("unused-aura-catalog.pvf");
        var provider = new BridgeServiceProvider(entry, quests, delivery, rewards, new LocalAuraSkinCatalog(resources));

        var routes = GameplayRoutes.Create(provider, delegatedCombat: true, raidLobbies: true, client110Bridge: true).ToArray();
        var registry = new RouteRegistry(routes);
        var keys = routes.Select(r => r.Key).ToHashSet();

        Check.Equal(routes.Length, keys.Count);

        // Verify previously conflicting shared raid opcodes (650..825), Bakal exclusives, C2, C2115, and unified C507/C510/C160
        foreach (ushort op in new ushort[] { 2, 6, 120, 143, 160, 507, 510, 650, 652, 654, 656, 657, 658, 659, 660, 661, 662, 781, 825, 1634, 1709, 1901, 1981, 1982, 2069, 2070, 2071, 2073, 2088, 2115, 2120 })
        {
            var key = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, op);
            Check.True(registry.TryGet(key, out _), $"Expected route 1/{op} to be registered cleanly");
        }
        Check.True(registry.TryGet(RouteTableBuilder.GameKey(857), out var skin), "110CN C857 has no handler");
        await using var session = new GameSession(4, new NoopExecutor());
        var replies = new List<WirePacket>();
        var context = new RouteContext(session, (raw, _) =>
        {
            replies.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        // A shared event handler must still dispatch 4163 before the generic 680/681 paths.
        foreach (ushort opcode in new ushort[] { 680, 681 })
        {
            Check.True(registry.TryGet(RouteTableBuilder.GameKey(opcode), out var handler));
            var request = new PacketWriter(8).I32(Client110DumplingHouseState.EventId).I32(1).Bytes();
            var result = await handler.HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer,
                1, opcode, 10, false, request, []), context, CancellationToken.None);
            Check.Equal("Client110DumplingHouseRejected", result.Outcome);
            var reply = replies.Single();
            Check.Equal(((byte)1, opcode, (ushort)10), (reply.Class, reply.Opcode, reply.Sequence));
            Check.Equal(opcode == 680 ? 7 : 47, reply.Body.Length);
            Check.Equal((byte)0, reply.Body[0]);
            replies.Clear();
        }
        // C1723 used to be listed as missing in the protocol index despite
        // reaching the adventure challenge owner through the 110CN entry route.
        Check.True(registry.TryGet(RouteTableBuilder.GameKey(LocalAdventurePackets.SelectChallenge), out var selectChallenge));
        var badChallenge = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1,
            LocalAdventurePackets.SelectChallenge, 11, false, [0, 0], []);
        var challengeResult = await selectChallenge.HandleAsync(badChallenge, context, CancellationToken.None);
        Check.Equal("LocalAdventureInvalidRequest", challengeResult.Outcome);
        var challengeReply = replies.Single();
        Check.Equal(((byte)1, LocalAdventurePackets.SelectChallenge, (ushort)11),
            (challengeReply.Class, challengeReply.Opcode, challengeReply.Sequence));
        Check.Equal("000300", Convert.ToHexString(challengeReply.Body));

        // Both systems must survive the complete bridge route assembly. Malformed
        // requests must reach their handlers and receive a native failure ACK.
        foreach (ushort opcode in new ushort[] { 1981, 1982 })
        {
            Check.True(registry.TryGet(RouteTableBuilder.GameKey(opcode), out var missions));
            replies.Clear();
            await missions.HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer,
                1, opcode, 12, false, [0xff], []), context, CancellationToken.None);
            var rejected = replies.Single();
            Check.Equal(((byte)1, opcode, (ushort)12), (rejected.Class, rejected.Opcode, rejected.Sequence));
            Check.Equal(3, rejected.Body.Length);
            Check.Equal((byte)0, rejected.Body[0]);
        }
        foreach (ushort target in new ushort[] { 33, 11 })
        {
            replies.Clear();
            var request = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 857, 7, false,
                new byte[] { 0xff, 0xff, (byte)target, 0 }, []);
            var result = await skin.HandleAsync(request, context, CancellationToken.None);
            Check.Equal("LocalAuraSkinRejected", result.Outcome);
            var ack = replies.Single();
            Check.Equal(((byte)1, (ushort)857, (ushort)7), (ack.Class, ack.Opcode, ack.Sequence));
            Check.Equal($"000100{target:X2}00", Convert.ToHexString(ack.Body));
        }
    }

    private static Task ServerCharacterListWire()
    {
        byte[] request = Client110PacketCodec.TrimKnownC2SPadding(1, 781, [1, 0, 0, 0, 0, 0, 0, 0]);
        Check.Equal((byte)1, Client110EntryPackets.ReadServerCharacterListRequest(request));
        Check.Throws<ProtocolException>(() => Client110EntryPackets.ReadServerCharacterListRequest([1, 2]));
        Check.Equal("010104000000D1A9C9BD006E001005030000", Convert.ToHexString(
            Client110EntryPackets.ServerCharacterList(1, [new("雪山", 110, 16, 0x35)])));
        Check.Equal("0200", Convert.ToHexString(Client110EntryPackets.ServerCharacterList(2, [])));
        return Task.CompletedTask;
    }

    private static Task CharacterDeletionWire()
    {
        byte[] padded = Convert.FromHexString("030004000000D1A9C9BD000000000000");
        byte[] logical = Client110PacketCodec.TrimKnownC2SPadding(1, 6, padded);
        Check.Equal(10, logical.Length);
        Check.Equal(((ushort)3, "雪山"), Client110EntryPackets.ReadDeleteRequest(logical));
        Check.Equal("01000300", Convert.ToHexString(Client110EntryPackets.DeleteAccepted(3)));
        Check.Equal("000200", Convert.ToHexString(Client110EntryPackets.Failure(2)));

        padded[^1] = 1;
        Check.Equal(padded.Length, Client110PacketCodec.TrimKnownC2SPadding(1, 6, padded).Length);
        Check.Throws<ProtocolException>(() => Client110EntryPackets.ReadDeleteRequest(padded));
        Check.Throws<ProtocolException>(() => Client110EntryPackets.ReadDeleteRequest(logical.AsSpan(0, 9)));
        return Task.CompletedTask;
    }

    private static async Task SkinUnlockProjectsCommitted110State()
    {
        // Exercise the bridge projection at the committed-outcome boundary.
        var handler = LocalAuraSkinModule.Routes(() => { }).Single().Value;
        foreach (ushort target in new ushort[] { 11, 33 })
        {
            await using var session = new GameSession(4, new CommittedSkinUnlockExecutor());
            var character = MakeCharacter(id: 101, town: 1, area: 1, initialized: true);
            var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, session.Id, 1,
                LocalEntryPhase.TownReady, [character], character);
            var assets = MakeEmptyAssets(session.Id, character.Id, account);
            await session.SubmitAsync(new SeedStateCommand([account, assets]));
            var replies = new List<WirePacket>();
            var context = new RouteContext(session, (raw, _) =>
            {
                replies.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true, ChannelId = 19 };
            var request = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 857, 8, false,
                new byte[] { 121, 0, (byte)target, 0 }, []);

            var result = await handler.HandleAsync(request, context, CancellationToken.None);

            Check.Equal("LocalAuraSkinUsed", result.Outcome);
            Check.Equal(((byte)0, (ushort)2, (byte)1), (replies[0].Class, replies[0].Opcode, replies[0].Body[0]));
            const int maskOffset = 5 + 61 + 2 + 8 + 4 + LocalEntryPackets.StatsBytes;
            Check.Equal(target == 33 ? 32 : 8, replies[0].Body[maskOffset] & (8 | 32));
            Check.Equal(((byte)1, (ushort)857), (replies[1].Class, replies[1].Opcode));
            Check.Equal($"01{target:X2}00", Convert.ToHexString(replies[1].Body));
            Check.Equal(((byte)0, (ushort)13, 5 + 2 * 188),
                (replies[2].Class, replies[2].Opcode, replies[2].Body.Length));
            var petWorn = replies.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 3
                && p.Body.Length == 3 + (target == 33 ? 2 : 1) * 188);
            Check.Equal((byte)(target == 33 ? 2 : 1), petWorn.Body[1]);
            Check.Equal(((byte)0, (ushort)2, (byte)0), (replies[^1].Class, replies[^1].Opcode, replies[^1].Body[0]));
        }
    }

    private static async Task EntrySyncPipelinePreservesExactSevenLayerOrder()
    {
        var quests = new EmptyQuestCatalog();
        var battlePass = MakeBattlePassDefinition();
        var sent = new List<WirePacket>();

        var executor = new EntryPipelineExecutor();
        await using var session = new GameSession(32, new LocalMailboxPresentationExecutor(executor));
        await using var peerSession = new GameSession(32, new NoopExecutor());

        var selfChar = MakeCharacter(id: 101, town: 1, area: 1, initialized: true);
        var peerChar = MakeCharacter(id: 202, town: 1, area: 1, initialized: true);

        var beforeAccount = new LocalAccountSnapshot(
            LocalAccountSnapshot.LocalAccount, session.Id, 1, LocalEntryPhase.Selected, [selfChar], selfChar);
        var readyAccount = beforeAccount with
        {
            Phase = LocalEntryPhase.TownReady,
            Cera = 5000,
            Mileage = new LocalMileageWallet(120, 80, 20)
        };
        var peerAccount = new LocalAccountSnapshot(
            "peer_acc", peerSession.Id, 1, LocalEntryPhase.TownReady, [peerChar], peerChar);

        var initialAssets = MakeEmptyAssets(session.Id, selfChar.Id, readyAccount);
        await session.SubmitAsync(new SeedStateCommand([beforeAccount, initialAssets]));
        await peerSession.SubmitAsync(new SeedStateCommand([peerAccount]));

        executor.OnTownReady = () => readyAccount;
        executor.Assets = initialAssets;

        var entryCore = new DelegateHandler(async (_, ctx, tok) =>
        {
            await ctx.Session.SubmitAsync(new SeedStateCommand([readyAccount, initialAssets]), tok);
            return new RouteResult("LocalEntryTownReady");
        });

        var mallParts = Client110MallGiftModule.CreateBridgeParts(
            commerce: null,
            battlePass: () => battlePass,
            fate: null,
            fateRewards: null,
            clock: static () => new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero));
        var festivalProjector = Client110FestivalItemsModule.CreateEntryProjector(
            Client110FestivalCatalog.Empty,
            collectBoxes: null,
            clock: static () => new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero));
        var bakalCoordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(new Client110BakalRaidOptions());

        var builder = new RouteTableBuilder();
        builder.AddUnique(RouteTableBuilder.GameKey(120), entryCore, "LocalEntry");
        builder.AddUnique(RouteTableBuilder.GameKey(143), entryCore, "LocalEntry");
        Client110EntrySyncPipeline.Apply(builder, quests, commerce: null, mallParts.EntryProjector, festivalProjector, bakalCoordinator);

        var registry = new RouteRegistry(builder.Build());
        Check.True(registry.TryGet(RouteTableBuilder.GameKey(120), out var c120), "C120 route missing");

        var peerContext = new RouteContext(
            peerSession,
            (_, _) => ValueTask.CompletedTask,
            (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true,
            ChannelId = 19,
            TrySendBatch = (_, _) => true
        };
        var selfContext = new RouteContext(
            session,
            (raw, _) =>
            {
                sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true,
            ChannelId = 19,
            OnlinePeers = () => [peerContext]
        };

        var packet = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 120, 7, false, [], []);
        var result = await c120.HandleAsync(packet, selfContext, CancellationToken.None);
        Check.Equal("LocalEntryTownReady", result.Outcome);

        int idxBag = sent.FindIndex(p => p.Class == 0 && p.Opcode == Client110EntryPackets.CargoNoticeOpcode && p.Body.Length > 0 && p.Body[0] == 0);
        int idxActiveQuests = sent.FindIndex(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ActiveQuestsOpcode);
        int idxCera = sent.FindIndex(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.CeraWalletNoticeOpcode);
        int idxUsage = sent.FindIndex(p => p.Class == 0 && p.Opcode == 528);
        int idxEvent108 = sent.FindIndex(p => p.Class == 0 && p.Opcode == Client110FestivalItemsPackets.EventVisibilityOpcode);
        int idxSpecialReward1734 = sent.FindIndex(p => p.Class == 0 && p.Opcode == LocalDungeonSpecialRewardPackets.CountNotification);
        int idxSocialTown24 = sent.FindIndex(p => p.Class == 0 && p.Opcode == LocalEntryPackets.TownOpcode);

        Check.True(idxBag >= 0, "Stage 1 AssetsSkills N13 bag missing");
        Check.True(idxActiveQuests > idxBag, "Stage 2 QuestsCommerce N561 must follow Stage 1 AssetsSkills");
        Check.True(idxCera > idxActiveQuests, "Stage 3 MallGift N53 must follow Stage 2 QuestsCommerce");
        Check.True(idxUsage > idxCera && idxUsage < idxEvent108, "Stage 3 N528 must follow N53 and precede Stage 4 N108");
        Check.Bytes([0, 0, 0], sent[idxUsage].Body);
        Check.True(idxSpecialReward1734 > idxEvent108, "Stage 5 DungeonSpecialRewards N1734 must follow Stage 4 Festival");
        Check.True(idxSocialTown24 > idxSpecialReward1734, "Stage 7 SocialVisibility N24 must follow gated entry stages");
    }

    private static async Task FestivalC507Action245RestoresBattlePassNotices()
    {
        var battlePass = MakeBattlePassDefinition();
        var character = MakeCharacter(id: 55, town: 38, area: 1, initialized: true);
        var executor = new BattlePassExpExecutor(SampleHash, character);
        await using var session = new GameSession(16, executor);

        var account = new LocalAccountSnapshot(
            LocalAccountSnapshot.LocalAccount, session.Id, 1, LocalEntryPhase.TownReady, [character], character)
        {
            Premium = new LocalAccountPremium(0, 0)
            {
                BattlePass = new LocalBattlePassState(SampleHash, Certificate: true, Deluxe: false, Level: 5, Experience: 200, Claims: new string('0', 56))
            }
        };
        var assets = MakeEmptyAssets(session.Id, character.Id, account);
        await session.SubmitAsync(new SeedStateCommand([account, assets]));

        var routes = Client110FestivalItemsModule.Routes(
            [],
            Client110FestivalCatalog.Empty,
            collectBoxes: null,
            clock: static () => new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero),
            battlePass: () => battlePass);
        var registry = new RouteRegistry(routes);
        Check.True(registry.TryGet(RouteTableBuilder.GameKey(Client110FestivalItemsPackets.ItemActionOpcode), out var c507), "C507 handler missing");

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
            Client110Bridge = true
        };

        // Build standard 19B C507 body for action=245 (Battle Pass exp item)
        var body = new PacketWriter(19)
            .U16(9)    // slot
            .U8(0)     // list = ordinary bag
            .U32(0)    // reserved
            .U32(245)  // action = 245 (BattlePassExp)
            .U32(1)    // arg0
            .U32(0)    // arg1
            .Bytes();

        var packet = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 507, 42, false, body, body);
        var result = await c507.HandleAsync(packet, context, CancellationToken.None);

        Check.Equal("Client110BattlePassExperienceItemUsed", result.Outcome);
        Check.True(sent.Any(p => p.Class == 1 && p.Opcode == 507), "Expected ACK507");
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 14), "Expected 188B N14 slot delta");

        var n1850 = sent.Single(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.BattlePassInfoNoticeOpcode);
        var n1851 = sent.Single(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.BattlePassMissionsNoticeOpcode);
        var n1852 = sent.Single(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.BattlePassRewardsNoticeOpcode);
        Check.Equal(21, n1850.Body.Length);
        Check.Equal(419, n1851.Body.Length);
        Check.Equal(25, n1852.Body.Length);
    }

    private static LocalAssetsSnapshot MakeEmptyAssets(Guid owner, ushort characterId, LocalAccountSnapshot account)
        => new(owner, account.Epoch, characterId, Revision: 1, Weapons: [])
        {
            Cera = account.Cera,
            Mileage = account.Mileage,
            Premium = account.Premium
        };

    private static LocalBattlePassDefinition MakeBattlePassDefinition()
    {
        var exp = Enumerable.Repeat(1000, 100).ToImmutableArray();
        var missions = ImmutableDictionary.CreateBuilder<int, LocalBattlePassMissionDefinition>();
        for (int id = 2; id < 8; id++)
            missions.Add(id, new LocalBattlePassMissionDefinition(id, 1, 200, 11, $"Daily{id}", -1));
        for (int id = 101; id < 107; id++)
            missions.Add(id, new LocalBattlePassMissionDefinition(id, 3, 500, 1, $"Weekly{id}", -1));
        for (int id = 201; id < 231; id++)
            missions.Add(id, new LocalBattlePassMissionDefinition(id, 10, 1000, 2, $"Season{id}", -1));
        return new LocalBattlePassDefinition(
            SampleHash,
            490800001u,
            490800002u,
            880100u,
            ImmutableDictionary<int, ImmutableArray<LocalBattlePassReward>>.Empty,
            exp)
        {
            Schedule = LocalBattlePassSchedule.Permanent,
            Missions = missions.ToImmutable(),
            WeeklyMissionRewardLimit = 3
        };
    }

    private static LocalCharacter MakeCharacter(ushort id, ushort town, ushort area, bool initialized)
    {
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 1000, ["mp_max"] = 800, ["strength"] = 50, ["vitality"] = 40,
            ["intelligence"] = 35, ["spirit"] = 30, ["fire_resistance"] = 0, ["water_resistance"] = 0,
            ["dark_resistance"] = 0, ["light_resistance"] = 0, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var progression = new LocalProgressionState(0, 50, 0, 0, 156, 156, 20261124, 1000, 800);
        var profile = new LocalGameplayProfile(
            Skills: [new LocalLearnedSkill(1, 1, 0)],
            Progression: progression,
            Quests: new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: initialized);
        return new LocalCharacter(id, 0, $"Hero{id}", 0, 110, 1700000000, 1, stats, town, area, 400, 200, 5, 0, SampleHash)
        {
            Gameplay = profile
        };
    }

    private sealed record SeedStateCommand(ImmutableArray<IModuleState> States) : SessionCommand;

    private sealed record SeedOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Seeded";
    }

    private sealed class NoopExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => ValueTask.FromResult(command is SeedStateCommand seed
                ? new CommandEffect("Seed", new SeedOutcome(seed.States))
                : new CommandEffect("Noop"));
    }

    private sealed class CommittedSkinUnlockExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is SeedStateCommand seed)
                return ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(seed.States)));

            var request = (LocalAuraSkinCommand)command;
            var account = context.Snapshot.Get<LocalAccountSnapshot>()!;
            var assets = context.Snapshot.Get<LocalAssetsSnapshot>()!;
            var selected = account.Selected!;
            var character = selected with
            {
                Gameplay = selected.Gameplay with
                {
                    AuraSkinUnlocked = request.Target == 11,
                    PetSkinUnlocked = request.Target == 33
                }
            };
            return ValueTask.FromResult(new CommandEffect("LocalAuraSkin", new LocalAuraSkinOutcome(
                LocalAuraSkinStatus.Used, account with { Characters = [character], Selected = character }, assets)));
        }
    }

    private sealed class EntryPipelineExecutor : ICommandExecutor
    {
        public Func<LocalAccountSnapshot>? OnTownReady;
        public LocalAssetsSnapshot? Assets;

        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is SeedStateCommand seed)
                return ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(seed.States)));

            var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? OnTownReady?.Invoke()!;
            if (command is LocalAssetsReadCommand)
            {
                var assets = Assets ?? MakeEmptyAssets(account.OwnerGuid, account.Selected!.Id, account);
                return ValueTask.FromResult(new CommandEffect("AssetsRead",
                    new LocalAssetsOutcome(LocalAssetsStatus.Projected, account, assets)));
            }

            if (command is LocalDungeonSpecialRewardCountCommand)
            {
                var outcome = new LocalDungeonSpecialRewardCountOutcome(20261124, 0, 2)
                {
                    Rows = [new LocalDungeonSpecialRewardCountRow(100000002u, 0, 2)]
                };
                return ValueTask.FromResult(new CommandEffect("SpecialRewardCount", outcome));
            }

            if (command is LocalAutomaticAwakeningRecoverCommand)
            {
                return ValueTask.FromResult(new CommandEffect("Gameplay",
                    new LocalGameplayOutcome(LocalGameplayStatus.Unchanged, account, null)));
            }

            throw new NotSupportedException($"Unexpected command: {command.GetType().Name}");
        }
    }

    private sealed class BattlePassExpExecutor(string seasonHash, LocalCharacter character) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is SeedStateCommand seed)
                return ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(seed.States)));

            if (command is LocalBattlePassExperienceItemCommand expCmd)
            {
                var current = context.Snapshot.Get<LocalAccountSnapshot>()!;
                var updated = current with
                {
                    Premium = current.Premium with
                    {
                        BattlePass = new LocalBattlePassState(seasonHash, Certificate: true, Deluxe: false, Level: 6, Experience: 500, Claims: new string('0', 56))
                    }
                };
                var assets = MakeEmptyAssets(updated.OwnerGuid, character.Id, updated);
                var replay = new LocalBattlePassExperienceItemReplay("town", expCmd, 1, 1);
                var outcome = new LocalBattlePassExperienceItemOutcome(
                    LocalBattlePassExperienceItemStatus.Used, updated, assets, Apply: true, Replay: replay);
                return ValueTask.FromResult(new CommandEffect("BattlePassExp", outcome));
            }

            throw new NotSupportedException($"Unexpected command: {command.GetType().Name}");
        }
    }

    private sealed class DelegateHandler(Func<WirePacket, RouteContext, CancellationToken, ValueTask<RouteResult>> run) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => run(packet, context, token);
    }

    private sealed class BridgeServiceProvider(
        LocalEntryModule entry,
        ILocalQuestCatalog quests,
        LocalRaidRecruitDelivery raidDelivery,
        LocalRaidRewardsModule raidRewards,
        LocalAuraSkinCatalog auraSkin) : IServiceProvider
    {
        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(Client110FestivalCatalog))
                return Client110FestivalCatalog.LoadFromDirectory(Path.Combine(Program.Root, "Data", "110CN"));
            if (serviceType == typeof(IClient110DumplingHouseStore))
                return new Client110DumplingHouseHostTests.NoActivityStore();
            if (serviceType == typeof(LocalEntryModule)) return entry;
            if (serviceType == typeof(ILocalQuestCatalog)) return quests;
            if (serviceType == typeof(LocalRaidRecruitDelivery)) return raidDelivery;
            if (serviceType == typeof(LocalRaidRewardsModule)) return raidRewards;
            if (serviceType == typeof(LocalAuraSkinCatalog)) return auraSkin;
            if (serviceType == typeof(Client110MainMissionSupport))
                return new Client110MainMissionSupport(new([], [], [], [], 1, [], SampleHash));
            if (serviceType == typeof(Client110AchievementSupport))
                return new Client110AchievementSupport(new([], []));
            if (serviceType == typeof(IClient110AchievementStore)) return new UnusedAchievementStore();
            return null;
        }
    }

    private sealed class UnusedAchievementStore : IClient110AchievementStore
    {
        public Task<Client110AchievementProjection> ReadClient110AchievementsAsync(LocalAccountSnapshot account, CancellationToken token)
            => throw new InvalidOperationException("Malformed requests must not reach storage");
        public ValueTask<IPreparedCommandEffect> PrepareClient110AchievementProjectionAsync(LocalAccountSnapshot account,
            Client110AchievementProjectCommand request, CancellationToken token)
            => throw new InvalidOperationException("Malformed requests must not reach storage");
    }

    private sealed class EmptyQuestCatalog : ILocalQuestCatalog
    {
        public ImmutableArray<LocalQuestDefinition> All => [];
        public LocalQuestDefinition? Get(ushort id) => null;
        public uint ExperienceReward(LocalQuestDefinition quest, byte level) => 0;
    }

    private sealed class EmptyRaidLobbyCatalog : ILocalRaidLobbyCatalog
    {
        public ImmutableArray<LocalRaidLobbyDefinition> Lobbies => [];
        public LocalRaidLobbyDefinition? Get(byte raidType) => null;
    }

    private sealed class EmptyRaidParticipants : ILocalRaidParticipants
    {
        public bool TryGetIdentity(GameSession session, out LocalPlayerIdentity identity) { identity = null!; return false; }
        public bool TryGetIdentity(Guid sessionId, out LocalPlayerIdentity identity) { identity = null!; return false; }
        public bool IsCurrent(LocalPlayerIdentity identity) => false;
    }

    private sealed class NoopLifecycle : IConnectionLifecycle
    {
        public ValueTask OpenedAsync(TransportKind transport, RouteContext context, CancellationToken token) => ValueTask.CompletedTask;
        public ValueTask ClosedAsync(TransportKind transport, GameSession session) => ValueTask.CompletedTask;
    }

    private sealed class MinimalEntryStore : ILocalEntryStore
    {
        public Task InitializeLocalEntryAsync(CancellationToken token) => Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner, long epoch, CancellationToken token)
            => throw new NotSupportedException();
        public Task<bool> IsLocalNameAvailableAsync(LocalAccountSnapshot expected, string name, CancellationToken token)
            => Task.FromResult(true);
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner, CancellationToken token)
            => throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected, string name, LocalCharacterTemplate template, uint created, CancellationToken token)
            => throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected, LocalAccountSnapshot next, bool release, CancellationToken token)
            => throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner, CancellationToken token) => Task.CompletedTask;
    }
}
