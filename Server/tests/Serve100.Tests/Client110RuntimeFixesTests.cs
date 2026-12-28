using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

public static class Client110RuntimeFixesTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN codec trims live-captured C283/C469/C684 zero padding and preserves invalid shapes",
            CodecTrimsLiveCapturedC283C469C684AndPreservesInvalidShapes);
        yield return ("110CN bridge routes observe C283/C469 silently and handle C684 name check while keeping 100-cap C692",
            BridgeRoutesObserveC283C469AndHandleC684NameCheckWhileKeeping100CapC692);
        yield return ("110CN C197 growth effects update N343 and actor Mode0 for self, peers and relog", GrowthEffectAsync);
        yield return ("110CN C197 506B game options persist across restart, ignore all-zero, defer quick-chat restore and stay isolated from 100-cap 372B",
            Client110GameOptions506BPersistAcrossRestartAndStayIsolatedFrom100Cap372B);
        yield return ("110CN options schema defines isolated 506B table under format version 10 without changing 100-cap 372B column",
            Client110OptionsSchemaDefinitionAndFormatVersion10Contract);
        yield return ("110CN first login emits empty N173 to initialize OptionManager and observes C1465 silently",
            Client110FirstLoginEmitsEmptyN173AndObservesC1465);
        yield return ("110CN fame encodes into Mode0(+0x8a), Mode1(+0x15), N2265(12B) and parses famevalueinfo tables",
            Client110FameWireEncodingAndTableLookup);
        yield return ("110CN relaxed town/dock/warp unlock parses 110 tags, admits level-qualified areas and merges unlock quests into N342",
            Client110RelaxedTownAndTransportUnlock);
        yield return ("110CN warpgatebuttonlist v2 warps and 110CN gift box tags (usable expired, forge, max mythology, one-shot)",
            Client110WarpGateV2AndGiftBoxExtensions);
        yield return ("110CN N21 available quests, Lv100+ prerequisite bridging, slot-unlock Mode0/1 projection and C1422/C1449 past quests",
            Client110QuestManualNoti21AndLevel100PrerequisiteBridging);
        yield return ("110CN past quests and chapter skip restore native cleared cache after empty active list without relog",
            Client110PastQuestsRestoreClearedCacheAfterEmptyActiveList);
        yield return ("110CN C507 capsule/ticket preserves special channel unlock quests in N342, emits N21, and ChannelEntry allows repeated C17 refresh",
            Client110CapsuleAndTicketPreserveSpecialChannelUnlockQuestsAndChannelRefresh);
        yield return ("110CN Lv110 adventure experience credit succeeds (keeping 100-cap default) and C16 Field7=1 mode marker is accepted on 110CN only",
            Client110Level110AdventureEarningsAndField7DungeonOptions);
        yield return ("110CN relaxed channel switch admits all 19 special/raid/legion lobbies, Lv110 Oculus and duel assets while keeping 100-cap strict",
            Client110ChannelSwitchAllLobbiesOculusDuelAnd100CapIsolation);
        yield return ("110CN StoryDigest (C1438/N1370), Synopsis (C2078/N2318), C1907 observe and ch80/88 login allowlist",
            Client110StoryDigestSynopsisAndChannel8088Fixes);
        yield return ("110CN quest system: ParsePast with archer/question/duplicate-reward, AdvanceToChapter, 110 side/guide objectives and real N342 mainline projection",
            Client110QuestSystemPastChaptersAndSideObjectives);
        yield return ("110CN gift boxes parse [create/multi random option level], align chn gid=98 and seed exact OptionExp (e.g. Lv75 instead of Lv30 fallback)",
            Client110GiftBoxOptionLevelSeedsGrowthEquipment);
        yield return ("110CN C102 pet hatch preserves 3B payload & supports archer Job=16, and C2158 rare clone skin avatar transform works end-to-end",
            Client110PetHatchAndSkinCloneTransform2158);
        yield return ("110CN C26 disassembly admits valid PVF disassembler NPCs across special lobbies, preheats 105/110 drops on demand and falls back safely",
            Client110DisassemblyNpcAndOnDemandRecipe);
        yield return ("110CN C1421 buff registration trims 8B AES padding, maps 110CN NoList=50 for skill select/unregister and restores BUFF after Mode1 and same-slot inventory refresh",
            Client110BuffRegistration1421AndMode1Projection);
        yield return ("110CN story layer transitions accept empty/nonblocking-first base rooms, keep blocking-layer boss rooms open and honor ScriptedEntry",
            Client110StoryLayerTransitionsAndEmptyBossBase);
        yield return ("110CN white maps (8 normal/hero + 6 Seon + 10 exp) strip dummy 400004859, enforce native level gates and GaeBolg multipart unblocks Q13725",
            Client110WhiteMapsAndMultipartGaeBolg);
        yield return ("110CN contracts parse all durations/types and auto-activate across mail claim, direct slot use, quest reward and battle pass claim",
            Client110ContractsAutoActivationAllChannels);
        yield return ("110CN NPC buy emits ACK707 6-table counts + N14/N13 bag + N13(list=45) clear, and C160/C95 push N13(list=45) material updates",
            Client110ShopLimitsAndCommonInventorySync);
        yield return ("110CN cloud-log fixes: archer emblem pool isolation, C1395 6B, C1396 80B/36B, C36 U32 area, empty map spec & 0x31 cargo move",
            Client110CloudLogFixesEmblemProtocolDungeonAndCargo0x31);
        yield return ("110CN story boss scripted DESTROY (100003141/100007173 tail=7) and renewal SunderLandDark (1000/76196) clear while keeping non-story tail=7 blocked",
            Client110StoryBossScriptedDestroyAndRenewalSunderLand);
        yield return ("110CN weekly deletion materials preserve WeeklyDeletionDay=4 (hero traces 10332475/10336319/10338517/10350727) and Ispins SpecialLobby admits C1738 fusion",
            Client110WeeklyDeletionMarksAndIspinsSpecialLobbyFusion);
        yield return ("110CN pet restore emits N14->N105->10B N103, supports 50-level growth N102, artifact-safe satiety spending and C101 route",
            Client110PetSkillRestoreGrowthAndSatietyClock);
        yield return ("110CN Mode0 pet aliveFlag=1/0, runtime-clock & SpecialLobby pet growth and Lv110 mastery binding/N37 refresh",
            Client110PetAliveFlagRuntimeGrowthAndMasteryRefresh);
        yield return ("110CN MySQL storage fast path caches row-mailbox gameplay JSON without re-deserializing and bounds committed snapshot memo",
            Client110MySqlFastPathAndRowMailboxCache);
        yield return ("110CN cloud disconnect fixes: Seon story layer C117/C46 settlement, C1927 16B/17B report and C36 0xFFFFFFFF sentinel rejection",
            Client110CloudDisconnectFixesStoryLayerSettlementC1927AndC36Sentinel);
        yield return ("110CN Arbitrator 100003305: 4-maze [hellparty] bosses, N28/N1774/N29, phase-2 pillar drop dummy 109016039 cleanup & C46 Rechallenge",
            Client110Arbitrator100003305FourMazesHellPillarDropAndRechallenge);
        yield return ("110CN pet runtime clock defers DB writes until integer satiety changes and RememberCommittedEntrySave keeps snapshot cache warm",
            Client110PetRuntimeClockAndEntrySaveFastPath);
        yield return ("110CN latency fixes: SendQueueCapacity=256 coalesced TCP burst, gameplay_json SpecialAssets tail & trigger short-circuit, quiet routine events",
            Client110PerformanceCoalescedSendGameplayTailAndQuietEvents);
        yield return ("110CN MySQL row-mailbox projection reads raw gameplay_json without JSON_SET so 17-digit pet SatietyClock doubles stay bit-exact across C4 room selection",
            MySqlRowMailboxPreservesExactGameplayJsonAndDoublePrecision);
        yield return ("110CN shared party/exile/evildom projection queues chunk >32-frame bursts without hitting TcpServer batch limit",
            SharedDungeonProjectionQueuesChunkLargeFrameBursts);
        yield return ("110CN portable texture converters with legacy [check usable itemlevel] 1 100 or 1 105 convert Lv105/110 armor while keeping 100-cap strict",
            Client110PortableTextureConverterAllowsLv105And110ArmorWhileKeeping100CapStrict);
        yield return ("110CN C18 equipment material consume honors custom newrandomoption [consume item] costs across shared slots while keeping 100-cap 3037x1 strict",
            Client110CustomOptionEquipmentMaterialConsumeUsesSharedSlotsAndKeeps100CapStrict);
        yield return ("110CN C217 packet error report observes errClass/errOpcode with recent S2C ring buffer without deducting gold or replying",
            Client110C217PacketErrorReportLogsRecentS2CWithoutDeductingGold);
        yield return ("110CN mist material exchange supports C21 buyKind 0..6, C742 padding/routing, account cargo debits+N13(12), archer jobs, refund jars and NPC 488/774 shops while keeping 100-cap strict",
            Client110MistMaterialExchangeC21C742AccountCargoAndShopParsing);
        yield return ("110CN real PVF resolves Thin Mist (10344910), EnchantBook/Luton/Ludmila refund jars, NPC 488 Fusion_machineShop and Curio 100000774 without gaps",
            Client110RealPvfMistMaterialShopsAndRefundJars);
        yield return ("110CN Arbitrator balance gauge persists across cold restart, triggers 100-guideline custom epic pity inside GameSession worker, keeps overflow, and syncs N2441 on entry/clear",
            Client110ArbitratorBalanceGaugePersistenceAndPityE2E);
        yield return ("110CN player mail supports Weiyang odd(47)/compass(48), fresh [trade limit] beads (same-account & cross-account), and block-padded C324/C94/C315 while keeping 100-cap strict",
            Client110PlayerMailWeiyangFiniteTradeAndPaddingFixes);
        yield return ("110CN equipment repair preheats runtime-upgraded gear on demand and preserves QuickRepairPercent=150 across disk cache hits",
            Client110EquipmentRepairLazyPreheatAndCachedQuickRepairPercent);
        yield return ("110CN C462 aura teleport supports world map, NPC, peer town, exact cooldown seconds, town visibility and at_avatar PVF auras",
            Client110AuraTeleportWorldNpcPeerCooldownVisibilityAndAtAvatarPvf);
        yield return ("110CN adventure level bonus sync (N1331/N1337) and account flag/gem advancement & reinforcement (C2101/ACK2101)",
            Client110AdventureLevelBonusAndAccountFlagUpgradeFlow);
        yield return ("110CN guild P0/P1/P2 full suite: hall 8 NPCs/trainer buffs/coin/yield, management/attendance/history/N2081, ranking F32/hongbao 7B-fail/spec events",
            Client110GuildP0P1P2FullSuiteE2E);
        yield return ("110CN pet growth materializes same-tx FirstHunt index and Bakal corridor reserves invader actor stride without cross-room DeadActors collision",
            Client110PetGrowthFirstHuntAndBakalCorridorInvaderActorStride);
        yield return ("110CN non-blocking room accepts committed RoomCleared death receipt for ClearMap quests and LocalRestoreTownVitals heals Hp=0 across town & all 110CN special lobbies",
            Client110NonBlockingRoomClearReceiptAndTownEntryHp0Recovery);
        yield return ("110CN late C46 play-result in retired town/special lobby returns RetiredWindow without kicking, preserves LeaseLost on foreign owner, and Legion C72 direct return requires action=1",
            Client110LatePlayResultRetiredWindowAndLegionC72ActionGate);
        yield return ("110CN MySqlConnectionFactory OpenAsync preserves OperationCanceledException on closed conn, action source accepts icon marks block, and mail claim admits WeiyangCompass into inventory 48",
            Client110MySqlFactoryCancelAvatarIconMarksAndWeiyangCompassMailClaim);
        yield return ("110CN C39 combat batch coalesces 10 kills into 1 DB commit + 1 N37/N561, keeps deferred cleanup stats replay idempotent, allows 110CN ordinary self-destruct, and streams receipt JSON",
            Client110CombatDeathBatchCoalescingDeferredStatsReplaySelfDestructAndStreamReceiptParser);
        yield return ("110CN cloud-log 20261208 full-chain fixes: Bakal C36 TargetNpcId, linear-ability repair, mailbox proof, C16 SupportedOptions110, limit-trading C22, 490714401 disguise & C2114",
            Client110CloudLog20261208FullChainFixes);
        yield return ("110CN Soul Bender free grant skill18 exempts prerequisite41 at free rank (train/reset) and FirstAwakening 7123 aligns BossX=7 so room(4,0) does not settle early",
            Client110SoulBenderSkillPrerequisiteAndFirstAwakening7123BossAlign);
        yield return ("110CN 20261208 Bakal flame C1903->ACK2091+ACK1903, Bakal cross-room BP proof, Nightmare C16 N2410, C1395 target=0, BP/MainMission full-bag mail, [trade] nametag & 110CN C36 routes",
            Client110CloudLog20261208BakalCubeAndFullFixes);
    }

    private static Task CodecTrimsLiveCapturedC283C469C684AndPreservesInvalidShapes()
    {
        // Live Run 72966979 C283 samples (16B = 4B payload + 4B VerificationTail + 8B zero padding)
        string[] liveC283Samples =
        [
            "01021001F403C4E10000000000000000",
            "0102070128042DD10000000000000000",
            "01021301CDB173DD0000000000000000",
            "01021501685356570000000000000000",
            "01021101F6AE8ED30000000000000000",
        ];
        foreach (string hex in liveC283Samples)
        {
            byte[] padded = Convert.FromHexString(hex);
            byte[] trimmed = Client110PacketCodec.TrimKnownC2SPadding(1, 283, padded);
            Check.Equal(8, trimmed.Length);
            Check.Bytes(padded[..8], trimmed);
            VerificationTail.Validate(1, 283, trimmed, 4);
        }

        // Corrupted verification tail or non-zero padding or longer variable body must NOT be trimmed blindly.
        byte[] badTail283 = Convert.FromHexString("01021001F403C4E00000000000000000");
        Check.Bytes(badTail283, Client110PacketCodec.TrimKnownC2SPadding(1, 283, badTail283));

        byte[] nonZeroPad283 = Convert.FromHexString("01021001F403C4E10000000000000001");
        Check.Bytes(nonZeroPad283, Client110PacketCodec.TrimKnownC2SPadding(1, 283, nonZeroPad283));

        byte[] longer283 = new byte[32];
        Convert.FromHexString("01021001F403C4E1").CopyTo(longer283, 0);
        Check.Bytes(longer283, Client110PacketCodec.TrimKnownC2SPadding(1, 283, longer283));

        // Live Run 72966979 C469 samples (8B = 4B U32 notice + 4B zero padding)
        foreach (string hex in new[] { "0800000000000000", "0000000000000000" })
        {
            byte[] padded = Convert.FromHexString(hex);
            byte[] trimmed = Client110PacketCodec.TrimKnownC2SPadding(1, 469, padded);
            Check.Equal(4, trimmed.Length);
            Check.Bytes(padded[..4], trimmed);
        }

        byte[] nonZeroPad469 = Convert.FromHexString("0800000001000000");
        Check.Bytes(nonZeroPad469, Client110PacketCodec.TrimKnownC2SPadding(1, 469, nonZeroPad469));

        // Live Run 72966979 C684 samples (16B = U32(len) + GBK name + zero padding)
        byte[] archer684 = Client110PacketCodec.TrimKnownC2SPadding(1, 684, Convert.FromHexString("06000000B9ADBCFDCAD6000000000000"));
        Check.Equal(10, archer684.Length);
        Check.Equal("弓箭手", LocalEntryPackets.ReadNameRequest(archer684));

        byte[] short684 = Client110PacketCodec.TrimKnownC2SPadding(1, 684, Convert.FromHexString("04000000C8A532330000000000000000"));
        Check.Equal(8, short684.Length);
        Check.Equal("去23", LocalEntryPackets.ReadNameRequest(short684));

        return Task.CompletedTask;
    }

    private static async Task BridgeRoutesObserveC283C469AndHandleC684NameCheckWhileKeeping100CapC692()
    {
        var store = new InMemoryRuntimeStore();
        await using (var bridge = new EntryHarness(store, client110Bridge: true))
        {
            await bridge.LoginAndOpenRosterAsync();
            bridge.Sent.Clear();

            // C283 and C469 are observed silently with zero outbound frames
            var r283 = await bridge.DispatchAsync(283, Convert.FromHexString("01021001F403C4E1"));
            Check.Equal("Client110AuxiliaryObserved", r283.Outcome);
            Check.Equal(0, bridge.Sent.Count);

            var r469 = await bridge.DispatchAsync(469, Convert.FromHexString("08000000"));
            Check.Equal("Client110AuxiliaryObserved", r469.Outcome);
            Check.Equal(0, bridge.Sent.Count);

            // C684 name check: available -> S1 op=684 [1]
            byte[] archerBody = Client110PacketCodec.TrimKnownC2SPadding(1, 684, Convert.FromHexString("06000000B9ADBCFDCAD6000000000000"));
            var available = await bridge.DispatchAsync(684, archerBody);
            Check.Equal("LocalEntryNameAvailable", available.Outcome);
            var okReply = bridge.Sent.Single();
            Check.Equal((byte)1, okReply.Class);
            Check.Equal((ushort)684, okReply.Opcode);
            Check.Bytes([1], okReply.Body);

            // Seed character "弓箭手" so C684 reports taken -> S1 op=684 [0, 20, 0] (110CN 3B failure envelope)
            store.AddExistingName("弓箭手");
            bridge.Sent.Clear();
            var taken = await bridge.DispatchAsync(684, archerBody);
            Check.Equal("LocalEntryNameTaken", taken.Outcome);
            var takenReply = bridge.Sent.Single();
            Check.Equal((byte)1, takenReply.Class);
            Check.Equal((ushort)684, takenReply.Opcode);
            Check.Bytes(Client110EntryPackets.Failure(LocalEntryPackets.NameUnavailable), takenReply.Body);

            // Invalid name (1 char) -> S1 op=684 [0, 23, 0]
            bridge.Sent.Clear();
            byte[] invalidBody = new PacketWriter(6).U32(2).Raw("a "u8).Bytes();
            var invalid = await bridge.DispatchAsync(684, invalidBody);
            Check.Equal("LocalEntryInvalid", invalid.Outcome);
            var invalidReply = bridge.Sent.Single();
            Check.Equal((ushort)684, invalidReply.Opcode);
            Check.Bytes(Client110EntryPackets.Failure(23), invalidReply.Body);
        }

        // 100-cap mode: C684 stays UnsupportedOpcode without reply; C692 keeps 100-cap reply opcode and failure layout
        await using (var cap100 = new EntryHarness(store, client110Bridge: false))
        {
            await cap100.LoginAndOpenRosterAsync();
            cap100.Sent.Clear();

            byte[] archerBody = Client110PacketCodec.TrimKnownC2SPadding(1, 684, Convert.FromHexString("06000000B9ADBCFDCAD6000000000000"));
            var unsup = await cap100.DispatchAsync(684, archerBody);
            Check.Equal("UnsupportedOpcode", unsup.Outcome);
            Check.Equal(0, cap100.Sent.Count);

            var taken692 = await cap100.DispatchAsync(692, archerBody);
            Check.Equal("LocalEntryNameTaken", taken692.Outcome);
            var takenReply692 = cap100.Sent.Single();
            Check.Equal((ushort)692, takenReply692.Opcode);
            Check.Bytes(LocalEntryPackets.Failure(LocalEntryPackets.NameUnavailable), takenReply692.Body);

            cap100.Sent.Clear();
            byte[] freeBody = Client110PacketCodec.TrimKnownC2SPadding(1, 684, Convert.FromHexString("04000000C8A532330000000000000000"));
            var free692 = await cap100.DispatchAsync(692, freeBody);
            Check.Equal("LocalEntryNameAvailable", free692.Outcome);
            var freeReply692 = cap100.Sent.Single();
            Check.Equal((ushort)692, freeReply692.Opcode);
            Check.Bytes([1], freeReply692.Body);
        }
    }

    private static async Task GrowthEffectAsync()
    {
        var store = new InMemoryRuntimeStore();
        // Use the public town. Area 38/1 is a private room and must not broadcast.
        var actor = new LocalCharacter(14, 0, "Effect", 0, 110, 1, 1, MinimalFullStats(), 38, 0, 561, 234, 5, 0, "")
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = LocalProgressionState.Empty with { GrowType = 0x33, Hp = 10000, Mp = 5000 }
            }
        };
        store.SeedCharacter(actor);
        var view = LocalEntryModule.View(actor);
        byte[] options = new byte[506];
        Check.Equal((byte)7, Client110PreferencePackets.GrowthEffectFlags(options, 0x33));
        options[0] = 1;
        options[2] = 3;
        Check.Equal((byte)0x25, Client110PreferencePackets.GrowthEffectFlags(options, 0x23));
        Check.Equal((byte)7, Client110PreferencePackets.GrowthEffectFlags(options, 0x13));
        Check.Equal((byte)5, Client110PreferencePackets.GrowthEffectFlags(options, 0));
        options[3] = 1;
        Check.Equal((byte)7, Client110PreferencePackets.GrowthEffectFlags(options, 0x33));
        options[3] = 0;
        byte[] Save() => new PacketWriter(510).U32(506).Raw(options).Bytes();
        var other = new InMemoryRuntimeStore();
        other.SeedCharacter(actor with { Id = 15, Name = "Viewer" });
        await using var viewer = new EntryHarness(other, client110Bridge: true);
        async Task EnterTown(EntryHarness harness)
        {
            await harness.LoginAndOpenRosterAsync();
            await harness.DispatchAsync(4, [0, 0]);
            await harness.Session.SubmitAsync(new LocalTownSyncCommand(), CancellationToken.None);
            await harness.Session.SubmitAsync(new LocalTownSyncCommand(), CancellationToken.None);
            Check.True(LocalPartyIdentity.Capture(harness.Session, 19) != null);
        }
        await EnterTown(viewer);
        var received = new List<WirePacket>();
        var peer = viewer.Context with { TrySendBatch = (frames, current) =>
        {
            Check.True(current());
            received.Add(PacketCodec.Decode(frames.Single(), TransportKind.Game, PacketDirection.ServerToClient));
            return true;
        }};
        await using (var h = new EntryHarness(store, client110Bridge: true))
        {
            await EnterTown(h);
            var context = h.Context with { OnlinePeers = () => [peer, peer with { ChannelId = 18 }] };
            Check.True(h.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id == 14);
            var initial = LocalActorProjection.Mode0(h.Context, view);
            Check.Equal((byte)7, initial[^34]);
            foreach ((byte stage, byte flags) in new (byte,byte)[] { (3,0x45), (0,5), (1,7), (2,0x25), (3,0x45), (0,5) })
            {
                options[2] = stage;
                h.Sent.Clear();
                received.Clear();
                Check.Equal("LocalEntryOptionsSaved", (await h.DispatchAsync(197, Save(), context)).Outcome);
                Check.Bytes([14, 0, flags], h.Sent.Single(p => p.Class == 0 && p.Opcode == 343).Body);
                Check.Bytes([14, 0, flags], received.Single(p => p.Class == 0 && p.Opcode == 343).Body);
                Check.Bytes(options, store.Account.Client110GameOptions.ToArray());
                initial[^34] = flags;
                Check.Bytes(initial, LocalActorProjection.Mode0(h.Context, view));
                Check.Equal(flags, LocalActorProjection.Mode0(viewer.Context, h.Session.Snapshot, view)[^34]);
                Check.Equal(flags, LocalActorProjection.Client110Mode0(viewer.Context, h.Session.Snapshot, view)[^34]);
                Check.Equal((byte)7, LocalActorProjection.Mode0(h.Context, view with { Id = 15 })[^34]);
            }
            h.Sent.Clear();
            options[10] = 1;
            await h.DispatchAsync(197, Save());
            Array.Clear(options);
            await h.DispatchAsync(197, Save());
            Check.True(!h.Sent.Any(p => p.Opcode == 343));
        }
        await using var again = new EntryHarness(store, client110Bridge: true);
        await again.LoginAndOpenRosterAsync();
        await again.DispatchAsync(4, [0, 0]);
        Check.Equal((byte)5, LocalActorProjection.Mode0(again.Context, view)[^34]);
    }

    private static async Task Client110GameOptions506BPersistAcrossRestartAndStayIsolatedFrom100Cap372B()
    {
        var store = new InMemoryRuntimeStore();

        byte[] options372 = new byte[372];
        options372[0] = 0x3A;
        options372[371] = 0x7F;

        byte[] options506 = new byte[Client110PreferencePackets.GameOptionBytes];
        options506[0] = 0x5B;
        options506[250] = 0x99;
        options506[505] = 0xE1;

        byte[] zero506 = new byte[Client110PreferencePackets.GameOptionBytes];

        // 1. 100-cap session saves 372B options
        await using (var cap100 = new EntryHarness(store, client110Bridge: false))
        {
            await cap100.LoginAndOpenRosterAsync();
            byte[] save372 = new PacketWriter(4 + 372).U32(372).Raw(options372).Bytes();
            var res = await cap100.DispatchAsync(LocalGameOptionPackets.SaveOpcode, save372);
            Check.Equal("LocalEntryOptionsSaved", res.Outcome);
            Check.Bytes(options372, store.Account.GameOptions.ToArray());
            Check.True(store.Account.Client110GameOptions.IsDefaultOrEmpty);
        }

        // 2. 110CN session saves quick chat first, ignores all-zero 506B, then saves real 506B (triggering deferred N173)
        byte[] quickChat0 = new byte[LocalQuickChatPackets.BlockLength];
        Encoding.ASCII.GetBytes("Hello110").CopyTo(quickChat0, 0);
        store.SetQuickChat(new LocalQuickChatState([.. quickChat0], []));

        await using (var bridge = new EntryHarness(store, client110Bridge: true))
        {
            await bridge.LoginAndOpenRosterAsync();
            bridge.Sent.Clear();

            byte[] saveZero506 = new PacketWriter(4 + 506).U32(506).Raw(zero506).Bytes();
            var ignored = await bridge.DispatchAsync(LocalGameOptionPackets.SaveOpcode, saveZero506);
            Check.Equal("Client110GameOptionsIgnored", ignored.Outcome);
            Check.True(store.Account.Client110GameOptions.IsDefaultOrEmpty);
            Check.Equal(0, bridge.Sent.Count);

            byte[] save506 = new PacketWriter(4 + 506).U32(506).Raw(options506).Bytes();
            var saved = await bridge.DispatchAsync(LocalGameOptionPackets.SaveOpcode, save506);
            Check.Equal("LocalEntryOptionsSaved", saved.Outcome);
            Check.Bytes(options506, store.Account.Client110GameOptions.ToArray());
            Check.Bytes(options372, store.Account.GameOptions.ToArray());

            // Deferred quick-chat restore emits 1118B N173 on first 506B C197 save
            var n173Deferred = bridge.Sent.Single(p => p.Class == 0 && p.Opcode == Client110PreferencePackets.GameOptionsNoticeOpcode);
            Check.Equal(4 + 506 + 8 + 600, n173Deferred.Body.Length);
            Check.Bytes(options506, n173Deferred.Body.AsSpan(4, 506).ToArray());
            Check.Bytes(quickChat0, n173Deferred.Body.AsSpan(4 + 506 + 4, 300).ToArray());
        }

        // 3. Brand-new LocalEntryModule instance (simulating server process restart) restores 506B via N173 for 110CN
        await using (var bridgeRestarted = new EntryHarness(store, client110Bridge: true))
        {
            await bridgeRestarted.LoginAsync();
            var n173 = bridgeRestarted.Sent.Single(p => p.Class == 0 && p.Opcode == Client110PreferencePackets.GameOptionsNoticeOpcode);
            Check.Equal(506u, BinaryPrimitives.ReadUInt32LittleEndian(n173.Body.AsSpan(0)));
            Check.Bytes(options506, n173.Body.AsSpan(4, 506).ToArray());
        }

        // 4. Brand-new 100-cap LocalEntryModule instance still restores untouched 372B via N173
        await using (var cap100Restarted = new EntryHarness(store, client110Bridge: false))
        {
            await cap100Restarted.LoginAsync();
            var n173 = cap100Restarted.Sent.Single(p => p.Class == 0 && p.Opcode == LocalGameOptionPackets.NotificationOpcode);
            Check.Equal(372u, BinaryPrimitives.ReadUInt32LittleEndian(n173.Body.AsSpan(0)));
            Check.Bytes(options372, n173.Body.AsSpan(4, 372).ToArray());
        }

        // 5. SameAccountFacts compares Client110GameOptions by value and LocalPartyDungeonGuardExecutor allows saving it
        var snapA = store.Account with { Client110GameOptions = ImmutableArray.Create(options506.ToArray()) };
        var snapB = store.Account with { Client110GameOptions = ImmutableArray.Create(options506.ToArray()) };
        byte[] diff506 = (byte[])options506.Clone();
        diff506[10] ^= 0xFF;
        var snapC = store.Account with { Client110GameOptions = ImmutableArray.Create(diff506) };
        Check.True(LocalAssetsRules.SameAccountFacts(snapA, snapB), "Identical 506B copies must compare equal");
        Check.True(!LocalAssetsRules.SameAccountFacts(snapA, snapC), "Different 506B bytes must compare unequal");

        bool innerInvoked = false;
        var guard = new LocalPartyDungeonGuardExecutor(new DelegateExecutor((cmd, _, _) =>
        {
            innerInvoked = cmd is LocalSaveClient110GameOptionsCommand;
            return ValueTask.FromResult(new CommandEffect("GuardPassed"));
        }));
        var sharedRun = LocalDungeonState.Empty with { SharedPartyGeneration = Guid.NewGuid() };
        var sharedSnapshot = new SessionSnapshot(true, 0, null,
            ImmutableDictionary<Type, IModuleState>.Empty.Add(typeof(LocalDungeonState), sharedRun));
        var effect = await guard.ExecuteAsync(
            new LocalSaveClient110GameOptionsCommand(ImmutableArray.Create(options506)),
            new CommandContext(Guid.NewGuid(), sharedSnapshot),
            CancellationToken.None);
        Check.True(innerInvoked, "Shared dungeon guard must allow LocalSaveClient110GameOptionsCommand");
        Check.Equal("GuardPassed", effect.Name);
    }

    private static Task Client110OptionsSchemaDefinitionAndFormatVersion10Contract()
    {
        Check.True(MySqlSchemaMigrations.FormatVersion >= 10);

        var tables = MySqlSchemaDefinition.ForModule("local-entry");
        var optionsTable = tables.Single(t => t.Name == "local_account_client110_options");
        Check.Equal(MySqlSchemaDefinition.Client110Options.CreateSql, optionsTable.CreateSql);
        Check.True(optionsTable.CreateSql.Contains("`game_options` varbinary(506) NOT NULL", StringComparison.Ordinal));
        Check.True(optionsTable.CreateSql.Contains("FOREIGN KEY (`account`) REFERENCES `local_entry_accounts` (`account`)", StringComparison.Ordinal));
        Check.True(optionsTable.CreateSql.Contains("CHECK ((length(`game_options`) in (0,506)))", StringComparison.Ordinal));

        // 100-cap local_entry_accounts table remains strictly frozen at varbinary(372)
        var accountsTable = tables.Single(t => t.Name == "local_entry_accounts");
        Check.True(accountsTable.CreateSql.Contains("`game_options` varbinary(372) NOT NULL DEFAULT ''", StringComparison.Ordinal));
        Check.True(accountsTable.CreateSql.Contains("CHECK ((length(`game_options`) in (0,372)))", StringComparison.Ordinal));
        return Task.CompletedTask;
    }

    private static async Task Client110FirstLoginEmitsEmptyN173AndObservesC1465()
    {
        var store = new InMemoryRuntimeStore();
        await using var bridge = new EntryHarness(store, client110Bridge: true);
        await bridge.LoginAsync();

        var n173 = bridge.Sent.Single(p => p.Class == 0 && p.Opcode == Client110PreferencePackets.GameOptionsNoticeOpcode);
        Check.Equal(12, n173.Body.Length);
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n173.Body.AsSpan(0)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n173.Body.AsSpan(4)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n173.Body.AsSpan(8)));

        bridge.Sent.Clear();
        var telemetry = await bridge.DispatchAsync(Client110PreferencePackets.OptionSaveTelemetryOpcode, new byte[20]);
        Check.Equal("Client110AuxiliaryObserved", telemetry.Outcome);
        Check.Equal(0, bridge.Sent.Count);
    }

    private static Task Client110FameWireEncodingAndTableLookup()
    {
        var view = new LocalCharacterView(1, "Hero", 0, 110, 1, 1, new byte[LocalEntryPackets.StatsBytes], true)
        {
            Fame = 34567
        };

        byte[] mode0 = Client110EntryPackets.Mode0(view);
        // Mode0 prefix: U8(0)+U16(1)+U8(group)+U8(ch) = 5 bytes, then 196B raw profile
        Check.Equal(34567u, BinaryPrimitives.ReadUInt32LittleEndian(mode0.AsSpan(5 + Client110EntryPackets.Mode0FameOffset, 4)));

        byte[] mode1 = Client110EntryPackets.Mode1(view);
        // Mode1 prefix: U8(1)+U16(1)+U8(group)+U8(ch) = 5 bytes, then 61B header
        Check.Equal(34567u, BinaryPrimitives.ReadUInt32LittleEndian(mode1.AsSpan(5 + Client110EntryPackets.Mode1FameOffset, 4)));

        byte[] roster = Client110EntryPackets.Roster([view with { ShowcasePosition = 2 }]);
        // Roster tail: 80B entry tail + 10B roster footer (U8(1)+U8(0)+U32(0)+U32(0))
        int rosterTailStart = roster.Length - 10 - Client110EntryPackets.RosterEntryTailBytes;
        Check.Equal((byte)2, roster[rosterTailStart + Client110EntryPackets.RosterShowcaseOffset]);
        Check.Equal(34567u, BinaryPrimitives.ReadUInt32LittleEndian(roster.AsSpan(rosterTailStart + Client110EntryPackets.RosterFameOffset, 4)));

        byte[] n2265 = Client110EntryPackets.FameUpdate(1, 34567, 1234);
        Check.Equal(12, n2265.Length);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(n2265.AsSpan(0, 2)));
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(n2265.AsSpan(2, 2)));
        Check.Equal(34567u, BinaryPrimitives.ReadUInt32LittleEndian(n2265.AsSpan(4, 4)));
        Check.Equal(1234u, BinaryPrimitives.ReadUInt32LittleEndian(n2265.AsSpan(8, 4)));

        const string sampleEtc = """
            [info]
            [type]
            `title`
            [table]
            1 315 108 1068
            [/table]
            [/info]
            [correspond list]
            [type]
            `separate upgrade`
            [correspond type]
            `normal upgrade`
            [formula]
            1 2 8 13
            [/table]
            [/correspond list]
            [add equiped value]
            [equiped info]
            [target] 100120733 [/target]
            [condition] 100322828 [/condition]
            [fame value] 58
            [base fame value] 58
            [/equiped info]
            [equiped info]
            [target] 100322828 [/target]
            [condition] 100120733 [/condition]
            [fame value] 58
            [base fame value] 58
            [/equiped info]
            [equiped info]
            [target amalgam group] 5
            [base fame value] 350
            [/equiped info]
            [equiped info]
            [target amalgam group] 7
            [base fame value] 700
            [/equiped info]
            [equiped info]
            [target amalgam group] 15
            [base fame value] 650
            [/equiped info]
            [/add equiped value]
            """;
        var catalog = Client110FameCatalog.FromScriptText(sampleEtc);
        Check.Equal(1068, catalog.LookupTable("title", 108));
        Check.Equal(315, catalog.LookupTable("title", 1));
        Check.Equal(0, catalog.LookupTable("title", 999));
        Check.Equal(350, catalog.LookupAmalgamationGroupFame(5));
        Check.Equal(700, catalog.LookupAmalgamationGroupFame(7));
        Check.Equal(650, catalog.LookupAmalgamationGroupFame(15));
        Check.Equal(700, catalog.LookupAmalgamationGroupFame(18)); // built-in fallback

        LocalItemAsset MakeWorn(ushort slot, uint templateId, LocalItemKind kind, LocalAmalgamationState? fusion = null)
        {
            var raw = new byte[119];
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), templateId);
            return new LocalItemAsset(
                Guid.NewGuid(),
                new LocalItemTemplate(templateId, kind, 9, 64, slot, 1, 35, 105, 0xFFFF, new string('0', 64))
                {
                    WornSlotIsNative = true
                },
                1,
                3,
                slot,
                new LocalItemAttributes(1, 35) { Amalgamation = fusion },
                [.. raw],
                []);
        }

        var emptyStats = new LocalCharacterStats(ImmutableDictionary<string, long>.Empty);
        var baseChar = new LocalCharacter(1, 0, "FameHero", 0, 110, 1, 1, emptyStats, 38, 1, 500, 200, 5, 0, "")
        {
            Worn =
            [
                MakeWorn(12, 101001062u, LocalItemKind.Weapon),
                MakeWorn(14, 100090737u, LocalItemKind.Equipment),
                MakeWorn(21, 100301001u, LocalItemKind.Equipment)
            ]
        };
        uint baseFame = catalog.ComputeFame(null, baseChar);

        var fusedChar = baseChar with
        {
            Worn =
            [
                MakeWorn(12, 101001062u, LocalItemKind.Weapon, new LocalAmalgamationState(101001063u) { Group = 7 }),
                MakeWorn(14, 100090737u, LocalItemKind.Equipment, new LocalAmalgamationState(100090800u) { Group = 6 }),
                MakeWorn(21, 100301001u, LocalItemKind.Equipment, new LocalAmalgamationState(100301753u) { Group = 15 })
            ]
        };
        uint fusedFame = catalog.ComputeFame(null, fusedChar);
        Check.Equal(700u + 350u + 650u, fusedFame - baseFame);

        // Siroco target + condition bonus: single piece +58, two matching pieces (58+58)*2 = +232
        var sirocoSingle = baseChar with
        {
            Worn =
            [
                MakeWorn(12, 101001062u, LocalItemKind.Weapon),
                MakeWorn(14, 100090737u, LocalItemKind.Equipment, new LocalAmalgamationState(100120733u)),
                MakeWorn(21, 100301001u, LocalItemKind.Equipment)
            ]
        };
        Check.Equal(58u, catalog.ComputeFame(null, sirocoSingle) - baseFame);

        var sirocoPair = baseChar with
        {
            Worn =
            [
                MakeWorn(12, 101001062u, LocalItemKind.Weapon),
                MakeWorn(14, 100090737u, LocalItemKind.Equipment, new LocalAmalgamationState(100120733u)),
                MakeWorn(21, 100301001u, LocalItemKind.Equipment, new LocalAmalgamationState(100322828u))
            ]
        };
        Check.Equal(232u, catalog.ComputeFame(null, sirocoPair) - baseFame);
        return Task.CompletedTask;
    }

    private static Task Client110RelaxedTownAndTransportUnlock()
    {
        var towns = new Dictionary<ushort, string>
        {
            [38] = """
                [area]
                0 `elvenguard_0.map`
                [permission]
                [need level] 1
                [/permission]
                [/area]
                [area]
                1 `seriaroom.map`
                `[gate]` 450 210
                [permission]
                [need level] 1
                [/permission]
                [/area]
                [area]
                5 `deathvalley.map`
                [permission]
                [need level] 15
                [need quest] 3279 [/need quest]
                [/permission]
                [/area]
                """,
            [39] = """
                [area]
                0 `hendonmyre_0.map`
                [permission]
                [need level] 1
                [need quest] 3156 [/need quest]
                [/permission]
                [/area]
                """,
            [76] = """
                [area]
                0 `philasia_0.map`
                [permission]
                [need level] 95
                [need quest] 13595 [/need quest]
                [/permission]
                [/area]
                """,
            [139] = """
                [area]
                0 `vahait_0.map`
                [permission]
                [need level] 100
                [level acc enter force level] 105 110
                [need quest] 13433 [/need quest]
                [/permission]
                [/area]
                """,
            [177] = """
                [area]
                0 `whitecloud_0.map`
                [permission]
                [need level] 110
                [need quest] 21166 [/need quest]
                [off quest] 21185 [/off quest]
                [/permission]
                [/area]
                """,
            [168] = """
                [area]
                1 `cheongyeon_1.map`
                [permission]
                [need level] 110
                [need quest] 21191 [/need quest]
                [/permission]
                [/area]
                """
        };

        var maps = new Dictionary<string, string>
        {
            ["map/seriaroom.map"] = """
                [town movable area]
                100 100 50 50 38 0
                [/town movable area]
                [town movable area with animation]
                [movable area]
                [is seria room warp] 1
                [/movable area]
                [/town movable area with animation]
                """,
            ["map/elvenguard_0.map"] = """
                [town movable area]
                100 100 50 50 38 1
                200 100 50 50 38 5
                [/town movable area]
                """,
            ["map/deathvalley.map"] = """
                [town movable area]
                100 100 50 50 38 0
                [/town movable area]
                """,
            ["map/hendonmyre_0.map"] = """
                [town movable area]
                100 100 50 50 38 1
                [/town movable area]
                """,
            ["map/philasia_0.map"] = """
                [teleport area option]
                `dock` 100 100 0 0 `airship` 200 200 0 0
                [/teleport area option]
                """,
            ["map/vahait_0.map"] = "",
            ["map/whitecloud_0.map"] = """
                [town movable area]
                100 100 50 50 38 1
                [/town movable area]
                """,
            ["map/cheongyeon_1.map"] = ""
        };

        const string xui = """
            <ROOT>
              <CNButton ID="STR:TeleportBtn2" townIndex="NUM:39" areaIndex="NUM:0" requireLevel="NUM:1" clearQuest="NUM:10100" townXPos="NUM:600" townYPos="NUM:250" townAreaWidth="NUM:100" townAreaHeight="NUM:100" />
              <CNButton ID="STR:TeleportBtn5" townIndex="NUM:76" areaIndex="NUM:0" requireLevel="NUM:95" clearQuest="NUM:13595" townXPos="NUM:400" townYPos="NUM:200" townAreaWidth="NUM:100" townAreaHeight="NUM:100" />
            </ROOT>
            """;

        const string dock = """
            [dock system]
            [open questindex condition] 3329
            [portal system]
            [slide index] 0
            [phase shift]
            1 6352 9 5 21166 14
            [/phase shift]
            [portal region]
            [region index] 1
            [portal area] 139 0 1300 240
            [open questindex condition] 13434
            [open level condition] 100
            [phase shift dock info]
            5
            [hide]
            [/phase shift dock info]
            [/portal region]
            [portal region]
            [forwarding slide index] 1 15
            [open questindex condition] 21166
            [open level condition] 1
            [/portal region]
            [/portal system]
            [portal system]
            [slide index] 1
            [phase shift]
            1 21185 13
            [/phase shift]
            [portal region]
            [region index] 15
            [portal area] 168 1 1900 300
            [open questindex condition] 21191
            [open level condition] 110
            [/portal region]
            [/portal system]
            [/dock system]
            """;

        const string board = """
            [dock system]
            [portal system]
            [portal region]
            [slot index] 0
            [portal area] 139 0 1300 240
            [open questindex condition] 13433
            [open level condition] 100
            [lv acc open level condition] 97
            [/portal region]
            [/portal system]
            [/dock system]
            """;

        var routes = LocalTownRoutes.ParseCatalog(towns, maps, xui: xui, dock: dock, board: board, isClient110: true);
        var menuGaps = routes.CatalogGaps.Where(g => g.Reason.Contains("Transport menu is closed", StringComparison.Ordinal)).ToArray();
        Check.True(menuGaps.Length == 0,
            "110CN multi-slide dock/board must parse cleanly: " + string.Join("; ", menuGaps.Select(g => $"{g.Path}: {g.Reason}")));

        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 1000, ["mp_max"] = 1000, ["strength"] = 100, ["vitality"] = 100,
            ["intelligence"] = 100, ["spirit"] = 100, ["fire_resistance"] = 0, ["water_resistance"] = 0,
            ["dark_resistance"] = 0, ["light_resistance"] = 0, ["inventory_limit"] = 10000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 10000
        }.ToImmutableDictionary());
        var char110 = new LocalCharacter(1, 0, "Hero110", 0, 110, 1, 1, stats, 38, 1, 450, 210, 5, 0, "");
        var char10 = new LocalCharacter(2, 1, "Hero10", 0, 10, 1, 1, stats, 38, 1, 450, 210, 5, 0, "");

        // Strict mode (default): missing quest blocks HendonMyre / DeathValley / SeriaWarp / Dock
        Check.True(!routes.AllowsPosition(char110, new(39, 0, 200, 200, 5)));
        Check.True(!routes.AllowsPosition(char110, new(38, 5, 200, 200, 5)));
        Check.True(!routes.AllowsSeriaWarp(char110, new(38, 1, 450, 210, 5), new(39, 0, 620, 270, 5), 5));
        // ForceLevelMin (105..110) already allows Vahait for lv110 even in strict mode
        Check.True(routes.AllowsPosition(char110, new(139, 0, 200, 200, 5)));

        // Relaxed 110CN mode: admits level-qualified areas, warps, and multi-slide dock destinations
        routes.RelaxedClient110QuestGates = true;
        Check.True(routes.AllowsPosition(char110, new(39, 0, 200, 200, 5)));
        Check.True(routes.AllowsPosition(char110, new(38, 5, 200, 200, 5)));
        Check.True(routes.AllowsPosition(char110, new(177, 0, 200, 200, 5)));
        Check.True(routes.AllowsPosition(char110, new(168, 1, 200, 200, 5)));
        Check.True(routes.AllowsSeriaWarp(char110, new(38, 1, 450, 210, 5), new(39, 0, 620, 270, 5), 5));
        Check.True(routes.AllowsSeriaWarp(char110, new(38, 1, 450, 210, 5), new(76, 0, 420, 220, 6), 6));
        Check.True(routes.AllowsTransition(char110 with { Town = 76, Area = 0 }, new(76, 0, 420, 220, 5), new(139, 0, 1300, 240, 5)));
        Check.True(routes.AllowsTransition(char110 with { Town = 76, Area = 0 }, new(76, 0, 420, 220, 5), new(168, 1, 1900, 300, 5)));

        // Level gate still enforced even in relaxed mode
        Check.True(!routes.AllowsPosition(char10, new(38, 5, 200, 200, 5)));
        Check.True(!routes.AllowsPosition(char10, new(76, 0, 200, 200, 5)));

        // Active quest is not force-bypassed (lets player complete active quest normally)
        var active3279 = char110 with
        {
            Gameplay = char110.Gameplay with
            {
                Quests = char110.Gameplay.Quests with
                {
                    Active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(3279, new LocalActiveQuest("hunt", [1u], []))
                }
            }
        };
        Check.True(!routes.AllowsPosition(active3279, new(38, 5, 200, 200, 5)));

        // 110CN [off quest] town (WhiteCloudValley Town 177 quest 21185): clearing 21185 closes new external entry,
        // but must not trap a character already standing inside Town 177 (allows C35/C623 movement, C36 exit, C4 RoomEntry, C462 aura teleport).
        var auraHash = new string('B', 64);
        var auraTpl = new LocalSpecialTemplate(90001, LocalSpecialItemKind.Avatar, 9, 1, 1, ushort.MaxValue, auraHash);
        var auraItem = new LocalSpecialAsset(Guid.NewGuid(), auraTpl, 3, 9, new(1234567, 45), new byte[153].ToImmutableArray(),
            new LocalAvatarDetail(Guid.NewGuid(), [], [], 0));
        var cleared21185 = char110 with
        {
            Town = 177, Area = 0, X = 200, Y = 200, Direction = 5, Revision = 1,
            Gameplay = char110.Gameplay with
            {
                Initialized = true,
                Progression = char110.Gameplay.Progression with { Hp = 1000 },
                SpecialAssets = new([auraItem]),
                Quests = char110.Gameplay.Quests with
                {
                    Cleared = ImmutableDictionary<ushort, byte>.Empty.Add(21166, 1).Add(21185, 1)
                }
            }
        };
        var outside21185 = cleared21185 with { Town = 38, Area = 1, X = 450, Y = 210 };
        Check.True(!routes.AllowsPosition(outside21185, new(177, 0, 200, 200, 5)), "External re-entry to a closed [off quest] town stays blocked");
        Check.True(routes.AllowsMovement(cleared21185, new(177, 0, 260, 220, 5)), "In-town C35/C623 movement inside an occupied [off quest] town must stay open");
        Check.True(routes.AllowsTransition(cleared21185, new(177, 0, 200, 200, 5), new(38, 1, 450, 210, 5)), "Leaving an occupied [off quest] town to Seria room must succeed");
        Check.True(routes.RoomEntry(cleared21185) is not null, "Reconnect RoomEntry from an occupied [off quest] town must succeed");
        Check.True(routes.AllowsPosition(cleared21185, LocalTownRules.Point(cleared21185)), "Occupied [off quest] town position must pass C4 selection AllowsPosition");
        var cleared21185WithStaleReturn = cleared21185 with { RoomReturnPoint = new(177, 0, 200, 200, 5) };
        var fallbackExit = routes.LoginRoomReturnPoint(cleared21185WithStaleReturn);
        Check.True(fallbackExit is not null && fallbackExit.Town == 38 && fallbackExit.Area == 0,
            "Stale [off quest] RoomReturnPoint must fall back to default Seria exit on C4 selection");
        Check.True(routes.AllowsPosition(cleared21185WithStaleReturn, fallbackExit!),
            "Fallback Seria exit from stale [off quest] RoomReturnPoint must be allowed");
        var inRoomWithStaleReturn = cleared21185WithStaleReturn with { Town = 38, Area = 1, X = 450, Y = 210 };
        Check.True(routes.ResolveTransition(inRoomWithStaleReturn, new(38, 1, 450, 210, 5), fallbackExit!) is not null,
            "Exiting Seria room with a stale [off quest] RoomReturnPoint must succeed via default exit");
        var ownerId = Guid.NewGuid();
        var acct177 = new LocalAccountSnapshot("local", ownerId, 1, LocalEntryPhase.TownReady, [cleared21185], cleared21185);
        var assets177 = new LocalAssetsSnapshot(ownerId, 1, cleared21185.Id, 1, []);
        var auraDef = new LocalAuraTeleportDefinition(90001, auraHash, 3, 60000, [new(168, 1, 1417, 287, 5)], new string('C', 64));
        var auraPlan = LocalTeleportRules.PlanAura(acct177, assets177,
            new LocalTeleportCommand(1, 0, 0, 0, 168, 1, 1417, 287) { NativeMode = 3 },
            auraDef, 1700000000000L, routes);
        Check.Equal((ushort)168, auraPlan.Character.Town);
        Check.Equal((ushort)1, auraPlan.Character.Area);
        // 100-cap strict mode retains the original closed [off quest] behavior outside Town 82.
        routes.RelaxedClient110QuestGates = false;
        Check.True(!routes.AllowsMovement(cleared21185, new(177, 0, 260, 220, 5)));
        Check.True(!routes.AllowsPosition(cleared21185, LocalTownRules.Point(cleared21185)));
        routes.RelaxedClient110QuestGates = true;

        // CollectUnlockQuestIds + BuildClearedQuestIds integration
        var prevResolver = Client110QuestsCommerceModule.TownUnlockQuestIdsResolver;
        try
        {
            Client110QuestsCommerceModule.TownUnlockQuestIdsResolver = level => routes.CollectUnlockQuestIds(level);
            // This synthetic town fixture contains no corresponding quests. Only proven
            // legacy flags may be supplemented; actual current quests have separate coverage.
            var legacyQuestCatalog = new StaticQuestCatalog([]);
            var cleared110 = Client110QuestsCommerceModule.BuildClearedQuestIds(char110, unlockSpecialChannelQuests: true, legacyQuestCatalog);
            Check.True(cleared110.Contains(3156u), "HendonMyre quest 3156 must be unlocked");
            Check.True(cleared110.Contains(3279u), "DeathValley quest 3279 must be unlocked");
            Check.True(cleared110.Contains(10100u), "Seria warp quest 10100 must be unlocked");
            Check.True(cleared110.Contains(13595u), "Philasia quest 13595 must be unlocked");
            Check.True(cleared110.Contains(3329u), "Dock open quest 3329 must be unlocked");
            Check.True(cleared110.Contains(21191u), "CheongYeon quest 21191 must be unlocked");

            var clearedActive = Client110QuestsCommerceModule.BuildClearedQuestIds(active3279, unlockSpecialChannelQuests: true, legacyQuestCatalog);
            Check.True(!clearedActive.Contains(3279u), "Active quest must not be injected as cleared in N342");

            var clearedStrict = Client110QuestsCommerceModule.BuildClearedQuestIds(char110, unlockSpecialChannelQuests: false);
            Check.True(!clearedStrict.Contains(3156u), "Strict mode must not inject town unlock quests");
        }
        finally
        {
            Client110QuestsCommerceModule.TownUnlockQuestIdsResolver = prevResolver;
        }
        return Task.CompletedTask;
    }

    private static Task Client110WarpGateV2AndGiftBoxExtensions()
    {
        // 1. warpgatebuttonlist.cos: exact point (width=0,height=0) for 78/0 and rect for 168/1 + Wahrheit 139/0 -> 140/0
        var towns = new Dictionary<ushort, string>
        {
            [38] = "[area]\n0 `elven.map`\n[permission]\n[need level] 1\n[/permission]\n[/area]\n[area]\n1 `room.map`\n`[gate]` 450 210\n[permission]\n[need level] 1\n[/permission]\n[/area]",
            [78] = "[area]\n0 `airship_pub.map`\n[permission]\n[need level] 94\n[need quest] 12122 [/need quest]\n[/permission]\n[/area]",
            [168] = "[area]\n1 `cheongyeon.map`\n[permission]\n[need level] 110\n[need quest] 21191 [/need quest]\n[/permission]\n[/area]",
            [139] = "[area]\n0 `vahait.map`\n[permission]\n[need level] 100\n[/permission]\n[/area]",
            [140] = "[area]\n0 `noblesse.map`\n[permission]\n[need level] 96\n[need quest] 13435 [/need quest]\n[/permission]\n[/area]"
        };
        var maps = new Dictionary<string, string>
        {
            ["map/room.map"] = "[town movable area]\n100 100 50 50 38 0\n[/town movable area]\n[town movable area with animation]\n[movable area]\n[is seria room warp] 1\n[/movable area]\n[/town movable area with animation]",
            ["map/elven.map"] = "[town movable area]\n100 100 50 50 38 1\n[/town movable area]",
            ["map/airship_pub.map"] = "",
            ["map/cheongyeon.map"] = "",
            ["map/vahait.map"] = "",
            ["map/noblesse.map"] = ""
        };
        const string warpButtons = """
            [button list]
             [button]
              13 <4::warp_portal_name_10> 107 <4::warp_portal_tooltip_10> 1 -1 168 1 980 300 80 80 110 -1 21191
             [/button]
             [button]
              12 <4::airship_warp_portal_name> 96 <4::airship_warp_portal_tooltip> 1 -1 78 0 940 310 0 0 94 -1 12122
             [/button]
            [/button list]
            [wahrheit button list]
             [button]
              0 <4::wahrheit_warp_portal_name_0> 71 <4::wahrheit_warp_portal_tooltip_0> 0 -1 140 0 200 320 0 0 96 -1 13435
             [/button]
            [/wahrheit button list]
            """;
        const string dungeonGuide = """
            [contents guide info group]
             [icon name] <20::New_contents_guide_category_10>
             [contents guide info]
              [dungeon index] 100003295
              [move town area on click] 78 0 935 309
              [open condition level] 110
             [/contents guide info]
             [contents guide info]
              [move town area on click] 168 1 940 300
              [open condition level] 110
              [open condition quest] 6170
             [/contents guide info]
             [contents guide info]
              [open window on click] `channel`
              [move channel with town on click] 88 168 1 941 300
              [open condition level] 110
             [/contents guide info]
            [/contents guide info group]
            [contents guide info group]
             [icon name] <20::New_contents_guide_category_12>
             [contents guide info]
              [move town area on click] 78 0 937 309
              [open condition level] 110
             [/contents guide info]
            [/contents guide info group]
            """;
        var routes = LocalTownRoutes.ParseCatalog(towns, maps, isClient110: true, warpButtons: warpButtons, dungeonGuide: dungeonGuide);
        routes.RelaxedClient110QuestGates = true;
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 1000, ["mp_max"] = 1000, ["strength"] = 100, ["vitality"] = 100,
            ["intelligence"] = 100, ["spirit"] = 100, ["fire_resistance"] = 0, ["water_resistance"] = 0,
            ["dark_resistance"] = 0, ["light_resistance"] = 0, ["inventory_limit"] = 10000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 10000
        }.ToImmutableDictionary());
        var char110 = new LocalCharacter(1, 0, "Hero110", 0, 110, 1, 1, stats, 38, 1, 450, 210, 5, 0, "");

        Check.True(routes.AllowsSeriaWarp(char110, new(38, 1, 973, 234, 5), new(78, 0, 940, 310, 5), 5), "Exact point 78/0 (940,310) warp must succeed");
        Check.True(!routes.AllowsSeriaWarp(char110, new(38, 1, 973, 234, 5), new(78, 0, 941, 310, 5), 5), "Off-point 78/0 (941,310) must fail exact match");
        var guide = Client110EntryPackets.ReadTownChangeRequest(
            Convert.FromHexString("4E00000000000000A703350105260000000100000000000005"));
        var source = new LocalTownPoint((ushort)guide.PreviousTown, guide.PreviousArea, 973, 234, 5);
        var destination = new LocalTownPoint((ushort)guide.Town, guide.Area, guide.X, guide.Y, guide.Direction);
        var guideKind = guide.CanonicalSeriaWarpKind;
        Check.True(routes.AllowsSeriaWarp(char110, source, destination, guideKind), "The captured dungeon-guide C36 must reach Erlox");
        Check.True(!routes.AllowsSeriaWarp(char110, source, destination with { X = 936 }, guideKind));
        Check.True(routes.AllowsSeriaWarp(char110, source, destination with { X = 937 }, guideKind), "Normal/advanced dungeon guide categories (12/13) are also admitted");
        Check.True(!routes.AllowsSeriaWarp(char110, source, destination with { Direction = 6 }, guideKind));
        Check.True(!routes.AllowsSeriaWarp(char110, source, destination, 6));
        Check.True(!routes.AllowsSeriaWarp(char110 with { Level = 109 }, source, destination, guideKind));
        Check.True(!routes.AllowsSeriaWarp(char110 with { Town = 78, Area = 0 }, destination, source, guideKind));
        Check.True(routes.AllowsSeriaWarp(char110, source with { Area = 0 }, destination, guideKind),
            "The guide can move a character from another valid town area");
        Check.True(!routes.AllowsSeriaWarp(char110, source with { Area = 2 }, destination, guideKind),
            "The guide cannot move a character from an unknown town area");
        routes.RelaxedClient110QuestGates = false;
        Check.True(!routes.AllowsSeriaWarp(char110, source, destination, guideKind));
        var qualifiedGuideCharacter = char110 with
        {
            Gameplay = char110.Gameplay with
            {
                Quests = char110.Gameplay.Quests with { Cleared = ImmutableDictionary<ushort, byte>.Empty.Add(12122, 1) }
            }
        };
        Check.True(routes.AllowsSeriaWarp(qualifiedGuideCharacter, source, destination, guideKind));
        routes.RelaxedClient110QuestGates = true;
        var questDestination = new LocalTownPoint(168, 1, 940, 300, 5);
        Check.True(!routes.AllowsSeriaWarp(char110, source, questDestination, guideKind));
        qualifiedGuideCharacter = qualifiedGuideCharacter with
        {
            Gameplay = qualifiedGuideCharacter.Gameplay with
            {
                Quests = qualifiedGuideCharacter.Gameplay.Quests with
                {
                    Cleared = qualifiedGuideCharacter.Gameplay.Quests.Cleared.Add(6170, 1)
                }
            }
        };
        Check.True(routes.AllowsSeriaWarp(qualifiedGuideCharacter, source, questDestination, guideKind));
        Check.True(!routes.AllowsSeriaWarp(qualifiedGuideCharacter, source, questDestination with { X = 941 }, guideKind));
        Check.True(routes.AllowsSeriaWarp(char110, new(38, 1, 973, 234, 5), new(168, 1, 1015, 354, 5), 5), "Rect 168/1 (1015,354) warp must succeed");
        Check.True(routes.AllowsSeriaWarp(char110 with { Town = 139, Area = 0 }, new(139, 0, 500, 250, 5), new(140, 0, 200, 320, 5), 5), "Wahrheit 139/0 -> 140/0 warp must succeed");
        var unlocks = routes.CollectUnlockQuestIds(110);
        Check.True(unlocks.Contains(12122u) && unlocks.Contains(21191u) && unlocks.Contains(13435u), "Warpgate v2 quests must be collected");

        // 2. 110CN gift box parser accepts usable expired item, max mythology grade, recommend, booster equipment separate, single category count
        var boxTemplate = new LocalItemTemplate(10345210, LocalItemKind.Stackable, 65, 120, 0, 1000, 0, 1, ushort.MaxValue, "h");
        var equipTemplate = new LocalItemTemplate(100051141, LocalItemKind.Weapon, 9, 64, 12, 1, 35, 105, ushort.MaxValue, "eh");
        const string box110Script = """
            [name]
            `TestBox`
            [stackable type]
            `[booster selection]` 0
            [action type]
            `[create random option level]` 200 4 9
            [/action type]
            [usable expired item]
            [booster category num]
            4
            [booster selection num]
            1
            [booster select category]
            0 0
            [booster equipment upgrade]
            11
            [booster equipment separate]
            7
            [booster equipment grade]
            6
            [max mythology grade]
            [recommend]
            1 100051141
            [equipment]
            100051141 1
            [/equipment]
            [/booster select category]
            """;
        var parsed = LocalPvfGiftBoxCatalog.Parse(boxTemplate, box110Script,
            (id, count, _) => new LocalGiftBoxReward(id, count, equipTemplate) { AttachType = 1 },
            resolveSpecial: null, isClient110: true);
        Check.Equal(1, parsed.Categories.Length);
        Check.True(parsed.Categories[0].UnavailableReason is null, "110CN gift category must have no unavailable reason");
        Check.Equal((byte)7, parsed.Categories[0].Rewards[0].Forge);
        Check.Equal((byte)11, parsed.Categories[0].Rewards[0].Upgrades[0].Level);
        Check.True(LocalPvfGiftBoxCatalog.TryParseOneShotBoxKey("`[one shot equipment box]` 230", out uint parsedKey) && parsedKey == 230u);
        return Task.CompletedTask;
    }

    private static async Task Client110QuestManualNoti21AndLevel100PrerequisiteBridging()
    {
        // 1. Wire encoding of 110CN NOTI 21 supports IDs up to 39999 while 100-cap retains <30000 boundary.
        byte[] n21Wire = Client110QuestPackets.AvailableQuests(110, [35000, 674, 12876, 12313]);
        var parsed21 = DecodeAvailableQuestIds(n21Wire);
        Check.Equal((byte)110, parsed21.Level);
        Check.Equal("674,12313,12876,35000", string.Join(",", parsed21.Ids));
        Check.Throws<ProtocolException>(() => LocalQuestsPackets.Available(100, [35000]));
        Check.Throws<ProtocolException>(() => Client110QuestPackets.AvailableQuests(110, [40000]));

        // 2. Build synthetic 110CN quest catalog containing slot quests (674->649, 675->650, 2635->2636),
        //    Lv110 epic root (12876 pre 12422), and 3rd awakening chain (12167 -> 12301 -> 12313 -> 6420).
        static LocalQuestDefinition MakeQuest(
            ushort id,
            byte minLevel,
            string grade,
            LocalQuestKind kind,
            ImmutableArray<ImmutableArray<ushort>> required,
            int advancementChain = 0,
            LocalQuestAwakening? awakening = null)
            => new(
                Id: id,
                Kind: kind,
                Subtype: 0,
                Data: [1],
                Hash: $"hash-{id}",
                MinimumLevel: minLevel,
                MaximumLevel: 110,
                Job: -1,
                Grow: -1,
                GrowNumber: -1,
                Grade: grade,
                Parent: 0,
                Required: required,
                Answers: [],
                Collisions: [],
                Targets: [],
                NonTargets: [],
                Children: [],
                Materials: [],
                Rewards: [],
                AwakeningAward: awakening)
            {
                AdvancementChain = advancementChain
            };

        var questDefs = new LocalQuestDefinition[]
        {
            MakeQuest(674, 60, "side", LocalQuestKind.MeetNpc, []),
            MakeQuest(649, 60, "side", LocalQuestKind.MeetNpc, [[674]]),
            MakeQuest(675, 65, "side", LocalQuestKind.MeetNpc, []),
            MakeQuest(2635, 90, "side", LocalQuestKind.MeetNpc, []),
            MakeQuest(12167, 96, "epic", LocalQuestKind.MeetNpc, [[9999]]),
            MakeQuest(12301, 97, "epic", LocalQuestKind.MeetNpc, [[12167]]),
            MakeQuest(12313, 100, "achievement", LocalQuestKind.MeetNpc, [[12301]], advancementChain: 4),
            MakeQuest(6420, 100, "achievement", LocalQuestKind.MeetNpc, [[12313]], advancementChain: 4),
            MakeQuest(12422, 99, "epic", LocalQuestKind.MeetNpc, [[9998]]),
            MakeQuest(12876, 100, "epic", LocalQuestKind.MeetNpc, [[12422]])
        };
        var catalog110 = new SyntheticQuestCatalog(questDefs, tolerateCrossVersion: true);
        var catalog100 = new SyntheticQuestCatalog(questDefs, tolerateCrossVersion: false);

        var stats = MinimalFullStats();
        var lv110Char = new LocalCharacter(1, 0, "Awak2Hero", 0, 110, 0, 1, stats, 38, 1, 561, 234, 0, 0, "")
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = LocalProgressionState.Empty with { GrowType = 0x23, Experience = 1_000_000 }
            }
        };

        // Before bridging: slot quests are available, Lv110 epic 12876 and 3rd awakening 12313 are blocked by prerequisites.
        var availBefore = Client110QuestsCommerceModule.BuildAvailableQuestIds(lv110Char, catalog110);
        Check.True(availBefore.Contains((ushort)674) && availBefore.Contains((ushort)675) && availBefore.Contains((ushort)2635),
            "Slot quests 674/675/2635 must be available once NOTI 21 is computed");
        Check.True(!availBefore.Contains((ushort)12876) && !availBefore.Contains((ushort)12313),
            "12876 and 12313 should be blocked before prerequisite bridging");

        // 3. Level capsule rules: 100-cap capsule leaves cleared untouched; 110CN capsule bridges 12167/12301/12422.
        var lv1Char = lv110Char with
        {
            Level = 1,
            Gameplay = lv110Char.Gameplay with { Progression = LocalProgressionState.Empty with { GrowType = 0x03, Experience = 0 } }
        };
        var prog100 = new SyntheticProgressionCatalog(maxLevel: 100);
        var prog110 = new SyntheticProgressionCatalog(maxLevel: 110);
        var skills = new SyntheticSkillCatalog();

        var cap100 = LocalLevel100CapsuleRules.Use(lv1Char, 100, 0, prog100, skills);
        Check.Equal((byte)100, cap100.Level);
        Check.True(!cap100.Gameplay.Quests.Cleared.ContainsKey(12422) && !cap100.Gameplay.Quests.Cleared.ContainsKey(12301),
            "100-cap level capsule must not inject 110CN prerequisite quests");

        var cap110 = LocalLevel100CapsuleRules.Use(lv1Char, 110, 0, prog110, skills);
        Check.Equal((byte)110, cap110.Level);
        Check.True(cap110.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)12167) == 1
            && cap110.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)12301) == 1
            && cap110.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)12422) == 1,
            "110CN level 110 capsule must bridge 12167/12301/12422");
        // Keep the explicit capsule's completion flags, but use the original
        // second-awakening stage to test the not-yet-finished awakening offer.
        var bridged=cap110 with {Gameplay=cap110.Gameplay with {Progression=lv110Char.Gameplay.Progression}};
        var availAfter=Client110QuestsCommerceModule.BuildAvailableQuestIds(bridged,catalog110);
        Check.True(availAfter.Contains((ushort)12876)&&availAfter.Contains((ushort)12313),
            "Explicit capsule completion still opens the Lv110 story and awakening prerequisites");

        // 4. End-to-end QuestHandler C34 completing slot quest 649 emits N21 AND N2 Mode0/Mode1 with updated EquipmentSlotMask (0x01),
        //    and C1422/C1449 past quests handler responds cleanly.
        var active649Char = bridged with
        {
            Gameplay = bridged.Gameplay with
            {
                Quests = bridged.Gameplay.Quests with
                {
                    Cleared = bridged.Gameplay.Quests.Cleared.SetItem(674, 1),
                    Active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty
                        .Add(649, new LocalActiveQuest("hash-649", [0u], [], NpcMet: true))
                }
            }
        };
        var accountBefore = LocalAccountSnapshot.Empty(Guid.NewGuid()) with
        {
            Phase = LocalEntryPhase.TownReady,
            Selected = active649Char,
            Characters = [active649Char]
        };
        var completed649Char = active649Char with
        {
            Gameplay = active649Char.Gameplay with
            {
                Quests = active649Char.Gameplay.Quests with
                {
                    Active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty,
                    Cleared = active649Char.Gameplay.Quests.Cleared.SetItem(649, 1)
                }
            }
        };
        var accountAfter = accountBefore with { Selected = completed649Char, Characters = [completed649Char] };
        var emptyAssets = new LocalAssetsSnapshot(accountBefore.OwnerGuid, accountBefore.Epoch, active649Char.Id, 1, []);

        var session = new GameSession(16, new DelegateExecutor((cmd, ctx, _) =>
        {
            if (cmd is LocalQuestCompleteCommand c34)
            {
                return ValueTask.FromResult(new CommandEffect("LocalQuests",
                    new LocalGameplayOutcome(LocalGameplayStatus.Completed, accountAfter, emptyAssets, QuestId: c34.Id, Apply: true)));
            }
            if (cmd is LocalPastQuestsCommand past)
            {
                return ValueTask.FromResult(new CommandEffect("LocalPastQuests",
                    new LocalGameplayOutcome(LocalGameplayStatus.Completed, accountAfter, emptyAssets, Apply: true)));
            }
            return ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(accountBefore, emptyAssets)));
        }));
        await using (session)
        {
            await session.SubmitAsync(new SeedCommand(), CancellationToken.None);
            var sent = new List<WirePacket>();
            var ctx = new RouteContext(session, (raw, _) =>
            {
                sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask)
            {
                Client110Bridge = true,
                NativeChannelInformation = true
            };

            var handlers = Client110QuestsCommerceModule.BuildCommandHandlers(catalog110, unlockSpecialChannelQuests: true);
            Check.True(handlers.ContainsKey(1422) && handlers.ContainsKey(1449), "110CN quest module must register C1422/C1449 past quests");

            byte[] c34Body = new PacketWriter(10).U16(34).U16(649).U16(0).U16(0).U16(0).Bytes();
            var c34Packet = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 34, 1, c34Body),
                TransportKind.Game, PacketDirection.ClientToServer);
            await handlers[34].HandleAsync(c34Packet, ctx, CancellationToken.None);

            Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110QuestPackets.AvailableQuestsOpcode),
                "C34 quest completion must emit NOTI 21");
            Check.True(sent.Count(p => p.Class == 0 && p.Opcode == 2) >= 2,
                "Completing slot-unlock quest 649 must emit N2 Mode0 and Mode1 so client unlocks auxiliary slot immediately");

            // C1422 preview -> ACK 1422 [1]; C1449 complete -> N561 + N21 + N342
            sent.Clear();
            var c1422Packet = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 1422, 2, new byte[4]),
                TransportKind.Game, PacketDirection.ClientToServer);
            await handlers[1422].HandleAsync(c1422Packet, ctx, CancellationToken.None);
            var ack1422 = sent.Single();
            Check.Equal((byte)1, ack1422.Class);
            Check.Equal((ushort)1422, ack1422.Opcode);
            Check.Bytes([1], ack1422.Body);

            sent.Clear();
            var c1449Packet = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 1449, 3, []),
                TransportKind.Game, PacketDirection.ClientToServer);
            await handlers[1449].HandleAsync(c1449Packet, ctx, CancellationToken.None);
            Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ClearedQuestsOpcode), "C1449 must emit N342");
            Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ActiveQuestsOpcode), "C1449 must emit N561");
            Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110QuestPackets.AvailableQuestsOpcode), "C1449 must emit N21");
        }
    }

    private static async Task Client110PastQuestsRestoreClearedCacheAfterEmptyActiveList()
    {
        var quest = LocalQuestCatalog.Parse(3155, LocalGameplayRulesTests.MeetNpc, retainUnsupportedEligibility: false, isClient110: true);
        var catalog = new SyntheticQuestCatalog([quest], tolerateCrossVersion: false);
        var character = new LocalCharacter(1, 0, "PastRefresh", 0, 100, 0, 0,
            new(ImmutableDictionary<string, long>.Empty), 38, 1, 561, 234, 5, 0, "SYNTHETIC")
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Quests = LocalQuestState.Empty with { Cleared = ImmutableDictionary<ushort, byte>.Empty.Add(3155, 1) }
            }
        };
        foreach (ushort opcode in new ushort[] { 1449, Client110QuestPackets.QuestSkipByButtonOpcode })
        foreach (var status in new[] { LocalGameplayStatus.Completed, LocalGameplayStatus.Unchanged, LocalGameplayStatus.PersistenceFailure })
        {
            var account = LocalAccountSnapshot.Empty(Guid.NewGuid()) with
                { Phase = LocalEntryPhase.TownReady, Selected = character, Characters = [character] };
            var assets = new LocalAssetsSnapshot(account.OwnerGuid, account.Epoch, character.Id, character.Revision, []);
            await using var session = new GameSession(8, new DelegateExecutor((command, _, _) =>
                ValueTask.FromResult(command is SeedCommand
                    ? new CommandEffect("Seed", new SeedOutcome(account, assets))
                    : new CommandEffect("LocalPastQuests", new LocalGameplayOutcome(status, account, assets, Apply: true)))));
            await session.SubmitAsync(new SeedCommand(), default);
            var sent = new List<WirePacket>();
            var context = new RouteContext(session, (raw, _) =>
            {
                sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
            var handlers = Client110QuestsCommerceModule.BuildCommandHandlers(catalog);
            byte[] request = opcode == 1449 ? [] : new PacketWriter(12).U32(1).U32(3155).U32(3155).Bytes();
            await handlers[opcode].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, 19, false, request, []), context, default);

            var notices = sent.Where(packet => packet.Class == 0).ToArray();
            Check.True(sent.Count(packet => packet.Class == 1) == (opcode == Client110QuestPackets.QuestSkipByButtonOpcode ? 1 : 0),
                "C1726 retains its existing ACK and C1449 has no invented ACK");
            if (status == LocalGameplayStatus.PersistenceFailure)
            {
                Check.True(notices.Length == 0, "A failed skip must not publish a successful quest refresh");
                continue;
            }
            Check.True(notices.Select(packet => packet.Opcode).SequenceEqual(new ushort[] { 561, 21, 342 }),
                "Empty N561 clears the native completed lookup; N342 must restore it after the other quest lists");
            Check.Bytes(new byte[12], notices[0].Body);
            Check.Bytes(new PacketWriter(12).U32(2).U32(3155).U32(8734).Bytes(), notices[2].Body);
            // Independent bounded consumer model from DNF.exe 3fcbc40/3c36240:
            // the first empty list clears QuestManager+1b0, and N342 repopulates it.
            var nativeCleared = new HashSet<uint>();
            foreach (var packet in notices)
            {
                if (packet.Opcode == 561 && BinaryPrimitives.ReadUInt32LittleEndian(packet.Body) == 0)
                    nativeCleared.Clear();
                if (packet.Opcode == 342)
                    for (int at = 4; at < packet.Body.Length; at += 4)
                        nativeCleared.Add(BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(at)));
            }
            Check.True(nativeCleared.Contains(3155), "The skipped dungeon prerequisite must remain present without reselecting the character");
            Check.True(character.Gameplay.Quests.Active.IsEmpty && character.Gameplay.Quests.Cleared.Count == 1,
                "Projection must preserve the committed quest state");
        }
    }

    private static async Task Client110CapsuleAndTicketPreserveSpecialChannelUnlockQuestsAndChannelRefresh()
    {
        // 1. C507 capsule (Action=191) and quest ticket must keep 21019 ([小小的齿轮]) in N342 AND emit N21.
        static LocalQuestDefinition SimpleQuest(ushort id, byte minLv, string grade, ImmutableArray<ImmutableArray<ushort>> req)
            => new(id, LocalQuestKind.MeetNpc, 0, [1], $"h-{id}", minLv, 110, -1, -1, -1, grade, 0,
                req, [], [], [], [], [], [], [], null);

        var catalog110 = new SyntheticQuestCatalog(
            [
                SimpleQuest(674, 60, "side", []),
                SimpleQuest(12422, 99, "epic", [[9998]]),
                SimpleQuest(12876, 100, "epic", [[12422]])
            ],
            tolerateCrossVersion: true);

        var stats = MinimalFullStats();
        var charAfterCapsule = new LocalCharacter(1, 0, "CapHero", 0, 110, 0, 1, stats, 38, 1, 561, 234, 0, 0, "")
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = LocalProgressionState.Empty with { GrowType = 0x23, Experience = 1_000_000 },
                Quests = new LocalQuestState(
                    ImmutableDictionary<ushort, LocalActiveQuest>.Empty,
                    ImmutableDictionary<ushort, byte>.Empty.Add(12422, 1))
            }
        };
        var account = LocalAccountSnapshot.Empty(Guid.NewGuid()) with
        {
            Phase = LocalEntryPhase.TownReady,
            Selected = charAfterCapsule,
            Characters = [charAfterCapsule]
        };
        var assets = new LocalAssetsSnapshot(account.OwnerGuid, account.Epoch, charAfterCapsule.Id, 1, []);

        var session = new GameSession(16, new DelegateExecutor((cmd, _, _) =>
        {
            if (cmd is LocalLevel100CapsuleCommand)
                return ValueTask.FromResult(new CommandEffect("LocalLevel100Capsule",
                    new LocalLevel100CapsuleOutcome(LocalLevel100CapsuleStatus.Used, account, assets, Apply: true)));
            if (cmd is LocalQuestTicketCommand)
                return ValueTask.FromResult(new CommandEffect("LocalQuestTicket",
                    new LocalQuestTicketOutcome(LocalQuestTicketStatus.Used, account, assets, Apply: true)));
            return ValueTask.FromResult(new CommandEffect("Noop"));
        }));
        await using (session)
        {
            var sent = new List<WirePacket>();
            var ctx = new RouteContext(session, (raw, _) =>
            {
                sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask)
            {
                Client110Bridge = true,
                NativeChannelInformation = true
            };

            var handlers = Client110FestivalItemsModule.BuildCommandHandlers(
                Client110FestivalCatalog.Empty,
                collectBoxes: null,
                clock: () => DateTimeOffset.UtcNow,
                quests: catalog110,
                unlockSpecialChannelQuests: true);

            // C507 Action=191 (110CN level 110 capsule)
            byte[] c507Capsule = new PacketWriter(19).U16(65).U8(0).U32(0).U32(191).U32(0).U32(0).Bytes();
            var pktCapsule = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 507, 1, c507Capsule),
                TransportKind.Game, PacketDirection.ClientToServer);
            await handlers[507].HandleAsync(pktCapsule, ctx, CancellationToken.None);

            var n342 = sent.Single(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ClearedQuestsOpcode);
            var clearedIds = DecodeClearedQuestIds342(n342.Body);
            Check.True(clearedIds.Contains(12422u) && clearedIds.Contains(21268u) && !clearedIds.Contains(8718u) && !clearedIds.Contains(8721u),
                "N342 after C507 capsule must preserve real cleared 12422 and removed gate 21268 without fabricating Weiyang 8718/8721");
            Check.True(!clearedIds.Contains(21019u) && !clearedIds.Contains(13763u) && !clearedIds.Contains(21092u) && !clearedIds.Contains(21284u),
                "N342 after C507 capsule must not fabricate 110 mainline endpoints (13763/21019/21092/21284)");

            var n21 = sent.Single(p => p.Class == 0 && p.Opcode == Client110QuestPackets.AvailableQuestsOpcode);
            var avail = DecodeAvailableQuestIds(n21.Body);
            Check.Equal((byte)110, avail.Level);
            Check.True(avail.Ids.Contains((ushort)674) && avail.Ids.Contains((ushort)12876),
                "N21 after C507 capsule must expose slot quest 674 and Lv110 epic root 12876");

            // C507 Action=119 (awakening/quest ticket) must keep legacy unlocks and emit N21 without fabricating 110 mainline endpoints
            sent.Clear();
            byte[] c507Ticket = new PacketWriter(19).U16(66).U8(0).U32(0).U32(119).U32(0).U32(0).Bytes();
            var pktTicket = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 507, 2, c507Ticket),
                TransportKind.Game, PacketDirection.ClientToServer);
            await handlers[507].HandleAsync(pktTicket, ctx, CancellationToken.None);

            var n342Ticket = sent.Single(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ClearedQuestsOpcode);
            var ticketClearedIds = DecodeClearedQuestIds342(n342Ticket.Body);
            Check.True(ticketClearedIds.Contains(12422u) && !ticketClearedIds.Contains(21019u),
                "N342 after C507 quest ticket must preserve legacy unlock 12422 without fabricating Q21019");
            Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110QuestPackets.AvailableQuestsOpcode),
                "C507 quest ticket must also emit N21");
        }

        // 2. ChannelEntryExecutor accepts repeated C17 refresh on the same TCP connection (Stage 1 -> 2 -> 3 -> 3).
        await using var chSession = new GameSession(8, new ChannelEntryExecutor(new FoundationExecutor()));
        foreach (byte op in new byte[] { 11, 9, 17, 17 })
        {
            var res = await chSession.SubmitAsync(new ChannelHandshakeCommand(op, "20261124000006"), CancellationToken.None);
            var hs = (ChannelHandshakeOutcome)res.Outcome!;
            Check.True(hs.Accepted, $"Channel handshake opcode {op} must be accepted");
        }
    }

    private static Task Client110Level110AdventureEarningsAndField7DungeonOptions()
    {
        var thresholds = ImmutableDictionary<int, ulong>.Empty
            .Add(1, 0UL)
            .Add(2, 100000UL)
            .Add(3, 500000UL);
        var shops = ImmutableDictionary<byte, LocalAdventureShop>.Empty
            .Add(0, new LocalAdventureShop(1000, false));
        var econ100 = new LocalAdventureEconomyCatalog(
            MaximumLevel: 2,
            Thresholds: thresholds,
            MaxLevelExperienceRate: 0.5m,
            MinimumCharge: 100,
            FullCharge: 1000,
            CapsuleCount: 10,
            MinimumCharacterLevel: 50,
            MaximumCharacterLevel: 99,
            CapsuleExperience: 100,
            ExchangeExperience: 1000,
            Shops: shops,
            Offers: ImmutableDictionary<(byte, uint), LocalAdventureOffer>.Empty);
        var econ110 = econ100 with { CharacterMaxLevel = 110 };

        var owner = Guid.NewGuid();
        var beforeAssets = new LocalAssetsSnapshot(owner, 1, 1, 1, []);
        var receipt110 = new LocalAssetsSnapshot(owner, 1, 1, 2, [])
        {
            Receipts = ImmutableDictionary<string, LocalRewardReceipt>.Empty.Add(
                "quest:12313",
                new LocalRewardReceipt("quest:12313", "{}", "{\"AdventureCredit\":{\"SourceLevel\":110,\"Award\":2000}}"))
        };

        var acc100 = new LocalAccountSnapshot("acct1", owner, 1, LocalEntryPhase.Selected, [], null) { AdventureEconomy = econ100 };
        bool rejected100 = false;
        try { _ = LocalAdventureEarnings.Apply(acc100, beforeAssets, receipt110); }
        catch (InvalidDataException) { rejected100 = true; }
        Check.True(rejected100, "100-cap adventure economy must still reject Lv110 credit");

        var acc110 = new LocalAccountSnapshot("acct1", owner, 1, LocalEntryPhase.Selected, [], null) { AdventureEconomy = econ110 };
        var earned110 = LocalAdventureEarnings.Apply(acc110, beforeAssets, receipt110);
        Check.Equal(1000UL, earned110.LevelExperience);
        Check.Equal(2000UL, earned110.CapsuleCharge);
        Check.Equal(2u, earned110.Points0);

        var receipt111 = new LocalAssetsSnapshot(owner, 1, 1, 2, [])
        {
            Receipts = ImmutableDictionary<string, LocalRewardReceipt>.Empty.Add(
                "quest:12314",
                new LocalRewardReceipt("quest:12314", "{}", "{\"AdventureCredit\":{\"SourceLevel\":111,\"Award\":2000}}"))
        };
        bool rejected111 = false;
        try { _ = LocalAdventureEarnings.Apply(acc110, beforeAssets, receipt111); }
        catch (InvalidDataException) { rejected111 = true; }
        Check.True(rejected111, "110-cap adventure economy must still reject Lv111 credit");

        // C16 Field7=1 mode marker (live Run b7d18d38 Arbitrator 100003305 & Storm Wrath 100003295)
        var arbEnter = new EnterDungeonRequest(100003305u, 0, 0, 1, 0, ushort.MaxValue, 0, 0, 0, 0, null);
        var stormNormalEnter = new EnterDungeonRequest(100003295u, 0, 0, 1, 0, ushort.MaxValue, 0, 0, 0, 0, null);
        var stormMidEnter = new EnterDungeonRequest(100003221u, 0, 0, 0, 0, ushort.MaxValue, 0, 0, 0, 0, null);
        var badField7Enter = new EnterDungeonRequest(100003305u, 0, 0, 11, 0, ushort.MaxValue, 0, 0, 0, 0, null);
        var badField8Enter = new EnterDungeonRequest(100003305u, 0, 0, 1, 11, ushort.MaxValue, 0, 0, 0, 0, null);

        Check.True(!LocalDungeonPackets.SupportedOptions(arbEnter), "100-cap SupportedOptions must keep rejecting unknown Field7=1");
        Check.True(Client110DungeonModule.SupportedOptions110(arbEnter), "110CN must accept Field7=1 on Arbitrator 100003305");
        Check.True(Client110DungeonModule.SupportedOptions110(stormNormalEnter), "110CN must accept Field7=1 on Storm Wrath 100003295");
        Check.True(Client110DungeonModule.SupportedOptions110(stormMidEnter), "110CN must accept Field7=0 on Storm Wrath 100003221");
        Check.True(!Client110DungeonModule.SupportedOptions110(badField7Enter), "110CN must still reject out-of-range Field7=11");
        Check.True(!Client110DungeonModule.SupportedOptions110(badField8Enter), "110CN must still reject out-of-range Field8=11");

        return Task.CompletedTask;
    }

    private static async Task Client110ChannelSwitchAllLobbiesOculusDuelAnd100CapIsolation()
    {
        var lv110 = new LocalCharacter(1, 0, "Switch110", 0, 110, 1, 1, MinimalFullStats(), 38, 1, 561, 234, 5, 0, "")
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = LocalProgressionState.Empty with { GrowType = 0x23, Hp = 10000, Mp = 5000 }
            }
        };

        // 1. 100-cap strict isolation (RelaxedClient110Admission = false):
        //    - Channel 73 (Black Purgatory, requires quest 12392) must reject when Cleared is empty.
        //    - Channel 63 (Oculus, requires Level == 100 & quest 12167) must reject Lv110.
        //    - Legacy raid lobby rules (Level <= 100 & RequiredQuest) must reject Lv110.
        var strictStore = new InMemoryRuntimeStore();
        strictStore.SeedCharacter(lv110);
        await using (var strictSession = new GameSession(16, new LocalEntryExecutor(strictStore, new LocalEntryTests.SyntheticTemplates())))
        {
            var login = (LocalEntryOutcome)(await strictSession.SubmitAsync(
                new LocalLoginCommand(LocalChannelKind.SpecialLobby, SpecialChannelId: 73, RelaxedClient110Admission: false), CancellationToken.None)).Outcome!;
            Check.Equal(LocalEntryStatus.LoggedIn, login.Status);
            var sel = (LocalEntryOutcome)(await strictSession.SubmitAsync(new LocalSelectCommand(0), CancellationToken.None)).Outcome!;
            Check.Equal(LocalEntryStatus.SpecialLobbyUnavailable, sel.Status);
        }
        Check.True(!LocalOculusLobbyRules.Eligible(lv110, relaxedClient110: false), "100-cap Oculus must keep rejecting Lv110");
        Check.True(LocalOculusLobbyRules.Eligible(lv110, relaxedClient110: true), "110CN Oculus must admit Lv110 under relaxed admission");
        var lv110WithPrereqs = lv110 with
        {
            Gameplay = lv110.Gameplay with
            {
                Quests = lv110.Gameplay.Quests with
                {
                    Cleared = new ushort[] { 2903, 6352, 8672, 8718, 8721, 8751, 8935, 12167, 12312, 12361, 12380, 12392, 12422, 12829 }
                        .ToImmutableDictionary(id => id, _ => (byte)1)
                }
            }
        };
        Check.True(!LocalOculusLobbyRules.Eligible(lv110WithPrereqs, relaxedClient110: false), "100-cap Oculus must still reject Lv110 even with Q12167");
        Check.True(LocalOculusLobbyRules.Eligible(lv110WithPrereqs, relaxedClient110: true), "110CN Oculus must admit Lv110 once Q12167 is genuinely cleared");

        var dummyRaid = new LocalRaidLobbyDefinition(6, 67, 100, 12312, new(83, 1, 100, 100, 5), new(83, 2, 100, 100, 5),
            1, 2, 1, 16, false, false, new string('A', 64));
        Check.True(!LocalRaidLobbyRules.Eligible(lv110, dummyRaid, relaxedClient110: false), "100-cap Raid must keep rejecting Lv110");
        Check.True(LocalRaidLobbyRules.Eligible(lv110, dummyRaid, relaxedClient110: true), "110CN Raid must admit Lv110 under relaxed admission");
        Check.True(!LocalRaidLobbyRules.Eligible(lv110WithPrereqs, dummyRaid, relaxedClient110: false), "100-cap Raid must keep rejecting Lv110 even with Q12312");
        Check.True(LocalRaidLobbyRules.Eligible(lv110WithPrereqs, dummyRaid, relaxedClient110: true), "110CN Raid must admit Lv110 once Q12312 is genuinely cleared");

        // 2. Under 110CN relaxed admission, all 19 published special/raid/legion channels work end-to-end even without legacy quest saves.
        ushort[] allSpecialIds = [23, 32, 45, 50, 54, 66, 67, 69, 71, 72, 73, 74, 75, 76, 81, 82, 83, 84, 91];
        foreach (ushort chId in allSpecialIds)
        {
            var def = LocalSpecialChannelRules.Find(chId)!;
            if (def.RequiredQuest != 0)
            {
                var unqStore = new InMemoryRuntimeStore();
                unqStore.SeedCharacter(lv110);
                await using var unqSession = new GameSession(16, new LocalEntryExecutor(unqStore, new LocalEntryTests.SyntheticTemplates()));
                var unqLogin = (LocalEntryOutcome)(await unqSession.SubmitAsync(
                    new LocalLoginCommand(LocalChannelKind.SpecialLobby, SpecialChannelId: chId, RelaxedClient110Admission: true), CancellationToken.None)).Outcome!;
                Check.Equal(LocalEntryStatus.LoggedIn, unqLogin.Status);
                var unqSel = (LocalEntryOutcome)(await unqSession.SubmitAsync(new LocalSelectCommand(0), CancellationToken.None)).Outcome!;
                Check.Equal(LocalEntryStatus.Selected, unqSel.Status);
            }

            var store = new InMemoryRuntimeStore();
            store.SeedCharacter(lv110WithPrereqs);
            await using var session = new GameSession(16, new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates()));
            var login = (LocalEntryOutcome)(await session.SubmitAsync(
                new LocalLoginCommand(LocalChannelKind.SpecialLobby, SpecialChannelId: chId, RelaxedClient110Admission: true), CancellationToken.None)).Outcome!;
            Check.Equal(LocalEntryStatus.LoggedIn, login.Status);

            var sel = (LocalEntryOutcome)(await session.SubmitAsync(new LocalSelectCommand(0), CancellationToken.None)).Outcome!;
            Check.Equal(LocalEntryStatus.Selected, sel.Status);

            var load = (LocalEntryOutcome)(await session.SubmitAsync(new LocalTownSyncCommand(), CancellationToken.None)).Outcome!;
            Check.Equal(LocalEntryStatus.SpecialLobbyLoading, load.Status);

            var ready = (LocalEntryOutcome)(await session.SubmitAsync(new LocalTownSyncCommand(), CancellationToken.None)).Outcome!;
            Check.Equal(LocalEntryStatus.SpecialLobbyReady, ready.Status);

            var snapAccount = session.Snapshot.Get<LocalAccountSnapshot>()!;
            var snapChannel = session.Snapshot.Get<LocalChannelState>()!;
            Check.True(snapChannel.RelaxedClient110Admission, $"Channel {chId} must preserve RelaxedClient110Admission");
            Check.True(LocalSpecialChannelRules.CanProjectAssets(snapAccount, snapChannel), $"Channel {chId} must allow asset projection");

            var moved = (LocalEntryOutcome)(await session.SubmitAsync(new LocalPositionCommand(600, 260, 5), CancellationToken.None)).Outcome!;
            Check.Equal(LocalEntryStatus.SpecialLobbyMovement, moved.Status);

            if (chId is 72 or 73)
            {
                var afterMoveAccount = session.Snapshot.Get<LocalAccountSnapshot>()!;
                var afterMoveChannel = session.Snapshot.Get<LocalChannelState>()!;
                Check.True(LocalBlackExileLobbyRules.Qualified(afterMoveAccount, afterMoveChannel),
                    $"Channel {chId} must pass LocalBlackExileLobbyRules.Qualified under relaxed 110CN admission");
            }
        }

        // 3. Duel channel loading (LocalEntryDuelLoading) projects 110CN skills and bags via Client110AssetsSkillsModule.
        var duelAccount = LocalAccountSnapshot.Empty(Guid.NewGuid()) with
        {
            Phase = LocalEntryPhase.Selected,
            Selected = lv110,
            Characters = [lv110]
        };
        var duelAssets = new LocalAssetsSnapshot(duelAccount.OwnerGuid, duelAccount.Epoch, lv110.Id, lv110.Revision, []);
        var duelChannel = new LocalChannelState(LocalChannelKind.FreeDuel, Ready: true, Position: LocalDuelEntryRules.Spawn(LocalChannelKind.FreeDuel))
        {
            RelaxedClient110Admission = true
        };
        await using var duelSession = new GameSession(16, new DelegateExecutor((cmd, _, _) =>
        {
            if (cmd is LocalAssetsReadCommand)
                return ValueTask.FromResult(new CommandEffect("LocalAssets", new LocalAssetsOutcome(LocalAssetsStatus.Projected, duelAccount, duelAssets)));
            if (cmd is LocalAutomaticAwakeningRecoverCommand)
                return ValueTask.FromResult(new CommandEffect("Gameplay", new LocalGameplayOutcome(LocalGameplayStatus.Unchanged, duelAccount, null)));
            return ValueTask.FromResult(new CommandEffect("Seed", new SeedChannelOutcome(duelAccount, duelChannel)));
        }));
        await duelSession.SubmitAsync(new SeedCommand(), CancellationToken.None);
        var duelSent = new List<WirePacket>();
        var duelCtx = new RouteContext(duelSession, (raw, _) =>
        {
            duelSent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true,
            ChannelId = LocalChannelCatalog.FreeDuelId
        };
        var c120 = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 120, 1, []),
            TransportKind.Game, PacketDirection.ClientToServer);
        await Client110AssetsSkillsModule.ProjectSkillsAsync(duelCtx, c120.Sequence, lv110, CancellationToken.None);
        await Client110AssetsSkillsModule.ProjectEntryAsync(duelAccount, c120, duelCtx, new RouteResult("LocalEntryDuelLoading"), CancellationToken.None);
        Check.True(duelSent.Any(p => p.Class == 0 && p.Opcode == Client110SkillsMailPackets.CommandLockNoticeOpcode),
            "110CN duel channel entry must emit 1028B N376 command locks");
        Check.True(duelSent.Any(p => p.Class == 0 && p.Opcode == Client110EntryPackets.CargoNoticeOpcode),
            "110CN duel channel entry must emit 188B N13 bag projection");
    }

    private sealed record SeedChannelOutcome(LocalAccountSnapshot Account, LocalChannelState Channel) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => [Account, Channel];
    }

    private static LocalCharacterStats MinimalFullStats()
    {
        var d = ImmutableDictionary.CreateBuilder<string, long>();
        d["hp_max"] = 10000; d["mp_max"] = 5000;
        d["strength"] = 100; d["vitality"] = 100; d["intelligence"] = 100; d["spirit"] = 100;
        d["fire_resistance"] = 0; d["water_resistance"] = 0; d["dark_resistance"] = 0; d["light_resistance"] = 0;
        d["inventory_limit"] = 100000; d["hp_regen_speed"] = 10; d["mp_regen_speed"] = 10;
        d["move_speed"] = 1000; d["attack_speed"] = 1000; d["cast_speed"] = 1000;
        d["hit_recovery"] = 500; d["jump_power"] = 100; d["weight"] = 100000;
        return new LocalCharacterStats(d.ToImmutable());
    }

    private static (byte Level, ushort[] Ids) DecodeAvailableQuestIds(byte[] body)
    {
        int len = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(body));
        Check.Equal(body.Length - 4, len);
        int pos = 4;
        byte level = 0;
        var ids = new List<ushort>();
        while (pos < body.Length)
        {
            ulong tag = ReadVarint(body, ref pos);
            ulong value = ReadVarint(body, ref pos);
            uint field = (uint)(tag >> 3);
            if (field == 2) level = checked((byte)value);
            else if (field == 4) ids.Add(checked((ushort)value));
        }
        return (level, ids.ToArray());
    }

    private static uint[] DecodeClearedQuestIds342(byte[] body)
    {
        int count = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(body));
        Check.Equal(4 + count * 4, body.Length);
        var ids = new uint[count];
        for (int i = 0; i < count; i++)
            ids[i] = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(4 + i * 4, 4));
        return ids;
    }

    private static ulong ReadVarint(byte[] data, ref int pos)
    {
        ulong result = 0;
        int shift = 0;
        while (true)
        {
            byte b = data[pos++];
            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return result;
            shift += 7;
        }
    }

    private sealed record SeedCommand : SessionCommand;
    private sealed record SeedOutcome(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => [Account, Assets];
    }

    private sealed class SyntheticQuestCatalog(IReadOnlyList<LocalQuestDefinition> defs, bool tolerateCrossVersion) : ILocalQuestCatalog
    {
        private readonly Dictionary<ushort, LocalQuestDefinition> _byId = defs.ToDictionary(d => d.Id);
        public ImmutableArray<LocalQuestDefinition> All { get; } = [.. defs];
        public ImmutableArray<LocalQuestDefinition> ManualCandidates { get; } = [.. defs];
        public bool TolerateCrossVersionActive => tolerateCrossVersion;
        public LocalQuestDefinition? Get(ushort id) => _byId.GetValueOrDefault(id);
        public uint ExperienceReward(LocalQuestDefinition quest, byte level) => 100;
    }

    private sealed class SyntheticProgressionCatalog(byte maxLevel) : ILocalProgressionCatalog
    {
        public byte EffectiveMaxLevel => maxLevel;
        public long ThresholdForNext(byte level) => level * 1000L;
        public ushort SkillPointsAtLevel(byte level) => (ushort)(level * 10);
        public LocalCharacterStats Growth(byte job, byte level, byte growType, LocalCharacterStats saved) => saved;
    }

    private sealed class SyntheticSkillCatalog : ILocalSkillCatalog
    {
        public bool SupportsBranch(byte job, byte branch) => true;
        public ImmutableArray<LocalLearnedSkill> Initial(byte job) => [];
        public LocalSkillDefinition? Get(byte job, ushort skillId) => null;
    }

    private sealed class EntryHarness : IAsyncDisposable
    {
        private readonly LocalEntryModule _entry;
        private readonly RouteRegistry _registry;
        private ushort _seq = 1;

        public GameSession Session { get; }
        public RouteContext Context { get; }
        public List<WirePacket> Sent { get; } = [];

        public EntryHarness(InMemoryRuntimeStore store, bool client110Bridge)
        {
            byte[] script = Encoding.ASCII.GetBytes("[server]\n0\n19 `#ch.19` 22 `local` 0 0 0 0 0 0 0 0 0 0 0 ``\n[/server]\n");
            _entry = new LocalEntryModule(store, script, () => 28019);
            IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> routes = _entry.Routes();
            if (client110Bridge)
                routes = routes.Concat(Client110BridgeModule.Routes());
            _registry = new RouteRegistry(routes);

            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates());
            chain = new ChannelEntryExecutor(chain);
            Session = new GameSession(32, chain);
            Context = new RouteContext(Session, (raw, _) =>
            {
                Sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask)
            {
                Client110Bridge = client110Bridge,
                NativeChannelInformation = client110Bridge
            };
        }

        public async Task LoginAsync()
        {
            await _entry.OpenedAsync(TransportKind.Game, Context, CancellationToken.None);
            await DispatchAsync(1, [1, 2, 3, 4]);
        }

        public async Task LoginAndOpenRosterAsync()
        {
            await LoginAsync();
            await DispatchAsync(8, [255, 255, 2]);
        }

        public async Task<RouteResult> DispatchAsync(ushort opcode, byte[] body, RouteContext? context = null)
        {
            var key = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode);
            Check.True(_registry.TryGet(key, out var handler), $"Route op={opcode} must be registered");
            byte[] raw = PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, opcode, _seq++, body);
            var packet = PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ClientToServer);
            return await handler.HandleAsync(packet, context ?? Context, CancellationToken.None);
        }

        public async ValueTask DisposeAsync()
        {
            await _entry.ClosedAsync(TransportKind.Game, Session);
            await Session.DisposeAsync();
            _entry.Dispose();
        }
    }

    private sealed class InMemoryRuntimeStore : ILocalEntryStore
    {
        private long _epoch;
        private readonly HashSet<string> _takenNames = new(StringComparer.Ordinal);
        public LocalAccountSnapshot Account { get; private set; } = LocalAccountSnapshot.Empty(Guid.Empty);

        public void AddExistingName(string name) => _takenNames.Add(LocalEntryRules.NameKey(name));

        public void SeedCharacter(LocalCharacter character) => Account = Account with { Characters = [character], Selected = null };

        public void SetQuickChat(LocalQuickChatState quickChat) => Account = Account with { QuickChat = quickChat };

        public Task InitializeLocalEntryAsync(CancellationToken token) => Task.CompletedTask;

        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner, long epoch, CancellationToken token)
            => Task.FromResult(Account);

        public Task<bool> IsLocalNameAvailableAsync(LocalAccountSnapshot expected, string name, CancellationToken token)
            => Task.FromResult(!_takenNames.Contains(LocalEntryRules.NameKey(name))
                && !Account.Characters.Any(c => LocalEntryRules.NameKey(c.Name) == LocalEntryRules.NameKey(name)));

        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner, CancellationToken token)
        {
            long nextEpoch = ++_epoch;
            var next = Account with
            {
                OwnerGuid = owner,
                Epoch = nextEpoch,
                Phase = LocalEntryPhase.Authenticated,
                Selected = null
            };
            return ValueTask.FromResult<IPreparedLocalEntryWrite>(new Write(this, next));
        }

        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected, string name,
            LocalCharacterTemplate template, uint created, CancellationToken token)
            => throw new NotSupportedException("Unused in runtime fixes tests");

        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected, LocalAccountSnapshot next,
            bool releaseOwner, CancellationToken token)
            => ValueTask.FromResult<IPreparedLocalEntryWrite>(new Write(this, next));

        public Task ReleaseOwnerAsync(Guid owner, CancellationToken token) => Task.CompletedTask;

        private sealed class Write(InMemoryRuntimeStore store, LocalAccountSnapshot proposed) : IPreparedLocalEntryWrite
        {
            public LocalAccountSnapshot Proposed => proposed;
            public void Commit() => store.Account = proposed;
            public void Dispose() { }
        }
    }

    private static async Task Client110StoryDigestSynopsisAndChannel8088Fixes()
    {
        // 1. LocalEntryPackets.Login accepts 110CN ch80 (Noblesse Code) and ch88 (Code Name: GaeBolg) while still rejecting unknown channel types.
        byte[] login80 = LocalEntryPackets.Login(10080, 80);
        Check.Equal((byte)80, login80[3]);
        byte[] login88 = LocalEntryPackets.Login(10088, 88);
        Check.Equal((byte)88, login88[3]);
        bool rejected99 = false;
        try { LocalEntryPackets.Login(10099, 99); }
        catch (ProtocolException) { rejected99 = true; }
        Check.True(rejected99, "Unsupported channel type 99 must still throw ProtocolException");

        // 2. Live-captured C2078 (24B -> 17B, id=12) and C1907 (16B -> 5B) padding trim + wire codecs.
        byte[] liveC2078 = Convert.FromHexString("FEFFFFFFFFFFFFFF30DF4E32000C00000000000000000000");
        byte[] trimmedC2078 = Client110PacketCodec.TrimKnownC2SPadding(1, 2078, liveC2078);
        Check.Equal(17, trimmedC2078.Length);
        Check.Equal(12, Client110PreferencePackets.ReadSynopsisRead(trimmedC2078));

        byte[] liveC1907 = Convert.FromHexString("1689D717010000000000000000000000");
        byte[] trimmedC1907 = Client110PacketCodec.TrimKnownC2SPadding(1, 1907, liveC1907);
        Check.Equal(5, trimmedC1907.Length);
        Check.Bytes(Convert.FromHexString("1689D71701"), trimmedC1907);

        Check.Bytes(Convert.FromHexString("6E000000"), Client110PreferencePackets.StoryDigestInfo(110));
        Check.Bytes(Convert.FromHexString("0002000C0000000F000000"), Client110PreferencePackets.SynopsisTableInfo([12, 15]));
        byte[] liveC2140 = Convert.FromHexString("02000000000000000000000000000000");
        byte[] trimmedC2140 = Client110PacketCodec.TrimKnownC2SPadding(1, Client110PreferencePackets.GrowthGuideUiInfoCommandOpcode, liveC2140);
        Check.Equal(2, trimmedC2140.Length);
        Check.Equal((byte)2, Client110PreferencePackets.ReadGrowthGuideUiInfo(trimmedC2140));
        Check.Bytes([0, 0], Client110PreferencePackets.GrowthGuideUiInfo(0));
        Check.Bytes([2, 0], Client110PreferencePackets.GrowthGuideUiInfo(2));

        // 3. LocalClientPreferences rules + idempotency + SameProfile sensitivity.
        var empty = LocalGameplayProfile.Empty;
        var seen110 = LocalClientPreferences.MarkStoryDigestSeen(empty, 110);
        Check.Equal(110, seen110.StoryDigestLevel);
        Check.True(!LocalItemRules.SameProfile(empty, seen110), "SameProfile must detect StoryDigestLevel change");
        Check.True(ReferenceEquals(seen110, LocalClientPreferences.MarkStoryDigestSeen(seen110, 110)),
            "Repeated same-level StoryDigest must be a reference-equal no-op");
        Check.True(ReferenceEquals(seen110, LocalClientPreferences.MarkStoryDigestSeen(seen110, 100)),
            "Lower-level StoryDigest must not regress saved StoryDigestLevel");

        var read12 = LocalClientPreferences.MarkSynopsisRead(seen110, 12);
        Check.True(read12.ReadSynopses is { Length: 1 } && read12.ReadSynopses.Value[0] == 12);
        Check.True(!LocalItemRules.SameProfile(seen110, read12), "SameProfile must detect ReadSynopses change");
        Check.True(ReferenceEquals(read12, LocalClientPreferences.MarkSynopsisRead(read12, 12)),
            "Repeated SynopsisRead must be a reference-equal no-op");
        var readBoth = LocalClientPreferences.MarkSynopsisRead(read12, 5);
        Check.Equal(2, readBoth.ReadSynopses!.Value.Length);
        Check.Equal(5, readBoth.ReadSynopses!.Value[0]);
        Check.Equal(12, readBoth.ReadSynopses!.Value[1]);
        var weapon2 = LocalClientPreferences.SaveGrowthGuideWeapon(readBoth, 2);
        Check.Equal((byte)2, weapon2.GrowthGuideWeaponSelection);
        Check.True(!LocalItemRules.SameProfile(readBoth, weapon2), "SameProfile must detect GrowthGuideWeaponSelection change");
        Check.True(ReferenceEquals(weapon2, LocalClientPreferences.SaveGrowthGuideWeapon(weapon2, 2)),
            "Repeated same GrowthGuideWeaponSelection must be a reference-equal no-op");

        // 4. End-to-end 110CN bridge route verification: C1438 saves StoryDigestLevel (no reply),
        //    C2078 saves ReadSynopses and immediately emits N2318 (even on idempotent repeats),
        //    and C1907 is observed silently.
        var routes = Client110BridgeModule.Routes().ToDictionary(pair => pair.Key, pair => pair.Value);
        var sent = new List<WirePacket>();
        var character = new LocalCharacter(1, 0, "Tester", 0, 110, 1, 1, MinimalFullStats(), 38, 1, 561, 234, 5, 0, "") with
        {
            Gameplay = LocalGameplayProfile.Empty with { Initialized = true }
        };
        var account = LocalAccountSnapshot.Empty(Guid.NewGuid()) with
        {
            Phase = LocalEntryPhase.TownReady,
            Characters = [character],
            Selected = character
        };
        var exec = new DelegateExecutor((cmd, ctx, _) =>
        {
            var cur = account.Selected!;
            var updated = cmd switch
            {
                LocalStoryDigestUpdateCommand => LocalClientPreferences.MarkStoryDigestSeen(cur.Gameplay, cur.Level),
                LocalSynopsisReadCommand r => LocalClientPreferences.MarkSynopsisRead(cur.Gameplay, r.SynopsisId),
                LocalDungeonAndLifeTutorialCommand d => LocalClientPreferences.MarkDungeonAndLifeTutorial(cur.Gameplay, d.TutorialId, d.Step),
                LocalGrowthGuideWeaponCommand g => LocalClientPreferences.SaveGrowthGuideWeapon(cur.Gameplay, g.WeaponSelectionPlus1),
                _ => throw new InvalidOperationException($"Unexpected command {cmd.GetType().Name}")
            };
            bool changed = !ReferenceEquals(updated, cur.Gameplay);
            if (changed)
            {
                var nextChar = cur with { Gameplay = updated };
                account = account with { Selected = nextChar, Characters = [nextChar] };
            }
            var status = changed ? LocalGameplayStatus.ClientPreferenceSaved : LocalGameplayStatus.Unchanged;
            return ValueTask.FromResult(new CommandEffect("LocalSkills", new LocalGameplayOutcome(status, account, null)));
        });
        await using var session = new GameSession(16, exec);
        var context = new RouteContext(session, (raw, _) =>
        {
            sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true
        };

        // C1438: first saves level 110, second is unchanged, zero S2C replies.
        var c1438Handler = routes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110PreferencePackets.StoryDigestUpdateOpcode)];
        var pkt1438 = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 1438, 1, false, [], []);
        var r1438First = await c1438Handler.HandleAsync(pkt1438, context, CancellationToken.None);
        Check.Equal("Client110StoryDigestClientPreferenceSaved", r1438First.Outcome);
        Check.Equal(110, account.Selected!.Gameplay.StoryDigestLevel);
        Check.Equal(0, sent.Count);
        var r1438Second = await c1438Handler.HandleAsync(pkt1438, context, CancellationToken.None);
        Check.Equal("Client110StoryDigestUnchanged", r1438Second.Outcome);
        Check.Equal(0, sent.Count);

        // C2078: first saves id=12 and pushes N2318([12]); repeat is Unchanged but still pushes N2318([12]).
        var c2078Handler = routes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110PreferencePackets.SynopsisReadOpcode)];
        var pkt2078 = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 2078, 2, false, trimmedC2078, []);
        var r2078First = await c2078Handler.HandleAsync(pkt2078, context, CancellationToken.None);
        Check.Equal("Client110SynopsisReadClientPreferenceSaved", r2078First.Outcome);
        Check.Equal(1, sent.Count);
        Check.Equal((byte)0, sent[0].Class);
        Check.Equal(Client110PreferencePackets.SynopsisTableInfoOpcode, sent[0].Opcode);
        Check.Bytes(Client110PreferencePackets.SynopsisTableInfo([12]), sent[0].Body);

        sent.Clear();
        var r2078Repeat = await c2078Handler.HandleAsync(pkt2078, context, CancellationToken.None);
        Check.Equal("Client110SynopsisReadUnchanged", r2078Repeat.Outcome);
        Check.Equal(1, sent.Count);
        Check.Equal(Client110PreferencePackets.SynopsisTableInfoOpcode, sent[0].Opcode);
        Check.Bytes(Client110PreferencePackets.SynopsisTableInfo([12]), sent[0].Body);

        // C1907: persists DungeonAndLifeTutorials, replies ACK1907([1]) and pushes N2082(25B) with tutorialStep.
        sent.Clear();
        var c1907Handler = routes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110PreferencePackets.DungeonAndLifeTutorialOpcode)];
        var pkt1907 = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 1907, 3, false, trimmedC1907, []);
        var r1907 = await c1907Handler.HandleAsync(pkt1907, context, CancellationToken.None);
        Check.Equal("Client110DungeonAndLifeTutorialClientPreferenceSaved", r1907.Outcome);
        Check.Equal(2, sent.Count);
        Check.Equal((byte)1, sent[0].Class);
        Check.Equal(Client110PreferencePackets.DungeonAndLifeTutorialOpcode, sent[0].Opcode);
        Check.Bytes(Client110PreferencePackets.DungeonAndLifeTutorialAccepted(), sent[0].Body);
        Check.Equal((byte)0, sent[1].Class);
        Check.Equal(Client110PreferencePackets.DungeonAndLifeNpcStateNoticeOpcode, sent[1].Opcode);
        var (parsedTutId, parsedStep) = Client110PreferencePackets.ReadDungeonAndLifeTutorial(trimmedC1907);
        Check.Equal(25, sent[1].Body.Length);
        Check.Equal((byte)1, sent[1].Body[0]);
        Check.Equal(parsedTutId, BinaryPrimitives.ReadUInt32LittleEndian(sent[1].Body.AsSpan(1, 4)));
        Check.Equal(parsedStep == 0 ? (byte)1 : parsedStep, sent[1].Body[24]);

        sent.Clear();
        var r1907Repeat = await c1907Handler.HandleAsync(pkt1907, context, CancellationToken.None);
        Check.Equal("Client110DungeonAndLifeTutorialUnchanged", r1907Repeat.Outcome);
        Check.Equal(2, sent.Count);
        Check.Equal(Client110PreferencePackets.DungeonAndLifeNpcStateNoticeOpcode, sent[1].Opcode);

        // C2140: persists GrowthGuideWeaponSelection and pushes N2435([weapon+1, 0]) without ACK.
        sent.Clear();
        var c2140Handler = routes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110PreferencePackets.GrowthGuideUiInfoCommandOpcode)];
        var pkt2140 = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110PreferencePackets.GrowthGuideUiInfoCommandOpcode, 4, false, trimmedC2140, []);
        var r2140First = await c2140Handler.HandleAsync(pkt2140, context, CancellationToken.None);
        Check.Equal("Client110GrowthGuideUiInfoClientPreferenceSaved", r2140First.Outcome);
        Check.Equal((byte)2, account.Selected!.Gameplay.GrowthGuideWeaponSelection);
        Check.Equal(1, sent.Count);
        Check.Equal((byte)0, sent[0].Class);
        Check.Equal(Client110PreferencePackets.GrowthGuideUiInfoNoticeOpcode, sent[0].Opcode);
        Check.Bytes([2, 0], sent[0].Body);

        sent.Clear();
        var r2140Repeat = await c2140Handler.HandleAsync(pkt2140, context, CancellationToken.None);
        Check.Equal("Client110GrowthGuideUiInfoUnchanged", r2140Repeat.Outcome);
        Check.Equal(1, sent.Count);
        Check.Equal(Client110PreferencePackets.GrowthGuideUiInfoNoticeOpcode, sent[0].Opcode);
        Check.Bytes([2, 0], sent[0].Body);
    }

    private static Task Client110QuestSystemPastChaptersAndSideObjectives()
    {
        // 1. ParsePast(isClient110: true) must accept [archer] targets, 110 question quests (Q12884), and repeated [reward type] (Q21283),
        //    while 100-cap ParsePast(isClient110: false) stays strict and rejects [archer].
        const string archerEpicText = """
            [grade]
            `[epic]`
            [target character]
            `[swordman]` -1 -1 `[archer]` -1 -1
            [/target character]
            [level]
            103 10000
            [type]
            `[clear map]`
            [sub type]
            -1
            [int data]
            100004753
            [/int data]
            [reward type]
            `[item]`
            [reward int data]
            0 0
            [/reward int data]
            [pre required quest]
            12884
            [/pre required quest]
            """;
        var past110Archer = LocalQuestCatalog.ParsePast(13124, archerEpicText, isClient110: true);
        Check.True(past110Archer is not null && past110Archer.Id == 13124 && past110Archer.Level == 103,
            "110CN ParsePast must parse epic quests containing [archer] in [target character]");
        Check.Throws<InvalidDataException>(() => LocalQuestCatalog.ParsePast(13124, archerEpicText, isClient110: false));

        const string q12884Text = """
            [grade]
            `[epic]`
            [npc index]
            100000664
            [complete npc index]
            100000664
            [go guide]
            80 0 100000664 -1 `[bottom]`
            [job]
            `[all]`
            [grow type]
            -1
            [level]
            100 10000
            [type]
            `[question]`
            [sub type]
            -1
            [int data]
            100000664
            [/int data]
            [reward type]
            `[item]`
            [reward int data]
            0 0
            [/reward int data]
            [pre required quest]
            12883
            [/pre required quest]
            [question info]
            `q` `q` `a1` `a2`
            [/question info]
            """;
        var past12884 = LocalQuestCatalog.ParsePast(12884, q12884Text, isClient110: true);
        Check.True(past12884 is not null && past12884.QuestionChoices == 2,
            "110CN ParsePast must parse Q12884 question quest so Lv.100->109 past skip does not break");

        const string q21283Text = """
            [grade]
            `[epic]`
            [job]
            `[all]`
            [grow type]
            -1
            [level]
            110 10000
            [type]
            `[reach the range]`
            [sub type]
            1
            [int data]
            182 0 0 0 1600 500
            [/int data]
            [reward type]
            `[item]`
            [reward type]
            `[item]`
            [pre required quest]
            21237
            [/pre required quest]
            """;
        var past21283 = LocalQuestCatalog.ParsePast(21283, q21283Text, isClient110: true);
        Check.True(past21283 is not null && past21283.Id == 21283,
            "110CN ParsePast must tolerate identical repeated [reward type] declarations (Q21283)");

        // 2. LocalPastQuestsRules.AdvanceToChapter clears Lv.1~109 + target ancestors up to Q13763 (Ispins end)
        //    leaving Q21004 (Bakal mainline start) immediately open without clearing Q21004/Q21019.
        var pastChain = ImmutableArray.Create(
            new LocalPastQuestDefinition(3232, 31, -1, -1, -1, true, 0, [], [], [], [], [], [], "h3232"),
            new LocalPastQuestDefinition(12883, 100, -1, -1, -1, true, 0, [], [[12422]], [], [], [], [], "h12883"),
            new LocalPastQuestDefinition(12884, 100, -1, -1, -1, true, 0, [], [[12883]], [], [], [], [], "h12884") { QuestionChoices = 2 },
            new LocalPastQuestDefinition(13488, 109, -1, -1, -1, true, 0, [], [[12884]], [(12884, 0)], [], [], [], "h13488"),
            new LocalPastQuestDefinition(13734, 110, -1, -1, -1, true, 0, [], [[13488]], [], [], [], [], "h13734"),
            new LocalPastQuestDefinition(13763, 110, -1, -1, -1, true, 0, [], [[13734]], [], [], [], [], "h13763"),
            new LocalPastQuestDefinition(21004, 110, -1, -1, -1, true, 0, [], [[13763]], [], [], [], [], "h21004"),
            new LocalPastQuestDefinition(21019, 110, -1, -1, -1, true, 0, [], [[21004]], [], [], [], [], "h21019"));
        var stuckHero = new LocalCharacter(1, 0, "LiveHero110", 0, 110, 1, 1, MinimalFullStats(), 38, 1, 561, 234, 0, 0, "") with
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Quests = new LocalQuestState(
                    ImmutableDictionary<ushort, LocalActiveQuest>.Empty
                        .Add(3232, new LocalActiveQuest("h3232", [1], []))
                        .Add(12884, new LocalActiveQuest("h12884", [1], [])),
                    ImmutableDictionary<ushort, byte>.Empty.Add(12422, 1).Add(12883, 1))
            }
        };
        var bakalReady = LocalPastQuestsRules.AdvanceToChapter(stuckHero, pastChain, 13763, CancellationToken.None);
        Check.True(bakalReady.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)3232) != 0, "Old Lv.31 Q3232 must be cleared");
        Check.True(bakalReady.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)12884) == 1, "Q12884 branch must be cleared with answer 1");
        Check.True(bakalReady.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)13488) != 0 && bakalReady.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)13734) != 0 && bakalReady.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)13763) != 0,
            "All prerequisites through Ispins end Q13763 must be cleared");
        Check.True(bakalReady.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)21004) == 0 && bakalReady.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)21019) == 0,
            "Bakal mainline start Q21004 and end Q21019 must remain uncleared");
        Check.True(!bakalReady.Gameplay.Quests.Active.ContainsKey(3232) && !bakalReady.Gameplay.Quests.Active.ContainsKey(12884),
            "Cleared mainline quests must be removed from Active");

        // 3. 110CN side/guide objectives: clear dungeon index, legion content clear, clear a dungeon (subtype 6 pairs),
        //    guide meet npc, and HiddenFromNpc filtering ([exposed by npc] 0).
        const string q21031Text = """
            [grade]
            `[side]`
            [level]
            110 10000
            [dungeon info]
            100003219 -1
            [/dungeon info]
            [type]
            `[clear dungeon index]`
            [int data]
            100003219 1
            [/int data]
            [reward type]
            `[item]`
            [reward int data]
            10336284 9
            [/reward int data]
            [pre required quest]
            21019
            [/pre required quest]
            """;
        var q21031 = LocalQuestCatalog.Parse(21031, q21031Text, retainUnsupportedEligibility: true, isClient110: true);
        Check.Equal(LocalQuestKind.ClearDungeonIndex, q21031.Kind);
        Check.True(q21031.UnsupportedReason is null && !q21031.HasUnsupportedEligibility);

        const string q13714Text = """
            [grade]
            `[side]`
            [level]
            110 10000
            [type]
            `[legion content clear]`
            [sub type]
            -1
            [int data]
            0 1
            [/int data]
            [reward type]
            `[item]`
            [reward int data]
            10334652 10
            [/reward int data]
            [pre required quest]
            13763
            [/pre required quest]
            """;
        var q13714 = LocalQuestCatalog.Parse(13714, q13714Text, retainUnsupportedEligibility: true, isClient110: true);
        Check.Equal(LocalQuestKind.LegionContentClear, q13714.Kind);
        Check.True(q13714.UnsupportedReason is null && !q13714.HasUnsupportedEligibility);

        const string q26547Text = """
            [grade]
            `[side]`
            [level]
            110 10000
            [type]
            `[clear a dungeon]`
            [sub type]
            6
            [int data]
            400002192 -1 400002193 -1
            [/int data]
            [reward type]
            `[item]`
            [reward int data]
            0 0
            [/reward int data]
            """;
        var q26547 = LocalQuestCatalog.Parse(26547, q26547Text, retainUnsupportedEligibility: true, isClient110: true);
        Check.Equal(LocalQuestKind.ClearCondition, q26547.Kind);
        Check.True(q26547.UnsupportedReason is null);

        const string q4740HiddenText = """
            [grade]
            `[epic]`
            [exposed by npc]
            0
            [level]
            35 10000
            [type]
            `[meet npc]`
            [sub type]
            -1
            [int data]
            159
            [/int data]
            [reward type]
            `[item]`
            [reward int data]
            0 0
            [/reward int data]
            """;
        var q4740 = LocalQuestCatalog.Parse(4740, q4740HiddenText, retainUnsupportedEligibility: true, isClient110: true);
        Check.True(q4740.HiddenFromNpc, "110CN quests with [exposed by npc] 0 must be marked HiddenFromNpc");

        const string q26541GuideText = """
            [grade]
            `[guide]`
            [level]
            110 10000
            [type]
            `[meet npc]`
            [sub type]
            -1
            [int data]
            100001872
            [/int data]
            [synchronization account quest]
            1
            [reward type]
            `[item]`
            [reward int data]
            0 0
            [/reward int data]
            """;
        var q26541 = LocalQuestCatalog.Parse(26541, q26541GuideText, retainUnsupportedEligibility: true, isClient110: true);
        Check.Equal(LocalQuestKind.MeetNpc, q26541.Kind);
        Check.True(q26541.UnsupportedReason is null && !q26541.HasUnsupportedEligibility,
            "110CN [guide] meet-npc quest must be supported without unsupported eligibility");

        // Verify AdvanceDungeon clears ClearDungeonIndex (PreBakal 100003219), LegionContentClear (Ispins 100002985), and ClearCondition pairs (Stormy 400002193).
        var miniCatalog = new StaticQuestCatalog([q21031, q13714, q26547, q4740, q26541]);
        var runner = stuckHero with
        {
            Gameplay = stuckHero.Gameplay with
            {
                Quests = new LocalQuestState(
                    ImmutableDictionary<ushort, LocalActiveQuest>.Empty
                        .Add(21031, LocalQuestsRules.InitialActive(q21031))
                        .Add(13714, LocalQuestsRules.InitialActive(q13714))
                        .Add(26547, LocalQuestsRules.InitialActive(q26547)),
                    ImmutableDictionary<ushort, byte>.Empty.Add(21019, 1).Add(13763, 1))
            }
        };
        var dummyAssets = new LocalAssetsSnapshot(Guid.NewGuid(), 1, 1, 1, []);
        runner = LocalQuestsRules.AdvanceDungeon(runner, dummyAssets,
            new LocalQuestDungeonEvent("dungeon-clear:prebakal", 100003219, LocalQuestDungeonEventKind.DungeonCleared), miniCatalog);
        runner = LocalQuestsRules.AdvanceDungeon(runner, dummyAssets,
            new LocalQuestDungeonEvent("dungeon-clear:ispins", 100002985, LocalQuestDungeonEventKind.DungeonCleared), miniCatalog);
        runner = LocalQuestsRules.AdvanceDungeon(runner, dummyAssets,
            new LocalQuestDungeonEvent("dungeon-clear:stormy", 400002193, LocalQuestDungeonEventKind.DungeonCleared), miniCatalog);
        Check.Equal(0u, runner.Gameplay.Quests.Active[21031].Remaining[0]);
        Check.Equal(0u, runner.Gameplay.Quests.Active[13714].Remaining[0]);
        Check.Equal(0u, runner.Gameplay.Quests.Active[26547].Remaining[0]);

        // Verify HiddenFromNpc Q4740 is excluded from BuildAvailableQuestIds while guide Q26541 is included.
        var availIds = Client110QuestsCommerceModule.BuildAvailableQuestIds(stuckHero, miniCatalog);
        Check.True(!availIds.Contains((ushort)4740), "HiddenFromNpc quest Q4740 must not pollute N21 available list");
        Check.True(availIds.Contains((ushort)26541), "110CN guide quest Q26541 must appear in N21 available list");

        // Verify 100-cap Parse rejects 110-only clear dungeon index / legion content clear / guide.
        Check.Throws<InvalidDataException>(() => LocalQuestCatalog.Parse(21031, q21031Text, retainUnsupportedEligibility: true, isClient110: false));
        Check.Throws<InvalidDataException>(() => LocalQuestCatalog.Parse(13714, q13714Text, retainUnsupportedEligibility: true, isClient110: false));
        Check.Throws<InvalidDataException>(() => LocalQuestCatalog.Parse(26541, q26541GuideText, retainUnsupportedEligibility: true, isClient110: false));

        return Task.CompletedTask;
    }

    private static Task Client110GiftBoxOptionLevelSeedsGrowthEquipment()
    {
        const string dropValueEtc = """
            [random option level design]
            255 `epic` 0 8
            65 0 0 0 0 0 0 0 3000
            70 0 0 0 0 0 10000 0 2000
            75 0 0 0 10000 0 0 0 1000
            [/random option level design]
            [random option level design]
            98 `epic` 0 16
            65 0 0 0 0 0 0 0 0 0 0 0 0 0 10000 0 0
            70 0 0 0 0 0 0 0 0 0 0 0 0 0 0 10000 0
            75 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 10000
            [/random option level design]
            """;

        var parsedDropTables = Client110GrowthCatalog.ParseOptionDropTables(dropValueEtc);
        Check.True(parsedDropTables.Designs.ContainsKey((255, 4, 0)), "gid=255 epic drop table must parse");
        Check.True(parsedDropTables.Designs.ContainsKey((98, 4, 0)), "gid=98 epic drop table must parse");
        Check.Equal(75, parsedDropTables.Designs[(255, 4, 0)][3].Single().Level);
        Check.Equal(3, parsedDropTables.Designs[(255, 4, 0)][7].Length);

        string hashA = new('A', 64), hashB = new('B', 64);
        var resonanceCoat = new LocalItemTemplate(100051162u, LocalItemKind.Equipment, 9, 64, 14, 1, 35, 105, ushort.MaxValue, hashA)
        { PvfGiftItem = true, WornSlotIsNative = true };

        LocalItemTemplate MakeBoxTemplate(uint id) => new(id, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, hashB)
        { PvfGiftItem = true };

        LocalGiftBoxReward ResolveReward(uint id, uint count, string? _) =>
            id == resonanceCoat.TemplateId
                ? new LocalGiftBoxReward(id, count, resonanceCoat)
                : new LocalGiftBoxReward(id, count, null, "missing");

        string MakeSelectionBoxScript(int gid, int rarity, int col) => $$"""
            [stackable type]
            `[booster selection]` 0
            [action type]
            `[create random option level]` {{gid}} {{rarity}} {{col}}
            [/action type]
            [booster selection num]
            1
            [booster select category]
            0 0
            [equipment]
            100051162 1
            [/equipment]
            [/booster select category]
            """;

        var box490033502 = LocalPvfGiftBoxCatalog.Parse(MakeBoxTemplate(490033502), MakeSelectionBoxScript(255, 4, 3), ResolveReward, null, isClient110: true);
        Check.Equal(new LocalClient110OptionLevelRule(255, 4, 3), box490033502.OptionLevelRule);

        // 国服特供 490713519 (75级) 在 gid=98 上写 col=14，应自动 +1 对齐到 col=15 (75级)；韩服 ID 10347760 保持原 col=13 (65级)
        var box490713519 = LocalPvfGiftBoxCatalog.Parse(MakeBoxTemplate(490713519), MakeSelectionBoxScript(98, 4, 14), ResolveReward, null, isClient110: true);
        Check.Equal(new LocalClient110OptionLevelRule(98, 4, 15), box490713519.OptionLevelRule);

        var box10347760 = LocalPvfGiftBoxCatalog.Parse(MakeBoxTemplate(10347760), MakeSelectionBoxScript(98, 4, 13), ResolveReward, null, isClient110: true);
        Check.Equal(new LocalClient110OptionLevelRule(98, 4, 13), box10347760.OptionLevelRule);

        const string multiRandomScript = """
            [stackable type]
            `[booster]` 0
            [action type]
            `[multi create random option level]`
            [/action type]
            [booster info]
            [equipment random option]
            255 4 3 0 0 0 0 0 0 0 1 100051162 10000 1
            [/equipment random option]
            [/booster info]
            """;
        var multiBox = LocalPvfGiftBoxCatalog.Parse(MakeBoxTemplate(10336301), multiRandomScript, ResolveReward, null, isClient110: true);
        Check.Equal(new LocalClient110OptionLevelRule(255, 4, 3), multiBox.RandomPools[0].Entries[0].Reward.OptionLevelRule);

        // 端到端开盒验证：固定 75 级礼盒开出共鸣灵力上衣时必须写入 Lv75 精确经验 (755039) + 4 条固定词条，绝不再回退 Lv30
        var growth = new FakeOptionDropGrowthCatalog(parsedDropTables, resonanceCoat.TemplateId);
        var now = new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
        var hero = new LocalCharacter(101, 0, "Hero110", 0, 110, 1, 1,
            new LocalCharacterStats(ImmutableDictionary<string, long>.Empty), 39, 0, 100, 100, 0, 0, hashA)
        {
            Gameplay = LocalGameplayProfile.Empty with { Initialized = true }
        };
        var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [hero], hero);

        LocalAssetsSnapshot CreateAssetsWithBox(LocalItemTemplate boxTpl)
        {
            var boxGrant = LocalGiftBoxRules.Grant(boxTpl, 1, now);
            var boxRow = new LocalItemAsset(Guid.NewGuid(), boxTpl, 1, 0, 65, boxGrant.Attributes, boxGrant.Raw119,
                boxGrant.Detail.IsDefault ? [] : boxGrant.Detail);
            return new LocalAssetsSnapshot(account.OwnerGuid, account.Epoch, hero.Id, 1, []) { Items = [boxRow] };
        }

        var plan75 = LocalGiftBoxRules.Plan(account, CreateAssetsWithBox(box490033502.Template), 65,
            [new LocalGiftBoxSelection(resonanceCoat.TemplateId, 0)], box490033502, now, growth110: growth);
        var grantedCoat = plan75.Assets.Items.Single(r => r.Template.TemplateId == resonanceCoat.TemplateId);
        Check.True(grantedCoat.Attributes.Epic110Options is not null, "Lv75 box must populate Epic110Options");
        Check.Equal(growth.ExpForLevel(75), grantedCoat.Attributes.Epic110Options!.OptionExp);
        Check.Equal(75, growth.LevelForExp(grantedCoat.Attributes.Epic110Options.OptionExp));
        Check.Equal((ushort)39997, grantedCoat.Attributes.Epic110Options.Option0);
        Check.Equal((ushort)40000, grantedCoat.Attributes.Epic110Options.Option3);

        // 国服特供 490713519 同样必须开出固定 75 级
        var planChn75 = LocalGiftBoxRules.Plan(account, CreateAssetsWithBox(box490713519.Template), 65,
            [new LocalGiftBoxSelection(resonanceCoat.TemplateId, 0)], box490713519, now, growth110: growth);
        var grantedChnCoat = planChn75.Assets.Items.Single(r => r.Template.TemplateId == resonanceCoat.TemplateId);
        Check.Equal(75, growth.LevelForExp(grantedChnCoat.Attributes.Epic110Options!.OptionExp));

        // 区间随机礼盒 (255 4 7: 65w=3000, 70w=2000, 75w=1000) 按确定性随机数落到 70 级和 75 级
        var boxRange = LocalPvfGiftBoxCatalog.Parse(MakeBoxTemplate(490033532), MakeSelectionBoxScript(255, 4, 7), ResolveReward, null, isClient110: true);
        var planRand70 = LocalGiftBoxRules.Plan(account, CreateAssetsWithBox(boxRange.Template), 65,
            [new LocalGiftBoxSelection(resonanceCoat.TemplateId, 0)], boxRange, now, random: _ => 3500UL, growth110: growth);
        Check.Equal(70, growth.LevelForExp(planRand70.Assets.Items.Single(r => r.Template.TemplateId == resonanceCoat.TemplateId).Attributes.Epic110Options!.OptionExp));
        var planRand75 = LocalGiftBoxRules.Plan(account, CreateAssetsWithBox(boxRange.Template), 65,
            [new LocalGiftBoxSelection(resonanceCoat.TemplateId, 0)], boxRange, now, random: _ => 5500UL, growth110: growth);
        Check.Equal(75, growth.LevelForExp(planRand75.Assets.Items.Single(r => r.Template.TemplateId == resonanceCoat.TemplateId).Attributes.Epic110Options!.OptionExp));

        // 100 级/无 growth110 注入时保持零污染 (Epic110Options == null)
        var plan100 = LocalGiftBoxRules.Plan(account, CreateAssetsWithBox(box490033502.Template), 65,
            [new LocalGiftBoxSelection(resonanceCoat.TemplateId, 0)], box490033502, now, growth110: null);
        Check.True(plan100.Assets.Items.Single(r => r.Template.TemplateId == resonanceCoat.TemplateId).Attributes.Epic110Options is null,
            "100-cap path without growth110 must leave Epic110Options null");

        return Task.CompletedTask;
    }

    private static Task Client110PetHatchAndSkinCloneTransform2158()
    {
        // 1. C102 必须保留完整 3B (U8 list + U16 slot)，不能被截成 2B
        byte[] paddedC102 = new byte[16];
        paddedC102[0] = 7;
        paddedC102[1] = 4;
        paddedC102[2] = 0;
        byte[] trimmedC102 = Client110PacketCodec.TrimKnownC2SPadding(1, 102, paddedC102);
        Check.Equal(3, trimmedC102.Length);
        Check.Equal(((byte)7, (ushort)4), LocalPetHatchPackets.Read(trimmedC102));

        // 2. 110CN 弓箭手 (Job=16) 孵化全职业宠物蛋必须成功，限定职业蛋与 Job=17 仍被拒绝
        string hashEgg = new('e', 64), hashPet = new('b', 64);
        var eggTpl = new LocalSpecialTemplate(100330837u, LocalSpecialItemKind.Pet, 26, 0, 1, ushort.MaxValue, hashEgg);
        var petTpl = new LocalSpecialTemplate(100330838u, LocalSpecialItemKind.Pet, 26, 0, 1, ushort.MaxValue, hashPet);
        var eggCore = new byte[153];
        BinaryPrimitives.WriteUInt32LittleEndian(eggCore.AsSpan(2, 4), eggTpl.TemplateId);
        var eggRow = new LocalSpecialAsset(Guid.NewGuid(), eggTpl, 7, 4, new LocalItemAttributes(0, 0), eggCore.ToImmutableArray(),
            Pet: new LocalPetDetail(Guid.NewGuid(), 6u, "黄金波比蛋", 1, 0, 100, 100_000_000L, 0, 0, 0, 0));
        var archer = new LocalCharacter(102, 0, "Archer110", 16, 110, 1, 1,
            new LocalCharacterStats(ImmutableDictionary<string, long>.Empty), 39, 0, 100, 100, 0, 0, hashEgg)
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = LocalProgressionState.Empty with { Hp = 1000 },
                SpecialAssets = new LocalSpecialAssetsState([eggRow])
            }
        };
        var archerAcc = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [archer], archer);
        var archerAssets = new LocalAssetsSnapshot(archerAcc.OwnerGuid, archerAcc.Epoch, archer.Id, 1, []);
        var hatchCat = new FakePetHatchCatalog(new LocalPetHatchDefinition(eggTpl, petTpl, "黄金波比"));
        var hatchPlan = LocalPetHatchRules.Plan(archerAcc, archerAssets, new LocalPetHatchCommand(1, 7, 4), hatchCat, 1_760_000_000L);
        var hatchedPet = hatchPlan.Character.Gameplay.SpecialAssets.Items.Single(x => x.Location == 7 && x.Slot == 4);
        Check.Equal(petTpl.TemplateId, hatchedPet.Template.TemplateId);
        Check.Equal("黄金波比", hatchedPet.Pet!.Name);

        var restrictedEggTpl = eggTpl with { UsableJobs = 1 }; // 仅鬼剑士
        var restrictedRow = eggRow with { Template = restrictedEggTpl };
        var restrictedArcher = archer with
        {
            Gameplay = archer.Gameplay with { SpecialAssets = new LocalSpecialAssetsState([restrictedRow]) }
        };
        var restrictedAcc = archerAcc with { Characters = [restrictedArcher], Selected = restrictedArcher };
        Check.Throws<InvalidDataException>(() => LocalPetHatchRules.Plan(restrictedAcc, archerAssets, new LocalPetHatchCommand(2, 7, 4),
            new FakePetHatchCatalog(new LocalPetHatchDefinition(restrictedEggTpl, petTpl, "黄金波比")), 1_760_000_000L));

        // 3. C2158 稀有克隆皮肤装扮变换器：36B 编解码 + etc/transformskinavatar.etc 解析 + 端到端变换
        const string skinEtc = """
            [Material Skin]
            401580185 401580186
            [/Material Skin]
            [Skin Random]
            [job] `all`
            [list]
            401580186 401580194 401580197
            [/list]
            [/Skin Random]
            [Skin Random]
            [job] `swordman`
            [list]
            401580186 401580194 401580197
            [/list]
            [/Skin Random]
            """;
        var parsedSkin = Client110GrowthCatalog.ParseSkinClones(skinEtc);
        Check.True(parsedSkin.MaterialWeapons.Contains(401580185u), "Material Skin must parse");
        Check.True(parsedSkin.TargetsByJob[0].Contains(401580197u), "Swordman Skin Random must parse");

        byte[] body2158 = new byte[48];
        BinaryPrimitives.WriteUInt32LittleEndian(body2158.AsSpan(13, 4), 2u);         // mode = 2 (完美)
        body2158[17] = 0;                                                            // ticketList = 0
        BinaryPrimitives.WriteUInt16LittleEndian(body2158.AsSpan(18, 2), 65);        // ticketSlot
        BinaryPrimitives.WriteUInt32LittleEndian(body2158.AsSpan(20, 4), 490714338u);// ticketItemId
        body2158[24] = 1;                                                            // abilityIndex = 1 (智力+55)
        BinaryPrimitives.WriteUInt32LittleEndian(body2158.AsSpan(25, 4), 401580197u);// target = 75级稀有克隆皮肤
        body2158[29] = 1;                                                            // avatarList = 1
        BinaryPrimitives.WriteUInt16LittleEndian(body2158.AsSpan(30, 2), 12);        // avatarSlot
        BinaryPrimitives.WriteUInt32LittleEndian(body2158.AsSpan(32, 4), 401580185u);// source = 普通克隆皮肤
        byte[] trimmed2158 = Client110PacketCodec.TrimKnownC2SPadding(1, Client110GrowthPackets.SkinCloneTransformOpcode, body2158);
        Check.Equal(36, trimmed2158.Length);
        var req2158 = Client110GrowthPackets.ReadWeaponCloneTransform110(trimmed2158);
        Check.Equal(2u, req2158.TransformMode);
        Check.Equal(490714338u, req2158.TicketItemId);
        Check.Equal(401580197u, req2158.SelectedTargetTemplateId);

        string hashTicket = new('a', 64), hashSkinSrc = new('c', 64), hashSkinDst = new('d', 64);
        var ticketTpl = new LocalItemTemplate(490714338u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, hashTicket) { PvfGiftItem = true };
        var ticketGrant = LocalGiftBoxRules.Grant(ticketTpl, 1, new DateTimeOffset(2026, 11, 25, 14, 0, 0, TimeSpan.Zero));
        var ticketRow = new LocalItemAsset(Guid.NewGuid(), ticketTpl, 1, 0, 65, ticketGrant.Attributes, ticketGrant.Raw119, []);
        var skinSrcTpl = new LocalSpecialTemplate(401580185u, LocalSpecialItemKind.Avatar, 8, 100, 1, ushort.MaxValue, hashSkinSrc);
        var skinCore = new byte[153];
        BinaryPrimitives.WriteUInt32LittleEndian(skinCore.AsSpan(2, 4), skinSrcTpl.TemplateId);
        var skinRow = new LocalSpecialAsset(Guid.NewGuid(), skinSrcTpl, 1, 12, new LocalItemAttributes(1, 0), skinCore.ToImmutableArray(),
            Avatar: new LocalAvatarDetail(Guid.NewGuid(), ImmutableArray<byte>.Empty, ImmutableArray<byte>.Empty, 0));
        var swordman = new LocalCharacter(103, 0, "Sword110", 0, 110, 1, 1,
            new LocalCharacterStats(ImmutableDictionary<string, long>.Empty), 39, 0, 100, 100, 0, 0, hashSkinSrc)
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = LocalProgressionState.Empty with { Hp = 1000 },
                SpecialAssets = new LocalSpecialAssetsState([skinRow])
            }
        };
        var swAcc = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [swordman], swordman);
        var swAssets = new LocalAssetsSnapshot(swAcc.OwnerGuid, swAcc.Epoch, swordman.Id, 1, []) { Items = [ticketRow] };

        var skinCatalog = new FakeSkinCloneGrowthCatalog(490714338u, 401580185u, 401580197u, hashSkinDst);
        var skinCmd = new LocalClient110WeaponCloneTransformCommand(10, 2, 65, 490714338u, 1, 401580197u, 12, 401580185u, IsSkin: true);
        var skinPlan = LocalClient110GrowthRules.Plan(swAcc, swAssets, skinCmd, skinCatalog, 1_760_000_000L, 42);
        var transformedSkin = skinPlan.Character.Gameplay.SpecialAssets.Items.Single(x => x.Location == 1 && x.Slot == 12);
        Check.Equal(401580197u, transformedSkin.Template.TemplateId);
        Check.Equal(hashSkinDst, transformedSkin.Template.ResourceHash);
        Check.Equal((ushort)1, transformedSkin.Attributes.Durability);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(transformedSkin.Core153.AsSpan(11, 2)));
        Check.True(skinPlan.Assets.Items.All(x => x.Slot != 65), "Skin clone transformer ticket must be consumed");

        // 4. N108 必须包含稀有克隆武器/皮肤装扮变换器开关 (2626/2705) 与全套团本/军团开放开关，
        // 并在尾部第二段参数表注入拍卖行冷却事件 2413 (700/100ms)，避免 C182/C183 vector::at(1) 越界闪退
        ushort[] requiredOpenEvents = [181, 281, 282, 414, 462, 482, 621, 640, 641, 642, 776, 2449, 2505, 2506, 2519, 2626, 2631, 2705];
        foreach (ushort ev in requiredOpenEvents)
            Check.True(Client110FestivalItemsPackets.AlwaysOpenEndgameEventIds.Contains(ev), $"Missing N108 always-open event {ev}");
        byte[] n108 = Client110FestivalItemsPackets.EventVisibility108(Client110FestivalItemsPackets.AlwaysOpenEndgameEventIds);
        int paramSectionOffset = 2 + Client110FestivalItemsPackets.AlwaysOpenEndgameEventIds.Length * 15;
        Check.Equal(paramSectionOffset + 1 + Client110FestivalItemsPackets.EventParamEntryBytes, n108.Length);
        Check.Equal((byte)1, n108[paramSectionOffset]);
        Check.Equal(Client110FestivalItemsPackets.AuctionCooldownEventId,
            BinaryPrimitives.ReadUInt16LittleEndian(n108.AsSpan(paramSectionOffset + 1, 2)));
        Check.Equal(Client110FestivalItemsPackets.AuctionSearchCooldownMs,
            BinaryPrimitives.ReadInt32LittleEndian(n108.AsSpan(paramSectionOffset + 3, 4)));
        Check.Equal(Client110FestivalItemsPackets.AuctionActionCooldownMs,
            BinaryPrimitives.ReadInt32LittleEndian(n108.AsSpan(paramSectionOffset + 7, 4)));
        Check.True(n108.AsSpan(paramSectionOffset + 11, 40).IndexOfAnyExcept((byte)0) < 0,
            "Remaining 10 unused event 2413 parameters must be zero");
        Check.True(!Client110QuestPackets.SpecialChannelUnlockQuestIds.Contains(2903u), "Luke raid quest 2903 must not be forged in N342");
        Check.True(!Client110QuestPackets.SpecialChannelUnlockQuestIds.Contains(12829u), "Anton raid quest 12829 must not be forged in N342");
        Check.True(Client110QuestPackets.SpecialChannelUnlockQuestIds.Contains(21268u), "Removed ch87 gate quest 21268 must remain in SpecialChannelUnlockQuestIds");

        return Task.CompletedTask;
    }

    private sealed class FakePetHatchCatalog(LocalPetHatchDefinition def) : ILocalPetHatchCatalog
    {
        public LocalPetHatchDefinition? Get(uint egg) => egg == def.Egg.TemplateId ? def : null;
    }

    private sealed class FakeSkinCloneGrowthCatalog(uint ticketId, uint srcSkinId, uint dstSkinId, string dstHash) : ILocalClient110GrowthCatalog
    {
        public ulong Lv75Exp => Client110GrowthCatalog.Default.Lv75Exp;
        public ulong ExpForLevel(int level, bool isSeon110 = false) => Client110GrowthCatalog.Default.ExpForLevel(level, isSeon110);
        public int LevelForExp(ulong exp, bool isSeon110 = false) => Client110GrowthCatalog.Default.LevelForExp(exp, isSeon110);
        public ulong MaxExp(bool isSeon110 = false) => Client110GrowthCatalog.Default.MaxExp(isSeon110);
        public ImmutableArray<ushort> ValidCustomOptions(uint templateId, ushort wornSlot) => [];
        public Client110GrowthItemMeta? InspectStackable(uint templateId) =>
            templateId == ticketId ? new Client110GrowthItemMeta(ticketId, Client110GrowthItemKind.SkinCloneTransform, SubMode: 2) : null;
        public LocalItemTemplate? PrepareEquipmentTemplate(uint templateId) => null;
        public bool IsWeaponCloneMaterial(uint templateId) => false;
        public Client110WeaponCloneTarget? ResolveWeaponCloneTarget(byte job, uint sourceTemplateId, uint mode, uint requestedTargetTemplateId, int seed) => null;
        public bool IsSkinCloneMaterial(uint templateId) => templateId == srcSkinId || templateId == dstSkinId;
        public Client110WeaponCloneTarget? ResolveSkinCloneTarget(byte job, uint sourceTemplateId, uint mode, uint requestedTargetTemplateId, int seed)
            => IsSkinCloneMaterial(sourceTemplateId) && requestedTargetTemplateId == dstSkinId
                ? new Client110WeaponCloneTarget(dstSkinId, dstHash)
                : null;
    }

    private sealed class FakeOptionDropGrowthCatalog(Client110GrowthCatalog.OptionDropTables dropTables, uint resonanceEquipId) : ILocalClient110GrowthCatalog
    {
        public ulong Lv75Exp => Client110GrowthCatalog.Default.Lv75Exp;
        public ulong ExpForLevel(int level, bool isSeon110 = false) => Client110GrowthCatalog.Default.ExpForLevel(level, isSeon110);
        public int LevelForExp(ulong exp, bool isSeon110 = false) => Client110GrowthCatalog.Default.LevelForExp(exp, isSeon110);
        public ulong MaxExp(bool isSeon110 = false) => Client110GrowthCatalog.Default.MaxExp(isSeon110);
        public ImmutableArray<ushort> ValidCustomOptions(uint templateId, ushort wornSlot) => [];
        public Client110GrowthItemMeta? InspectStackable(uint templateId) => null;
        public Client110GrowthEquipmentMeta? InspectEquipment(uint templateId) =>
            templateId == resonanceEquipId
                ? new Client110GrowthEquipmentMeta(HasGrowthOptions: true, OnlyGrowthMaterial: true, FixedOption0: 39997, FixedOption1: 39998, FixedOption2: 39999, FixedOption3: 40000)
                : null;
        public int? RollOptionLevel(LocalClient110OptionLevelRule rule, bool isSeon110 = false, Func<ulong, ulong>? random = null)
        {
            if (!dropTables.Designs.TryGetValue((rule.GroupId, rule.RarityCode, 0), out var cols) || rule.ColumnIndex >= cols.Length)
                return null;
            var dist = cols[rule.ColumnIndex];
            if (dist.Length == 1) return dist[0].Level;
            ulong total = dist.Aggregate(0UL, (acc, x) => acc + x.Weight);
            ulong pick = (random?.Invoke(total) ?? 0UL) % total;
            foreach (var (lv, w) in dist) { if (pick < w) return lv; pick -= w; }
            return dist[^1].Level;
        }
        public LocalItemTemplate? PrepareEquipmentTemplate(uint templateId) => null;
        public bool IsWeaponCloneMaterial(uint templateId) => false;
        public Client110WeaponCloneTarget? ResolveWeaponCloneTarget(byte job, uint sourceTemplateId, uint mode, uint requestedTargetTemplateId, int seed) => null;
    }

    private sealed class StaticQuestCatalog(IReadOnlyList<LocalQuestDefinition> defs) : ILocalQuestCatalog
    {
        private readonly ImmutableDictionary<ushort, LocalQuestDefinition> _byId = defs.ToImmutableDictionary(d => d.Id);
        public ImmutableArray<LocalQuestDefinition> All { get; } = defs.ToImmutableArray();
        public LocalQuestDefinition? Get(ushort id) => _byId.GetValueOrDefault(id);
        public uint ExperienceReward(LocalQuestDefinition quest, byte level) => 0;
        public bool TolerateCrossVersionActive => true;
    }

    private static async Task Client110DisassemblyNpcAndOnDemandRecipe()
    {
        const uint disassemblerNpc = 400001901u;
        const uint nonDisassemblerNpc = 400001902u;
        const uint cubeId = 3037u;
        const uint dropEpic105 = 100400001u;
        const uint noValueEpic110 = 100400002u;
        const uint forbiddenEquip = 100400003u;

        var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["equipment/pricetable.tbl"] = "[rate]\n1 1 1 1 1 1 1\n[/rate]",
            ["etc/disjoint.etc"] =
                "[event result]\n[/event result]\n" +
                "[independent result]\n[/independent result]\n" +
                "[exclude additional result expand]\n[/exclude additional result expand]\n" +
                "[cube creation const]\n100 1 1 1 1 1\n[/cube creation const]\n" +
                "[cube index]\n[no element]\n3037\n[/cube index]\n" +
                "[additional result]\n0 0 0 0 0\n[/additional result]\n" +
                "[additional result const]\n0 0 0 0 0\n[/additional result const]\n" +
                "[additional result expand]\n0 0 0 0 0\n[/additional result expand]\n" +
                "[additional result expand const]\n0 0 0 0 0\n[/additional result expand const]\n",
            ["npc/disassembler.npc"] = "[role]\n`[disjoint item]` 1\n[/role]",
            ["npc/merchant_only.npc"] = "[role]\n[/role]",
            ["stackable/cube.stk"] = "[name]\n`无色小晶块`\n[rarity]\n0\n[price]\n5\n[value]\n10\n[stackable type]\n`[waste]` 0\n[minimum level]\n1\n[usable job]\n`[all]`\n[stack limit]\n100000\n",
            ["equipment/epic105.equ"] = "[name]\n`105史诗`\n[rarity]\n4\n[minimum level]\n105\n[price]\n50000\n[value]\n50000\n[equipment type]\n`[coat]`\n",
            ["equipment/epic110_noval.equ"] = "[name]\n`110无价史诗`\n[rarity]\n4\n[minimum level]\n110\n[equipment type]\n`[coat]`\n",
            ["equipment/forbidden.equ"] = "[name]\n`禁分解`\n[rarity]\n4\n[minimum level]\n105\n[disjoint]\n0\n[price]\n50000\n[value]\n50000\n[equipment type]\n`[coat]`\n",
            ["etc/(r)cerashop.etc"] = "[recoveryitem]\n99 3037 1 0 0 1 `cube` 0 0\n[/recoveryitem]\n",
            ["etc/chn_coupon.etc"] = "",
            ["etc/chn_cerashop_multibonus.etc"] = "",
            ["etc/accountcargo.etc"] = "",
            ["etc/mileage.etc"] = "",
            ["etc/package.etc"] = "",
        };
        var indices = new Dictionary<string, IReadOnlyDictionary<long, string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["town"] = new Dictionary<long, string>(),
            ["npc"] = new Dictionary<long, string>
            {
                [disassemblerNpc] = "npc/disassembler.npc",
                [nonDisassemblerNpc] = "npc/merchant_only.npc"
            },
            ["itemshop"] = new Dictionary<long, string>(),
            ["equipment"] = new Dictionary<long, string>
            {
                [dropEpic105] = "equipment/epic105.equ",
                [noValueEpic110] = "equipment/epic110_noval.equ",
                [forbiddenEquip] = "equipment/forbidden.equ"
            },
            ["stackable"] = new Dictionary<long, string>
            {
                [cubeId] = "stackable/cube.stk"
            }
        };

        var gmFixture = await LocalGmGameTests.New("client110-disassembly-legion");
        var characterInLegionLobby = gmFixture.Account.Selected! with { Town = 146, Area = 1, Level = 110 };

        // 110CN mode: admits valid PVF disassembler NPC even in special lobby (Town=146), rejects non-disassembler/zero NPC,
        // preheats dropped 105 equipment on demand, falls back for zero-value 110 equipment, and still blocks disjoint=0.
        var catalog110 = LocalCommerceCatalog.Parse(texts, indices, ResourceBudgetPolicy.Client110);
        catalog110.Prepare();
        catalog110.RequireDisassembly(characterInLegionLobby, disassemblerNpc);
        Check.Throws<InvalidDataException>(() => catalog110.RequireDisassembly(characterInLegionLobby, nonDisassemblerNpc));
        Check.Throws<InvalidDataException>(() => catalog110.RequireDisassembly(characterInLegionLobby, 0));

        var rewards105 = catalog110.NpcDisassemblyRewards(dropEpic105);
        Check.True(rewards105.TryGetValue(cubeId, out uint c105) && c105 > 0, "105 drop must preheat on demand");

        var rewards110 = catalog110.NpcDisassemblyRewards(noValueEpic110);
        Check.True(rewards110.TryGetValue(cubeId, out uint c110) && c110 >= 110, "110 no-value equip must produce fallback cubes");

        Check.Throws<InvalidDataException>(() => catalog110.NpcDisassemblyRewards(forbiddenEquip));

        // 100-cap mode stays strictly closed for unplaced NPC & unpreheated drop.
        var catalog100 = LocalCommerceCatalog.Parse(texts, indices, ResourceBudgetPolicy.Default100);
        catalog100.Prepare();
        Check.Throws<InvalidDataException>(() => catalog100.RequireDisassembly(characterInLegionLobby, disassemblerNpc));
        Check.Throws<InvalidDataException>(() => catalog100.NpcDisassemblyRewards(dropEpic105));
    }

    private sealed record SeedBuffStateOutcome(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : IModuleOutcome
    {
        public string Status => "Seed110Buff";
        public ImmutableArray<IModuleState> StateChanges => [Account, Assets, LocalDungeonState.Empty];
    }

    private static async Task Client110BuffRegistration1421AndMode1Projection()
    {
        // 1. Live-captured 110CN C1421 is 21B wire (13B header + 8B AES block = 6B payload + 2B zero pad)
        byte[] padded1421 = Convert.FromHexString("0C000C0009000000");
        byte[] trimmed1421 = Client110PacketCodec.TrimKnownC2SPadding(1, 1421, padded1421);
        Check.Equal(6, trimmed1421.Length);
        var parsed = LocalBuffRegistrationPackets.Read(trimmed1421);
        Check.Equal((ushort)12, parsed.Skill);
        Check.Equal((byte)12, parsed.Part);
        Check.Equal((byte)0, parsed.List);
        Check.Equal((ushort)9, parsed.Slot);

        // Non-zero trailing byte must NOT be trimmed
        byte[] nonZeroPad1421 = Convert.FromHexString("0C000C0009000001");
        Check.Bytes(nonZeroPad1421, Client110PacketCodec.TrimKnownC2SPadding(1, 1421, nonZeroPad1421));

        // 2. End-to-end 110CN bridge route registration + 110CN Mode1 (offset 66) actor rebuild -> N1360 restore
        LocalGmGameTests.Fixture? f = null;
        ICommandExecutor? buffExecutor = null;
        var seedExec = new DelegateExecutor((cmd, ctx, ct) => cmd is ObserveFrameCommand
            ? ValueTask.FromResult(new CommandEffect("Seed110Buff", new SeedBuffStateOutcome(f!.Account, f.Assets)))
            : buffExecutor!.ExecuteAsync(cmd, ctx, ct));
        await using var owner = new GameSession(8, seedExec);
        f = await BuffRegistrationTests.New("client110-buff-1421", owner.Id);
        var source = LocalItemRules.All(f.Assets).First();
        buffExecutor = new LocalBuffRegistrationExecutor(f.Store, new LocalGameplayRulesTests.SkillsCatalog(), new FoundationExecutor());
        await owner.SubmitAsync(new ObserveFrameCommand("Seed110Buff"));

        var sentFrames = new List<WirePacket>();
        var nativeView = new BuffRegistrationTests.NativeView();
        var ctx110 = new RouteContext(owner, (bytes, _) =>
        {
            var wire = PacketCodec.Decode(bytes, TransportKind.Game, PacketDirection.ServerToClient);
            sentFrames.Add(wire);
            if (wire is { Class: 0, Opcode: 2 } && wire.Body[0] == 1)
            {
                Check.Equal(f.Account.Selected!.Id, BinaryPrimitives.ReadUInt16LittleEndian(wire.Body.AsSpan(5 + Client110EntryPackets.Mode1HeaderBytes)));
                nativeView.Items.Clear();
            }
            if (wire.Opcode is 1360 or 1361)
                nativeView.Apply(wire.Opcode, wire.Body);
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        // Wrap a fake 110CN Mode1 emitter route + C1421 via LocalBuffRegistrationModule.Routes (same adapter used by CreateClient110BridgeRoutes)
        var mode1Route = new DelegateFrameHandler(async (pkt, rc, ct) =>
        {
            var view = LocalEntryModule.View(rc.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!);
            await rc.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 2, pkt.Sequence, Client110EntryPackets.Mode1(view)), ct);
            return new("Client110Mode1Emitted");
        });
        // The bag-target C907 path sends the same full N13 on both sides of the ACK.
        var item = LocalAssetsModule.ItemView(source);
        var bag = Client110AssetsPackets.Bag(0, [item]);
        var inventoryRoute = new DelegateFrameHandler(async (pkt, rc, ct) =>
        {
            if (pkt.Opcode == 907)
            {
                await rc.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 13, pkt.Sequence, bag), ct);
                await rc.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, 907, pkt.Sequence, [1]), ct);
                await rc.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 13, pkt.Sequence, bag), ct);
            }
            else
                await rc.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, pkt.Opcode, pkt.Sequence, pkt.Body), ct);
            return new("InventoryEmitted");
        });
        var wrappedRoutes = LocalBuffRegistrationModule.Routes(
            [new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 16), mode1Route),
             new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 907), inventoryRoute),
             new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 13), inventoryRoute),
             new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 14), inventoryRoute)],
            () => DateTimeOffset.FromUnixTimeSeconds(1)).ToDictionary(kv => kv.Key, kv => kv.Value);

        // Register weapon first with Skill=0 (matches real 110CN client clicking equipment before selecting buff skill)
        byte[] equipOnlyBody = new PacketWriter(6).U16(0).U8(12).U8(0).U16(source.Slot).Bytes();
        var equipPkt = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 1421, 1, equipOnlyBody), TransportKind.Game, PacketDirection.ClientToServer);
        var equipRes = await wrappedRoutes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1421)].HandleAsync(equipPkt, ctx110, default);
        Check.Equal("LocalBuffRegistrationAccepted", equipRes.Outcome);
        Check.Equal((ushort)0, nativeView.Skill);
        Check.Equal(((byte)0, source.Slot), nativeView.Items[12]);

        // Refreshing a registered item cannot select a skill on the player's behalf.
        sentFrames.Clear();
        var bagPkt = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 13, 1, bag),
            TransportKind.Game, PacketDirection.ClientToServer);
        await wrappedRoutes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, 13)].HandleAsync(bagPkt, ctx110, default);
        Check.Equal(1, sentFrames.Count);
        Check.Equal((ushort)0, nativeView.Skill);

        // Select buff skill using real 110CN sentinel List=50 (Part=38, Slot=65535); empty slots in N1361 must carry List=50
        sentFrames.Clear();
        byte[] selectSkillBody = new PacketWriter(6).U16(12).U8(LocalBuffRegistrationRules.PartCount).U8(LocalBuffRegistrationPackets.Client110NoList).U16(ushort.MaxValue).Bytes();
        var selectPkt = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 1421, 2, selectSkillBody), TransportKind.Game, PacketDirection.ClientToServer);
        var selectRes = await wrappedRoutes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1421)].HandleAsync(selectPkt, ctx110, default);
        Check.Equal("LocalBuffRegistrationAccepted", selectRes.Outcome);
        Check.True(sentFrames.Any(p => p is { Class: 1, Opcode: 1421 } && p.Body.Length == 1 && p.Body[0] == 1));
        Check.Equal((ushort)12, nativeView.Skill);
        Check.Equal(((byte)0, source.Slot), nativeView.Items[12]);
        var n1361 = sentFrames.Last(p => p is { Class: 0, Opcode: 1361 });
        Check.Equal(LocalBuffRegistrationPackets.Client110NoList, n1361.Body[2 + 1 + 13 * 5 + 2]);

        // Emit 110CN Mode1 (61B header, actor id at offset 66) -> ObserveProjection MUST detect rebuild and emit N1360 with List=50 on empty slots
        sentFrames.Clear();
        var rebuildPkt = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 16, 3, []), TransportKind.Game, PacketDirection.ClientToServer);
        await wrappedRoutes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, 16)].HandleAsync(rebuildPkt, ctx110, default);
        Check.Equal(1, sentFrames.Count(p => p is { Class: 0, Opcode: 2 }));
        var n1360 = sentFrames.Single(p => p is { Class: 0, Opcode: 1360 });
        Check.Equal(LocalBuffRegistrationPackets.Client110NoList, n1360.Body[1 + 13 * 5 + 2]);
        Check.Equal(((byte)0, source.Slot), nativeView.Items[12]);

        // No change to owner, revision, UID, list or slot. Restore once *after* the last
        // inventory packet. Sending the saved skill alone would toggle it off.
        async Task Refresh(ushort opcode, byte[] body, bool expectRestore)
        {
            sentFrames.Clear();
            var pkt = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, opcode, 5, body),
                TransportKind.Game, PacketDirection.ClientToServer);
            await wrappedRoutes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode)].HandleAsync(pkt, ctx110, default);
            int replies = opcode == 907 ? 3 : 1;
            Check.Equal(replies + (expectRestore ? 2 : 0), sentFrames.Count);
            if (expectRestore)
            {
                Check.True(sentFrames[^2] is { Class: 0, Opcode: 1361, Sequence: 5 });
                Check.True(sentFrames[^1] is { Class: 0, Opcode: 1361, Sequence: 5 });
                Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(sentFrames[^2].Body));
                Check.Bytes(n1361.Body, sentFrames[^1].Body);
            }
            Check.Equal((ushort)12, nativeView.Skill);
            Check.Equal(((byte)0, source.Slot), nativeView.Items[12]);
        }
        var avatarRows = Client110FestivalItemsPackets.AvatarWorn188(
            [new LocalSpecialItemView(1, 777, 1, 0, new byte[153], new LocalAvatarWireDetail([], [], 0))]);
        Check.True(Client110AssetsPackets.RefreshesSlot(14, avatarRows, 3, 11));
        Check.True(!Client110AssetsPackets.RefreshesSlot(14, avatarRows, 3, 12));
        await Refresh(907, [], true);
        await Refresh(13, Client110AssetsPackets.Cargo(2, 24, []), false);
        await Refresh(14, Client110AssetsPackets.OrdinaryBagDelta(0, [item with { Slot = 33 }]), false);
        await Refresh(14, Client110AssetsPackets.OrdinaryBagDelta(0, [item with { Slot = 33 }, item]), true);
        await Refresh(13, bag, true);

        // Unregister weapon using 110CN sentinel List=50, Slot=65535 -> must remove part 12 cleanly
        sentFrames.Clear();
        byte[] unregBody = new PacketWriter(6).U16(12).U8(12).U8(LocalBuffRegistrationPackets.Client110NoList).U16(ushort.MaxValue).Bytes();
        var unregPkt = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 1421, 4, unregBody), TransportKind.Game, PacketDirection.ClientToServer);
        var unregRes = await wrappedRoutes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1421)].HandleAsync(unregPkt, ctx110, default);
        Check.Equal("LocalBuffRegistrationAccepted", unregRes.Outcome);
        Check.True(!nativeView.Items.ContainsKey(12), "110CN List=50 unregister must clear part 12");

        // 100-cap context stays strict: List=50 is rejected and default Equipment wire still encodes List=49
        var ctx100 = new RouteContext(owner, (_, _) => ValueTask.CompletedTask, (_, _) => ValueTask.CompletedTask) { Client110Bridge = false };
        var rejRes = await wrappedRoutes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1421)].HandleAsync(selectPkt, ctx100, default);
        Check.Equal("LocalBuffRegistrationRejected", rejRes.Outcome);
        Check.Equal(LocalBuffRegistrationPackets.DefaultNoList, LocalBuffRegistrationPackets.Equipment([])[1 + 13 * 5 + 2]);
    }

    private sealed class FixedTownRoutes : ILocalTownRoutes
    {
        public bool IsRoom(ushort town, ushort area) => false;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => true;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => true;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => null;
        public int? DungeonGate(ushort town, ushort area) => 186;
    }

    private sealed class FixedDungeonCatalog(LocalDungeonDefinition definition) : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate, byte level) => [definition.Id];
        public LocalDungeonDefinition? Get(int gate, uint id, byte level) => id == definition.Id ? definition : null;
    }

    private sealed class FixedExpCatalog : ILocalDungeonExperienceCatalog
    {
        public string Hash { get; } = new('E', 64);
        public uint Reward(uint monsterLevel, uint playerLevel, uint type, decimal multiplier) => 10;
    }

    private sealed class FixedProgressionCatalog : ILocalProgressionCatalog
    {
        public byte EffectiveMaxLevel => 110;
        public long ThresholdForNext(byte level) => level >= 110 ? 0 : 1_000_000;
        public ushort SkillPointsAtLevel(byte level) => 0;
        public LocalCharacterStats Growth(byte job, byte level, byte growType, LocalCharacterStats saved) => saved;
    }

    private static LocalDungeonDeathCommand PlayerKillReport(ushort actor, ushort playerId)
    {
        byte[] body = new byte[74 + 14];
        BinaryPrimitives.WriteUInt32LittleEndian(body, actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), playerId);
        body[30] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(31), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(33), playerId);
        return new LocalDungeonDeathCommand(actor, playerId, [.. body]);
    }

    private static async Task Client110StoryLayerTransitionsAndEmptyBossBase()
    {
        string hash = new('C', 64);

        async Task<(LocalGmGameTests.Fixture F, LocalDungeonExecutor Nav, LocalDungeonCombatExecutor Combat)> SetupRun(
            string tag, LocalDungeonDefinition def, ILocalQuestCatalog quests, params LocalQuestDefinition[] activeQuests)
        {
            var f = await LocalGmGameTests.New(tag);
            var active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty;
            foreach (var q in activeQuests) active = active.Add(q.Id, LocalQuestsRules.InitialActive(q));
            var selected = f.Account.Selected! with
            {
                Level = 110,
                Gameplay = f.Account.Selected!.Gameplay with
                {
                    Initialized = true,
                    Quests = LocalQuestState.Empty with { Active = active }
                }
            };
            using (var w = await f.Store.PrepareGameplayChangeAsync(f.Account, f.Assets, selected, f.Assets, default))
            { w.Commit(); f.Account = w.ProposedAccount; f.Assets = w.ProposedAssets; }
            var run = new LocalDungeonState(f.Account.OwnerGuid, f.Account.Epoch, f.Account.Selected!.Id,
                LocalDungeonPhase.Loading, 186, [def.Id], def)
            {
                RunId = Guid.NewGuid(),
                Room = def.Start,
                ActorFirst = 402,
                RewardLevel = 110,
                Visited = ImmutableHashSet.Create((def.Start.X, def.Start.Y)),
                MonsterExperienceTotals = [0, 0, 0, 0]
            };
            f.Apply(new CommandEffect("Seed", new SeedRunOutcome(f.Account, f.Assets, run)));
            var nav = new LocalDungeonExecutor(f.Store, new FixedTownRoutes(), new FixedDungeonCatalog(def), new FoundationExecutor(), f.Store, quests, clientDelegatedCombat: true);
            var combat = new LocalDungeonCombatExecutor(f.Store, quests, new FixedProgressionCatalog(), new FixedExpCatalog(), new FoundationExecutor(), enabled: true);
            return (f, nav, combat);
        }

        // Case 1A: 100003131 (Nasau Forest, Q13722) shape — non-blocking base NPCs (0,1) -> layered combat (8 mobs) -> move right (1,1)
        {
            var q13722 = LocalQuestCatalog.Parse(13722,
                "[grade]\n`[episode]`\n[job]\n`[all]`\n[level]\n110 10000\n[type]\n`[clear map]`\n[sub type]\n-1\n[int data]\n100007594\n[/int data]\n[dungeon info]\n100003131 -1\n[/dungeon info]",
                retainUnsupportedEligibility: false, isClient110: true);
            var quests = new StaticQuestCatalog([q13722]);
            var startLayer = new LocalDungeonRoom(0, 1, 100007587,
                [new(109013589, 110, 0, true), new(109013590, 110, 0, true)], 0);
            var startRoom = new LocalDungeonRoom(0, 1, 100007595,
                [new(109014716, 110, 0, false), new(109014714, 110, 0, false)], 1)
            { CinematicLayer = startLayer };
            var nextRoom = new LocalDungeonRoom(1, 1, 100007594, [new(75099, 110, 3, true) { Dummy = true }], 4);
            var def = new LocalDungeonDefinition(100003131, 110, 0, 1, 1, startRoom)
            {
                Rooms = [startRoom, nextRoom],
                QuestConnections = ImmutableHashSet.Create((ushort)13722),
                ResourceHash = hash,
                BasisLevel = 110,
                DisableDrops = true
            };
            Check.True(LocalWisdomStory.Layer(def, startRoom));
            var (f, nav, combat) = await SetupRun("client110-nasau-100003131", def, quests, q13722);
            var loaded = (LocalDungeonOutcome)f.Apply(await nav.ExecuteAsync(new LocalDungeonLoadedCommand(), f.Context, default)).Outcome!;
            Check.Equal(LocalDungeonStatus.Loaded, loaded.Result);
            Check.True(loaded.Run.ClearedRooms.Contains((0, 1)), "Non-blocking base room must commit empty-room clear on Loaded");
            Check.True(!loaded.Run.DungeonCleared);

            // C45 mode=1 into 100007587 MUST succeed via RequireCommittedRoomClear (no missing death receipt!)
            var toLayer = (LocalDungeonOutcome)f.Apply(await nav.ExecuteAsync(new LocalDungeonMoveCommand(0, 1) { Layer = true, Sequence = 10 }, f.Context, default)).Outcome!;
            Check.Equal(LocalDungeonStatus.RoomStarted, toLayer.Result);
            Check.True(toLayer.Run.InCinematicLayer && toLayer.Run.Scene!.MapId == 100007587u);
            var layerLoaded = (LocalDungeonOutcome)f.Apply(await nav.ExecuteAsync(new LocalDungeonLoadedCommand(), f.Context, default)).Outcome!;
            Check.Equal(LocalDungeonStatus.Loaded, layerLoaded.Result);

            ushort layerBase = LocalDungeonNavigation.SceneActorBase(layerLoaded.Run);
            Check.Equal((ushort)404, layerBase);
            for (int i = 0; i < 2; i++)
            {
                var kill = (LocalDungeonCombatOutcome)f.Apply(await combat.ExecuteAsync(
                    PlayerKillReport(checked((ushort)(layerBase + i)), f.Account.Selected!.Id), f.Context, default)).Outcome!;
                Check.True(kill.Result == LocalDungeonCombatStatus.Accepted, $"Case1A kill i={i}: {kill.Result} {kill.Reason}");
            }
            var moveNext = (LocalDungeonOutcome)f.Apply(await nav.ExecuteAsync(new LocalDungeonMoveCommand(1, 1), f.Context, default)).Outcome!;
            Check.Equal(LocalDungeonStatus.RoomStarted, moveNext.Result);
            Check.Equal(100007594u, moveNext.Run.Room!.MapId);
        }

        // Case 1B: First base actor non-blocking, second base actor blocking -> killing index 1 opens layer
        {
            var quests = new StaticQuestCatalog([]);
            var layer = new LocalDungeonRoom(0, 0, 100008501, [new(109015002, 110, 3, true)], 0);
            var baseRoom = new LocalDungeonRoom(0, 0, 100008266,
                [new(109014716, 110, 0, false), new(109015001, 110, 0, true)], 0)
            { CinematicLayer = layer };
            var def = new LocalDungeonDefinition(100003267, 110, 0, 0, 0, baseRoom)
            { Rooms = [baseRoom], ResourceHash = hash, BasisLevel = 110, DisableDrops = true };
            var (f, nav, combat) = await SetupRun("client110-nonblocking-first-base", def, quests);
            f.Apply(await nav.ExecuteAsync(new LocalDungeonLoadedCommand(), f.Context, default));
            ushort first = LocalDungeonNavigation.ActorBase(f.Context.Snapshot.Get<LocalDungeonState>()!);
            var kill = (LocalDungeonCombatOutcome)f.Apply(await combat.ExecuteAsync(
                PlayerKillReport(checked((ushort)(first + 1)), f.Account.Selected!.Id), f.Context, default)).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Accepted, kill.Result);
            var toLayer = (LocalDungeonOutcome)f.Apply(await nav.ExecuteAsync(new LocalDungeonMoveCommand(0, 0) { Layer = true, Sequence = 11 }, f.Context, default)).Outcome!;
            Check.Equal(LocalDungeonStatus.RoomStarted, toLayer.Result);
            Check.Equal(100008501u, toLayer.Run.Scene!.MapId);
        }

        // Case 2: Empty-base Boss room with blocking combat layer (100002781 Q13128 shape) -> Loaded does NOT freeze DungeonCleared
        {
            var q13128 = LocalQuestCatalog.Parse(13128,
                "[grade]\n`[episode]`\n[job]\n`[all]`\n[level]\n110 10000\n[type]\n`[clear map]`\n[sub type]\n-1\n[int data]\n100005059\n[/int data]\n[dungeon info]\n100002781 -1\n[/dungeon info]",
                retainUnsupportedEligibility: false, isClient110: true);
            var quests = new StaticQuestCatalog([q13128]);
            var bossLayer = new LocalDungeonRoom(0, 0, 100005059, [new(109013999, 110, 3, true)], 0);
            var bossBase = new LocalDungeonRoom(0, 0, 100004785, [new(109014716, 110, 0, false)], 0)
            { CinematicLayer = bossLayer };
            var def = new LocalDungeonDefinition(100002781, 110, 0, 0, 0, bossBase)
            {
                Rooms = [bossBase],
                QuestConnections = ImmutableHashSet.Create((ushort)13128),
                ResourceHash = hash,
                BasisLevel = 110,
                DisableDrops = true
            };
            var (f, nav, combat) = await SetupRun("client110-empty-boss-combat-layer", def, quests, q13128);
            var baseLoaded = (LocalDungeonOutcome)f.Apply(await nav.ExecuteAsync(new LocalDungeonLoadedCommand(), f.Context, default)).Outcome!;
            Check.True(!baseLoaded.Run.DungeonCleared, "Empty boss base with blocking combat layer must NOT set DungeonCleared on Loaded");
            Check.Equal(1u, f.Account.Selected!.Gameplay.Quests.Active[13128].Remaining[0]);

            var toLayer = (LocalDungeonOutcome)f.Apply(await nav.ExecuteAsync(new LocalDungeonMoveCommand(0, 0) { Layer = true, Sequence = 12 }, f.Context, default)).Outcome!;
            Check.Equal(LocalDungeonStatus.RoomStarted, toLayer.Result);
            var layerLoaded = (LocalDungeonOutcome)f.Apply(await nav.ExecuteAsync(new LocalDungeonLoadedCommand(), f.Context, default)).Outcome!;
            ushort bossActor = LocalDungeonNavigation.SceneActorBase(layerLoaded.Run);
            var bossKill = (LocalDungeonCombatOutcome)f.Apply(await combat.ExecuteAsync(
                PlayerKillReport(bossActor, f.Account.Selected!.Id), f.Context, default)).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Accepted, bossKill.Result);
            Check.True(bossKill.Run.DungeonCleared, "Killing boss inside combat layer must complete the dungeon");
            Check.Equal(0u, f.Account.Selected!.Gameplay.Quests.Active[13128].Remaining[0]);
        }

        // Q13128: the blocking cinematic NPC is reported first, then the real boss.
        {
            var q = LocalQuestCatalog.Parse(13128,
                "[grade]\n`[episode]`\n[job]\n`[all]`\n[level]\n110 10000\n[type]\n`[clear map]`\n[sub type]\n-1\n[int data]\n100005059\n[/int data]\n[dungeon info]\n100002781 -1\n[/dungeon info]",
                retainUnsupportedEligibility: false, isClient110: true);
            var quests = new StaticQuestCatalog([q]);
            var layer = new LocalDungeonRoom(4, 0, 100005059,
                [new(109013494, 103, 0, true), new(109013496, 103, 0, false), new(109013488, 103, 3, true)], 0);
            var baseRoom = new LocalDungeonRoom(4, 0, 100004785,
                [new(109014032, 103, 3, false){ Dummy=true }, new(109013496, 103, 0, false),
                 new(109013494, 103, 0, false), new(63821, 103, 3, false){ Dummy=true }], 0) { CinematicLayer=layer };
            var def = new LocalDungeonDefinition(100002781, 110, 0, 4, 0, baseRoom)
            { Rooms=[baseRoom], QuestConnections=ImmutableHashSet.Create((ushort)13128), ResourceHash=hash,
              BasisLevel=110, DisableDrops=true, Client110RelaxedStory=true };
            var (f, nav, combat) = await SetupRun("q13128-zelle-deferred-layer-cleanup", def, quests, q);
            await using var fixture = f;
            f.Apply(await nav.ExecuteAsync(new LocalDungeonLoadedCommand(), f.Context, default));
            var layerMove=(LocalDungeonOutcome)f.Apply(await nav.ExecuteAsync(new LocalDungeonMoveCommand(4,0){Layer=true,Sequence=31},f.Context,default)).Outcome!;
            Check.Equal(LocalDungeonStatus.RoomStarted,layerMove.Result);
            var ready=(LocalDungeonOutcome)f.Apply(await nav.ExecuteAsync(new LocalDungeonLoadedCommand(),f.Context,default)).Outcome!;
            ushort npc=LocalDungeonNavigation.SceneActorBase(ready.Run), boss=checked((ushort)(npc+2));
            var queued=(LocalDungeonCombatOutcome)f.Apply(await combat.ExecuteAsync(LocalDungeonSettlementTests.Report(npc,ushort.MaxValue,7),f.Context,default)).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Deferred,queued.Result);
            Check.Equal(100005059u,queued.Run.PendingBossCleanup[npc].MapId);
            var premature=(LocalDungeonCombatOutcome)f.Apply(await combat.ExecuteAsync(new LocalDungeonDrainCleanupCommand(queued.Run.RunId,npc),f.Context,default)).Outcome!;
            Check.True(premature.Result!=LocalDungeonCombatStatus.Accepted && !premature.Run.DungeonCleared);
            var settle=new LocalDungeonSettlementExecutor(f.Store,f.Store,new FoundationExecutor());
            var confirmation=(LocalDungeonSettlementOutcome)f.Apply(await settle.ExecuteAsync(
                LocalDungeonSettlementTests.Confirmation(boss,f.Account.Selected!.Id),f.Context,default)).Outcome!;
            Check.Equal(LocalDungeonSettlementStatus.PendingConfirmation,confirmation.Result);
            Check.True(confirmation.PendingConfirmation is not null);
            var kill=(LocalDungeonCombatOutcome)f.Apply(await combat.ExecuteAsync(LocalDungeonSettlementTests.Report(boss,ushort.MaxValue,0),f.Context,default)).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Accepted,kill.Result);
            Check.True(kill.Run.DeadActors.Contains(boss) && !kill.Run.DungeonCleared);
            Check.Equal(1u,f.Account.Selected!.Gameplay.Quests.Active[13128].Remaining[0]);
            var wrong=(LocalDungeonCombatOutcome)f.Apply(await combat.ExecuteAsync(new LocalDungeonDrainCleanupCommand(Guid.NewGuid(),npc),f.Context,default)).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Rejected,wrong.Result);
            var drained=(LocalDungeonCombatOutcome)f.Apply(await combat.ExecuteAsync(new LocalDungeonDrainCleanupCommand(kill.Run.RunId,npc),f.Context,default)).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Accepted,drained.Result);
            Check.True(drained.Run.DungeonCleared && drained.Run.PendingBossCleanup.IsEmpty);
            Check.Equal(0u,f.Account.Selected!.Gameplay.Quests.Active[13128].Remaining[0]);
            Check.Equal(0u,drained.ExperienceAward);
            Check.True(drained.Drops.IsEmpty);
            var finished=f.Context;
            finished=finished with { Snapshot=finished.Snapshot with { Modules=finished.Snapshot.Modules!.Add(
                typeof(LocalDungeonPendingConfirmationState),confirmation.PendingConfirmation!) } };
            var settled=(LocalDungeonSettlementOutcome)f.Apply(await settle.ExecuteAsync(
                new LocalDungeonTryConfirmPendingCommand(),finished,default)).Outcome!;
            Check.True(settled.Result==LocalDungeonSettlementStatus.Entered,settled.Reason??"Expected cached confirmation to enter settlement");
            Check.True(f.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.EntryKey(drained.Run)));
            var repeat=(LocalDungeonCombatOutcome)f.Apply(await combat.ExecuteAsync(new LocalDungeonDrainCleanupCommand(kill.Run.RunId,npc),f.Context,default)).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Rejected,repeat.Result);
            Check.Equal(0u,f.Account.Selected!.Gameplay.Quests.Active[13128].Remaining[0]);
        }

        // Case 3: Empty-base Boss room with purely non-blocking cutscene layer (100002877 shape) -> still clears on base Loaded
        {
            var quests = new StaticQuestCatalog([]);
            var cutsceneLayer = new LocalDungeonRoom(0, 0, 100005553, [new(109014716, 110, 0, false)], 0);
            var bossBase = new LocalDungeonRoom(0, 0, 100005522, [new(109014716, 110, 0, false)], 0)
            { CinematicLayer = cutsceneLayer };
            var def = new LocalDungeonDefinition(100002877, 110, 0, 0, 0, bossBase)
            { Rooms = [bossBase], ResourceHash = hash, BasisLevel = 110, DisableDrops = true };
            var (f, nav, _) = await SetupRun("client110-empty-boss-cutscene-layer", def, quests);
            var baseLoaded = (LocalDungeonOutcome)f.Apply(await nav.ExecuteAsync(new LocalDungeonLoadedCommand(), f.Context, default)).Outcome!;
            Check.True(baseLoaded.Run.DungeonCleared, "Purely non-blocking boss cutscene layer keeps immediate clear on base Loaded");
        }

        // Case 4: ScriptedEntry allows immediate layer transition before base blockers die
        {
            var quests = new StaticQuestCatalog([]);
            var layer = new LocalDungeonRoom(0, 0, 100004546, [new(109015003, 110, 0, true)], 0);
            var baseRoom = new LocalDungeonRoom(0, 0, 100004325, [new(109013405, 110, 0, true)], 0)
            {
                CinematicLayer = layer,
                CinematicEntry = new LocalDungeonCinematicClearProof(100004546, 13014, hash)
            };
            var def = new LocalDungeonDefinition(100002721, 110, 0, 0, 0, baseRoom)
            { Rooms = [baseRoom], ResourceHash = hash, BasisLevel = 110, DisableDrops = true };
            var (f, nav, _) = await SetupRun("client110-scripted-entry-layer", def, quests);
            f.Apply(await nav.ExecuteAsync(new LocalDungeonLoadedCommand(), f.Context, default));
            var toLayer = (LocalDungeonOutcome)f.Apply(await nav.ExecuteAsync(new LocalDungeonMoveCommand(0, 0) { Layer = true, Sequence = 13 }, f.Context, default)).Outcome!;
            Check.Equal(LocalDungeonStatus.RoomStarted, toLayer.Result);
            Check.Equal(100004546u, toLayer.Run.Scene!.MapId);
        }

        // Case 5: 100003266 (第6界-地狱, Q21051 永不安息的罪恶地狱) — kill visible boss M[0], enter cutscene layer 100008500 while off-screen boss M[1] still alive, return to base 100008258, script-destroy M[1], complete Q21051 & enter settlement
        {
            var q21051 = LocalQuestCatalog.Parse(21051,
                "[grade]\n`[epic]`\n[job]\n`[all]`\n[level]\n110 10000\n[type]\n`[clear map]`\n[sub type]\n-1\n[int data]\n100008258\n[/int data]\n[dungeon info]\n100003266 -1\n[/dungeon info]",
                retainUnsupportedEligibility: false, isClient110: true);
            var quests = new StaticQuestCatalog([q21051]);
            var cutsceneLayer = new LocalDungeonRoom(3, 0, 100008500,
                [new(109015461, 77, 0, false)], 0);
            var bossBase = new LocalDungeonRoom(3, 0, 100008258,
                [
                    new(109015438, 100, 3, true),
                    new(109015459, 100, 3, true),
                    new(109015464, 77, 0, false),
                    new(109015463, 100, 0, false),
                    new(109015459, 100, 0, false)
                ], 0)
            { CinematicLayer = cutsceneLayer };
            var def = new LocalDungeonDefinition(100003266, 110, 0, 3, 0, bossBase)
            {
                Rooms = [bossBase],
                QuestConnections = ImmutableHashSet.Create((ushort)21051),
                ResourceHash = hash,
                BasisLevel = 110,
                Client110RelaxedStory = true,
                DisableDrops = true
            };
            Check.True(LocalWisdomStory.Layer(def, bossBase));
            Check.True(!LocalDungeonCinematicClear.ScriptedEntry(bossBase));

            var (f, nav, combat) = await SetupRun("client110-hell6-100003266", def, quests, q21051);
            var settlement = new LocalDungeonSettlementExecutor(f.Store, f.Store, new FoundationExecutor());
            f.Apply(await nav.ExecuteAsync(new LocalDungeonLoadedCommand(), f.Context, default));

            ushort baseFirst = LocalDungeonNavigation.ActorBase(f.Context.Snapshot.Get<LocalDungeonState>()!);
            var killM0 = (LocalDungeonCombatOutcome)f.Apply(await combat.ExecuteAsync(
                PlayerKillReport(baseFirst, f.Account.Selected!.Id), f.Context, default)).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Accepted, killM0.Result);
            Check.True(!killM0.Run.DungeonCleared, "Off-screen placeholder boss M[1] is still alive until returning from cutscene layer");

            // 15032 -> C45(Layer=true) into 100008500 must NOT stall in LayerDeferred
            var toLayer = (LocalDungeonOutcome)f.Apply(await nav.ExecuteAsync(
                new LocalDungeonMoveCommand(3, 0) { Layer = true, Sequence = 21 }, f.Context, default)).Outcome!;
            Check.Equal(LocalDungeonStatus.RoomStarted, toLayer.Result);
            Check.True(toLayer.Run.InCinematicLayer && toLayer.Run.Scene!.MapId == 100008500u);
            var layerLoaded = (LocalDungeonOutcome)f.Apply(await nav.ExecuteAsync(new LocalDungeonLoadedCommand(), f.Context, default)).Outcome!;
            Check.Equal(LocalDungeonStatus.Loaded, layerLoaded.Result);

            // 15033 -> C45(Layer=true) return to base 100008258
            var backToBase = (LocalDungeonOutcome)f.Apply(await nav.ExecuteAsync(
                new LocalDungeonMoveCommand(3, 0) { Layer = true, Sequence = 22 }, f.Context, default)).Outcome!;
            Check.Equal(LocalDungeonStatus.RoomStarted, backToBase.Result);
            Check.True(!backToBase.Run.InCinematicLayer && backToBase.Run.Scene!.MapId == 100008258u);
            var baseReloaded = (LocalDungeonOutcome)f.Apply(await nav.ExecuteAsync(new LocalDungeonLoadedCommand(), f.Context, default)).Outcome!;
            Check.Equal(LocalDungeonStatus.Loaded, baseReloaded.Result);

            // 15034 -> script DESTROY M[1] (owner=FFFF, rows=0, tail=0) clears room, completes Q21051 & keeps settlement room on base 100008258
            ushort m1Actor = checked((ushort)(baseFirst + 1));
            byte[] scriptBody = new byte[74];
            BinaryPrimitives.WriteUInt32LittleEndian(scriptBody, m1Actor);
            BinaryPrimitives.WriteUInt16LittleEndian(scriptBody.AsSpan(4), ushort.MaxValue);
            var killM1 = (LocalDungeonCombatOutcome)f.Apply(await combat.ExecuteAsync(
                new LocalDungeonDeathCommand(m1Actor, ushort.MaxValue, [.. scriptBody]), f.Context, default)).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Accepted, killM1.Result);
            Check.True(killM1.Run.DungeonCleared, "Destroying M[1] after returning from cutscene layer must clear the dungeon");
            Check.Equal(0u, f.Account.Selected!.Gameplay.Quests.Active[21051].Remaining[0]);
            Check.Equal(100008258u, LocalWisdomStory.Room(killM1.Run).MapId);

            // C117 boss confirmation on base M[1] must enter settlement instead of rejecting on cutscene layer 100008500
            byte[] c117Body = new byte[Client110DungeonPackets.BossConfirmationRequestBytes];
            BinaryPrimitives.WriteUInt16LittleEndian(c117Body.AsSpan(0, 2), f.Account.Selected!.Id);
            BinaryPrimitives.WriteUInt16LittleEndian(c117Body.AsSpan(2, 2), m1Actor);
            var confirm = (LocalDungeonSettlementOutcome)f.Apply(await settlement.ExecuteAsync(
                new LocalDungeonBossConfirmationCommand(m1Actor, f.Account.Selected!.Id, [.. c117Body]), f.Context, default)).Outcome!;
            Check.Equal(LocalDungeonSettlementStatus.Entered, confirm.Result);
        }
    }

    private static async Task Client110WhiteMapsAndMultipartGaeBolg()
    {
        // 1. StripIsolatedSuddenMissionDummyRooms: strips isolated 400004859 only, refuses non-dummy isolated rooms.
        var rStart = new LocalDungeonRoom(0, 0, 100006134, [], 1);
        var rBoss = new LocalDungeonRoom(1, 0, 100006145, [new(109013668, 140, 3, true)], 4);
        var rDummy = new LocalDungeonRoom(3, 1, 400004859, [], 1);
        var withDummy = new LocalDungeonDefinition(100002962, 110, 0, 1, 0, rStart) { Rooms = [rStart, rBoss, rDummy] };
        var stripped = LocalDungeonCatalog.StripIsolatedSuddenMissionDummyRooms(withDummy);
        Check.Equal(2, stripped.Rooms.Length);
        Check.True(stripped.Rooms.All(r => r.MapId != 400004859u), "Isolated 400004859 dummy room must be stripped");

        var rOtherIsolated = new LocalDungeonRoom(3, 1, 100006999, [], 1);
        var withOther = new LocalDungeonDefinition(100002962, 110, 0, 1, 0, rStart) { Rooms = [rStart, rBoss, rOtherIsolated] };
        Check.Equal(3, LocalDungeonCatalog.StripIsolatedSuddenMissionDummyRooms(withOther).Rooms.Length);

        // 2. GaeBolg multipart parsing (400001561 / 400004251): isClient110 keeps 407003400 blocking and marks 407003401/402/403 non-blocking; 100-cap keeps all 4 blocking.
        string gaeDgn = """
            [name]
            `机械七战神实验室`
            [minimum required level]
            110
            [basis level]
            110
            [maze info]
            [size]
            3 1
            [greed]
            `BBFFEE`
            [map specification]
            `map` 0 0 100007158 `map` 1 0 400004251 `boss` 2 0 100007159
            [/map specification]
            [start map]
            0 0
            [/start map]
            [boss map]
            2 0
            [/boss map]
            """;
        var gaeMaps = new Dictionary<uint, string>
        {
            [100007158] = "[monster]\n[/monster]",
            [400004251] = """
                [monster]
                407003400 1 0 118 356 0 1 1 `[fixed]` `[normal]`
                407003401 1 0 118 356 0 1 1 `[fixed]` `[normal]`
                407003402 1 0 118 356 0 1 1 `[fixed]` `[normal]`
                407003403 1 0 118 356 0 1 1 `[fixed]` `[normal]`
                [/monster]
                """,
            [100007159] = "[monster]\n109014753 1 0 553 785 0 1 1 `[fixed]` `[boss]`\n[/monster]"
        };
        var parsed110 = LocalDungeonCatalog.ParseDefinition(400001561, gaeDgn, id => gaeMaps[id], _ => true, 0, mainline: true, optionalRank: true, isClient110: true)!;
        var mid110 = parsed110.Rooms.Single(r => r.X == 1 && r.Y == 0);
        Check.Equal(4, mid110.Monsters.Length);
        Check.True(mid110.Monsters[0] is { Code: 407003400u, BlocksRoom: true }, "GaeBolg body 407003400 must remain blocking");
        Check.True(mid110.Monsters.Skip(1).All(m => !m.BlocksRoom), "GaeBolg multipart sub-parts 407003401..403 must not block room clear on 110CN");

        var parsed100 = LocalDungeonCatalog.ParseDefinition(400001561, gaeDgn, id => gaeMaps[id], _ => true, 0, mainline: true, optionalRank: false, isClient110: false)!;
        Check.True(parsed100.Rooms.Single(r => r.X == 1 && r.Y == 0).Monsters.All(m => m.BlocksRoom), "100-cap parsing must remain unchanged");

        // Also verify Q13725 (100003134 / 100007236) never blocks transition to boss room (2,0).
        string q13725Dgn = gaeDgn.Replace("400004251", "100007236");
        gaeMaps[100007236] = gaeMaps[400004251];
        var parsedQ13725 = LocalDungeonCatalog.ParseDefinition(100003134, q13725Dgn, id => gaeMaps[id], _ => true, 0, mainline: true, optionalRank: true, isClient110: true)!;
        Check.True(parsedQ13725.Rooms.Single(r => r.X == 1 && r.Y == 0).Monsters.All(m => !m.BlocksRoom), "Q13725 scripted room 100007236 must not block C45");

        // 3. End-to-end Q13725 (100003134): enter (1,0), kill only body 407003400 -> C45 to boss (2,0) succeeds!
        var f = await LocalGmGameTests.New("client110-gaebolg-q13725");
        var selected = f.Account.Selected! with
        {
            Level = 110,
            Gameplay = f.Account.Selected.Gameplay with { Initialized = true }
        };
        using (var w = await f.Store.PrepareGameplayChangeAsync(f.Account, f.Assets, selected, f.Assets, default))
        { w.Commit(); f.Account = w.ProposedAccount; f.Assets = w.ProposedAssets; }
        var run = new LocalDungeonState(f.Account.OwnerGuid, f.Account.Epoch, f.Account.Selected!.Id,
            LocalDungeonPhase.Loading, 336, [parsed110.Id], parsed110)
        {
            RunId = Guid.NewGuid(),
            Room = parsed110.Start,
            ActorFirst = 402,
            RewardLevel = 110,
            Visited = ImmutableHashSet.Create((parsed110.Start.X, parsed110.Start.Y)),
            MonsterExperienceTotals = [0, 0, 0, 0]
        };
        f.Apply(new CommandEffect("Seed", new SeedRunOutcome(f.Account, f.Assets, run)));
        var quests = new StaticQuestCatalog([]);
        var nav = new LocalDungeonExecutor(f.Store, new FixedTownRoutes(), new FixedDungeonCatalog(parsed110), new FoundationExecutor(), f.Store, quests, clientDelegatedCombat: true);
        var combat = new LocalDungeonCombatExecutor(f.Store, quests, new FixedProgressionCatalog(), new FixedExpCatalog(), new FoundationExecutor(), enabled: true);

        f.Apply(await nav.ExecuteAsync(new LocalDungeonLoadedCommand(), f.Context, default));
        var enterMid = (LocalDungeonOutcome)f.Apply(await nav.ExecuteAsync(new LocalDungeonMoveCommand(1, 0), f.Context, default)).Outcome!;
        Check.Equal(LocalDungeonStatus.RoomStarted, enterMid.Result);
        var loadedMid = (LocalDungeonOutcome)f.Apply(await nav.ExecuteAsync(new LocalDungeonLoadedCommand(), f.Context, default)).Outcome!;
        ushort bodyActor = LocalDungeonNavigation.SceneActorBase(loadedMid.Run);
        var killBody = (LocalDungeonCombatOutcome)f.Apply(await combat.ExecuteAsync(
            PlayerKillReport(bodyActor, f.Account.Selected!.Id), f.Context, default)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted, killBody.Result);
        var moveBoss = (LocalDungeonOutcome)f.Apply(await nav.ExecuteAsync(new LocalDungeonMoveCommand(2, 0), f.Context, default)).Outcome!;
        Check.Equal(LocalDungeonStatus.RoomStarted, moveBoss.Result);
        Check.Equal(100007159u, moveBoss.Run.Room!.MapId);

        // 4. Live 110CN PVF smoke check when local archive is present: all 8 normal/hero + 6 Seon + 10 exp white maps load & enforce level gate only.
        const string local110Pvf = @"C:\Games\110CN\analysis-20261123\startup-recovery\pvf-candidates\20261125-festival2023-npcs\Script.pvf";
        const string local110Profile = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (File.Exists(local110Pvf) && File.Exists(local110Profile))
        {
            using var pvf = new PvfResourceProvider(local110Pvf, clientProfilePath: local110Profile, budgetPolicy: ResourceBudgetPolicy.Client110);
            var catalog = new LocalDungeonCatalog(pvf);
            var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 1000, ["mp_max"] = 1000, ["strength"] = 100, ["vitality"] = 100,
            ["intelligence"] = 100, ["spirit"] = 100, ["fire_resistance"] = 0, ["water_resistance"] = 0,
            ["dark_resistance"] = 0, ["light_resistance"] = 0, ["inventory_limit"] = 10000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 10000
        }.ToImmutableDictionary());
            var char110 = new LocalCharacter(1, 0, "White110", 0, 110, 1, 1, stats, 38, 1, 450, 210, 5, 0, "")
            {
                Gameplay = LocalGameplayProfile.Empty with { Initialized = true }
            };
            var char105 = char110 with { Level = 105 };
            foreach (var (gate, id) in new (int, uint)[]
            {
                (324, 100002950u), (324, 100002951u), (324, 100002952u), (324, 100002953u),
                (326, 100002964u), (326, 100002974u), (326, 100002965u), (326, 100002969u),
                (327, 100002676u), (327, 400001567u), (327, 400001565u), (327, 400001566u),
                (329, 100002962u), (329, 100002963u), (329, 100002705u), (329, 100002706u),
                (352, 100003306u), (352, 100003307u), (353, 100003308u), (353, 100003309u),
                (354, 100003310u), (354, 100003311u), (372, 100003306u)
            })
            {
                Check.True(catalog.AvailableForCharacter(gate, char110).Contains(id), $"Lv110 must see white map {id} at gate {gate} without quest prerequisite");
                Check.True(catalog.GetForCharacter(gate, id, char110, 0, [], difficulty: 4) is { Difficulty: 4 }, $"Lv110 must enter white map {id} at Slayer(4)");
                Check.True(!catalog.AvailableForCharacter(gate, char105).Contains(id), $"Lv105 must not pass Lv110 gate for {id}");
                Check.Equal((byte)110, catalog.MinimumEntryLevel(gate, id, char105)!.Value);
            }
            // Lv105 can enter Lv105 exp white map 100002979 at gate 329
            Check.True(catalog.AvailableForCharacter(329, char105).Contains(100002979u), "Lv105 must see Lv105 exp white map 100002979 at gate 329");
            Check.True(catalog.GetForCharacter(329, 100002979u, char105, 0, [], difficulty: 3) is { Difficulty: 3 });
        }
    }

    private static async Task Client110ContractsAutoActivationAllChannels()
    {
        // 1. Parser covers N+N days, hours, regular days and excludes boxes/bags/tickets.
        Check.True(LocalContractRegistry.Parse("霸王之契约 (3+3天)", out var g1) && g1.PremiumType == LocalPremiumRules.Conqueror && g1.Days == 6 && g1.TotalSeconds == 6 * 86400L);
        Check.True(LocalContractRegistry.Parse("成长之契约 (15+15天)", out var g2) && g2.PremiumType == LocalPremiumRules.Growth && g2.Days == 30);
        Check.True(LocalContractRegistry.Parse("晶之契约(1小时)", out var g3) && g3.PremiumType == LocalPremiumRules.Crystal && g3.TotalSeconds == 3600L);
        Check.True(!LocalContractRegistry.Parse("霸王之契约礼盒 (7天)", out _), "Gift boxes must never register as direct contracts");
        Check.True(!LocalContractRegistry.Parse("达人之契约礼袋 (3天)", out _), "Bags must never register as direct contracts");

        // Register test contract templates (using real PVF IDs 490706833=Conqueror 7d, 10150916=Conqueror 3d).
        LocalContractRegistry.Register(490706833u, new(LocalPremiumRules.Conqueror, 7));
        LocalContractRegistry.Register(10150916u, new(LocalPremiumRules.Conqueror, 3));
        LocalContractRegistry.Register(10327811u, new(LocalPremiumRules.Crystal, 7));

        var now = new DateTimeOffset(2026, 11, 25, 15, 0, 0, TimeSpan.Zero);
        string itemHash = new('C', 64);
        var tplConq7 = new LocalItemTemplate(490706833u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 999, 0, 1, ushort.MaxValue, itemHash);
        var tplConq3 = new LocalItemTemplate(10150916u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 999, 0, 1, ushort.MaxValue, itemHash);
        var tplCube7 = new LocalItemTemplate(10327811u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 999, 0, 1, ushort.MaxValue, itemHash);
        var templates = new ContractTestTemplates(tplConq7, tplConq3, tplCube7);

        // 2. Mail claim with contract attachment activates into account Premium instead of remaining in bag, and emits N1755 via Client110AssetsSkillsModule.
        var f = await LocalGmGameTests.New("client110-contract-mail-claim");
        var commerce = new LocalCommerceExecutor(f.Store, new ContractEmptyCommerceCatalog(), templates, new FoundationExecutor(), clock: () => now);
        var draft = new LocalSystemMailDraft("System", "Contract Mail", "Conqueror 7d", 0, [new LocalAssetGrant(tplConq7, 1, new(0, 0))]);
        var delivered = (LocalCommerceOutcome)f.Apply(await commerce.ExecuteAsync(new LocalSystemMailCommand("test-contract-mail-1", draft, (uint)now.ToUnixTimeSeconds()), f.Context, default)).Outcome!;
        Check.True(delivered.Result == LocalCommerceStatus.MailDelivered, $"Mail deliver failed: {delivered.Result} {delivered.Reason}");
        long claimId = f.Account.Selected!.Gameplay.Mailbox.Mails.Single(m => m.MailId == delivered.MailId).Attachments[0].ClaimId;

        var claimed = (LocalCommerceOutcome)f.Apply(await commerce.ExecuteAsync(new LocalMailClaimCommand(1, [claimId]), f.Context, default)).Outcome!;
        Check.True(claimed.Result == LocalCommerceStatus.MailClaimed, $"Mail claim failed: {claimed.Result} {claimed.Reason}");
        Check.True(claimed.PremiumChanged, "Claiming a contract from mail must set PremiumChanged");
        Check.Equal(now.ToUnixTimeSeconds() + 7 * 86400L, f.Account.Premium.ConquerorExpiresAt);
        Check.True(!f.Assets.Items.Any(i => i.Template.TemplateId == 490706833u), "Activated mail contract must not remain in bag");

        // 3. Direct activation of a legacy contract already sitting in bag via LocalCashPackageOpenCommand.
        var seededBag = LocalAssetMutations.PlanGrant(f.Account, f.Assets, [new LocalAssetGrant(tplConq3, 1, new(0, 0))]);
        using (var w = await f.Store.PrepareGameplayChangeAsync(f.Account, f.Assets, f.Account.Selected!, seededBag, default))
        { w.Commit(); f.Account = w.ProposedAccount; f.Assets = w.ProposedAssets; }
        ushort legacySlot = f.Assets.Items.Single(i => i.Template.TemplateId == 10150916u).Slot;
        var direct = (LocalCommerceOutcome)f.Apply(await commerce.ExecuteAsync(new LocalCashPackageOpenCommand(2, legacySlot) { RequestOpcode = 510 }, f.Context, default)).Outcome!;
        Check.Equal(LocalCommerceStatus.PackageOpened, direct.Result);
        Check.True(direct.PremiumChanged);
        Check.Equal(now.ToUnixTimeSeconds() + 10 * 86400L, f.Account.Premium.ConquerorExpiresAt);
        Check.True(!f.Assets.Items.Any(i => i.Template.TemplateId == 10150916u), "Directly activated legacy contract must be removed from bag");

        // 4. BattlePass Claim activates contract rewards directly into account Premium while retaining BattlePass claim bits.
        var bpHash = new string('B', 64);
        var bpDef = new LocalBattlePassDefinition(bpHash, 1, 2, 3,
            ImmutableDictionary<int, ImmutableArray<LocalBattlePassReward>>.Empty.Add(1, [new(10327811u, 1, 0)]),
            Enumerable.Repeat(100, 100).ToImmutableArray())
        {
            Schedule = new LocalBattlePassSchedule(now.AddDays(-1).ToUnixTimeSeconds(), now.AddDays(30).ToUnixTimeSeconds())
        };
        var bpPlan = LocalBattlePassRules.Claim(f.Account, f.Assets, new LocalBattlePassClaim(0, 0, 1), bpDef, templates, now);
        Check.Equal(now.ToUnixTimeSeconds() + 7 * 86400L, bpPlan.Assets.Premium.CrystalExpiresAt);
        Check.True(!bpPlan.Assets.Items.Any(i => i.Template.TemplateId == 10327811u), "BattlePass contract reward must activate immediately");
        LocalBattlePassRules.ValidatePlan(f.Account, f.Assets, bpPlan, templates);

        // 5. Quest completion reward containing a contract auto-activates and sets PremiumChanged.
        var qDef = LocalQuestCatalog.Parse(19991,
            "[grade]\n`[side]`\n[job]\n`[all]`\n[level]\n1 110\n[type]\n`[meet npc]`\n[sub type]\n-1\n[int data]\n2\n[/int data]\n[reward type]\n`[item]`\n[reward int data]\n10327811 1\n[/reward int data]",
            retainUnsupportedEligibility: false, isClient110: true);
        var qCat = new StaticQuestCatalog([qDef]);
        var qExec = new LocalQuestsExecutor(f.Store, qCat, new FixedProgressionCatalog(), templates.Get, new FoundationExecutor(), clock: () => now);
        var qAccepted = (LocalGameplayOutcome)f.Apply(await qExec.ExecuteAsync(new LocalQuestAcceptCommand(19991), f.Context, default)).Outcome!;
        Check.True(qAccepted.Result == LocalGameplayStatus.Accepted, $"Quest accept failed: {qAccepted.Result} {qAccepted.Reason}");
        var qTriggered = (LocalGameplayOutcome)f.Apply(await qExec.ExecuteAsync(new LocalQuestTriggerCommand(19991, 0, 0), f.Context, default)).Outcome!;
        Check.True(qTriggered.Result == LocalGameplayStatus.Progressed, $"Quest trigger failed: {qTriggered.Result} {qTriggered.Reason}");
        var qCompleted = (LocalGameplayOutcome)f.Apply(await qExec.ExecuteAsync(new LocalQuestCompleteCommand(19991), f.Context, default)).Outcome!;
        Check.True(qCompleted.Result == LocalGameplayStatus.Completed, $"Quest complete failed: {qCompleted.Result} {qCompleted.Reason}");
        Check.True(qCompleted.PremiumChanged, "Quest completing with contract reward must set PremiumChanged");
        Check.Equal(now.ToUnixTimeSeconds() + 7 * 86400L, f.Account.Premium.CrystalExpiresAt);
        Check.True(!f.Assets.Items.Any(i => i.Template.TemplateId == 10327811u), "Quest contract reward must not stay in bag");
    }

    private static async Task Client110ShopLimitsAndCommonInventorySync()
    {
        string hash = new('D', 64);
        var commonMatTpl = new LocalItemTemplate(490000101u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 99999, 0, 1, ushort.MaxValue, hash)
        {
            AccountCommonInventory = true
        };
        var boughtItemTpl = new LocalItemTemplate(2600001u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 999, 0, 1, ushort.MaxValue, hash);

        var owner = Guid.NewGuid();
        var raw119 = ImmutableArray.Create(new byte[119]);
        var commonRow = new LocalItemAsset(Guid.NewGuid(), commonMatTpl, 10, LocalItemRules.CommonInventoryLocation, 0, new(0, 0), raw119, []);
        var boughtRow = new LocalItemAsset(Guid.NewGuid(), boughtItemTpl, 1, 0, 65, new(0, 0), raw119, []);

        var emptyAssets = new LocalAssetsSnapshot(owner, 1, 1, 1, []) { Gold = 5000 };
        var withCommonAssets = emptyAssets with { Revision = 2, Items = [commonRow] };
        var depletedAssets = emptyAssets with { Revision = 3, Gold = 4500, Items = [boughtRow] };

        // 1. BuildCommonInventoryChangePacket110: emit on add, skip when unchanged, emit 0-row clear when depleted.
        byte[]? addedPkt = Client110AssetsSkillsModule.BuildCommonInventoryChangePacket110(emptyAssets, withCommonAssets);
        Check.True(addedPkt is not null && addedPkt[0] == 45 && BinaryPrimitives.ReadUInt16LittleEndian(addedPkt.AsSpan(1, 2)) == 1,
            "Adding a list=45 material must emit N13(list=45, count=1)");
        Check.True(Client110AssetsSkillsModule.BuildCommonInventoryChangePacket110(withCommonAssets, withCommonAssets) is null,
            "Unchanged list=45 must not emit redundant N13(list=45)");
        byte[]? clearedPkt = Client110AssetsSkillsModule.BuildCommonInventoryChangePacket110(withCommonAssets, depletedAssets);
        Check.True(clearedPkt is { Length: 3 } && clearedPkt[0] == 45 && BinaryPrimitives.ReadUInt16LittleEndian(clearedPkt.AsSpan(1, 2)) == 0,
            "Depleting the last list=45 material must emit a 3-byte N13(list=45, count=0) clear packet");

        // Helper to dispatch a frame against a route handler with a mock session executor.
        static async Task<List<WirePacket>> DispatchRouteAsync(
            IFrameHandler handler,
            ushort opcode,
            byte[] body,
            Func<Guid, LocalAccountSnapshot> buildAccount,
            Func<Guid, LocalAssetsSnapshot> buildInitialAssets,
            Func<Guid, SessionCommand, CommandEffect> execute)
        {
            var sent = new List<WirePacket>();
            GameSession? sessionRef = null;
            var executor = new DelegateExecutor((cmd, _, _) => ValueTask.FromResult(execute(sessionRef!.Id, cmd)));
            await using var session = new GameSession(16, executor);
            sessionRef = session;
            await session.SubmitAsync(new SeedSnapshotCommand(buildAccount(session.Id), buildInitialAssets(session.Id)), default);
            var ctx = new RouteContext(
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
            var wire = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, 11, false, body, body);
            await handler.HandleAsync(wire, ctx, default);
            return sent;
        }

        var character = new LocalCharacter(1, 0, "SyncHero", 0, 110, 1, 1,
            new LocalCharacterStats(ImmutableDictionary<string, long>.Empty), 38, 1, 450, 210, 5, 0, "")
        {
            Gameplay = LocalGameplayProfile.Empty with { Initialized = true }
        };
        LocalAccountSnapshot MakeAccount(Guid sid) => new(LocalAccountSnapshot.LocalAccount, sid, 1, LocalEntryPhase.TownReady, [character], character, 0);
        var quests = new StaticQuestCatalog([]);
        var questCommerceHandlers = Client110QuestsCommerceModule.BuildCommandHandlers(quests);

        // 2. C21 NpcBuy depleting list=45 material + updating ExchangeCounts must emit ACK21 + ACK707 (6-table) + N14(list=0) before N13(list=0) + N13(list=45, count=0).
        byte[] c21 = new PacketWriter(17).U32(boughtItemTpl.TemplateId).U32(1u).U32(2u).U32(1u).U8(0).Bytes();
        var buySent = await DispatchRouteAsync(questCommerceHandlers[21], 21, c21, MakeAccount, sid => withCommonAssets with { Owner = sid }, (sid, cmd) =>
        {
            if (cmd is SeedSnapshotCommand seed)
                return new("Seed", new SeedAssetsOutcome(seed.Account, seed.Assets));
            return new("LocalCommerce", new LocalCommerceOutcome(
                LocalCommerceStatus.Bought,
                MakeAccount(sid),
                depletedAssets with { Owner = sid },
                Grants: [new LocalAssetGrantResult(boughtRow.InstanceId, boughtItemTpl.TemplateId, 0, 65, 1)],
                Apply: true)
            {
                RefreshCommonInventory = true,
                ExchangeCounts = [new LocalFateExchangeCount(boughtItemTpl.TemplateId, 1) { Group = 2 }]
            });
        });

        Check.True(buySent.Any(p => p.Class == 1 && p.Opcode == 21), "C21 must emit ACK 21");
        var ack707 = buySent.Single(p => p.Class == 1 && p.Opcode == Client110MallGiftPackets.ShopPurchaseCountOpcode);
        Check.Bytes(Client110MallGiftPackets.ShopPurchaseCount6Tables([(2, boughtItemTpl.TemplateId, 1)]), ack707.Body);
        int idxN14 = buySent.FindIndex(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0);
        int idxN13Bag = buySent.FindIndex(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 0);
        Check.True(idxN14 >= 0 && idxN13Bag > idxN14, "C21 must emit N14(list=0) delta before N13(list=0) full bag");
        var n13Common = buySent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 45);
        Check.Equal(3, n13Common.Body.Length);
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(n13Common.Body.AsSpan(1, 2)));

        // 3. C160 BoxOpen granting a list=45 common material must emit N13(list=45, count=1).
        byte[] c160 = new PacketWriter(8).U16(66).U32(1u).U8(0).U8(0).Bytes();
        var boxSent = await DispatchRouteAsync(questCommerceHandlers[160], 160, c160, MakeAccount, sid => emptyAssets with { Owner = sid }, (sid, cmd) =>
        {
            if (cmd is SeedSnapshotCommand seed)
                return new("Seed", new SeedAssetsOutcome(seed.Account, seed.Assets));
            return new("LocalCommerce", new LocalCommerceOutcome(
                LocalCommerceStatus.PackageOpened,
                MakeAccount(sid),
                withCommonAssets with { Owner = sid },
                Grants: [new LocalAssetGrantResult(commonRow.InstanceId, commonMatTpl.TemplateId, LocalItemRules.CommonInventoryLocation, 0, 10)],
                Apply: true)
            {
                OpenedBoxTemplate = 490700001u,
                RefreshCommonInventory = true
            });
        });
        var boxCommon = boxSent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 45);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(boxCommon.Body.AsSpan(1, 2)));

        // 4. C95 MailClaim granting a list=45 common material must emit N13(list=45, count=1).
        var assetsRoutes = new RouteRegistry(Client110AssetsSkillsModule.Routes([], quests: null));
        Check.True(assetsRoutes.TryGet(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110SkillsMailPackets.ReceiveMailOpcode), out var mailHandler));
        byte[] c95 = new PacketWriter(13).U8(0).U32(1).I64(9001L).Bytes();
        var mailSent = await DispatchRouteAsync(mailHandler!,
            Client110SkillsMailPackets.ReceiveMailOpcode, c95, MakeAccount, sid => emptyAssets with { Owner = sid }, (sid, cmd) =>
        {
            if (cmd is SeedSnapshotCommand seed)
                return new("Seed", new SeedAssetsOutcome(seed.Account, seed.Assets));
            return new("LocalCommerce", new LocalCommerceOutcome(
                LocalCommerceStatus.MailClaimed,
                MakeAccount(sid),
                withCommonAssets with { Owner = sid },
                Grants: [new LocalAssetGrantResult(commonRow.InstanceId, commonMatTpl.TemplateId, LocalItemRules.CommonInventoryLocation, 0, 10)],
                Claims: [(1001L, 9001L)],
                Apply: true));
        });
        var mailCommon = mailSent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 45);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(mailCommon.Body.AsSpan(1, 2)));
    }

    private sealed record SeedSnapshotCommand(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : SessionCommand;
    private sealed record SeedAssetsOutcome(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => [Account, Assets];
    }

    private sealed class ContractTestTemplates(params LocalItemTemplate[] rows) : ILocalItemTemplates
    {
        private readonly Dictionary<uint, LocalItemTemplate> _map = rows.ToDictionary(r => r.TemplateId);
        public LocalItemTemplate? Get(uint id) => _map.GetValueOrDefault(id);
    }

    private sealed class ContractEmptyCommerceCatalog : ILocalCommerceCatalog
    {
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template) => throw new InvalidDataException("unused");
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity) => throw new InvalidDataException("unused");
        public uint SalePrice(uint template) => 0;
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null) => ImmutableDictionary<uint, uint>.Empty;
        public void RequireNpc(LocalCharacter character, uint npc) => throw new InvalidDataException("unused");
    }

    private sealed record SeedRunOutcome(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalDungeonState Run) : IModuleOutcome
    {
        public string Status => "SeedRun";
        public ImmutableArray<IModuleState> StateChanges => [Account, Assets, Run];
    }

    private sealed class DelegateFrameHandler(Func<WirePacket, RouteContext, CancellationToken, ValueTask<RouteResult>> run) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token) => run(packet, context, token);
    }

    private static Task Client110CloudLogFixesEmblemProtocolDungeonAndCargo0x31()
    {
        // 1. ArcherOnly random pool isolates job=16 from 0..15 while keeping [all] universal.
        var archerPool = new LocalGiftBoxRandomPool(1, []) { UsableJobs = 0, ArcherOnly = true };
        var swordPool = new LocalGiftBoxRandomPool(1, []) { UsableJobs = 1 << 0 };
        var allPool = new LocalGiftBoxRandomPool(1, []) { UsableJobs = ushort.MaxValue };
        Check.True(archerPool.PermitsJob(16), "Archer pool must permit job 16");
        Check.True(!archerPool.PermitsJob(0), "Archer pool must not leak to swordman");
        Check.True(swordPool.PermitsJob(0) && !swordPool.PermitsJob(16), "Swordman pool must isolate job 0 from archer");
        Check.True(allPool.PermitsJob(0) && allPool.PermitsJob(16), "Universal pool must permit both 0 and 16");

        // 2. C1395 110CN 6B payload (U16 actor + U32 extra) and 16B padded frame.
        byte[] c1395Padded = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(c1395Padded.AsSpan(0, 2), 19);
        BinaryPrimitives.WriteUInt32LittleEndian(c1395Padded.AsSpan(2, 4), 1);
        byte[] c1395Trimmed = Client110PacketCodec.TrimKnownC2SPadding(1, LocalAdventurePackets.ProfileRequest, c1395Padded);
        Check.Equal(6, c1395Trimmed.Length);
        Check.Equal((ushort)19, LocalAdventurePackets.ReadTarget(c1395Trimmed, isClient110: true));
        Check.Equal((ushort)19, LocalAdventurePackets.ReadTarget(c1395Padded, isClient110: true));
        Check.Throws<ProtocolException>(() => LocalAdventurePackets.ReadTarget(c1395Padded, isClient110: false));

        // 3. C1396 110CN 80B full & 36B short layouts.
        byte[] c1396Full80 = new byte[80];
        BinaryPrimitives.WriteUInt16LittleEndian(c1396Full80.AsSpan(0, 2), 19);
        c1396Full80[2] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(c1396Full80.AsSpan(11, 4), -1);
        BinaryPrimitives.WriteUInt16LittleEndian(c1396Full80.AsSpan(33, 2), 19);
        "bakal"u8.CopyTo(c1396Full80.AsSpan(36));
        c1396Full80[79] = 1;
        byte[] c1396Trimmed80 = Client110PacketCodec.TrimKnownC2SPadding(1, 1396, c1396Full80);
        Check.Equal(80, c1396Trimmed80.Length);
        var req80 = Client110PartyPackets.ReadSearch110(c1396Trimmed80);
        Check.Equal((ushort)19, req80.Requester);
        Check.Equal((ushort)19, req80.Character);
        Check.Bytes("bakal"u8.ToArray(), req80.TitleBytes);

        byte[] c1396Short = new byte[36];
        BinaryPrimitives.WriteUInt16LittleEndian(c1396Short.AsSpan(0, 2), 7);
        c1396Short[2] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(c1396Short.AsSpan(33, 2), 7);
        byte[] c1396Trimmed36 = Client110PacketCodec.TrimKnownC2SPadding(1, 1396, c1396Short);
        Check.Equal(36, c1396Trimmed36.Length);
        var req36 = Client110PartyPackets.ReadSearch110(c1396Trimmed36);
        Check.Equal((ushort)7, req36.Requester);
        Check.Equal(0, req36.TitleBytes.Length);

        // 4. C36 110CN U32 area sentinels (0xFFFFFFFE airship / 0xFFFFFFFF unset).
        byte[] c36Airship = new byte[Client110EntryPackets.TownChangeRequestBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(c36Airship.AsSpan(0, 4), uint.MaxValue - 1);
        BinaryPrimitives.WriteUInt32LittleEndian(c36Airship.AsSpan(4, 4), uint.MaxValue - 1);
        c36Airship[12] = 5;
        BinaryPrimitives.WriteUInt32LittleEndian(c36Airship.AsSpan(13, 4), 76u);
        var townAirship = Client110EntryPackets.ReadTownChangeRequest(c36Airship);
        Check.True(townAirship.IsAirshipReservedDestination, "110CN U32 0xFFFFFFFE area must map to airship sentinel");
        Check.Equal((byte)(byte.MaxValue - 1), townAirship.Area);

        byte[] c36UnsetArea = new byte[Client110EntryPackets.TownChangeRequestBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(c36UnsetArea.AsSpan(0, 4), 140u);
        BinaryPrimitives.WriteUInt32LittleEndian(c36UnsetArea.AsSpan(4, 4), uint.MaxValue);
        var townUnset = Client110EntryPackets.ReadTownChangeRequest(c36UnsetArea);
        Check.Equal(byte.MaxValue, townUnset.Area);

        // 5. LocalAssetsRules allows moving between bag (0) and 110CN extended personal cargo (0x31 / 49).
        var template = new LocalItemTemplate(109030455u, LocalItemKind.Equipment, 9, 64, 12, 1, 35, 100, ushort.MaxValue, new string('A', 64))
        {
            WornSlotIsNative = true
        };
        var grant = LocalGiftBoxRules.Grant(template, 1, DateTimeOffset.UtcNow);
        var bagItem = new LocalItemAsset(Guid.NewGuid(), grant.Template, grant.Count, 0, 20, grant.Attributes, grant.Raw119, []);
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 1000, ["mp_max"] = 1000, ["strength"] = 100, ["vitality"] = 100,
            ["intelligence"] = 100, ["spirit"] = 100, ["fire_resistance"] = 0, ["water_resistance"] = 0,
            ["dark_resistance"] = 0, ["light_resistance"] = 0, ["inventory_limit"] = 10000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 10000
        }.ToImmutableDictionary());
        var ch = new LocalCharacter(19, 0, "Thief", 6, 110, 0, 1, stats, 38, 1, 200, 200, 1, 0, "");
        var acc = new LocalAccountSnapshot("cloud:10", Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [ch], ch, 1);
        var snap = new LocalAssetsSnapshot(acc.OwnerGuid, acc.Epoch, ch.Id, ch.Revision, [])
        {
            Items = [bagItem],
            Cera = acc.Cera,
            Mileage = acc.Mileage,
            Summer2021 = acc.Summer2021,
            AccountRevision = acc.AssetRevision,
            PersonalCargoCapacity = 8,
            AccountCargoCapacity = 8
        };
        var to0x31 = LocalAssetsRules.PlanContainerMove(acc, snap,
            new LocalAssetMove(1, 0, 20, 109030455u, 1, LocalItemRules.ExtendedPersonalCargoLocation, 0, 0, 0, uint.MaxValue, 0, 0));
        Check.Equal(LocalItemRules.ExtendedPersonalCargoLocation, to0x31.Next.Items.Single().Location);
        Check.Equal((ushort)0, to0x31.Next.Items.Single().Slot);
        var accAfter = LocalAssetsRules.ProposedAccount(acc, snap, to0x31.Next);
        var backToBag = LocalAssetsRules.PlanContainerMove(accAfter, to0x31.Next,
            new LocalAssetMove(2, LocalItemRules.ExtendedPersonalCargoLocation, 0, 109030455u, 1, 0, 20, 0, 0, uint.MaxValue, 0, 0));
        Check.Equal((byte)0, backToBag.Next.Items.Single().Location);
        Check.Equal((ushort)20, backToBag.Next.Items.Single().Slot);

        return Task.CompletedTask;
    }

    private static Task Client110StoryBossScriptedDestroyAndRenewalSunderLand()
    {
        static LocalDungeonDeathCommand ZeroRowDeath(ushort actor, byte tail)
        {
            byte[] body = new byte[74];
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0, 4), actor);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4, 2), ushort.MaxValue);
            body[30] = 0;
            body[68] = tail;
            return new LocalDungeonDeathCommand(actor, ushort.MaxValue, [.. body]);
        }

        var meisterBoss = new LocalDungeonMonster(109014766u, 110, 3, true);
        var meisterRoom = new LocalDungeonRoom(6, 0, 100007173u, [meisterBoss], 0);
        var meisterStoryDef = new LocalDungeonDefinition(100003141u, 110, 0, 6, 0, meisterRoom)
        {
            QuestConnections = [13732]
        };
        var meisterNonStoryDef = new LocalDungeonDefinition(100003141u, 110, 0, 6, 0, meisterRoom);

        var destroyReport = ZeroRowDeath(511, 7);
        Check.True(LocalDungeonCombatRules.IsScriptedStoryBossDeath(destroyReport, meisterRoom, 0, meisterStoryDef),
            "110CN story boss 100003141/100007173 ACT DESTROY (tail=7) must be accepted");
        Check.True(LocalDungeonCombatRules.IsScriptedStoryBossDeath(destroyReport, meisterBoss, meisterStoryDef),
            "110CN story boss replay overload must match commit overload for tail=7");
        Check.True(!LocalDungeonCombatRules.IsScriptedStoryBossDeath(destroyReport, meisterRoom, 0, meisterNonStoryDef),
            "Non-story >=100000326 dungeon must NOT accept unattributed tail=7 boss death");
        Check.True(!LocalDungeonCombatRules.IsScriptedStoryBossDeath(destroyReport, meisterBoss, meisterNonStoryDef),
            "Non-story replay overload must NOT accept tail=7");

        var sunderBoss = new LocalDungeonMonster(109015885u, 12, 3, true);
        var sunderOtherBoss = new LocalDungeonMonster(109015999u, 12, 3, true);
        var sunderRoom = new LocalDungeonRoom(4, 0, 76196u, [sunderBoss, sunderOtherBoss], 0);
        var sunderStoryDef = new LocalDungeonDefinition(1000u, 12, 0, 4, 0, sunderRoom)
        {
            QuestConnections = [3151]
        };
        var sunderTail0 = ZeroRowDeath(545, 0);
        var sunderTail7 = ZeroRowDeath(545, 7);
        Check.True(LocalDungeonCombatRules.IsScriptedStoryBossDeath(sunderTail0, sunderRoom, 0, sunderStoryDef),
            "Renewal SunderLandDark 1000/76196 hidden boss 109015885 tail=0 must be accepted");
        Check.True(LocalDungeonCombatRules.IsScriptedStoryBossDeath(sunderTail7, sunderRoom, 0, sunderStoryDef),
            "Renewal SunderLandDark 1000/76196 hidden boss 109015885 tail=7 must be accepted");
        Check.True(LocalDungeonCombatRules.IsScriptedStoryBossDeath(sunderTail0, sunderBoss, sunderStoryDef),
            "Renewal SunderLandDark replay overload must accept 109015885");
        Check.True(!LocalDungeonCombatRules.IsScriptedStoryBossDeath(sunderTail0, sunderRoom, 1, sunderStoryDef),
            "Unbound boss code in 1000/76196 must be rejected");
        Check.True(!LocalDungeonCombatRules.IsScriptedStoryBossDeath(sunderTail0, sunderRoom with { MapId = 76197u }, 0, sunderStoryDef),
            "Wrong map in dungeon 1000 must be rejected");
        Check.True(!LocalDungeonCombatRules.IsScriptedStoryBossDeath(sunderTail0, sunderRoom, 0, sunderStoryDef with { QuestConnections = [] }),
            "Non-story dungeon 1000 must be rejected");

        return Task.CompletedTask;
    }

    private static Task Client110WeeklyDeletionMarksAndIspinsSpecialLobbyFusion()
    {
        // 1) 4 种 110CN 勇者光迹 (10332475/10336319/10338517/10350727) 带 [weekly delete item] 4：
        //    普通 Parse 必须拒绝（不再静默生成 WeeklyDeletionDay=null 导致客户端把 0 判为已过期），
        //    而 LocalPvfGiftItemTemplates.Parse / ParseGm 必须完整保留 WeeklyDeletionDay=4 并产出下周四 06:00 CST 有效期限。
        string hash = new('A', 64);
        var thursdayMorning = new DateTimeOffset(2026, 11, 26, 11, 30, 0, TimeSpan.FromHours(8));
        long nextThursdaySix = new DateTimeOffset(2026, 12, 3, 6, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeSeconds();
        uint[] heroTraceIds = [10332475u, 10336319u, 10338517u, 10350727u];

        foreach (uint traceId in heroTraceIds)
        {
            string stk = """
                [name]
                `勇者光迹`
                [usable job]
                `[all]`
                [/usable job]
                [attach type]
                `[account]`
                [minimum level]
                1
                [stackable type]
                `[material]` 1
                [weekly delete item]
                4
                [impossible contents]
                `ban redeemitem`
                [/impossible contents]
                [cannot sale message]
                100089023
                """;
            Check.Throws<InvalidDataException>(() => LocalPvfItemTemplates.Parse(traceId, false, stk, hash));
            var parsed = LocalPvfGiftItemTemplates.Parse(traceId, false, stk, hash);
            Check.True(parsed.PvfGiftItem, $"Trace {traceId} must retain PvfGiftItem=true");
            Check.Equal((byte?)4, parsed.WeeklyDeletionDay);
            Check.Equal((ushort)121, parsed.FirstBagSlot);

            var grant = Client110LegionPreBakalModule.BuildDirectRewardGrant(parsed, 1u, thursdayMorning);
            Check.Equal(nextThursdaySix, grant.Attributes.ExpiresAt);
            Check.Equal(checked((int)nextThursdaySix), BinaryPrimitives.ReadInt32LittleEndian(grant.Raw119.AsSpan(56, 4)));
        }

        // 同样验证带 [action type] + [weekly delete item] 4 的成长券 (10349140) 经 Parse 拒绝、经 ParseGm 保留 WeeklyDeletionDay=4
        string growthTicketStk = """
            [name]
            `装备成长券 (55级以下)`
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[trade]`
            [minimum level]
            1
            [stackable type]
            `[waste]` 0
            [action type]
            `[new random option growth system]` 3 0 55 105
            [/action type]
            [weekly delete item]
            4
            """;
        Check.Throws<InvalidDataException>(() => LocalPvfItemTemplates.Parse(10349140u, false, growthTicketStk, hash));
        var ticketTpl = LocalPvfItemTemplates.ParseGm(10349140u, false, growthTicketStk, hash);
        Check.True(ticketTpl is not null && ticketTpl.WeeklyDeletionDay == 4, "10349140 ParseGm must retain WeeklyDeletionDay=4");
        var ticketGrant = Client110LegionPreBakalModule.BuildDirectRewardGrant(ticketTpl!, 2u, thursdayMorning);
        Check.Equal(nextThursdaySix, ticketGrant.Attributes.ExpiresAt);
        Check.Equal(checked((int)nextThursdaySix), BinaryPrimitives.ReadInt32LittleEndian(ticketGrant.Raw119.AsSpan(56, 4)));

        // [daily delete item] 与 [fatiguetime monthly delete] 同样必须被普通 Parse 拒绝
        string dailyStk = "[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[trade]`\n[minimum level]\n1\n[stackable type]\n`[material]` 0\n[daily delete item]\n1\n";
        string monthlyStk = "[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[trade]`\n[minimum level]\n1\n[stackable type]\n`[material]` 0\n[fatiguetime monthly delete]\n";
        Check.Throws<InvalidDataException>(() => LocalPvfItemTemplates.Parse(990001u, false, dailyStk, hash));
        Check.Throws<InvalidDataException>(() => LocalPvfItemTemplates.Parse(990002u, false, monthlyStk, hash));

        // 2) 伊斯大陆特殊频道 (ch=81, Town=146, Area=0, EntryPhase=Selected) 允许 C1738 装备融合 (100323189 + 100323196)
        var ownerId = Guid.NewGuid();
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 1000, ["mp_max"] = 1000, ["strength"] = 100, ["vitality"] = 100,
            ["intelligence"] = 100, ["spirit"] = 100, ["fire_resistance"] = 0, ["water_resistance"] = 0,
            ["dark_resistance"] = 0, ["light_resistance"] = 0, ["inventory_limit"] = 10000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 10000
        }.ToImmutableDictionary());
        var prog = new LocalProgressionState(0, 50, 0, 0, 100, 156, 20261126, 10000, 10000);
        var profile = new LocalGameplayProfile(
            [new LocalLearnedSkill(1, 1, 0)], prog,
            new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true);
        var character = new LocalCharacter(6, 0, "剑宗", 14, 110, 1_795_660_000, 4358, stats, 168, 0, 881, 255, 1, 0, hash)
        {
            Gameplay = profile
        };
        var specialAccount = new LocalAccountSnapshot("cloud:1", ownerId, 11, LocalEntryPhase.Selected, [character], character, 1);
        var ispinsChannel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(146, 0, 562, 234, 0))
        {
            SpecialChannelId = 81,
            RelaxedClient110Admission = true
        };
        Check.True(LocalSpecialChannelRules.CanProjectAssets(specialAccount, ispinsChannel),
            "Ispins special lobby (ch=81, Town=146, Area=0) must allow asset projection");

        var targetTpl = new LocalItemTemplate(100323189u, LocalItemKind.Equipment, 9, 64, 21, 1, 0, 105, ushort.MaxValue, new('B', 64))
        {
            WornSlotIsNative = true,
            WeaponQualification = LocalWeaponQualification.None
        };
        var donorTpl = new LocalItemTemplate(100323196u, LocalItemKind.Equipment, 9, 64, 21, 1, 0, 105, ushort.MaxValue, new('C', 64))
        {
            WornSlotIsNative = true,
            WeaponQualification = LocalWeaponQualification.None
        };
        var wornRing = new LocalItemAsset(Guid.NewGuid(), targetTpl, 1, 3, 21, new LocalItemAttributes(999999998u, 0), new byte[119].ToImmutableArray(), []);
        var donorRing = new LocalItemAsset(Guid.NewGuid(), donorTpl, 1, 0, 9, new LocalItemAttributes(437686243u, 0), new byte[119].ToImmutableArray(), []);
        var beforeAssets = new LocalAssetsSnapshot(ownerId, 11, 6, 4358, [])
        {
            Items = [donorRing, wornRing],
            Gold = 1_000_000,
            Cera = specialAccount.Cera,
            Mileage = specialAccount.Mileage,
            Summer2021 = specialAccount.Summer2021,
            AccountRevision = specialAccount.AssetRevision
        };
        var fusionCmd = new LocalClient110FusionCommand(1, 21, 100323189u, 3, 9, 100323196u, 0, 0, 0);
        var fusionCatalog = new IspinsRingFusionTestCatalog();

        Check.Throws<InvalidDataException>(() => LocalClient110GrowthRules.Plan(
            specialAccount, beforeAssets, fusionCmd, fusionCatalog, thursdayMorning.ToUnixTimeSeconds(), 42, allowSpecialLobby: false));
        var plan = LocalClient110GrowthRules.Plan(
            specialAccount, beforeAssets, fusionCmd, fusionCatalog, thursdayMorning.ToUnixTimeSeconds(), 42, allowSpecialLobby: true);
        LocalClient110GrowthRules.ValidatePlan(specialAccount, beforeAssets, plan);
        var fusedRing = LocalItemRules.All(plan.Assets).Single(r => r.Location == 3 && r.Slot == 21);
        Check.Equal(100323196u, fusedRing.Attributes.Amalgamation!.SourceTemplateId);
        Check.Equal((byte)5, fusedRing.Attributes.Amalgamation.Group);
        Check.True(LocalItemRules.All(plan.Assets).All(r => !(r.Location == 0 && r.Slot == 9)), "Donor fusion ring in bag slot 9 must be consumed");

        return Task.CompletedTask;
    }

    private static Task Client110MySqlFastPathAndRowMailboxCache()
    {
        // 验证 110CN 池连接关闭 ConnectionReset 避免每请求发 COM_RESET_CONNECTION + SET NAMES，同时专用连接保持重置安全
        var factory = new MySqlConnectionFactory(
            "Server=127.0.0.1;Port=3306;Database=dnf100_cloud;User ID=dnf100_runtime;Password=test;SslMode=Required",
            "dnf100_cloud",
            Guid.NewGuid());
        Check.True(!factory.PooledConnectionReset, "Pooled connections must disable per-borrow ConnectionReset");
        Check.True(factory.DedicatedConnectionReset, "Dedicated connections must keep ConnectionReset enabled");
        var lease = MySqlWriteLease.CreateForUnitTest(factory);
        var fastStore = new MySqlStateStore(lease, fastRuntimePath: true);
        var strictStore = new MySqlStateStore(lease, fastRuntimePath: false);

        // 验证行存邮箱 ("RowsVersion":1) 写入 gameplay_json 后命中 LRU 缓存，不再每次强行全量反序列化
        var profile = new LocalGameplayProfile(
            [new LocalLearnedSkill(1, 5, 0)],
            new LocalProgressionState(0, 50, 0, 0, 100, 156, 20261126, 10000, 10000),
            new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true);
        byte[] physicalJson = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(profile);
        string physicalText = System.Text.Encoding.UTF8.GetString(physicalJson);
        fastStore.CacheWrittenGameplayJson(physicalJson, profile);
        var hit = fastStore.ReadGameplayJson(physicalText, restoreWeapons: true, rowMailbox: false);
        Check.True(ReferenceEquals(profile, hit), "Row-mailbox gameplay JSON must hit store LRU cache without re-deserializing");

        // 验证快路径快照缓存仅在 fastRuntimePath=true 时启用且可精确失效
        var ownerId = Guid.NewGuid();
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 1000, ["mp_max"] = 1000, ["strength"] = 100, ["vitality"] = 100,
            ["intelligence"] = 100, ["spirit"] = 100, ["fire_resistance"] = 0, ["water_resistance"] = 0,
            ["dark_resistance"] = 0, ["light_resistance"] = 0, ["inventory_limit"] = 10000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 10000
        }.ToImmutableDictionary());
        var ch = new LocalCharacter(6, 0, "剑宗", 14, 110, 1_795_660_000, 10, stats, 168, 0, 881, 255, 1, 0, new('A', 64))
        {
            Gameplay = profile
        };
        var acc = new LocalAccountSnapshot("cloud:1", ownerId, 2, LocalEntryPhase.TownReady, [ch], ch, 1);
        var receiptGen = ImmutableArray.CreateRange(System.Security.Cryptography.SHA256.HashData([1, 2, 3]));
        var receiptMemo = new MySqlStateStore.ReceiptJson(6, 2, 0, new('0', 64), ImmutableDictionary<string, LocalRewardReceipt>.Empty, [], 130)
        {
            Generation = receiptGen,
            PrefixGeneration = receiptGen
        };
        var assets = new LocalAssetsSnapshot(ownerId, 2, 6, 10, [])
        {
            Gold = 12345,
            Cera = acc.Cera,
            Mileage = acc.Mileage,
            Summer2021 = acc.Summer2021,
            AccountRevision = acc.AssetRevision,
            ReceiptStoreSnapshot = receiptMemo
        };

        strictStore.RememberCommittedSnapshot(acc, assets);
        Check.True(!strictStore.HasCommittedSnapshot("cloud:1", 6), "Strict mode must not retain committed fast-path snapshots");

        fastStore.RememberCommittedSnapshot(acc, assets);
        Check.True(fastStore.HasCommittedSnapshot("cloud:1", 6), "Fast runtime mode must retain verified committed snapshot");
        fastStore.InvalidateCommittedSnapshot("cloud:1", 6);
        Check.True(!fastStore.HasCommittedSnapshot("cloud:1", 6), "Invalidation must immediately evict cached snapshot");

        // 复现线上 C19 移动物品后紧接 C1015 切换收集箱 223 次失败：
        // 快路径缓存必须将非持久的 LastMove 归一化为 null，避免与事务内冷读 actual.LastMove(null) 分叉导致 ValidatePlan 拒绝。
        var movedAssets = assets with
        {
            LastMove = new LocalAssetMoveReceipt(
                new LocalAssetMove(1, 12, 5, 490714223, 20, 0, 75, 0, 0, uint.MaxValue, 0, 0),
                new LocalAssetMoveResult(12, 5, 20, 0, 75),
                10)
        };
        fastStore.RememberCommittedSnapshot(acc, movedAssets);
        var cachedAfterMove = fastStore.PeekCommittedSnapshotAssets("cloud:1", 6);
        Check.True(cachedAfterMove is not null && cachedAfterMove.LastMove is null,
            "Fast snapshot cache must strip transient LastMove so ReadAssetsAsync matches cold DB reads");
        var box16 = new LocalCollectBoxDefinition(16, [490714308], Enabled: true, BaseExpiry: null, MaximumExpiry: null,
            ImmutableDictionary<uint, uint>.Empty) { OptionTags = [8] };
        var boxCatalog = new SingleCollectBoxTestCatalog(box16);
        var now = new DateTimeOffset(2026, 11, 28, 6, 0, 0, TimeSpan.Zero);
        var selectPlan = LocalCollectBoxRules.Plan(acc, cachedAfterMove!, new LocalCollectBoxCommand(LocalCollectBoxAction.Select, 16, 0, 0), box16, now, null);
        LocalCollectBoxRules.ValidatePlan(acc, assets, selectPlan, boxCatalog, now);
        fastStore.InvalidateCommittedSnapshot("cloud:1", 6);

        return Task.CompletedTask;
    }

    private sealed class SingleCollectBoxTestCatalog(LocalCollectBoxDefinition box) : ILocalCollectBoxes
    {
        public IReadOnlyList<LocalCollectBoxDefinition> Boxes { get; } = [box];
    }

    private sealed class IspinsRingFusionTestCatalog : ILocalClient110GrowthCatalog
    {
        public ulong Lv75Exp => 100_000UL;
        public ulong ExpForLevel(int level, bool isSeon110 = false) => 0UL;
        public int LevelForExp(ulong exp, bool isSeon110 = false) => 1;
        public ulong MaxExp(bool isSeon110 = false) => 1_000_000UL;
        public ImmutableArray<ushort> ValidCustomOptions(uint templateId, ushort wornSlot) => [];
        public Client110GrowthItemMeta? InspectStackable(uint templateId) => null;
        public LocalItemTemplate? PrepareEquipmentTemplate(uint templateId) => null;
        public bool IsWeaponCloneMaterial(uint templateId) => false;
        public Client110WeaponCloneTarget? ResolveWeaponCloneTarget(byte job, uint sourceTemplateId, uint mode, uint requestedTargetTemplateId, int seed) => null;
        public bool IsFusionSource(uint templateId) => templateId == 100323196u;
        public int? InspectEquipmentRarity(uint templateId) => 4;
        public Client110FusionRecipe? FindFusionRecipe(uint donorTemplateId) => donorTemplateId == 100323196u
            ? new Client110FusionRecipe(5, 100323196u, 105, 110, ImmutableHashSet.Create(4), false, false, false, 0, [], 0, [])
            : null;
    }

    private static Task Client110PetSkillRestoreGrowthAndSatietyClock()
    {
        string hash = new('B', 64);
        var petTpl = new LocalSpecialTemplate(100350001u, LocalSpecialItemKind.Pet, 26, 0, 1, ushort.MaxValue, hash);
        var artifactTpl = new LocalSpecialTemplate(100350002u, LocalSpecialItemKind.PetArtifact, 27, 45, 1, ushort.MaxValue, hash);
        byte[] petCore = new byte[153];
        BinaryPrimitives.WriteUInt16LittleEndian(petCore.AsSpan(0, 2), 26);
        BinaryPrimitives.WriteUInt32LittleEndian(petCore.AsSpan(2, 4), petTpl.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(petCore.AsSpan(6, 4), 77u);
        byte[] artifactCore = new byte[153];
        BinaryPrimitives.WriteUInt16LittleEndian(artifactCore.AsSpan(0, 2), 27);
        BinaryPrimitives.WriteUInt32LittleEndian(artifactCore.AsSpan(2, 4), artifactTpl.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(artifactCore.AsSpan(6, 4), 12345u);
        var wornPet = new LocalSpecialAsset(
            Guid.NewGuid(), petTpl, 3, 26, new LocalItemAttributes(0, 0), petCore.ToImmutableArray(),
            Pet: new LocalPetDetail(Guid.NewGuid(), 77u, "迷你爱丽丝", 1, 0, 88, 0, 0, 0, 0, 0));
        var wornArtifact = new LocalSpecialAsset(
            Guid.NewGuid(), artifactTpl, 3, 27, new LocalItemAttributes(12345u, 45), artifactCore.ToImmutableArray(),
            Artifact: new LocalPetArtifactDetail(Guid.NewGuid(), 27));
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 1000, ["mp_max"] = 1000, ["strength"] = 100, ["vitality"] = 100,
            ["intelligence"] = 100, ["spirit"] = 100, ["fire_resistance"] = 0, ["water_resistance"] = 0,
            ["dark_resistance"] = 0, ["light_resistance"] = 0, ["inventory_limit"] = 10000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 10000
        }.ToImmutableDictionary());
        var prog = new LocalProgressionState(0, 50, 0, 0, 100, 156, 20261126, 10000, 10000);
        var profile = new LocalGameplayProfile(
            [new LocalLearnedSkill(1, 1, 0)], prog,
            new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true)
        {
            SpecialAssets = new LocalSpecialAssetsState([wornPet, wornArtifact], TownDisplay: true)
        };
        var character = new LocalCharacter(42, 0, "PetHero110", 0, 110, 1_795_660_000, 0, stats, 168, 0, 881, 255, 1, 0, hash)
        {
            Gameplay = profile
        };

        // 1. BuildWornRestoreAfterMode1 must emit N14(PetWorn188) followed by N105(Creatures) and 10B N103(PetSatiety10).
        var restored = Client110AssetsSkillsModule.BuildWornRestoreAfterMode1(character, assets: null, includeOrdinary: false);
        int petWornIdx = Array.FindIndex(restored, x => x.Opcode == 14 && x.Body.Length == 3 + Client110MallGiftPackets.ItemRow188Bytes);
        int creaturesIdx = Array.FindIndex(restored, x => x.Opcode == Client110MallGiftPackets.CreaturesNoticeOpcode);
        int satietyIdx = Array.FindIndex(restored, x => x.Opcode == Client110MallGiftPackets.PetSatietyNoticeOpcode);
        Check.True(petWornIdx >= 0 && creaturesIdx > petWornIdx && satietyIdx > creaturesIdx,
            "110CN Mode1 worn restore must emit N14(PetWorn188) -> N105(Creatures) -> 10B N103(PetSatiety10)");
        Check.Equal(Client110SocialPackets.PetSatietyNoticeBytes, restored[satietyIdx].Body.Length);
        Check.Equal(77u, BinaryPrimitives.ReadUInt32LittleEndian(restored[satietyIdx].Body.AsSpan(0, 4)));
        Check.Equal(88u, BinaryPrimitives.ReadUInt32LittleEndian(restored[satietyIdx].Body.AsSpan(4, 4)));
        Check.Equal((ushort)42, BinaryPrimitives.ReadUInt16LittleEndian(restored[satietyIdx].Body.AsSpan(8, 2)));

        // 2. 110CN pet satiety clock must keep Spending even when a PetArtifact is equipped.
        var careDef = new LocalPetCareDefinition(petTpl.TemplateId, hash, 999u, hash, 1, 50, 1, 100, 60, 360, 100, 10, hash);
        var careCatalog110 = new Client110TestPetCatalog(careDef);
        var account = new LocalAccountSnapshot("cloud:1", Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [character], character, 1);
        long t0 = 1_700_000_000_000L;
        var started = LocalPetCareRules.Advance(account, careCatalog110, t0, LocalPetClockMode.Spending, pause: false);
        var clock = started.Gameplay.SpecialAssets.Items.Single(x => x.Pet is not null).Pet!.SatietyClock!;
        Check.Equal(LocalPetClockMode.Spending, clock.Mode);
        var after2Min = LocalPetCareRules.Advance(account with { Selected = started }, careCatalog110, t0 + 120_000L, LocalPetClockMode.Spending, pause: false);
        Check.Equal((byte)86, after2Min.Gameplay.SpecialAssets.Items.Single(x => x.Pet is not null).Pet!.Satiety);

        // 3. 110CN 50-level growth & N102 wire format (keeping 100-cap default max=20 intact).
        const string table55 = "2 5 9 15 23 33 44 57 71 88 106 126 148 171 196 223 252 283 315 350 388 429 472 517 565 615 668 725 785 849 918 993 1073 1158 1245 1335 1430 1532 1642 1759 1879 2011 2151 2301 2464 2639 2829 3049 3294 3564 3879 4229 4629 5079 5579";
        var growthDef110 = LocalPetGrowthCatalog.Parse(careDef, table55, hash, isClient110: true);
        Check.Equal((byte)50, LocalPetGrowthRules.Level(growthDef110, 3294u, isClient110: true));
        byte[] n102Lv50 = LocalPetGrowthPackets.Experience(50, 0, 3294u, maximumLevel: 100);
        Check.Equal(6, n102Lv50.Length);
        Check.Equal((byte)50, n102Lv50[0]);
        Check.Equal((byte)0, n102Lv50[1]);
        Check.Equal(3294u, BinaryPrimitives.ReadUInt32LittleEndian(n102Lv50.AsSpan(2, 4)));
        Check.Throws<ProtocolException>(() => LocalPetGrowthPackets.Experience(50, 0, 3294u));

        // 4. Client110BridgeModule registers C101 (0x65) pet satiety report route.
        Check.True(Client110BridgeModule.Routes().Any(r => r.Key.Opcode == 101));

        return Task.CompletedTask;
    }

    private sealed class Client110TestPetGrowthCatalog(LocalPetGrowthDefinition def, bool isClient110) : ILocalPetGrowthCatalog
    {
        public bool IsClient110 => isClient110;
        public LocalPetGrowthDefinition? Get(uint template) => template == def.Pet.TemplateId ? def : null;
    }

    private sealed class Client110MasteryProgressionCatalog(LocalExperiencePresentationPolicy policy) : ILocalProgressionCatalog
    {
        public byte EffectiveMaxLevel => policy.MaximumLevel;
        public LocalExperiencePresentationPolicy? ExperiencePresentation => policy;
        public long ThresholdForNext(byte level) => level < policy.MaximumLevel ? (long)policy.MaximumExperience : 0;
        public ushort SkillPointsAtLevel(byte level) => 0;
        public LocalCharacterStats Growth(byte job, byte level, byte growType, LocalCharacterStats saved) => saved;
    }

    private static async Task Client110PetAliveFlagRuntimeGrowthAndMasteryRefresh()
    {
        string hash = new('C', 64);

        // 1. N2 Mode 0 pet aliveFlag: 1=alive (Satiety > 0), 0=dead/none; PetSkin overrides visual template.
        var alivePet = new LocalCreatureView(100350001u, 77u, "Alice", 1, 0, 88, 0, 0, 0, 0, TownDisplay: true);
        var hungryPet = alivePet with { Satiety = 0 };
        var petSkin = new LocalCreatureView(100359999u, 78u, "Skin", 1, 0, 100, 0, 0, 0, 0, TownDisplay: true, RemainingSeconds: -1);
        var baseView = new LocalCharacterView(42, "PetSkill110", 0, 1, 110, 0, new byte[LocalEntryPackets.StatsBytes], true)
        {
            Pet = alivePet,
            MasteryLevel = 3,
            MasteryExperience = 123_456UL
        };

        static (uint Template, string Name, byte AliveFlag) ReadMode0Pet(byte[] body)
        {
            int pos = 1 + 2 + 1 + 1 + Client110EntryPackets.Mode0ProfileBytes + 2; // Mode0 prefix + profile + actorId
            int nameLen = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(pos, 4));
            pos += 4 + nameLen;
            pos += 5; // job, growType, level, 0, 0
            byte wornCount = body[pos++];
            pos += wornCount * 35;
            pos += 4 + 4 + 4 + 4 + 4 + 4 + 1 + 4 + 1; // misc + nameTag + guildId + 0
            uint petTemplate = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(pos, 4));
            pos += 4;
            int petNameLen = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(pos, 4));
            pos += 4;
            string petName = System.Text.Encoding.ASCII.GetString(body, pos, petNameLen);
            pos += petNameLen;
            byte aliveFlag = body[pos];
            return (petTemplate, petName, aliveFlag);
        }

        var aliveParsed = ReadMode0Pet(Client110EntryPackets.Mode0(baseView));
        Check.Equal(100350001u, aliveParsed.Template);
        Check.Equal("Alice", aliveParsed.Name);
        Check.Equal((byte)1, aliveParsed.AliveFlag);

        var hungryParsed = ReadMode0Pet(Client110EntryPackets.Mode0(baseView with { Pet = hungryPet }));
        Check.Equal(100350001u, hungryParsed.Template);
        Check.Equal((byte)0, hungryParsed.AliveFlag);

        var skinParsed = ReadMode0Pet(Client110EntryPackets.Mode0(baseView with { PetSkin = petSkin }));
        Check.Equal(100359999u, skinParsed.Template);
        Check.Equal((byte)1, skinParsed.AliveFlag);

        var noneParsed = ReadMode0Pet(Client110EntryPackets.Mode0(baseView with { Pet = null }));
        Check.Equal(0u, noneParsed.Template);
        Check.Equal((byte)0, noneParsed.AliveFlag);

        // 2. 110CN pet growth accepts session runtime clocks (LocalPetRuntimeClockState) & SpecialLobby runs.
        var petTpl = new LocalSpecialTemplate(100350001u, LocalSpecialItemKind.Pet, 26, 0, 1, ushort.MaxValue, hash);
        byte[] petCore = new byte[153];
        BinaryPrimitives.WriteUInt16LittleEndian(petCore.AsSpan(0, 2), 26);
        BinaryPrimitives.WriteUInt32LittleEndian(petCore.AsSpan(2, 4), petTpl.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(petCore.AsSpan(6, 4), 77u);
        var wornPetNoClock = new LocalSpecialAsset(
            Guid.NewGuid(), petTpl, 3, 26, new LocalItemAttributes(0, 0), petCore.ToImmutableArray(),
            Pet: new LocalPetDetail(Guid.NewGuid(), 77u, "Alice", 1, 0, 88, 0, 0, 0, 0, 0));

        var careDef = new LocalPetCareDefinition(petTpl.TemplateId, hash, 999u, hash, 1, 50, 1, 100, 60, 360, 100, 10, hash);
        const string table55 = "2 5 9 15 23 33 44 57 71 88 106 126 148 171 196 223 252 283 315 350 388 429 472 517 565 615 668 725 785 849 918 993 1073 1158 1245 1335 1430 1532 1642 1759 1879 2011 2151 2301 2464 2639 2829 3049 3294 3564 3879 4229 4629 5079 5579";
        var growthDef110 = LocalPetGrowthCatalog.Parse(careDef, table55, hash, isClient110: true);
        var growthCatalog110 = new Client110TestPetGrowthCatalog(growthDef110, isClient110: true);
        var growthCatalog100 = new Client110TestPetGrowthCatalog(growthDef110, isClient110: false);

        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 1000, ["mp_max"] = 1000, ["strength"] = 100, ["vitality"] = 100,
            ["intelligence"] = 100, ["spirit"] = 100, ["fire_resistance"] = 0, ["water_resistance"] = 0,
            ["dark_resistance"] = 0, ["light_resistance"] = 0, ["inventory_limit"] = 10000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 10000
        }.ToImmutableDictionary());
        var policy110 = new LocalExperiencePresentationPolicy(10_785_378_357UL, [100_000UL, 200_000UL, 300_000UL], maximumLevel: 110);
        var progCapped = new LocalProgressionState(10_785_378_357UL + 150_000UL, 50, 0, 0, 100, 156, 20261128, 10000, 10000);
        var profile = new LocalGameplayProfile(
            [new LocalLearnedSkill(1, 1, 0)], progCapped,
            new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true)
        {
            SpecialAssets = new LocalSpecialAssetsState([wornPetNoClock], TownDisplay: true)
        };
        var character = new LocalCharacter(42, 0, "PetHero110", 0, 110, 1_795_660_000, 1, stats, 168, 0, 881, 255, 1, 0, hash)
        {
            Gameplay = profile
        };

        Guid owner = Guid.NewGuid();
        long now = 1_700_000_050_000L;
        var specialAccount = new LocalAccountSnapshot("cloud:pet", owner, 1, LocalEntryPhase.Selected, [character], character, 1);
        var room = new LocalDungeonRoom(0, 0, 1001, [new LocalDungeonMonster(5001, 110, 1, BlocksRoom: true)], 0);
        var dungeonDef = new LocalDungeonDefinition(100003219u, 100, 0, 0, 0, room)
        {
            Rooms = [room],
            ResourceHash = hash
        };
        var run = new LocalDungeonState(owner, 1, character.Id, LocalDungeonPhase.Ready, 1, [dungeonDef.Id], dungeonDef, 12345u)
        {
            RunId = Guid.NewGuid(),
            Room = room,
            InitializedRooms = [(0, 0)],
            Client110SpecialLobbyEntry = true
        };
        ushort monsterActor = LocalDungeonNavigation.ActorBase(run);
        var beforeAssets = new LocalAssetsSnapshot(owner, 1, character.Id, 1, []);
        byte[] deathBody = new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(deathBody.AsSpan(0, 4), monsterActor);
        BinaryPrimitives.WriteUInt16LittleEndian(deathBody.AsSpan(4, 2), character.Id);
        var deathCmd = new LocalDungeonDeathCommand(monsterActor, character.Id, deathBody.ToImmutableArray());
        var deathResult = new LocalDungeonDeathReceiptResult(monsterActor, 5000u, true, true, [room.MapId], 100u, [5000u, 0u, 0u, 0u])
        {
            Drops = [],
            DropRuleHash = ""
        };
        var deathReceipt = new LocalRewardReceipt(
            LocalDungeonCombatRules.DeathKey(run, room, monsterActor),
            LocalDungeonCombatRules.Input(specialAccount, run, room, monsterActor, room.Monsters[0], deathCmd, hash, 5000u),
            System.Text.Json.JsonSerializer.Serialize(deathResult));
        var nextAssets = beforeAssets with { Receipts = beforeAssets.Receipts.Add(deathReceipt.Key, deathReceipt) };

        // Without runtimeClocks, null persisted clock must not grant pet exp.
        Check.True(LocalPetGrowthRules.Plan(specialAccount, beforeAssets, character, nextAssets, run, monsterActor, now, growthCatalog110) is null);

        // With 110CN runtime Spending clock, SpecialLobby room clear must plan & validate pet exp +1.
        var runtimeClock = new LocalPetSatietyClock(owner, 1, now - 10_000, 88.0, LocalPetClockMode.Spending, 60, 360, 100, hash);
        var runtimeClocks = ImmutableDictionary<Guid, LocalPetSatietyClock>.Empty.Add(wornPetNoClock.InstanceId, runtimeClock);
        var growthPlan = LocalPetGrowthRules.Plan(specialAccount, beforeAssets, character, nextAssets, run, monsterActor, now, growthCatalog110, runtimeClocks);
        Check.True(growthPlan is not null, "110CN SpecialLobby room clear with runtime Spending clock must plan pet growth");
        Check.Equal(1u, growthPlan!.Notification.Experience);
        Check.Equal((byte)1, growthPlan.Notification.Level);
        LocalPetGrowthRules.ValidatePlan(specialAccount, beforeAssets, growthPlan);

        // 100-cap catalog must reject runtimeClocks.
        Check.Throws<InvalidDataException>(() =>
            LocalPetGrowthRules.Plan(specialAccount with { Phase = LocalEntryPhase.TownReady }, beforeAssets, character, nextAssets, run, monsterActor, now, growthCatalog100, runtimeClocks));

        // 3. Mastery binding on LocalEntryExecutor (initialized Lv110 character loaded with null ExperiencePresentation)
        //    and N37 refresh on non-level-crossing Lv110 combat EXP gain.
        var progressionCatalog = new Client110MasteryProgressionCatalog(policy110);
        await using var entryFixture = await LocalGmGameTests.New("mastery-bind", owner: owner);
        var persistedLv110 = entryFixture.Account.Selected! with
        {
            Level = 110,
            Gameplay = entryFixture.Account.Selected!.Gameplay with
            {
                Initialized = true,
                Progression = entryFixture.Account.Selected!.Gameplay.Progression with
                {
                    Experience = 10_785_378_357UL + 150_000UL,
                    ExperiencePresentation = null
                }
            }
        };
        using (var w = await entryFixture.Store.PrepareGameplayChangeAsync(entryFixture.Account, entryFixture.Assets, persistedLv110, entryFixture.Assets, default))
        {
            w.Commit();
        }
        var entrySession = new GameSession(8, new LocalEntryExecutor(entryFixture.EntryStore, new EmptyCharacterTemplates(), progression: progressionCatalog));
        var logged = await entrySession.SubmitAsync(new LocalLoginCommand(LocalChannelKind.Town, entryFixture.Account.Account), default);
        Check.Equal("LoggedIn", logged.Outcome!.Status);
        var listed = await entrySession.SubmitAsync(new LocalListCommand(), default);
        Check.Equal("List", listed.Outcome!.Status);
        var selectedEffect = await entrySession.SubmitAsync(new LocalSelectCommand(0), default);
        var selectedOutcome = (LocalEntryOutcome)selectedEffect.Outcome!;
        Check.Equal(LocalEntryStatus.Selected, selectedOutcome.Status);
        var boundChar = selectedOutcome.State.Selected!;
        Check.True(ReferenceEquals(policy110, boundChar.Gameplay.Progression.ExperiencePresentation),
            "LocalEntryExecutor must bind ExperiencePresentation on loaded initialized Lv110 character");
        var boundView = LocalEntryModule.View(boundChar);
        Check.Equal(1u, boundView.MasteryLevel);
        Check.Equal(50_000UL, boundView.MasteryExperience);
        byte[] mode1Body = Client110EntryPackets.Mode1(boundView);
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(mode1Body.AsSpan(5 + Client110EntryPackets.Mode1MasteryLevelOffset, 4)));
        Check.Equal(50_000UL, BinaryPrimitives.ReadUInt64LittleEndian(mode1Body.AsSpan(5 + Client110EntryPackets.Mode1MasteryExperienceOffset, 8)));

        // Non-level-crossing Lv110 combat EXP gain must still emit N37 to refresh mastery bar.
        var sentFrames = new List<WirePacket>();
        var combatCtx = new RouteContext(
            entrySession,
            (frame, _) =>
            {
                sentFrames.Add(PacketCodec.Decode(frame.AsSpan(), TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true
        };
        var combatOutcome = new LocalDungeonCombatOutcome(
            LocalDungeonCombatStatus.Accepted,
            selectedOutcome.State,
            entryFixture.Assets,
            run,
            monsterActor,
            5_000u,
            QuestChanged: false,
            LeveledUp: false,
            Apply: true);
        await Client110DungeonModule.ProjectCombatAsync(combatOutcome, quests: null, combatCtx, 11, default, drainPending: false);
        var n37 = sentFrames.SingleOrDefault(p => p.Class == 0 && p.Opcode == 37);
        Check.True(n37 is not null, "Lv110 combat mastery EXP gain without crossing a mastery level must still emit N37");
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n37!.Body.AsSpan(59, 4)));
        Check.Equal(50_000UL, BinaryPrimitives.ReadUInt64LittleEndian(n37.Body.AsSpan(63, 8)));
    }

    private sealed class EmptyCharacterTemplates : ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job) => null;
    }

    private static async Task Client110CloudDisconnectFixesStoryLayerSettlementC1927AndC36Sentinel()
    {
        string hash = new('D', 64);

        async Task<(LocalGmGameTests.Fixture F, GameSession Session, RouteContext Context, RouteRegistry Registry, List<WirePacket> Sent, ushort LayerBase)>
            SetupStoryLayerClearedBossAsync(string tag, uint dungeonId, uint baseMapId, uint layerMapId, LocalDungeonMonster[] layerMonsters)
        {
            ICommandExecutor? settlementChain = null;
            var rootChain = new DelegateExecutor((cmd, ctx, ct) => cmd is SeedSessionCommand seed
                ? ValueTask.FromResult(new CommandEffect("Seed", new SeedRunOutcome(seed.Account, seed.Assets, seed.Run)))
                : settlementChain!.ExecuteAsync(cmd, ctx, ct));
            var session = new GameSession(32, rootChain);

            var f = await LocalGmGameTests.New(tag, owner: session.Id);
            var selected = f.Account.Selected! with
            {
                Level = 110,
                Gameplay = f.Account.Selected!.Gameplay with { Initialized = true }
            };
            using (var w = await f.Store.PrepareGameplayChangeAsync(f.Account, f.Assets, selected, f.Assets, default))
            { w.Commit(); f.Account = w.ProposedAccount; f.Assets = w.ProposedAssets; }

            var layer = new LocalDungeonRoom(5, 0, layerMapId, [.. layerMonsters], 0);
            var baseRoom = new LocalDungeonRoom(5, 0, baseMapId, [new(109014716u, 110, 0, false)], 0)
            {
                CinematicLayer = layer
            };
            var def = new LocalDungeonDefinition(dungeonId, 110, 0, 5, 0, baseRoom)
            {
                Rooms = [baseRoom],
                ResourceHash = hash,
                BasisLevel = 110,
                Client110RelaxedStory = true,
                DisableDrops = true,
                DisableClearReward = true
            };
            Check.True(LocalWisdomStory.Layer(def, baseRoom));

            var run = new LocalDungeonState(f.Account.OwnerGuid, f.Account.Epoch, f.Account.Selected!.Id,
                LocalDungeonPhase.Loading, 186, [def.Id], def)
            {
                RunId = Guid.NewGuid(),
                Room = baseRoom,
                ActorFirst = 402,
                RewardLevel = 110,
                Visited = ImmutableHashSet.Create((baseRoom.X, baseRoom.Y)),
                MonsterExperienceTotals = [0, 0, 0, 0]
            };

            var quests = new StaticQuestCatalog([]);
            ICommandExecutor chain = new FoundationExecutor();
            chain = new LocalDungeonExecutor(f.Store, new FixedTownRoutes(), new FixedDungeonCatalog(def), chain, f.Store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(f.Store, quests, new FixedProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
            chain = new LocalDungeonSettlementExecutor(f.Store, f.Store, chain);
            settlementChain = chain;

            var sent = new List<WirePacket>();
            var context = new RouteContext(session, (raw, _) =>
            {
                sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask)
            {
                Client110Bridge = true
            };
            var registry = new RouteRegistry(Client110DungeonModule.Routes([], quests));

            await session.SubmitAsync(new SeedSessionCommand(f.Account, f.Assets, run), default);
            var loaded = (LocalDungeonOutcome)(await session.SubmitAsync(new LocalDungeonLoadedCommand(), default)).Outcome!;
            Check.Equal(LocalDungeonStatus.Loaded, loaded.Result);
            var toLayer = (LocalDungeonOutcome)(await session.SubmitAsync(new LocalDungeonMoveCommand(5, 0) { Layer = true, Sequence = 10 }, default)).Outcome!;
            Check.Equal(LocalDungeonStatus.RoomStarted, toLayer.Result);
            var layerLoaded = (LocalDungeonOutcome)(await session.SubmitAsync(new LocalDungeonLoadedCommand(), default)).Outcome!;
            Check.Equal(LocalDungeonStatus.Loaded, layerLoaded.Result);
            Check.True(LocalWisdomStory.Loaded(layerLoaded.Run), "110CN story layer must be loaded via LocalWisdomStory");

            ushort layerBase = LocalDungeonNavigation.SceneActorBase(layerLoaded.Run);
            for (int i = 0; i < layerMonsters.Length; i++)
            {
                var kill = (LocalDungeonCombatOutcome)(await session.SubmitAsync(
                    PlayerKillReport(checked((ushort)(layerBase + i)), f.Account.Selected!.Id), default)).Outcome!;
                Check.Equal(LocalDungeonCombatStatus.Accepted, kill.Result);
            }
            var clearedRun = session.Snapshot.Get<LocalDungeonState>()!;
            Check.True(clearedRun.DungeonCleared, "Killing 110CN story layer terminal must commit DungeonCleared");
            return (f, session, context, registry, sent, layerBase);
        }

        // 1A. Cloud incident 100003347 (Room 5,0 -> CinematicLayer Map=100010119): C39 -> C117 -> C46
        {
            var (f, session, context, registry, sent, layerBase) = await SetupStoryLayerClearedBossAsync(
                "client110-seon-100003347-c117-c46",
                100003347u, 100010118u, 100010119u,
                [new(109016001u, 110, 0, true), new(109016002u, 110, 3, true)]);
            try
            {
                byte[] c117Body = new byte[Client110DungeonPackets.BossConfirmationRequestBytes];
                BinaryPrimitives.WriteUInt16LittleEndian(c117Body.AsSpan(0, 2), f.Account.Selected!.Id);
                BinaryPrimitives.WriteUInt16LittleEndian(c117Body.AsSpan(2, 2), layerBase);
                Check.True(registry.TryGet(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, 117), out var h117));
                var r117 = await h117.HandleAsync(
                    PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 117, 20, c117Body), TransportKind.Game, PacketDirection.ClientToServer),
                    context, default);
                Check.Equal("LocalDungeonSettlementEntered", r117.Outcome);

                byte[] c46Body = new byte[42];
                c46Body[10] = 3;
                Check.True(registry.TryGet(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, 46), out var h46));
                var r46 = await h46.HandleAsync(
                    PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 46, 21, c46Body), TransportKind.Game, PacketDirection.ClientToServer),
                    context, default);
                Check.Equal("LocalDungeonSettlementCompleted", r46.Outcome);
                Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 34), "100003347 C46 must emit N34");
                Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 35), "100003347 C46 must emit N35");
            }
            finally { await session.DisposeAsync(); }
        }

        // 1B. Cloud incident 100003354 (CinematicLayer Map=100009101 Type=0 terminal): C39 -> direct C46 (no C117)
        {
            var (_, session, context, registry, sent, _) = await SetupStoryLayerClearedBossAsync(
                "client110-seon-100003354-direct-c46",
                100003354u, 100009100u, 100009101u,
                [new(109016011u, 110, 0, true)]);
            try
            {
                byte[] c46Body = new byte[42];
                c46Body[10] = 4;
                Check.True(registry.TryGet(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, 46), out var h46));
                var r46 = await h46.HandleAsync(
                    PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 46, 22, c46Body), TransportKind.Game, PacketDirection.ClientToServer),
                    context, default);
                Check.Equal("LocalDungeonSettlementCompleted", r46.Outcome);
                Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 34), "100003354 direct C46 must synthesize entry and emit N34");
                Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 35), "100003354 direct C46 must emit N35");
            }
            finally { await session.DisposeAsync(); }
        }

        // 2. Cloud incident f7dbe269: 110CN C1927 16B single-block & 17B payloads accepted while 100-cap stays strictly 17B
        {
            byte[] payload16 = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
            byte[] trimmed16 = Client110PacketCodec.TrimKnownC2SPadding(1, 1927, payload16);
            Check.Equal(16, trimmed16.Length);
            var parsed16 = LocalClientReportPackets.Read(1927, trimmed16, client110: true);
            Check.Equal("TencentCloudSystemLoginCheck", parsed16.Name);
            Check.Bytes(payload16, parsed16.Opaque.ToArray());

            byte[] payload17 = Enumerable.Range(1, 17).Select(i => (byte)i).ToArray();
            var parsed17 = LocalClientReportPackets.Read(1927, payload17, client110: true);
            Check.Equal("TencentCloudSystemLoginCheck", parsed17.Name);
            Check.Bytes(payload17, parsed17.Opaque.ToArray());

            Check.Throws<ProtocolException>(() => LocalClientReportPackets.Read(1927, [], client110: true));
            Check.Throws<ProtocolException>(() => LocalClientReportPackets.Read(1927, new byte[65], client110: true));
            Check.Throws<ProtocolException>(() => LocalClientReportPackets.Read(1927, payload16, client110: false));
            Check.Throws<ProtocolException>(() => LocalClientReportPackets.Read(1927, new byte[18], client110: false));
        }

        // 3. Cloud incident e3006825: exact 25B C36 sentinel (town=0xFFFFFFFF, area=0xFFFFFFFF, prevTown=76)
        //    must parse cleanly and receive 11B ACK36 TownChangeRejected instead of ProtocolException disconnect.
        {
            byte[] liveC36 = Convert.FromHexString("FFFFFFFFFFFFFFFFC201D200054C0000000000000000000000");
            var req = Client110EntryPackets.ReadTownChangeRequest(liveC36);
            Check.Equal(uint.MaxValue, req.Town);
            Check.Equal(byte.MaxValue, req.Area);
            Check.Equal((ushort)450, req.X);
            Check.Equal((ushort)210, req.Y);
            Check.Equal((byte)5, req.Direction);
            Check.Equal(76u, req.PreviousTown);
            Check.Equal((byte)0, req.PreviousArea);

            // Sentinel area=255 must not trigger Legion waiting-area gate
            Check.True(!Client110SocialModule.IsClient110LegionWaitingArea(81, req.Area));

            // Truly invalid out-of-range non-sentinel town must still throw ProtocolException
            byte[] badTown = (byte[])liveC36.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(badTown.AsSpan(0, 4), 0x80000001u);
            BinaryPrimitives.WriteUInt32LittleEndian(badTown.AsSpan(4, 4), 0u);
            Check.Throws<ProtocolException>(() => Client110EntryPackets.ReadTownChangeRequest(badTown));

            var store = new InMemoryRuntimeStore();
            await using var harness = new EntryHarness(store, client110Bridge: true);
            await harness.LoginAndOpenRosterAsync();
            harness.Sent.Clear();
            var res = await harness.DispatchAsync(LocalEntryPackets.TownChangeOpcode, liveC36);
            Check.Equal("LocalEntryRejected", res.Outcome);
            var ack = harness.Sent.Single(p => p.Class == 1 && p.Opcode == LocalEntryPackets.TownChangeOpcode);
            Check.Bytes(Client110EntryPackets.TownChangeRejected(uint.MaxValue, uint.MaxValue), ack.Body);

            // 4. Cloud incident 6d8983d9: C132 退出选图器返回普通城镇后贴边瞬态负坐标 C623(X=-4 -> 65532)/C35
            //    在 110CN 桥接层必须静默忽略且立即解除 LocalTownRecovery(SelectorOnly) 屏障，不再抛 ProtocolException 或阻断 C15；
            //    100 级严格模式仍须抛出 ProtocolException。同时验证 C470/C2040 无 ACK 上报包静默观察。
            Check.Equal("Client110AuxiliaryObserved", (await harness.DispatchAsync(470, new byte[64])).Outcome);
            Check.Equal("Client110AuxiliaryObserved", (await harness.DispatchAsync(2040, new byte[12])).Outcome);
        }
        {
            ICommandExecutor? activeChain = null;
            var root = new DelegateExecutor((cmd, ctx, ct) => cmd is SeedTownRecoveryCommand seed
                ? ValueTask.FromResult(new CommandEffect("SeedRecovery", new SeedTownRecoveryOutcome(seed.Account, seed.Recovery)))
                : activeChain!.ExecuteAsync(cmd, ctx, ct));
            await using var owner110 = new GameSession(16, root);
            var f3 = await LocalGmGameTests.New("c623-town-boundary-110", owner: owner110.Id);
            var account = f3.Account;
            var selected = account.Selected!;
            var routesCatalog = new BoundaryTownRoutes(new FixedTownRoutes(), selected.Town, selected.Area);
            activeChain = new LocalEntryExecutor(f3.Store, new LocalEntryTests.SyntheticTemplates(), routesCatalog);
            activeChain = new LocalRevivalExecutor(f3.Store, activeChain);

            var recovery = new LocalTownRecovery(account.OwnerGuid, account.Epoch, selected.Id, Guid.NewGuid()) { SelectorOnly = true };
            await owner110.SubmitAsync(new SeedTownRecoveryCommand(account, recovery));
            Check.True(owner110.Snapshot.Get<LocalTownRecovery>()?.Current(account) == true);

            using var entryMod = new LocalEntryModule(f3.Store, [], () => 28019);
            var entryRoutes = entryMod.Routes().ToDictionary(r => r.Key, r => r.Value);
            var motionKey = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, LocalEntryPackets.MotionOpcode);
            var posKey = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, 35);
            var motion110 = Client110DungeonModule.WrapTownRecovery(entryRoutes[motionKey], null);
            var pos110 = Client110DungeonModule.WrapTownRecovery(entryRoutes[posKey], null);
            var sent110 = new List<WirePacket>();
            var ctx110 = new RouteContext(owner110, (raw, _) =>
            {
                sent110.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask)
            { Client110Bridge = true };

            byte[] negMotionBody = TownTransitionTests.MotionBody(unchecked((ushort)-4), selected.Y);
            var negMotionPacket = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1,
                LocalEntryPackets.MotionOpcode, 1, false, negMotionBody, negMotionBody);
            var motionResult = await motion110.HandleAsync(negMotionPacket, ctx110, default);
            Check.Equal("LocalEntryTownBoundaryMovementIgnored", motionResult.Outcome);
            Check.Equal(selected.X, owner110.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.X);
            Check.True(owner110.Snapshot.Get<LocalTownRecovery>()?.Current(account) != true,
                "110CN boundary C623 must clear SelectorOnly town recovery so follow-up C15 succeeds");
            Check.True(sent110.Any(p => p.Class == 0 && p.Opcode == 120),
                "Cleared SelectorOnly town recovery must emit N120");

            byte[] negPosBody = LocalEntryTests.Position(ushort.MaxValue, selected.Y);
            var negPosPacket = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1,
                35, 2, false, negPosBody, negPosBody);
            var posResult = await pos110.HandleAsync(negPosPacket, ctx110, default);
            Check.Equal("LocalEntryTownBoundaryMovementIgnored", posResult.Outcome);

            // 无 ACK 的越界移动也不能让 100 级连接退役或覆盖有效位置。
            var sent100 = new List<byte[]>();
            var ctx100 = new RouteContext(owner110, (raw, _) =>
            {
                sent100.Add(raw.ToArray());
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask)
            { Client110Bridge = false };
            var motion100 = await entryRoutes[motionKey].HandleAsync(negMotionPacket, ctx100, default);
            Check.Equal("LocalEntryInvalid", motion100.Outcome);
            Check.Equal(0, sent100.Count);
            Check.Equal(selected.X, owner110.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.X);
        }
    }

    private sealed record SeedTownRecoveryCommand(LocalAccountSnapshot Account, LocalTownRecovery Recovery) : SessionCommand;
    private sealed record SeedTownRecoveryOutcome(LocalAccountSnapshot Account, LocalTownRecovery Recovery) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => [Account, Recovery];
    }

    private sealed class BoundaryTownRoutes(ILocalTownRoutes inner, ushort town, ushort area) : ILocalTownRoutes
    {
        public bool IsRoom(ushort t, ushort a) => inner.IsRoom(t, a);
        public bool AllowsPosition(ushort t, ushort a, byte level, ushort x, ushort y)
            => t == town && a == area && x <= short.MaxValue && y <= short.MaxValue;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => inner.AllowsTransition(from, to, level);
        public LocalTownPoint? RoomExit(ushort t, ushort a, byte level) => inner.RoomExit(t, a, level);
    }

    private static async Task Client110Arbitrator100003305FourMazesHellPillarDropAndRechallenge()
    {
        string hash = new('A', 64);

        // 1. 真实 110CN PVF 验证：100003305 全部 4 个原生迷宫 (Maze 0..3 -> 100008762..100008765)
        //    均正确解析 [hellparty] Phase1 领主 + Phase2 天平掉落假人 109016039 (Type=3)，且能触发 105/110 史诗掉落池。
        string? pvfPath = new[]
        {
            Environment.GetEnvironmentVariable("DNF110_PVF_PATH"),
            @"C:\Games\110CN\110CN\Script.pvf",
            @"E:\PC\DNF100\110CN\Script.pvf"
        }.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p));
        string profilePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Serve100.Host", "client110.profile.json"));
        var epicItemTemplate = new LocalItemTemplate(100352135u, LocalItemKind.Equipment, 3, 58, 14, 1, 50, 105, ushort.MaxValue, hash);
        if (pvfPath is not null && File.Exists(profilePath))
        {
            using var provider = new PvfResourceProvider(pvfPath, clientProfilePath: profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
            var catalog = new LocalDungeonCatalog(provider);
            var ch = new LocalCharacter(1, 0, "ArbTest", 0, 110, 1, 1, MinimalFullStats(), 38, 1, 561, 234, 5, 0, "")
            {
                Gameplay = LocalGameplayProfile.Empty with { Initialized = true }
            };
            (uint MapId, uint BossCode)[] expectedMazes =
            [
                (100008762u, 109015605u),
                (100008763u, 109015606u),
                (100008764u, 109015681u),
                (100008765u, 109015791u)
            ];
            for (uint seed = 0; seed < 4; seed++)
            {
                var def = catalog.GetForCharacter(350, LocalDungeonCombatRules.ArbitratorDungeonId, ch, 0, [], (byte)0, seed)
                    ?? throw new InvalidOperationException($"Real 110CN PVF failed to load 100003305 seed={seed}");
                Check.Equal((byte)seed, def.MazeIndex);
                Check.Equal((byte)1, def.BossX);
                Check.Equal((byte)0, def.BossY);
                var bossRoom = def.Rooms.Single(r => r.X == 1 && r.Y == 0);
                Check.Equal(expectedMazes[seed].MapId, bossRoom.MapId);
                Check.Equal(20, bossRoom.Monsters.Count(m => m.HellPhase == 0));
                var phase1 = bossRoom.Monsters.Single(m => m.HellPhase == 1);
                Check.Equal(expectedMazes[seed].BossCode, phase1.Code);
                Check.Equal((byte)0, phase1.Type);
                Check.True(phase1.BlocksRoom, "Arbitrator phase-1 boss must block room");
                var phase2 = bossRoom.Monsters.Single(m => m.HellPhase == 2);
                Check.Equal(LocalDungeonCombatRules.ArbitratorDropDummyCode, phase2.Code);
                Check.Equal((byte)3, phase2.Type);
                Check.True(phase2.BlocksRoom, "Arbitrator phase-2 drop dummy 109016039 must block room");
                Check.True(LocalDungeonCombatRules.IsArbitratorDropDummy(def, phase2),
                    "Phase-2 109016039 must satisfy IsArbitratorDropDummy");
            }

            var epicCatalog = LocalClient110EpicDropCatalog.Parse([epicItemTemplate], []);
            var maze0 = catalog.GetForCharacter(350, LocalDungeonCombatRules.ArbitratorDungeonId, ch, 0, [], (byte)0, 0u)!;
            var maze0BossRoom = maze0.Rooms.Single(r => r.X == 1 && r.Y == 0);
            var dummyMonster = maze0BossRoom.Monsters.Single(m => m.HellPhase == 2);
            var syntheticRun = new LocalDungeonState(Guid.NewGuid(), 1, ch.Id, LocalDungeonPhase.Ready, 350, [maze0.Id], maze0)
            {
                RunId = Guid.NewGuid(),
                Room = maze0BossRoom,
                ActorFirst = 402,
                Seed = 7
            };
            var rolledEpics = epicCatalog.Roll(syntheticRun, 423, dummyMonster, isNamed: false);
            Check.True(rolledEpics.Length is >= 2 and <= 3,
                $"100003305 phase-2 109016039 must roll 2..3 105/110 epic drops, got {rolledEpics.Length}");
        }

        // 2. 端到端 Host + Game 协议链路：C15 -> C16(Field7=1) -> N28(hellX/Y/Type) + N1774 -> C37 -> C45(1,0) -> N1774 + N29(HellPhase=1/2)
        //    -> 抢杀 Phase2 被拒 -> 杀小怪不清图 -> 杀 Phase1 领主不清图 -> 零归属 C39 杀 Phase2 109016039 爆装备+通关+N31
        //    -> C46 无卡结算 + Rechallenge(Allowed) -> C72 正常返回城镇。
        var startRoom = new LocalDungeonRoom(0, 0, 100008761u, [], Gates: 1);
        var bossMonsters = ImmutableArray.Create(
            new LocalDungeonMonster(109015610u, 140, 0, BlocksRoom: true),
            new LocalDungeonMonster(109015611u, 140, 0, BlocksRoom: true),
            new LocalDungeonMonster(109015605u, 140, 0, BlocksRoom: true) { HellPhase = 1 },
            new LocalDungeonMonster(LocalDungeonCombatRules.ArbitratorDropDummyCode, 140, 3, BlocksRoom: true) { HellPhase = 2 });
        var arbBossRoom = new LocalDungeonRoom(1, 0, 100008762u, bossMonsters, Gates: 4);
        var arbDef = new LocalDungeonDefinition(LocalDungeonCombatRules.ArbitratorDungeonId, 110, 0, 1, 0, startRoom)
        {
            Rooms = [startRoom, arbBossRoom],
            ResourceHash = hash,
            BasisLevel = 110,
            DisableClearReward = true,
            UsesOrdinaryRewards = true
        };

        var dropStub = new FixedArbitratorDropCatalog(hash, new LocalDungeonDropReward(0, epicItemTemplate, 12345u, 50));

        ICommandExecutor? execChain = null;
        var rootChain = new DelegateExecutor((cmd, ctx, ct) => cmd is SeedSessionCommand seed
            ? ValueTask.FromResult(new CommandEffect("Seed", new SeedRunOutcome(seed.Account, seed.Assets, seed.Run)))
            : execChain!.ExecuteAsync(cmd, ctx, ct));
        await using var session = new GameSession(32, rootChain);

        var f = await LocalGmGameTests.New("client110-arbitrator-100003305-e2e", owner: session.Id);
        var selected = f.Account.Selected! with
        {
            Level = 110,
            Gameplay = f.Account.Selected!.Gameplay with
            {
                Initialized = true,
                Progression = f.Account.Selected!.Gameplay.Progression with { Fatigue = 156 }
            }
        };
        using (var w = await f.Store.PrepareGameplayChangeAsync(f.Account, f.Assets, selected, f.Assets, default))
        { w.Commit(); f.Account = w.ProposedAccount; f.Assets = w.ProposedAssets; }

        var quests = new StaticQuestCatalog([]);
        ICommandExecutor chain = new FoundationExecutor();
        chain = new LocalDungeonExecutor(f.Store, new FixedArbitratorTownRoutes(), new FixedDungeonCatalog(arbDef), chain, f.Store, quests, clientDelegatedCombat: true);
        chain = new LocalRevivalExecutor(f.Store, chain);
        chain = new LocalDungeonCombatExecutor(f.Store, quests, new FixedProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true, drops: dropStub);
        chain = new LocalDungeonSettlementExecutor(f.Store, f.Store, chain);
        execChain = chain;

        var sent = new List<WirePacket>();
        var context = new RouteContext(session, (raw, _) =>
        {
            sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true
        };
        var registry = new RouteRegistry(Client110DungeonModule.Routes([], quests));
        ushort seq = 1;
        async Task<RouteResult> SendAsync(ushort opcode, byte[] body)
        {
            Check.True(registry.TryGet(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode), out var handler),
                $"Missing 110CN dungeon route op={opcode}");
            byte[] raw = PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, opcode, seq++, body);
            return await handler.HandleAsync(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ClientToServer), context, default);
        }

        await session.SubmitAsync(new SeedSessionCommand(f.Account, f.Assets, LocalDungeonState.Empty), default);

        // C15 开门 + C16(Field7=1) 进均衡仲裁者
        Check.Equal("LocalDungeonSelectorOpened", (await SendAsync(15, new byte[4])).Outcome);
        sent.Clear();
        var enterBody = new PacketWriter(21)
            .U32(LocalDungeonCombatRules.ArbitratorDungeonId)
            .U8(0).U16(0).U8(1).U8(0).U16(ushort.MaxValue).U32(0).U8(0).U32(0).U8(0)
            .Bytes();
        Check.Equal("LocalDungeonEntryStarted", (await SendAsync(16, enterBody)).Outcome);

        var activeRun = session.Snapshot.Get<LocalDungeonState>()!;
        byte expectedGrade = Client110DungeonModule.ArbitratorHellGrade(activeRun.Seed);
        Check.True(expectedGrade is 0 or 3 or 6, $"Arbitrator hell grade must be 0 (R), 3 (SR) or 6 (SSR), got {expectedGrade}");

        var n28 = sent.Single(p => p.Class == 0 && p.Opcode == 28);
        Check.Equal((byte)1, n28.Body[10]); // hellX = BossX = 1
        Check.Equal((byte)0, n28.Body[11]); // hellY = BossY = 0
        Check.Equal(expectedGrade, n28.Body[12]); // hellType = 3 or 6
        var n1774Enter = sent.Single(p => p.Class == 0 && p.Opcode == 1774);
        Check.Bytes([expectedGrade, expectedGrade], n1774Enter.Body);

        // C37 加载 (0,0) -> C45 移动到 (1,0) Boss 房
        Check.Equal("LocalDungeonLoaded", (await SendAsync(37, new byte[8])).Outcome);
        sent.Clear();
        byte[] moveBody = new byte[Client110DungeonPackets.MoveRoomRequestBytes];
        moveBody[0] = 1;
        moveBody[1] = 0;
        Check.Equal("LocalDungeonRoomStarted", (await SendAsync(45, moveBody)).Outcome);

        var n1774Boss = sent.Single(p => p.Class == 0 && p.Opcode == 1774);
        Check.Bytes([expectedGrade, expectedGrade], n1774Boss.Body);
        var n29Boss = sent.Single(p => p.Class == 0 && p.Opcode == 29);
        Check.True(n29Boss.Body.Length > 30, "Boss room N29 must serialize ordinary + HellPhase=1/2 monsters");

        Check.Equal("LocalDungeonLoaded", (await SendAsync(37, new byte[8])).Outcome);
        activeRun = session.Snapshot.Get<LocalDungeonState>()!;
        ushort first = LocalDungeonNavigation.ActorBase(activeRun);
        ushort mob0 = first;
        ushort mob1 = checked((ushort)(first + 1));
        ushort bossActor = checked((ushort)(first + 2));
        ushort dummyActor = checked((ushort)(first + 3));

        static byte[] ZeroOwnerC39(ushort actor)
        {
            byte[] body = new byte[74];
            BinaryPrimitives.WriteUInt32LittleEndian(body, actor);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), ushort.MaxValue);
            return body;
        }
        static byte[] PlayerC39(ushort actor, ushort playerId)
        {
            byte[] body = new byte[74 + 14];
            BinaryPrimitives.WriteUInt32LittleEndian(body, actor);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), playerId);
            body[30] = 1;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(31), 0);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(33), playerId);
            return body;
        }

        // 负例：Phase1 领主未死时抢先上报 Phase2 掉落假人死亡必须被拒
        var premature = await SendAsync(39, ZeroOwnerC39(dummyActor));
        Check.Equal("LocalDungeonCombatRejected", premature.Outcome);

        // 打完全部普通小怪：绝不可提前判通关
        Check.Equal("LocalDungeonCombatAccepted", (await SendAsync(39, PlayerC39(mob0, selected.Id))).Outcome);
        Check.Equal("LocalDungeonCombatAccepted", (await SendAsync(39, PlayerC39(mob1, selected.Id))).Outcome);
        Check.True(!session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared,
            "100003305 must NOT clear after killing ordinary HellPhase=0 mobs");

        // 击杀 Phase1 领主：仍未通关（等待天平柱 State 6 碎裂击杀 Phase2 109016039）
        Check.Equal("LocalDungeonCombatAccepted", (await SendAsync(39, PlayerC39(bossActor, selected.Id))).Outcome);
        Check.True(!session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared,
            "100003305 must NOT clear before Phase2 drop dummy 109016039 dies");

        // 天平柱 State 6 自动击杀 Phase2 109016039 (零归属 C39: owner=0xFFFF, rows=0)
        sent.Clear();
        var dummyRes = await SendAsync(39, ZeroOwnerC39(dummyActor));
        Check.True(dummyRes.Outcome == "LocalDungeonCombatAccepted", $"Expected LocalDungeonCombatAccepted, got {dummyRes.Outcome}: {dummyRes.Detail}");
        var clearedRun = session.Snapshot.Get<LocalDungeonState>()!;
        Check.True(clearedRun.DungeonCleared, "Phase2 109016039 cleanup death must commit DungeonCleared");
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 31), "Phase2 109016039 clear must emit N31");
        int expectedFirstGauge = LocalArbitratorGaugeRules.ComputeGain(clearedRun.Seed);
        Check.Equal(expectedFirstGauge, session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.ArbitratorGauge);
        var n2441First = sent.Single(p => p.Class == 0 && p.Opcode == Client110AdvancedDungeonPackets.ArbitratorGaugeNoticeOpcode);
        Check.Equal((uint)expectedFirstGauge, BinaryPrimitives.ReadUInt32LittleEndian(n2441First.Body));
        var n38Dummy = sent.Single(p => p.Class == 0 && p.Opcode == 38);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(n38Dummy.Body.AsSpan(2, 2)));
        Check.True(clearedRun.GroundDrops.Values.Any(d => d.Reward.Template?.TemplateId == epicItemTemplate.TemplateId),
            "Phase2 109016039 cleanup death must roll ground epic drop (noDrops=false)");

        // C46 无卡结算：自动补建结算入口，回 N34 + N37 + N35(WithoutCards) + N36 + Rechallenge(Allowed)
        sent.Clear();
        byte[] c46Body = new byte[42];
        c46Body[10] = 5;
        Check.Equal("LocalDungeonSettlementCompleted", (await SendAsync(46, c46Body)).Outcome);
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 34), "100003305 C46 must emit N34");
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 37), "100003305 C46 must emit N37");
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 35), "100003305 C46 must emit N35(WithoutCards)");
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 36), "100003305 C46 must emit N36");
        var rechallenge = sent.Single(p => p.Class == 0 && p.Opcode == LocalDungeonSettlementPackets.RechallengeNotification);
        Check.Bytes(LocalDungeonSettlementPackets.Rechallenge(allowed: true, fatigueUnavailable: false), rechallenge.Body);

        // C72 预览 (action=2) + 确认再次挑战 (action=1, option=0)
        sent.Clear();
        Check.Equal("LocalDungeonSettlementChoicePreview", (await SendAsync(72, [2, 0, 1])).Outcome);
        Check.Equal("LocalDungeonSettlementExited", (await SendAsync(72, [1, 0])).Outcome);
        Check.Equal(LocalDungeonPhase.Idle, session.Snapshot.Get<LocalDungeonState>()!.Phase);
    }

    private static async Task Client110PetRuntimeClockAndEntrySaveFastPath()
    {
        // 1. Verify RememberCommittedEntrySave updates cached account phase/revision and clears on deselect.
        var dummyLease = MySqlWriteLease.CreateForUnitTest(new MySqlConnectionFactory(
            "Server=127.0.0.1;Port=3306;Database=dummy;User ID=u;Password=p;SslMode=Required",
            "dummy",
            Guid.NewGuid()));
        var fastStore = new MySqlStateStore(dummyLease, fastRuntimePath: true);
        string hash = new('E', 64);
        var ownerId = Guid.NewGuid();
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 1000, ["mp_max"] = 1000, ["strength"] = 100, ["vitality"] = 100,
            ["intelligence"] = 100, ["spirit"] = 100, ["fire_resistance"] = 0, ["water_resistance"] = 0,
            ["dark_resistance"] = 0, ["light_resistance"] = 0, ["inventory_limit"] = 10000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 10000
        }.ToImmutableDictionary());
        var baseProfile = new LocalGameplayProfile(
            [new LocalLearnedSkill(1, 5, 0)],
            new LocalProgressionState(0, 50, 0, 0, 100, 156, 20261127, 10000, 10000),
            LocalQuestState.Empty,
            Initialized: true);
        var ch = new LocalCharacter(11, 0, "FastHero", 14, 110, 1_795_660_000, 20, stats, 168, 0, 881, 255, 1, 0, hash)
        {
            Gameplay = baseProfile
        };
        var accSelected = new LocalAccountSnapshot("cloud:9", ownerId, 3, LocalEntryPhase.Selected, [ch], ch, 4);
        var receiptGen = ImmutableArray.CreateRange(System.Security.Cryptography.SHA256.HashData([9, 8, 7]));
        var receiptMemo = new MySqlStateStore.ReceiptJson(11, 2, 0, new('0', 64), ImmutableDictionary<string, LocalRewardReceipt>.Empty, [], 130)
        {
            Generation = receiptGen,
            PrefixGeneration = receiptGen
        };
        var assets = new LocalAssetsSnapshot(ownerId, 3, 11, 20, [])
        {
            Gold = 5000,
            Cera = accSelected.Cera,
            Mileage = accSelected.Mileage,
            Summer2021 = accSelected.Summer2021,
            AccountRevision = accSelected.AssetRevision,
            ReceiptStoreSnapshot = receiptMemo
        };
        fastStore.RememberCommittedSnapshot(accSelected, assets);
        Check.True(fastStore.HasCommittedSnapshot("cloud:9", 11));
        var accTown = accSelected with { Phase = LocalEntryPhase.TownReady, Selected = ch with { Revision = 21 }, Characters = [ch with { Revision = 21 }] };
        fastStore.RememberCommittedEntrySave(accTown);
        Check.True(fastStore.HasCommittedSnapshot("cloud:9", 11), "RememberCommittedEntrySave must keep snapshot cache warm across Selected->TownReady");
        fastStore.RememberCommittedEntrySave(accTown with { Phase = LocalEntryPhase.Exited, Selected = null });
        Check.True(!fastStore.HasCommittedSnapshot("cloud:9", 11), "Deselecting character must evict cached snapshot");

        // 2. Verify 110CN LocalPetCareExecutor keeps mode transitions in session memory (0 DB hits)
        //    and persists to DB only when integer satiety actually changes, without reverting after feeding.
        await using var f = await LocalGmGameTests.New("pet-runtime-clock", owner: ownerId);
        var petTpl = SpecialAssetsTests.Template(LocalSpecialItemKind.Pet, id: 100350001u) with { ResourceHash = hash };
        var petGrant = LocalGiftSpecialRewards.Pet(petTpl, DateTimeOffset.UtcNow, "Pet110");
        const string feedSource = "[name]\n`Feed`\n[grade]\n5\n[attach type]\n`[trade]`\n[rarity]\n1\n[weight]\n0\n[usable job]\n`[all]`\n[/usable job]\n[creature minimum level]\n1\n[stackable type]\n`[feed]` 1\n[cool time]\n10000\n[int data]\n300 -20 30\n[/int data]\n";
        var feedDef = LocalPetCareCatalog.ParseFeed(24, feedSource, hash);
        var grantedProfile = LocalSpecialAssetsRules.PlanGrant(f.Account.Selected!.Gameplay with { Initialized = true }, [petGrant]);
        var grantedAssets = LocalAssetsRules.PlanGrant(f.Account, f.Assets, [LocalGiftBoxRules.Grant(feedDef.Source, 3, DateTimeOffset.UtcNow)]);
        using (var w = await f.Store.PrepareGameplayChangeAsync(f.Account, f.Assets, f.Account.Selected! with { Gameplay = grantedProfile }, grantedAssets, default))
        { w.Commit(); f.Account = w.ProposedAccount; f.Assets = w.ProposedAssets; }
        // Move granted pet into worn slot (3, 26) and move feed into consumable slot (7, 216).
        var grantedPet = f.Account.Selected!.Gameplay.SpecialAssets.Items.Single();
        var wornProfile = f.Account.Selected!.Gameplay with
        {
            SpecialAssets = f.Account.Selected!.Gameplay.SpecialAssets with
            {
                Items = [grantedPet with { Location = 3, Slot = 26 }]
            }
        };
        var feedItem = f.Assets.Items.Single(x => x.Template.TemplateId == 24);
        var movedAssets = LocalItemRules.WithItems(f.Assets, LocalItemRules.All(f.Assets).Select(x => x.InstanceId == feedItem.InstanceId ? x with { Location = 7, Slot = 216 } : x));
        using (var wEquip = await f.Store.PrepareGameplayChangeAsync(f.Account, f.Assets, f.Account.Selected! with { Gameplay = wornProfile }, movedAssets, default))
        { wEquip.Commit(); f.Account = wEquip.ProposedAccount; f.Assets = wEquip.ProposedAssets; }

        var careDef = new LocalPetCareDefinition(petTpl.TemplateId, hash, 999u, hash, 1, 50, 1, 100, 60, 360, 100, 10, hash);
        var catalog = new Client110TestPetCatalogWithFeed(careDef, feedDef);
        var countingStore = new CountingPetAssetsStore(f.Store);
        long nowMs = 1_700_000_000_000L;
        var executor = new LocalPetCareExecutor(countingStore, catalog, new FoundationExecutor(), clock: () => nowMs);
        var session = new GameSession(32, new DelegateExecutor((cmd, ctx, ct) => cmd is SeedSessionCommand seed
            ? ValueTask.FromResult(new CommandEffect("Seed", new SeedRunOutcome(seed.Account, seed.Assets, seed.Run)))
            : executor.ExecuteAsync(cmd, ctx, ct)));

        // Re-own f.Account to session.Id so LocalEntryRules.Owns passes.
        using (var wLogin = await f.Store.PrepareLoginAsync(session.Id, default))
        { wLogin.Commit(); f.Account = wLogin.Proposed; }
        using (var wSel = await f.Store.PrepareSaveAsync(f.Account, f.Account with { Phase = LocalEntryPhase.Selected, Selected = f.Account.Characters.Single() }, false, default))
        { wSel.Commit(); f.Account = wSel.Proposed; }
        f.Assets = await f.Store.ReadAssetsAsync(f.Account, default);

        var dummyRoom = new LocalDungeonRoom(0, 0, 1001, [new(10001u, 100, 1, true)], 0);
        var dummyDef = new LocalDungeonDefinition(100001u, 100, 0, 0, 0, dummyRoom) { ResourceHash = hash };
        var dungeonReady = new LocalDungeonState(f.Account.OwnerGuid, f.Account.Epoch, f.Account.Selected!.Id, LocalDungeonPhase.Ready, 1, [100001u], dummyDef)
        {
            RunId = Guid.NewGuid(),
            Room = dummyRoom,
            InitializedRooms = ImmutableHashSet.Create((dummyRoom.X, dummyRoom.Y))
        };

        // Step A: Selected (Paused) at t=0 -> 0 DB reads/writes, runtime clock recorded.
        await session.SubmitAsync(new SeedSessionCommand(f.Account, f.Assets, LocalDungeonState.Empty), default);
        var r0 = await session.SubmitAsync(new LocalPetClockCommand(false), default);
        Check.True(r0.Outcome is LocalPetCareOutcome { Apply: false });
        Check.Equal(0, countingStore.ReadCalls);
        Check.Equal(0, countingStore.PreparePetCareCalls);
        Check.True(session.Snapshot.Get<LocalPetRuntimeClockState>() is not null);

        // Step B: Enter TownReady (Recovering) at t+2s -> still 0 DB reads/writes.
        using (var wTown = await f.Store.PrepareSaveAsync(f.Account, f.Account with { Phase = LocalEntryPhase.TownReady }, false, default))
        { wTown.Commit(); f.Account = wTown.Proposed; }
        f.Assets = await f.Store.ReadAssetsAsync(f.Account, default);
        nowMs += 2_000L;
        await session.SubmitAsync(new SeedSessionCommand(f.Account, f.Assets, LocalDungeonState.Empty), default);
        var rTown = await session.SubmitAsync(new LocalPetClockCommand(false), default);
        Check.Equal(0, countingStore.ReadCalls);
        Check.Equal(0, countingStore.PreparePetCareCalls);

        // Step C: Enter loaded dungeon (Spending) at t+5s, then check at +20s (<30s half-point) -> still 0 DB reads/writes.
        nowMs += 3_000L;
        await session.SubmitAsync(new SeedSessionCommand(f.Account, f.Assets, dungeonReady with { Owner = f.Account.OwnerGuid, Epoch = f.Account.Epoch }), default);
        _ = await session.SubmitAsync(new LocalPetClockCommand(false), default);
        nowMs += 20_000L;
        _ = await session.SubmitAsync(new LocalPetClockCommand(false), default);
        Check.Equal(0, countingStore.ReadCalls);
        Check.Equal(0, countingStore.PreparePetCareCalls);

        // Step D: Cross 60s in dungeon (total spending 65s => 100 - 1.08 => integer 98) -> triggers exactly 1 DB write!
        nowMs += 45_000L;
        var rDrop = await session.SubmitAsync(new LocalPetClockCommand(false), default);
        var outcomeDrop = (LocalPetCareOutcome)rDrop.Outcome!;
        Check.True(outcomeDrop.Apply, "Integer satiety drop must commit to DB");
        Check.Equal(1, countingStore.PreparePetCareCalls);
        byte committedSatiety = outcomeDrop.Account.Selected!.Gameplay.SpecialAssets.Items.Single().Pet!.Satiety;
        Check.Equal((byte)98, committedSatiety);

        // Step E: Subsequent tick 5s later (still integer 98) -> 0 additional DB writes.
        nowMs += 5_000L;
        var rQuiet = await session.SubmitAsync(new LocalPetClockCommand(false), default);
        Check.True(!((LocalPetCareOutcome)rQuiet.Outcome!).Apply);
        Check.Equal(1, countingStore.PreparePetCareCalls);

        // Step F: Feeding pet via C44 restores persisted satiety to 100; subsequent clock tick must not revert to 98!
        nowMs += 5_000L;
        var rFeed = await session.SubmitAsync(new LocalPotionUseCommand(17, 216, 7, 0x3b72, 24), default);
        var feedOutcome = (LocalPotionOutcome)rFeed.Outcome!;
        Check.Equal(LocalPotionStatus.Used, feedOutcome.Result);
        Check.Equal(2, countingStore.PreparePetCareCalls);
        Check.Equal((byte)100, feedOutcome.Account.Selected!.Gameplay.SpecialAssets.Items.Single().Pet!.Satiety);
        nowMs += 5_000L;
        var rAfterFeed = await session.SubmitAsync(new LocalPetClockCommand(false), default);
        Check.True(!((LocalPetCareOutcome)rAfterFeed.Outcome!).Apply);
        Check.Equal((byte)100, session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SpecialAssets.Items.Single().Pet!.Satiety);
        Check.Equal(100d, session.Snapshot.Get<LocalPetRuntimeClockState>()!.Clocks.Values.Single().Clock.Baseline);
    }

    private static async Task Client110PerformanceCoalescedSendGameplayTailAndQuietEvents()
    {
        // 1. Default SendQueueCapacity is 256 so 111-frame C120 bursts never stall DispatchAsync on an 8-slot channel.
        var defaultOptions = new ServerOptions();
        Check.Equal(256, defaultOptions.SendQueueCapacity);

        // 2. Real TcpServer coalesced outbound send: a single handler enqueues 120 frames back-to-back;
        //    the client must receive all 120 frames in exact sequence order with zero corruption or stall.
        const int burstCount = 120;
        var routes = new RouteRegistry(
        [
            new KeyValuePair<RouteKey, IFrameHandler>(
                new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, 901),
                new CoalescedBurstFrameHandler(async (packet, ctx, ct) =>
                {
                    for (int i = 0; i < burstCount; i++)
                    {
                        byte[] body = new byte[4];
                        BinaryPrimitives.WriteInt32LittleEndian(body, i);
                        await ctx.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 902, packet.Sequence, body), ct);
                    }
                    return new RouteResult("BurstSent");
                }))
        ]);
        await using (var server = new TcpServer(
            new ServerOptions { ChannelPort = 0, GamePort = 0, SendQueueCapacity = 256 },
            routes,
            new NoopDiagnosticSink(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TcpServer>.Instance,
            () => new GameSession(16, new FoundationExecutor())))
        {
            await server.StartAsync(default);
            using var client = new System.Net.Sockets.TcpClient();
            await client.ConnectAsync(System.Net.IPAddress.Loopback, server.GamePort);
            var stream = client.GetStream();
            byte[] req = PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 901, 7, [1, 2, 3, 4]);
            await stream.WriteAsync(req);

            var acc = new FrameAccumulator(TransportKind.Game, PacketDirection.ServerToClient, WireRules.MaximumFrameBytes, 16384);
            var received = new List<int>(burstCount);
            byte[] buf = new byte[16384];
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (received.Count < burstCount)
            {
                int n = await stream.ReadAsync(buf, cts.Token);
                Check.True(n > 0, "Server closed before all coalesced burst frames arrived");
                foreach (byte[] frame in acc.Push(buf.AsSpan(0, n)))
                {
                    var decoded = PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient, WireRules.MaximumFrameBytes);
                    Check.Equal((ushort)902, decoded.Opcode);
                    Check.Equal((ushort)7, decoded.Sequence);
                    received.Add(BinaryPrimitives.ReadInt32LittleEndian(decoded.Body));
                }
            }
            Check.Equal(burstCount, received.Count);
            for (int i = 0; i < burstCount; i++)
                Check.Equal(i, received[i]);
        }

        // 3. MySqlStateStore.SerializeGameplay keeps SpecialAssets at the exact tail, preserves unknown root fields
        //    and Mailbox.RowsVersion=1, and keeps identical trailing SpecialAssets bytes across unrelated updates.
        var serializeMethod = typeof(MySqlStateStore).GetMethod(
            "SerializeGameplay",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic,
            [typeof(byte[]), typeof(LocalGameplayProfile), typeof(CancellationToken), typeof(bool)])
            ?? throw new InvalidOperationException("SerializeGameplay method missing");
        var avatarTemplate = new LocalSpecialTemplate(
            300001u, LocalSpecialItemKind.Avatar, 1, 0, 1, ushort.MaxValue, new string('C', 64));
        var specialState = new LocalSpecialAssetsState(
            [new LocalSpecialAsset(
                Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00"),
                avatarTemplate,
                1,
                0,
                new LocalItemAttributes(0, 0),
                ImmutableArray.Create(new byte[153]),
                Avatar: new LocalAvatarDetail(Guid.Parse("00ffeedd-ccbb-aa99-8877-665544332211"), [], [], 0))],
            TownDisplay: false)
        {
            AvatarExpansion = 8
        };
        var profileA = LocalGameplayProfile.Empty with
        {
            Initialized = true,
            SpecialAssets = specialState,
            Progression = LocalGameplayProfile.Empty.Progression with { Fatigue = 156, FatigueDay = 20261127 }
        };
        var profileB = profileA with
        {
            Progression = profileA.Progression with { Fatigue = 155, Experience = 12345 }
        };
        byte[] savedSeed = Encoding.UTF8.GetBytes("{\"Mailbox\":{\"RowsVersion\":1},\"UnknownReference\":{\"InstanceId\":\"00000000-0000-0000-0000-000000000000\"}}");
        byte[] bytesA = (byte[])serializeMethod.Invoke(null, [savedSeed, profileA, CancellationToken.None, false])!;
        byte[] bytesB = (byte[])serializeMethod.Invoke(null, [bytesA, profileB, CancellationToken.None, false])!;
        string jsonA = Encoding.UTF8.GetString(bytesA);
        string jsonB = Encoding.UTF8.GetString(bytesB);
        Check.True(jsonA.Contains("\"UnknownReference\"", StringComparison.Ordinal), "Unknown root field must be preserved");
        Check.True(jsonA.Contains("\"RowsVersion\":1", StringComparison.Ordinal), "Row mailbox marker must be preserved");
        int tailA = jsonA.IndexOf(",\"SpecialAssets\":{", StringComparison.Ordinal);
        int tailB = jsonB.IndexOf(",\"SpecialAssets\":{", StringComparison.Ordinal);
        Check.True(tailA > 1 && tailB > 1, "SpecialAssets must appear as trailing property");
        Check.Equal(jsonA[tailA..], jsonB[tailB..]);
        using (var headDocA = System.Text.Json.JsonDocument.Parse(jsonA[..tailA] + "}"))
        using (var headDocB = System.Text.Json.JsonDocument.Parse(jsonB[..tailB] + "}"))
        {
            Check.Equal(System.Text.Json.JsonValueKind.Object, headDocA.RootElement.ValueKind);
            Check.Equal(System.Text.Json.JsonValueKind.Object, headDocB.RootElement.ValueKind);
            Check.True(!headDocA.RootElement.TryGetProperty("SpecialAssets", out _));
            Check.True(headDocA.RootElement.TryGetProperty("UnknownReference", out _));
        }

        // 4. AssetIdentityLookup trigger uses _binary SpecialAssets tail short-circuit with JSON_VALID fallback.
        var guardsField = typeof(MySqlSchemaMigrations).GetField("AssetIdentityGuards",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("AssetIdentityGuards field missing");
        var guards = (Array)guardsField.GetValue(null)!;
        string? trigger5Update = null;
        foreach (object guard in guards)
        {
            string name = (string)guard.GetType().GetProperty("Name")!.GetValue(guard)!;
            if (name == "next_asset_identity_5_update")
                trigger5Update = (string)guard.GetType().GetProperty("Statement")!.GetValue(guard)!;
        }
        Check.True(trigger5Update is not null, "next_asset_identity_5_update must be defined");
        Check.True(trigger5Update!.Contains("_binary ',\"SpecialAssets\":{'", StringComparison.Ordinal));
        Check.True(trigger5Update.Contains("JSON_VALID(old_head) AND JSON_VALID(new_head)", StringComparison.Ordinal));

        // 5. TcpServer routine-success log filter silences noisy movement/combat/pickup successes while preserving errors/rejections/deliveries.
        var connType = typeof(TcpServer).GetNestedType("Connection", System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("TcpServer.Connection type missing");
        var quietMethod = connType.GetMethod("IsQuietRoutineSuccessEvent", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("IsQuietRoutineSuccessEvent method missing");
        bool IsQuiet(ushort? op, string outcome, string? detail)
            => (bool)quietMethod.Invoke(null, [op, outcome, detail])!;
        Check.True(IsQuiet(35, "LocalEntryPositionSaved", "{}"));
        Check.True(IsQuiet(39, "Client110DungeonCombatAccepted", "{}"));
        Check.True(IsQuiet(43, "LocalDungeonPickupAccepted", null));
        Check.True(IsQuiet(18, "Client110DiscardSkillMaterialConsumed", "{}"));
        Check.True(IsQuiet(18, "Client110DiscardEquipmentMaterialConsumed", "{}"));
        Check.True(IsQuiet(18, "Client110DiscardReplayed", "{}"));
        Check.True(IsQuiet(623, "DispatchCompleted", "{\"Result\":\"LocalEntryMotionSaved\",\"Reason\":null,\"QueuedPackets\":0}"));
        Check.True(!IsQuiet(18, "Client110DiscardRejected", "{}"));
        Check.True(!IsQuiet(18, "Client110DiscardInventoryDiscarded", "{}"));
        Check.True(!IsQuiet(35, "Client110LegionRewardDelivery", "{}"));
        Check.True(!IsQuiet(35, "Client110TownStateRestored", "Real C35"));
        Check.True(!IsQuiet(39, "DispatchCompleted", "{\"Result\":\"LocalDungeonRejected\",\"Reason\":\"bad\",\"QueuedPackets\":1}"));
        Check.True(!IsQuiet(120, "DispatchCompleted", "{\"Result\":\"LocalEntryTownEntered\",\"Reason\":null,\"QueuedPackets\":111}"));
        Check.True(!IsQuiet(27, "Client110LotteryFailed", "invalid slot"));

        // 6. RouteContext.TrySendBatchChunked splits >24-frame / >32KB cross-player bursts so TcpServer's 32-frame TryQueueBatchCore never throws.
        await using var chunkSession = new GameSession(8, new DelegateExecutor((_, _, _) => throw new NotSupportedException()));
        var batchSizes = new List<int>();
        var deliveredIds = new List<byte>();
        bool failSecondBatch = false;
        var chunkCtx = new RouteContext(chunkSession, (_, _) => ValueTask.CompletedTask, (_, _) => ValueTask.CompletedTask)
        {
            TrySendBatch = (frames, guard) =>
            {
                if (frames.Count > 32)
                    throw new ArgumentOutOfRangeException(nameof(frames));
                if (!guard())
                    return false;
                if (failSecondBatch && batchSizes.Count == 1)
                    return false;
                batchSizes.Add(frames.Count);
                foreach (var f in frames)
                    deliveredIds.Add(f[0]);
                return true;
            }
        };
        var burst60 = Enumerable.Range(0, 60).Select(i => new byte[] { (byte)i, 0xAA, 0xBB }).ToList();
        Check.True(chunkCtx.TrySendBatchChunked(burst60, () => true), "60-frame burst must succeed via chunked TrySendBatch");
        Check.Equal(3, batchSizes.Count);
        Check.Equal(24, batchSizes[0]);
        Check.Equal(24, batchSizes[1]);
        Check.Equal(12, batchSizes[2]);
        Check.Equal(60, deliveredIds.Count);
        Check.True(deliveredIds.SequenceEqual(Enumerable.Range(0, 60).Select(i => (byte)i)), "Chunked batches must preserve exact frame order");

        batchSizes.Clear();
        deliveredIds.Clear();
        var bigByteBurst = Enumerable.Range(0, 5).Select(i => { var b = new byte[12000]; b[0] = (byte)i; return b; }).ToList();
        Check.True(chunkCtx.TrySendBatchChunked(bigByteBurst, () => true), "Byte-heavy burst must split below 32KB per batch");
        Check.Equal(3, batchSizes.Count); // 24KB + 24KB + 12KB
        Check.True(deliveredIds.SequenceEqual(new byte[] { 0, 1, 2, 3, 4 }));

        batchSizes.Clear();
        failSecondBatch = true;
        Check.True(!chunkCtx.TrySendBatchChunked(burst60, () => true), "Chunked send must stop immediately when a recipient batch fails");
        Check.Equal(1, batchSizes.Count);
    }

    private sealed class CoalescedBurstFrameHandler(Func<WirePacket, RouteContext, CancellationToken, ValueTask<RouteResult>> handle) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => handle(packet, context, token);
    }

    private sealed class NoopDiagnosticSink : IDiagnosticSink
    {
        public ValueTask RecordAsync(FrameTrace trace, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class Client110TestPetCatalogWithFeed(LocalPetCareDefinition pet, LocalPetFeedDefinition feed) : ILocalPetCareCatalog
    {
        public bool IsClient110 => true;
        public LocalPetCareDefinition? GetPet(uint template) => template == pet.TemplateId ? pet : null;
        public LocalPetFeedDefinition? GetFeed(uint template) => template == feed.Source.TemplateId ? feed : null;
    }

    private sealed class CountingPetAssetsStore(ILocalAssetsStore inner) : ILocalAssetsStore
    {
        public int ReadCalls { get; private set; }
        public int PreparePetCareCalls { get; private set; }
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
        { ReadCalls++; return inner.ReadAssetsAsync(expected, token); }
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot? previous, CancellationToken token)
        { ReadCalls++; return inner.ReadAssetsAsync(expected, previous, token); }
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => inner.PrepareAssetsAsync(expected, before, next, token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, CancellationToken token)
            => inner.PrepareGameplayChangeAsync(expected, before, nextCharacter, next, token);
        public ValueTask<IPreparedLocalAssetsWrite> PreparePetCareAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalPetCarePlan plan, CancellationToken token)
        { PreparePetCareCalls++; return inner.PreparePetCareAsync(expected, before, plan, token); }
    }

    private sealed class FixedArbitratorTownRoutes : ILocalTownRoutes
    {
        public bool IsRoom(ushort town, ushort area) => false;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => true;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => true;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => null;
        public int? DungeonGate(ushort town, ushort area) => 350;
    }

    private sealed class FixedArbitratorDropCatalog(string hash, LocalDungeonDropReward reward) : ILocalDungeonDropCatalog
    {
        public string Hash { get; } = hash;
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run, ushort actor, LocalDungeonMonster monster)
            => LocalDungeonCombatRules.IsArbitratorDropDummy(run.Definition, monster) ? [reward] : [];
    }

    private sealed record SeedSessionCommand(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalDungeonState Run) : SessionCommand;

    private sealed class Client110TestPetCatalog(LocalPetCareDefinition pet) : ILocalPetCareCatalog
    {
        public bool IsClient110 => true;
        public LocalPetCareDefinition? GetPet(uint template) => template == pet.TemplateId ? pet : null;
        public LocalPetFeedDefinition? GetFeed(uint template) => null;
    }

    private static Task MySqlRowMailboxPreservesExactGameplayJsonAndDoublePrecision()
    {
        // 1. 校验 Snapshot/Selected/Death 投影 SQL 全部通过原样 c.gameplay_json + 独立行级邮箱列读取，绝不经 MySQL JSON_SET 重写 gameplay_json
        string rowSql = MySqlStateStore.MailboxRowPayloadSql(offer: "mh.payload=@known");
        Check.True(rowSql.Contains("JSON_OBJECT(", StringComparison.Ordinal), "MailboxRowPayloadSql must aggregate row mailbox payload independently");
        Check.True(!rowSql.Contains("gameplay_json", StringComparison.OrdinalIgnoreCase), "MailboxRowPayloadSql must not touch gameplay_json");

        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        foreach (string fieldName in new[] { "SnapshotProjectionSql", "SelectedSnapshotProjectionSql", "DeathProjectionSql" })
        {
            string sql = (string)typeof(MySqlStateStore).GetField(fieldName, flags)!.GetValue(null)!;
            Check.True(!sql.Contains("JSON_SET(", StringComparison.OrdinalIgnoreCase), $"{fieldName} must not pass gameplay_json through MySQL JSON_SET");
            Check.True(sql.Contains(",c.gameplay_json,", StringComparison.Ordinal), $"{fieldName} must select raw c.gameplay_json");
            Check.True(!sql.Contains("JSON_REMOVE(", StringComparison.OrdinalIgnoreCase));
            Check.True(!sql.Contains("CONVERT(c.gameplay_json", StringComparison.OrdinalIgnoreCase));
            Check.True(!sql.Contains("SHA2(c.gameplay_json", StringComparison.OrdinalIgnoreCase));
            Check.True(sql.Contains("'Mails',JSON_OBJECT('Rows'", StringComparison.Ordinal), $"{fieldName} must select independent row-mailbox column");
        }

        // 2. 复现线上 cloud:4 故障场景：宠物 SatietyClock.Baseline = 63.445750000000004 (17位 IEEE-754 double)
        const double exactBaseline = 63.445750000000004d;
        const double truncatedByMySqlJsonSet = 63.44575d;
        Check.True(exactBaseline != truncatedByMySqlJsonSet, "Baseline must differ by 1 ULP from MySQL JSON_SET truncated form");

        var petTemplate = new LocalSpecialTemplate(1000001, LocalSpecialItemKind.Pet, 26, 0, 1, ushort.MaxValue, new string('A', 64));
        var petClock = new LocalPetSatietyClock(Guid.NewGuid(), 36, 1_795_765_727_025L, exactBaseline,
            LocalPetClockMode.Recovering, 60, 360, 100, new string('B', 64));
        var petDetail = new LocalPetDetail(Guid.NewGuid(), 1, "Pet", 1, 0, 63, 0, 0, 0, 0, 0) { SatietyClock = petClock };
        var petAsset = new LocalSpecialAsset(Guid.NewGuid(), petTemplate, 3, 26, new LocalItemAttributes(1, 0),
            ImmutableArray.Create(new byte[153]), Pet: petDetail);
        var baseProfile = LocalGameplayProfile.Empty with
        {
            Initialized = true,
            SpecialAssets = new LocalSpecialAssetsState([petAsset])
        };

        var mailItem = new LocalItemTemplate(490713551, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, new string('C', 64))
        {
            PvfGiftItem = true,
            WeaponQualification = LocalWeaponQualification.None
        };
        var letter = new LocalMail(5614091082012997338L, "gm-mail:test", new string('F', 64), "S7 GM", "GM", "body", 0, 1_795_764_205u,
            [new LocalMailAttachment(1001L, new LocalItemAsset(Guid.NewGuid(), mailItem, 10, 0, 65, new(0, 0), ImmutableArray.Create(new byte[119]), []), false)],
            false, false, false);

        string rawGameplayJson = System.Text.Json.JsonSerializer.Serialize(baseProfile);
        string rowMailboxJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            Mails = new { Rows = new object[] { new object[] { 0u, "353631", letter } } },
            DeliveryReceipts = new Dictionary<string, LocalMailDeliveryReceipt>(),
            ClaimTransfers = new Dictionary<long, LocalMailTransferReceipt>(),
            ExpiredDiscards = new Dictionary<long, LocalMailExpiredDiscardReceipt>()
        });

        var factory = new MySqlConnectionFactory(
            "Server=127.0.0.1;Port=3306;Database=dnf100_cloud;User ID=dnf100_runtime;Password=test;SslMode=Required",
            "dnf100_cloud",
            Guid.NewGuid());
        var store = new MySqlStateStore(MySqlWriteLease.CreateForUnitTest(factory), fastRuntimePath: true);

        // 冷读路径（原样 gameplay_json + 独立行级邮箱列）与热读缓存路径（原样 gameplay_json + offered 邮箱）必须严格相等
        var coldBase = store.ReadGameplayJson(rawGameplayJson, rowMailbox: false);
        var coldMailbox = store.ReadRowMailbox(rowMailboxJson);
        var coldProfile = coldBase with { Mailbox = coldMailbox };

        var warmBase = store.ReadGameplayJson(rawGameplayJson, rowMailbox: false);
        var warmProfile = warmBase with { Mailbox = coldMailbox };

        Check.Equal(1, coldProfile.Mailbox.Mails.Length);
        Check.Equal(exactBaseline, coldProfile.SpecialAssets.Items[0].Pet!.SatietyClock!.Baseline);
        Check.True(LocalItemRules.SameProfile(coldProfile, warmProfile),
            "Cold row-mailbox read and offered-mailbox read must satisfy LocalItemRules.SameProfile for 17-digit doubles");

        // 反向断言：若模拟旧版 MySQL JSON_SET 将 Baseline 截断为 63.44575，SameProfile 必然失配（正是线上 C4 LeaseLost 根因）
        var truncatedProfile = coldProfile with
        {
            SpecialAssets = new LocalSpecialAssetsState([
                petAsset with { Pet = petDetail with { SatietyClock = petClock with { Baseline = truncatedByMySqlJsonSet } } }
            ])
        };
        Check.True(!LocalItemRules.SameProfile(truncatedProfile, warmProfile),
            "Control check: 1-ULP truncated baseline must fail SameProfile");
        return Task.CompletedTask;
    }

    private static async Task SharedDungeonProjectionQueuesChunkLargeFrameBursts()
    {
        var foundation = new FoundationExecutor();
        await using var session = new GameSession(8, new DelegateExecutor((cmd, ctx, ct) => cmd is SeedSessionCommand seed
            ? ValueTask.FromResult(new CommandEffect("Seed", new SeedRunOutcome(seed.Account, seed.Assets, seed.Run)))
            : foundation.ExecuteAsync(cmd, ctx, ct)));
        var batchSizes = new List<int>();
        var context = new RouteContext(session, (_, _) => ValueTask.CompletedTask, (_, _) => ValueTask.CompletedTask)
        {
            TrySendBatch = (frames, _) =>
            {
                if (frames.Count is 0 or > 32)
                    throw new ArgumentOutOfRangeException(nameof(frames));
                batchSizes.Add(frames.Count);
                return true;
            }
        };
        var burst = Enumerable.Range(0, 45).Select(i => new byte[] { (byte)i, 1, 2, 3 }).ToArray();
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        Func<bool> guard = static () => true;

        foreach (var hostType in new[] { typeof(LocalPartyDungeonHost), typeof(LocalEvildomChallengeHost), typeof(LocalEvildomWarHost) })
        {
            batchSizes.Clear();
            var queueMethod = hostType.GetMethod("Queue", flags)!;
            queueMethod.Invoke(null, [context, (IReadOnlyList<byte[]>)burst, guard]);
            Check.Equal(45, batchSizes.Sum());
            Check.True(batchSizes.Count >= 2 && batchSizes.All(n => n is > 0 and <= 24),
                $"{hostType.Name}.Queue must chunk 45 frames into <=24-frame batches");
        }
    }

    private static Task Client110PortableTextureConverterAllowsLv105And110ArmorWhileKeeping100CapStrict()
    {
        static string VoucherStk(int maxLevel) => $"""
            [name]
            `一次性材质转换器`
            [explain]
            `材质转换`
            [flavor text]
            `test`
            [grade]
            1
            [rarity]
            2
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [icon]
            `Item/stackable/consumption_cn.img` 1828
            [stackable type]
            `[town and dungeon]` 0
            [move wav]
            `IRON_TOUCH`
            [action type]
            `[portable texture change]` 0 30
            [/action type]
            [check usable itemlevel]
            1 {maxLevel}
            [action usable place]
            `[village]` `[seria room]` `[dont use assult]`
            [/action usable place]
            """;

        const string texEtc = """
            [group]
            [input]
            100051200
            [output]
            100051200 100051201 100051202 100051203 100051204
            [/output]
            [/group]
            [cost]
            [texture]
            0
            [material]
            0 50000 1000 10
            [/material]
            [/cost]
            [cost]
            [texture]
            1
            [material]
            0 50000 1000 10
            [/material]
            [/cost]
            [cost]
            [texture]
            2
            [material]
            0 50000 1000 10
            [/material]
            [/cost]
            [cost]
            [texture]
            3
            [material]
            0 50000 1000 10
            [/material]
            [/cost]
            [cost]
            [texture]
            4
            [material]
            0 50000 1000 10
            [/material]
            [/cost]
            """;
        var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["stackable/cash/chn_490713551.stk"] = VoucherStk(100),
            ["stackable/cash/chn_490022986.stk"] = VoucherStk(105)
        };
        var indices = new Dictionary<string, IReadOnlyDictionary<long, string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["equipment"] = new Dictionary<long, string>(),
            ["stackable"] = new Dictionary<long, string>
            {
                [490713551] = "stackable/cash/chn_490713551.stk",
                [490022986] = "stackable/cash/chn_490022986.stk"
            }
        };

        var catalog110 = LocalEquipmentCraftCatalog.Parse(texts, indices, ResourceBudgetPolicy.Client110);
        var dev100On110 = catalog110.FindPortableDevice(490713551u)!;
        var dev105On110 = catalog110.FindPortableDevice(490022986u)!;
        Check.Equal(110, dev100On110.MaximumTargetLevel);
        Check.Equal(110, dev105On110.MaximumTargetLevel);

        // 100 级基线必须严守原 1..100 契约
        var catalog100 = LocalEquipmentCraftCatalog.Parse(texts, indices, ResourceBudgetPolicy.Default100);
        var devOn100 = catalog100.FindPortableDevice(490713551u)!;
        Check.Equal(100, devOn100.MaximumTargetLevel);

        // 端到端验证：使用 490713551 对 Lv105 防具执行 C1538 材质转换，110CN 成功（消耗 1 个且不扣金币），100 级基线仍拒绝
        var (texGroups, texCosts) = LocalEquipmentCraftCatalog.ParseTextureRules(texEtc, new string('C', 64), isClient110: true);
        var craft110 = new PortableTextureCraftCatalog(catalog110, texGroups, texCosts);
        var craft100 = new PortableTextureCraftCatalog(catalog100, texGroups, texCosts);

        var armor105 = new LocalItemTemplate(100051200, LocalItemKind.Equipment, 9, 64, 14, 1, 28, 105, ushort.MaxValue, new string('A', 64))
        { WornSlotIsNative = true, WeaponQualification = LocalWeaponQualification.None };
        var armor105Out = new LocalItemTemplate(100051201, LocalItemKind.Equipment, 9, 64, 14, 1, 28, 105, ushort.MaxValue, new string('B', 64))
        { WornSlotIsNative = true, WeaponQualification = LocalWeaponQualification.None };
        var voucherTpl = new LocalItemTemplate(490713551, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, dev100On110.ResourceHash)
        { PvfGiftItem = true, WeaponQualification = LocalWeaponQualification.None };
        var itemCatalog = new StaticItemTemplateCatalog([armor105, armor105Out, voucherTpl]);

        var owner = Guid.NewGuid();
        var armorRaw = new byte[119];
        BinaryPrimitives.WriteUInt32LittleEndian(armorRaw.AsSpan(2), armor105.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(armorRaw.AsSpan(6), 12345);
        BinaryPrimitives.WriteUInt16LittleEndian(armorRaw.AsSpan(11), 28);
        var armorRow = new LocalItemAsset(Guid.NewGuid(), armor105, 1, 3, 14, new(12345, 28), [.. armorRaw], []);
        var voucherRaw = new byte[119];
        BinaryPrimitives.WriteUInt32LittleEndian(voucherRaw.AsSpan(2), voucherTpl.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(voucherRaw.AsSpan(6), 5);
        var voucherRow = new LocalItemAsset(Guid.NewGuid(), voucherTpl, 5, 0, 65, new(0, 0), [.. voucherRaw], []);
        var ch = new LocalCharacter(6, 0, "剑宗", 14, 110, 100, 10, new(ImmutableDictionary<string, long>.Empty), 38, 1, 561, 234, 5, 0, new string('E', 64))
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = LocalProgressionState.Empty with { Hp = 1000 }
            },
            Worn = [armorRow]
        };
        var account = new LocalAccountSnapshot("cloud:1", owner, 1, LocalEntryPhase.TownReady, [ch], ch);
        var assets = LocalItemRules.WithItems(
            new LocalAssetsSnapshot(owner, 1, 6, 10, []) { Gold = 1000 },
            [armorRow, voucherRow]);

        var cmd = new LocalEquipmentCraftCommand(1, LocalEquipmentCraftMethod.Texture, 3, 14, 0, Selection: 1) { PortableTemplateId = 490713551 };
        Check.Throws<InvalidDataException>(() => LocalEquipmentCraftRules.Plan(account, assets, cmd, craft100, itemCatalog, 0));

        var plan = LocalEquipmentCraftRules.Plan(account, assets, cmd, craft110, itemCatalog, 0);
        Check.True(plan.Result.Succeeded, "110CN portable texture voucher 490713551 must convert Lv105 armor");
        Check.Equal(1000L, plan.Assets.Gold);
        Check.Equal(100051201u, LocalItemRules.All(plan.Assets).Single(x => x.Location == 3 && x.Slot == 14).Template.TemplateId);
        Check.Equal(4u, LocalItemRules.All(plan.Assets).Single(x => x.Location == 0 && x.Slot == 65).Count);
        return Task.CompletedTask;
    }

    private sealed class PortableTextureCraftCatalog(
        LocalEquipmentCraftCatalog inner,
        ImmutableDictionary<uint, LocalEquipmentTextureDefinition> textures,
        ImmutableDictionary<byte, LocalEquipmentTextureCost> costs) : ILocalEquipmentCraftCatalog
    {
        public LocalEquipmentTextureDefinition? FindTexture(uint template) => textures.GetValueOrDefault(template);
        public LocalEquipmentTextureCost QuoteTexture(byte texture) => costs[texture];
        public LocalEquipmentPortableDefinition? FindPortableDevice(uint template) => inner.FindPortableDevice(template);
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint template) => null;
        public LocalEquipmentEnchantDefinition? FindEnchant(uint template) => null;
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition e, byte l, LocalEquipmentCraftMethod m) => throw new NotImplementedException();
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition e, byte l) => throw new NotImplementedException();
        public void RequireAccess(LocalCharacter c, LocalEquipmentCraftCommand cmd) => inner.RequireAccess(c, cmd);
    }

    private sealed class StaticItemTemplateCatalog(IEnumerable<LocalItemTemplate> items) : ILocalItemTemplates
    {
        private readonly Dictionary<uint, LocalItemTemplate> _map = items.ToDictionary(x => x.TemplateId);
        public LocalItemTemplate? Get(uint id) => _map.GetValueOrDefault(id);
    }

    private static Task Client110CustomOptionEquipmentMaterialConsumeUsesSharedSlotsAndKeeps100CapStrict()
    {
        var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["etc/newrandomoption/newrandomoption.lst"] = """
                55014 `NewRandomOption/Random/Proper_Arbitrator/NewRandomOption_R_55014.etc`
                50215 `NewRandomOption/Random/Proper/NewRandomOption_R_50215.etc`
                251 `NewRandomOption/wrist/NewRandomOption_P_251.etc`
                """,
            ["etc/newrandomoption/NewRandomOption/Random/Proper_Arbitrator/NewRandomOption_R_55014.etc"] = """
                [parameter]
                [if]
                [attack success]
                1
                [/if]
                [then]
                [target]
                `myself` -1
                [consume item]
                3037 1
                [/then]
                [/parameter]
                """,
            ["etc/newrandomoption/NewRandomOption/Random/Proper/NewRandomOption_R_50215.etc"] = """
                [parameter]
                [then]
                [consume item]
                3037 5
                [target]
                `myself` -1
                [/then]
                [/parameter]
                """,
            ["etc/newrandomoption/NewRandomOption/wrist/NewRandomOption_P_251.etc"] = """
                [parameter]
                [then]
                [consume item]
                3035 3
                [/then]
                [/parameter]
                """
        };
        var indices = new Dictionary<string, IReadOnlyDictionary<long, string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["equipment"] = ImmutableDictionary<long, string>.Empty
        };
        var commerce110 = LocalCommerceCatalog.Parse(texts, indices, ResourceBudgetPolicy.Client110);
        var commerce100 = LocalCommerceCatalog.Parse(texts, indices, ResourceBudgetPolicy.Default100);
        Check.True(commerce110.IsClient110EquipmentMaterials);
        Check.True(commerce110.AllowsEquipmentOptionMaterial(55014, 3037, 1));
        Check.True(commerce110.AllowsEquipmentOptionMaterial(50215, 3037, 5));
        Check.True(commerce110.AllowsEquipmentOptionMaterial(251, 3035, 3));
        Check.True(!commerce110.AllowsEquipmentOptionMaterial(55014, 3037, 2));
        Check.True(!commerce100.IsClient110EquipmentMaterials);
        Check.True(!commerce100.AllowsEquipmentOptionMaterial(55014, 3037, 1));

        // 协议层：100 级基线默认拒绝 3037x5 / 3035x3，110CN 显式放行 12 格共享材料
        Check.Throws<ProtocolException>(() => LocalInventoryDiscardPackets.EquipmentMaterialAccepted([new(3, 367, 3037, 5)]));
        Check.True(LocalInventoryDiscardPackets.EquipmentMaterialAccepted([new(3, 367, 3037, 5)], allowClient110SharedMaterial: true).Length > 0);
        Check.True(LocalInventoryDiscardPackets.EquipmentMaterialAccepted([new(3, 365, 3035, 3)], allowClient110SharedMaterial: true).Length > 0);

        // 端到端 Plan + ValidatePlan：穿戴带 55014/50215/251 的 105 级腕表扣除对应共享材料
        var wristTpl = new LocalItemTemplate(100313457, LocalItemKind.Equipment, 9, 64, 20, 1, 0, 105, ushort.MaxValue, new string('A', 64))
        { WornSlotIsNative = true, WeaponQualification = LocalWeaponQualification.None };
        var clearCubeTpl = new LocalItemTemplate(3037, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 100000, 0, 1, ushort.MaxValue, new string('B', 64))
        { WeaponQualification = LocalWeaponQualification.None };
        var blueCubeTpl = new LocalItemTemplate(3035, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 100000, 0, 1, ushort.MaxValue, new string('C', 64))
        { WeaponQualification = LocalWeaponQualification.None };
        var templates = new StaticItemTemplateCatalog([wristTpl, clearCubeTpl, blueCubeTpl]);

        var wristRaw = new byte[119];
        BinaryPrimitives.WriteUInt32LittleEndian(wristRaw.AsSpan(2), wristTpl.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(wristRaw.AsSpan(6), 12345);
        var wristRow = new LocalItemAsset(Guid.NewGuid(), wristTpl, 1, 3, 20,
            new LocalItemAttributes(12345, 0) { Epic110Options = new LocalEpic110OptionState(1000, 251, 50215, 0, 55014) },
            [.. wristRaw], []);

        static LocalItemAsset SharedStack(LocalItemTemplate tpl, ushort slot, uint count)
        {
            var raw = new byte[119];
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), tpl.TemplateId);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6), count);
            return new LocalItemAsset(Guid.NewGuid(), tpl, count, 0, slot, new(0, 0), [.. raw], []);
        }
        var clearRow = SharedStack(clearCubeTpl, 367, 50);
        var blueRow = SharedStack(blueCubeTpl, 365, 20);

        var owner = Guid.NewGuid();
        var ch = new LocalCharacter(6, 0, "剑宗", 14, 110, 100, 10, new(ImmutableDictionary<string, long>.Empty), 38, 1, 561, 234, 5, 0, new string('E', 64))
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = LocalProgressionState.Empty with { Hp = 1000 }
            },
            Worn = [wristRow]
        };
        var account = new LocalAccountSnapshot("cloud:1", owner, 1, LocalEntryPhase.TownReady, [ch], ch);
        var assets = LocalItemRules.WithItems(new LocalAssetsSnapshot(owner, 1, 6, 10, []), [wristRow, clearRow, blueRow]);
        var room = new LocalDungeonRoom(0, 0, 100, []);
        var dungeon = new LocalDungeonDefinition(10, 1, 0, 0, 0, room) { ResourceHash = new('D', 64) };
        var run = new LocalDungeonState(owner, 1, 6, LocalDungeonPhase.Ready, 0, [], dungeon)
        { RunId = Guid.NewGuid(), InitializedRooms = ImmutableHashSet.Create(((byte)0, (byte)0)) };
        var now = DateTimeOffset.UtcNow;

        var cat110 = new OptionMaterialCommerceAdapter(commerce110);
        var cat100 = new OptionMaterialCommerceAdapter(commerce100);

        // 100 级基线严格拒绝
        var req55014 = new LocalEquipmentMaterialConsumeCommand(1, 0, 0, 0, [new(3, 367, 3037, 1)]);
        Check.Throws<InvalidDataException>(() => LocalEquipmentMaterialConsumeRules.Plan(account, assets, req55014, run, templates, cat100, now));

        // 110CN：55014 (3037x1)、50215 (3037x5)、251 (3035x3) 全部通过 Plan + ValidatePlan
        var plan1 = LocalEquipmentMaterialConsumeRules.Plan(account, assets, req55014, run, templates, cat110, now);
        LocalEquipmentMaterialConsumeRules.ValidatePlan(account, assets, plan1, templates, cat110);
        Check.Equal(49u, LocalItemRules.All(plan1.Assets).Single(x => x.Slot == 367).Count);

        var req50215 = new LocalEquipmentMaterialConsumeCommand(2, 0, 0, 0, [new(3, 367, 3037, 5)]);
        var plan5 = LocalEquipmentMaterialConsumeRules.Plan(account, assets, req50215, run, templates, cat110, now);
        LocalEquipmentMaterialConsumeRules.ValidatePlan(account, assets, plan5, templates, cat110);
        Check.Equal(45u, LocalItemRules.All(plan5.Assets).Single(x => x.Slot == 367).Count);

        var req251 = new LocalEquipmentMaterialConsumeCommand(3, 0, 0, 0, [new(3, 365, 3035, 3)]);
        var planBlue = LocalEquipmentMaterialConsumeRules.Plan(account, assets, req251, run, templates, cat110, now);
        LocalEquipmentMaterialConsumeRules.ValidatePlan(account, assets, planBlue, templates, cat110);
        Check.Equal(17u, LocalItemRules.All(planBlue.Assets).Single(x => x.Slot == 365).Count);

        // 未声明的消耗数量（如 3037x7）必须拒绝
        var reqBad = new LocalEquipmentMaterialConsumeCommand(4, 0, 0, 0, [new(3, 367, 3037, 7)]);
        Check.Throws<InvalidDataException>(() => LocalEquipmentMaterialConsumeRules.Plan(account, assets, reqBad, run, templates, cat110, now));
        return Task.CompletedTask;
    }

    private static async Task Client110C217PacketErrorReportLogsRecentS2CWithoutDeductingGold()
    {
        // 1) Direct handler verification: 3B payload, 8B zero-padded payload, and short payload
        //    must all observe Client110PacketErrorObserved with full context, zero replies, and zero repair commands.
        int commandsSubmitted = 0;
        var session = new GameSession(16, new DelegateExecutor((_, _, _) =>
        {
            commandsSubmitted++;
            throw new InvalidOperationException("C217 packet error report must never submit repair commands");
        }));

        var owner = session.Id;
        var ch = new LocalCharacter(1, 0, "LiveHero110", 0, 110, 1, 6448, new(ImmutableDictionary<string, long>.Empty), 38, 1, 100, 100, 5, 0, new string('A', 64));
        var account = new LocalAccountSnapshot("cloud:3", owner, 266, LocalEntryPhase.TownReady, [ch], ch);
        var room = new LocalDungeonRoom(2, 0, 100008732u, []);
        var def = new LocalDungeonDefinition(100003297u, 110, 0, 0, 0, room) { Rooms = [room], ResourceHash = new('B', 64) };
        var dungeon = new LocalDungeonState(owner, 266, 1, LocalDungeonPhase.Ready, 0, [], def) { RunId = Guid.NewGuid(), Room = room };

        // Seed snapshot via a lightweight bootstrap session
        var seededSession = new GameSession(16, new DelegateExecutor((cmd, _, _) =>
        {
            if (cmd is LocalDungeonLoadedCommand)
                return ValueTask.FromResult(new CommandEffect("Seed", new SimpleSeedOutcome([account, dungeon])));
            commandsSubmitted++;
            throw new InvalidOperationException("C217 must never submit repair or mutation commands");
        }));
        await seededSession.SubmitAsync(new LocalDungeonLoadedCommand());

        var parts = Client110MallGiftModule.CreateBridgeParts(null, null, null, null, () => DateTimeOffset.UtcNow);
        var handler217 = parts.Commands[217];
        var sentFrames = new List<byte[]>();
        var recorded = new List<(string Outcome, string? Detail)>();
        var sampleRecent = new RecentOutboundFrameSummary[]
        {
            new(1, 43, 1, 24, false),
            new(0, 39, 19, 40, false),
            new(0, 14, 191, 208, false)
        };
        var ctx = new RouteContext(
            seededSession,
            (frame, _) => { sentFrames.Add(frame); return ValueTask.CompletedTask; },
            (outcome, detail) => { recorded.Add((outcome, detail)); return ValueTask.CompletedTask; })
        {
            Client110Bridge = true,
            RecentOutboundFrames = () => sampleRecent
        };

        // 1a) Exact 3B body: class=0, opcode=39
        var r1 = await handler217.HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 217, 89, false, [0, 39, 0], []),
            ctx, default);
        Check.Equal("Client110PacketErrorObserved", r1.Outcome);
        Check.Equal("class=0; opcode=39", r1.Detail);
        Check.Equal(0, sentFrames.Count);
        Check.Equal(0, commandsSubmitted);
        Check.Equal(1, recorded.Count);
        using (var doc = System.Text.Json.JsonDocument.Parse(recorded[0].Detail!))
        {
            var root = doc.RootElement;
            Check.Equal(0, root.GetProperty("ErrorClass").GetInt32());
            Check.Equal(39, root.GetProperty("ErrorOpcode").GetInt32());
            Check.Equal(1, root.GetProperty("Character").GetInt32());
            Check.Equal(6448L, root.GetProperty("Revision").GetInt64());
            Check.Equal(100003297u, root.GetProperty("Dungeon").GetUInt32());
            Check.Equal(100008732u, root.GetProperty("Map").GetUInt32());
            Check.Equal(2, root.GetProperty("RoomX").GetInt32());
            Check.Equal(0, root.GetProperty("RoomY").GetInt32());
            Check.Equal(3, root.GetProperty("RecentS2C").GetArrayLength());
            Check.Equal(14, root.GetProperty("RecentS2C")[2].GetProperty("Opcode").GetInt32());
            Check.Equal(191, root.GetProperty("RecentS2C")[2].GetProperty("PlainLength").GetInt32());
            Check.Equal(208, root.GetProperty("RecentS2C")[2].GetProperty("WireLength").GetInt32());
        }

        // 1b) 8B block-padded body (slot 217%14=7, bs=8): class=0, opcode=14
        recorded.Clear();
        var r2 = await handler217.HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 217, 90, false, [0, 14, 0, 0, 0, 0, 0, 0], []),
            ctx, default);
        Check.Equal("Client110PacketErrorObserved", r2.Outcome);
        Check.Equal("class=0; opcode=14", r2.Detail);
        Check.Equal(0, sentFrames.Count);
        Check.Equal(0, commandsSubmitted);

        // 1c) Unexpected short body must not throw or send rejected ACK 217
        recorded.Clear();
        var r3 = await handler217.HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 217, 91, false, [0], []),
            ctx, default);
        Check.Equal("Client110PacketErrorObserved", r3.Outcome);
        Check.Equal("len=1", r3.Detail);
        Check.Equal(0, sentFrames.Count);
        Check.Equal(0, commandsSubmitted);

        // 2) Real 110CN TcpServer ring buffer verification: send N1 + 17 frames (18 total),
        //    then send encrypted C2S 217 and verify the 16-slot FIFO ring captures the last 16 frames.
        byte[] material = Enumerable.Range(0, Client110PacketCrypto.CodecMaterialLength).Select(i => (byte)(i * 11 + 5)).ToArray();
        byte[] n1Body = LocalChannelInformationPackets.Create(19, 1700000000, material, serverGroup: 6, client110: true);
        var observedDetails = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        var routes = new RouteRegistry(
        [
            new KeyValuePair<RouteKey, IFrameHandler>(
                new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, 901),
                new CoalescedBurstFrameHandler(async (pkt, rctx, ct) =>
                {
                    // Frame #1: N1 initializes 110CN crypto
                    await rctx.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1, pkt.Sequence, n1Body), ct);
                    // Frames #2..#18: 17 notices with distinct opcodes 1001..1017
                    for (int i = 0; i < 17; i++)
                    {
                        byte[] body = new byte[4 + i];
                        await rctx.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, (ushort)(1001 + i), pkt.Sequence, body), ct);
                    }
                    return new RouteResult("BurstSeeded");
                })),
            new KeyValuePair<RouteKey, IFrameHandler>(
                new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, 217),
                new CoalescedBurstFrameHandler(async (pkt, rctx, ct) =>
                {
                    string? captured = null;
                    var wrapped = rctx with
                    {
                        RecordResultAsync = async (o, d) =>
                        {
                            captured = d;
                            await rctx.RecordResultAsync(o, d);
                        }
                    };
                    var res = await handler217.HandleAsync(pkt, wrapped, ct);
                    if (captured is not null) observedDetails.TrySetResult(captured);
                    return res;
                }))
        ]);

        await using var server = new TcpServer(
            new ServerOptions { ChannelPort = 0, GamePort = 0, Client110BridgeEnabled = true, SendQueueCapacity = 64 },
            routes,
            new NoopDiagnosticSink(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TcpServer>.Instance,
            () => new GameSession(16, new FoundationExecutor()));
        await server.StartAsync(default);

        using var tcp = new System.Net.Sockets.TcpClient();
        await tcp.ConnectAsync(System.Net.IPAddress.Loopback, server.GamePort);
        var stream = tcp.GetStream();

        // Send plaintext empty C901 (before N1 crypto is set, empty body needs no cipher)
        byte[] c901 = Client110PacketCodec.EncodeGameC2S(1, 901, 1, [], null);
        await stream.WriteAsync(c901);

        // Drain all 18 S2C frames so TcpServer has encoded & recorded all 18 in the ring buffer
        for (int i = 0; i < 18; i++)
        {
            byte[] hdr = new byte[16];
            await stream.ReadExactlyAsync(hdr);
            int totalLen = BinaryPrimitives.ReadInt32LittleEndian(hdr.AsSpan(3, 4));
            if (totalLen > 16)
            {
                byte[] rest = new byte[totalLen - 16];
                await stream.ReadExactlyAsync(rest);
            }
        }

        // Send encrypted C2S 217 reporting (class=0, opcode=39)
        using var crypto = new Client110PacketCrypto(material);
        byte[] c217 = Client110PacketCodec.EncodeGameC2S(1, 217, 2, [0, 39, 0], crypto);
        await stream.WriteAsync(c217);

        string json = await observedDetails.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using (var doc = System.Text.Json.JsonDocument.Parse(json))
        {
            var root = doc.RootElement;
            Check.Equal(0, root.GetProperty("ErrorClass").GetInt32());
            Check.Equal(39, root.GetProperty("ErrorOpcode").GetInt32());
            var arr = root.GetProperty("RecentS2C");
            Check.Equal(16, arr.GetArrayLength());
            // First 2 frames (N1 and op=1001) were evicted; remaining are op=1002..1017
            Check.Equal(1002, arr[0].GetProperty("Opcode").GetInt32());
            Check.Equal(5, arr[0].GetProperty("PlainLength").GetInt32());
            Check.Equal(1017, arr[15].GetProperty("Opcode").GetInt32());
            Check.Equal(20, arr[15].GetProperty("PlainLength").GetInt32());
            int expectedWire1017 = 16 + Client110PacketCrypto.PaddedLength(1017, 20);
            Check.Equal(expectedWire1017, arr[15].GetProperty("WireLength").GetInt32());
        }
    }

    private sealed record SimpleSeedOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Seeded";
    }

    private sealed class OptionMaterialCommerceAdapter(LocalCommerceCatalog inner) : ILocalCommerceCatalog
    {
        public bool IsClient110EquipmentMaterials => inner.IsClient110EquipmentMaterials;
        public bool AllowsClient110EquipmentMaterial(uint template, uint material, uint count) => inner.AllowsClient110EquipmentMaterial(template, material, count);
        public bool AllowsEquipmentOptionMaterial(ushort optionId, uint material, uint count) => inner.AllowsEquipmentOptionMaterial(optionId, material, count);
        public void RequireNpc(LocalCharacter character, uint npc) { }
        public uint SalePrice(uint template) => 0;
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template) => throw new NotImplementedException();
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity) => throw new NotImplementedException();
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null) => throw new NotImplementedException();
    }

    private sealed class DelegateExecutor(Func<SessionCommand, CommandContext, CancellationToken, ValueTask<CommandEffect>> run) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => run(command, context, token);
    }

    private sealed class StaticNpcMaterialCommerceCatalog(
        LocalNpcOffer offer,
        uint ownerNpc,
        uint shopId,
        bool allowAccountCargo) : ILocalCommerceCatalog
    {
        public bool AllowsAccountCargoPurchaseMaterials => allowAccountCargo;
        public uint ResolveShopOwnerNpc(uint shop) => shop == shopId ? ownerNpc : 0;
        public void RequireNpc(LocalCharacter character, uint npc) { }
        public void RequireSale(LocalCharacter character, uint npc, uint shop)
        {
            if (npc != ownerNpc || shop != shopId)
                throw new InvalidDataException("NPC/shop mismatch");
        }
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template)
            => npc == ownerNpc && shop == shopId && template == offer.TemplateId
                ? offer
                : throw new InvalidDataException("Offer unavailable");
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity) => throw new NotImplementedException();
        public uint SalePrice(uint template) => 0;
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null) => throw new NotImplementedException();
    }

    private static async Task Client110MistMaterialExchangeC21C742AccountCargoAndShopParsing()
    {
        // 1. C21 buyKind 0..6 accepted in 110CN while 100-cap strictly rejects buyKind != 0.
        foreach (byte buyKind in (byte[])[0, 1, 3, 4, 5, 6])
        {
            byte[] c21 = new PacketWriter(17).U32(10344910u).U32(10u).U32(100000694u).U32(100001774u).U8(buyKind).Bytes();
            var parsed = Client110CommercePackets.ReadBuy110(c21);
            Check.Equal(10344910u, parsed.TemplateId);
            Check.Equal(10u, parsed.Count);
            Check.Equal(100000694u, parsed.Shop);
            Check.Equal(100001774u, parsed.Npc);
            if (buyKind != 0)
                Check.Throws<ProtocolException>(() => LocalCommercePackets.ReadBuy(c21));
        }
        byte[] badC21 = new PacketWriter(17).U32(10344910u).U32(1u).U32(100000694u).U32(100001774u).U8(7).Bytes();
        Check.Throws<ProtocolException>(() => Client110CommercePackets.ReadBuy110(badC21));

        // 2. C742 (0x2e6) zero-padding trim across 0/1/2/5 material slots (BlockSize=16).
        foreach (var slots in new Client110MaterialBuySlot[][]
        {
            [],
            [new(0, 121)],
            [new(0, 256)],
            [new(0, 121), new(12, 5)],
            [new(0, 121), new(0, 122), new(0, 123), new(0, 124), new(12, 300)],
        })
        {
            var w = new PacketWriter(16 + slots.Length * 3)
                .U32(10344910u).U32(5u).U32(100000694u).U32((uint)Math.Max(1, slots.Length));
            foreach (var s in slots)
                w.U8(s.List).U16(s.Slot);
            byte[] plain = w.Bytes();
            int paddedLen = Client110PacketCrypto.PaddedLength(Client110CommercePackets.MaterialBuyOpcode, plain.Length);
            byte[] padded = new byte[paddedLen];
            plain.CopyTo(padded, 0);

            byte[] trimmed = Client110PacketCodec.TrimKnownC2SPadding(1, Client110CommercePackets.MaterialBuyOpcode, padded);
            Check.Bytes(plain, trimmed);
            var req = Client110CommercePackets.ReadMaterialBuy742(trimmed);
            Check.Equal(10344910u, req.TemplateId);
            Check.Equal(5u, req.Count);
            Check.Equal(100000694u, req.Shop);
            Check.Equal(slots.Length, req.MaterialSlots.Length);
            for (int i = 0; i < slots.Length; i++)
            {
                Check.Equal(slots[i].List, req.MaterialSlots[i].List);
                Check.Equal(slots[i].Slot, req.MaterialSlots[i].Slot);
            }
        }

        // 3. LocalNpcPurchaseRules account cargo (Location=12) material debit + archer job check + 100-cap isolation.
        string hash = new('E', 64);
        var refinedMistTpl = new LocalItemTemplate(10344911u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 99999, 0, 1, ushort.MaxValue, hash);
        var thinMistTpl = new LocalItemTemplate(10344910u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 99999, 0, 1, ushort.MaxValue, hash);
        var archerOnlyTpl = new LocalItemTemplate(10399999u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 999, 0, 1, 0, hash)
        {
            ArcherPermitted = true
        };
        var thinMistOffer = new LocalNpcOffer(10344910u, 0, false)
        {
            Materials = [new LocalNpcMaterialCost(10344911u, 1)],
            Purchase = new LocalNpcPurchaseDefinition(thinMistTpl, [new LocalNpcPayment(refinedMistTpl, 1)], null, 1)
        };
        var archerOffer = new LocalNpcOffer(10399999u, 0, false)
        {
            Materials = [new LocalNpcMaterialCost(10344911u, 1)],
            Purchase = new LocalNpcPurchaseDefinition(archerOnlyTpl, [new LocalNpcPayment(refinedMistTpl, 1)], null, 1)
        };

        var owner = Guid.NewGuid();
        var raw119 = ImmutableArray.Create(new byte[119]);
        var bagRefined = new LocalItemAsset(Guid.NewGuid(), refinedMistTpl, 3, 0, 121, new(0, 0), raw119, []);
        var cargoRefined = new LocalItemAsset(Guid.NewGuid(), refinedMistTpl, 10, 12, 0, new(0, 0), raw119, []);
        var archerChar = new LocalCharacter(1, 0, "MistArcher", 16, 110, 1, 1,
            new LocalCharacterStats(ImmutableDictionary<string, long>.Empty), 38, 0, 450, 210, 5, 0, "")
        {
            Gameplay = LocalGameplayProfile.Empty with { Initialized = true }
        };
        var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, owner, 1, LocalEntryPhase.TownReady, [archerChar], archerChar, 0);
        var beforeAssets = new LocalAssetsSnapshot(owner, 1, 1, 1, [])
        {
            Items = [bagRefined, cargoRefined],
            Gold = 5000,
            AccountCargoCapacity = 24
        };
        var now = new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
        var buyCmd = new LocalNpcBuyCommand(1, 10344910u, 10u, 100001774u, 100000694u);
        var proof = new LocalNpcPurchaseProof(buyCmd, now, 0);

        var catalog110 = new StaticNpcMaterialCommerceCatalog(thinMistOffer, 100001774u, 100000694u, allowAccountCargo: true);
        var plan110 = LocalNpcPurchaseRules.Plan(account, beforeAssets, proof, catalog110);
        var afterItems = LocalItemRules.All(plan110.Assets);
        Check.True(afterItems.All(r => !(r.Location == 0 && r.Template.TemplateId == 10344911u)),
            "Bag refined mist (3) must be consumed first");
        var remainingCargo = afterItems.Single(r => r.Location == 12 && r.Template.TemplateId == 10344911u);
        Check.Equal(3u, remainingCargo.Count); // 10 - 7 = 3 left in account cargo
        var grantedThin = afterItems.Single(r => r.Location == 0 && r.Template.TemplateId == 10344910u);
        Check.Equal(10u, grantedThin.Count);
        Check.True(LocalCommerceExecutor.AccountCargoChanged(beforeAssets, plan110.Assets));

        // Account cargo N13(list=12) projection packet emits on change and skips when unchanged
        byte[]? cargoPkt = Client110AssetsSkillsModule.BuildAccountCargoChangePacket110(beforeAssets, plan110.Assets);
        Check.True(cargoPkt is not null && cargoPkt[0] == 12, "Debiting account cargo must produce N13(list=12)");
        Check.True(Client110AssetsSkillsModule.BuildAccountCargoChangePacket110(plan110.Assets, plan110.Assets) is null);

        // 100-cap catalog must NOT consume account cargo materials
        var catalog100 = new StaticNpcMaterialCommerceCatalog(thinMistOffer, 100001774u, 100000694u, allowAccountCargo: false);
        Check.Throws<InvalidDataException>(() => LocalNpcPurchaseRules.Plan(account, beforeAssets, proof, catalog100));

        // Archer Job=16 permitted when ArcherPermitted=true even if UsableJobs==0
        var archerCatalog = new StaticNpcMaterialCommerceCatalog(archerOffer, 100001774u, 100000694u, allowAccountCargo: true);
        var archerPlan = LocalNpcPurchaseRules.Plan(account, beforeAssets,
            new LocalNpcPurchaseProof(new LocalNpcBuyCommand(2, 10399999u, 1u, 100001774u, 100000694u), now, 0), archerCatalog);
        Check.True(LocalItemRules.All(archerPlan.Assets).Any(r => r.Template.TemplateId == 10399999u));

        // 4. Host routing for C21(buyKind=5) and C742 emits ACK 21 + bag delta/full + N13(list=12) account cargo refresh.
        var quests = new StaticQuestCatalog([]);
        var handlers = Client110QuestsCommerceModule.BuildCommandHandlers(quests);
        Check.True(handlers.ContainsKey(Client110CommercePackets.MaterialBuyOpcode), "C742 handler must be registered");

        async Task<List<WirePacket>> RunBuyFrameAsync(ushort opcode, byte[] body, uint expectedShop, uint expectedNpc)
        {
            var sent = new List<WirePacket>();
            GameSession? sessionRef = null;
            var exec = new DelegateExecutor((cmd, _, _) =>
            {
                Guid sid = sessionRef!.Id;
                if (cmd is SeedSnapshotCommand seed)
                    return ValueTask.FromResult(new CommandEffect("Seed", new SeedAssetsOutcome(seed.Account, seed.Assets)));
                var npcCmd = (LocalNpcBuyCommand)cmd;
                Check.Equal(10344910u, npcCmd.Template);
                Check.Equal(10u, npcCmd.Count);
                Check.Equal(expectedShop, npcCmd.Shop);
                Check.Equal(expectedNpc, npcCmd.Npc);
                var grantedRow = new LocalItemAsset(Guid.NewGuid(), thinMistTpl, 10, 0, 122, new(0, 0), raw119, []);
                var committed = plan110.Assets with { Owner = sid, Items = [remainingCargo, grantedRow] };
                return ValueTask.FromResult(new CommandEffect("LocalCommerce", new LocalCommerceOutcome(
                    LocalCommerceStatus.Bought,
                    account with { OwnerGuid = sid },
                    committed,
                    Grants: [new LocalAssetGrantResult(grantedRow.InstanceId, 10344910u, 0, 122, 10)],
                    Apply: true)
                {
                    RefreshAccountCargo = true
                }));
            });
            await using var session = new GameSession(16, exec);
            sessionRef = session;
            await session.SubmitAsync(new SeedSnapshotCommand(account with { OwnerGuid = session.Id }, beforeAssets with { Owner = session.Id }), default);
            var ctx = new RouteContext(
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
            await handlers[opcode].HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, 15, false, body, body), ctx, default);
            return sent;
        }

        byte[] c21Kind5 = new PacketWriter(17).U32(10344910u).U32(10u).U32(100000694u).U32(100001774u).U8(5).Bytes();
        var sentC21 = await RunBuyFrameAsync(21, c21Kind5, 100000694u, 100001774u);
        Check.True(sentC21.Any(p => p.Class == 1 && p.Opcode == 21 && p.Body[0] == 1), "C21(buyKind=5) must emit ACK 21 success");
        Check.True(sentC21.Any(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 12), "C21 must emit N13(list=12) account cargo refresh");

        byte[] c742Body = new PacketWriter(19).U32(10344910u).U32(10u).U32(100000694u).U32(1u).U8(12).U16(0).Bytes();
        var sentC742 = await RunBuyFrameAsync(Client110CommercePackets.MaterialBuyOpcode, c742Body, 100000694u, 1u);
        Check.True(sentC742.Any(p => p.Class == 1 && p.Opcode == 21 && p.Body[0] == 1), "C742 must reply with ACK 21 success");
        Check.True(sentC742.Any(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 12), "C742 must emit N13(list=12) account cargo refresh");

        // Routing only. Lost Land C742 carries a material count in the same field as the C21 NPC.
        byte[] lostLandC742 = new PacketWriter(19).U32(10344910u).U32(10u).U32(1006u).U32(1u).U8(12).U16(0).Bytes();
        var sentLostLand = await RunBuyFrameAsync(Client110CommercePackets.MaterialBuyOpcode, lostLandC742, 1006u, 1054u);
        Check.True(sentLostLand.Any(p => p.Class == 1 && p.Opcode == 21 && p.Body[0] == 1));

        // 5. LocalPvfNpcShopCatalog parses NPC 488 Fusion_machineShop (category entry without [use category]) and Curio ([material account inventory type]) only in 110CN.
        const string fusionShopScript = """
            [NPC]
            488
            [type]
            `[weapon shop]`
            [sell info]
            [tab]
            `材料`
            [category entry]
            [id]
            0
            [item list]
            10344910 10327283
            [/item list]
            [/category entry]
            [/tab]
            [/sell info]
            """;
        var fusionArcherItems = LocalPvfNpcShopCatalog.ParseProducts(fusionShopScript, job: 16, isClient110: true);
        Check.True(fusionArcherItems.Contains(10344910), "110CN implicit category union must expose 10344910 to archer (job=16)");
        Check.Throws<InvalidDataException>(() => LocalPvfNpcShopCatalog.ParseProducts(fusionShopScript, job: 0, isClient110: false));

        const string curioShopScript = """
            [NPC]
            100001924
            [type]
            `[weapon shop]`
            [sell info]
            [tab]
            `材料`
            [item list]
            10341839 10341837
            [/item list]
            [/tab]
            [/sell info]
            [material account inventory type]
            """;
        var curioItems = LocalPvfNpcShopCatalog.ParseProducts(curioShopScript, job: 0, isClient110: true);
        Check.True(curioItems.Contains(10341839) && curioItems.Contains(10341837));
        Check.Throws<InvalidDataException>(() => LocalPvfNpcShopCatalog.ParseProducts(curioShopScript, job: 0, isClient110: false));
    }

    private static Task Client110RealPvfMistMaterialShopsAndRefundJars()
    {
        string pvfPath = @"C:\Games\110CN\110CN\Script.pvf";
        string profilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (!File.Exists(pvfPath) || !File.Exists(profilePath))
            return Task.CompletedTask;

        using var provider = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var catalog = new LocalCommerceCatalog(provider);
        catalog.Prepare();

        Check.True(catalog.AllowsAccountCargoPurchaseMaterials);
        Check.Equal(100001774u, catalog.ResolveShopOwnerNpc(100000694u));
        Check.Equal(100002022u, catalog.ResolveShopOwnerNpc(100000785u));
        Check.Equal(100002021u, catalog.ResolveShopOwnerNpc(100000786u));
        Check.Equal(488u, catalog.ResolveShopOwnerNpc(100000618u));
        Check.Equal(100001924u, catalog.ResolveShopOwnerNpc(100000774u));

        // Verify zero MerchantGaps for NPC 488 (Fusion_machineShop) and Curio (100000774)
        Check.True(!catalog.MerchantGaps.Any(g => g.Shop is 100000618u or 100000774u),
            "NPC 488 and Curio shops must prepare without MerchantGaps");
        // Verify zero refund-purchase-item ProductGaps in EnchantBook / Luton / Ludmila / Hugh / Curio
        Check.True(!catalog.ProductGaps.Any(g => g.Shop is 100000694u or 100000785u or 100000786u or 100000712u or 100000774u
                && g.Reason.Contains("refund purchase item", StringComparison.OrdinalIgnoreCase)),
            "110CN non-raid shops must not drop refund jars");

        foreach (byte job in (byte[])[0, 16])
        {
            var ch = new LocalCharacter(1, 0, "RealMistHero", job, 110, 0, 0,
                new LocalCharacterStats(ImmutableDictionary<string, long>.Empty), 38, 0, 0, 0, 0, 0, "");

            // Thin Mist (10344910) resolvable at EnchantBook, Ludmila, Luton, and NPC 488 FusionMachine
            foreach (var (npc, shop) in new (uint, uint)[]
            {
                (100001774u, 100000694u),
                (100002022u, 100000785u),
                (100002021u, 100000786u),
                (488u, 100000618u),
            })
            {
                var offer = catalog.ResolveNpc(ch, npc, shop, 10344910u);
                Check.True(offer.Purchase is not null && offer.Purchase.Payments.Length == 1
                    && offer.Purchase.Payments[0].Template.TemplateId == 10344911u);
            }

            // Key Thin-Mist-funded products & refund jars at EnchantBook (100000694)
            foreach (uint itemId in new uint[] { 10343424u, 10343425u, 10344964u, 10344966u, 10344965u, 10344967u, 10351974u })
            {
                var offer = catalog.ResolveNpc(ch, 100001774u, 100000694u, itemId);
                Check.True(offer.Purchase is not null, $"EnchantBook item {itemId} must have Purchase rule");
            }

            // Curio 100000774 materials & refund jar
            foreach (uint itemId in new uint[] { 10341839u, 10341837u, 10341840u })
            {
                var offer = catalog.ResolveNpc(ch, 100001924u, 100000774u, itemId);
                Check.True(offer.Purchase is not null, $"Curio item {itemId} must have Purchase rule");
            }

            // Daphne (NPC 30, Shop 33) 490706392 神器克隆装扮升级券 ([action type etc reference] group 2, 490706389 x200)
            var daphneOffer = catalog.ResolveNpc(ch, 30u, 33u, 490706392u);
            Check.True(daphneOffer.Purchase is not null && daphneOffer.Purchase.Payments.Length == 1
                && daphneOffer.Purchase.Payments[0].Template.TemplateId == 490706389u
                && daphneOffer.Purchase.Payments[0].Count == 200u,
                "Daphne shop 33 must admit 490706392 for 200x 490706389");
        }

        Check.True(!catalog.ProductGaps.Any(g => g.Reason.Contains("action type etc reference", StringComparison.OrdinalIgnoreCase)),
            "110CN shops must not drop [action type etc reference] avatar conversion tickets");

        // Verify etc/changeavatarreference.etc parsing & LocalAvatarConversionCatalog.Prepare on real 110CN PVF
        var refGroups = LocalAvatarConversionCatalog.ParseReferenceTable(provider.ReadText("etc/changeavatarreference.etc", 1048576));
        Check.Equal(8, refGroups.Count);
        var convCatalog = new LocalAvatarConversionCatalog(provider);
        convCatalog.Prepare(490706392u, 401550200u); // group 2: grade 4 -> grade 4 clone
        var def2 = convCatalog.GetConversion(490706392u)!;
        Check.True(def2.AllowsGradeUpgrade && def2.Replacements[401550200u] == 401550201u);
        convCatalog.Prepare(490714281u, 42601u); // group 3: grade 3 clone -> grade 4 clone
        var def3 = convCatalog.GetConversion(490714281u)!;
        Check.True(def3.AllowsGradeUpgrade && def3.Replacements[42601u] == 401550201u);

        // Verify LocalAvatarConversionRules allows 3->4 upgrade when AllowsGradeUpgrade=true, while 100-cap default rejects 3->4.
        {
            var inTarget = convCatalog.GetTarget(42601u)!;
            var outTarget = convCatalog.GetTarget(401550201u)!;
            var grantTime = new DateTimeOffset(2023, 6, 1, 0, 0, 0, TimeSpan.Zero);
            var avGrant = LocalGiftSpecialRewards.Avatar(
                new(inTarget.Template, ImmutableDictionary<byte, ushort>.Empty.Add(2, ushort.MaxValue)), 2, grantTime);
            var seededProfile = LocalSpecialAssetsRules.PlanGrant(
                LocalGameplayProfile.Empty with
                {
                    Initialized = true,
                    Progression = LocalProgressionState.Empty with { Hp = 1000, Mp = 1000 }
                },
                [avGrant]);
            seededProfile = seededProfile with
            {
                SpecialAssets = seededProfile.SpecialAssets with
                {
                    Items = seededProfile.SpecialAssets.Items
                        .Select(x => x with { InstanceId = Guid.NewGuid(), Avatar = x.Avatar! with { DetailId = Guid.NewGuid() } })
                        .ToImmutableArray()
                }
            };
            var ch = new LocalCharacter(1, 0, "AvatarUp", 0, 110, 0, 0, MinimalFullStats(), 38, 0, 400, 250, 5, 0, "")
            {
                Gameplay = seededProfile
            };
            var acc = new LocalAccountSnapshot("cloud:1", Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [ch], ch, 1) { AssetRevision = 1 };
            var emptyAssets = new LocalAssetsSnapshot(acc.OwnerGuid, acc.Epoch, ch.Id, ch.Revision, []) { AccountRevision = 1 };
            var assets = LocalAssetsRules.PlanGrant(acc, emptyAssets, [LocalGiftBoxRules.Grant(def3.Source, 1, grantTime)]);
            assets = assets with
            {
                Revision = ch.Revision,
                AccountRevision = acc.AssetRevision,
                Items = assets.Items.Select(x => x with { InstanceId = Guid.NewGuid(), Slot = 65 }).ToImmutableArray()
            };
            var cmd = new LocalAvatarConversionCommand(1, 65, 0, 0, 0, 65, 1);

            var plan110 = LocalAvatarConversionRules.Plan(acc, assets, cmd, convCatalog, grantTime.ToUnixTimeSeconds());
            Check.Equal(401550201u, plan110.Character.Gameplay.SpecialAssets.Items.Single().Template.TemplateId);

            var strict100 = new SyntheticAvatarConversionCatalog(def3 with { AllowsGradeUpgrade = false }, inTarget, outTarget);
            Check.Throws<InvalidDataException>(() => LocalAvatarConversionRules.Plan(acc, assets, cmd, strict100, grantTime.ToUnixTimeSeconds()));
        }

        return Task.CompletedTask;
    }

    private sealed class SyntheticAvatarConversionCatalog(
        LocalAvatarConversionDefinition def,
        LocalAvatarConversionTarget input,
        LocalAvatarConversionTarget output) : ILocalAvatarConversionCatalog
    {
        public LocalAvatarConversionDefinition? GetConversion(uint template) => template == def.Source.TemplateId ? def : null;
        public LocalAvatarConversionTarget? GetTarget(uint template)
            => template == input.Template.TemplateId ? input : template == output.Template.TemplateId ? output : null;
    }

    private static async Task Client110ArbitratorBalanceGaugePersistenceAndPityE2E()
    {
        // 1) 原生 Arbitrator.cos 数值契约：guideLine=100、max=200、溢出保留、满格仅扣 100
        Check.Equal(100, LocalArbitratorGaugeRules.GuideLine);
        Check.Equal(200, LocalArbitratorGaugeRules.Maximum);
        var dummyChar = new LocalCharacter(1, 0, "ArbRuleHero", 0, 110, 0, 0,
            new LocalCharacterStats(ImmutableDictionary<string, long>.Empty), 38, 0, 0, 0, 0, 0, "");
        Check.True(!LocalArbitratorGaugeRules.IsFull(dummyChar.Gameplay with { ArbitratorGauge = 99 }));
        Check.True(LocalArbitratorGaugeRules.IsFull(dummyChar.Gameplay with { ArbitratorGauge = 100 }));
        Check.Equal(102, LocalArbitratorGaugeRules.AdvanceOnClear(dummyChar with { Gameplay = dummyChar.Gameplay with { ArbitratorGauge = 96 } }, 1u).Gameplay.ArbitratorGauge);
        Check.Equal(2, LocalArbitratorGaugeRules.AdvanceOnClear(dummyChar with { Gameplay = dummyChar.Gameplay with { ArbitratorGauge = 102 } }, 1u).Gameplay.ArbitratorGauge);
        Check.Equal(0, LocalArbitratorGaugeRules.AdvanceOnClear(dummyChar with { Gameplay = dummyChar.Gameplay with { ArbitratorGauge = 100 } }, 1u).Gameplay.ArbitratorGauge);
        Check.Equal(100, LocalArbitratorGaugeRules.AdvanceOnClear(dummyChar with { Gameplay = dummyChar.Gameplay with { ArbitratorGauge = 200 } }, 1u).Gameplay.ArbitratorGauge);

        // 2) 真实 GameSession（后台 _worker 线程）+ 真实 LocalDungeonDropCatalog(LocalClient110EpicDropCatalog) + 冷重启数据库读回
        string hash = new('E', 64);
        var fixedEpic = new LocalItemTemplate(100352001u, LocalItemKind.Equipment, 9, 64, 13, 1u, 35, 105, 0xFFFF, hash);
        var customEpic = new LocalItemTemplate(100359001u, LocalItemKind.Equipment, 9, 64, 13, 1u, 35, 105, 0xFFFF, hash);
        var client110Epics = LocalClient110EpicDropCatalog.Parse([fixedEpic], [customEpic]);

        var startRoom = new LocalDungeonRoom(0, 0, 100008761u, [], Gates: 1);
        var bossMonsters = ImmutableArray.Create(
            new LocalDungeonMonster(109015605u, 140, 0, BlocksRoom: true) { HellPhase = 1 },
            new LocalDungeonMonster(LocalDungeonCombatRules.ArbitratorDropDummyCode, 140, 3, BlocksRoom: true) { HellPhase = 2 });
        var arbBossRoom = new LocalDungeonRoom(1, 0, 100008762u, bossMonsters, Gates: 4);
        var arbDef = new LocalDungeonDefinition(LocalDungeonCombatRules.ArbitratorDungeonId, 110, 0, 1, 0, startRoom)
        {
            Rooms = [startRoom, arbBossRoom],
            ResourceHash = hash,
            BasisLevel = 110,
            DisableClearReward = true,
            UsesOrdinaryRewards = true
        };
        const string minRarity = "1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004";
        string minGround = "[drop prob count]\n1\n[drop prob]\n1 5 0 0 0 0 0\n[basis of rarity dicision]\n"
            + string.Join('\n', Enumerable.Repeat(minRarity, 4)) + "\n[party member drop bonusrate]\n"
            + string.Join(' ', Enumerable.Repeat("1", 20)) + "\n[dungeon difficulty drop bonusrate]\n"
            + string.Join(' ', Enumerable.Repeat("1", 25)) + "\n[monster type drop bonusrate]\n"
            + string.Join(' ', Enumerable.Repeat("1", 20)) + "\n[item drop ref table]\n5 0 1\n";
        var minCandidate = LocalDungeonDropCatalog.ParseStackable(
            6001u,
            "[grade]\n5\n[rarity]\n0\n[creation rate]\n100\n[minimum level]\n1\n[attach type]\n`[free]`\n[usable job]\n`[all]`\n[stack limit]\n100\n[stackable type]\n`[throw]` 3\n",
            hash);
        var dropCatalog = LocalDungeonDropCatalog.Parse(
            "[gold drop ref table]\n5 10 0\n",
            minGround,
            [minCandidate],
            [arbDef],
            client110Epics: client110Epics,
            isClient110: true);

        static byte[] ZeroOwnerC39(ushort actor)
        {
            byte[] body = new byte[74];
            BinaryPrimitives.WriteUInt32LittleEndian(body, actor);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), ushort.MaxValue);
            return body;
        }
        static byte[] PlayerC39(ushort actor, ushort playerId)
        {
            byte[] body = new byte[74 + 14];
            BinaryPrimitives.WriteUInt32LittleEndian(body, actor);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), playerId);
            body[30] = 1;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(31), 0);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(33), playerId);
            return body;
        }

        string dbPath;
        int overflowGauge;
        string accountName;
        uint charId;
        var quests = new StaticQuestCatalog([]);

        // --- Phase A：初始天平 96 -> 通关均衡仲裁者 -> 溢出累积到 101..104 并原子落盘 + 下发 N2441 ---
        ICommandExecutor? exec1 = null;
        var root1 = new DelegateExecutor((cmd, ctx, ct) => cmd is SeedSessionCommand seed
            ? ValueTask.FromResult(new CommandEffect("Seed", new SeedRunOutcome(seed.Account, seed.Assets, seed.Run)))
            : exec1!.ExecuteAsync(cmd, ctx, ct));
        await using var sessionA = new GameSession(32, root1);
        await using var f = await LocalGmGameTests.New("client110-arbitrator-gauge-pity-e2e", owner: sessionA.Id);
        dbPath = f.Path;
        accountName = f.Account.Account;
        charId = f.Account.Selected!.Id;

        {
            var selectedA = f.Account;
            var assetsA = f.Assets;
            Check.True(selectedA.Selected!.Town != 174, "Fixture default town must be non-174 to verify global N2441 sync");
            var preparedChar = selectedA.Selected! with
            {
                Level = 110,
                Gameplay = selectedA.Selected!.Gameplay with
                {
                    Initialized = true,
                    ArbitratorGauge = 96,
                    Progression = selectedA.Selected!.Gameplay.Progression with { Fatigue = 156 }
                }
            };
            using (var w = await f.Store.PrepareGameplayChangeAsync(selectedA, assetsA, preparedChar, assetsA, default))
            { w.Commit(); selectedA = w.ProposedAccount; assetsA = w.ProposedAssets; }

            ICommandExecutor chain = new FoundationExecutor();
            chain = new LocalDungeonExecutor(f.Store, new FixedArbitratorTownRoutes(), new FixedDungeonCatalog(arbDef), chain, f.Store, quests, clientDelegatedCombat: true);
            chain = new LocalRevivalExecutor(f.Store, chain);
            chain = new LocalDungeonCombatExecutor(f.Store, quests, new FixedProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true, drops: dropCatalog);
            chain = new LocalDungeonSettlementExecutor(f.Store, f.Store, chain);
            exec1 = chain;

            var sentA = new List<WirePacket>();
            var ctxA = new RouteContext(sessionA, (raw, _) =>
            {
                sentA.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask)
            { Client110Bridge = true };
            var regA = new RouteRegistry(Client110DungeonModule.Routes([], quests));
            ushort seqA = 1;
            async Task<RouteResult> SendA(ushort op, byte[] body)
            {
                Check.True(regA.TryGet(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, op), out var h));
                byte[] raw = PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, op, seqA++, body);
                return await h.HandleAsync(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ClientToServer), ctxA, default);
            }

            await sessionA.SubmitAsync(new SeedSessionCommand(selectedA, assetsA, LocalDungeonState.Empty), default);
            Check.Equal("LocalDungeonSelectorOpened", (await SendA(15, new byte[4])).Outcome);
            byte[] enterBody = new PacketWriter(21).U32(LocalDungeonCombatRules.ArbitratorDungeonId)
                .U8(0).U16(0).U8(1).U8(0).U16(ushort.MaxValue).U32(0).U8(0).U32(0).U8(0).Bytes();
            Check.Equal("LocalDungeonEntryStarted", (await SendA(16, enterBody)).Outcome);
            Check.Equal("LocalDungeonLoaded", (await SendA(37, new byte[8])).Outcome);
            byte[] moveBody = new byte[Client110DungeonPackets.MoveRoomRequestBytes];
            moveBody[0] = 1;
            Check.Equal("LocalDungeonRoomStarted", (await SendA(45, moveBody)).Outcome);
            Check.Equal("LocalDungeonLoaded", (await SendA(37, new byte[8])).Outcome);

            var runA = sessionA.Snapshot.Get<LocalDungeonState>()!;
            ushort firstA = LocalDungeonNavigation.ActorBase(runA);
            Check.Equal("LocalDungeonCombatAccepted", (await SendA(39, PlayerC39(firstA, (ushort)charId))).Outcome);
            sentA.Clear();
            Check.Equal("LocalDungeonCombatAccepted", (await SendA(39, ZeroOwnerC39(checked((ushort)(firstA + 1))))).Outcome);

            overflowGauge = 96 + LocalArbitratorGaugeRules.ComputeGain(runA.Seed);
            Check.True(overflowGauge is >= 101 and <= 104, $"Overflow gauge must be 101..104, got {overflowGauge}");
            Check.Equal(overflowGauge, sessionA.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.ArbitratorGauge);
            var n2441A = sentA.Single(p => p.Class == 0 && p.Opcode == Client110AdvancedDungeonPackets.ArbitratorGaugeNoticeOpcode);
            Check.Equal((uint)overflowGauge, BinaryPrimitives.ReadUInt32LittleEndian(n2441A.Body));
        }

        // --- Phase B & C：模拟服务端冷重启（全新 SqliteStateStore + 全新 GameSession）---
        // 1) 从磁盘重新读回持久化天平（绝不归 0），且登录进任意城镇经 Client110EntrySyncPipeline 立即下发 N2441
        // 2) 满格进均衡仲裁者：N28/N1774 必为 SSR 彩光 (6)
        // 3) 跨 GameSession 后台线程击破深渊柱子：真实触发保底掉落 105 自定义史诗 + 扣 100 留溢出余数 + 下发 N2441 + Replay 幂等
        var coldStore = new SqliteStateStore(dbPath);
        ICommandExecutor? exec2 = null;
        var root2 = new DelegateExecutor((cmd, ctx, ct) => cmd is SeedSessionCommand seed
            ? ValueTask.FromResult(new CommandEffect("Seed", new SeedRunOutcome(seed.Account, seed.Assets, seed.Run)))
            : exec2!.ExecuteAsync(cmd, ctx, ct));
        await using var sessionB = new GameSession(32, root2);

        LocalAccountSnapshot coldAccount;
        using (var w = await ((ILocalEntryStore)coldStore).PrepareLoginAsync(sessionB.Id, accountName, default)) { w.Commit(); coldAccount = w.Proposed; }
        LocalAccountSnapshot coldSelected;
        using (var w = await coldStore.PrepareSaveAsync(coldAccount, coldAccount with { Phase = LocalEntryPhase.TownReady, Selected = coldAccount.Characters.Single(c => c.Id == charId) }, releaseOwner: false, default))
        { w.Commit(); coldSelected = w.Proposed; }
        var coldAssets = await coldStore.ReadAssetsAsync(coldSelected, default);
        Check.Equal(overflowGauge, coldSelected.Selected!.Gameplay.ArbitratorGauge);

        ICommandExecutor chainB = new FoundationExecutor();
        chainB = new LocalDungeonExecutor(coldStore, new FixedArbitratorTownRoutes(), new FixedDungeonCatalog(arbDef), chainB, coldStore, quests, clientDelegatedCombat: true);
        chainB = new LocalRevivalExecutor(coldStore, chainB);
        chainB = new LocalDungeonCombatExecutor(coldStore, quests, new FixedProgressionCatalog(), new FixedExpCatalog(), chainB, enabled: true, drops: dropCatalog);
        chainB = new LocalDungeonSettlementExecutor(coldStore, coldStore, chainB);
        exec2 = chainB;

        var sentB = new List<WirePacket>();
        var ctxB = new RouteContext(sessionB, (raw, _) =>
        {
            sentB.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        await sessionB.SubmitAsync(new SeedSessionCommand(coldSelected, coldAssets, LocalDungeonState.Empty), default);

        // 验证 Client110EntrySyncPipeline 在非 174 城镇（Town=0）也会下发持久化天平 N2441
        var syncBuilder = new RouteTableBuilder();
        var noopEntry = new DelegateFrameHandler((_, _, _) => ValueTask.FromResult(new RouteResult("LocalEntryTownEntered", "ok")));
        syncBuilder.AddUnique(RouteTableBuilder.GameKey(LocalEntryPackets.SyncOpcode), noopEntry, "TestEntry");
        syncBuilder.AddUnique(RouteTableBuilder.GameKey(LocalEntryPackets.BootstrapOpcode), noopEntry, "TestEntry");
        Client110EntrySyncPipeline.Apply(
            syncBuilder,
            quests: null,
            commerce: null,
            mallGiftProjector: (_, _, _, _) => ValueTask.CompletedTask,
            festivalProjector: (_, _, _, _) => ValueTask.CompletedTask,
            bakalCoordinator: new Client110BakalRaidModule.Client110BakalRaidCoordinator());
        var syncReg = new RouteRegistry(syncBuilder.Build());
        Check.True(syncReg.TryGet(RouteTableBuilder.GameKey(LocalEntryPackets.SyncOpcode), out var syncHandler));
        sentB.Clear();
        await syncHandler.HandleAsync(
            PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, LocalEntryPackets.SyncOpcode, 1, []), TransportKind.Game, PacketDirection.ClientToServer),
            ctxB, default);
        var n2441Login = sentB.Single(p => p.Class == 0 && p.Opcode == Client110AdvancedDungeonPackets.ArbitratorGaugeNoticeOpcode);
        Check.Equal((uint)overflowGauge, BinaryPrimitives.ReadUInt32LittleEndian(n2441Login.Body));

        // 满格进入均衡仲裁者并通关
        var regB = new RouteRegistry(Client110DungeonModule.Routes([], quests));
        ushort seqB = 2;
        async Task<RouteResult> SendB(ushort op, byte[] body)
        {
            Check.True(regB.TryGet(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, op), out var h));
            byte[] raw = PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, op, seqB++, body);
            return await h.HandleAsync(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ClientToServer), ctxB, default);
        }

        Check.Equal("LocalDungeonSelectorOpened", (await SendB(15, new byte[4])).Outcome);
        sentB.Clear();
        byte[] enterBodyB = new PacketWriter(21).U32(LocalDungeonCombatRules.ArbitratorDungeonId)
            .U8(0).U16(0).U8(1).U8(0).U16(ushort.MaxValue).U32(0).U8(0).U32(0).U8(0).Bytes();
        Check.Equal("LocalDungeonEntryStarted", (await SendB(16, enterBodyB)).Outcome);

        // 满格天平进图必给 SSR 彩光 (6)
        var n28Full = sentB.Single(p => p.Class == 0 && p.Opcode == 28);
        Check.Equal((byte)6, n28Full.Body[12]);
        var n1774Full = sentB.Single(p => p.Class == 0 && p.Opcode == 1774);
        Check.Bytes([6, 6], n1774Full.Body);

        Check.Equal("LocalDungeonLoaded", (await SendB(37, new byte[8])).Outcome);
        sentB.Clear();
        byte[] moveBodyB = new byte[Client110DungeonPackets.MoveRoomRequestBytes];
        moveBodyB[0] = 1;
        Check.Equal("LocalDungeonRoomStarted", (await SendB(45, moveBodyB)).Outcome);
        var n1774BossFull = sentB.Single(p => p.Class == 0 && p.Opcode == 1774);
        Check.Bytes([6, 6], n1774BossFull.Body);
        Check.Equal("LocalDungeonLoaded", (await SendB(37, new byte[8])).Outcome);

        var runB = sessionB.Snapshot.Get<LocalDungeonState>()!;
        ushort firstB = LocalDungeonNavigation.ActorBase(runB);
        Check.Equal("LocalDungeonCombatAccepted", (await SendB(39, PlayerC39(firstB, (ushort)charId))).Outcome);
        // Phase 1 领主死亡时天平尚未消耗
        Check.Equal(overflowGauge, sessionB.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.ArbitratorGauge);

        // 击破 Phase 2 深渊柱子假人 109016039：跨 GameSession 后台线程触发真实保底自定义史诗 + 扣 100 保留溢出余数
        sentB.Clear();
        byte[] pillarC39 = ZeroOwnerC39(checked((ushort)(firstB + 1)));
        Check.Equal("LocalDungeonCombatAccepted", (await SendB(39, pillarC39)).Outcome);

        var clearedB = sessionB.Snapshot.Get<LocalDungeonState>()!;
        Check.True(clearedB.DungeonCleared, "Full-gauge Arbitrator clear must commit DungeonCleared");
        Check.True(clearedB.GroundDrops.Values.Any(d => d.Reward.Template?.TemplateId == customEpic.TemplateId),
            "Full-gauge (>=100) Arbitrator pillar MUST drop guaranteed 105 custom epic across GameSession worker");

        int expectedRemainder = overflowGauge - LocalArbitratorGaugeRules.GuideLine;
        Check.True(expectedRemainder is >= 1 and <= 4, $"Remainder after consuming 100 must be 1..4, got {expectedRemainder}");
        Check.Equal(expectedRemainder, sessionB.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.ArbitratorGauge);
        var n2441Consumed = sentB.Single(p => p.Class == 0 && p.Opcode == Client110AdvancedDungeonPackets.ArbitratorGaugeNoticeOpcode);
        Check.Equal((uint)expectedRemainder, BinaryPrimitives.ReadUInt32LittleEndian(n2441Consumed.Body));

        // 重复投递同一条 Phase 2 C39（Replay）：幂等不二次增减天平
        Check.Equal("LocalDungeonCombatReplay", (await SendB(39, pillarC39)).Outcome);
        Check.Equal(expectedRemainder, sessionB.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.ArbitratorGauge);

        // 再次冷读库确认扣减后的余数已持久化落盘
        var verifyStore = new SqliteStateStore(dbPath);
        var verifyAcc = await verifyStore.ReadLocalEntryAsync(sessionB.Id, coldSelected.Epoch, default);
        Check.Equal(expectedRemainder, verifyAcc.Selected!.Gameplay.ArbitratorGauge);
    }

    private sealed class Client110MailTestPolicy(bool extended110, Dictionary<uint, LocalPlayerMailAttachmentPolicy> attachments,
        Dictionary<uint, LocalItemTemplate> tradeTemplates, Dictionary<uint, LocalItemTemplate> weiyangTemplates) : ILocalPlayerMailPolicy
    {
        public bool AllowClient110ExtendedMail => extended110;
        public long GoldCarryLimit(byte level) => 100_000_000;
        public long ItemWeight(uint templateId) => 1;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint templateId) => attachments.GetValueOrDefault(templateId);
        public LocalItemTemplate? TradeTemplate(uint templateId) => tradeTemplates.GetValueOrDefault(templateId);
        public LocalItemTemplate? WeiyangTradeTemplate(uint templateId) => weiyangTemplates.GetValueOrDefault(templateId);
    }

    private sealed class Client110MailSocialStore(LocalAccountSnapshot senderAccount, LocalAssetsSnapshot senderAssets, LocalAccountSnapshot remoteAccount) : ILocalSocialTransferStore
    {
        public Task<LocalSocialCharacter?> FindSocialCharacterAsync(string name, CancellationToken token)
            => Task.FromResult<LocalSocialCharacter?>(
                remoteAccount.Characters.FirstOrDefault(c => LocalEntryRules.NameKey(c.Name) == LocalEntryRules.NameKey(name)) is { } ch
                    ? new LocalSocialCharacter(remoteAccount, ch)
                    : null);
        public Task<LocalSocialParticipant> ReadSocialParticipantAsync(LocalAccountSnapshot account, CancellationToken token)
            => Task.FromResult(account.Account == senderAccount.Account
                ? new LocalSocialParticipant(senderAccount, senderAssets)
                : new LocalSocialParticipant(account, null));
        public ValueTask<IPreparedLocalSocialTransferWrite> PrepareSocialTransferAsync(LocalSocialTransferPlan plan, CancellationToken token)
            => throw new NotSupportedException();
    }

    private static async Task Client110PlayerMailWeiyangFiniteTradeAndPaddingFixes()
    {
        string hash = new('A', 64);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Guid owner = Guid.NewGuid();
        var sender = new LocalCharacter(1, 0, "MailSender110", 0, 110, 0, 0,
            new(ImmutableDictionary<string, long>.Empty.Add("inventory_limit", 10000)), 38, 0, 0, 0, 0, 0, hash)
            { Gameplay = LocalGameplayProfile.Empty with { Initialized = true } };
        var sibling = sender with { Id = 2, Name = "MailSibling110" };
        var remoteChar = sender with { Id = 3, Name = "MailRemote110" };
        var account = new LocalAccountSnapshot("cloud:10", owner, 1, LocalEntryPhase.TownReady, [sender, sibling], sender);
        var remoteAccount = new LocalAccountSnapshot("cloud:20", Guid.Empty, 1, LocalEntryPhase.Exited, [remoteChar], null);

        // 1. 构造实证物品：封装史诗辟邪玉 400410198 (space=47, slot=3)、未封装辟邪玉 (slot=4)、可交易/账绑司南 (space=48)、[trade limit] 1 [account] 宝珠 10342979 (space=0, slot=121)
        var oddTpl = new LocalItemTemplate(400410198u, LocalItemKind.WeiyangOdd, 0, 99, ushort.MaxValue, 1, 0, 1, ushort.MaxValue, hash)
            { WeaponQualification = LocalWeaponQualification.None, Weiyang = new(0, 4, "[sealing]", MountingMask: 1) };
        var sealedOdd = new LocalItemAsset(Guid.NewGuid(), oddTpl, 1, 47, 3,
            new(1, 0, Binding: 1) { WeiyangOdd = new(new(6, 50, 0), null, null, null) },
            ImmutableArray.Create(new byte[119]).SetItem(13, 1), []);
        var unsealedOdd = new LocalItemAsset(Guid.NewGuid(), oddTpl, 1, 47, 4,
            new(1, 0, Binding: 0) { WeiyangOdd = new(new(6, 50, 0), null, null, null) },
            ImmutableArray.Create(new byte[119]), []);

        var tradableCompassTpl = new LocalItemTemplate(400001001u, LocalItemKind.WeiyangCompass, 0, 99, ushort.MaxValue, 1, 0, 1, ushort.MaxValue, hash)
            { WeaponQualification = LocalWeaponQualification.None, Weiyang = new(0, 3, "", 10, 400000201) { AccountAfterFirstTrade = true } };
        var tradableCompass = new LocalItemAsset(Guid.NewGuid(), tradableCompassTpl, 1, 48, 5,
            new(0, 0, Binding: 0) { WeiyangCompass = new(1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0) },
            ImmutableArray.Create(new byte[119]), []);

        var accountCompassTpl = new LocalItemTemplate(400001002u, LocalItemKind.WeiyangCompass, 0, 99, ushort.MaxValue, 1, 0, 1, ushort.MaxValue, hash)
            { WeaponQualification = LocalWeaponQualification.None, Weiyang = new(0, 3, "[account]", 10, 400000201) };
        var accountCompass = new LocalItemAsset(Guid.NewGuid(), accountCompassTpl, 1, 48, 6,
            new(0, 0, Binding: 0) { WeiyangCompass = new(1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0) },
            ImmutableArray.Create(new byte[119]), []);

        var beadPolicy = new LocalItemTradePolicy(1, true, hash);
        var beadTpl = new LocalItemTemplate(10342979u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, hash)
            { PvfGiftItem = true, AccountAfterFirstTrade = true, TradePolicy = beadPolicy };
        var freshBead = new LocalItemAsset(Guid.NewGuid(), beadTpl, 2, 0, 121, new(0, 0), ImmutableArray.Create(new byte[119]), []);

        var assets = new LocalAssetsSnapshot(owner, 1, 1, 0, [])
            { Gold = 100_000, Items = [sealedOdd, unsealedOdd, tradableCompass, accountCompass, freshBead] };

        var policy110 = new Client110MailTestPolicy(
            extended110: true,
            attachments: new() { [beadTpl.TemplateId] = new(beadTpl.TemplateId, hash, LocalMailAttachmentRule.TradeLimit) },
            tradeTemplates: new() { [beadTpl.TemplateId] = beadTpl },
            weiyangTemplates: new()
            {
                [oddTpl.TemplateId] = oddTpl,
                [tradableCompassTpl.TemplateId] = tradableCompassTpl,
                [accountCompassTpl.TemplateId] = accountCompassTpl
            });
        var policy100 = new Client110MailTestPolicy(
            extended110: false,
            attachments: new() { [beadTpl.TemplateId] = new(beadTpl.TemplateId, hash, LocalMailAttachmentRule.TradeLimit) },
            tradeTemplates: new() { [beadTpl.TemplateId] = beadTpl },
            weiyangTemplates: new() { [oddTpl.TemplateId] = oddTpl });

        // 2. 100-cap 严格模式：仍拒绝 space=47 辟邪玉与未交易过的 [trade limit] 宝珠
        Check.Throws<LocalPlayerMailRejectedException>(() => LocalPlayerMailRules.Plan(account, assets,
            new(1, sibling.Name, 0, [new(47, 3, oddTpl.TemplateId, 1)], "100cap odd"), policy100, now, Guid.NewGuid()));
        Check.Throws<LocalPlayerMailRejectedException>(() => LocalPlayerMailRules.Plan(account, assets,
            new(2, sibling.Name, 0, [new(0, 121, beadTpl.TemplateId, 1)], "100cap bead"), policy100, now, Guid.NewGuid()));

        // 3. 110CN 同账号邮寄：封装史诗辟邪玉 (space=47, slot=3) + 账绑司南 (space=48, slot=6) + 新鲜宝珠 (space=0, slot=121) 一次多附件成功
        var sameAcctPlan = LocalPlayerMailRules.Plan(account, assets,
            new(3, sibling.Name, 0, [new(47, 3, oddTpl.TemplateId, 1), new(48, 6, accountCompassTpl.TemplateId, 1), new(0, 121, beadTpl.TemplateId, 1)], "same-acct"),
            policy110, now, Guid.NewGuid());
        LocalPlayerMailValidation.ValidatePlan(account, assets, sameAcctPlan);
        var sameMail = sameAcctPlan.Recipient.Gameplay.Mailbox.Mails.Single();
        Check.Equal(3, sameMail.Attachments.Length);
        Check.True(sameMail.Attachments[2].Asset.Attributes.TradeState is null, "Same-account mail of fresh [trade limit] bead must not consume trade count");

        // 同账号收件人领取辟邪玉与司南入对应未央背包 47/48
        var materializedSameMail = sameMail with
        {
            Attachments = sameMail.Attachments.Select(a => a with { Asset = a.Asset.InstanceId == Guid.Empty ? a.Asset with { InstanceId = Guid.NewGuid() } : a.Asset }).ToImmutableArray()
        };
        var recvSibling = sibling with { Gameplay = sibling.Gameplay with { Mailbox = sameAcctPlan.Recipient.Gameplay.Mailbox with { Mails = [materializedSameMail] } } };
        var recvAccount = account with { Selected = recvSibling, Characters = [sender, recvSibling] };
        var recvAssets = new LocalAssetsSnapshot(owner, 1, recvSibling.Id, 0, []);
        var claimed = LocalMailboxRules.ClaimIntoInventory(recvAccount, recvAssets, materializedSameMail.Attachments.Select(a => a.ClaimId).ToImmutableArray());
        Check.True(claimed.Assets.Items.Any(i => i.Location == 47 && i.Template.TemplateId == oddTpl.TemplateId));
        Check.True(claimed.Assets.Items.Any(i => i.Location == 48 && i.Template.TemplateId == accountCompassTpl.TemplateId));
        Check.True(claimed.Assets.Items.Any(i => i.Location == 0 && i.Template.TemplateId == beadTpl.TemplateId));

        // 未封装辟邪玉仍被拒绝
        Check.Throws<LocalPlayerMailRejectedException>(() => LocalPlayerMailRules.Plan(account, assets,
            new(4, sibling.Name, 0, [new(47, 4, oddTpl.TemplateId, 1)], "unsealed"), policy110, now, Guid.NewGuid()));

        // 4. 110CN 跨账号邮寄：封装辟邪玉 + 可交易司南 + 新鲜 [trade limit] 1 [account] 宝珠均成功，且司南与宝珠托管实例推进 TradeState.Completed=1
        var crossPlan = LocalPlayerMailRules.PlanToRecipient(account, assets, remoteAccount, remoteChar.Id,
            new(5, remoteChar.Name, 0, [new(47, 3, oddTpl.TemplateId, 1), new(48, 5, tradableCompassTpl.TemplateId, 1), new(0, 121, beadTpl.TemplateId, 1)], "cross-acct"),
            policy110, now, Guid.NewGuid());
        var combinedBefore = account with { Characters = [sender, sibling, remoteChar] };
        LocalPlayerMailValidation.ValidatePlan(combinedBefore, assets, crossPlan);
        var crossMail = crossPlan.Recipient.Gameplay.Mailbox.Mails.Single();
        Check.Equal(1, crossMail.Attachments[1].Asset.Attributes.TradeState!.Completed);
        Check.Equal(1, crossMail.Attachments[2].Asset.Attributes.TradeState!.Completed);
        Check.True(crossMail.Attachments[2].Asset.Attributes.TradeState!.AccountAfterTrade);

        // 账绑司南不允许跨账号邮寄（AccountBound）
        try
        {
            LocalPlayerMailRules.PlanToRecipient(account, assets, remoteAccount, remoteChar.Id,
                new(6, remoteChar.Name, 0, [new(48, 6, accountCompassTpl.TemplateId, 1)], "bound compass"), policy110, now, Guid.NewGuid());
            throw new Exception("Account-bound compass must not cross accounts");
        }
        catch (LocalPlayerMailRejectedException ex) { Check.Equal(LocalPlayerMailError.AccountBound, ex.Error); }

        // 5. LocalCrossAccountMailModule 在 Client110Bridge=true 下必须兼容块加密末尾零填充的 C324 查询
        var crossModule = new LocalCrossAccountMailModule(new Client110MailSocialStore(account, assets, remoteAccount), policy110);
        var dummyInner = new KeyValuePair<RouteKey, IFrameHandler>[]
        {
            new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 324), new DelegateFrameHandler((_, _, _) => ValueTask.FromResult(new RouteResult("Inner")))),
            new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 94), new DelegateFrameHandler((_, _, _) => ValueTask.FromResult(new RouteResult("Inner")))),
            new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 315), new DelegateFrameHandler((_, _, _) => ValueTask.FromResult(new RouteResult("Inner"))))
        };
        var wrapped = crossModule.Routes(dummyInner).ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);
        var foundation = new FoundationExecutor();
        await using var session = new GameSession(8, new DelegateExecutor((cmd, ctx, ct) => cmd is SeedSessionCommand seed
            ? ValueTask.FromResult(new CommandEffect("Seed", new SeedRunOutcome(seed.Account, seed.Assets, seed.Run)))
            : foundation.ExecuteAsync(cmd, ctx, ct)));
        var sessionAccount = account with { OwnerGuid = session.Id };
        var sessionAssets = assets with { Owner = session.Id };
        crossModule = new LocalCrossAccountMailModule(new Client110MailSocialStore(sessionAccount, sessionAssets, remoteAccount), policy110);
        wrapped = crossModule.Routes(dummyInner).ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);
        await session.SubmitAsync(new SeedSessionCommand(sessionAccount, sessionAssets, LocalDungeonState.Empty), default);
        var sentFrames = new List<WirePacket>();
        var ctx110 = new RouteContext(session, (raw, _) =>
        {
            sentFrames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true
        };
        byte[] nameBytes = System.Text.Encoding.ASCII.GetBytes(remoteChar.Name);
        byte[] rawC324 = new PacketWriter().Block(nameBytes).U8(0).Bytes();
        int paddedLen = (rawC324.Length + 15) / 16 * 16;
        byte[] paddedC324 = new byte[paddedLen];
        rawC324.CopyTo(paddedC324, 0);
        var c324Pkt = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 324, 1, paddedC324), TransportKind.Game, PacketDirection.ClientToServer);
        var res324 = await wrapped[324].HandleAsync(c324Pkt, ctx110, default);
        Check.Equal("LocalPlayerMailRecipientFound", res324.Outcome);
        Check.Equal((byte)1, sentFrames.Single(f => f.Class == 1 && f.Opcode == 324).Body[0]);
    }

    private static Task Client110EquipmentRepairLazyPreheatAndCachedQuickRepairPercent()
    {
        const uint seonGreatswordId = 101031121u;
        string pvf110 = @"C:\Games\110CN\110CN\Script.pvf";
        string profile110 = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (File.Exists(pvf110) && File.Exists(profile110))
        {
            string cacheDir = Path.Combine(Path.GetTempPath(), "serve100-repair-cache-" + Guid.NewGuid().ToString("N"));
            try
            {
                // 1) 冷启动预热并落盘 commerce-item-sale-v3 缓存
                using (var coldProvider = new PvfResourceProvider(pvf110, profile110, cacheDir, stableSource: true, budgetPolicy: ResourceBudgetPolicy.Client110))
                {
                    var coldCatalog = new LocalCommerceCatalog(coldProvider);
                    coldCatalog.Prepare();
                    Check.Equal(150, coldCatalog.QuickRepairPercent);
                }

                // 2) 模拟云服重启：100% 命中磁盘缓存，QuickRepairPercent 仍必须为 150，且未预热神界武器 101031121 懒加载成功
                using (var warmProvider = new PvfResourceProvider(pvf110, profile110, cacheDir, stableSource: true, budgetPolicy: ResourceBudgetPolicy.Client110))
                {
                    var warmCatalog = new LocalCommerceCatalog(warmProvider);
                    warmCatalog.Prepare();
                    Check.Equal(150, warmCatalog.QuickRepairPercent);

                    var def = warmCatalog.FindRepair(seonGreatswordId);
                    Check.True(def is not null, "110CN FindRepair must lazily preheat unpreheated Seon weapon 101031121");
                    Check.Equal(116, def!.Grade);
                    Check.Equal(185600, def.RepairPrice);
                    Check.Equal((ushort)45, def.MaximumDurability);
                    Check.Equal(0.08415f, def.CostRate);
                    Check.True(def.SupportsCrafted);

                    // 3) 端到端检验单修 (Slot=12)、全部修理 (Slot=65535) 与副本快捷修理 (Quick=1)
                    var templates = new LocalPvfItemTemplates(warmProvider);
                    templates.Prepare([seonGreatswordId]);
                    var weaponTemplate = templates.Get(seonGreatswordId)
                        ?? throw new InvalidOperationException("Failed to prepare real Seon weapon 101031121");
                    var owner = Guid.NewGuid();
                    var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 1000, ["mp_max"] = 1000, ["strength"] = 100, ["vitality"] = 100,
            ["intelligence"] = 100, ["spirit"] = 100, ["fire_resistance"] = 0, ["water_resistance"] = 0,
            ["dark_resistance"] = 0, ["light_resistance"] = 0, ["inventory_limit"] = 10000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 10000
        }.ToImmutableDictionary());
                    var ch = new LocalCharacter(6, 0, "剑宗", 12, 110, 1, 1, stats, 175, 0, 500, 300, 5, 0, new string('A', 64))
                    {
                        Gameplay = LocalGameplayProfile.Empty with
                        {
                            Initialized = true,
                            Progression = LocalProgressionState.Empty with { Hp = 1000 }
                        }
                    };
                    var account = new LocalAccountSnapshot("cloud:1", owner, 1, LocalEntryPhase.TownReady, [ch], ch);
                    var wornWeapon = new LocalItemAsset(Guid.NewGuid(), weaponTemplate, 1, 3, 12,
                        new LocalItemAttributes(123456, 20), ImmutableArray.Create(new byte[119]), []);
                    // 模拟线上 +12 强化附魔神界武器（依赖 SupportsCrafted=true，覆盖 etc/upgrade.etc 113 项 & etc/amplifyupgrade.etc 112 项）
                    wornWeapon = LocalEquipmentCraftRules.WithAttributes(wornWeapon,
                        wornWeapon.Attributes with { Reinforcement = 12, Enchantment = 490712396 });
                    var assets = new LocalAssetsSnapshot(owner, 1, ch.Id, 1, [])
                    {
                        Gold = 10_000_000,
                        Items = [wornWeapon]
                    };

                    uint expectedNormalCost = LocalEquipmentRepairRules.Cost(def, 20);
                    Check.True(expectedNormalCost > 0);
                    var singlePlan = LocalEquipmentRepairRules.Plan(account, assets,
                        new LocalEquipmentRepairCommand(1, 3, 12, ushort.MaxValue, 0, 0), warmCatalog);
                    Check.Equal(assets.Gold - expectedNormalCost, singlePlan.Gold);
                    Check.Equal((ushort)45, LocalItemRules.All(singlePlan).Single().Attributes.Durability);

                    var allPlan = LocalEquipmentRepairRules.Plan(account, assets,
                        new LocalEquipmentRepairCommand(2, 0, 65535, ushort.MaxValue, 0, 0), warmCatalog);
                    Check.Equal(assets.Gold - expectedNormalCost, allPlan.Gold);
                    Check.Equal((ushort)45, LocalItemRules.All(allPlan).Single().Attributes.Durability);

                    var quickCatalog = new QuickRepairTestCatalog(warmCatalog);
                    var quickPlan = LocalEquipmentRepairRules.Plan(account, assets,
                        new LocalEquipmentRepairCommand(3, 0, 65535, ushort.MaxValue, 0, 1), quickCatalog);
                    uint expectedQuickCost = LocalEquipmentRepairRules.Cost(def, 20, warmCatalog.QuickRepairPercent);
                    Check.True(expectedQuickCost > expectedNormalCost);
                    Check.Equal(assets.Gold - expectedQuickCost, quickPlan.Gold);
                    Check.Equal((ushort)45, LocalItemRules.All(quickPlan).Single().Attributes.Durability);
                }
            }
            finally
            {
                try { if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, recursive: true); } catch { }
            }
        }

        // 4) 100 级零回归：命中缓存重启仍保有 QuickRepairPercent=150，且未预热武器不触发运行期懒加载
        using var effective100 = EffectiveConfiguration.Load(Program.Root);
        if (File.Exists(effective100.PvfPath) && File.Exists(effective100.ClientProfilePath))
        {
            string cache100 = Path.Combine(Path.GetTempPath(), "serve100-repair100-cache-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (var p1 = new PvfResourceProvider(effective100.PvfPath, effective100.ClientProfilePath, cache100, stableSource: true))
                {
                    var c1 = new LocalCommerceCatalog(p1);
                    c1.Prepare();
                    Check.Equal(150, c1.QuickRepairPercent);
                }
                using (var p2 = new PvfResourceProvider(effective100.PvfPath, effective100.ClientProfilePath, cache100, stableSource: true))
                {
                    var c2 = new LocalCommerceCatalog(p2);
                    c2.Prepare();
                    Check.Equal(150, c2.QuickRepairPercent);
                    Check.True(c2.FindRepair(27601) is null, "100-cap must keep strict preheat boundary before PreheatItem");
                    c2.PreheatItem(27601);
                    Check.True(c2.FindRepair(27601) is not null);
                }
            }
            finally
            {
                try { if (Directory.Exists(cache100)) Directory.Delete(cache100, recursive: true); } catch { }
            }
        }

        return Task.CompletedTask;
    }

    private sealed class QuickRepairTestCatalog(ILocalCommerceCatalog inner) : ILocalCommerceCatalog
    {
        public bool PaidQuickRepair => true;
        public int QuickRepairPercent => inner.QuickRepairPercent;
        public void RequireRepair(LocalCharacter character, uint sourceContext) => inner.RequireRepair(character, sourceContext);
        public LocalEquipmentRepairDefinition? FindRepair(uint template) => inner.FindRepair(template);
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template) => inner.ResolveNpc(character, npc, shop, template);
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity) => inner.ResolveCash(character, commodity);
        public uint SalePrice(uint template) => inner.SalePrice(template);
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null) => inner.DisassemblyRewards(template, random);
        public void RequireNpc(LocalCharacter character, uint npc) => inner.RequireNpc(character, npc);
    }

    private sealed record ClearTownRecoveryCommand : SessionCommand;
    private sealed record ClearTownRecoveryOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Cleared";
    }

    private sealed class ClearTownRecoveryExecutor(ICommandExecutor inner) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command switch
            {
                ClearTownRecoveryCommand => ValueTask.FromResult(new CommandEffect("ClearTownRecovery",
                    new ClearTownRecoveryOutcome([new LocalTownRecovery(Guid.Empty, 0, 0, Guid.Empty)]))),
                SeedSessionCommand seed => ValueTask.FromResult(new CommandEffect("SeedSession",
                    new ClearTownRecoveryOutcome([seed.Account, seed.Assets, seed.Run]))),
                _ => inner.ExecuteAsync(command, context, token)
            };
    }

    private sealed class AuraTeleportTestTowns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town, ushort area) => town == 38 && area == 1;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y)
            => (town, area) is (22, 1) or (38, 7) or (175, 0) or (14, 0) or (38, 1);
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => false;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => null;
    }

    private sealed class AuraTeleportTestCatalog(uint auraId, string auraHash) : ILocalTeleportCatalog
    {
        public LocalTeleportDefinition? Get(uint id) => null;
        public LocalAuraTeleportDefinition? GetAura(uint id) => id == auraId
            ? new LocalAuraTeleportDefinition(id, auraHash, 3, 300_000, [new LocalTownPoint(38, 7, 584, 229, 5)], new string('B', 64))
            : null;
    }

    private sealed class AuraTeleportTestWrite(LocalAccountSnapshot proposedAccount, LocalAssetsSnapshot proposedAssets, Action commit) : IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount { get; } = proposedAccount;
        public LocalAssetsSnapshot ProposedAssets { get; } = proposedAssets;
        public void Commit() => commit();
        public void Dispose() { }
    }

    private sealed class AuraTeleportTestStore(LocalAccountSnapshot account, LocalAssetsSnapshot assets) : ILocalAssetsStore
    {
        public LocalAccountSnapshot Account { get; private set; } = account;
        public LocalAssetsSnapshot Assets { get; private set; } = assets;

        public void Reset(LocalAccountSnapshot nextAccount, LocalAssetsSnapshot nextAssets)
        {
            Account = nextAccount;
            Assets = nextAssets;
        }

        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
            => Task.FromResult(Assets);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(
            LocalAccountSnapshot expected,
            LocalAssetsSnapshot before,
            LocalAssetsSnapshot next,
            CancellationToken token)
            => throw new NotSupportedException();

        public ValueTask<IPreparedLocalAssetsWrite> PrepareTeleportAsync(
            LocalAccountSnapshot expected,
            LocalAssetsSnapshot before,
            LocalTeleportPlan plan,
            CancellationToken token)
        {
            LocalTeleportRules.Validate(expected, before, plan);
            var nextChar = plan.Character with { Revision = expected.Selected!.Revision + 1 };
            var nextAssets = plan.Assets with { Revision = before.Revision + 1 };
            var nextChars = expected.Characters.Select(c => c.Id == nextChar.Id ? nextChar : c).ToImmutableArray();
            var nextAccount = expected with
            {
                Selected = nextChar,
                Characters = nextChars,
                LastSceneTransition = null
            };
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new AuraTeleportTestWrite(nextAccount, nextAssets, () =>
            {
                Account = nextAccount;
                Assets = nextAssets;
            }));
        }
    }

    private static async Task Client110AuraTeleportWorldNpcPeerCooldownVisibilityAndAtAvatarPvf()
    {
        static byte[] BuildC462(uint user, uint npc, uint town, byte area, ushort x, ushort y, byte dir)
            => new PacketWriter(18).U32(user).U32(npc).U32(town).U8(area).U16(x).U16(y).U8(dir).Bytes();

        // 1) 协议层：世界地图 / NPC / 同频道玩家三种形态 + 块加密零填充 + 100 级零回归
        byte[] liveWorld = BuildC462(uint.MaxValue, uint.MaxValue, 38, 7, 584, 229, 5);
        byte[] paddedWorld = new byte[32];
        liveWorld.CopyTo(paddedWorld, 0);
        var parsedWorld = Client110FestivalItemsPackets.ReadAuraTeleport110(paddedWorld);
        Check.Equal(uint.MaxValue, parsedWorld.User);
        Check.Equal(uint.MaxValue, parsedWorld.Npc);
        Check.Equal(38u, parsedWorld.Town);
        Check.Equal((byte)7, parsedWorld.Area);
        Check.Equal((ushort)584, parsedWorld.X);
        Check.Equal((ushort)229, parsedWorld.Y);
        Check.Equal((byte)5, parsedWorld.Direction);

        byte[] npcBody = BuildC462(uint.MaxValue, 100001774u, 175, 0, 520, 330, 5);
        var parsedNpc = Client110FestivalItemsPackets.ReadAuraTeleport110(npcBody);
        Check.Equal(100001774u, parsedNpc.Npc);
        Check.Equal(175u, parsedNpc.Town);

        byte[] peerBody = BuildC462(29u, uint.MaxValue, uint.MaxValue, byte.MaxValue, ushort.MaxValue, ushort.MaxValue, byte.MaxValue);
        var parsedPeer = Client110FestivalItemsPackets.ReadAuraTeleport110(peerBody);
        Check.Equal(29u, parsedPeer.User);

        // 100 级既有契约保持严格世界地图限制，不受 110CN 扩展影响
        Check.Throws<ProtocolException>(() => LocalAuraTeleportPackets.Read(npcBody));
        Check.Throws<ProtocolException>(() => LocalAuraTeleportPackets.Read(peerBody));

        // 畸形包拒绝
        Check.Throws<ProtocolException>(() => Client110FestivalItemsPackets.ReadAuraTeleport110(liveWorld[..17]));
        Check.Throws<ProtocolException>(() => Client110FestivalItemsPackets.ReadAuraTeleport110(BuildC462(0, uint.MaxValue, uint.MaxValue, byte.MaxValue, ushort.MaxValue, ushort.MaxValue, byte.MaxValue)));
        Check.Throws<ProtocolException>(() => Client110FestivalItemsPackets.ReadAuraTeleport110(BuildC462(uint.MaxValue, uint.MaxValue, 38, 7, 584, 229, 4)));
        Check.Throws<ProtocolException>(() => Client110FestivalItemsPackets.ReadAuraTeleport110(BuildC462(uint.MaxValue, uint.MaxValue, 256, 0, 100, 100, 5)));

        // ACK 462 冷却 7B 精确编码
        byte[] cdAck = Client110FestivalItemsPackets.AuraTeleportRejected7(22, 185);
        Check.Equal(7, cdAck.Length);
        Check.Equal((byte)0, cdAck[0]);
        Check.Equal((ushort)22, BinaryPrimitives.ReadUInt16LittleEndian(cdAck.AsSpan(1, 2)));
        Check.Equal(185u, BinaryPrimitives.ReadUInt32LittleEndian(cdAck.AsSpan(3, 4)));

        // 2) 端到端 Host + Executor + VisibilityHandler（含弓箭手 Job=16、单人零多余帧、冷却精确秒数、NPC、同频玩家与多人可见性）
        const uint auraId = 401590225u;
        string auraHash = new('C', 64);
        var auraTemplate = new LocalSpecialTemplate(auraId, LocalSpecialItemKind.Avatar, 9, 45, 1, ushort.MaxValue, auraHash);
        var wornAura = new LocalSpecialAsset(Guid.NewGuid(), auraTemplate, 3, 9, new LocalItemAttributes(123456, 45),
            new byte[153].ToImmutableArray(), new LocalAvatarDetail(Guid.NewGuid(), [], [], 0));
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 1000, ["mp_max"] = 1000, ["strength"] = 100, ["vitality"] = 100,
            ["intelligence"] = 100, ["spirit"] = 100, ["fire_resistance"] = 0, ["water_resistance"] = 0,
            ["dark_resistance"] = 0, ["light_resistance"] = 0, ["inventory_limit"] = 10000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 10000
        }.ToImmutableDictionary());

        long now = 2_000_000_000_000L;
        var initialChar = new LocalCharacter(17, 0, "ArcherHero", 16, 110, 1, 1, stats, 22, 1, 1884, 283, 5, 0, new string('A', 64))
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = LocalProgressionState.Empty with { Hp = 1000 },
                SpecialAssets = new LocalSpecialAssetsState([wornAura])
            }
        };

        var placeholderAccount = new LocalAccountSnapshot("cloud:9", Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [initialChar], initialChar);
        var placeholderAssets = new LocalAssetsSnapshot(placeholderAccount.OwnerGuid, 1, initialChar.Id, 1, []) { Items = [] };
        var store = new AuraTeleportTestStore(placeholderAccount, placeholderAssets);
        await using var runSession = new GameSession(16, new LocalTeleportExecutor(
            store,
            new AuraTeleportTestCatalog(auraId, auraHash),
            new AuraTeleportTestTowns(),
            new ClearTownRecoveryExecutor(new FoundationExecutor()),
            () => now));
        var account = placeholderAccount with { OwnerGuid = runSession.Id };
        var assets = placeholderAssets with { Owner = runSession.Id };
        store.Reset(account, assets);
        await runSession.SubmitAsync(new SeedSessionCommand(account, assets, LocalDungeonState.Empty), default);

        var routes = Client110SocialModule.Routes(
            Client110FestivalItemsModule.Routes([], Client110FestivalCatalog.Empty));
        var registry = new RouteRegistry(routes);
        Check.True(registry.TryGet(RouteTableBuilder.GameKey(Client110FestivalItemsPackets.AuraTeleportOpcode), out var c462Handler),
            "110CN route table must register C462 AuraTeleportHandler");

        var selfSent = new List<WirePacket>();
        var peersList = new List<RouteContext>();
        var selfCtx = new RouteContext(runSession, (raw, _) =>
        {
            selfSent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true,
            ChannelId = 1,
            OnlinePeers = () => peersList
        };
        peersList.Add(selfCtx);

        WirePacket MakeC462(ushort seq, byte[] body)
            => PacketCodec.Decode(
                PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, Client110FestivalItemsPackets.AuraTeleportOpcode, seq, body),
                TransportKind.Game,
                PacketDirection.ClientToServer);

        // 2a) 单人世界地图选点成功：严格 3 帧（1B ACK462 + 110CN N23 + 110CN N24），无多余帧
        var r1 = await c462Handler.HandleAsync(MakeC462(1, liveWorld), selfCtx, default);
        Check.Equal("Client110AuraTeleportUsed", r1.Outcome);
        Check.Equal(3, selfSent.Count);
        Check.Equal((byte)1, selfSent[0].Class);
        Check.Equal((ushort)462, selfSent[0].Opcode);
        Check.Bytes([1], selfSent[0].Body);
        Check.Equal((byte)0, selfSent[1].Class);
        Check.Equal((ushort)23, selfSent[1].Opcode);
        Check.Equal((byte)0, selfSent[2].Class);
        Check.Equal((ushort)24, selfSent[2].Opcode);
        var after1 = runSession.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        Check.Equal((ushort)38, after1.Town);
        Check.Equal((ushort)7, after1.Area);
        Check.Equal((ushort)584, after1.X);
        Check.Equal((ushort)229, after1.Y);
        Check.Equal(now, after1.Gameplay.AuraTeleportUsedAt);

        // 2b) 落地确认后处于冷却期（已过 115s，剩余 185s）：返回 7B ACK462 err=22 + remainSec=185
        await runSession.SubmitAsync(new ClearTownRecoveryCommand(), default);
        now += 115_000L;
        selfSent.Clear();
        var r2 = await c462Handler.HandleAsync(MakeC462(2, npcBody), selfCtx, default);
        Check.Equal("Client110AuraTeleportRejected", r2.Outcome);
        Check.Equal(1, selfSent.Count);
        Check.Equal((ushort)462, selfSent[0].Opcode);
        Check.Equal(7, selfSent[0].Body.Length);
        Check.Equal((byte)0, selfSent[0].Body[0]);
        Check.Equal((ushort)22, BinaryPrimitives.ReadUInt16LittleEndian(selfSent[0].Body.AsSpan(1, 2)));
        Check.Equal(185u, BinaryPrimitives.ReadUInt32LittleEndian(selfSent[0].Body.AsSpan(3, 4)));

        // 2c) 过冷却后点 NPC 列表选点成功
        now += 200_000L;
        selfSent.Clear();
        var r3 = await c462Handler.HandleAsync(MakeC462(3, npcBody), selfCtx, default);
        Check.Equal("Client110AuraTeleportUsed", r3.Outcome);
        Check.Equal(3, selfSent.Count);
        Check.Bytes([1], selfSent[0].Body);
        var after3 = runSession.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        Check.Equal((ushort)175, after3.Town);
        Check.Equal((ushort)0, after3.Area);
        Check.Equal((ushort)520, after3.X);
        Check.Equal((ushort)330, after3.Y);

        // 2d) 多人同频道在线场景：测试畸形包/私房目标拒绝不发可见性，再测试同频公开城镇玩家传送 + 离场/入场可见性同步
        await runSession.SubmitAsync(new ClearTownRecoveryCommand(), default);
        now += 305_000L;

        async Task<(GameSession Sess, RouteContext Ctx, List<WirePacket> Queued)> CreatePeerAsync(ushort id, string name, ushort town, ushort area, ushort x, ushort y)
        {
            var peerSess = new GameSession(8, new ClearTownRecoveryExecutor(new FoundationExecutor()));
            var peerChar = new LocalCharacter(id, 0, name, 0, 110, 1, 1, stats, town, area, x, y, 5, 0, new string('E', 64))
            {
                Gameplay = LocalGameplayProfile.Empty with
                {
                    Initialized = true,
                    Progression = LocalProgressionState.Empty with { Hp = 1000 }
                }
            };
            var peerAcc = new LocalAccountSnapshot($"peer:{id}", peerSess.Id, 1, LocalEntryPhase.TownReady, [peerChar], peerChar);
            var peerAssets = new LocalAssetsSnapshot(peerSess.Id, 1, id, 1, []);
            await peerSess.SubmitAsync(new SeedSessionCommand(peerAcc, peerAssets, LocalDungeonState.Empty), default);
            var queued = new List<WirePacket>();
            var peerCtx = new RouteContext(peerSess, (_, _) => ValueTask.CompletedTask, (_, _) => ValueTask.CompletedTask)
            {
                Client110Bridge = true,
                ChannelId = 1,
                OnlinePeers = () => peersList,
                TrySendBatch = (frames, gate) =>
                {
                    if (gate is not null && !gate()) return false;
                    foreach (var f in frames)
                        queued.Add(PacketCodec.Decode(f, TransportKind.Game, PacketDirection.ServerToClient));
                    return true;
                }
            };
            peersList.Add(peerCtx);
            return (peerSess, peerCtx, queued);
        }

        var oldPeer = await CreatePeerAsync(28, "OldTownPeer", 175, 0, 400, 260);
        var targetPeer = await CreatePeerAsync(29, "TargetPeer", 14, 0, 912, 282);
        var privatePeer = await CreatePeerAsync(30, "SeriaPeer", 38, 1, 470, 220);
        await using var _d1 = oldPeer.Sess;
        await using var _d2 = targetPeer.Sess;
        await using var _d3 = privatePeer.Sess;

        // 畸形包 & 赛丽亚房内玩家目标：必回 7B ACK462 err=23，且 0 额外可见性广播
        selfSent.Clear();
        var rBad = await c462Handler.HandleAsync(MakeC462(4, new byte[10]), selfCtx, default);
        Check.Equal("Client110AuraTeleportRejected", rBad.Outcome);
        Check.Equal(1, selfSent.Count);
        Check.Equal((ushort)23, BinaryPrimitives.ReadUInt16LittleEndian(selfSent[0].Body.AsSpan(1, 2)));
        Check.Equal(0, oldPeer.Queued.Count);
        Check.Equal(0, targetPeer.Queued.Count);

        selfSent.Clear();
        byte[] privatePeerBody = BuildC462(30u, uint.MaxValue, uint.MaxValue, byte.MaxValue, ushort.MaxValue, ushort.MaxValue, byte.MaxValue);
        var rPrivate = await c462Handler.HandleAsync(MakeC462(5, privatePeerBody), selfCtx, default);
        Check.Equal("Client110AuraTeleportRejected", rPrivate.Outcome);
        Check.Equal(1, selfSent.Count);
        Check.Equal((ushort)23, BinaryPrimitives.ReadUInt16LittleEndian(selfSent[0].Body.AsSpan(1, 2)));
        Check.Equal(0, oldPeer.Queued.Count);

        // 公开城镇玩家传送：飞到 (14, 0, 912, 282)，且三方可见性全部准确同步
        selfSent.Clear();
        var rPeer = await c462Handler.HandleAsync(MakeC462(6, peerBody), selfCtx, default);
        Check.Equal("Client110AuraTeleportUsed", rPeer.Outcome);
        var after4 = runSession.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        Check.Equal((ushort)14, after4.Town);
        Check.Equal((ushort)0, after4.Area);
        Check.Equal((ushort)912, after4.X);
        Check.Equal((ushort)282, after4.Y);
        Check.True(selfSent.Any(f => f.Class == 1 && f.Opcode == 462 && f.Body.Length == 1 && f.Body[0] == 1));
        Check.True(selfSent.Any(f => f.Class == 0 && f.Opcode == 2), "Arriving player must receive target town peer N2 Mode0");
        // Unrelated viewers remove the actor. N23 keeps a party or raid member visible in the group.
        var departure = oldPeer.Queued.Single(f => f.Class == 0 && f.Opcode == 6);
        Check.Bytes(LocalSocialPresencePackets.Remove(after4.Id), departure.Body);
        Check.True(oldPeer.Queued.All(f => f.Class != 0 || f.Opcode != 23));
        Check.True(targetPeer.Queued.Any(f => f.Class == 0 && f.Opcode == 2)
            && targetPeer.Queued.Any(f => f.Class == 0 && f.Opcode == 23)
            && targetPeer.Queued.All(f => f.Class != 0 || f.Opcode != 24),
            "Target town peer must receive arriving player N2 Mode0 + N23 Area without N24 Town");

        // 3) 真实 110CN PVF 验证：异性职业 /at_avatar/aura/ 与全职业个人移动光环全部加载，群体召唤光环不误授个人移动
        string pvf110 = @"C:\Games\110CN\110CN\Script.pvf";
        string profile110 = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (File.Exists(pvf110) && File.Exists(profile110))
        {
            using var provider = new PvfResourceProvider(pvf110, profile110, budgetPolicy: ResourceBudgetPolicy.Client110);
            var catalog = new LocalTeleportCatalog(provider);
            Check.True(catalog.UnavailableReason is null, catalog.UnavailableReason ?? "");
            Check.True(catalog.AuraUnavailableReason is null, catalog.AuraUnavailableReason ?? "");

            // 原被漏掉的 /at_avatar/aura/ 异性职业光环
            var atGunnerSolo = catalog.GetAura(1700003u);
            Check.True(atGunnerSolo is not null, "at_avatar/aura solo teleport aura 1700003 must load");
            Check.Equal((byte)2, atGunnerSolo!.NativeMode);
            Check.Equal(600_000u, atGunnerSolo.CooldownMilliseconds);

            var atMageUpgrade = catalog.GetAura(107590018u);
            Check.True(atMageUpgrade is not null, "at_avatar/aura upgrade solo teleport aura 107590018 must load");
            Check.Equal((byte)3, atMageUpgrade!.NativeMode);
            Check.Equal(420_000u, atMageUpgrade.CooldownMilliseconds);

            // 全职业升级瞬移光环
            var anni15 = catalog.GetAura(401590225u);
            Check.True(anni15 is not null, "15th anniversary aura 401590225 must load");
            Check.Equal((byte)3, anni15!.NativeMode);
            Check.Equal(300_000u, anni15.CooldownMilliseconds);

            // [party teleport] 群体召唤光环不误授个人 C462
            Check.True(catalog.GetAura(106590015u) is null, "Party teleport aura 106590015 must not authorize solo C462");
        }
    }

    private sealed class InMemoryAccountFlagStore(LocalAccountSnapshot account, LocalAssetsSnapshot assets)
        : ILocalAssetsStore, ILocalClient110AccountFlagStore
    {
        public LocalAccountSnapshot CurrentAccount { get; private set; } = account;
        public LocalAssetsSnapshot CurrentAssets { get; private set; } = assets;

        public void Seed(LocalAccountSnapshot acc, LocalAssetsSnapshot ast)
        {
            CurrentAccount = acc;
            CurrentAssets = ast;
        }

        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
            => Task.FromResult(CurrentAssets);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => throw new NotSupportedException();

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetMoveAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetMove request, LocalAssetsSnapshot next, LocalAssetMoveResult result, CancellationToken token)
            => throw new NotSupportedException();

        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, LocalRewardReceipt? receipt, CancellationToken token)
            => throw new NotSupportedException();

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAccountFlagUpgradeAsync(
            LocalAccountSnapshot expected,
            LocalAssetsSnapshot before,
            LocalClient110AccountFlagPlan plan,
            Client110AccountFlagCatalog catalog,
            CancellationToken token)
        {
            LocalClient110AccountFlagRules.ValidatePlan(expected, before, plan, catalog);
            bool shared = before.AccountCargoGold != plan.Assets.AccountCargoGold
                || !LocalItemRules.SameSharedAssets(before, plan.Assets);
            var nextAssets = plan.Assets with
            {
                Revision = checked(before.Revision + 1),
                AccountRevision = shared ? checked(before.AccountRevision + 1) : before.AccountRevision
            };
            var nextAccount = LocalAssetsRules.ProposedGameplayAccount(expected, before, plan.Character, nextAssets)
                with { Adventure = plan.Adventure };
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new PreparedWrite(this, nextAccount, nextAssets));
        }

        private sealed class PreparedWrite(InMemoryAccountFlagStore owner, LocalAccountSnapshot nextAccount, LocalAssetsSnapshot nextAssets) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount => nextAccount;
            public LocalAssetsSnapshot ProposedAssets => nextAssets;
            public void Commit()
            {
                owner.CurrentAccount = nextAccount;
                owner.CurrentAssets = nextAssets;
            }
            public void Dispose() { }
        }
    }

    private static async Task Client110AdventureLevelBonusAndAccountFlagUpgradeFlow()
    {
        // 1) 配置表默认与真实 110CN PVF etc/accountflagsystem.cos 解析一致
        var catalog = Client110AccountFlagCatalog.Default;
        Check.Equal((byte)110, catalog.LimitLevel);
        Check.Equal(100380070u, catalog.DefaultFlagItemId);
        Check.Equal(5, catalog.FlagAdvancements.Count);
        Check.Equal(16, catalog.GemAdvancements.Count);
        Check.Equal(12, catalog.FlagUpgrades.Count);

        string pvf110 = @"C:\Games\110CN\110CN\Script.pvf";
        string profile110 = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (File.Exists(pvf110) && File.Exists(profile110))
        {
            using var provider = new PvfResourceProvider(pvf110, profile110, budgetPolicy: ResourceBudgetPolicy.Client110);
            var parsed = Client110AccountFlagResources.Read(provider);
            Check.Equal(100380070u, parsed.DefaultFlagItemId);
            Check.Equal(5, parsed.FlagAdvancements.Count);
            Check.Equal(16, parsed.GemAdvancements.Count);
            Check.Equal(12, parsed.FlagUpgrades.Count);
            Check.Equal(100380071u, parsed.FlagAdvancements[100380066u].NextItemId);
            Check.Equal(90028u, parsed.GemAdvancements[90007u].NextItemId);
        }

        // 2) C2101 (21B + 3B Cast5 补零) 与 ACK2101 (U8(1)+13B) 编解码
        var c2101Pad24 = new byte[24];
        BinaryPrimitives.WriteInt32LittleEndian(c2101Pad24.AsSpan(13, 4), 0);
        BinaryPrimitives.WriteInt32LittleEndian(c2101Pad24.AsSpan(17, 4), 4);
        var decoded2101 = LocalAdventurePackets.ReadAccountFlagUpgrade110(c2101Pad24);
        Check.Equal(0, decoded2101.OperationType);
        Check.Equal(4, decoded2101.Slot);

        byte[] ack2101 = LocalAdventurePackets.AccountFlagUpgradeAck110(0, 1, 4, true);
        Check.Equal(14, ack2101.Length);
        Check.Equal((byte)1, ack2101[0]);
        Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(ack2101.AsSpan(1, 4)));
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(ack2101.AsSpan(5, 4)));
        Check.Equal(4, BinaryPrimitives.ReadInt32LittleEndian(ack2101.AsSpan(9, 4)));
        Check.Equal((byte)1, ack2101[13]);

        // 3) 110CN 职业收集放宽至 Lv110
        var advDir = new LocalAdventureDirectory(ImmutableDictionary<ushort, byte>.Empty.Add((ushort)((1 << 8) | 1), 1));
        var emptyStats = new LocalCharacterStats(ImmutableDictionary<string, long>.Empty);
        var lv110Char = new LocalCharacter(1, 1, "AdvHero", 1, 110, 1, 1, emptyStats, 38, 0, 100, 100, 0, 0, "")
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = new LocalProgressionState(0, 0, 0, (2 << 4) | 1, 156, 156, 0, 1000, 1000)
            }
        };
        Check.Equal((ushort)((1 << 8) | 1), advDir.Profession(lv110Char));

        // 4) 端到端 C2101：通用材料栏 + 普通背包 + 账号金库混合扣料与金币，升级勋章/守护珠/强化(含保底)
        var eco = new LocalAdventureEconomyCatalog(
            MaximumLevel: 50,
            Thresholds: ImmutableDictionary<int, ulong>.Empty.Add(1, 0UL).Add(2, 500_000_000UL).Add(3, 530_000_000UL),
            MaxLevelExperienceRate: 0.3m,
            MinimumCharge: 1000,
            FullCharge: 10000,
            CapsuleCount: 1,
            MinimumCharacterLevel: 50,
            MaximumCharacterLevel: 109,
            CapsuleExperience: 1000,
            ExchangeExperience: 1000,
            Shops: ImmutableDictionary<byte, LocalAdventureShop>.Empty.Add(0, new(1000, false)),
            Offers: ImmutableDictionary<(byte, uint), LocalAdventureOffer>.Empty)
        {
            CharacterMaxLevel = 110,
            FourStatsByLevel = [new(100, 100, 100, 100), new(110, 110, 110, 110)]
        };

        Guid owner = Guid.NewGuid();
        var account = new LocalAccountSnapshot(
            Account: "cloud:1001",
            OwnerGuid: owner,
            Epoch: 1,
            Phase: LocalEntryPhase.TownReady,
            Characters: [lv110Char],
            Selected: lv110Char)
        {
            Adventure = new LocalAdventureState { Name = "测试冒险团", CreatedDate = 20261128u, Level = 2, LevelExperience = 123456UL, Points0 = 77 },
            AdventureEconomy = eco,
            AccountCargoGold = 5_000_000L
        };

        var coreTpl = new LocalItemTemplate(Client110AccountFlagCatalog.EnergyCoreItemId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 99999, 0, 1, 0xFFFF, new string('1', 64));
        var superTpl = new LocalItemTemplate(Client110AccountFlagCatalog.SuperEnergyCoreItemId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 99999, 0, 1, 0xFFFF, new string('2', 64))
        { AccountCommonInventory = true };

        // 故意拆分材料：能量核心 500 在普通背包 + 500 在账号金库；超导核心 35 在账号通用材料栏；背包金币仅 50_000（需从账号金库补扣）
        static ImmutableArray<byte> MakeRaw(uint id)
        {
            var raw = new byte[119];
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), id);
            return [.. raw];
        }
        var items = ImmutableArray.Create(
            new LocalItemAsset(Guid.NewGuid(), coreTpl, 500u, 0, 121, new(0, 0), MakeRaw(coreTpl.TemplateId), []),
            new LocalItemAsset(Guid.NewGuid(), coreTpl, 500u, 12, 0, new(0, 0), MakeRaw(coreTpl.TemplateId), []),
            new LocalItemAsset(Guid.NewGuid(), superTpl, 35u, LocalItemRules.CommonInventoryLocation, 0, new(0, 0), MakeRaw(superTpl.TemplateId), []));

        var assets = new LocalAssetsSnapshot(owner, 1, lv110Char.Id, 1, [])
        {
            Items = items,
            Gold = 50_000L,
            AccountCargoCapacity = 16,
            AccountCargoGold = 5_000_000L
        };

        var store = new InMemoryAccountFlagStore(account, assets);
        var seededSession = new GameSession(32, new LocalClient110AccountFlagExecutor(store, store, catalog, new AccountFlagSeedExecutor()));
        account = account with { OwnerGuid = seededSession.Id };
        assets = assets with { Owner = seededSession.Id };
        store.Seed(account, assets);
        await seededSession.SubmitAsync(new AccountFlagSeedCommand(account, assets));

        var sent = new List<WirePacket>();
        RouteContext MakeCtx() => new(
            seededSession,
            (raw, _) =>
            {
                sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        // 4a) 进城同步必须下发 N1331 (含 0x20C4 infoBlob + +0x209C 40B 默认勋章与4守护珠) 和 N1337
        await Client110AccountFlagModule.SynchronizeTown110Async(MakeCtx(), store.CurrentAccount, 1, CancellationToken.None, catalog);
        var n1331Init = sent.Single(p => p.Class == 0 && p.Opcode == LocalAdventurePackets.ProfileNotice);
        var n1337Init = sent.Single(p => p.Class == 0 && p.Opcode == LocalAdventurePackets.ProgressNotice);
        Check.True(n1337Init.Body.Length >= 42, "N1337 must carry actor + 36B progress block + 4B flags");
        // 解析 N1331: I32(0) + U16(actor) + U32(date) + 4*U8 + U32(blobLen) + blob
        int blobLen = BinaryPrimitives.ReadInt32LittleEndian(n1331Init.Body.AsSpan(14, 4));
        Check.Equal(LocalAdventurePackets.InfoBlob110Bytes, blobLen);
        var blobSpan = n1331Init.Body.AsSpan(18, blobLen);
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(blobSpan.Slice(0, 4)));
        Check.Equal(123456UL, BinaryPrimitives.ReadUInt64LittleEndian(blobSpan.Slice(8, 8)));
        Check.Equal(77UL, BinaryPrimitives.ReadUInt64LittleEndian(blobSpan.Slice(LocalAdventurePackets.InfoBlob110PointsOffset, 8)));
        Check.Equal(100380070u, BinaryPrimitives.ReadUInt32LittleEndian(blobSpan.Slice(LocalAdventurePackets.InfoBlob110AccountFlagOffset, 4)));
        Check.Equal((byte)0, blobSpan[LocalAdventurePackets.InfoBlob110AccountFlagOffset + 4]);
        Check.Equal(90004u, BinaryPrimitives.ReadUInt32LittleEndian(blobSpan.Slice(LocalAdventurePackets.InfoBlob110AccountFlagOffset + 8, 4)));
        Check.Equal(90024u, BinaryPrimitives.ReadUInt32LittleEndian(blobSpan.Slice(LocalAdventurePackets.InfoBlob110AccountFlagOffset + 32, 4)));

        // 4b) C2101 勋章升级 (op=0, slot=4): 100380070 -> 100380067 (扣 825 能量核心, 11 超导核心, 100_000 金币)
        var routeHandler = Client110AccountFlagModule.Routes(catalog).Single().Value;
        sent.Clear();
        var resFlagAdv = await routeHandler.HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, LocalAdventurePackets.AccountFlagUpgradeOpcode, 2, false, c2101Pad24, c2101Pad24),
            MakeCtx(),
            CancellationToken.None);
        Check.True(resFlagAdv.Outcome == "Client110AccountFlagSucceeded", $"Expected Succeeded, got {resFlagAdv.Outcome}: {resFlagAdv.Detail}");
        Check.Equal(100380067u, store.CurrentAccount.Adventure.AccountFlag!.FlagItemId);
        Check.Equal(0L, store.CurrentAssets.Gold);
        Check.Equal(4_950_000L, store.CurrentAssets.AccountCargoGold);
        Check.Equal(175u, LocalItemRules.All(store.CurrentAssets).Where(r => r.Template.TemplateId == Client110AccountFlagCatalog.EnergyCoreItemId).Sum(r => r.Count));
        Check.Equal(24u, LocalItemRules.All(store.CurrentAssets).Where(r => r.Template.TemplateId == Client110AccountFlagCatalog.SuperEnergyCoreItemId).Sum(r => r.Count));
        // 必须发 N14 (背包), N13 (通用材料栏 & 账号金库), N1331 (含新勋章 100380067), ACK2101
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 14), "Must emit N14 ordinary bag delta");
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 13), "Must emit N13 cargo/common inventory update");
        var n1331After = sent.Single(p => p.Class == 0 && p.Opcode == LocalAdventurePackets.ProfileNotice);
        Check.Equal(100380067u, BinaryPrimitives.ReadUInt32LittleEndian(n1331After.Body.AsSpan(18 + LocalAdventurePackets.InfoBlob110AccountFlagOffset, 4)));
        var ackFlagAdv = sent.Single(p => p.Class == 1 && p.Opcode == LocalAdventurePackets.AccountFlagUpgradeOpcode);
        Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(ackFlagAdv.Body.AsSpan(1, 4)));
        Check.Equal((byte)1, ackFlagAdv.Body[13]);

        // 4c) C2101 守护珠 0 升级 (op=0, slot=0): 90004 -> 90005 (扣 98 能量核心, 1 超导核心, 112_500 金币)
        sent.Clear();
        var c2101Gem0 = new byte[21];
        BinaryPrimitives.WriteInt32LittleEndian(c2101Gem0.AsSpan(13, 4), 0);
        BinaryPrimitives.WriteInt32LittleEndian(c2101Gem0.AsSpan(17, 4), 0);
        var resGem0 = await routeHandler.HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, LocalAdventurePackets.AccountFlagUpgradeOpcode, 3, false, c2101Gem0, c2101Gem0),
            MakeCtx(),
            CancellationToken.None);
        Check.Equal("Client110AccountFlagSucceeded", resGem0.Outcome);
        Check.Equal(90005u, store.CurrentAccount.Adventure.AccountFlag!.Gem0ItemId);

        // 4d) C2101 勋章强化 (+0 -> +1 100% 成功)
        sent.Clear();
        var c2101Upgrade = new byte[21];
        BinaryPrimitives.WriteInt32LittleEndian(c2101Upgrade.AsSpan(13, 4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(c2101Upgrade.AsSpan(17, 4), 4);
        var resUp1 = await routeHandler.HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, LocalAdventurePackets.AccountFlagUpgradeOpcode, 4, false, c2101Upgrade, c2101Upgrade),
            MakeCtx(),
            CancellationToken.None);
        Check.Equal("Client110AccountFlagSucceeded", resUp1.Outcome);
        Check.Equal((byte)1, store.CurrentAccount.Adventure.AccountFlag!.UpgradeLevel);

        // 4e) 勋章 +4 强化失败累计保底 (+100000 ppm) 且不掉级，随后 roll>=400000 升至 +5 并清零保底
        var atPlus4 = store.CurrentAccount with
        {
            Adventure = store.CurrentAccount.Adventure with
            {
                AccountFlag = store.CurrentAccount.Adventure.AccountFlag! with { UpgradeLevel = 4, UpgradeBonusRatePpm = 0 }
            }
        };
        var failPlan = LocalClient110AccountFlagRules.Plan(
            atPlus4, store.CurrentAssets, new LocalClient110AccountFlagUpgradeCommand(1, 4, 5, DeterministicRoll: 100),
            catalog, DateTimeOffset.UtcNow, 100, out int failErr, out _);
        Check.Equal(0, failErr);
        Check.True(failPlan is not null && !failPlan.Succeeded, "+4 roll=100 (<500000) must fail cleanly");
        Check.Equal((byte)4, failPlan!.Adventure.AccountFlag!.UpgradeLevel);
        Check.Equal(100_000, failPlan.Adventure.AccountFlag.UpgradeBonusRatePpm);

        var afterFailAcc = atPlus4 with
        {
            Adventure = failPlan.Adventure,
            AccountCargoGold = failPlan.Assets.AccountCargoGold,
            AssetRevision = failPlan.Assets.AccountRevision
        };
        var pityPassPlan = LocalClient110AccountFlagRules.Plan(
            afterFailAcc, failPlan.Assets, new LocalClient110AccountFlagUpgradeCommand(1, 4, 6, DeterministicRoll: 400_000),
            catalog, DateTimeOffset.UtcNow, 400_000, out int passErr, out _);
        Check.Equal(0, passErr);
        Check.True(pityPassPlan is not null && pityPassPlan.Succeeded, "With 100k pity bonus, effective fail is 400k so roll=400k must succeed");
        Check.Equal((byte)5, pityPassPlan!.Adventure.AccountFlag!.UpgradeLevel);
        Check.Equal(0, pityPassPlan.Adventure.AccountFlag.UpgradeBonusRatePpm);

        // 4f) 材料不足优雅拒绝，不扣资产、不断线，并下发中文系统公告提示
        sent.Clear();
        var resNoMat = await routeHandler.HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, LocalAdventurePackets.AccountFlagUpgradeOpcode, 7, false, c2101Pad24, c2101Pad24),
            MakeCtx(),
            CancellationToken.None);
        Check.Equal("Client110AccountFlagRejected", resNoMat.Outcome);
        var ackReject = sent.Single(p => p.Class == 1 && p.Opcode == LocalAdventurePackets.AccountFlagUpgradeOpcode);
        Check.Equal(22, BinaryPrimitives.ReadInt32LittleEndian(ackReject.Body.AsSpan(1, 4)));
        Check.Equal((byte)0, ackReject.Body[13]);
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == LocalServerNoticePackets.Opcode),
            "Rejected account flag upgrade should also send a readable announcement notice");

        // 4g) SpecialLobby 特殊频道 (如 ch88 盖波加等候区, Phase=Selected + SpecialLobby) 下强化勋章 (+1 -> +2) 必须放行
        var lobbyAccount = store.CurrentAccount with { Phase = LocalEntryPhase.Selected };
        var lobbyChan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(170, 2, 600, 200, 0))
        {
            SpecialChannelId = 88,
            PendingPlacement = false,
            RelaxedClient110Admission = true
        };
        store.Seed(lobbyAccount, store.CurrentAssets);
        await seededSession.SubmitAsync(new AccountFlagSeedCommand(lobbyAccount, store.CurrentAssets, lobbyChan));
        sent.Clear();
        var resLobbyUp2 = await routeHandler.HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, LocalAdventurePackets.AccountFlagUpgradeOpcode, 8, false, c2101Upgrade, c2101Upgrade),
            MakeCtx(),
            CancellationToken.None);
        Check.Equal("Client110AccountFlagSucceeded", resLobbyUp2.Outcome);
        Check.Equal((byte)2, store.CurrentAccount.Adventure.AccountFlag!.UpgradeLevel);
    }

    private static async Task Client110GuildP0P1P2FullSuiteE2E()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var cp936 = Encoding.GetEncoding(54936);

        // 1. Padding 裁剪回归（覆盖全部 P0/P1/P2 新公会 C2S）
        static byte[] PadTo(byte[] body, int bs)
        {
            int rem = body.Length % bs;
            int total = rem == 0 ? body.Length : body.Length + (bs - rem);
            byte[] buf = new byte[total];
            body.CopyTo(buf, 0);
            return buf;
        }
        Check.Equal(4, Client110PacketCodec.TrimKnownC2SPadding(1, 346, PadTo(new byte[4], 4)).Length);
        Check.Equal(5, Client110PacketCodec.TrimKnownC2SPadding(1, 740, PadTo([2, 0x0F, 0x01, 0, 0], 16)).Length);
        Check.Equal(4, Client110PacketCodec.TrimKnownC2SPadding(1, 779, PadTo([3, 0, 2, 0], 16)).Length);
        Check.Equal(8, Client110PacketCodec.TrimKnownC2SPadding(1, 826, PadTo([1, 0, 0, 0, 2, 0, 0, 0], 16)).Length);
        byte[] c1297Logical = new byte[18];
        for (int i = 0; i < 13; i++) c1297Logical[i] = (byte)(0xA0 + i); // 非零垃圾栈头
        BinaryPrimitives.WriteUInt32LittleEndian(c1297Logical.AsSpan(13, 4), 490011648u);
        c1297Logical[17] = 10;
        Check.Equal(18, Client110PacketCodec.TrimKnownC2SPadding(1, 1297, PadTo(c1297Logical, 16)).Length);
        Check.Equal(2, Client110PacketCodec.TrimKnownC2SPadding(1, 1299, PadTo([1, 0], 8)).Length);
        Check.Equal(2, Client110PacketCodec.TrimKnownC2SPadding(1, 1498, PadTo([1, 0], 16)).Length);

        // 2. 构建持久化临时存储 + 两个同公会角色会话（会长 + 普通成员） + 一个无公会角色
        string tempPath = Path.Combine(Path.GetTempPath(), $"guild110_e2e_{Guid.NewGuid():N}.json");
        try
        {
            var extStore = new Client110GuildStateStore(tempPath);
            var owner1 = Guid.NewGuid();
            var owner2 = Guid.NewGuid();
            var owner3 = Guid.NewGuid();
            var guildMembership1 = new LocalGuildMembership(1001u, "星辰公会", 1, 1u);
            var guildMembership2 = new LocalGuildMembership(1001u, "星辰公会", 4, 1u);

            var stats = new LocalCharacterStats(ImmutableDictionary<string, long>.Empty);
            var chMaster = new LocalCharacter(101, 1, "星辰会长", 0, 110, 0, 0, stats, 38, 1, 450, 210, 5, 0, "")
            {
                Gameplay = LocalGameplayProfile.Empty with { Initialized = true, Guild = guildMembership1 }
            };
            var chMember = new LocalCharacter(102, 1, "星辰会员", 1, 110, 0, 0, stats, 38, 1, 460, 210, 5, 0, "")
            {
                Gameplay = LocalGameplayProfile.Empty with { Initialized = true, Guild = guildMembership2 }
            };
            var chSolo = new LocalCharacter(103, 1, "散人玩家", 2, 110, 0, 0, stats, 38, 1, 470, 210, 5, 0, "")
            {
                Gameplay = LocalGameplayProfile.Empty with { Initialized = true, Guild = null }
            };

            var accMaster = new LocalAccountSnapshot("cloud:101", owner1, 1, LocalEntryPhase.TownReady, [chMaster], chMaster);
            var accMember = new LocalAccountSnapshot("cloud:102", owner2, 1, LocalEntryPhase.TownReady, [chMember], chMember);
            var accSolo = new LocalAccountSnapshot("cloud:103", owner3, 1, LocalEntryPhase.TownReady, [chSolo], chSolo);
            var assetsMaster = new LocalAssetsSnapshot(owner1, 1, chMaster.Id, 1, []);
            var assetsMember = new LocalAssetsSnapshot(owner2, 1, chMember.Id, 1, []);
            var assetsSolo = new LocalAssetsSnapshot(owner3, 1, chSolo.Id, 1, []);

            async Task<(GameSession Session, List<WirePacket> Sent, RouteContext Ctx)> CreateSession(
                LocalAccountSnapshot acct, LocalAssetsSnapshot assets, Func<IReadOnlyList<RouteContext>> peers)
            {
                var session = new GameSession(32, new AccountFlagSeedExecutor());
                var ownedAcct = acct with { OwnerGuid = session.Id };
                var ownedAssets = assets with { Owner = session.Id };
                await session.SubmitAsync(new AccountFlagSeedCommand(ownedAcct, ownedAssets), CancellationToken.None);
                var sent = new List<WirePacket>();
                var ctx = new RouteContext(
                    session,
                    (raw, _) =>
                    {
                        sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                        return ValueTask.CompletedTask;
                    },
                    (_, _) => ValueTask.CompletedTask)
                {
                    Client110Bridge = true,
                    OnlinePeers = peers
                };
                return (session, sent, ctx);
            }

            RouteContext? ctxMaster = null, ctxMember = null, ctxSolo = null;
            IReadOnlyList<RouteContext> AllPeers() => new[] { ctxMaster, ctxMember, ctxSolo }.Where(c => c is not null).Cast<RouteContext>().ToArray();

            var (sMaster, sentMaster, cm) = await CreateSession(accMaster, assetsMaster, AllPeers);
            var (sMember, sentMember, cmem) = await CreateSession(accMember, assetsMember, AllPeers);
            var (sSolo, sentSolo, cs) = await CreateSession(accSolo, assetsSolo, AllPeers);
            ctxMaster = cm; ctxMember = cmem; ctxSolo = cs;

            var coreGuild = new LocalGuildSnapshot(1001u, "星辰公会", 1u,
            [
                new(chMaster.Id, chMaster.Name, chMaster.Job, 0, chMaster.Level, 1),
                new(chMember.Id, chMember.Name, chMember.Job, 0, chMember.Level, 4)
            ]);

            var fixedNow = new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);

            // 3. P0 资源产出（刷图 + 捐献）+ 进城自动出勤 + 大厅投影
            // 验证刷图通关与捐献只推 N70 刷新公会信息，绝不误推 N1714（否则客户端 0x4a62540 会弹周贡献换算居中弹窗）
            await Client110GuildHallModule.AwardDungeonClearAsync(ctxMaster, extStore, null, 100003305u, 1, CancellationToken.None, fixedNow);
            await Client110GuildHallModule.AwardChatDonationAsync(ctxMaster, extStore, 1001u, 1_000_000u, 2, CancellationToken.None, fixedNow);
            Check.True(sentMaster.All(p => !(p.Class == 0 && p.Opcode == 1714)), "通关/捐献严禁误发 N1714 周贡献换算弹窗");

            // 预写入 25 条历史聊天，验证 N2081 硬截断 <= 20 条 × 1040B
            for (int i = 0; i < 25; i++)
                Client110GuildManageModule.RecordGuildChat(extStore, 1001u, chMember.Id, chMember.Name, chMember.Job, $"历史消息#{i}", fixedNow.AddSeconds(i));

            sentMaster.Clear();
            sentMember.Clear();
            await Client110GuildManageModule.ProjectTownEntryAsync(ctxMaster, coreGuild, extStore, 3, CancellationToken.None, fixedNow);
            await Client110GuildHallModule.ProjectTownHallAsync(ctxMaster, coreGuild, extStore, 3, CancellationToken.None, fixedNow);
            await Client110GuildSocialExtModule.ProjectTownEntryAsync(ctxMaster, coreGuild, extStore, 3, CancellationToken.None, fixedNow);

            // 验证 N64 上线广播发给同公会在线成员
            Check.True(sentMember.Any(p => p.Class == 0 && p.Opcode == 64), "同公会在线成员必须收到 N64 上线通知");
            // 验证 N2081 硬上限 20 条 × 1040B + 1B
            var n2081 = sentMaster.Single(p => p.Class == 0 && p.Opcode == 2081);
            Check.Equal((byte)20, n2081.Body[0]);
            Check.Equal(1 + 20 * 1040, n2081.Body.Length);
            // 验证 N1819 (128B)、N1821 (1080B)、N1822 (16B)、N1823 (4B)，且进城/大厅同步不误发 N1714 弹窗
            Check.Equal(128, sentMaster.Single(p => p.Class == 0 && p.Opcode == 1819).Body.Length);
            Check.Equal(1080, sentMaster.Single(p => p.Class == 0 && p.Opcode == 1821).Body.Length);
            Check.Equal(16, sentMaster.Single(p => p.Class == 0 && p.Opcode == 1822).Body.Length);
            Check.Equal(4, sentMaster.Single(p => p.Class == 0 && p.Opcode == 1823).Body.Length);
            Check.True(sentMaster.All(p => !(p.Class == 0 && p.Opcode == 1714)), "进城与公会大厅同步严禁误发 N1714 周贡献换算弹窗");
            uint accumulatedCoin = extStore.Mutate(1001u, fixedNow, rec => rec.Members[chMaster.Id].GuildCoin, coreGuild, persist: false);
            Check.True(accumulatedCoin >= 1080u, "通关(30)+捐献(1000)+自动出勤(50) 后端应累计 >= 1080 硬币");

            // 4. P0 C1762 全部 6 个 Action（含 Action 3/4/5/6 npcId == 0）
            var hallHandler = Client110GuildHallModule.WrapHallAction(new NoopDummyHandler(), extStore, null, () => fixedNow);
            extStore.Mutate(1001u, fixedNow, rec =>
            {
                rec.Experience = 2_000_000ul; // low class Lv.10，满足守护石 Lv.1->2 前置
                rec.PublicFunds = 500_000u;
                rec.GuildCrystal = 50u;
                return true;
            });

            static WirePacket MakeC1762(ushort seq, uint action, uint npcId, uint arg0 = 0, uint[]? slots = null)
            {
                byte[] body = new byte[69];
                body[0] = 0x55; // 非零未初始化前缀
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(13, 4), action);
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(17, 4), npcId);
                if (slots is not null)
                    for (int i = 0; i < Math.Min(12, slots.Length); i++)
                        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(21 + i * 4, 4), slots[i]);
                else
                    BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(21, 4), arg0);
                return new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1762, seq, false, body, body);
            }

            // Action 1: 升级守护石 400001060
            sentMaster.Clear();
            await hallHandler.HandleAsync(MakeC1762(10, 1, Client110GuildRules.GuardianStoneNpcId), ctxMaster, CancellationToken.None);
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(sentMaster.Single(p => p.Class == 1 && p.Opcode == 1762).Body.AsSpan(5, 4)));

            // Action 2: 续约训练教官 400001064 (7天)，验证 N1819 第 5 行 (idx 4) contractEndTime > 0
            sentMaster.Clear();
            await hallHandler.HandleAsync(MakeC1762(11, 2, Client110GuildRules.TrainerNpcId, 7u), ctxMaster, CancellationToken.None);
            var n1819AfterContract = sentMaster.Single(p => p.Class == 0 && p.Opcode == 1819);
            uint contractEnd = BinaryPrimitives.ReadUInt32LittleEndian(n1819AfterContract.Body.AsSpan(4 * 16 + 12, 4));
            Check.True(contractEnd > (uint)fixedNow.ToUnixTimeSeconds(), "N1819 必须写入契约 NPC 的 contractEndTime");

            Check.Equal((byte)2,Client110GuildRules.ComputeGuildClassAndLevel(1,305249).Level);
            Check.Equal((byte)3,Client110GuildRules.ComputeGuildClassAndLevel(1,305250).Level);
            sentMember.Clear();
            sentSolo.Clear();
            await hallHandler.HandleAsync(MakeC1762(11,3,0u,3001u),ctxMaster,CancellationToken.None);
            Check.Equal(1080,sentMember.Single(p=>p.Class==0 && p.Opcode==1821).Body.Length);
            Check.True(sentSolo.Count==0);
            sentMember.Clear();

            // Action 3 (npcId == 0!): 购买训练官 Buff 5001
            sentMaster.Clear();
            await hallHandler.HandleAsync(MakeC1762(12, 3, 0u, 5001u), ctxMaster, CancellationToken.None);
            Check.True(sentMember.Count==0);
            var n1822Bought = sentMaster.Single(p => p.Class == 0 && p.Opcode == 1822);
            Check.Equal((byte)2, n1822Bought.Body[0]);
            Check.True(sentMaster.All(p => !(p.Class == 0 && p.Opcode == 1714)), "购买训练官 Buff 严禁误发 N1714 周贡献换算弹窗");

            // Action 6 (npcId == 0!): 激活训练官 Buff 5001
            sentMaster.Clear();
            await hallHandler.HandleAsync(MakeC1762(13, 6, 0u, slots: [5001u]), ctxMaster, CancellationToken.None);
            var n1822Active = sentMaster.Single(p => p.Class == 0 && p.Opcode == 1822);
            Check.Equal((byte)3, n1822Active.Body[0]);

            // Action 4 & 5 (npcId == 0!): 守护石制作纯粹结晶体 1004 与取消制作
            sentMaster.Clear();
            await hallHandler.HandleAsync(MakeC1762(14, 4, 0u, 1004u), ctxMaster, CancellationToken.None);
            Check.True(sentMaster.Any(p => p.Class == 0 && p.Opcode == 1820));
            sentMaster.Clear();
            await hallHandler.HandleAsync(MakeC1762(15, 5, 0u, 1004u), ctxMaster, CancellationToken.None);
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(sentMaster.Single(p => p.Class == 0 && p.Opcode == 1820).Body.AsSpan(8, 4)));

            // 5. P1 管理/外观/历史路由（覆盖 C740, C741, C779, C179, C826 无ACK, C738, C754, C262, C739）
            var manageMap = Client110GuildManageModule.Routes(extStore, now: () => fixedNow).ToDictionary(k => k.Key.Opcode, v => v.Value);

            // C740 改职位权限
            sentMaster.Clear();
            byte[] c740Body = new byte[5]; c740Body[0] = 3; BinaryPrimitives.WriteUInt32LittleEndian(c740Body.AsSpan(1, 4), 0x00001234u);
            await manageMap[740].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 740, 20, false, c740Body, c740Body), ctxMaster, CancellationToken.None);
            Check.Equal((byte)1, sentMaster.Single(p => p.Class == 1 && p.Opcode == 740).Body[0]);

            // C779 新版 4B 会标修改 + 广播 N60
            sentMaster.Clear(); sentMember.Clear();
            byte[] c779Body = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(c779Body, 0x00030007u);
            await manageMap[779].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 779, 21, false, c779Body, c779Body), ctxMaster, CancellationToken.None);
            Check.True(sentMember.Any(p => p.Class == 0 && p.Opcode == 60));

            // C826 旗帜光环：必须严格不发任何 ACK826！
            sentMaster.Clear();
            byte[] c826Body = new byte[8]; BinaryPrimitives.WriteInt32LittleEndian(c826Body.AsSpan(0, 4), 1001); BinaryPrimitives.WriteInt32LittleEndian(c826Body.AsSpan(4, 4), 2002);
            await manageMap[826].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 826, 22, false, c826Body, c826Body), ctxMaster, CancellationToken.None);
            Check.Equal(0, sentMaster.Count(p => p.Class == 1 && p.Opcode == 826));

            // C262 仓库历史 (57B/条) + C739 贡献历史 (48B/条) + C738 出勤详情 + C754 推荐公会
            Client110GuildManageModule.RecordCargoHistory(extStore, 1001u, 0, chMaster.Name, 3037u, 100u, fixedNow);
            sentMaster.Clear();
            await manageMap[262].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 262, 23, false, [], []), ctxMaster, CancellationToken.None);
            var ack262 = sentMaster.Single(p => p.Class == 1 && p.Opcode == 262);
            Check.Equal(5 + 57, ack262.Body.Length);

            sentMaster.Clear();
            await manageMap[739].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 739, 24, false, [], []), ctxMaster, CancellationToken.None);
            var ack739 = sentMaster.Single(p => p.Class == 1 && p.Opcode == 739);
            uint cnt739 = BinaryPrimitives.ReadUInt32LittleEndian(ack739.Body.AsSpan(1, 4));
            Check.True(cnt739 >= 1u);
            Check.Equal(5 + (int)cnt739 * 48, ack739.Body.Length);

            sentMaster.Clear();
            await manageMap[738].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 738, 25, false, [], []), ctxMaster, CancellationToken.None);
            Check.True(BinaryPrimitives.ReadUInt16LittleEndian(sentMaster.Single(p => p.Class == 1 && p.Opcode == 738).Body.AsSpan(1, 2)) >= 1);

            sentSolo.Clear();
            await manageMap[754].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 754, 26, false, [], []), ctxSolo, CancellationToken.None);
            Check.True(sentSolo.Single(p => p.Class == 1 && p.Opcode == 754).Body[1] >= 1);

            // 6. P2 排名(F32) + 红包(非对称 7B 失败包 + 13B 跳过栈头) + 规格活动
            var socialMap = Client110GuildSocialExtModule.Routes(extStore, null, () => fixedNow).ToDictionary(k => k.Key.Opcode, v => v.Value);

            // C1498 (117B) & C1499 (6 + 80*n, +0x08 为 F32 float)
            sentMaster.Clear();
            await socialMap[1498].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1498, 30, false, [0, 0], [0, 0]), ctxMaster, CancellationToken.None);
            Check.Equal(117, sentMaster.Single(p => p.Class == 1 && p.Opcode == 1498).Body.Length);

            sentMaster.Clear();
            await socialMap[1499].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1499, 31, false, [0, 0, 0, 0], [0, 0, 0, 0]), ctxMaster, CancellationToken.None);
            var ack1499 = sentMaster.Single(p => p.Class == 1 && p.Opcode == 1499);
            Check.Equal(6 + 80, ack1499.Body.Length);
            float rankScore = BitConverter.UInt32BitsToSingle(BinaryPrimitives.ReadUInt32LittleEndian(ack1499.Body.AsSpan(6 + 8, 4)));
            Check.True(rankScore > 0f, "ACK1499 积分字段必须是有效正数 IEEE-754 F32");

            // C1294 无公会成员必须严格返回 7B 非对称失败包！
            sentSolo.Clear();
            await socialMap[1294].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1294, 32, false, [], []), ctxSolo, CancellationToken.None);
            var ack1294Fail = sentSolo.Single(p => p.Class == 1 && p.Opcode == 1294);
            Check.Equal(7, ack1294Fail.Body.Length);
            Check.Equal((byte)0, ack1294Fail.Body[0]);
            Check.Equal(7, Client110GuildSocialExtPackets.HongbaoHistoryFailed(1).Length);

            // C1297 发红包 (18B 含 13B 非零垃圾头) -> 广播 N1256 -> /抢红包领取 -> C1294 查列表
            sentMaster.Clear(); sentMember.Clear();
            await socialMap[1297].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1297, 33, false, c1297Logical, c1297Logical), ctxMaster, CancellationToken.None);
            var ack1297 = sentMaster.Single(p => p.Class == 1 && p.Opcode == 1297);
            Check.Equal(13, ack1297.Body.Length);
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(ack1297.Body.AsSpan(1, 4)));
            Check.True(sentMember.Any(p => p.Class == 0 && p.Opcode == 1256));

            sentMember.Clear();
            var takeRes = await Client110GuildSocialExtModule.TryTakeLatestHongbaoAsync(ctxMember, extStore, 34, CancellationToken.None, fixedNow);
            Check.True(takeRes.Success && takeRes.RewardCoins > 0);
            Check.True(sentMember.All(p => !(p.Class == 0 && p.Opcode == 1714)), "领取公会红包严禁误发 N1714 周贡献换算弹窗");

            // C1300 + C1299 规格活动领奖与防重复领取
            sentMaster.Clear();
            await socialMap[1300].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1300, 35, false, [], []), ctxMaster, CancellationToken.None);
            Check.True(sentMaster.Any(p => p.Class == 0 && p.Opcode == 1242));
            Check.True(sentMaster.Any(p => p.Class == 0 && p.Opcode == 1241));

            sentMaster.Clear();
            await socialMap[1299].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1299, 36, false, [0, 0], [0, 0]), ctxMaster, CancellationToken.None);
            Check.Equal((byte)1, sentMaster.Single(p => p.Class == 1 && p.Opcode == 1299).Body[0]);
            Check.True(sentMaster.All(p => !(p.Class == 0 && p.Opcode == 1714)), "领取公会规格活动奖励严禁误发 N1714 周贡献换算弹窗");
            sentMaster.Clear();
            await socialMap[1299].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1299, 37, false, [0, 0], [0, 0]), ctxMaster, CancellationToken.None);
            Check.Equal((byte)0, sentMaster.Single(p => p.Class == 1 && p.Opcode == 1299).Body[0]);

            // 7. 重启持久化验证：从同一文件重建 Store，全部扩展状态无丢失
            var reloaded = new Client110GuildStateStore(tempPath);
            reloaded.Read(1001u, fixedNow, rec =>
            {
                Check.Equal(0x00030007u, rec.Mark32);
                Check.Equal(0x00001234u, rec.GradePermissions[3]);
                Check.Equal(20, rec.ChatHistory.Count);
                Check.Equal(1, rec.CargoHistory.Count);
                Check.Equal((byte)3, rec.Members[chMaster.Id].TrainerBuffStates[0]);
                Check.True(rec.Hongbaos.Count == 1 && rec.Hongbaos[0].Takers.Count == 1);
                return true;
            });
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            try { if (File.Exists(tempPath + ".tmp")) File.Delete(tempPath + ".tmp"); } catch { }
        }
    }

    private sealed class FirstHuntTestPolicy(string hash) : ILocalDungeonFirstHuntPolicy
    {
        public string Hash => hash;
        public uint BossMultiplier => 10;
        public uint NamedMultiplier => 5;
        public bool IsNamed(uint code) => false;
        public bool Matches(LocalDungeonDefinition definition) => true;
        public bool TryHistoricalDifficulty(LocalDungeonDeathReceiptInput input, out byte difficulty)
        {
            difficulty = 0;
            return false;
        }
    }

    private static Task Client110PetGrowthFirstHuntAndBakalCorridorInvaderActorStride()
    {
        string hash = new('D', 64);
        var petTpl = new LocalSpecialTemplate(100350002u, LocalSpecialItemKind.Pet, 26, 0, 1, ushort.MaxValue, hash);
        byte[] petCore = new byte[153];
        BinaryPrimitives.WriteUInt16LittleEndian(petCore.AsSpan(0, 2), 26);
        BinaryPrimitives.WriteUInt32LittleEndian(petCore.AsSpan(2, 4), petTpl.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(petCore.AsSpan(6, 4), 88u);
        var wornPet = new LocalSpecialAsset(
            Guid.NewGuid(), petTpl, 3, 26, new LocalItemAttributes(0, 0), petCore.ToImmutableArray(),
            Pet: new LocalPetDetail(Guid.NewGuid(), 88u, "Luna", 1, 0, 90, 0, 0, 0, 0, 0));

        var careDef = new LocalPetCareDefinition(petTpl.TemplateId, hash, 999u, hash, 1, 50, 1, 100, 60, 360, 100, 10, hash);
        const string table55 = "2 5 9 15 23 33 44 57 71 88 106 126 148 171 196 223 252 283 315 350 388 429 472 517 565 615 668 725 785 849 918 993 1073 1158 1245 1335 1430 1532 1642 1759 1879 2011 2151 2301 2464 2639 2829 3049 3294 3564 3879 4229 4629 5079 5579";
        var growthDef110 = LocalPetGrowthCatalog.Parse(careDef, table55, hash, isClient110: true);
        var growthCatalog110 = new Client110TestPetGrowthCatalog(growthDef110, isClient110: true);

        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 1000, ["mp_max"] = 1000, ["strength"] = 100, ["vitality"] = 100,
            ["intelligence"] = 100, ["spirit"] = 100, ["fire_resistance"] = 0, ["water_resistance"] = 0,
            ["dark_resistance"] = 0, ["light_resistance"] = 0, ["inventory_limit"] = 10000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 10000
        }.ToImmutableDictionary());
        var prog = new LocalProgressionState(10_785_378_357UL, 50, 0, 0, 100, 156, 20261128, 10000, 10000);
        var profile = new LocalGameplayProfile(
            [new LocalLearnedSkill(1, 1, 0)], prog,
            new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true)
        {
            SpecialAssets = new LocalSpecialAssetsState([wornPet], TownDisplay: true)
        };
        var character = new LocalCharacter(34, 0, "FirstHuntHero", 0, 110, 1_795_660_000, 1, stats, 78, 0, 1408, 310, 1, 0, hash)
        {
            Gameplay = profile
        };
        Guid owner = Guid.NewGuid();
        long now = 1_700_000_100_000L;
        var runtimeClock = new LocalPetSatietyClock(owner, 1, now - 5_000, 90.0, LocalPetClockMode.Spending, 60, 360, 100, hash);
        var runtimeClocks = ImmutableDictionary<Guid, LocalPetSatietyClock>.Empty.Add(wornPet.InstanceId, runtimeClock);

        // 1. Same-transaction First-hunt boss clear + pet growth (reproduces 05fb58d3 crash):
        //    next.Receipts holds both death receipt (Rev=0) and dungeon-first-hunt index receipt (Rev=0).
        var townAccount = new LocalAccountSnapshot("cloud:21", owner, 1, LocalEntryPhase.TownReady, [character], character, 1);
        var bossMonster = new LocalDungeonMonster(109015900u, 110, Type: 3, BlocksRoom: true);
        var fhRoom = new LocalDungeonRoom(3, 0, 100008727u, [bossMonster], 0);
        var fhDef = new LocalDungeonDefinition(100003296u, 110, 0, 3, 0, fhRoom)
        {
            Rooms = [fhRoom],
            ResourceHash = hash
        };
        var fhRun = new LocalDungeonState(owner, 1, character.Id, LocalDungeonPhase.Ready, 350, [fhDef.Id], fhDef, 1870827820u)
        {
            RunId = Guid.NewGuid(),
            Room = fhRoom,
            InitializedRooms = [(3, 0)]
        };
        ushort bossActor = LocalDungeonNavigation.ActorBase(fhRun);
        var fhBefore = new LocalAssetsSnapshot(owner, 1, character.Id, 1, []);
        var fhProof = LocalDungeonFirstHuntRules.Plan(townAccount, fhBefore, fhRun, fhRoom, bossActor, bossMonster, credited: true, new FirstHuntTestPolicy(hash));
        Check.True(fhProof is { Kind: LocalDungeonHuntKind.Boss, History: LocalDungeonHuntHistory.First },
            "First kill of a Type=3 boss must emit a FirstHunt Boss proof");

        byte[] bossBody = new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(bossBody.AsSpan(0, 4), bossActor);
        BinaryPrimitives.WriteUInt16LittleEndian(bossBody.AsSpan(4, 2), character.Id);
        var bossCmd = new LocalDungeonDeathCommand(bossActor, character.Id, bossBody.ToImmutableArray());
        var bossResult = new LocalDungeonDeathReceiptResult(bossActor, 0u, true, true, [fhRoom.MapId], 100u, [0u, 0u, 0u, 0u])
        {
            Drops = [],
            DropRuleHash = "",
            FirstHunt = fhProof
        };
        string bossDeathKey = LocalDungeonCombatRules.DeathKey(fhRun, fhRoom, bossActor);
        var bossReceipt = new LocalRewardReceipt(
            bossDeathKey,
            LocalDungeonCombatRules.Input(townAccount, fhRun, fhRoom, bossActor, bossMonster, bossCmd, hash, 0u),
            System.Text.Json.JsonSerializer.Serialize(bossResult));
        var fhNext = LocalReceiptChanges.Add(fhBefore, bossReceipt);
        fhNext = LocalDungeonFirstHuntRules.Attach(fhNext, bossDeathKey, fhProof);
        Check.True(fhNext.Receipts.ContainsKey(LocalDungeonFirstHuntRules.IndexKey(LocalDungeonHuntKind.Boss, bossMonster.Code, fhDef.Difficulty)),
            "Same-transaction FirstHunt index receipt must be attached before pet growth");

        var fhPlan = LocalPetGrowthRules.Plan(townAccount, fhBefore, character, fhNext, fhRun, bossActor, now, growthCatalog110, runtimeClocks);
        Check.True(fhPlan is not null, "Pet growth must materialize same-tx FirstHunt index receipt without throwing");
        Check.Equal(1u, fhPlan!.Notification.Experience);
        LocalPetGrowthRules.ValidatePlan(townAccount, fhBefore, fhPlan);

        // 2. Bakal invader corridor (100003162): moving (3,0) -> (2,0) [kill] -> (1,0) [ExtraRoomMonsters invader]
        //    must keep (2,0) ActorBase immutable and never collide invader actor with (2,0)'s DeadActors (reproduces 50ca32c9 crash).
        var room00 = new LocalDungeonRoom(0, 0, 100007505u, [new LocalDungeonMonster(109014401u, 140, 0, BlocksRoom: true)], 1);
        var room10 = new LocalDungeonRoom(1, 0, 100007506u, [new LocalDungeonMonster(109014402u, 140, 0, BlocksRoom: true)], 5);
        var room20 = new LocalDungeonRoom(2, 0, 100007507u, [new LocalDungeonMonster(109014403u, 140, 0, BlocksRoom: true)], 5);
        var room30 = new LocalDungeonRoom(3, 0, 100007508u, [new LocalDungeonMonster(109014404u, 140, 0, BlocksRoom: true)], 4);
        var bakalDef = new LocalDungeonDefinition(100003162u, 140, 0, 0, 0, room30)
        {
            Rooms = [room00, room10, room20, room30],
            ResourceHash = hash
        };
        var specialAccount = townAccount with { Phase = LocalEntryPhase.Selected };
        var bakalRun = new LocalDungeonState(owner, 1, character.Id, LocalDungeonPhase.Ready, 330, [bakalDef.Id], bakalDef, 998877u)
        {
            RunId = Guid.NewGuid(),
            Room = room20,
            InitializedRooms = [(3, 0), (2, 0)],
            Client110SpecialLobbyEntry = true
        };
        ushort base10Before = LocalDungeonNavigation.ActorBase(bakalRun with { Room = room10 });
        ushort base20Before = LocalDungeonNavigation.ActorBase(bakalRun with { Room = room20 });
        Check.True(base20Before >= base10Before + room10.Monsters.Length + 4,
            "Bakal corridor must reserve 4 invader slots after room (1,0)'s native monsters");

        // Kill monster in (2,0) -> record DeadActors & committed receipt under (2,0)
        ushort actor20 = base20Before;
        var bakalCharacter = character with { Revision = 2 };
        var bakalAccount = specialAccount with { Characters = [bakalCharacter], Selected = bakalCharacter };
        var bakalAssets = new LocalAssetsSnapshot(owner, 1, bakalCharacter.Id, 2, []);
        var runAfter20 = bakalRun with
        {
            DeadActors = bakalRun.DeadActors.Add(actor20),
            ClearedRooms = bakalRun.ClearedRooms.Add((2, 0))
        };

        // Dynamically append invader (109014471) to (1,0) exactly like LocalDungeonMoveCommand.ExtraRoomMonsters
        var invader = new LocalDungeonMonster(109014471u, 140, Type: 3, BlocksRoom: true) { NativeSpawnIndex = 10000u };
        var room10WithInvader = room10 with { Monsters = room10.Monsters.Add(invader) };
        var bakalDefWithInvader = bakalDef with
        {
            Rooms = bakalDef.Rooms.Select(r => r.X == 1 && r.Y == 0 ? room10WithInvader : r).ToImmutableArray()
        };
        var runIn10 = runAfter20 with
        {
            Definition = bakalDefWithInvader,
            Room = room10WithInvader,
            InitializedRooms = runAfter20.InitializedRooms.Add((1, 0))
        };

        ushort base10After = LocalDungeonNavigation.ActorBase(runIn10 with { Room = room10WithInvader });
        ushort base20After = LocalDungeonNavigation.ActorBase(runIn10 with { Room = room20 });
        Check.Equal(base10Before, base10After);
        Check.Equal(base20Before, base20After);

        ushort nativeActor10 = base10After;
        ushort invaderActor10 = checked((ushort)(base10After + 1));
        Check.True(invaderActor10 != actor20 && !runIn10.DeadActors.Contains(invaderActor10),
            "Appended corridor invader actor must never collide with previously killed (2,0) actor");

        // Kill native mob in (1,0): room must NOT clear while invader is still alive
        Check.True(!LocalDungeonCombatRules.RoomCleared(runIn10 with { DeadActors = runIn10.DeadActors.Add(nativeActor10) }, room10WithInvader),
            "Room (1,0) must stay uncleared until its appended invader is also defeated");

        // Commit native mob death receipt for (1,0), then kill invader to clear (1,0) and verify pet growth succeeds
        byte[] nativeBody = new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(nativeBody.AsSpan(0, 4), nativeActor10);
        BinaryPrimitives.WriteUInt16LittleEndian(nativeBody.AsSpan(4, 2), character.Id);
        var nativeCmd = new LocalDungeonDeathCommand(nativeActor10, character.Id, nativeBody.ToImmutableArray());
        var nativeResult = new LocalDungeonDeathReceiptResult(nativeActor10, 0u, false, false, [room10WithInvader.MapId], 100u, [0u, 0u, 0u, 0u])
        {
            Drops = [],
            DropRuleHash = ""
        };
        var nativeReceipt = new LocalRewardReceipt(
            LocalDungeonCombatRules.DeathKey(runIn10, room10WithInvader, nativeActor10),
            LocalDungeonCombatRules.Input(bakalAccount, runIn10, room10WithInvader, nativeActor10, room10WithInvader.Monsters[0], nativeCmd, hash, 0u),
            System.Text.Json.JsonSerializer.Serialize(nativeResult))
        { Revision = 2 };
        var assetsBeforeInvader = bakalAssets with { Receipts = bakalAssets.Receipts.Add(nativeReceipt.Key, nativeReceipt) };
        var runBeforeInvader = runIn10 with { DeadActors = runIn10.DeadActors.Add(nativeActor10) };

        byte[] invBody = new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(invBody.AsSpan(0, 4), invaderActor10);
        BinaryPrimitives.WriteUInt16LittleEndian(invBody.AsSpan(4, 2), character.Id);
        var invCmd = new LocalDungeonDeathCommand(invaderActor10, character.Id, invBody.ToImmutableArray());
        var invResult = new LocalDungeonDeathReceiptResult(invaderActor10, 0u, true, false, [room10WithInvader.MapId], 100u, [0u, 0u, 0u, 0u])
        {
            Drops = [],
            DropRuleHash = ""
        };
        var invReceipt = new LocalRewardReceipt(
            LocalDungeonCombatRules.DeathKey(runBeforeInvader, room10WithInvader, invaderActor10),
            LocalDungeonCombatRules.Input(bakalAccount, runBeforeInvader, room10WithInvader, invaderActor10, invader, invCmd, hash, 0u),
            System.Text.Json.JsonSerializer.Serialize(invResult));
        var assetsWithInvaderKill = LocalReceiptChanges.Add(assetsBeforeInvader, invReceipt);

        var bakalGrowthPlan = LocalPetGrowthRules.Plan(bakalAccount, assetsBeforeInvader, bakalCharacter, assetsWithInvaderKill, runBeforeInvader, invaderActor10, now, growthCatalog110, runtimeClocks);
        Check.True(bakalGrowthPlan is not null, "Clearing Bakal corridor room (1,0) after defeating native mob + invader must grant pet growth");
        Check.Equal(1u, bakalGrowthPlan!.Notification.Experience);
        LocalPetGrowthRules.ValidatePlan(bakalAccount, assetsBeforeInvader, bakalGrowthPlan);

        // 3. Ordinary 100-cap dungeon retains exact tight ActorBase stride (no invader padding).
        var ord0 = new LocalDungeonRoom(0, 0, 76126, [new LocalDungeonMonster(1, 5, 0), new LocalDungeonMonster(2, 5, 0)], 1);
        var ord1 = new LocalDungeonRoom(1, 0, 76127, [new LocalDungeonMonster(3, 5, 0)], 4);
        var ordDef = new LocalDungeonDefinition(3, 1, 1, 1, 0, ord0) { Rooms = [ord0, ord1], ResourceHash = hash };
        var ordRun = new LocalDungeonState(owner, 1, character.Id, LocalDungeonPhase.Ready, 2, [3u], ordDef) { ActorFirst = 402, Room = ord1 };
        Check.Equal((ushort)404, LocalDungeonNavigation.ActorBase(ordRun));

        return Task.CompletedTask;
    }

    private static Task Client110NonBlockingRoomClearReceiptAndTownEntryHp0Recovery()
    {
        string hash = new('E', 64);
        Guid owner = Guid.NewGuid();
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 50000, ["mp_max"] = 30000, ["strength"] = 100, ["vitality"] = 100,
            ["intelligence"] = 100, ["spirit"] = 100, ["fire_resistance"] = 0, ["water_resistance"] = 0,
            ["dark_resistance"] = 0, ["light_resistance"] = 0, ["inventory_limit"] = 10000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 10000
        }.ToImmutableDictionary());
        var prog = new LocalProgressionState(10_785_378_357UL, 50, 0, 0, 100, 156, 20261128, 50000, 30000);
        var profile = new LocalGameplayProfile(
            [new LocalLearnedSkill(1, 1, 0)], prog,
            new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true);
        var character = new LocalCharacter(34, 0, "StoryHero", 0, 110, 1_795_660_000, 1, stats, 78, 0, 1408, 310, 1, 0, hash)
        {
            Gameplay = profile
        };
        var account = new LocalAccountSnapshot("cloud:21", owner, 1, LocalEntryPhase.TownReady, [character], character, 1);

        // 1. Non-blocking story boss room (e.g. 100003399 room (2,0)) where C37 deferred empty-room receipt
        //    due to a pending [hunt monster] objective and clear was committed via death receipt (RoomCleared=true).
        var nonBlockingMonster = new LocalDungeonMonster(109016100u, 110, Type: 3, BlocksRoom: false);
        var storyRoom = new LocalDungeonRoom(2, 0, 100009500u, [nonBlockingMonster], 0);
        var storyDef = new LocalDungeonDefinition(100003399u, 110, 0, 2, 0, storyRoom)
        {
            Rooms = [storyRoom],
            ResourceHash = hash
        };
        var storyRun = new LocalDungeonState(owner, 1, character.Id, LocalDungeonPhase.Ready, 350, [storyDef.Id], storyDef, 12345u)
        {
            RunId = Guid.NewGuid(),
            Room = storyRoom,
            InitializedRooms = [(2, 0)],
            ClearedRooms = [(2, 0)],
            DungeonCleared = true
        };
        ushort actor = LocalDungeonNavigation.ActorBase(storyRun);
        var emptyAssets = new LocalAssetsSnapshot(owner, 1, character.Id, 1, []);

        // Without either ServerGeneratedEmptyRoom receipt or a committed RoomCleared death receipt -> must reject.
        Check.Throws<InvalidDataException>(() =>
            LocalQuestsRules.RequireCommittedRoomClear(account, character, emptyAssets, storyRun, storyRoom));

        // With a committed RoomCleared=true death receipt for the non-blocking target -> must pass.
        byte[] deathBody = new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(deathBody.AsSpan(0, 4), actor);
        BinaryPrimitives.WriteUInt16LittleEndian(deathBody.AsSpan(4, 2), character.Id);
        var deathCmd = new LocalDungeonDeathCommand(actor, character.Id, deathBody.ToImmutableArray());
        var deathResult = new LocalDungeonDeathReceiptResult(actor, 0u, true, true, [storyRoom.MapId], 100u, [0u, 0u, 0u, 0u])
        {
            Drops = [],
            DropRuleHash = ""
        };
        var deathReceipt = new LocalRewardReceipt(
            LocalDungeonCombatRules.DeathKey(storyRun, storyRoom, actor),
            LocalDungeonCombatRules.Input(account, storyRun, storyRoom, actor, nonBlockingMonster, deathCmd, hash, 0u),
            System.Text.Json.JsonSerializer.Serialize(deathResult))
        { Revision = 1 };
        var runWithDead = storyRun with { DeadActors = storyRun.DeadActors.Add(actor) };
        var assetsWithDeath = emptyAssets with { Receipts = emptyAssets.Receipts.Add(deathReceipt.Key, deathReceipt) };
        Check.True(LocalQuestsRules.RequireCommittedRoomClear(account, character, assetsWithDeath, runWithDead, storyRoom),
            "Non-blocking room cleared via committed RoomCleared=true death receipt must satisfy ClearMap quest check");

        // 2. SpecialLobby Hp==0 blocks LocalChannelTownScene.CaptureTown (causing C21/C96/C160 commerce rejections),
        //    and restoring vitals unblocks CaptureTown across all 110CN special lobbies (e.g. Bakal ch82 & Ispins ch81).
        var deadChar = character with { Gameplay = profile with { Progression = prog with { Hp = 0, Mp = 0 } } };
        var deadSpecialAccount = new LocalAccountSnapshot("cloud:3", owner, 1, LocalEntryPhase.Selected, [deadChar], deadChar, 1);
        var bakalChannel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true,
            Position: new LocalTownPoint(152, 1, 562, 234, 0))
        {
            SpecialChannelId = 82,
            PendingPlacement = false,
            RelaxedClient110Admission = true
        };
        var deadSnap = new SessionSnapshot(true, 0, null,
            ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), deadSpecialAccount)
                .Add(typeof(LocalChannelState), bakalChannel));
        Check.True(LocalChannelTownScene.CaptureTown(deadSnap, owner, deadSpecialAccount) is null,
            "Persisted Hp==0 must fail LocalChannelTownScene.CaptureTown before vitals restoration");

        var healedProg = LocalRevivalRules.RestoreTownVitals(deadChar.Gameplay.Progression, deadChar.Stats);
        Check.Equal(50000u, healedProg.Hp);
        Check.Equal(30000u, healedProg.Mp);
        var healedChar = deadChar with { Gameplay = deadChar.Gameplay with { Progression = healedProg } };
        var healedSpecialAccount = deadSpecialAccount with { Characters = [healedChar], Selected = healedChar };
        var ispinsChannel = bakalChannel with { SpecialChannelId = 81, Position = new LocalTownPoint(146, 1, 562, 234, 0) };
        var healedSnap = deadSnap with
        {
            Modules = deadSnap.Modules!
                .SetItem(typeof(LocalAccountSnapshot), healedSpecialAccount)
                .SetItem(typeof(LocalChannelState), ispinsChannel)
        };
        var captured = LocalChannelTownScene.CaptureTown(healedSnap, owner, healedSpecialAccount);
        Check.True(captured is { ChannelId: 81, IsClient110Scene: true },
            "Restored Hp>0 must immediately unblock LocalChannelTownScene.CaptureTown for commerce/mail/giftbox");

        return Task.CompletedTask;
    }

    private static async Task Client110LatePlayResultRetiredWindowAndLegionC72ActionGate()
    {
        string hash = new('F', 64);
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 50000, ["mp_max"] = 30000, ["strength"] = 100, ["vitality"] = 100,
            ["intelligence"] = 100, ["spirit"] = 100, ["fire_resistance"] = 0, ["water_resistance"] = 0,
            ["dark_resistance"] = 0, ["light_resistance"] = 0, ["inventory_limit"] = 10000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 10000
        }.ToImmutableDictionary());
        var prog = new LocalProgressionState(10_785_378_357UL, 50, 0, 0, 100, 156, 20261128, 50000, 30000);
        var profile = new LocalGameplayProfile(
            [new LocalLearnedSkill(1, 1, 0)], prog,
            new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true);
        var character = new LocalCharacter(15, 0, "DuskyTester", 0, 110, 1_795_660_000, 1, stats, 182, 0, 622, 196, 1, 0, hash)
        {
            Gameplay = profile
        };

        // Construct a syntactically valid 49B single-member C46 PlayResult payload (memberCount=1 at +3, rankPoint=5 at +10).
        byte[] validC46Body = new byte[49];
        validC46Body[3] = 1;
        validC46Body[10] = 5;
        var c46Packet = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 46, 1, false, validC46Body, validC46Body);

        var settlement46 = Client110DungeonModule.CommandRoutes()
            .Single(kv => kv.Key.Opcode == 46).Value;

        // 1a. Retired 110CN SpecialLobby (Dusky ch91, Selected, Ready=true, run=Empty) with valid owner:
        //     late C46 must be absorbed as RetiredWindow without submitting or throwing ProtocolException.
        int submittedCount = 0;
        var session = new GameSession(16, new DelegateExecutor((cmd, ctx, _) =>
        {
            if (cmd is StateSeedCommand seed)
                return ValueTask.FromResult(new CommandEffect("Seed", new StateSeedOutcome(seed.States)));
            submittedCount++;
            var acc = ctx.Snapshot.Get<LocalAccountSnapshot>()!;
            var run = ctx.Snapshot.Get<LocalDungeonState>() ?? LocalDungeonState.Empty;
            return ValueTask.FromResult(new CommandEffect("LocalDungeonSettlement",
                new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.LeaseLost, acc, run, null,
                    Reason: "Settlement owner or current revision was retired")));
        }));
        await using (session)
        {
            var duskyChannel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true,
                Position: new LocalTownPoint(182, 0, 622, 196, 0))
            {
                SpecialChannelId = LocalChannelCatalog.DuskyIslandId,
                PendingPlacement = false,
                RelaxedClient110Admission = true
            };
            var specialAccount = new LocalAccountSnapshot("cloud:8", session.Id, 94, LocalEntryPhase.Selected, [character], character, 1);
            await session.SubmitAsync(new StateSeedCommand([specialAccount, duskyChannel, LocalDungeonState.Empty]), CancellationToken.None);

            var sent = new List<byte[]>();
            var ctx = new RouteContext(session, (raw, _) => { sent.Add(raw.ToArray()); return ValueTask.CompletedTask; },
                (_, _) => ValueTask.CompletedTask)
            { Client110Bridge = true };

            var resSpecial = await settlement46.HandleAsync(c46Packet, ctx, CancellationToken.None);
            Check.Equal("LocalDungeonSettlementRetiredWindow", resSpecial.Outcome);
            Check.Equal(0, submittedCount);
            Check.Equal(0, sent.Count);

            // 1b. Ordinary TownReady with valid owner and empty run must also absorb late C46 safely.
            var townAccount = specialAccount with { Phase = LocalEntryPhase.TownReady };
            var townChannel = new LocalChannelState(LocalChannelKind.Town, Ready: true);
            await session.SubmitAsync(new StateSeedCommand([townAccount, townChannel, LocalDungeonState.Empty]), CancellationToken.None);

            var resTown = await settlement46.HandleAsync(c46Packet, ctx, CancellationToken.None);
            Check.Equal("LocalDungeonSettlementRetiredWindow", resTown.Outcome);
            Check.Equal(0, submittedCount);
            Check.Equal(0, sent.Count);

            // 1c. Retired/foreign session owner must NEVER be absorbed as RetiredWindow; must still hit LeaseLost -> ProtocolException.
            var foreignAccount = townAccount with { OwnerGuid = Guid.NewGuid() };
            await session.SubmitAsync(new StateSeedCommand([foreignAccount, townChannel, LocalDungeonState.Empty]), CancellationToken.None);

            bool threwLeaseLost = false;
            try
            {
                await settlement46.HandleAsync(c46Packet, ctx, CancellationToken.None);
            }
            catch (ProtocolException ex) when (ex.Message.Contains("retired", StringComparison.OrdinalIgnoreCase))
            {
                threwLeaseLost = true;
            }
            Check.True(threwLeaseLost, "Foreign/retired owner C46 must still enforce LeaseLost -> ProtocolException");
            Check.Equal(1, submittedCount);
        }

        // 2. Legion C72 directClearedReturn must require action==1; action==2 (pre-select) must pass to inner without returning to town.
        int returnCmdCount = 0;
        int innerHandledCount = 0;
        var legionSession = new GameSession(16, new DelegateExecutor((cmd, ctx, _) =>
        {
            if (cmd is StateSeedCommand seed)
                return ValueTask.FromResult(new CommandEffect("Seed", new StateSeedOutcome(seed.States)));
            if (cmd is LocalDungeonReturnCommand)
            {
                returnCmdCount++;
                var acc = ctx.Snapshot.Get<LocalAccountSnapshot>()!;
                return ValueTask.FromResult(new CommandEffect("LocalRevival",
                    new LocalRevivalOutcome(LocalRevivalStatus.Returned, acc, null, LocalDungeonState.Empty, Apply: true)));
            }
            return ValueTask.FromResult(new CommandEffect("Noop"));
        }));
        await using (legionSession)
        {
            var duskyRoom = new LocalDungeonRoom(0, 0, 999901u, [], 0);
            var duskyDef = new LocalDungeonDefinition(100003431u, 110, 0, 0, 0, duskyRoom)
            {
                Rooms = [duskyRoom],
                ResourceHash = hash,
                UsesOrdinaryRewards = false,
                DisableClearReward = true
            };
            var clearedRun = new LocalDungeonState(legionSession.Id, 94, character.Id, LocalDungeonPhase.Ready, 350, [100003431u], duskyDef, 12345u)
            {
                RunId = Guid.NewGuid(),
                Room = duskyRoom,
                InitializedRooms = [(0, 0)],
                ClearedRooms = [(0, 0)],
                DungeonCleared = true,
                ClearElapsedMilliseconds = 10000
            };
            var duskyChannel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true,
                Position: new LocalTownPoint(182, 0, 622, 196, 0))
            { SpecialChannelId = LocalChannelCatalog.DuskyIslandId, RelaxedClient110Admission = true };
            var acc = new LocalAccountSnapshot("cloud:8", legionSession.Id, 94, LocalEntryPhase.Selected, [character], character, 1);
            await legionSession.SubmitAsync(new StateSeedCommand([acc, duskyChannel, clearedRun]), CancellationToken.None);

            var innerC72 = new KeyValuePair<RouteKey, IFrameHandler>(
                new(TransportKind.Game, PacketDirection.ClientToServer, 1, 72),
                new InlineFrameHandler((pkt, _, _) =>
                {
                    innerHandledCount++;
                    return ValueTask.FromResult(new RouteResult("InnerC72Handled", $"action={pkt.Body[0]}"));
                }));
            var wrapped72 = Client110LegionPreBakalModule.Routes([innerC72], Client110LegionBakalCatalog.Default)
                .Single(kv => kv.Key.Opcode == 72).Value;

            var sent = new List<byte[]>();
            var ctx = new RouteContext(legionSession, (raw, _) => { sent.Add(raw.ToArray()); return ValueTask.CompletedTask; },
                (_, _) => ValueTask.CompletedTask)
            { Client110Bridge = true };

            // action=2 (pre-select button) must NOT trigger directClearedReturn or destroy the active run.
            byte[] preSelectBody = [2, 2, 0];
            var resAction2 = await wrapped72.HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 72, 1, false, preSelectBody, preSelectBody),
                ctx, CancellationToken.None);
            Check.Equal("InnerC72Handled", resAction2.Outcome);
            Check.Equal(0, returnCmdCount);
            Check.Equal(1, innerHandledCount);
            Check.True(legionSession.Snapshot.Get<LocalDungeonState>()?.RunId == clearedRun.RunId,
                "C72 action=2 must preserve active cleared Legion run");

            // action=1 (confirm exit) must trigger directClearedReturn and emit ACK72 + N23 + N24.
            byte[] exitBody = [1, 2, 0];
            var resAction1 = await wrapped72.HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 72, 2, false, exitBody, exitBody),
                ctx, CancellationToken.None);
            Check.Equal("Client110LegionClearedDirectReturn", resAction1.Outcome);
            Check.Equal(1, returnCmdCount);
            Check.Equal(1, innerHandledCount);
            Check.True(sent.Count >= 3, "C72 action=1 direct return must send ACK72 + Area + Town frames");
        }
    }

    private static async Task Client110MySqlFactoryCancelAvatarIconMarksAndWeiyangCompassMailClaim()
    {
        // 1. MySqlConnectionFactory.OpenAsync with a pre-canceled token must throw OperationCanceledException
        //    rather than throwing InvalidOperationException("Connection must be Open; current state is Closed")
        //    from accessing connection.ServerThread in catch blocks.
        var factory = new MySqlConnectionFactory(
            "Server=127.0.0.1;Port=13306;Database=serve100_test;User ID=serve100;Password=test;SslMode=Required;",
            "serve100_test",
            Guid.NewGuid());
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        bool caughtCanceled = false;
        try
        {
            await factory.OpenAsync(canceled.Token);
        }
        catch (OperationCanceledException)
        {
            caughtCanceled = true;
        }
        Check.True(caughtCanceled, "MySqlConnectionFactory.OpenAsync must preserve OperationCanceledException instead of throwing Closed-state ServerThread InvalidOperationException");

        // 2. LocalPvfActionSourceAcquisition must accept paired [icon marks]...[/icon marks] on 110CN [change avatar] sources
        //    while still rejecting unclosed [icon marks] blocks.
        const string validAvatarTicket = """
            [name]
            `Clone Avatar Converter`
            [stackable type]
            `[etc]` 0
            [icon marks]
            `item/iconmark/event.img` 0
            [/icon marks]
            [action type]
            `[change avatar]`
            [/action type]
            [action type etc reference]
            [type]
            `[change avatar]`
            [group]
            12
            [/action type etc reference]
            """;
        Check.True(LocalPvfActionSourceAcquisition.RequireMetadata(new GiftResourceScript(validAvatarTicket)),
            "110CN [change avatar] source with paired [icon marks]...[/icon marks] must pass acquisition validation");

        const string brokenAvatarTicket = """
            [name]
            `Broken Clone Avatar Converter`
            [stackable type]
            `[etc]` 0
            [icon marks]
            `item/iconmark/event.img` 0
            [action type]
            `[change avatar]`
            [/action type]
            [action type etc reference]
            [type]
            `[change avatar]`
            [group]
            12
            [/action type etc reference]
            """;
        Check.Throws<InvalidDataException>(() =>
            LocalPvfActionSourceAcquisition.RequireMetadata(new GiftResourceScript(brokenAvatarTicket)));

        // 2b. 110CN [change avatar] sources carrying [fatiguetime monthly delete] must pass both acquisition validation
        //     and LocalAvatarConversionCatalog.ParseSource while malformed non-empty markers remain rejected.
        const string monthlyDeleteAvatarTicket = """
            [name]
            `Monthly Clone Avatar Converter`
            [grade]
            1
            [rarity]
            2
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [stack limit]
            100
            [fatiguetime monthly delete]
            [stackable type]
            `[etc]` 0
            [action type]
            `[change avatar]`
            [/action type]
            [action type etc reference]
            [type]
            `[change avatar]`
            [group]
            12
            [/action type etc reference]
            """;
        Check.True(LocalPvfActionSourceAcquisition.RequireMetadata(new GiftResourceScript(monthlyDeleteAvatarTicket)),
            "110CN [change avatar] source with [fatiguetime monthly delete] must pass acquisition validation");
        var monthlyParsed = LocalAvatarConversionCatalog.ParseSource(
            490799999u,
            monthlyDeleteAvatarTicket,
            new string('D', 64),
            group => group == 12 ? ImmutableDictionary<uint, uint>.Empty.Add(1001u, 1002u) : null);
        Check.True(monthlyParsed.Source.FatigueTimeMonthlyDeletion,
            "Parsed monthly-delete avatar conversion source must preserve FatigueTimeMonthlyDeletion=true");

        const string malformedMonthlyAvatarTicket = """
            [name]
            `Malformed Monthly Avatar Converter`
            [stackable type]
            `[etc]` 0
            [fatiguetime monthly delete]
            1
            [action type]
            `[change avatar]`
            [/action type]
            [action type etc reference]
            [type]
            `[change avatar]`
            [group]
            12
            [/action type etc reference]
            """;
        Check.Throws<InvalidDataException>(() =>
            LocalPvfActionSourceAcquisition.RequireMetadata(new GiftResourceScript(malformedMonthlyAvatarTicket)));

        // 3. Mail claim (C94) transferring a WeiyangCompass into inventory 48 must pass LocalAssetsValidation.Validate
        //    when backed by a complete LocalMailTransferReceipt, while unbacked compass mutation remains rejected.
        string hash = new('C', 64);
        Guid owner = Guid.NewGuid();
        var compassTpl = new LocalItemTemplate(400001002u, LocalItemKind.WeiyangCompass, 0, 99, ushort.MaxValue, 1, 0, 1, ushort.MaxValue, hash)
        {
            WeaponQualification = LocalWeaponQualification.None,
            Weiyang = new(0, 3, "[account]", 10, 400000201)
        };
        var escrowCompass = new LocalItemAsset(Guid.NewGuid(), compassTpl, 1, 48, 0,
            new(0, 0, Binding: 0) { WeiyangCompass = new(1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0) },
            ImmutableArray.Create(new byte[119]), []);
        var claimedCompass = escrowCompass with { Slot = 4 };
        long claimId = 9001L;
        var mailBefore = new LocalMail(101L, "player:101", hash, "MailSender", "Compass", "Take it", 0, 1_795_700_000,
            [new LocalMailAttachment(claimId, escrowCompass, Claimed: false)], Read: true);
        var mailAfter = mailBefore with { Attachments = [new LocalMailAttachment(claimId, escrowCompass, Claimed: true)] };
        var receipt = new LocalMailTransferReceipt(claimId, escrowCompass, [new LocalMailTransferTarget(claimedCompass.InstanceId, 4, 1)]);

        var mailboxBefore = new LocalMailboxState([mailBefore], ImmutableDictionary<string, LocalMailDeliveryReceipt>.Empty);
        var mailboxAfter = new LocalMailboxState([mailAfter], ImmutableDictionary<string, LocalMailDeliveryReceipt>.Empty)
        {
            ClaimTransfers = ImmutableDictionary<long, LocalMailTransferReceipt>.Empty.Add(claimId, receipt)
        };
        var baseChar = new LocalCharacter(24, 0, "MailReceiver", 0, 110, 0, 0,
            new(ImmutableDictionary<string, long>.Empty.Add("inventory_limit", 10000)), 38, 1, 0, 0, 0, 0, hash);
        var charBefore = baseChar with { Gameplay = LocalGameplayProfile.Empty with { Initialized = true, Mailbox = mailboxBefore } };
        var charAfter = baseChar with { Gameplay = LocalGameplayProfile.Empty with { Initialized = true, Mailbox = mailboxAfter } };
        var accBefore = new LocalAccountSnapshot("cloud:8", owner, 2, LocalEntryPhase.TownReady, [charBefore], charBefore, 1);
        var assetsBefore = new LocalAssetsSnapshot(owner, 2, charBefore.Id, 1, []) { Items = [] };
        var assetsAfter = assetsBefore with { Items = [claimedCompass] };

        LocalAssetsRules.ValidateGameplayPlan(accBefore, assetsBefore, charAfter, assetsAfter);

        // Unbacked WeiyangCompass insertion without mail claim transfer must still be rejected.
        Check.Throws<InvalidDataException>(() =>
            LocalAssetsRules.ValidateGameplayPlan(accBefore, assetsBefore, charBefore, assetsAfter));
    }

    private static async Task Client110CombatDeathBatchCoalescingDeferredStatsReplaySelfDestructAndStreamReceiptParser()
    {
        // 1. 10 buffered C39 kills in one room coalesce into 1 DB Prepare/Commit, +1 Revision,
        //    10 N38 drop notices, 1 coalesced N37 EXP notice, and 1 coalesced N561 quest notice.
        var huntQuest = LocalQuestCatalog.Parse(5101, LocalGameplayRulesTests.MeetNpc) with
        {
            Kind = LocalQuestKind.HuntMonster,
            Data = [100003141, -1, 109014701, 10],
            DestinationDungeons = [100003141]
        };
        var quests = new LocalGameplayRulesTests.QuestCatalog(huntQuest);
        foreach (int gate in new[] { 0, 19 })
        await using (var f = await QuestCinematicTests.Fixture.Create("c39-batch-110", catalog: quests))
        {
            var initialChar = f.Account.Selected!;
            await f.Save(initialChar with
            {
                Gameplay = initialChar.Gameplay with
                {
                    Progression = initialChar.Gameplay.Progression with { Hp = 100 },
                    Quests = initialChar.Gameplay.Quests with
                    {
                        Active = initialChar.Gameplay.Quests.Active.Add(5101, new(huntQuest.Hash, [10], ImmutableHashSet<string>.Empty))
                    }
                }
            });

            var monsters = Enumerable.Range(0, 9)
                .Select(_ => new LocalDungeonMonster(109014701, 20, 0) { BlocksRoom = true })
                .Append(new LocalDungeonMonster(109014701, 20, 3) { BlocksRoom = true })
                .ToImmutableArray();
            var room = new LocalDungeonRoom(0, 0, 100007170, monsters);
            var def = new LocalDungeonDefinition(100003141, 20, 0, 0, 0, room)
            {
                ResourceHash = new('C', 64),
                HellDungeon = gate == 19
            };
            var countingStore = new CountingAssetsStore(f.Store);
            var combatExecutor = new LocalDungeonCombatExecutor(
                countingStore,
                quests,
                new LocalGameplayRulesTests.ProgressionCatalog(),
                new FixedExperienceCatalog(50),
                new StateSeedExecutor(),
                enabled: true,
                drops: gate == 0 ? null : new BatchGoldDrops());

            await using var session = new GameSession(64, combatExecutor);
            await f.Reconnect(session.Id);
            var run = new LocalDungeonState(f.Account.OwnerGuid, f.Account.Epoch, f.Account.Selected!.Id, LocalDungeonPhase.Ready, gate, [], def)
            {
                RunId = Guid.NewGuid(),
                Room = room,
                RewardLevel = f.Account.Selected!.Level,
                InitializedRooms = ImmutableHashSet.Create(((byte)0, (byte)0))
            };
            Check.True(LocalDungeonCombatExecutor.CanBatchDeaths(run));
            Check.True(!LocalDungeonCombatExecutor.CanBatchDeaths(run with { PartyMemberCount = 2 }));
            Check.True(!LocalDungeonCombatExecutor.CanBatchDeaths(run with { SharedPartyGeneration = Guid.NewGuid() }));
            Check.True(!LocalDungeonCombatExecutor.CanBatchDeaths(run with { Client110SpecialLobbyEntry = true }));
            Check.True(!LocalDungeonCombatExecutor.CanBatchDeaths(run with { Definition = def with { Id = 100003150 } }));
            Check.True(!LocalDungeonCombatExecutor.CanBatchDeaths(run with { Gate = LocalRaidDungeonExecutor.Gate(3) }));
            Check.True(!LocalDungeonCombatExecutor.CanBatchDeaths(run with { Gate = 2, Definition = def with { QuestConnections = [5101] } }));
            await session.SubmitAsync(new StateSeedCommand([f.Account, f.Assets, run]));

            var c39Handler = Client110DungeonModule.Routes([], quests).Single(r => r.Key.Opcode == 39).Value;

            ushort firstActor = LocalDungeonNavigation.ActorBase(run);
            ushort playerKey = f.Account.Selected!.Id;
            var wirePackets = Enumerable.Range(0, 10).Select(idx =>
            {
                ushort actor = checked((ushort)(firstActor + idx));
                byte[] body = new byte[gate == 0 ? 74 : 88];
                BinaryPrimitives.WriteUInt32LittleEndian(body, actor);
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), playerKey);
                if (gate != 0)
                {
                    body[30] = 1;
                    BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(31), 0x0111);
                    BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(33), playerKey);
                    BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(35), 123);
                    BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(43), 1);
                }
                return new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 39, checked((ushort)(100 + idx)), false, body, body);
            }).ToArray();

            var outbound = new List<(ushort Opcode, byte[] Body)>();
            int projectedCount = 0;
            var ctx = new RouteContext(
                session,
                (raw, _) =>
                {
                    var decoded = PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient, 65536);
                    outbound.Add((decoded.Opcode, decoded.Body));
                    return ValueTask.CompletedTask;
                },
                (_, _) => ValueTask.CompletedTask)
            {
                Client110Bridge = true,
                DungeonDeaths = new LocalDungeonDeathDispatch(
                    () => ValueTask.FromResult<IReadOnlyList<WirePacket>>(wirePackets),
                    async (_, action) =>
                    {
                        projectedCount++;
                        return await action();
                    })
            };

            long revBefore = f.Assets.Revision;
            var batchRes = await c39Handler.HandleAsync(wirePackets[0], ctx, CancellationToken.None);
            Check.Equal("LocalDungeonCombatAccepted", batchRes.Outcome);
            Check.Equal(10, projectedCount);
            Check.Equal(1, countingStore.BattlePassCombatPrepares);
            Check.Equal(0, countingStore.DungeonDeathPrepares);

            var committedAssets = session.Snapshot.Get<LocalAssetsSnapshot>()!;
            var committedAccount = session.Snapshot.Get<LocalAccountSnapshot>()!;
            var committedRun = session.Snapshot.Get<LocalDungeonState>()!;
            Check.Equal(revBefore + 1, committedAssets.Revision);
            Check.True(committedRun.DungeonCleared, "10th monster must clear the room and dungeon");
            Check.Equal(10, committedRun.DeadActors.Count);
            if (gate != 0) Check.Equal(10, committedRun.GroundDrops.Count);
            Check.Equal(0u, committedAccount.Selected!.Gameplay.Quests.Active[5101].Remaining[0]);

            for (int idx = 0; idx < 10; idx++)
            {
                ushort actor = checked((ushort)(firstActor + idx));
                var receiptResult = LocalDungeonCombatRules.ReadCommittedDeath(committedAccount, committedAssets, committedRun, room, actor, allowScriptTerminal: false);
                Check.Equal(actor, receiptResult.Actor);
                Check.Equal(50u, receiptResult.ExperienceAward);
                if (gate != 0) Check.Equal(42u, receiptResult.Drops.Single().Reward.Gold);
            }

            Check.Equal(10, outbound.Count(f2 => f2.Opcode == 38));
            Check.Equal(1, outbound.Count(f2 => f2.Opcode == 37));
            Check.Equal(1, outbound.Count(f2 => f2.Opcode == Client110QuestPackets.ActiveQuestsOpcode));
            Check.Equal(1, outbound.Count(f2 => f2.Opcode == 31));

            var replay = await c39Handler.HandleAsync(wirePackets[0], ctx, CancellationToken.None);
            Check.Equal("LocalDungeonCombatReplay", replay.Outcome);
            Check.Equal(committedAssets.Revision, session.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
            Check.Equal(1, countingStore.BattlePassCombatPrepares);
        }

        // 2. PendingBossCleanup idempotent replay when combat damage/combo statistics bytes change,
        //    while structural changes (reason byte or participant actor) remain rejected.
        await using (var f = await QuestCinematicTests.Fixture.Create("c39-deferred-stats"))
        {
            var bossRoom = new LocalDungeonRoom(0, 0, 100007180, [
                new LocalDungeonMonster(109014800, 105, 3) { BlocksRoom = true },
                new LocalDungeonMonster(109014801, 105, 0) { BlocksRoom = true }
            ]);
            var bossDef = new LocalDungeonDefinition(100003142, 100, 0, 0, 0, bossRoom) { ResourceHash = new('D', 64) };
            var bossRun = new LocalDungeonState(f.Account.OwnerGuid, f.Account.Epoch, f.Account.Selected!.Id, LocalDungeonPhase.Ready, 0, [], bossDef)
            {
                RunId = Guid.NewGuid(),
                Room = bossRoom,
                RewardLevel = 105,
                InitializedRooms = ImmutableHashSet.Create(((byte)0, (byte)0))
            };
            var combat = new LocalDungeonCombatExecutor(
                f.Store,
                new LocalGameplayRulesTests.QuestCatalog(),
                new LocalGameplayRulesTests.ProgressionCatalog(),
                new FixedExperienceCatalog(50),
                new FoundationExecutor(),
                enabled: true);

            ushort cleanupActor = checked((ushort)(LocalDungeonNavigation.ActorBase(bossRun) + 1));
            byte[] cleanup1 = new byte[74];
            BinaryPrimitives.WriteUInt32LittleEndian(cleanup1, cleanupActor);
            BinaryPrimitives.WriteUInt16LittleEndian(cleanup1.AsSpan(4), ushort.MaxValue);
            cleanup1[30] = 0;
            BinaryPrimitives.WriteUInt64LittleEndian(cleanup1.AsSpan(32), 1000UL);
            cleanup1[68] = 7; // boss cleanup reason 7
            BinaryPrimitives.WriteUInt32LittleEndian(cleanup1.AsSpan(70), 0x11223344u);

            CommandContext Ctx(LocalDungeonState state) => new(f.Account.OwnerGuid, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), f.Account)
                .Add(typeof(LocalAssetsSnapshot), f.Assets)
                .Add(typeof(LocalDungeonState), state)));

            var firstEffect = await combat.ExecuteAsync(new LocalDungeonDeathCommand(cleanupActor, ushort.MaxValue, cleanup1.ToImmutableArray()), Ctx(bossRun), default);
            var firstOut = (LocalDungeonCombatOutcome)firstEffect.Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Deferred, firstOut.Result);
            Check.True(firstOut.Run.PendingBossCleanup.ContainsKey(cleanupActor));

            // Replay with updated header statistics & 4B pre-send OpaqueTrailer must return Deferred, not Rejected.
            byte[] cleanup2 = cleanup1.ToArray();
            BinaryPrimitives.WriteUInt64LittleEndian(cleanup2.AsSpan(32), 9999UL);
            BinaryPrimitives.WriteUInt32LittleEndian(cleanup2.AsSpan(70), 0x55667788u);
            var secondEffect = await combat.ExecuteAsync(new LocalDungeonDeathCommand(cleanupActor, ushort.MaxValue, cleanup2.ToImmutableArray()), Ctx(firstOut.Run), default);
            var secondOut = (LocalDungeonCombatOutcome)secondEffect.Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Deferred, secondOut.Result);

            // Tampering reason byte (7 -> 0) must still be Rejected.
            byte[] tampered = cleanup2.ToArray();
            tampered[68] = 0;
            var badEffect = await combat.ExecuteAsync(new LocalDungeonDeathCommand(cleanupActor, ushort.MaxValue, tampered.ToImmutableArray()), Ctx(firstOut.Run), default);
            Check.Equal(LocalDungeonCombatStatus.Rejected, ((LocalDungeonCombatOutcome)badEffect.Outcome!).Result);
        }

        // 3. 110CN high-ID dungeon (>=100_000_000) allows ordinary non-boss self-inflicted death (owner=FFFF, sole participant=self)
        //    and round-trips ReadCommittedDeath, while 100-cap low-ID non-1082 monsters and bosses remain rejected.
        await using (var f = await QuestCinematicTests.Fixture.Create("c39-self-110"))
        {
            var mobRoom = new LocalDungeonRoom(0, 0, 400002001, [
                new LocalDungeonMonster(40009001, 110, 0) { BlocksRoom = true },
                new LocalDungeonMonster(40009002, 110, 3) { BlocksRoom = true }
            ]);
            var highDef = new LocalDungeonDefinition(400001392, 110, 0, 0, 0, mobRoom) { ResourceHash = new('H', 64) };
            var highRun = new LocalDungeonState(f.Account.OwnerGuid, f.Account.Epoch, f.Account.Selected!.Id, LocalDungeonPhase.Ready, 0, [], highDef)
            {
                RunId = Guid.NewGuid(),
                Room = mobRoom,
                RewardLevel = 110,
                InitializedRooms = ImmutableHashSet.Create(((byte)0, (byte)0))
            };
            var combat = new LocalDungeonCombatExecutor(
                f.Store,
                new LocalGameplayRulesTests.QuestCatalog(),
                new LocalGameplayRulesTests.ProgressionCatalog(),
                new FixedExperienceCatalog(50),
                new FoundationExecutor(),
                enabled: true);

            ushort mobActor = LocalDungeonNavigation.ActorBase(highRun);
            byte[] selfBody = new byte[88];
            BinaryPrimitives.WriteUInt32LittleEndian(selfBody, mobActor);
            BinaryPrimitives.WriteUInt16LittleEndian(selfBody.AsSpan(4), ushort.MaxValue);
            selfBody[30] = 1;
            BinaryPrimitives.WriteUInt16LittleEndian(selfBody.AsSpan(31), 0x0211);
            BinaryPrimitives.WriteUInt16LittleEndian(selfBody.AsSpan(33), mobActor);
            BinaryPrimitives.WriteUInt64LittleEndian(selfBody.AsSpan(35), 500UL);
            BinaryPrimitives.WriteUInt16LittleEndian(selfBody.AsSpan(43), 1);

            CommandContext HighCtx(LocalDungeonState s) => new(f.Account.OwnerGuid, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), f.Account)
                .Add(typeof(LocalAssetsSnapshot), f.Assets)
                .Add(typeof(LocalDungeonState), s)));

            var acceptedSelf = await combat.ExecuteAsync(new LocalDungeonDeathCommand(mobActor, ushort.MaxValue, selfBody.ToImmutableArray()), HighCtx(highRun), default);
            Check.True(acceptedSelf.Prepared is not null, "110CN ordinary monster self-destruct must prepare commit");
            using (acceptedSelf.Prepared)
            {
                Check.True(acceptedSelf.Prepared!.Commit() is null);
            }
            var selfOut = (LocalDungeonCombatOutcome)acceptedSelf.Prepared!.Success.Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Accepted, selfOut.Result);
            var readBack = LocalDungeonCombatRules.ReadCommittedDeath(selfOut.Account, selfOut.Assets!, selfOut.Run, mobRoom, mobActor);
            Check.Equal(0u, readBack.ExperienceAward);

            // Boss self-destruct in the same 110CN dungeon must still be rejected.
            ushort bossActor = checked((ushort)(mobActor + 1));
            byte[] bossSelfBody = selfBody.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(bossSelfBody, bossActor);
            BinaryPrimitives.WriteUInt16LittleEndian(bossSelfBody.AsSpan(33), bossActor);
            var bossSelf = await combat.ExecuteAsync(new LocalDungeonDeathCommand(bossActor, ushort.MaxValue, bossSelfBody.ToImmutableArray()),
                new(f.Account.OwnerGuid, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
                    .Add(typeof(LocalAccountSnapshot), selfOut.Account)
                    .Add(typeof(LocalAssetsSnapshot), selfOut.Assets!)
                    .Add(typeof(LocalDungeonState), selfOut.Run))),
                default);
            Check.Equal(LocalDungeonCombatStatus.Rejected, ((LocalDungeonCombatOutcome)bossSelf.Outcome!).Result);

            // 100-cap low-ID dungeon (50) non-1082 ordinary self-destruct must still be rejected.
            var lowDef = highDef with { Id = 50 };
            var lowRun = highRun with { RunId = Guid.NewGuid(), Definition = lowDef };
            var lowSelf = await combat.ExecuteAsync(new LocalDungeonDeathCommand(mobActor, ushort.MaxValue, selfBody.ToImmutableArray()), HighCtx(lowRun), default);
            Check.Equal(LocalDungeonCombatStatus.Rejected, ((LocalDungeonCombatOutcome)lowSelf.Outcome!).Result);
        }

        // 4. Single-pass Utf8JsonReader ReadAppendReceiptValues parses empty Grants, non-empty Grants,
        //    and unknown future fields without DOM allocation.
        var grantId = Guid.NewGuid();
        var r1 = new LocalRewardReceipt("k1", "in1", "res1", 7);
        var r2 = new LocalRewardReceipt("k2", "in2", "res2", 8)
        {
            Grants = [new LocalAssetGrantResult(grantId, 1001u, 0, 9, 3)]
        };
        byte[] encoded = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new SortedDictionary<string, LocalRewardReceipt>(StringComparer.Ordinal)
        {
            ["k1"] = r1,
            ["k2"] = r2
        });
        var parsed = MySqlStateStore.ReadAppendReceiptValues(encoded, CancellationToken.None);
        Check.Equal(2, parsed.Count);
        Check.True(parsed["k1"].Grants.IsEmpty);
        Check.Equal(grantId, parsed["k2"].Grants.Single().InstanceId);
        Check.Equal(3u, parsed["k2"].Grants.Single().Granted);
    }

    private sealed class BatchGoldDrops : ILocalDungeonDropCatalog
    {
        public string Hash { get; } = new('D', 64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run, ushort actor, LocalDungeonMonster monster) => [new(42)];
    }

    private sealed class FixedExperienceCatalog(uint award) : ILocalDungeonExperienceCatalog
    {
        public string Hash => new('E', 64);
        public uint Reward(uint monsterLevel, uint playerLevel, uint type, decimal multiplier) => award;
    }

    private sealed class StateSeedExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is StateSeedCommand seed
                ? ValueTask.FromResult(new CommandEffect("Seed", new StateSeedOutcome(seed.States)))
                : ValueTask.FromResult(new CommandEffect("Unhandled"));
    }

    private sealed class CountingAssetsStore(ILocalAssetsStore inner) : ILocalAssetsStore
    {
        public int BattlePassCombatPrepares { get; private set; }
        public int DungeonDeathPrepares { get; private set; }

        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account, CancellationToken token)
            => inner.ReadAssetsAsync(account, token);

        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account, LocalAssetsSnapshot? current, CancellationToken token)
            => inner.ReadAssetsAsync(account, current, token);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => inner.PrepareAssetsAsync(expected, before, next, token);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, CancellationToken token)
            => inner.PrepareGameplayChangeAsync(expected, before, nextCharacter, next, token);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareDungeonDeathAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, CancellationToken token)
        {
            DungeonDeathPrepares++;
            return inner.PrepareDungeonDeathAsync(expected, before, nextCharacter, next, token);
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassCombatAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, LocalBattlePassCombatProof proof, LocalPetGrowthPlan? petGrowth, CancellationToken token)
        {
            BattlePassCombatPrepares++;
            return inner.PrepareBattlePassCombatAsync(expected, before, nextCharacter, next, proof, petGrowth, token);
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareDungeonPickupAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, CancellationToken token)
            => inner.PrepareDungeonPickupAsync(expected, before, nextCharacter, next, token);

        public ValueTask<IPreparedLocalAssetsWrite> PreparePetGrowthAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalPetGrowthPlan plan, CancellationToken token)
            => inner.PreparePetGrowthAsync(expected, before, plan, token);
    }

    private sealed record StateSeedCommand(ImmutableArray<IModuleState> States) : SessionCommand;
    private sealed record StateSeedOutcome(ImmutableArray<IModuleState> States) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => States;
    }
    private sealed class InlineFrameHandler(Func<WirePacket, RouteContext, CancellationToken, ValueTask<RouteResult>> fn) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token) => fn(packet, context, token);
    }

    private sealed class NoopDummyHandler : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => ValueTask.FromResult(new RouteResult("Noop"));
    }

    private static async Task Client110CloudLog20261208FullChainFixes()
    {
        var owner = Guid.NewGuid();
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 1000, ["mp_max"] = 1000, ["strength"] = 100, ["vitality"] = 100,
            ["intelligence"] = 100, ["spirit"] = 100, ["fire_resistance"] = 0, ["water_resistance"] = 0,
            ["dark_resistance"] = 0, ["light_resistance"] = 0, ["inventory_limit"] = 10000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 10000
        }.ToImmutableDictionary());
        var character = new LocalCharacter(76, 0, "守常先生", 2, 110, 1, 1, stats, 38, 1, 561, 234, 5, 0, new string('A', 64))
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = LocalProgressionState.Empty with { Hp = 1000 }
            }
        };
        var selectedAccount = new LocalAccountSnapshot("cloud:81", owner, 1, LocalEntryPhase.Selected, [character], character);

        // 1. Bakal / 110CN special channel C36 with TargetNpcId inside allowed areas of the same town
        var bakalChannel = new LocalChannelState(LocalChannelKind.SpecialLobby, true, new LocalTownPoint(152, 2, 500, 200, 5))
            { SpecialChannelId = 82, PendingPlacement = false, RelaxedClient110Admission = true };
        var bakalReturn = new LocalTownChangeCommand(152, 1, 888, 185, 5, 152, 2) { TargetNpcId = 100001562 };
        var bakalOutcome = (LocalEntryOutcome)LocalSpecialChannelRules.Change(selectedAccount, bakalChannel, bakalReturn, routes: null).Outcome!;
        Check.Equal(LocalEntryStatus.SpecialLobbyAreaChanged, bakalOutcome.Status);
        Check.Equal(new LocalTownPoint(152, 1, 888, 185, 5), bakalOutcome.Channel!.Position);

        var duskyChannel = new LocalChannelState(LocalChannelKind.SpecialLobby, true, new LocalTownPoint(178, 2, 300, 200, 5))
            { SpecialChannelId = 91, PendingPlacement = false, RelaxedClient110Admission = true };
        var duskyReturn = new LocalTownChangeCommand(178, 1, 70, 285, 5, 178, 2) { TargetNpcId = 100001953 };
        var duskyOutcome = (LocalEntryOutcome)LocalSpecialChannelRules.Change(selectedAccount, duskyChannel, duskyReturn, routes: null).Outcome!;
        Check.Equal(LocalEntryStatus.SpecialLobbyAreaChanged, duskyOutcome.Status);

        // Cross-town TargetNpcId or legacy 100-cap special channel with TargetNpcId must still be rejected
        var crossTownOutcome = (LocalEntryOutcome)LocalSpecialChannelRules.Change(
            selectedAccount, bakalChannel, bakalReturn with { Town = 38 }, routes: null).Outcome!;
        Check.Equal(LocalEntryStatus.Invalid, crossTownOutcome.Status);

        var exileCharacter = character with
        {
            Gameplay = character.Gameplay with
            {
                Quests = character.Gameplay.Quests with
                {
                    Cleared = character.Gameplay.Quests.Cleared.SetItem(12361, 1)
                }
            }
        };
        var exileAccount = selectedAccount with { Selected = exileCharacter, Characters = [exileCharacter] };
        var exileChannel = new LocalChannelState(LocalChannelKind.SpecialLobby, true, new LocalTownPoint(93, 1, 500, 200, 5))
            { SpecialChannelId = 72, PendingPlacement = false, RelaxedClient110Admission = true };
        var exileWithNpc = (LocalEntryOutcome)LocalSpecialChannelRules.Change(
            exileAccount, exileChannel, new LocalTownChangeCommand(93, 1, 500, 200, 5, 93, 1) { TargetNpcId = 100001562 }, routes: null).Outcome!;
        Check.Equal(LocalEntryStatus.Invalid, exileWithNpc.Status);

        // 2. Equipment repair with [level linear ability] duplicate/dual fields & missing [repair price] + 110CN limit trading C22
        const string priceTable = "[rate]\n200 150 30\n[repair cost]\n0.08415\n[quick repair cost rate]\n150\n";
        string unitUpgrade = "[repair cost rate by upgrade level]\n" + string.Join(' ', Enumerable.Repeat("1", 110)) + "\n[/repair cost rate by upgrade level]\n";
        const string growthWeaponEqu = """
            [name]
            `成长重炮`
            [grade]
            111
            [rarity]
            4
            [repair price]
            177600
            [durability]
            38
            [level linear ability]
            1 105
            [grade]
            7 111
            [repair price]
            11200 177600
            [/level linear ability]
            """;
        const string growthArmorEqu = """
            [name]
            `成长上衣`
            [grade]
            111
            [rarity]
            4
            [durability]
            40
            [level linear ability]
            1 105
            [grade]
            7 111
            [repair price]
            8960 142080
            [/level linear ability]
            """;
        const string noRepairPriceEqu = """
            [name]
            `活动装`
            [grade]
            100
            [rarity]
            4
            [price]
            50000
            [durability]
            44
            """;
        const string bernersNpc = "[role]\n`[item shop]` 100000823 `[limit trading system]` 0\n[/role]\n";
        const string nonMerchantNpc = "[role]\n`[quest]` 1\n[/role]\n";
        const string limitShop = "[NPC]\n100002208\n[sell info]\n[/sell info]\n";
        var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["equipment/pricetable.tbl"] = priceTable,
            ["etc/upgrade.etc"] = unitUpgrade,
            ["etc/amplifyupgrade.etc"] = unitUpgrade,
            ["etc/disjoint.etc"] = "[disjoint]\n[/disjoint]\n",
            ["etc/(r)cerashop.etc"] = "[recoveryitem]\n100001 999999 1 0 0 100 `dummy` 0 0\n[/recoveryitem]\n",
            ["etc/chn_coupon.etc"] = "",
            ["etc/chn_cerashop_multibonus.etc"] = "",
            ["etc/accountcargo.etc"] = "",
            ["etc/mileage.etc"] = "",
            ["etc/package.etc"] = "",
            ["equipment/104030840.equ"] = growthWeaponEqu,
            ["equipment/400080210.equ"] = growthArmorEqu,
            ["equipment/117010000.equ"] = noRepairPriceEqu,
            ["npc/100001953.npc"] = bernersNpc,
            ["npc/100009999.npc"] = nonMerchantNpc,
            ["itemshop/100000826.shp"] = limitShop
        };
        var indices = new Dictionary<string, IReadOnlyDictionary<long, string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["town"] = new Dictionary<long, string>(),
            ["equipment"] = new Dictionary<long, string>
            {
                [104030840] = "equipment/104030840.equ",
                [400080210] = "equipment/400080210.equ",
                [117010000] = "equipment/117010000.equ"
            },
            ["stackable"] = new Dictionary<long, string>(),
            ["npc"] = new Dictionary<long, string>
            {
                [100001953] = "npc/100001953.npc",
                [100009999] = "npc/100009999.npc"
            },
            ["itemshop"] = new Dictionary<long, string>
            {
                [100000826] = "itemshop/100000826.shp"
            }
        };
        var catalog110 = LocalCommerceCatalog.Parse(texts, indices, ResourceBudgetPolicy.Client110);
        catalog110.Prepare();

        var defWeapon = catalog110.FindRepair(104030840u);
        Check.True(defWeapon is not null, "110CN growth weapon with duplicate [level linear ability] grade/repair price must resolve");
        Check.Equal(111, defWeapon!.Grade);
        Check.Equal(177600, defWeapon.RepairPrice);
        Check.Equal((ushort)38, defWeapon.MaximumDurability);
        Check.True(LocalEquipmentRepairRules.Cost(defWeapon, 9) > 0);

        var defArmor = catalog110.FindRepair(400080210u);
        Check.True(defArmor is not null, "110CN growth armor with repair price only inside [level linear ability] must resolve");
        Check.Equal(111, defArmor!.Grade);
        Check.Equal(142080, defArmor.RepairPrice);
        Check.Equal((ushort)40, defArmor.MaximumDurability);

        var defEvent = catalog110.FindRepair(117010000u);
        Check.True(defEvent is not null, "110CN event gear with durability>0 and missing [repair price] must fall back to [price]");
        Check.Equal(50000, defEvent!.RepairPrice);

        var catalog100 = LocalCommerceCatalog.Parse(texts, indices, ResourceBudgetPolicy.Default100);
        catalog100.Prepare();
        catalog100.PreheatItem(104030840u);
        catalog100.PreheatItem(400080210u);
        Check.True(catalog100.FindRepair(104030840u) is null, "100-cap strict repair parser must remain unchanged");
        Check.True(catalog100.FindRepair(400080210u) is null, "100-cap strict repair parser must remain unchanged");

        // 3. 110CN limit trading C22 cross-NPC sale verification
        catalog110.RequireSale(character, 100001953u, 100000826u);
        Check.Throws<InvalidDataException>(() => catalog110.RequireSale(character, 100009999u, 100000826u));
        Check.Throws<InvalidDataException>(() => catalog110.RequireSale(character, 100001953u, 999999999u));

        // 4. LocalPreparedGameplayProof mailbox attachment Guid.Empty -> materialized Guid validation
        var f = await LocalGmGameTests.New("client110-mailbox-proof-20261208");
        var zero119 = ImmutableArray.Create(new byte[119]);
        var mailTpl = new LocalItemTemplate(10350727u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, new string('B', 64));
        var mailDraft = new LocalSystemMailDraft("系统", "仲夏抽签奖励", "背包已满，奖励已发送至邮箱。", 0,
            [new LocalAssetGrant(mailTpl, 1, new LocalItemAttributes(0, 0), zero119, ImmutableArray<byte>.Empty, Guid.Empty)]);
        var deliveredMailbox = LocalMailboxRules.Deliver(f.Account.Selected!.Id, f.Account.Selected.Gameplay.Mailbox, "midsummer:proof-test:1", mailDraft, 1733570000u).Next;
        var plannedChar = f.Account.Selected! with
        {
            Gameplay = f.Account.Selected.Gameplay with { Mailbox = deliveredMailbox }
        };
        var plannedAssets = f.Assets with { Revision = f.Assets.Revision + 1 };
        using (var write = await f.Store.PrepareGameplayChangeAsync(f.Account, f.Assets, plannedChar, plannedAssets, default))
        {
            LocalPreparedGameplayProof.Validate(write, f.Account, f.Assets, plannedChar, plannedAssets);
            var materializedId = write.ProposedAccount.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.InstanceId;
            Check.True(materializedId != Guid.Empty, "Prepared mailbox attachment must materialize non-empty Guid");
        }

        // 5. 110CN disguise toy 490714401 parsing + Consume/Apply + C211/C212 padding trim
        const string toy490714401Stk = """
            [name]
            `徐福记变装玩具`
            [grade]
            1
            [rarity]
            2
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [price]
            15
            [stackable type]
            `[disguise]` 0
            [string data]
            `npc`
            [/string data]
            [int data]
            400001546 300
            [/int data]
            """;
        var disguiseDef = LocalDisguiseCatalog.TryParseClient110(490714401u, toy490714401Stk, new string('C', 64));
        Check.True(disguiseDef is not null, "110CN [disguise] toy 490714401 must parse cleanly");
        Check.Equal(1, disguiseDef!.Forms.Length);
        Check.Equal((byte)1, disguiseDef.Forms[0].Kind);
        Check.Equal(400001546u, disguiseDef.Forms[0].Template);
        Check.Equal(300, disguiseDef.Forms[0].Seconds);

        var townAccount = selectedAccount with { Phase = LocalEntryPhase.TownReady };
        var toyInstance = new LocalItemAsset(Guid.NewGuid(), disguiseDef.Source, 2, 0, 81, new LocalItemAttributes(0, 0), zero119, ImmutableArray<byte>.Empty);
        var bagBefore = new LocalAssetsSnapshot(owner, 1, character.Id, character.Revision, []) { Items = [toyInstance] };
        var useReq = new LocalPotionUseCommand(1, 81, 0, 12345, 490714401u, 0);
        var bagAfter = LocalDisguiseRules.Consume(townAccount, bagBefore, useReq, disguiseDef, 1733570000);
        Check.Equal(1u, LocalItemRules.All(bagAfter).Single(r => r.Slot == 81).Count);
        var pendingState = new LocalDisguiseState(owner, 1, character.Id, useReq, bagAfter.Revision, bagAfter.AccountRevision, 1733570000, character.Town, character.Area);
        var appliedState = LocalDisguiseRules.Apply(townAccount, bagAfter, pendingState, new LocalDisguiseApplyCommand(2, 1, 400001546u, 490714401u), disguiseDef, 1733570001);
        Check.Equal((byte)1, appliedState.Kind);
        Check.Equal(400001546u, appliedState.Form);
        Check.Equal(1733570301L, appliedState.EndsAt);

        byte[] paddedC211 = new byte[16];
        paddedC211[0] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(paddedC211.AsSpan(1, 4), 400001546u);
        BinaryPrimitives.WriteUInt32LittleEndian(paddedC211.AsSpan(5, 4), 490714401u);
        byte[] trimmedC211 = Client110PacketCodec.TrimKnownC2SPadding(1, 211, paddedC211);
        Check.Equal(9, trimmedC211.Length);
        var parsedC211 = LocalDisguisePackets.Read(trimmedC211);
        Check.Equal((byte)1, parsedC211.Kind);
        Check.Equal(400001546u, parsedC211.Form);
        Check.Equal(490714401u, parsedC211.Source);
        Check.Equal(0, Client110PacketCodec.TrimKnownC2SPadding(1, 212, new byte[16]).Length);

        // 6. C16 SupportedOptions110 & C2114 ObservedNoReplyOpcodes
        var exileEnter110 = new EnterDungeonRequest(12345u, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0);
        Check.True(!LocalDungeonPackets.SupportedOptions(exileEnter110), "100-cap SupportedOptions must still reject Field7=1");
        Check.True(Client110DungeonModule.SupportedOptions110(exileEnter110), "110CN SupportedOptions110 must admit Field7=1 across Exile/Black/SharedRaid/Evildom");
        Check.True(Client110BridgeModule.ObservedNoReplyOpcodes.Contains((ushort)2114), "C2114 gamepad log must be silently observed");
        Check.True(Client110BridgeModule.ObservedNoReplyOpcodes.Contains((ushort)2114), "C2114 gamepad log must be silently observed");
        Check.True(!Client110BridgeModule.ObservedNoReplyOpcodes.Contains((ushort)212), "C212 disguise cancel must be handled by DisguiseFollowUpHandler");
    }

    private sealed class SoulBenderGrantSkillCatalog : ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job, ushort id)
        {
            if (job != 0) return null;
            return id switch
            {
                169 => new LocalSkillDefinition(169, true, 1, 0, [1], [], [], [], [], [0], [], 1, "SB-169", true),
                170 => new LocalSkillDefinition(170, false, 10, 0, [1], [], [], [], [], [10], [new(169, 1)], 0, "SB-170", true),
                41 => new LocalSkillDefinition(41, true, 15, 2, [10], [], [], [], [], [15, 15], [], 0, "SB-41", true),
                18 => new LocalSkillDefinition(18, true, 15, 2, [10], [], [], [], [], [20, 20], [new(41, 1)], 0, "SB-18", true),
                _ => null
            };
        }
        public ImmutableArray<LocalLearnedSkill> Initial(byte job) => [new(169, 1, 2)];
        public ImmutableArray<LocalSkillRequirement> AdvancementGrants(byte job, byte level, byte growType)
            => (growType & 15) == 2 ? [new(18, 1)] : [];
    }

    private static async Task Client110SoulBenderSkillPrerequisiteAndFirstAwakening7123BossAlign()
    {
        // 1. Soul Bender (Job=0, GrowType=2) free grant Skill 18 Lv1 without Skill 41
        var skillCatalog = new SoulBenderGrantSkillCatalog();
        var sbProfile = new LocalGameplayProfile(
            [new(18, 1, 0), new(169, 1, 2)],
            new LocalProgressionState(0, 500, 10, 0x02, 20, 156, 20261208, 1000, 1000),
            LocalQuestState.Empty,
            true);

        // Learning an unrelated skill (170, prerequisite 169) must succeed without buying 41
        var learn170 = LocalSkillsRules.Train(0, 20, sbProfile, new(0, 0, [new(170, 1, false)]), skillCatalog);
        Check.True(learn170.Skills.Any(s => s.Id == 170 && s.Level == 1), "Soul Bender must learn skill 170 without buying prerequisite 41 of free grant 18");
        Check.Equal((ushort)490, learn170.Sp);

        // Actively purchasing rank 2 of skill 18 without 41 must still reject with Error 19
        LocalSkillRuleException? upgrade18Ex = null;
        try { LocalSkillsRules.Train(0, 20, sbProfile, new(0, 0, [new(18, 1, false)]), skillCatalog); }
        catch (LocalSkillRuleException ex) { upgrade18Ex = ex; }
        Check.True(upgrade18Ex is { Code: 19 }, "Purchasing paid rank of skill 18 without prerequisite 41 must still reject with Error 19");

        // Buying 41 + upgrading 18 to Lv2 together succeeds
        var learn41And18 = LocalSkillsRules.Train(0, 20, sbProfile, new(0, 0, [new(41, 1, false), new(18, 1, false)]), skillCatalog);
        var withPaid18 = sbProfile with
        {
            Skills = learn41And18.Skills,
            Progression = sbProfile.Progression with { Sp = learn41And18.Sp, Tp = learn41And18.Tp }
        };

        // Refunding 41 alone while keeping paid 18 Lv2 must still reject with Error 19
        LocalSkillRuleException? refund41Ex = null;
        try { LocalSkillsRules.Train(0, 20, withPaid18, new(0, 0, [new(41, 1, true)]), skillCatalog); }
        catch (LocalSkillRuleException ex) { refund41Ex = ex; }
        Check.True(refund41Ex is { Code: 19 }, "Refunding 41 while retaining paid rank 2 of skill 18 must reject with Error 19");

        // Full skill reset (C483) refunds 41 -> 0 and 18 -> free Lv1 cleanly without Error 19
        var resetPlan = LocalSkillResetRules.Reset(0, 20, withPaid18, 0, skillCatalog);
        Check.True(resetPlan.Skills.Any(s => s.Id == 18 && s.Level == 1), "Reset must retain free grant skill 18 at Lv1");
        Check.True(resetPlan.Skills.All(s => s.Id != 41), "Reset must refund paid prerequisite skill 41");
        Check.Equal((ushort)500, resetPlan.Sp);

        // 2. FirstAwakening 7123 (110CN): room (4,0) 76425 has 0 blocking spawns while BossX/BossY aligns to (7,0) with layered 100008696
        var r4 = new LocalDungeonRoom(4, 0, 76425, [new(109015611, 50, 3, false) { Dummy = true }, new(63821, 50, 0, false)], 1 | 4);
        var r5 = new LocalDungeonRoom(5, 0, 57790, [], 1 | 4);
        var r6 = new LocalDungeonRoom(6, 0, 57791, [], 1 | 4);
        var layer100008696 = new LocalDungeonRoom(7, 0, 100008696, [new(109015887, 50, 3, true), new(109015476, 50, 0, false)], 0);
        var r7 = new LocalDungeonRoom(7, 0, 57792, [new(65455, 50, 0, true)], 4) { CinematicLayer = layer100008696 };
        var def7123 = new LocalDungeonDefinition(7123, 50, 0, 7, 0, r4)
        {
            Rooms = [r4, r5, r6, r7],
            ResourceHash = new string('E', 64),
            QuestConnections = ImmutableHashSet.Create((ushort)3362),
            Client110RelaxedStory = true,
            DisableDrops = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false
        };

        await using var f = await LocalGmGameTests.New("110cn-7123-boss-align");
        var selected = f.Account.Selected! with
        {
            Level = 50,
            Gameplay = f.Account.Selected!.Gameplay with { Initialized = true }
        };
        using (var w = await f.Store.PrepareGameplayChangeAsync(f.Account, f.Assets, selected, f.Assets, default))
        {
            w.Commit();
            f.Account = w.ProposedAccount;
            f.Assets = w.ProposedAssets;
        }
        var run = new LocalDungeonState(f.Account.OwnerGuid, f.Account.Epoch, f.Account.Selected!.Id,
            LocalDungeonPhase.Loading, 7, [7123], def7123)
        {
            RunId = Guid.NewGuid(),
            Room = r4,
            ActorFirst = 402,
            RewardLevel = 50,
            Visited = ImmutableHashSet.Create(((byte)4, (byte)0)),
            MonsterExperienceTotals = [0, 0, 0, 0]
        };
        f.Apply(new CommandEffect("Seed", new SeedRunOutcome(f.Account, f.Assets, run)));
        var nav = new LocalDungeonExecutor(f.Store, new FixedTownRoutes(), new FixedDungeonCatalog(def7123),
            new FoundationExecutor(), f.Store, new StaticQuestCatalog([]), clientDelegatedCombat: true);

        async Task<LocalDungeonOutcome> RunNav(SessionCommand cmd)
            => (LocalDungeonOutcome)f.Apply(await nav.ExecuteAsync(cmd, f.Context, default)).Outcome!;

        // Loading room (4,0) 76425 must clear (4,0) WITHOUT prematurely setting DungeonCleared
        var loaded4 = await RunNav(new LocalDungeonLoadedCommand());
        Check.Equal(LocalDungeonStatus.Loaded, loaded4.Result);
        Check.True(!f.Run!.DungeonCleared, "7123 room (4,0) 76425 must NOT prematurely trigger DungeonCleared");
        Check.True(f.Run!.ClearedRooms.Contains((4, 0)), "7123 room (4,0) 76425 must mark cleared so MOVE MAP (5,0) is allowed");

        // Movie 630 finishes and ACT sends MOVE MAP (5,0) -> must succeed instead of rejecting with settlement error
        var move5 = await RunNav(new LocalDungeonMoveCommand(5, 0) { Sequence = 10 });
        Check.Equal(LocalDungeonStatus.RoomStarted, move5.Result);
        Check.Equal(57790u, f.Run!.Room!.MapId);

        // Walk (5,0) -> (6,0) -> (7,0) -> layered 100008696
        Check.Equal(LocalDungeonStatus.Loaded, (await RunNav(new LocalDungeonLoadedCommand())).Result);
        Check.Equal(LocalDungeonStatus.RoomStarted, (await RunNav(new LocalDungeonMoveCommand(6, 0) { Sequence = 11 })).Result);
        Check.Equal(LocalDungeonStatus.Loaded, (await RunNav(new LocalDungeonLoadedCommand())).Result);
        Check.Equal(LocalDungeonStatus.RoomStarted, (await RunNav(new LocalDungeonMoveCommand(7, 0) { Sequence = 12 })).Result);
        Check.Equal(LocalDungeonStatus.Loaded, (await RunNav(new LocalDungeonLoadedCommand())).Result);

        // Base room (7,0) clear must NOT prematurely clear dungeon while layered 100008696 still holds real Boss 109015887
        Check.True(LocalWisdomStory.Layer(def7123, r7), "7123 room (7,0) must qualify as a 110CN story combat layer");
        Check.True(!LocalDungeonCombatRules.DungeonClearEvidence(f.Run!, r7, false), "7123 room (7,0) base must not clear dungeon before entering layer 100008696");

        // Transition into layered 100008696 and verify killing real boss 109015887 triggers DungeonCleared
        var enterLayer = await RunNav(new LocalDungeonMoveCommand(7, 0) { Layer = true, Sequence = 13 });
        Check.Equal(LocalDungeonStatus.RoomStarted, enterLayer.Result);
        Check.Equal(LocalDungeonStatus.Loaded, (await RunNav(new LocalDungeonLoadedCommand())).Result);
        Check.True(f.Run!.InCinematicLayer && LocalWisdomStory.Loaded(f.Run!), "7123 layered 100008696 must be active and loaded");
        ushort layerBossActor = LocalDungeonNavigation.ActorBase(f.Run! with { Room = layer100008696 });
        var afterBossKill = f.Run! with { DeadActors = f.Run!.DeadActors.Add(layerBossActor) };
        Check.True(LocalDungeonCombatRules.IsDungeonClearedAfterRoomClear(f.Run!, afterBossKill, layer100008696, true, false),
            "Killing real Boss 109015887 in layered 100008696 at aligned (7,0) must trigger DungeonCleared");
    }

    private static async Task Client110CloudLog20261208BakalCubeAndFullFixes()
    {
        string hash = new('A', 64);
        var now = new DateTimeOffset(2026, 12, 8, 20, 0, 0, TimeSpan.FromHours(8));

        // 1) 主问题：龙焰晶体 C1903(subType=1,kind=2) Host 端到端 -> 仅扣 1 晶体、不覆写 Raw119、必按序下发 ACK2091(8B)+ACK1903(7B)，随后 C2092(apply=1) 落盘
        {
            var weaponTpl = new LocalItemTemplate(101001067u, LocalItemKind.Weapon, 9, 64, 12, 1, 50, 105, ushort.MaxValue, hash)
            {
                WeaponQualification = LocalWeaponQualification.None
            };
            var cubeTpl = new LocalItemTemplate(10340761u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 10000, 0, 1, ushort.MaxValue, hash);
            var weaponRaw = new byte[119];
            BinaryPrimitives.WriteUInt32LittleEndian(weaponRaw.AsSpan(2), weaponTpl.TemplateId);
            BinaryPrimitives.WriteUInt32LittleEndian(weaponRaw.AsSpan(6), 12345);
            BinaryPrimitives.WriteUInt16LittleEndian(weaponRaw.AsSpan(11), 50);
            weaponRaw[0x72] = 10;
            weaponRaw[0x73] = 2;
            weaponRaw[0x74] = 101;
            var weaponItem = new LocalItemAsset(Guid.NewGuid(), weaponTpl, 1, 0, 9, new LocalItemAttributes(12345, 50), weaponRaw.ToImmutableArray(), ImmutableArray<byte>.Empty);
            var cubeRaw = new byte[119];
            BinaryPrimitives.WriteUInt32LittleEndian(cubeRaw.AsSpan(2), cubeTpl.TemplateId);
            BinaryPrimitives.WriteUInt32LittleEndian(cubeRaw.AsSpan(6), 5u);
            var cubeItem = new LocalItemAsset(Guid.NewGuid(), cubeTpl, 5, 0, 125, new LocalItemAttributes(0, 0), cubeRaw.ToImmutableArray(), ImmutableArray<byte>.Empty);

            var conflict = ImmutableDictionary<byte, byte>.Empty.Add(1, 101).Add(2, 102).Add(10, 110);
            var bakalRules = new Client110BakalWeaponRules(
                [101001062u], [101001061u], [101001063u],
                ImmutableDictionary<int, uint>.Empty.Add(1, 101001067u),
                [101001067u],
                [], [],
                [1, 2, 10, 20],
                [101, 102, 110, 120, 181],
                conflict,
                [10343706u],
                [10340761u],
                181);
            var growthCatalog = new MinimalBakalGrowthCatalog(bakalRules, weaponTpl, cubeTpl);
            var store = new InMemoryBakalGrowthStore();

            var growthExec = new LocalClient110GrowthExecutor(
                store,
                growthCatalog,
                new AccountFlagSeedExecutor(),
                () => now.ToUnixTimeSeconds(),
                () => 123);
            await using var session = new GameSession(16, growthExec);
            var ownerGuid = session.Id;
            var ch = new LocalCharacter(1, 0, "BakalHero", 0, 110, 1, 1,
                new LocalCharacterStats(ImmutableDictionary<string, long>.Empty), 38, 0, 100, 100, 5, 0, hash)
            {
                Gameplay = LocalGameplayProfile.Empty with
                {
                    Initialized = true,
                    Progression = LocalProgressionState.Empty with { Hp = 1000 }
                }
            };
            var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, ownerGuid, 1, LocalEntryPhase.TownReady, [ch], ch);
            var assets = LocalItemRules.WithItems(new LocalAssetsSnapshot(ownerGuid, 1, 1, 1, []) { Gold = 1_000_000L }, [weaponItem, cubeItem]);
            store.Seed(ownerGuid, assets);
            await session.SubmitAsync(new AccountFlagSeedCommand(account, assets));

            var sent = new List<WirePacket>();
            var ctx = new RouteContext(session, (raw, _) =>
            {
                sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };

            var handlers = Client110GrowthModule.BuildCommandHandlers();
            // 构造 335B C1903: U8(subType=1)+U8(kind=2)+U16(weaponSlot=9)+Raw(8)+U32[80](excluded[0]=120)+U16(cubeSlot=125)+U8(weaponList=0)
            var c1903Body = new byte[335];
            c1903Body[0] = 1;
            c1903Body[1] = 2;
            BinaryPrimitives.WriteUInt16LittleEndian(c1903Body.AsSpan(2, 2), 9);
            BinaryPrimitives.WriteUInt32LittleEndian(c1903Body.AsSpan(12, 4), 120u);
            BinaryPrimitives.WriteUInt16LittleEndian(c1903Body.AsSpan(332, 2), 125);
            c1903Body[334] = 0;

            var r1903 = await handlers[Client110EquipmentBookPackets.BakalAutoRollOpcode].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110EquipmentBookPackets.BakalAutoRollOpcode, 10, false, c1903Body, c1903Body),
                ctx, default);
            Check.True(r1903.Outcome == "Client110BakalAutoRollSucceeded", $"Expected Client110BakalAutoRollSucceeded, got {r1903.Outcome}: {r1903.Detail}");
            int idx2091 = sent.FindIndex(p => p.Class == 1 && p.Opcode == Client110EquipmentBookPackets.BakalWeaponFlameRollOpcode);
            int idx1903 = sent.FindIndex(p => p.Class == 1 && p.Opcode == Client110EquipmentBookPackets.BakalAutoRollOpcode);
            Check.True(idx2091 >= 0 && idx1903 > idx2091, "C1903 must emit ACK2091 before ACK1903");
            var ack2091 = sent[idx2091];
            var ack1903 = sent[idx1903];
            Check.Equal(8, ack2091.Body.Length);
            Check.Equal((byte)1, ack2091.Body[0]);
            byte rolledOpt2 = ack2091.Body[7];
            Check.True(rolledOpt2 == 181, $"Excluded 120 + current 101 + conflict(102,110) leaves only 181, got {rolledOpt2}");
            Check.Equal(7, ack1903.Body.Length);
            Check.Equal((uint)rolledOpt2, BinaryPrimitives.ReadUInt32LittleEndian(ack1903.Body.AsSpan(3, 4)));
            var midAssets = session.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.Equal(4u, LocalItemRules.All(midAssets).Single(i => i.Slot == 125).Count);
            Check.Equal((byte)101, LocalItemRules.All(midAssets).Single(i => i.Slot == 9).Raw119[0x74]);
            Check.True(session.Snapshot.Get<LocalBakalPendingRoll>() is { CandidateOption2: 181 });

            // 紧接 C2092(byte[19]=0，右按钮「应用转换属性」0x140875bf0) 正式落盘: Raw(13) + U16(slot=9) + U32(itemId=101001067) + U8(0) = 20B
            sent.Clear();
            var c2092Body = new byte[20];
            BinaryPrimitives.WriteUInt16LittleEndian(c2092Body.AsSpan(13, 2), 9);
            BinaryPrimitives.WriteUInt32LittleEndian(c2092Body.AsSpan(15, 4), 101001067u);
            c2092Body[19] = 0;
            var r2092 = await handlers[Client110EquipmentBookPackets.BakalWeaponFlameApplyOpcode].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110EquipmentBookPackets.BakalWeaponFlameApplyOpcode, 11, false, c2092Body, c2092Body),
                ctx, default);
            Check.Equal("Client110BakalWeaponFlameApplySucceeded", r2092.Outcome);
            Check.Equal((byte)181, LocalItemRules.All(session.Snapshot.Get<LocalAssetsSnapshot>()!).Single(i => i.Slot == 9).Raw119[0x74]);

            // 再洗一次并点左按钮「应用当前属性」C2092(byte[19]=1，0x140875af0->0x1408761b0)，确认保留 181 不被覆写
            var r1903Again = await handlers[Client110EquipmentBookPackets.BakalAutoRollOpcode].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110EquipmentBookPackets.BakalAutoRollOpcode, 12, false, c1903Body, c1903Body),
                ctx, default);
            Check.Equal("Client110BakalAutoRollSucceeded", r1903Again.Outcome);
            c2092Body[19] = 1;
            var r2092Keep = await handlers[Client110EquipmentBookPackets.BakalWeaponFlameApplyOpcode].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110EquipmentBookPackets.BakalWeaponFlameApplyOpcode, 13, false, c2092Body, c2092Body),
                ctx, default);
            Check.Equal("Client110BakalWeaponFlameApplySucceeded", r2092Keep.Outcome);
            Check.Equal((byte)181, LocalItemRules.All(session.Snapshot.Get<LocalAssetsSnapshot>()!).Single(i => i.Slot == 9).Raw119[0x74]);
        }

        // 2) P0：巴卡尔三龙/守门将跨房击杀战令战斗证明放行，普通副本跨房仍拦截
        {
            var owner = Guid.NewGuid();
            var c = new LocalCharacter(1, 0, "BakalBP", 0, 110, 0, 0, new(ImmutableDictionary<string, long>.Empty), 38, 0, 0, 0, 0, 0, hash)
            {
                Gameplay = LocalGameplayProfile.Empty with { Initialized = true, Progression = LocalProgressionState.Empty with { Hp = 100 } }
            };
            var account = new LocalAccountSnapshot("local", owner, 1, LocalEntryPhase.TownReady, [c], c);
            var before = new LocalAssetsSnapshot(owner, 1, 1, 0, []);
            var startRoom = new LocalDungeonRoom(0, 1, 1001, []);
            var bossRoom = new LocalDungeonRoom(1, 1, 1002, [new(200, 110, 3)]);
            var bakalDef = new LocalDungeonDefinition(100003150, 1, 0, 1, 1, startRoom)
            {
                ResourceHash = hash,
                Rooms = ImmutableArray.Create(startRoom, bossRoom)
            };
            var bakalRun = new LocalDungeonState(owner, 1, 1, LocalDungeonPhase.Ready, 0, [], bakalDef)
            {
                RunId = Guid.NewGuid(),
                RewardLevel = 110,
                Room = startRoom,
                InitializedRooms = ImmutableHashSet.Create(((byte)0, (byte)1))
            };
            ushort bossActor = LocalDungeonNavigation.ActorBase(bakalRun with { Room = bossRoom });
            var afterBakalRun = bakalRun with { DeadActors = bakalRun.DeadActors.Add(bossActor), ClearedRooms = bakalRun.ClearedRooms.Add((1, 1)), DungeonCleared = true, ClearElapsedMilliseconds = 500 };
            var raw = new byte[74];
            BinaryPrimitives.WriteUInt32LittleEndian(raw, bossActor);
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(4), c.Id);
            var cmd = new LocalDungeonDeathCommand(bossActor, c.Id, raw.ToImmutableArray());
            string key = LocalDungeonCombatRules.DeathKey(bakalRun, bossRoom, bossActor);
            string input = LocalDungeonCombatRules.Input(account, bakalRun, bossRoom, bossActor, bossRoom.Monsters[0], cmd, new string('B', 64), 0);
            string resultJson = System.Text.Json.JsonSerializer.Serialize(new LocalDungeonDeathReceiptResult(bossActor, 0, true, true, [1002], 500, [0, 0, 0, 0]));
            var next = before with { Receipts = before.Receipts.Add(key, new LocalRewardReceipt(key, input, resultJson)) };
            var proof = new LocalBattlePassCombatProof(bakalRun, afterBakalRun, bossRoom, bossActor, new LocalGameplayRulesTests.QuestCatalog());
            Check.True(proof.Events(account, before, next).Length >= 1, "Bakal cross-room boss kill must pass BattlePass combat proof");

            // 普通副本跨房击杀依然严格拦截
            var normalDef = bakalDef with { Id = 10u };
            var normalRun = bakalRun with { Definition = normalDef };
            var normalAfter = afterBakalRun with { Definition = normalDef };
            string normalKey = LocalDungeonCombatRules.DeathKey(normalRun, bossRoom, bossActor);
            string normalInput = LocalDungeonCombatRules.Input(account, normalRun, bossRoom, bossActor, bossRoom.Monsters[0], cmd, new string('B', 64), 0);
            var normalNext = before with { Receipts = before.Receipts.Add(normalKey, new LocalRewardReceipt(normalKey, normalInput, resultJson)) };
            var normalProof = new LocalBattlePassCombatProof(normalRun, normalAfter, bossRoom, bossActor, new LocalGameplayRulesTests.QuestCatalog());
            Check.Throws<InvalidDataException>(() => normalProof.Events(account, before, normalNext));
        }

        // 3) P0：噩梦回廊 C16 进图触发 N2410，且同 RunId 下 C72 预览不重抽/不重复发 N2410
        {
            var buffCards = ImmutableDictionary.CreateBuilder<sbyte, Client110NightmareBuffCardConfig>();
            for (sbyte id = 1; id <= 12; id++) buffCards[id] = new(id, 0, [10210 + id], 25000);
            var nmCat = new Client110NightmareCloisterCatalogData(
                WeeklyDungeonIds: [400002174u], MaxClearFloorCount: 16, WeeklyGrowthPointLimit: 120,
                ClearStageBonusPoint: 1000, CounterRateBonusPoint: 10, TimeBonusPoint: 10, DungeonTimeoutSeconds: 600,
                BuffCards: buffCards.ToImmutable(), GrowthRequiredPoints: [10], RankRewards: [new(1, 0, 0)],
                MaxCardCount: 32, MaxStepLevel: 10, StepLevelUpExp: [1500], BookMissions: [], BookExpRewards: [],
                RewardTemplates: ImmutableDictionary<uint, LocalItemTemplate>.Empty);
            var registry = new Client110NightmareCloisterRunRegistry();
            var ownerGuid = Guid.NewGuid();
            var ch = new LocalCharacter(1, 0, "NmHero", 0, 110, 1, 1, new(ImmutableDictionary<string, long>.Empty), 181, 0, 100, 100, 5, 0, hash);
            var acc = new LocalAccountSnapshot("nm-acc", ownerGuid, 1, LocalEntryPhase.TownReady, [ch], ch);
            var assets = new LocalAssetsSnapshot(ownerGuid, 1, 1, 1, []);
            var nmRoom = new LocalDungeonRoom(0, 0, 2001, []);
            var nmDef = new LocalDungeonDefinition(400002174u, 1, 0, 0, 0, nmRoom) { ResourceHash = hash };
            var nmRun = new LocalDungeonState(ownerGuid, 1, 1, LocalDungeonPhase.Ready, 0, [], nmDef) { RunId = Guid.NewGuid() };

            await using var nmSession = new GameSession(8, new InlineSeedRunExecutor());
            await nmSession.SubmitAsync(new SeedRunCommand(acc, assets, null));
            var nmSent = new List<WirePacket>();
            var nmCtx = new RouteContext(nmSession, (raw, _) =>
            {
                nmSent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };

            var wrappedC16 = Client110NightmareCloisterModule.WrapStartDungeon(
                new LambdaHandler(async (_, c, t) =>
                {
                    await c.Session.SubmitAsync(new SeedRunCommand(acc, assets, nmRun), t);
                    return new RouteResult("LocalDungeonStarted");
                }),
                nmCat, registry, () => now);
            await wrappedC16.HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 16, 1, false, [], []), nmCtx, default);
            Check.Equal(1, nmSent.Count(p => p.Class == 0 && p.Opcode == Client110NightmareCloisterPackets.DungeonInfoNoticeOpcode));
            var n2410 = nmSent.Single(p => p.Class == 0 && p.Opcode == Client110NightmareCloisterPackets.DungeonInfoNoticeOpcode);
            Check.Equal(12, n2410.Body.Length);
            Check.True(n2410.Body.Take(9).All(b => b > 0), "N2410 must contain 9 non-zero buff card ids");
            var firstCards = registry.GetRun("nm-acc")!.OfferCards;

            // 同一 RunId 下再次经过 WrapStartDungeon（模拟 C72 选择预览），不得重抽或重发 N2410
            var wrappedC72 = Client110NightmareCloisterModule.WrapStartDungeon(
                new LambdaHandler((_, _, _) => ValueTask.FromResult(new RouteResult("ChoicePreview"))),
                nmCat, registry, () => now);
            await wrappedC72.HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 72, 2, false, [], []), nmCtx, default);
            Check.Equal(1, nmSent.Count(p => p.Class == 0 && p.Opcode == Client110NightmareCloisterPackets.DungeonInfoNoticeOpcode));
            Check.True(firstCards.SequenceEqual(registry.GetRun("nm-acc")!.OfferCards));
        }

        // 4) P1：C1395 target==0 在 110CN 桥接下回 3B 拒绝而不抛 ProtocolException，100 级保持原异常
        {
            await using var advSession = new GameSession(8, new AccountFlagSeedExecutor());
            var dir = new LocalAdventureDirectory(ImmutableDictionary<ushort, byte>.Empty);
            var advSent = new List<WirePacket>();
            var ctx110 = new RouteContext(advSession, (raw, _) =>
            {
                advSent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
            byte[] zeroBody = [0, 0, 0, 0, 0, 0];
            var res110 = await LocalAdventureModule.HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, LocalAdventurePackets.ProfileRequest, 5, false, zeroBody, zeroBody),
                ctx110, dir, default);
            Check.Equal("Client110AdventureProfileTargetZeroIgnored", res110.Outcome);
            Check.Equal(1, advSent.Count);
            Check.Bytes(LocalAdventurePackets.Rejected(3), advSent[0].Body);

            var ctx100 = new RouteContext(advSession, (_, _) => ValueTask.CompletedTask, (_, _) => ValueTask.CompletedTask) { Client110Bridge = false };
            await Check.ThrowsAsync<ProtocolException>(() => LocalAdventureModule.HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, LocalAdventurePackets.ProfileRequest, 6, false, zeroBody, zeroBody),
                ctx100, dir, default).AsTask());
        }

        // 5) P1：战令(allowMailFallback=true) 与 畅玩任务(C1981) 满包自动降级发系统邮件，100 级战令默认仍抛满包异常
        {
            var ownerGuid = Guid.NewGuid();
            var ch = new LocalCharacter(1, 0, "FullBagHero", 0, 110, 1, 1, new(ImmutableDictionary<string, long>.Empty), 38, 0, 100, 100, 5, 0, hash)
            {
                Gameplay = LocalGameplayProfile.Empty with { Initialized = true }
            };
            var bpDef = new LocalBattlePassDefinition(
                hash, 90001u, 90002u, 90003u,
                ImmutableDictionary<int, ImmutableArray<LocalBattlePassReward>>.Empty.Add(1, [new LocalBattlePassReward(490033665u, 2, 0)]),
                Enumerable.Repeat(1000, 50).ToImmutableArray())
            {
                Schedule = LocalBattlePassSchedule.Permanent
            };
            var bpPremium = LocalAccountPremium.Empty with { BattlePass = new LocalBattlePassState(hash, false, false, 1, 0, new string('0', 56)) };
            var acc = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, ownerGuid, 1, LocalEntryPhase.TownReady, [ch], ch)
            {
                Premium = bpPremium
            };
            var rewardTpl = new LocalItemTemplate(490033665u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 999, 0, 1, ushort.MaxValue, hash);
            var fillerItems = Enumerable.Range(121, 56).Select(slot =>
            {
                var fillerTpl = new LocalItemTemplate((uint)(700000 + slot), LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1, 0, 1, ushort.MaxValue, hash);
                var raw = new byte[119];
                BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), fillerTpl.TemplateId);
                BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6), 1u);
                return new LocalItemAsset(Guid.NewGuid(), fillerTpl, 1, 0, (ushort)slot, new LocalItemAttributes(0, 0), raw.ToImmutableArray(), ImmutableArray<byte>.Empty);
            }).ToArray();
            var fullAssets = LocalItemRules.WithItems(
                new LocalAssetsSnapshot(ownerGuid, 1, 1, 1, []) { Premium = bpPremium },
                fillerItems);
            var tplMap = new StaticItemsTemplateMap(new Dictionary<uint, LocalItemTemplate> { [rewardTpl.TemplateId] = rewardTpl });

            // 100 级默认 allowMailFallback=false 仍抛满包异常
            Check.Throws<InvalidDataException>(() => LocalBattlePassRules.Claim(
                acc, fullAssets, new LocalBattlePassClaim(0, 0, 1), bpDef, tplMap, now, allowMailFallback: false));

            // 110CN 启用 allowMailFallback=true 自动转系统邮件
            var bpMailPlan = LocalBattlePassRules.Claim(
                acc, fullAssets, new LocalBattlePassClaim(0, 0, 1), bpDef, tplMap, now, allowMailFallback: true);
            Check.True(bpMailPlan.MailDelivered && bpMailPlan.Character is not null);
            Check.Equal(1, bpMailPlan.Character!.Gameplay.Mailbox.Mails.Length);
            Check.Equal(490033665u, bpMailPlan.Character.Gameplay.Mailbox.Mails[0].Attachments[0].Asset.Template.TemplateId);

            // 畅玩任务满包自动降级发系统邮件
            var mmDef = new Client110MainMissionDefinition(2092, 1, 100, 0, Client110MainMissionGoal.DailyClaim, 1, [], 50,
                [new LocalAssetGrant(rewardTpl, 2, new(1, 0))]);
            var mmCat = new Client110MainMissionCatalog([mmDef], [], [], [], 1, [], "mm-hash");
            long unixNow = now.ToUnixTimeSeconds();
            var mmState = new Client110MainMissionState(Client110MainMissionRules.DayAt(unixNow), Client110MainMissionRules.WeekAt(unixNow), "mm-hash",
                [new Client110MainMissionRow(0, 2092, 1)], []);
            var mmPlan = Client110MainMissionPlans.Create(acc, fullAssets, mmState,
                new Client110MainMissionCommand(1, Client110MainMissionOperation.DailyClaim, 0), mmCat, unixNow, 1, 0);
            Check.True(mmPlan.MailDelivered && mmPlan.Character is not null);
            Check.Equal(1, mmPlan.Character!.Gameplay.Mailbox.Mails.Length);
            Check.Equal(490033665u, mmPlan.Character.Gameplay.Mailbox.Mails[0].Attachments[0].Asset.Template.TemplateId);
        }

        // 6) P2：名称装饰卡放行 [trade]（110CN PVF 实际格式）并仍拦截未知 attach type
        {
            string tradeDef = CashNameTagTests.Definition.Replace("`[sealing]`", "`[trade]`", StringComparison.Ordinal);
            string tradeHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(tradeDef)));
            var parsedTrade = LocalCashNameTagCatalog.ParseTemplate(836001u, tradeDef, tradeHash);
            Check.Equal(836001u, parsedTrade.TemplateId);
            string badDef = CashNameTagTests.Definition.Replace("`[sealing]`", "`[account]`", StringComparison.Ordinal);
            string badHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(badDef)));
            Check.Throws<InvalidDataException>(() => LocalCashNameTagCatalog.ParseTemplate(836001u, badDef, badHash));
        }

        // 7) P2：110CN 城镇切图放行同区刷新 / 多阶段 80/0->143/1 / Lv110 登船返回 139/0，且 100 级严格模式仍拒绝
        {
            var towns = new Dictionary<ushort, string>
            {
                [38] = """
                    [area]
                    0 `synthetic/seria_out.map`
                    [permission]
                    [need level]
                    1
                    [/permission]
                    `[normal]`
                    [/area]
                    [area]
                    1 `synthetic/seria_room.map`
                    [permission]
                    [need level]
                    1
                    [/permission]
                    `[gate]` 450 234
                    [/area]
                    """,
                [80] = """
                    [area]
                    0 `synthetic/t80_base.map`
                    [phase]
                    `synthetic/t80_phase1.map`
                    [/phase]
                    [permission]
                    [need level]
                    100
                    [/permission]
                    `[normal]`
                    [/area]
                    [phase]
                    `completed quest` 9999
                    [/phase]
                    """,
                [143] = "[area]\n1 `synthetic/t143_a1.map`\n[permission]\n[need level]\n100\n[/permission]\n`[normal]`\n[/area]\n",
                [139] = "[area]\n0 `synthetic/t139_a0.map`\n[permission]\n[need level]\n100\n[/permission]\n`[normal]`\n[/area]\n"
            };
            var maps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["map/synthetic/seria_out.map"] = "[town movable area]\n622 196 0 0 38 1\n[/town movable area]\n",
                ["map/synthetic/seria_room.map"] = "[town movable area]\n858 103 30 300 38 0 433 311 0 0 -1 -1\n[/town movable area]\n",
                ["map/synthetic/t80_base.map"] = "[town movable area]\n[/town movable area]\n",
                ["map/synthetic/t80_phase1.map"] = "[town movable area]\n10 10 100 100 143 1\n[/town movable area]\n",
                ["map/synthetic/t143_a1.map"] = "[town movable area]\n10 10 100 100 80 0\n[/town movable area]\n",
                ["map/synthetic/t139_a0.map"] = "[town movable area]\n[/town movable area]\n"
            };
            var townCatalog = TownRouteCatalog.Parse(towns, maps, isClient110: true);
            var hero110 = new LocalCharacter(1, 0, "TownHero", 0, 110, 1, 1, new(ImmutableDictionary<string, long>.Empty), 80, 0, 100, 100, 5, 0, hash);

            // 100 级严格模式全部拒绝
            townCatalog.RelaxedClient110QuestGates = false;
            Check.True(!townCatalog.AllowsTransition(hero110, new(80, 0, 100, 100, 5), new(80, 0, 200, 100, 5)));
            Check.True(!townCatalog.AllowsTransition(hero110, new(80, 0, 100, 100, 5), new(143, 1, 100, 100, 5)));
            Check.True(!townCatalog.AllowsTransition(hero110, new(80, 0, 100, 100, 5), new(139, 0, 100, 100, 5)));

            // 110CN 桥接放行三类真实切图，同时仍拦截非 110 级返回瓦哈伊特
            townCatalog.RelaxedClient110QuestGates = true;
            Check.True(townCatalog.AllowsTransition(hero110, new(80, 0, 100, 100, 5), new(80, 0, 200, 100, 5)), "110CN same-area refresh must succeed");
            Check.True(townCatalog.AllowsTransition(hero110, new(80, 0, 100, 100, 5), new(143, 1, 100, 100, 5)), "110CN multi-phase road 80/0->143/1 must succeed");
            Check.True(townCatalog.AllowsTransition(hero110, new(80, 0, 100, 100, 5), new(139, 0, 100, 100, 5)), "110CN Lv110 return to Wahrheit 139/0 must succeed");
            Check.True(!townCatalog.AllowsTransition(hero110 with { Level = 100 }, new(80, 0, 100, 100, 5), new(139, 0, 100, 100, 5)), "Non-Lv110 must not bypass to Wahrheit 139/0");
        }
    }

    private sealed class MinimalBakalGrowthCatalog(Client110BakalWeaponRules bakalRules, params LocalItemTemplate[] tpls) : ILocalClient110GrowthCatalog
    {
        private readonly Dictionary<uint, LocalItemTemplate> _tpls = tpls.ToDictionary(t => t.TemplateId);
        public ulong Lv75Exp => Client110GrowthCatalog.DefaultLevel105Exp[75];
        public ulong ExpForLevel(int level, bool isSeon110 = false) => Client110GrowthCatalog.DefaultLevel105Exp[Math.Clamp(level, 1, 80)];
        public int LevelForExp(ulong exp, bool isSeon110 = false) => 80;
        public ulong MaxExp(bool isSeon110 = false) => Client110GrowthCatalog.DefaultLevel105Exp[^1];
        public ImmutableArray<ushort> ValidCustomOptions(uint templateId, ushort wornSlot) => [101, 102, 103, 104];
        public Client110GrowthItemMeta? InspectStackable(uint templateId) => null;
        public LocalItemTemplate? PrepareEquipmentTemplate(uint templateId) => _tpls.GetValueOrDefault(templateId);
        public LocalItemTemplate? PrepareStackableTemplate(uint templateId) => _tpls.GetValueOrDefault(templateId);
        public bool IsWeaponCloneMaterial(uint templateId) => false;
        public Client110WeaponCloneTarget? ResolveWeaponCloneTarget(byte job, uint src, uint mode, uint req, int seed) => null;
        public Client110SeonUpgradeRule? FindSeonUpgrade(uint sourceTemplateId) => null;
        public Client110FusionUpgradeRule? FindFusionUpgrade(uint sourceFusionId) => null;
        public Client110FusionExchangeRule? FindFusionExchange(uint exchangeType) => null;
        public Client110FusionRecipe? FindFusionRecipe(uint donorTemplateId) => null;
        public bool IsFusionSource(uint templateId) => false;
        public Client110CarvingRule? GetCarvingRule() => null;
        public Client110BakalWeaponRules? GetBakalWeaponRules() => bakalRules;
        public (byte Option0, byte Option1)? GetBakalWeaponDefaultOptions(uint templateId) => ((byte)1, (byte)2);
    }

    private sealed class InMemoryBakalGrowthStore : ILocalAssetsStore
    {
        private readonly Dictionary<Guid, LocalAssetsSnapshot> _saved = [];
        public void Seed(Guid owner, LocalAssetsSnapshot initial) => _saved[owner] = initial;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token) => Task.FromResult(_saved[expected.OwnerGuid]);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => PrepareCore(expected, before, expected.Selected!, next);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, CancellationToken token)
            => PrepareCore(expected, before, nextCharacter, next);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110GrowthAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalClient110GrowthPlan plan, CancellationToken token)
            => PrepareCore(expected, before, plan.Character, plan.Assets);
        private ValueTask<IPreparedLocalAssetsWrite> PrepareCore(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next)
        {
            var rows = LocalItemRules.All(next).Select(r => r.InstanceId == Guid.Empty ? r with { InstanceId = Guid.NewGuid() } : r).ToArray();
            var withIds = LocalItemRules.WithItems(next, rows);
            bool shared = !LocalItemRules.SameSharedAssets(before, next);
            var committed = withIds with { Revision = before.Revision + 1, AccountRevision = before.AccountRevision + (shared ? 1 : 0) };
            var nextAccount = LocalAssetsRules.ProposedGameplayAccount(expected, before, nextCharacter, committed);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Prepared(nextAccount, committed, () => _saved[expected.OwnerGuid] = committed));
        }
        private sealed class Prepared(LocalAccountSnapshot acc, LocalAssetsSnapshot assets, Action onCommit) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount => acc;
            public LocalAssetsSnapshot ProposedAssets => assets;
            public void Commit() => onCommit();
            public void Dispose() { }
        }
    }

    private sealed class StaticItemsTemplateMap(IReadOnlyDictionary<uint, LocalItemTemplate> map) : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint templateId) => map.TryGetValue(templateId, out var t) ? t : null;
    }

    private sealed class LambdaHandler(Func<WirePacket, RouteContext, CancellationToken, ValueTask<RouteResult>> run) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token) => run(packet, context, token);
    }

    private sealed record SeedRunCommand(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalDungeonState? Run) : SessionCommand;
    private sealed record SeedRunStateOutcome(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalDungeonState? Run) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => Run is null ? [Account, Assets] : [Account, Assets, Run];
    }
    private sealed class InlineSeedRunExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is SeedRunCommand seed
                ? ValueTask.FromResult(new CommandEffect("Seed", new SeedRunStateOutcome(seed.Account, seed.Assets, seed.Run)))
                : ValueTask.FromResult(new CommandEffect("Unhandled"));
    }

    private sealed record AccountFlagSeedCommand(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalChannelState? Channel = null) : SessionCommand;
    private sealed record AccountFlagSeedOutcome(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalChannelState? Channel = null) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => Channel is null
            ? [Account, Assets]
            : [Account, Assets, Channel];
    }
    private sealed class AccountFlagSeedExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is AccountFlagSeedCommand seed
                ? ValueTask.FromResult(new CommandEffect("Seed", new AccountFlagSeedOutcome(seed.Account, seed.Assets, seed.Channel)))
                : ValueTask.FromResult(new CommandEffect("Unhandled"));
    }
}
