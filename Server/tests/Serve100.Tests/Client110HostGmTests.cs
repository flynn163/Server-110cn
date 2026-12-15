using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

public static class Client110HostGmTests
{
    private const uint SampleItemId = 2600001;
    private const ushort SampleQuestId = 3145;
    private static readonly string SampleHash = new('A', 64);
    private static readonly Encoding Gb18030 = CreateGb18030();

    private static readonly LocalItemTemplate SampleMaterialTemplate = new(
        SampleItemId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash);

    private static readonly LocalQuestDefinition SampleQuest = new(
        Id: SampleQuestId,
        Kind: LocalQuestKind.MeetNpc,
        Subtype: 0,
        Data: [1],
        Hash: SampleHash,
        MinimumLevel: 1,
        MaximumLevel: 110,
        Job: -1,
        Grow: -1,
        GrowNumber: -1,
        Grade: "epic",
        Parent: 0,
        Required: [],
        Answers: [],
        Collisions: [],
        Targets: [],
        NonTargets: [],
        Children: [],
        Materials: [],
        Rewards: [],
        AwakeningAward: null);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Host GM C17 //item grants item durably, emits 188B N13 bag projection and does not broadcast to peers",
            AuthorizedGmItemEmits188BagAndDoesNotBroadcast);
        yield return ("110CN Host GM C17 rejects unauthorized accounts without preparing resources, writing assets or emitting N13/N14",
            UnauthorizedGmRejectedWithoutPersistenceOrProjection);
        yield return ("110CN Host GM C17 //quest and //questclear2 persist quest flags and emit 110CN N561 + N342",
            AuthorizedGmQuestAndQuestClearEmit110N561AndN342);
        yield return ("110CN Host GM C17 //level 110 upgrades level durably and emits N37 + N2 + 110CN skills/quests",
            AuthorizedGmLevelUpgradesDurablyAndProjects110Frames);
        yield return ("110CN Host GM C17 rejects //apc and //kill with chat feedback without emitting 0x7F42/0x7F43",
            UnsupportedGmApcAndKillRejectedSafelyWithout0x7F42);
        yield return ("110CN Host GM online rune/talisman push emits 188B N13/N14 frames while 100-cap preserves 153B frames",
            OnlineRunePushUses188BytesForClient110And153BytesForClient100);
    }

    private static Encoding CreateGb18030()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    private static byte[] C17Body(byte kind, string text)
        => new PacketWriter()
            .U8(kind)
            .U16(ushort.MaxValue)
            .U32(0)
            .Block(Gb18030.GetBytes(text))
            .Bytes();

    private static async Task AuthorizedGmItemEmits188BagAndDoesNotBroadcast()
    {
        await using var h = await GmHarness.CreateAsync(authorized: true);
        var peerFrames = new List<byte[]>();
        var peerCtx = await h.CreatePeerInSameTownAsync(peerFrames);
        h.Peers.Add(peerCtx);

        var frames = await h.SendChatAsync(kind: 2, text: $"//item {SampleItemId} 5");

        Check.True(h.PreparedItems.Contains(SampleItemId), "PrepareItem must be called before LocalGmCommand");
        Check.Equal(1, h.Store.Writes);
        Check.Equal(0, peerFrames.Count);

        // ACK17 success
        var ack17 = frames.Single(p => p.Class == 1 && p.Opcode == Client110SocialPackets.ChatOpcode);
        Check.Bytes(LocalChatPackets.Reply(true), ack17.Body);

        // 188B N13 ordinary bag refresh (2 wallets + 1 granted material = 3 * 188B + 5B header)
        var bag13 = frames.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body.Length >= 5 && p.Body[0] == 0);
        Check.Equal(5 + 3 * Client110AssetsPackets.ItemRowBytes, bag13.Body.Length);
        Check.Equal(SampleItemId, BinaryPrimitives.ReadUInt32LittleEndian(bag13.Body.AsSpan(5 + 2 * 188 + 2)));
        Check.Equal(5u, BinaryPrimitives.ReadUInt32LittleEndian(bag13.Body.AsSpan(5 + 2 * 188 + 6)));

        // Never emit 153B legacy N13/N14 rows or legacy GM feedback/APC opcodes
        Check.True(frames.All(p => p.Opcode != LocalGmPackets.ApcOpcode && p.Opcode != LocalGmPackets.FeedbackOpcode));
        Check.True(frames.Any(p => p.Class == 0 && p.Opcode == Client110SocialPackets.ChatNoticeOpcode), "Self chat feedback expected");

        // Persisted in store
        var persistedItem = h.Store.CurrentAssets.Items.Single(r => r.Template.TemplateId == SampleItemId);
        Check.Equal(5u, persistedItem.Count);
    }

    private static async Task UnauthorizedGmRejectedWithoutPersistenceOrProjection()
    {
        await using var h = await GmHarness.CreateAsync(authorized: false);

        var frames = await h.SendChatAsync(kind: 2, text: $"//item {SampleItemId} 5");

        Check.Equal(0, h.PreparedItems.Count);
        Check.Equal(0, h.Store.Writes);
        Check.True(frames.Any(p => p.Class == 1 && p.Opcode == Client110SocialPackets.ChatOpcode));
        Check.True(frames.Any(p => p.Class == 0 && p.Opcode == Client110SocialPackets.ChatNoticeOpcode));
        Check.True(frames.All(p => p.Opcode != 13 && p.Opcode != 14 && p.Opcode != Client110QuestPackets.ActiveQuestsOpcode));
    }

    private static async Task AuthorizedGmQuestAndQuestClearEmit110N561AndN342()
    {
        await using var h = await GmHarness.CreateAsync(authorized: true);

        // 1) //quest 3145 -> active quest persisted + 110CN N561 + N342
        var acceptFrames = await h.SendChatAsync(kind: 2, text: $"//quest {SampleQuestId}");
        Check.True(h.Store.Account.Selected!.Gameplay.Quests.Active.ContainsKey(SampleQuestId));
        Check.True(acceptFrames.All(p => p.Opcode != 356), "Must not emit 100-cap N356 quest packet");

        var n561Accept = acceptFrames.Single(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ActiveQuestsOpcode);
        var r561 = new PacketReader(n561Accept.Body);
        Check.Equal(1u, r561.U32());
        Check.Equal(SampleQuestId, r561.U16());
        Check.Equal(1u, r561.U32());
        Check.Equal(0u, r561.U32());
        Check.Equal(0u, r561.U32());
        r561.End();

        var n342Accept = acceptFrames.Single(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ClearedQuestsOpcode);
        var r342Accept = new PacketReader(n342Accept.Body);
        Check.Equal(2u, r342Accept.U32());
        Check.Equal(8734u, r342Accept.U32()); // Legacy weekly-mission UI flag
        Check.Equal(26533u, r342Accept.U32()); // Legacy Nightmare Cloister UI flag
        r342Accept.End();
        Check.Equal(0, h.Store.Account.Selected!.Gameplay.Quests.Cleared.Count);

        // 2) //questclear2 3145 -> active removed, cleared=1 persisted + 110CN N561(empty) + N342([3145])
        var clearFrames = await h.SendChatAsync(kind: 2, text: $"//questclear2 {SampleQuestId}");
        Check.True(!h.Store.Account.Selected!.Gameplay.Quests.Active.ContainsKey(SampleQuestId));
        Check.Equal((byte)1, h.Store.Account.Selected!.Gameplay.Quests.Cleared[SampleQuestId]);

        var n561Clear = clearFrames.Single(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ActiveQuestsOpcode);
        var r561Clear = new PacketReader(n561Clear.Body);
        Check.Equal(0u, r561Clear.U32());
        Check.Equal(0u, r561Clear.U32());
        Check.Equal(0u, r561Clear.U32());
        r561Clear.End();

        var n342Clear = clearFrames.Single(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ClearedQuestsOpcode);
        var r342Clear = new PacketReader(n342Clear.Body);
        Check.Equal(3u, r342Clear.U32());
        Check.Equal((uint)SampleQuestId, r342Clear.U32());
        Check.Equal(8734u, r342Clear.U32());
        Check.Equal(26533u, r342Clear.U32());
        r342Clear.End();
        Check.Equal(1, h.Store.Account.Selected!.Gameplay.Quests.Cleared.Count);
    }

    private static async Task AuthorizedGmLevelUpgradesDurablyAndProjects110Frames()
    {
        await using var h = await GmHarness.CreateAsync(authorized: true, initialLevel: 9);
        var peerFrames = new List<byte[]>();
        var peerCtx = await h.CreatePeerInSameTownAsync(peerFrames);
        h.Peers.Add(peerCtx);

        var frames = await h.SendChatAsync(kind: 2, text: "//level 110");

        Check.Equal(1, h.Store.Writes);
        Check.Equal(0, peerFrames.Count);
        var upgraded = h.Store.Account.Selected!;
        Check.Equal((byte)110, upgraded.Level);
        Check.True(upgraded.Gameplay.Progression.Sp > 0, "Level-up must grant accumulated SP");

        int n37Idx = frames.FindIndex(p => p.Class == 0 && p.Opcode == 37);
        int n2Idx = frames.FindIndex(p => p.Class == 0 && p.Opcode == 2);
        Check.True(n37Idx >= 0 && n2Idx > n37Idx, "N37 must precede N2 on 110CN level update");
        Check.True(frames.Any(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ActiveQuestsOpcode), "N561 expected after //level");
        Check.True(frames.Any(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ClearedQuestsOpcode), "N342 expected after //level");
        Check.True(frames.Any(p => p.Class == 0 && p.Opcode == Client110SocialPackets.ChatNoticeOpcode), "Self chat feedback expected");

        // Re-issuing //level 110 is a clean no-op without writing again
        var noopFrames = await h.SendChatAsync(kind: 2, text: "//level 110");
        Check.Equal(1, h.Store.Writes);
        Check.True(noopFrames.Any(p => p.Class == 0 && p.Opcode == Client110SocialPackets.ChatNoticeOpcode));
    }

    private static async Task UnsupportedGmApcAndKillRejectedSafelyWithout0x7F42()
    {
        await using var h = await GmHarness.CreateAsync(authorized: true);

        var apcFrames = await h.SendChatAsync(kind: 2, text: "//apc 1001");
        Check.Equal(0, h.Store.Writes);
        Check.True(apcFrames.Any(p => p.Class == 1 && p.Opcode == Client110SocialPackets.ChatOpcode));
        Check.True(apcFrames.Any(p => p.Class == 0 && p.Opcode == Client110SocialPackets.ChatNoticeOpcode));
        Check.True(apcFrames.All(p => p.Opcode != LocalGmPackets.ApcOpcode && p.Opcode != LocalGmPackets.FeedbackOpcode),
            "110CN GM must never emit 100-cap 0x7F42 APC or 0x7F43 feedback frames");

        var killFrames = await h.SendChatAsync(kind: 2, text: "//kill");
        Check.Equal(0, h.Store.Writes);
        Check.True(killFrames.Any(p => p.Class == 0 && p.Opcode == Client110SocialPackets.ChatNoticeOpcode));
        Check.True(killFrames.All(p => p.Opcode != LocalGmPackets.ApcOpcode && p.Opcode != LocalGmPackets.FeedbackOpcode));
    }

    // -------------------------------------------------------------------------
    // Harness
    // -------------------------------------------------------------------------

    private static Task OnlineRunePushUses188BytesForClient110And153BytesForClient100()
    {
        var runeTemplate = new LocalSpecialTemplate(
            10600191, LocalSpecialItemKind.RuneStone, 46, 0, 100, 1, SampleHash);
        var totemTemplate = new LocalSpecialTemplate(
            100400002, LocalSpecialItemKind.RuneTotem, 46, 0, 100, 1, SampleHash);
        byte[] core = new byte[153];
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2), runeTemplate.TemplateId);
        byte[] totemCore = new byte[153];
        BinaryPrimitives.WriteUInt32LittleEndian(totemCore.AsSpan(2), totemTemplate.TemplateId);
        totemCore[114] = 1;
        totemCore[115] = 2;
        totemCore[116] = 3;
        var bagStone = new LocalSpecialAsset(
            Guid.NewGuid(), runeTemplate, 46, 80, new(1, 0), [.. core])
        {
            RuneStone = new(Guid.NewGuid())
        };
        var wornTotem = new LocalSpecialAsset(
            Guid.NewGuid(), totemTemplate, 3, 34, new(1, 0), [.. totemCore])
        {
            Rune = new(Guid.NewGuid()) { First = 1, Second = 2, Third = 3 }
        };
        var stats = new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats;
        var character = new LocalCharacter(
            Id: 1, StorageSlot: 0, Name: "GM110", Job: 16, Level: 110,
            Created: 1700000000, Revision: 1, Stats: stats,
            Town: 38, Area: 0, X: 450, Y: 234, Direction: 0, State: 3,
            StoredResourceHash: SampleHash)
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                SpecialAssets = new([bagStone, wornTotem])
            }
        };

        byte[][] frames110 = LocalGmOperatorService.BuildOnlineRunePushFrames(character, client110Bridge: true);
        Check.Equal(2, frames110.Length);
        var bag110 = PacketCodec.Decode(frames110[0], TransportKind.Game, PacketDirection.ServerToClient);
        var worn110 = PacketCodec.Decode(frames110[1], TransportKind.Game, PacketDirection.ServerToClient);
        Check.Equal((ushort)13, bag110.Opcode);
        Check.Equal((ushort)14, worn110.Opcode);
        Check.Equal(3 + Client110AssetsPackets.ItemRowBytes, bag110.Body.Length);
        Check.Equal(3 + 3 * Client110AssetsPackets.ItemRowBytes, worn110.Body.Length);
        Check.Bytes(Client110MallGiftPackets.RuneBag188([LocalSpecialAssetsModule.ItemView(bagStone)]), bag110.Body);
        Check.Bytes(Client110MallGiftPackets.RuneWorn188([LocalSpecialAssetsModule.ItemView(wornTotem)]), worn110.Body);

        byte[][] frames100 = LocalGmOperatorService.BuildOnlineRunePushFrames(character, client110Bridge: false);
        Check.Equal(2, frames100.Length);
        var bag100 = PacketCodec.Decode(frames100[0], TransportKind.Game, PacketDirection.ServerToClient);
        var worn100 = PacketCodec.Decode(frames100[1], TransportKind.Game, PacketDirection.ServerToClient);
        Check.Bytes(LocalSpecialAssetsModule.RuneBagPacket(character), bag100.Body);
        Check.Bytes(LocalSpecialAssetsModule.RuneWornPacket(character), worn100.Body);
        Check.True(bag110.Body.Length > bag100.Body.Length);
        Check.True(worn110.Body.Length > worn100.Body.Length);
        return Task.CompletedTask;
    }

    private sealed class GmHarness : IAsyncDisposable
    {
        private readonly List<GameSession> _extraSessions = [];
        private ushort _seq = 1;

        public InMemoryGmStore Store { get; }
        public GameSession Session { get; }
        public RouteContext Context { get; }
        public IFrameHandler ChatHandler { get; }
        public List<WirePacket> Sent { get; }
        public List<uint> PreparedItems { get; }
        public List<RouteContext> Peers { get; }

        private GmHarness(
            InMemoryGmStore store,
            GameSession session,
            List<WirePacket> sent,
            List<uint> prepared,
            List<RouteContext> peers,
            RouteContext context,
            IFrameHandler chatHandler)
        {
            Store = store;
            Session = session;
            Sent = sent;
            PreparedItems = prepared;
            Peers = peers;
            Context = context;
            ChatHandler = chatHandler;
        }

        public static async Task<GmHarness> CreateAsync(bool authorized, byte initialLevel = 110)
        {
            var store = new InMemoryGmStore();
            var quests = new SingleQuestCatalog(SampleQuest);
            var policy = new LocalGmPolicy(authorized ? [LocalAccountSnapshot.LocalAccount] : []);
            var prepared = new List<uint>();

            ICommandExecutor chain = new SeedGmExecutor();
            chain = new LocalGmExecutor(
                store,
                quests,
                id => id == SampleItemId ? SampleMaterialTemplate : null,
                policy,
                chain,
                progression: new SyntheticGmProgressionCatalog());

            var session = new GameSession(32, chain);
            var stats = new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats;
            var fullStats = new LocalCharacterStats(stats.Values.SetItem("inventory_limit", 50000));
            var character = new LocalCharacter(
                Id: 1, StorageSlot: 0, Name: "GmTester110", Job: 0, Level: initialLevel,
                Created: 1700000000, Revision: 1, Stats: fullStats,
                Town: 38, Area: 0, X: 450, Y: 234, Direction: 0, State: 3,
                StoredResourceHash: SampleHash)
            {
                Gameplay = LocalGameplayProfile.Empty with
                {
                    Initialized = true,
                    Progression = LocalProgressionState.Empty with { Hp = 1000, Mp = 1000 }
                }
            };
            var assets = new LocalAssetsSnapshot(session.Id, 1, character.Id, character.Revision, [])
            {
                Gold = 10000,
                Coin = 5
            };
            var account = new LocalAccountSnapshot(
                LocalAccountSnapshot.LocalAccount,
                session.Id,
                Epoch: 1,
                LocalEntryPhase.TownReady,
                [character],
                character);
            store.Seed(account, assets);

            var channel = new LocalChannelState(LocalChannelKind.Town, Ready: true, new LocalTownPoint(38, 0, 450, 234, 0));
            await session.SubmitAsync(new SeedGmStateCommand(account, assets, channel));

            var sent = new List<WirePacket>();
            var peers = new List<RouteContext>();
            var context = new RouteContext(
                session,
                (raw, _) =>
                {
                    sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return ValueTask.CompletedTask;
                },
                (_, _) => ValueTask.CompletedTask)
            {
                ChannelId = 19,
                Client110Bridge = true,
                OnlinePeers = () => peers
            };

            var gmBridge = new Client110GmBridge(policy, quests, id => prepared.Add(id));
            var chatHandler = Client110SocialModule.Routes([], gmBridge)
                .Single(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1, Opcode: Client110SocialPackets.ChatOpcode })
                .Value;

            return new GmHarness(store, session, sent, prepared, peers, context, chatHandler);
        }

        public async Task<RouteContext> CreatePeerInSameTownAsync(List<byte[]> received)
        {
            var peerSession = new GameSession(16, new SeedGmExecutor());
            _extraSessions.Add(peerSession);
            var stats = new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats;
            var peerChar = new LocalCharacter(
                Id: 2, StorageSlot: 0, Name: "Bystander", Job: 0, Level: 110,
                Created: 1700000000, Revision: 1, Stats: stats,
                Town: 38, Area: 0, X: 460, Y: 234, Direction: 0, State: 3,
                StoredResourceHash: SampleHash)
            {
                Gameplay = LocalGameplayProfile.Empty with { Initialized = true }
            };
            var peerAccount = new LocalAccountSnapshot(
                "other-account", peerSession.Id, 1, LocalEntryPhase.TownReady, [peerChar], peerChar);
            var peerChannel = new LocalChannelState(LocalChannelKind.Town, Ready: true, new LocalTownPoint(38, 0, 460, 234, 0));
            await peerSession.SubmitAsync(new SeedGmStateCommand(peerAccount, peerChannel));

            return new RouteContext(peerSession, (_, _) => ValueTask.CompletedTask, (_, _) => ValueTask.CompletedTask)
            {
                ChannelId = 19,
                Client110Bridge = true,
                TrySendBatch = (frames, allow) =>
                {
                    if (!allow()) return false;
                    received.AddRange(frames);
                    return true;
                }
            };
        }

        public async Task<List<WirePacket>> SendChatAsync(byte kind, string text)
        {
            Sent.Clear();
            byte[] body = C17Body(kind, text);
            var packet = PacketCodec.Decode(
                PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, Client110SocialPackets.ChatOpcode, _seq++, body),
                TransportKind.Game,
                PacketDirection.ClientToServer);
            await ChatHandler.HandleAsync(packet, Context, CancellationToken.None);
            return Sent.ToList();
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var s in _extraSessions)
                await s.DisposeAsync();
            await Session.DisposeAsync();
        }
    }

    private sealed record SeedGmStateCommand(params IModuleState[] States) : SessionCommand;

    private sealed record SeedGmStateOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Seeded";
    }

    private sealed class SeedGmExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is SeedGmStateCommand seed
                ? ValueTask.FromResult(new CommandEffect("Seed", new SeedGmStateOutcome(seed.States.ToImmutableArray())))
                : ValueTask.FromResult(new CommandEffect("NoOp", new SeedGmStateOutcome([])));
    }

    private sealed class SingleQuestCatalog(LocalQuestDefinition quest) : ILocalQuestCatalog
    {
        public ImmutableArray<LocalQuestDefinition> All => [quest];
        public LocalQuestDefinition? Get(ushort id) => id == quest.Id ? quest : null;
        public uint ExperienceReward(LocalQuestDefinition definition, byte level) => 0;
    }

    private sealed class SyntheticGmProgressionCatalog : ILocalProgressionCatalog
    {
        public byte EffectiveMaxLevel => 110;
        public long ThresholdForNext(byte level) => level * 1000L;
        public ushort SkillPointsAtLevel(byte level) => 20;
        public LocalCharacterStats Growth(byte job, byte level, byte growType, LocalCharacterStats saved)
            => new(saved.Values.SetItem("hp_max", 1000 + level * 100L).SetItem("mp_max", 1000 + level * 80L));
    }

    private sealed class InMemoryGmStore : ILocalAssetsStore
    {
        public LocalAccountSnapshot Account { get; private set; } = null!;
        public LocalAssetsSnapshot CurrentAssets { get; private set; } = null!;
        public int Writes { get; private set; }

        public void Seed(LocalAccountSnapshot account, LocalAssetsSnapshot assets)
        {
            Account = account;
            CurrentAssets = assets;
        }

        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
        {
            var selected = expected.Selected ?? throw new LocalEntryLeaseException();
            return Task.FromResult(CurrentAssets with
            {
                Owner = expected.OwnerGuid,
                Epoch = expected.Epoch,
                CharacterId = selected.Id,
                Revision = selected.Revision,
                AccountRevision = expected.AssetRevision
            });
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(
            LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => PrepareGameplayChangeAsync(expected, before, expected.Selected!, next, token);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(
            LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, CancellationToken token)
        {
            var all = LocalItemRules.All(next);
            var materialized = all.Any(r => r.InstanceId == Guid.Empty)
                ? LocalItemRules.WithItems(next, all.Select(r => r.InstanceId == Guid.Empty ? r with { InstanceId = Guid.NewGuid() } : r)) with { LastMove = next.LastMove }
                : next;
            bool sharedChanged = before.AccountCargoGold != next.AccountCargoGold || before.Cera != next.Cera
                || before.AccountCargoCapacity != next.AccountCargoCapacity || !LocalItemRules.SameSharedAssets(before, next);
            materialized = materialized with
            {
                Revision = checked(before.Revision + 1),
                AccountRevision = before.AccountRevision + (sharedChanged ? 1 : 0)
            };
            var grants = LocalAssetMutations.Granted(before, materialized);
            materialized = LocalReceiptChanges.MapNewReceipts(before, materialized, receipt =>
                receipt with
                {
                    Revision = materialized.Revision,
                    Grants = LocalReceiptChanges.MaterializedGrants(receipt, materialized, grants)
                });
            var actualAccount = LocalAssetsRules.ProposedGameplayAccount(expected, before, nextCharacter, materialized);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Write(this, actualAccount, materialized));
        }

        private sealed class Write(InMemoryGmStore store, LocalAccountSnapshot account, LocalAssetsSnapshot assets) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount => account;
            public LocalAssetsSnapshot ProposedAssets => assets;
            public void Commit()
            {
                store.Writes++;
                store.Account = account;
                store.CurrentAssets = assets;
            }
            public void Dispose() { }
        }
    }
}
