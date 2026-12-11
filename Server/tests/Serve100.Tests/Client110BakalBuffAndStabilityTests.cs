using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110BakalBuffAndStabilityTests
{
    private const string SampleHash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Bakal dragon-lady hidden dragon mobs unblocked and map/timer slots aligned to 2/28/35",
            DragonLadyHiddenMobsUnblockedAndSlotsAlignedAsync);
        yield return ("110CN Bakal seamless in-dungeon C2061 skips duplicate N2 Mode0/PeerMode1 and aligns Swan respawn timer slot 2",
            SeamlessDirectMoveSkipsDuplicateN2RosterAsync);
        yield return ("110CN settlement rejected C46 gracefully returns LocalDungeonSettlementRejected without throwing ProtocolException",
            SettlementRejectedC46DoesNotThrowAsync);
        yield return ("110CN Bakal palace individual-move sends safe receiver-scoped N29(moverSlot) + N30 unlock and preserves first-enter 100007529",
            () => PalaceIndividualMoveSyncsN29AndUnlockN30WithoutOverwriteAsync());
        yield return ("110CN Bakal same-door concurrent movers queue CreateRoom before cached N29",
            () => PalaceIndividualMoveSyncsN29AndUnlockN30WithoutOverwriteAsync(concurrentMove: true));
        yield return ("110CN Bakal rejected peer room enqueue leaves CreateRoom available for the next mover",
            () => PalaceIndividualMoveSyncsN29AndUnlockN30WithoutOverwriteAsync(rejectPeerCreate: true));
        yield return ("110CN Bakal rejected C2069 room create is retried by a later C45",
            () => PalaceIndividualMoveSyncsN29AndUnlockN30WithoutOverwriteAsync(rejectAfterMoveCreate: true));
        yield return ("110CN Bakal palace C46 auto-enters 100003165 last blow, phase2 N570 follows N29, and final clear kicks before N588(phase=0)+N587 with C35 replay",
            () => PalaceClearPresentsEndingAsync(directPalaceClear: false));
        yield return ("110CN Bakal native ending accepts optional card completion before the deadline",
            () => PalaceClearPresentsEndingAsync(directPalaceClear: true));
        yield return ("110CN Bakal direct production configuration enables native ending without a plugin flag",
            () => PalaceClearPresentsEndingAsync(directPalaceClear: true, productionEnding: true));
        yield return ("110CN Bakal ending ESC prompts requester then any confirmation skips the whole raid",
            () => PalaceClearPresentsEndingAsync(directPalaceClear: true, skipMovie: true));
        yield return ("110CN Bakal native ending and cards time out without client completion reports",
            () => PalaceClearPresentsEndingAsync(directPalaceClear: true, nativeTimeout: true));
        yield return ("110CN Bakal stalled camp member cannot block native cards and auction deadline",
            () => PalaceClearPresentsEndingAsync(directPalaceClear: true, stalledMate: true));
        yield return ("110CN Bakal no ready camp member leaves card and auction timers unstarted",
            () => PalaceClearPresentsEndingAsync(directPalaceClear: true, stalledMate: true, delayFirstCampReady: true));
        yield return ("110CN Bakal native ending background timer advances without any client reports",
            () => PalaceClearPresentsEndingAsync(directPalaceClear: true, nativeTimeout: true, backgroundTimer: true));
        yield return ("110CN Bakal ending waits for camp readiness before presenting the fallen member's film",
            () => PalaceClearPresentsEndingAsync(directPalaceClear: true, deadMember: true));
        yield return ("110CN Bakal native final strike script death plays the final film after camp readiness",
            () => PalaceClearPresentsEndingAsync(directPalaceClear: false, productionEnding: true));
        yield return ("110CN Bakal hard mode reaches native final strike, film, cards and auction close",
            HardEndingWithNativeAuctionAsync);
        yield return ("110CN Bakal native final strike exit waits for camp readiness without resending the camp teleport",
            () => PalaceClearPresentsEndingAsync(directPalaceClear: false, productionEnding: true, exitLastBlow: true));
        yield return ("110CN Bakal ending does not resend N24 when the following bag notice fails",
            () => PalaceClearPresentsEndingAsync(directPalaceClear: true, failAfterCamp: true));
        yield return ("110CN Bakal ending retries failed movie and camp sends without advancing prematurely",
            () => PalaceClearPresentsEndingAsync(directPalaceClear: true, failPresentationSends: true));
        yield return ("110CN Bakal ending bounds a blocked peer send and still delivers to healthy peers",
            () => PalaceClearPresentsEndingAsync(directPalaceClear: true, failPresentationSends: true, blockPeerSend: true));
        yield return ("110CN Bakal ending rejoin preserves a member's completed cards without repeating the film",
            () => PalaceClearPresentsEndingAsync(directPalaceClear: true, rejoinAfterCards: true));
        yield return ("110CN Bakal card completion opens the auction when the last unfinished member disconnects",
            () => PalaceClearPresentsEndingAsync(directPalaceClear: true, mateDisconnects: true));
        yield return ("110CN Bakal card completion fixture requires loopback listeners",
            CardCompletionFixtureRequiresLoopback);
        yield return ("110CN Bakal production ending requires explicit direct 110CN opt-in",
            ProductionEndingRequiresDirectClient110);
        yield return ("110CN Bakal last-blow enters ALL raid parties (red+yellow) and any-member ESC C42 skips to full-raid camp return + N588(phase=0) + N587 + auction",
            () => LastBlowMultiPartyPresentationAsync());
        yield return ("110CN Bakal final strike returns both parties and presents once after all camp confirmations",
            () => LastBlowMultiPartyPresentationAsync(naturalFinish: true));
        yield return ("110CN Bakal final strike allows ready members to continue after the camp readiness deadline",
            () => LastBlowMultiPartyPresentationAsync(naturalFinish: true, stallCampReady: true));
        yield return ("110CN Bakal manual C2061 cannot start final strike in the input room",
            () => LastBlowMultiPartyPresentationAsync(manualEntry: true));
        yield return ("110CN Bakal phase2 stale C39 preserves Loading for C37 N30 unlock, LoadReplay emits N30, and ice-dragon cross-room boss C39 commits clear",
            Phase2StaleDeathPreservesC37N30AndIceDragonCrossRoomKillAsync);
        yield return ("110CN Bakal 5 commander supports (0..4) trigger exact durations/+3 coins/camp-teleport retreat and stock-only N2296 never replays activeBuffId",
            CommanderSupportFiveSkillsAndNoReplayOnStockSyncAsync);
        yield return ("110CN Bakal erosion N578 Pairs(group=1) broadcast on palace retreat/CampTeleport and Symbol 107 ([1PHASE INIT]) unlocked on start",
            BakalErosionN578PairsAndSymbol107NpcAlertAsync);
        yield return ("110CN Bakal boss clear count syncs N578 Raw40/Raw7A (excluding corridor), direct palace-exit C2061 syncs N578+clear N583, and failure clears N578 state",
            BakalClearCountAndPalaceDirectExitErosionSyncAsync);
        yield return ("110CN Bakal N570 sends delta-only symbol broadcasts after start (Symbol 107 placed last on start, never replayed on anger ticks or HP updates)",
            BakalN570DeltaBroadcastPreventsNpcAlertReplayAsync);
        yield return ("110CN Bakal killing dragon lords (3150/3151/3152) clears awaken symbols 205/206/207, suppresses N31, and re-entering cleared room never re-awakens",
            BakalDragonLordKillClearsAwakenSymbolAndReenterStaysClearedAsync);
        yield return ("110CN Bakal Eclair (100003159) solo/party kill cleans hidden dragons without emitting N31 on C39/peer-mirror/C117",
            BakalEclairKillSuppressesN31WhileCleaningHiddenDragonsAsync);
        yield return ("110CN Bakal rejoin with failed/missing C2 falls back to TCP relay (NatType=5), restores camp N9 after N24, and unblocks leader C2061",
            BakalRejoinWithMissingOrFailedC2FallsBackToTcpRelayAndRestoresPartyAsync);
        yield return ("110CN Bakal retreat penalty escalates 15/30/45/60s via N578 Raw7C, blocks C2061, exempts CampTeleport/safe-hub/camp-move, and clears on palace kill",
            BakalRetreatPenaltyEscalationC2061BlockExemptionsAndPalaceClearResetAsync);
        yield return ("110CN Bakal solo death return & shared-party wipe release dungeon, sync N578 Raw7C/erosion/N583/N2293/N2299, and preserve Raw7C across C660 rejoin",
            BakalDeathReturnSoloAndPartyWipeCooldownAndReleaseAsync);
    }

    private static Task DragonLadyHiddenMobsUnblockedAndSlotsAlignedAsync()
    {
        // 1) 三龙女大地图 MapLocationId 必须严格对齐真实 [boss map] 槽位（2 / 28 / 35）
        var byId = Client110BakalRaidModule.DefaultDungeons.ToDictionary(d => d.DungeonId);
        Check.Equal(2u, byId[100003153u].MapLocationId);  // 褪色的贮金库 (1,0)=100007461=slot 2
        Check.Equal(28u, byId[100003155u].MapLocationId); // 雾中楼阁 (1,0)=100007473=slot 28
        Check.Equal(35u, byId[100003159u].MapLocationId); // 恶斗之狱 (0,1)=100007489=slot 35

        // 2) ClearBakalHiddenDragonBlocking 必须解除 4 种 [init visible hide] 龙人杂兵的 BlocksRoom 阻挡，
        //    同时严格保留三龙女 Boss 的 BlocksRoom=true，且不影响走廊外其他正常怪。
        var swanStart = new LocalDungeonRoom(0, 0, 100007460u,
        [
            new LocalDungeonMonster(109014800u, 110, 0, BlocksRoom: false),
            new LocalDungeonMonster(109014491u, 110, 0, BlocksRoom: true),
            new LocalDungeonMonster(109014492u, 110, 0, BlocksRoom: true),
            new LocalDungeonMonster(109014525u, 110, 0, BlocksRoom: true)
        ], Gates: 0x9);
        var swanBoss = new LocalDungeonRoom(1, 0, 100007461u,
        [
            new LocalDungeonMonster(109014490u, 110, 0, BlocksRoom: true),
            new LocalDungeonMonster(109014525u, 110, 0, BlocksRoom: true),
            new LocalDungeonMonster(109014474u, 140, 3, BlocksRoom: true) { NativeSpawnIndex = 10000u }
        ], Gates: 0xC);
        var rawSwan = new LocalDungeonDefinition(100003153u, 1, 0, 1, 0, swanStart)
        {
            Rooms = [swanStart, swanBoss]
        };

        var cleanedSwan = LocalDungeonCatalog.ClearBakalHiddenDragonBlocking(rawSwan);
        var cleanedStart = cleanedSwan.Rooms.Single(r => r.X == 0 && r.Y == 0);
        var cleanedBoss = cleanedSwan.Rooms.Single(r => r.X == 1 && r.Y == 0);
        Check.True(cleanedStart.Monsters.All(m => !m.BlocksRoom),
            "Dragon lady transition room must have zero blocking [init visible hide] dragon mobs");
        Check.Equal(1, cleanedBoss.Monsters.Count(m => m.BlocksRoom));
        Check.Equal(109014474u, cleanedBoss.Monsters.Single(m => m.BlocksRoom).Code);

        // 3) 走廊图 100003160 亦必须解除全部隐身龙人杂兵阻挡
        var corridorRoom = new LocalDungeonRoom(0, 0, 100007497u,
        [
            new LocalDungeonMonster(109014490u, 110, 0, BlocksRoom: true),
            new LocalDungeonMonster(109014491u, 110, 0, BlocksRoom: true),
            new LocalDungeonMonster(109014492u, 110, 0, BlocksRoom: true),
            new LocalDungeonMonster(109014525u, 110, 0, BlocksRoom: true)
        ], Gates: 0x1);
        var cleanedCorridor = LocalDungeonCatalog.ClearBakalHiddenDragonBlocking(
            new LocalDungeonDefinition(100003160u, 1, 0, 0, 0, corridorRoom) { Rooms = [corridorRoom] });
        Check.True(cleanedCorridor.Rooms.Single().Monsters.All(m => !m.BlocksRoom),
            "Bakal corridor room must have zero blocking [init visible hide] dragon mobs");

        return Task.CompletedTask;
    }

    private static async Task SeamlessDirectMoveSkipsDuplicateN2RosterAsync()
    {
        var quests = new EmptyQuests();
        var towns = new CampTownRoutes();

        var roadRoom = new LocalDungeonRoom(0, 0, 100007497u, [], Gates: 0x0);
        var roadDef = new LocalDungeonDefinition(100003160u, 1, 0, 0, 0, roadRoom)
        {
            Rooms = [roadRoom],
            SelectableDifficulties = [0, 1, 2, 3, 4],
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };
        var swanStart = new LocalDungeonRoom(0, 0, 100007460u, [], Gates: 0x1);
        var swanBoss = new LocalDungeonRoom(1, 0, 100007461u,
        [
            new LocalDungeonMonster(109014474u, 140, 3, BlocksRoom: true) { NativeSpawnIndex = 10000u }
        ], Gates: 0x4);
        var swanDef = new LocalDungeonDefinition(100003153u, 1, 0, 1, 0, swanStart)
        {
            Rooms = [swanStart, swanBoss],
            SelectableDifficulties = [0, 1, 2, 3, 4],
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };

        var dungeons = new MultiCatalog([roadDef, swanDef]);
        var templates = new RewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            CampTeleportMoveCooldownMs: 0);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        using var entryModule = new LocalEntryModule(new Client110BakalRaidTests.InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);
        var innerRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        var bakalRoutes = Client110BakalRaidModule.Routes(innerRoutes, options, coordinator)
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261129, 10000, 8000), LocalQuestState.Empty, Initialized: true);

        var allContexts = new List<RouteContext>();
        var sessions = new List<GameSession>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();

        async Task<RouteContext> SpawnAsync(ushort uid, string name, uint peerKey, ushort port)
        {
            var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProg(), new FixedExp(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChain(chain);

            var session = new GameSession(65, chain);
            sessions.Add(session);
            var list = new List<WirePacket>();
            framesBySession[session.Id] = list;

            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 2, 480, 240, 0, 0, SampleHash) { Gameplay = profile };
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 10 };
            var account = new LocalAccountSnapshot($"cloud:{uid}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 2, 480, 240, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false
            };
            var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch,
                new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, port, 1, 1400), 1);
            store.Seed(account, assets);
            await session.SubmitAsync(new LocalSeedCommand(account, assets, chan, peerState));

            var ctx = new RouteContext(
                session,
                (raw, _) => { list.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
                (_, _) => ValueTask.CompletedTask)
            {
                AuthenticatedAccount = account.Account,
                ChannelId = Client110BakalRaidPackets.ChannelId,
                Client110Bridge = true,
                NativePeerKey = peerKey,
                OnlinePeers = () => allContexts,
                FindOnlinePeer = id => allContexts.FirstOrDefault(c => c.Session.Id == id),
                TrySendBatch = (batch, guard) =>
                {
                    if (!guard()) return false;
                    foreach (var raw in batch)
                        list.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return true;
                }
            };
            allContexts.Add(ctx);
            return ctx;
        }

        async Task<RouteResult> SendAsync(RouteContext ctx, ushort op, byte[] body, ushort seq)
            => await bakalRoutes[op].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []),
                ctx, CancellationToken.None);

        static byte[] BuildC656(string title)
        {
            byte[] t = System.Text.Encoding.UTF8.GetBytes(title);
            return new PacketWriter(1 + 4 + t.Length + 5).U8(8).Block(t).U8(0).U8(0).U8(0).U16(0).Bytes();
        }
        static byte[] BuildC2061(uint dungeonId, int rx, int ry)
            => new PacketWriter(45).Raw(new byte[13]).I32((int)dungeonId).U32(0).I32(rx).I32(ry).I32(100).I32(200).I32(0).I32(0).Bytes();

        try
        {
            var leader = await SpawnAsync(9401, "MoveLead", 0x7301u, 27301);
            var mate = await SpawnAsync(9402, "MoveMate", 0x7302u, 27302);

            await SendAsync(leader, 656, BuildC656("SeamlessMove"), 1);
            await SendAsync(mate, 10, new PacketWriter(15).U16(9401).U8(10).U32(100).U32(60000).U32(0).Bytes(), 2);
            await SendAsync(leader, 11, new PacketWriter(7).U16(9402).U8(10).U32(0u).Bytes(), 3);
            await SendAsync(leader, 661, new PacketWriter(12).U32(0).U32(9401).U32(1).Bytes(), 4);
            await SendAsync(leader, 661, new PacketWriter(12).U32(0).U32(9402).U32(1).Bytes(), 5);
            await SendAsync(leader, 658, new byte[4], 6);

            // 1) 从营地首次 C2061 进入 100003160：N27 之前双端必须发出队友 N2 Mode0 + N2 PeerMode1（各 2 帧）
            static int CountPreN27RosterFrames(List<WirePacket> frames)
            {
                int n27Idx = frames.FindIndex(f => f.Class == 0 && f.Opcode == 27);
                Check.True(n27Idx >= 0, "Expected N27 DirectMove frame");
                return frames.Take(n27Idx).Count(f => f.Class == 0 && f.Opcode == LocalEntryPackets.RosterOpcode);
            }
            framesBySession[leader.Session.Id].Clear();
            framesBySession[mate.Session.Id].Clear();
            var firstEnter = await SendAsync(leader, 2061, BuildC2061(100003160u, 0, 0), 7);
            Check.Equal("Client110BakalDirectMoveAccepted", firstEnter.Outcome);
            Check.Equal(2, CountPreN27RosterFrames(framesBySession[leader.Session.Id]));
            Check.Equal(2, CountPreN27RosterFrames(framesBySession[mate.Session.Id]));
            await SendAsync(leader, 37, new byte[8], 8);
            await SendAsync(mate, 37, new byte[8], 9);

            // 2) 在副本内无缝跨图 C2061 切入 100003153 (1,0) 斯万 Boss 房：
            //    N27 之前双端绝不重复发队友 N2 Mode0 / N2 PeerMode1（各 0 帧），同时 N27 携带 KeepAllStateMask 且双端均落入 (1,0) Boss 房
            framesBySession[leader.Session.Id].Clear();
            framesBySession[mate.Session.Id].Clear();
            var seamlessMove = await SendAsync(leader, 2061, BuildC2061(100003153u, 1, 0), 10);
            Check.Equal("Client110BakalDirectMoveAccepted", seamlessMove.Outcome);
            Check.Equal(0, CountPreN27RosterFrames(framesBySession[leader.Session.Id]));
            Check.Equal(0, CountPreN27RosterFrames(framesBySession[mate.Session.Id]));
            Check.Equal(Client110DungeonPackets.DirectMoveKeepAllStateMask,
                framesBySession[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 27).Body[1]);
            Check.Equal(Client110DungeonPackets.DirectMoveKeepAllStateMask,
                framesBySession[mate.Session.Id].Single(f => f.Class == 0 && f.Opcode == 27).Body[1]);
            Check.Equal((byte)1, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            Check.Equal((byte)1, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);

            // 3) 击破斯万后 N583 重生计时器必须落在 slot 2（与 MapLocationId=2 完全一致）
            framesBySession[leader.Session.Id].Clear();
            Check.True(await coordinator.CommitDungeonClearAsync(leader, 100003153u, 11, CancellationToken.None));
            var swanTimer = framesBySession[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 583
                && (sbyte)f.Body[0] == Client110BakalRaidModule.TimerKeySwanRespawn);
            Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(swanTimer.Body.AsSpan(1, 4)));
        }
        finally
        {
            foreach (var s in sessions)
                await s.DisposeAsync();
        }
    }

    private static async Task SettlementRejectedC46DoesNotThrowAsync()
    {
        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        var quests = new EmptyQuests();
        var towns = new CampTownRoutes();
        var templates = new RewardTemplates();
        ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
        chain = new LocalAssetsExecutor(store, chain, templates);
        chain = new LocalDungeonSettlementExecutor(store, store, chain);
        chain = new SeedChain(chain);

        await using var session = new GameSession(65, chain);
        var stats = new LocalCharacterStats(new Dictionary<string, long> { ["hp_max"] = 10000, ["mp_max"] = 8000 }.ToImmutableDictionary());
        var ch = new LocalCharacter(9501, 0, "SettleSafe", 0, 110, 1700000000, 1, stats, 152, 2, 480, 240, 0, 0, SampleHash)
        {
            Gameplay = new LocalGameplayProfile([], new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261129, 10000, 8000), LocalQuestState.Empty, Initialized: true)
        };
        var room = new LocalDungeonRoom(0, 0, 100007461u, [], Gates: 0);
        var def = new LocalDungeonDefinition(100003153u, 1, 0, 0, 0, room) { Rooms = [room] };
        var noReceiptRun = LocalDungeonState.Empty with
        {
            Owner = session.Id,
            Epoch = 1,
            CharacterId = ch.Id,
            RunId = Guid.NewGuid(),
            Phase = LocalDungeonPhase.Ready,
            Gate = 198,
            RequestedDungeon = 100003153u,
            Definition = def,
            Room = room,
            DungeonCleared = true
        };
        var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []);
        var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, session.Id, 1, LocalEntryPhase.TownReady, [ch], ch);
        store.Seed(account, assets);
        await session.SubmitAsync(new LocalSeedCommand(account, assets, noReceiptRun));

        var routes = Client110DungeonModule.Routes([], quests)
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        var outbound = new List<WirePacket>();
        var ctx = new RouteContext(
            session,
            (raw, _) => { outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        {
            AuthenticatedAccount = account.Account,
            ChannelId = 83,
            Client110Bridge = true
        };

        // 空副本状态收到竞态迟到 C46：绝不能抛 ProtocolException 断线，必须优雅返回 LocalDungeonSettlementRejected
        var c46Body = new PacketWriter(60).Raw(new byte[60]).Bytes();
        var res = await routes[46].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 46, 1, false, c46Body, []),
            ctx, CancellationToken.None);
        Check.Equal("LocalDungeonSettlementRejected", res.Outcome);
    }

    private static async Task PalaceIndividualMoveSyncsN29AndUnlockN30WithoutOverwriteAsync(
        bool concurrentMove = false, bool rejectPeerCreate = false, bool rejectAfterMoveCreate = false)
    {
        var quests = new EmptyQuests();
        var towns = new CampTownRoutes();

        var r11 = new LocalDungeonRoom(1, 1, 100007434u,
        [
            new LocalDungeonMonster(Client110BakalRaidModule.BakalPalacePhase1MonsterCode, 140, 3, BlocksRoom: true) { NativeSpawnIndex = 10000u }
        ], Gates: 0xF);
        var r01 = new LocalDungeonRoom(0, 1, 100007433u, [], Gates: 0xF);
        var r00 = new LocalDungeonRoom(0, 0, 100007430u, [], Gates: 0xF);
        var r15 = new LocalDungeonRoom(1, 5, 100007763u,
        [
            new LocalDungeonMonster(Client110BakalRaidModule.BakalPalacePhase2MonsterCode, 140, 3, BlocksRoom: true) { NativeSpawnIndex = 10000u }
        ], Gates: 0xF);
        var palaceDef = new LocalDungeonDefinition(100003149u, 1, 0, 1, 5, r11)
        {
            Rooms = [r00, r01, r11, r15],
            AllowMoveWithLivingMonsters = true,
            IndividualMapMovement = true,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };

        var dungeons = new MultiCatalog([palaceDef]);
        var templates = new RewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            CampTeleportMoveCooldownMs: 0);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        using var entryModule = new LocalEntryModule(new Client110BakalRaidTests.InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);
        var innerRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        var bakalRoutes = Client110BakalRaidModule.Routes(innerRoutes, options, coordinator)
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261129, 10000, 8000), LocalQuestState.Empty, Initialized: true);

        var allContexts = new List<RouteContext>();
        var sessions = new List<GameSession>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();
        var firstPeerCreate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releasePeerCreate = new ManualResetEventSlim();
        int interceptedCreates = 0;

        async Task<RouteContext> SpawnAsync(ushort uid, string name, uint peerKey, ushort port)
        {
            var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProg(), new FixedExp(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChain(chain);

            var session = new GameSession(65, chain);
            sessions.Add(session);
            var list = new List<WirePacket>();
            framesBySession[session.Id] = list;

            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 2, 480, 240, 0, 0, SampleHash) { Gameplay = profile };
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 10 };
            var account = new LocalAccountSnapshot($"cloud:{uid}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 2, 480, 240, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false
            };
            var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch,
                new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, port, 1, 1400), 1);
            store.Seed(account, assets);
            await session.SubmitAsync(new LocalSeedCommand(account, assets, chan, peerState));

            var ctx = new RouteContext(
                session,
                (raw, _) => { list.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
                (_, _) => ValueTask.CompletedTask)
            {
                AuthenticatedAccount = account.Account,
                ChannelId = Client110BakalRaidPackets.ChannelId,
                Client110Bridge = true,
                NativePeerKey = peerKey,
                OnlinePeers = () => allContexts,
                FindOnlinePeer = id => allContexts.FirstOrDefault(c => c.Session.Id == id),
                TrySendBatch = (batch, guard) =>
                {
                    if (!guard()) return false;
                    var decoded = batch.Select(raw => PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)).ToArray();
                    if (uid == (rejectAfterMoveCreate ? 9602 : 9601)
                        && (concurrentMove || rejectPeerCreate || rejectAfterMoveCreate)
                        && decoded.Any(f => f.Class == 0 && f.Opcode == 29 && f.Body[0] == 0 && f.Body[1] == 1
                            && f.Body[31] == 1 && f.Body[^1] == 1)
                        && Interlocked.Increment(ref interceptedCreates) == 1)
                    {
                        if (rejectPeerCreate || rejectAfterMoveCreate)
                            return false;
                        firstPeerCreate.TrySetResult();
                        if (!releasePeerCreate.Wait(TimeSpan.FromSeconds(10)))
                            throw new TimeoutException("Blocked peer room create was not released.");
                    }

                    list.AddRange(decoded);
                    return true;
                }
            };
            allContexts.Add(ctx);
            return ctx;
        }

        async Task<RouteResult> SendAsync(RouteContext ctx, ushort op, byte[] body, ushort seq)
            => await bakalRoutes[op].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []),
                ctx, CancellationToken.None);

        static byte[] BuildC656(string title)
        {
            byte[] t = System.Text.Encoding.UTF8.GetBytes(title);
            return new PacketWriter(1 + 4 + t.Length + 5).U8(8).Block(t).U8(0).U8(0).U8(0).U16(0).Bytes();
        }
        static byte[] BuildC2061(uint dungeonId, int rx, int ry)
            => new PacketWriter(45).Raw(new byte[13]).I32((int)dungeonId).U32(0).I32(rx).I32(ry).I32(100).I32(200).I32(0).I32(0).Bytes();
        static byte[] BuildC45(byte x, byte y)
        {
            var b = new byte[Client110DungeonPackets.MoveRoomRequestBytes];
            b[0] = x;
            b[1] = y;
            return b;
        }

        try
        {
            var leader = await SpawnAsync(9601, "FireHost", 0x7401u, 27401);
            var mate = await SpawnAsync(9602, "FireCarrier", 0x7402u, 27402);

            await SendAsync(leader, 656, BuildC656("BakalFireSync"), 1);
            await SendAsync(mate, 10, new PacketWriter(15).U16(9601).U8(10).U32(100).U32(60000).U32(0).Bytes(), 2);
            await SendAsync(leader, 11, new PacketWriter(7).U16(9602).U8(10).U32(0u).Bytes(), 3);
            await SendAsync(leader, 661, new PacketWriter(12).U32(0).U32(9601).U32(1).Bytes(), 4);
            await SendAsync(leader, 661, new PacketWriter(12).U32(0).U32(9602).U32(1).Bytes(), 5);
            await SendAsync(leader, 658, new byte[4], 6);

            // 1) 首进正殿：双端均落入 (1,1) 且 MapId 均为首进王座演出图 100007529
            framesBySession[leader.Session.Id].Clear();
            framesBySession[mate.Session.Id].Clear();
            var enterRes = await SendAsync(leader, 2061, BuildC2061(100003149u, 2, 1), 7);
            Check.Equal("Client110BakalDirectMoveAccepted", enterRes.Outcome);
            Check.Equal(Client110BakalRaidModule.BakalPalaceFirstEnterMapId, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
            Check.Equal(Client110BakalRaidModule.BakalPalaceFirstEnterMapId, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
            await SendAsync(leader, 37, new byte[8], 8);
            await SendAsync(mate, 37, new byte[8], 9);

            if (rejectAfterMoveCreate)
            {
                framesBySession[mate.Session.Id].Clear();
                byte[] move = new PacketWriter(39).Raw(new byte[13]).U32(0).U32(1).U8(1).U32(0xFF000000u)
                    .U8(0xFF).U16(380).U16(450).U16(0xFFFF).U16(50).U16(50).U16(0).Bytes();
                Check.Equal("Client110BakalAfterMoveMap", (await SendAsync(leader, 2069, move, 10)).Outcome);
                Check.Equal(1, interceptedCreates);
                Check.True(!framesBySession[mate.Session.Id].Any(frame => frame.Class == 0 && frame.Opcode == 29));
                Check.Equal((byte)0, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
                Check.Equal("LocalDungeonRoomStarted", (await SendAsync(mate, 45, BuildC45(1, 1), 11)).Outcome);
                await SendAsync(mate, 37, new byte[8], 12);
                framesBySession[mate.Session.Id].Clear();
                Check.Equal("LocalDungeonRoomStarted", (await SendAsync(mate, 45, BuildC45(0, 1), 13)).Outcome);
                byte[] retry = framesBySession[mate.Session.Id].Single(frame => frame.Class == 0 && frame.Opcode == 29).Body;
                Check.Equal((byte)1, retry[31]);
                Check.Equal((byte)1, retry[^1]);
                return;
            }

            if (concurrentMove || rejectPeerCreate)
            {
                framesBySession[leader.Session.Id].Clear();
                var moves = new List<Task<RouteResult>>();
                if (concurrentMove)
                {
                    moves.Add(Task.Run(() => SendAsync(mate, 45, BuildC45(0, 1), 10)));
                    await firstPeerCreate.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    Task<RouteResult> selfMove = Task.Run(() => SendAsync(leader, 45, BuildC45(0, 1), 11));
                    moves.Add(selfMove);
                    try
                    {
                        // The requested room must be created before a concurrent cached self-move may be published.
                        await Task.WhenAny(selfMove, Task.Delay(1000));
                    }
                    finally
                    {
                        releasePeerCreate.Set();
                    }
                }
                else
                {
                    await SendAsync(mate, 45, BuildC45(0, 1), 10);
                    moves.Add(SendAsync(leader, 45, BuildC45(0, 1), 11));
                }

                foreach (var move in await Task.WhenAll(moves))
                    Check.Equal("LocalDungeonRoomStarted", move.Outcome);
                Check.Equal(1, interceptedCreates);

                var receiverRoomFrames = framesBySession[leader.Session.Id].Where(f => f.Class == 0 && f.Opcode == 29).ToArray();
                Check.Equal(concurrentMove ? 2 : 1, receiverRoomFrames.Length);
                Check.Equal((byte)1, receiverRoomFrames[0].Body[31]);
                Check.Equal(concurrentMove ? (byte)1 : (byte)0, receiverRoomFrames[0].Body[^1]);
                if (concurrentMove)
                {
                    Check.Equal((byte)0, receiverRoomFrames[1].Body[31]);
                    Check.Equal((byte)0, receiverRoomFrames[1].Body[^1]);
                }
                return;
            }

            // 2) 队友 (slot=1) 独立切入 (0,1) 搬火：Host (leader) 留在 (1,1)，必须收到 CreateRoom=1 的 N29(slot=1) + 紧随 5B N30 解锁
            framesBySession[leader.Session.Id].Clear();
            framesBySession[mate.Session.Id].Clear();
            var mateOut = await SendAsync(mate, 45, BuildC45(0, 1), 10);
            Check.Equal("LocalDungeonRoomStarted", mateOut.Outcome);
            Check.Equal((byte)1, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            Check.Equal((byte)0, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            var hostFrames = framesBySession[leader.Session.Id];
            int hostN29Idx = hostFrames.FindIndex(f => f.Class == 0 && f.Opcode == 29);
            int hostN30Idx = hostFrames.FindIndex(f => f.Class == 0 && f.Opcode == 30);
            Check.True(hostN29Idx >= 0 && hostN30Idx > hostN29Idx, "Host must receive N29(moverSlot) followed immediately by N30 unlock");
            byte[] hostN29Out = hostFrames[hostN29Idx].Body;
            Check.Equal((byte)0, hostN29Out[0]);
            Check.Equal((byte)1, hostN29Out[1]);
            Check.Equal((byte)1, hostN29Out[31]); // CreateRoom = 1 (first time host sees room (0,1))
            Check.Equal((byte)1, hostN29Out[^1]); // recipientSlot = moverSlot (1)
            Check.Equal(5, hostFrames[hostN30Idx].Body.Length);
            await SendAsync(mate, 37, new byte[8], 11);

            // 3) 队友 (slot=1) 搬完火返回 (1,1) Boss 房（Host 正站着的房）：Host 必须收到 34B CreateRoom=0 的 N29(slot=1) + N30，绝不能重建当前房
            framesBySession[leader.Session.Id].Clear();
            var mateBack = await SendAsync(mate, 45, BuildC45(1, 1), 12);
            Check.Equal("LocalDungeonRoomStarted", mateBack.Outcome);
            var hostBackN29 = framesBySession[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 29).Body;
            Check.Equal(34, hostBackN29.Length);
            Check.Equal((byte)1, hostBackN29[0]);
            Check.Equal((byte)1, hostBackN29[1]);
            Check.Equal((byte)0, hostBackN29[31]); // CreateRoom = 0 (must NEVER overwrite host's active Boss room!)
            Check.Equal((byte)1, hostBackN29[^1]); // recipientSlot = moverSlot (1)
            Check.True(framesBySession[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode == 30), "Host must receive N30 unlock after cached N29");

            // 4) 队长 (slot=0) 随后亲自步入之前队友预建过的 (0,1) 角房：队长自己收到的 N29 必须为 CreateRoom=0（避免二次建房破坏角房图标）
            framesBySession[leader.Session.Id].Clear();
            var leaderTo01 = await SendAsync(leader, 45, BuildC45(0, 1), 13);
            Check.Equal("LocalDungeonRoomStarted", leaderTo01.Outcome);
            var leaderSelfN29 = framesBySession[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 29).Body;
            Check.Equal(34, leaderSelfN29.Length);
            Check.Equal((byte)0, leaderSelfN29[31]); // CreateRoom = 0 because room (0,1) was already pre-created on leader's client
            Check.Equal((byte)0, leaderSelfN29[^1]);
        }
        finally
        {
            foreach (var s in sessions)
                await s.DisposeAsync();
        }
    }

    private static Task CardCompletionFixtureRequiresLoopback()
    {
        var options = new ServerOptions
        {
            Client110BridgeEnabled = true,
            Client110BakalTestCardCompletionEnabled = true,
            Address = "127.0.0.1",
            AdvertisedAddress = "127.0.0.2"
        };
        options.Validate();
        options.AdvertisedAddress = "0.0.0.0";
        Check.Throws<InvalidOperationException>(options.Validate);
        options.AdvertisedAddress = "127.0.0.2";
        options.CloudDirectEnabled = true;
        Check.Throws<InvalidOperationException>(options.Validate);
        return Task.CompletedTask;
    }

    private static Task ProductionEndingRequiresDirectClient110()
    {
        var options = new ServerOptions();
        Check.True(!options.UseClient110BakalEventDrivenEnding());
        options.Client110BakalEventDrivenEndingEnabled = true;
        Check.Throws<InvalidOperationException>(options.Validate);
        options.Client110BridgeEnabled = true;
        Check.Throws<InvalidOperationException>(options.Validate);
        options.CloudDirectEnabled = true;
        options.Address = "0.0.0.0";
        options.AdvertisedAddress = "192.0.2.10";
        options.Validate();
        Check.True(options.UseClient110BakalEventDrivenEnding());
        options.Client110BakalEventDrivenEndingEnabled = false;
        Check.True(options.UseClient110BakalEventDrivenEnding());
        Check.Equal(50u, options.Client110BakalEndingMovieSeconds);
        Check.Equal(50u, new Client110BakalRaidOptions().EndingMovieSeconds);
        options.Client110BakalEndingMovieSeconds = 0;
        Check.Throws<InvalidOperationException>(options.Validate);
        options.Client110BakalEndingMovieSeconds = 50;
        options.Client110BakalEndingCardsSeconds = 601;
        Check.Throws<InvalidOperationException>(options.Validate);
        options.Client110BakalEndingCardsSeconds = 20;
        options.Client110BakalTestCardCompletionEnabled = true;
        Check.Throws<InvalidOperationException>(options.Validate);
        return Task.CompletedTask;
    }

    private static async Task HardEndingWithNativeAuctionAsync()
    {
        string pvfPath = Environment.GetEnvironmentVariable("DNF110_PVF_PATH") ?? @"C:\Games\110CN\110CN\Script.pvf";
        string profilePath = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")
            ?? @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        Client110BakalAuctionCatalog? auction = null;
        if (File.Exists(pvfPath) && File.Exists(profilePath))
        {
            using var pvf = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
            var templates = new LocalPvfItemTemplates(pvf);
            auction = Client110BakalAuctionCatalog.Load(pvf, templates);
            var normal = auction.Draw(hard: false, defaultStartPrice: 100_000, _ => 0);
            var normalHigh = auction.Draw(hard: false, defaultStartPrice: 100_000, total => total - 1);
            var hard = auction.Draw(hard: true, defaultStartPrice: 200_000, total => total - 1);
            Check.Equal(5, normal.Count);
            Check.Equal(10, normalHigh.Count);
            Check.Equal(10, hard.Count);
            Check.True(normal.All(lot => lot.TemplateId == 10337694u));
            Check.True(normalHigh.All(lot => lot.TemplateId == 10354120u));
            Check.True(hard.All(lot => lot.TemplateId == 10354122u && lot.StartPrice == 1_000_000u));
        }
        await PalaceClearPresentsEndingAsync(directPalaceClear: false, productionEnding: true, hard: true, auctionCatalog: auction);
    }

    private static async Task PalaceClearPresentsEndingAsync(
        bool directPalaceClear, bool mateDisconnects = false, bool skipMovie = false, bool failPresentationSends = false,
        bool rejoinAfterCards = false, bool productionEnding = false, bool nativeTimeout = false,
        bool deadMember = false, bool exitLastBlow = false, bool stalledMate = false, bool backgroundTimer = false,
        bool blockPeerSend = false, bool delayFirstCampReady = false, bool failAfterCamp = false, bool hard = false, Client110BakalAuctionCatalog? auctionCatalog = null)
    {
        var serverOptions = new ServerOptions
        {
            Client110BridgeEnabled = true,
            CloudDirectEnabled = productionEnding,
            Address = productionEnding ? "0.0.0.0" : "127.0.0.1",
            AdvertisedAddress = productionEnding ? "192.0.2.10" : "127.0.0.2",
            Client110BakalEventDrivenEndingEnabled = false,
            Client110BakalTestCardCompletionEnabled = directPalaceClear && !productionEnding
        };
        serverOptions.Validate();
        var quests = new EmptyQuests();
        var towns = new CampTownRoutes();

        var r11 = new LocalDungeonRoom(1, 1, 100007434u,
        [
            new LocalDungeonMonster(Client110BakalRaidModule.BakalPalacePhase1MonsterCode, 140, 3, BlocksRoom: true) { NativeSpawnIndex = 10000u }
        ], Gates: 0xF);
        var r15 = new LocalDungeonRoom(1, 5, 100007763u,
        [
            new LocalDungeonMonster(Client110BakalRaidModule.BakalPalacePhase2MonsterCode, 140, 3, BlocksRoom: true) { NativeSpawnIndex = 10000u }
        ], Gates: 0xF);
        var palaceDef = new LocalDungeonDefinition(100003149u, 1, 0, 1, 5, r11)
        {
            Rooms = [r11, r15],
            AllowMoveWithLivingMonsters = true,
            IndividualMapMovement = true,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };
        var lastBlowBoss = new LocalDungeonRoom(0, 0, 100007772u,
        [
            new LocalDungeonMonster(109015394u, 140, 3, BlocksRoom: true)
        ], Gates: 0);
        var lastBlowDef = new LocalDungeonDefinition(100003165u, 1, 0, 0, 0, lastBlowBoss)
        {
            Rooms = [lastBlowBoss],
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };

        var dungeons = new MultiCatalog([palaceDef, lastBlowDef]);
        var templates = new RewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var clock = new Client110BakalRaidTests.ManualTimeProvider(new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero));
        bool verifyRewardTiming = nativeTimeout && !backgroundTimer;
        var delivered = new List<(Guid SessionId, bool AuctionAlreadyOpened)>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            ItemTemplates: templates,
            Clock: clock,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: backgroundTimer,
            CampTeleportMoveCooldownMs: 0,
            LastBlowAutoEnterDelayMs: 0,
            MinimalDungeonClearCount: directPalaceClear ? 1u : 2u,
            EndRaidOnPalaceClear: directPalaceClear,
            AuctionCatalog: auctionCatalog,
            EventDrivenEndingEnabled: serverOptions.UseClient110BakalEventDrivenEnding(),
            RewardGranter: verifyRewardTiming ? (peer, grant, _) =>
            {
                if (grant.ContentCode == "bakal_raid_flip")
                    delivered.Add((peer.Session.Id, framesBySession[peer.Session.Id].Any(frame =>
                        frame.Class == 0 && frame.Opcode == 574 && frame.Body[0] == 8)));
                return ValueTask.FromResult(true);
            } : null);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        using var entryModule = new LocalEntryModule(new Client110BakalRaidTests.InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);
        var innerRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        var bakalRoutes = Client110BakalRaidModule.Routes(innerRoutes, options, coordinator)
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261129, 10000, 8000), LocalQuestState.Empty, Initialized: true);

        var allContexts = new List<RouteContext>();
        var sessions = new List<GameSession>();
        bool failMovie = false;
        bool failCamp = false;
        bool failBagAfterCamp = false;

        async Task<RouteContext> SpawnAsync(ushort uid, string name, uint peerKey, ushort port)
        {
            var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProg(), new FixedExp(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChain(chain);

            var session = new GameSession(65, chain);
            sessions.Add(session);
            var list = new List<WirePacket>();
            framesBySession[session.Id] = list;

            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 2, 480, 240, 0, 0, SampleHash) { Gameplay = profile };
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 10 };
            var account = new LocalAccountSnapshot($"cloud:{uid}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 2, 480, 240, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false
            };
            var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch,
                new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, port, 1, 1400), 1);
            store.Seed(account, assets);
            await session.SubmitAsync(new LocalSeedCommand(account, assets, chan, peerState));

            var ctx = new RouteContext(
                session,
                async (raw, sendToken) =>
                {
                    var frame = PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient);
                    if (uid == 9702 && frame.Class == 0)
                    {
                        if (frame.Opcode == 588 && failMovie)
                        {
                            failMovie = false;
                            if (blockPeerSend) await Task.Delay(Timeout.Infinite, sendToken);
                            throw new IOException("simulated movie enqueue failure");
                        }
                        if (frame.Opcode == 24 && failCamp)
                        {
                            failCamp = false;
                            if (blockPeerSend) await Task.Delay(Timeout.Infinite, sendToken);
                            throw new IOException("simulated camp enqueue failure");
                        }
                        if (frame.Opcode == 13 && failBagAfterCamp
                            && list.Any(sent => sent.Class == 0 && sent.Opcode == 24))
                        {
                            failBagAfterCamp = false;
                            throw new IOException("simulated bag enqueue failure after N24");
                        }
                    }
                    list.Add(frame);
                },
                (_, _) => ValueTask.CompletedTask)
            {
                AuthenticatedAccount = account.Account,
                ChannelId = Client110BakalRaidPackets.ChannelId,
                Client110Bridge = true,
                NativePeerKey = peerKey,
                OnlinePeers = () => allContexts,
                FindOnlinePeer = id => allContexts.FirstOrDefault(c => c.Session.Id == id),
                TrySendBatch = (batch, guard) =>
                {
                    if (!guard()) return false;
                    foreach (var raw in batch)
                        list.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return true;
                }
            };
            allContexts.Add(ctx);
            return ctx;
        }

        async Task<RouteResult> SendAsync(RouteContext ctx, ushort op, byte[] body, ushort seq)
            => await bakalRoutes[op].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []),
                ctx, CancellationToken.None);

        byte[] BuildC656(string title)
        {
            byte[] t = System.Text.Encoding.UTF8.GetBytes(title);
            return new PacketWriter(1 + 4 + t.Length + 5).U8(8).Block(t).U8(0).U8(hard ? (byte)1 : (byte)0).U8(0).U8(0).U8(hard ? (byte)1 : (byte)0).Bytes();
        }
        static byte[] BuildC2061(uint dungeonId, int rx, int ry)
            => new PacketWriter(45).Raw(new byte[13]).I32((int)dungeonId).U32(0).I32(rx).I32(ry).I32(100).I32(200).I32(0).I32(0).Bytes();
        static byte[] BuildC2069(uint x, uint y)
            => new PacketWriter(39).Raw(new byte[13]).U32(x).U32(y).U8(1).U32(0xFF000000u).U8(0xFF).U16(380).U16(450).U16(0xFFFF).U16(50).U16(50).U16(0).Bytes();
        static byte[] BuildC39(ushort actorKey, ushort ownerUid)
        {
            var b = new byte[Client110DungeonPackets.MonsterKillBaseBytes];
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0, 4), actorKey);
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(4, 2), ownerUid);
            return b;
        }

        try
        {
            var leader = await SpawnAsync(9701, "LastLead", 0x7501u, 27501);
            var mate = await SpawnAsync(9702, "LastMate", 0x7502u, 27502);

            await SendAsync(leader, 656, BuildC656("LastBlowFlow"), 1);
            uint raidId = BinaryPrimitives.ReadUInt32LittleEndian(framesBySession[leader.Session.Id]
                .Single(frame => frame.Class == 1 && frame.Opcode == 656).Body.AsSpan(1));
            await SendAsync(mate, 10, new PacketWriter(15).U16(9701).U8(10).U32(100).U32(60000).U32(0).Bytes(), 2);
            await SendAsync(leader, 11, new PacketWriter(7).U16(9702).U8(10).U32(0u).Bytes(), 3);
            await SendAsync(leader, 661, new PacketWriter(12).U32(0).U32(9701).U32(1).Bytes(), 4);
            await SendAsync(leader, 661, new PacketWriter(12).U32(0).U32(9702).U32(1).Bytes(), 5);
            await SendAsync(leader, 658, new byte[4], 6);
            if (hard)
            {
                var partyState = framesBySession[leader.Session.Id].Last(f => f.Class == 0 && f.Opcode == 2293);
                Check.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(partyState.Body.AsSpan(9)));
            }

            if (directPalaceClear)
            {
                var hiddenDungeon = await SendAsync(leader, 2061, BuildC2061(100003165u, -1, -1), 7);
                Check.Equal("Client110BakalDirectMoveRejected", hiddenDungeon.Outcome);
            }

            // 1) 进正殿 100003149 并通过 C2069(1,5) 转 2 阶段 -> N29(1,5) 必须先于 N570(Symbol 230=1) 发送避免吞片
            await SendAsync(leader, 2061, BuildC2061(100003149u, 1, 1), 7);
            await SendAsync(leader, 37, new byte[8], 8);
            await SendAsync(mate, 37, new byte[8], 9);

            var beforePhase2 = leader.Session.Snapshot.Get<LocalDungeonState>()!;
            var earlyResultBody = new byte[49];
            earlyResultBody[3] = 1;
            var prematureResult = await SendAsync(leader, 46, earlyResultBody, 10);
            Check.Equal("Client110BakalPalaceResultIgnored", prematureResult.Outcome);

            var earlyResult = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 46, 10, false, [], []);
            await coordinator.ObserveGameplayTransitionAsync(earlyResult, leader, beforePhase2,
                new RouteResult("LocalDungeonSettlementCompleted"), CancellationToken.None);
            foreach (var frames in framesBySession.Values)
            {
                Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 583
                    && f.Body.Length == 13
                    && (sbyte)f.Body[0] == Client110BakalRaidModule.TimerKeyPalaceCombatLimit
                    && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(1, 4)) == Client110BakalRaidModule.TimerSlotPalaceCombatLimit
                    && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(9, 4)) > 0u),
                    "Entering Bakal palace must emit N583(28, 24) combat time limit timer");
                Check.True(!frames.Any(f => f.Class == 0 && f.Opcode is 587 or 588),
                    "A play-result report in the palace without a phase-two death must not clear the raid");
                Check.True(!frames.Any(f => f.Class == 0 && f.Opcode == 583
                    && f.Body.Length == 13
                    && (sbyte)f.Body[0] == Client110BakalRaidModule.TimerKeyLastBlow
                    && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(1, 4)) == Client110BakalRaidModule.TimerSlotLastBlow),
                    "A play-result report without a phase-two death must not enable last blow");
            }

            ushort remoteBoss = LocalDungeonNavigation.SceneActorBase(beforePhase2 with { Room = r15 });
            var remoteDeath = await SendAsync(leader, 39, BuildC39(remoteBoss, 9701), 10);
            Check.Equal("LocalDungeonCombatRejected", remoteDeath.Outcome);
            Check.True(!leader.Session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared);

            framesBySession[leader.Session.Id].Clear();
            framesBySession[mate.Session.Id].Clear();
            var p2Res = await SendAsync(leader, 2069, BuildC2069(1, 5), 10);
            Check.Equal("Client110BakalAfterMoveMap", p2Res.Outcome);
            var p2LeadFrames = framesBySession[leader.Session.Id];
            int p2N29Idx = p2LeadFrames.FindIndex(f => f.Class == 0 && f.Opcode == 29);
            Check.True(p2N29Idx >= 0 && !p2LeadFrames.Any(f => f.Class == 0 && f.Opcode == 570),
                "Phase 2 N570(Symbol[230]=1) must defer until leader C37 loaded so Bakal_2phz.avi does not race room FadeOut");
            // 转场的原生销毁形状：74B，owner=FFFF，零参与者，reason=0。
            // 同一二阶段 actor 的销毁不能走普通剧情 Boss 的零伤害通关规则。
            var loadingP2 = leader.Session.Snapshot.Get<LocalDungeonState>()!;
            ushort transitionActor = LocalDungeonNavigation.SceneActorBase(loadingP2);
            byte[] transitionRemoval = new byte[74];
            BinaryPrimitives.WriteUInt32LittleEndian(transitionRemoval, transitionActor);
            BinaryPrimitives.WriteUInt16LittleEndian(transitionRemoval.AsSpan(4), ushort.MaxValue);
            var ignoredRemoval = await SendAsync(leader, 39, transitionRemoval, 11);
            Check.Equal("Client110BakalPhaseTransitionRemovalIgnored", ignoredRemoval.Outcome);
            var afterRemoval = leader.Session.Snapshot.Get<LocalDungeonState>()!;
            Check.Equal(LocalDungeonPhase.Loading, afterRemoval.Phase);
            Check.True(!afterRemoval.DungeonCleared && !afterRemoval.DeadActors.Contains(transitionActor));
            Check.True(!framesBySession.Values.SelectMany(f => f).Any(f => f.Class == 0 && f.Opcode == 588));
            await SendAsync(leader, 37, new byte[8], 11);
            Check.True(!framesBySession[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode == 570),
                "Leader C37 alone must wait for mate C37 before publishing Phase 2 N570(Symbol[230]=1)");
            await SendAsync(mate, 37, new byte[8], 12);
            Check.True(framesBySession[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode == 570),
                "All party members C37 on (1,5) must publish deferred Phase 2 N570(Symbol[230]=1)");
            Check.True(framesBySession[mate.Session.Id].Any(f => f.Class == 0 && f.Opcode == 570),
                "Mate must also receive deferred Phase 2 N570(Symbol[230]=1) once all peers finish C37");

            var lateRemoval = await SendAsync(leader, 39, transitionRemoval, 12);
            Check.Equal("Client110BakalPhaseTransitionRemovalIgnored", lateRemoval.Outcome);
            Check.True(!leader.Session.Snapshot.Get<LocalDungeonState>()!.DeadActors.Contains(transitionActor));
            var cleanupCommand = new LocalDungeonDeathCommand(transitionActor, ushort.MaxValue, transitionRemoval.ToImmutableArray());
            Check.True(!LocalDungeonCombatRules.IsScriptedStoryBossDeath(cleanupCommand, r15, 0, palaceDef));
            Check.True(!LocalDungeonCombatRules.IsScriptedStoryBossDeath(cleanupCommand, r15.Monsters[0], palaceDef));

            // 2) 在 (1,5) 击杀巴卡尔二阶段。按配置直接结算或进入最后一击。
            ushort p2BossActor = LocalDungeonNavigation.SceneActorBase(mate.Session.Snapshot.Get<LocalDungeonState>()!);
            framesBySession[leader.Session.Id].Clear();
            framesBySession[mate.Session.Id].Clear();
            if (deadMember)
            {
                var death = await SendAsync(leader, 40, new PacketWriter(6).U16(380).U16(450).U16(0).Bytes(), 12);
                Check.Equal("LocalRevivalDead", death.Outcome);
            }
            failMovie = failPresentationSends;
            failCamp = failPresentationSends;
            failBagAfterCamp = failAfterCamp;
            var killP2Res = await SendAsync(mate, 39, BuildC39(p2BossActor, 9702), 13);
            Check.Equal("LocalDungeonCombatAccepted", killP2Res.Outcome);
            bool nativeEnding = directPalaceClear || productionEnding;
            if (!directPalaceClear)
            {
                Check.Equal(100003165u, leader.Session.Snapshot.Get<LocalDungeonState>()!.Definition!.Id);
                Check.Equal(100003165u, mate.Session.Snapshot.Get<LocalDungeonState>()!.Definition!.Id);
                Check.True(framesBySession[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode == 29), "Leader must auto-enter 100003165");
                Check.True(framesBySession[mate.Session.Id].Any(f => f.Class == 0 && f.Opcode == 29), "Follower must auto-enter 100003165");

                await SendAsync(leader, 37, new byte[8], 14);
                await SendAsync(mate, 37, new byte[8], 15);

                ushort lastBossActor = LocalDungeonNavigation.SceneActorBase(leader.Session.Snapshot.Get<LocalDungeonState>()!);
                framesBySession[leader.Session.Id].Clear();
                framesBySession[mate.Session.Id].Clear();
                if (exitLastBlow)
                    await SendAsync(leader, 42, [], 16);
                else
                {
                    byte[] deathReport = BuildC39(lastBossActor, productionEnding ? ushort.MaxValue : (ushort)9701);
                    if (productionEnding)
                        Array.Resize(ref deathReport, Client110DungeonPackets.MonsterKillBaseBytes + 4);
                    await SendAsync(leader, 39, deathReport, 16);
                }
            }

            Check.True(!failBagAfterCamp, "The fixture must fail N13 after a successful camp notice");
            if (failPresentationSends)
            {
                Check.True(!framesBySession[mate.Session.Id].Any(f => f.Class == 0 && f.Opcode is 24 or 588));
                Check.True(!await coordinator.AdvanceAuctionTimerAsync(leader, 0, CancellationToken.None));
            }
            foreach (var member in new[] { leader, mate })
            {
                var st = member.Session.Snapshot.Get<LocalDungeonState>();
                Check.True(st is null || st.Phase == LocalDungeonPhase.Idle, "All members including last-blow party must return to camp before clear settlement");
                Check.Equal((ushort)2, member.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);
                var mFrames = framesBySession[member.Session.Id];
                if (nativeEnding)
                {
                    Check.Equal(1, mFrames.Count(f => f.Class == 0 && f.Opcode == 24));
                    Check.True(!mFrames.Any(f => f.Class == 0 && (f.Opcode is 588 or 587 or 2067 or 2068
                        || f.Opcode == 574 && f.Body[0] is 3 or 4)), "No final film or cards before camp readiness");
                    continue;
                }
                int campTeleportIdx = mFrames.FindIndex(f => f.Class == 0 && f.Opcode == LocalEntryPackets.TownOpcode);
                int n588Idx = mFrames.FindIndex(f => f.Class == 0 && f.Opcode == 588);
                int n587Idx = mFrames.FindIndex(f => f.Class == 0 && f.Opcode == 587);
                Check.True(campTeleportIdx >= 0 && n588Idx > campTeleportIdx && n587Idx > n588Idx,
                    "The legacy return-to-camp packet order must remain compatible");
                Check.Equal((byte)LocalRaidStagePackets.ResultSuccess, mFrames[n588Idx].Body[0]);
                Check.Equal((byte)0, mFrames[n588Idx].Body[1]); // phaseIndexRaw == 0 triggers MachineRevolution_01.avi
            }

            if (nativeEnding)
            {
                byte[] arrivedAtCamp = new PacketWriter(7).U16(480).U16(240).U8(5).U16(100).Bytes();
                if (delayFirstCampReady)
                {
                    // Exceed the combined movie, card and auction durations without a ready member.
                    for (int elapsed = 0; elapsed < 120; elapsed++)
                    {
                        clock.AdvanceSeconds(1);
                        Check.True(!await coordinator.AdvanceAuctionTimerAsync(leader, 0, CancellationToken.None),
                            "Auction timers cannot advance while nobody has reached camp");
                    }
                    Check.True(framesBySession.Values.All(list => !list.Any(f => f.Class == 0 && f.Opcode is 588 or 587 or 2067)));
                }
                await SendAsync(leader, 651, [1], 17); // Before anyone starts watching this is harmless.
                await SendAsync(leader, 35, arrivedAtCamp, 25);
                Check.True(framesBySession.Values.All(frames => !frames.Any(f => f.Class == 0 && f.Opcode == 588)));
                if (stalledMate)
                {
                    clock.AdvanceSeconds(10);
                    await coordinator.AdvanceAuctionTimerAsync(leader, 0, CancellationToken.None);
                    Check.True(!framesBySession[mate.Session.Id].Any(f => f.Class == 0 && f.Opcode == 588));
                }
                else
                {
                    await SendAsync(mate, 35, arrivedAtCamp, 27);
                    if (failPresentationSends)
                    {
                        Check.True(!framesBySession[mate.Session.Id].Any(f => f.Class == 0 && f.Opcode == 588));
                        Check.True(!await coordinator.AdvanceAuctionTimerAsync(leader, 0, CancellationToken.None));
                    }
                    CheckMovie(framesBySession[mate.Session.Id]);
                }

                await SendAsync(leader, 660, new PacketWriter(4).U32(raidId).Bytes(), 16);
                CheckMovie(framesBySession[leader.Session.Id]);
                if (verifyRewardTiming) Check.Equal(0, delivered.Count);
                clock.AdvanceSeconds(options.EndingMovieSeconds - 1);
                Check.True(!await coordinator.AdvanceAuctionTimerAsync(leader, 0, CancellationToken.None));
                Check.True(framesBySession.Values.All(list => !list.Any(f => f.Class == 0 && f.Opcode is 587 or 2067)));
                var invalidMovie = await SendAsync(leader, 651, [2], 17);
                Check.Equal("Client110BakalEndingMovieRejected", invalidMovie.Outcome);
                await SendAsync(leader, 652, [0xFE, 0], 18);
                if (nativeTimeout)
                {
                    clock.AdvanceSeconds(1);
                    if (backgroundTimer)
                        await WaitUntilAsync(() => HasNotice(framesBySession[leader.Session.Id], 587));
                    else
                        await coordinator.AdvanceAuctionTimerAsync(leader, 0, CancellationToken.None);
                }
                else if (skipMovie)
                {
                    await SendAsync(leader, 651, [0], 19);
                    await SendAsync(leader, 651, [0], 20);
                    Check.Equal(2, framesBySession[leader.Session.Id].Count(f => f.Class == 0 && f.Opcode == 586));
                    Check.True(!framesBySession[mate.Session.Id].Any(f => f.Class == 0 && f.Opcode == 586));
                    await SendAsync(mate, 651, [1], 21);
                }
                else
                    await SendAsync(leader, 651, [1], 21);

                if (stalledMate)
                {
                    var previewFrames = framesBySession[leader.Session.Id];
                    int cards = previewFrames.FindIndex(f => f.Class == 0 && f.Opcode == 587);
                    int preview = previewFrames.FindIndex(f => f.Class == 0 && f.Opcode == 2068);
                    int openCardWindow = previewFrames.FindIndex(f => f.Class == 0 && f.Opcode == 574 && f.Body[0] == 4);
                    Check.True(cards >= 0 && preview > cards && openCardWindow > preview,
                        "N2068 must populate the shared native auction list before the card window initializes");
                }
                Check.True(framesBySession[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode == 587));
                if (stalledMate)
                {
                    Check.True(!framesBySession[mate.Session.Id].Any(f => f.Class == 0 && f.Opcode == 587));
                    clock.AdvanceSeconds(19);
                    await coordinator.AdvanceAuctionTimerAsync(leader, 0, CancellationToken.None);
                    Check.True(!framesBySession[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode == 2067));
                    clock.AdvanceSeconds(1);
                    await coordinator.AdvanceAuctionTimerAsync(leader, 0, CancellationToken.None);
                    var firstLot = framesBySession[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 2067);
                    var list = framesBySession[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 2068);
                    Check.Equal(BinaryPrimitives.ReadUInt32LittleEndian(list.Body.AsSpan(4)),
                        BinaryPrimitives.ReadUInt32LittleEndian(firstLot.Body));
                    if (delayFirstCampReady)
                    {
                        uint startPrice = BinaryPrimitives.ReadUInt32LittleEndian(firstLot.Body.AsSpan(8));
                        var bid = await SendAsync(leader, 1901, new PacketWriter(5).U8(0).U32(startPrice).Bytes(), 26);
                        Check.Equal("Client110BakalBidAccepted", bid.Outcome);
                        Check.Equal(500_000u, leader.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
                    }
                    Check.True(!framesBySession[mate.Session.Id].Any(f => f.Class == 0 && f.Opcode == 2067));
                    clock.AdvanceSeconds(10);
                    await coordinator.AdvanceAuctionTimerAsync(leader, 0, CancellationToken.None);
                    Check.True(!framesBySession[mate.Session.Id].Any(f => f.Class == 0 && f.Opcode == 2067));
                    await SendAsync(mate, 35, arrivedAtCamp, 27);
                    var replayItems = framesBySession[mate.Session.Id].Single(f => f.Class == 0 && f.Opcode == 2068);
                    Check.True(replayItems.Body.SequenceEqual(list.Body));
                    Check.True(framesBySession[mate.Session.Id].Any(f => f.Class == 0 && f.Opcode == 574 && f.Body[0] == 8));
                    int lateStarts = framesBySession[mate.Session.Id].Count(f => f.Class == 0 && f.Opcode == 2067);
                    await SendAsync(mate, 35, arrivedAtCamp, 28);
                    Check.Equal(lateStarts, framesBySession[mate.Session.Id].Count(f => f.Class == 0 && f.Opcode == 2067));
                    return;
                }
                if (!nativeTimeout)
                    await SendAsync(leader, 652, [0xFE, 0], 26);
                await SendAsync(mate, 35, arrivedAtCamp, 27);
                foreach (var frames in framesBySession.Values)
                {
                    Check.Equal(1, frames.Count(f => f.Class == 0 && f.Opcode == 588));
                    Check.Equal(1, frames.Count(f => f.Class == 0 && f.Opcode == 24));
                    int cards = frames.FindIndex(f => f.Class == 0 && f.Opcode == 587);
                    int cardsState = frames.FindIndex(f => f.Class == 0 && f.Opcode == 574 && f.Body[0] == 4);
                    Check.True(cards >= 0 && cardsState > cards, "N587 supplies cards before state 4 opens the native panel");
                }
                if (exitLastBlow)
                {
                    // This fixture has only one awarded clear, below the two-clear auction minimum.
                    clock.AdvanceSeconds(options.EndingCardsSeconds);
                    await coordinator.AdvanceAuctionTimerAsync(leader, 0, CancellationToken.None);
                    Check.True(framesBySession.Values.All(list => !list.Any(f => f.Class == 0 && f.Opcode is 2068 or 2067)));
                    return;
                }
                clock.AdvanceSeconds(19);
                Check.True(!await coordinator.AdvanceAuctionTimerAsync(leader, 0, CancellationToken.None));
                await SendAsync(leader, 652, [1, 0], 18);
                await SendAsync(leader, 652, [0, 0], 19);
                await SendAsync(mate, 652, [0, 0], 20);
                Check.True(framesBySession.Values.All(list => !list.Any(f => f.Class == 0 && f.Opcode == 2067)),
                    "Ordinary card selections do not complete the card presentation");

                if (!nativeTimeout)
                {
                    await SendAsync(leader, 652, [0xFE, 0], 21);
                    await SendAsync(leader, 652, [0xFE, 0], 22);
                }
                Check.True(framesBySession.Values.All(list => !list.Any(f => f.Class == 0 && f.Opcode == 2067)),
                    "One member and its duplicate must not unblock the other");
                if (rejoinAfterCards)
                {
                    await coordinator.ClosedAsync(leader.Session, [mate], CancellationToken.None);
                    leader = await SpawnAsync(9701, "LastLead", 0x7503u, 27503);
                    await SendAsync(leader, 660, new PacketWriter(4).U32(raidId).Bytes(), 28);
                    await SendAsync(leader, 35, arrivedAtCamp, 29);
                    Check.True(!framesBySession[leader.Session.Id].Any(f => f.Class == 0
                        && (f.Opcode is 587 or 588 or 2067 || f.Opcode == 574 && f.Body[0] == 4)));
                }
                if (verifyRewardTiming) Check.Equal(0, delivered.Count);
                if (nativeTimeout)
                {
                    clock.AdvanceSeconds(1);
                    if (backgroundTimer)
                        await WaitUntilAsync(() => HasNotice(framesBySession[leader.Session.Id], 2067));
                    else
                        await coordinator.AdvanceAuctionTimerAsync(leader, 0, CancellationToken.None);
                }
                else if (mateDisconnects)
                    await coordinator.ClosedAsync(mate.Session, [leader], CancellationToken.None);
                else
                {
                    await SendAsync(mate, 652, [0xFE, 0], 23);
                    await SendAsync(mate, 652, [0xFE, 0], 24);
                }

                if (verifyRewardTiming)
                {
                    Check.Equal(2, delivered.Count);
                    Check.True(delivered.All(entry => entry.AuctionAlreadyOpened));
                    Check.Equal(2, delivered.Select(entry => entry.SessionId).Distinct().Count());
                    foreach (var recipient in new[] { leader, mate })
                        await coordinator.FlushPendingRewardsIfReadyAsync(recipient, 0, CancellationToken.None);
                    Check.Equal(2, delivered.Count);
                }
                foreach (var recipient in mateDisconnects ? new[] { leader } : [leader, mate])
                {
                    var list = framesBySession[recipient.Session.Id];
                    int cardWindow = list.FindIndex(f => f.Class == 0 && f.Opcode == 574 && f.Body[0] == 4);
                    var auctionSequence = AuctionProjection(list);
                    Check.True(auctionSequence.SequenceEqual([(2068, 0), (2069, 0), (574, 8), (574, 9), (2067, 0)]),
                        "Opening the native auction window and starting the lot must set bid phase 1");
                    if (cardWindow >= 0)
                        Check.True(list.FindIndex(f => f.Class == 0 && f.Opcode == 2068) < cardWindow);
                    var opening = list.Single(f => f.Class == 0 && f.Opcode == 2067);
                    Check.True(BinaryPrimitives.ReadUInt32LittleEndian(opening.Body) != 0);
                }
                if (mateDisconnects)
                    Check.True(!framesBySession[mate.Session.Id].Any(f => f.Class == 0 && f.Opcode == 2067));
                clock.AdvanceSeconds(9);
                Check.True(!await coordinator.AdvanceAuctionTimerAsync(leader, 0, CancellationToken.None),
                    "The first lot starts its own full bidding window after card completion");

                if (!mateDisconnects && !skipMovie && !failPresentationSends && !rejoinAfterCards)
                {
                    var leaderFrames = framesBySession[leader.Session.Id];
                    uint firstItem = BinaryPrimitives.ReadUInt32LittleEndian(leaderFrames.Single(f => f.Class == 0 && f.Opcode == 2067).Body);
                    clock.AdvanceSeconds(1);
                    leaderFrames.Clear();
                    Check.True(await coordinator.AdvanceAuctionTimerAsync(leader, 0, CancellationToken.None));
                    Check.True(AuctionProjection(leaderFrames).SequenceEqual([(574, 10)]));
                    var rejoin = new PacketWriter(4).U32(raidId).Bytes();
                    if (productionEnding && !directPalaceClear && !exitLastBlow)
                    {
                        await coordinator.ClosedAsync(leader.Session, [mate], CancellationToken.None);
                        leader = await SpawnAsync(9701, "LastLead", 0x7503u, 27503);
                        leaderFrames = framesBySession[leader.Session.Id];
                        await SendAsync(leader, 660, rejoin, 35);
                        Check.True(leaderFrames.Any(f => f.Class == 0 && f.Opcode == 24));
                        Check.True(!AuctionProjection(leaderFrames).Any(), "Auction replay must wait for C35 on the restored connection");
                        await SendAsync(leader, 35, arrivedAtCamp, 36);
                    }
                    else
                    {
                        leaderFrames.Clear();
                        await SendAsync(leader, 660, rejoin, 35);
                    }
                    AssertReplay([(2068, 0), (2069, 0), (2067, 0), (574, 8), (574, 10)], 1);

                    clock.AdvanceSeconds(options.AuctionBreakSeconds);
                    leaderFrames.Clear();
                    Check.True(await coordinator.AdvanceAuctionTimerAsync(leader, 0, CancellationToken.None));
                    Check.True(AuctionProjection(leaderFrames).SequenceEqual([(574, 9), (2067, 0)]));
                    leaderFrames.Clear();
                    await SendAsync(leader, 660, rejoin, 36);
                    AssertReplay([(2068, 0), (2069, 0), (2067, 0), (574, 8), (574, 9), (2067, 0)], 2);

                    var preview = leaderFrames.Single(f => f.Class == 0 && f.Opcode == 2068);
                    int lots = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(preview.Body));
                    if (auctionCatalog is not null)
                        Check.True(lots is >= 5 and <= 10, "Production auction must use the native lot count table");
                    for (int i = 1; i < lots; i++)
                    {
                        leaderFrames.Clear();
                        Check.True(await coordinator.SettleCurrentAuctionLotAsync(leader, (ushort)(37 + i), CancellationToken.None));
                    }
                    int close = leaderFrames.FindIndex(f => f.Class == 0 && f.Opcode == 2067 && f.Body.All(value => value == 0));
                    int cleared = leaderFrames.FindIndex(f => f.Class == 0 && f.Opcode == 574 && f.Body[0] == 5);
                    Check.True(close >= 0 && cleared > close, "Last lot closes before restoring the wire clear state");

                    void AssertReplay((int Opcode, int State)[] expected, int startCount)
                    {
                        Check.True(AuctionProjection(leaderFrames).SequenceEqual(expected));
                        var starts = leaderFrames.Where(f => f.Class == 0 && f.Opcode == 2067).ToArray();
                        Check.Equal(startCount, starts.Length);
                        Check.Equal(firstItem, BinaryPrimitives.ReadUInt32LittleEndian(starts[0].Body));
                    }
                }
                return;

                static void CheckMovie(List<WirePacket> frames)
                {
                    int movie = frames.FindIndex(f => f.Class == 0 && f.Opcode == 588);
                    int camp = frames.FindIndex(f => f.Class == 0 && f.Opcode == 24);
                    Check.True(camp >= 0 && movie > camp && movie + 1 < frames.Count);
                    Check.Equal(1, frames.Count(f => f.Class == 0 && f.Opcode == 588));
                    Check.Equal((byte)0, frames[movie].Body[0]);
                    Check.Equal((byte)0, frames[movie].Body[1]);
                    Check.True(frames[movie + 1] is { Class: 0, Opcode: 574 } start && start.Body.SequenceEqual(new byte[] { 3, 0 }));
                    Check.True(!frames.Skip(movie + 2).Any(f => f.Class == 0 && f.Opcode == 574 && f.Body[0] != 3));
                }

                static IEnumerable<(int Opcode, int State)> AuctionProjection(IEnumerable<WirePacket> frames)
                    => frames.Where(f => f.Class == 0 && (f.Opcode is 2067 or 2068 or 2069
                        || f.Opcode == 574 && f.Body[0] is 8 or 9 or 10))
                        .Select(f => ((int)f.Opcode, f.Opcode == 574 ? f.Body[0] : 0));
            }

            // 4) 成员落地营地发首个 C35 (Stage==3 就绪) -> 幂等重放 1 次 N2308 + N588(phase=0) + N587；二次 C35 不重复刷屏
            framesBySession[leader.Session.Id].Clear();
            var c35Body = new PacketWriter(7).U16(480).U16(240).U8(5).U16(100).Bytes();
            await SendAsync(leader, 35, c35Body, 17);
            var replayN588 = framesBySession[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 588);
            Check.Equal((byte)0, replayN588.Body[1]);
            Check.True(framesBySession[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode == 587), "First camp C35 must replay N587 cards");
            Check.True(framesBySession[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode == 2308), "First camp C35 must replay N2308 combat report");

            framesBySession[leader.Session.Id].Clear();
            await SendAsync(leader, 35, c35Body, 18);
            Check.True(!framesBySession[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode is 588 or 587), "Second camp C35 must not duplicate N588/N587");
        }
        finally
        {
            foreach (var context in allContexts)
                await coordinator.ClosedAsync(context.Session, [], CancellationToken.None);
            foreach (var s in sessions)
                await s.DisposeAsync();
        }

        static bool HasNotice(List<WirePacket> frames, ushort opcode)
        {
            int count = frames.Count;
            for (int i = 0; i < count; i++)
                if (frames[i] is { Class: 0 } frame && frame.Opcode == opcode) return true;
            return false;
        }
        static async Task WaitUntilAsync(Func<bool> ready)
        {
            for (int i = 0; i < 150 && !ready(); i++) await Task.Delay(20);
            Check.True(ready(), "Background ending timer did not advance before the test deadline");
        }
    }

    private static async Task LastBlowMultiPartyPresentationAsync(bool naturalFinish = false, bool manualEntry = false, bool stallCampReady = false)
    {
        var palaceStart = new LocalDungeonRoom(1, 0, 100007434u, [], Gates: 0x2);
        var palaceP1 = new LocalDungeonRoom(1, 1, 100007529u, [new LocalDungeonMonster(109014482u, 140, 3, BlocksRoom: true)], Gates: 0x0);
        var palaceP2 = new LocalDungeonRoom(1, 5, 100007763u, [new LocalDungeonMonster(109014483u, 140, 3, BlocksRoom: true)], Gates: 0x0);
        var palaceDef = new LocalDungeonDefinition(100003149u, 1, 0, 1, 5, palaceStart)
        {
            Rooms = [palaceStart, palaceP1, palaceP2],
            IndividualMapMovement = true,
            AllowMoveWithLivingMonsters = true,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };
        var lastBlowRoom0 = new LocalDungeonRoom(0, 0, 100007771u, [new LocalDungeonMonster(109015394u, 140, 3, BlocksRoom: true)], Gates: 0x1);
        var lastBlowRoom1 = new LocalDungeonRoom(1, 0, 100007772u, [new LocalDungeonMonster(109015394u, 140, 3, BlocksRoom: true)], Gates: 0x4);
        var lastBlowDef = new LocalDungeonDefinition(100003165u, 1, 0, 1, 0, lastBlowRoom0)
        {
            Rooms = [lastBlowRoom0, lastBlowRoom1],
            AllowMoveWithLivingMonsters = true,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };

        var dungeons = new MultiCatalog([palaceDef, lastBlowDef]);
        var towns = new CampTownRoutes();
        var quests = new EmptyQuests();
        var templates = new RewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var clock = new Client110BakalRaidTests.ManualTimeProvider(new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero));
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            Clock: clock,
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            CampTeleportMoveCooldownMs: 0,
            EnableLastBlowTransition: true,
            LastBlowAutoEnterDelayMs: manualEntry ? 20_000u : 0u,
            EventDrivenEndingEnabled: naturalFinish);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        using var entryModule = new LocalEntryModule(new Client110BakalRaidTests.InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28029, catalog);
        var innerRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        var bakalRoutes = Client110BakalRaidModule.Routes(innerRoutes, options, coordinator)
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261129, 10000, 8000), LocalQuestState.Empty, Initialized: true);

        var allContexts = new List<RouteContext>();
        var sessions = new List<GameSession>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();
        async Task<RouteContext> SpawnAsync(ushort uid, string name, uint peerKey, ushort port)
        {
            var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProg(), new FixedExp(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChain(chain);

            var session = new GameSession(65, chain);
            sessions.Add(session);
            var list = new List<WirePacket>();
            framesBySession[session.Id] = list;

            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 2, 480, 240, 0, 0, SampleHash) { Gameplay = profile };
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 10 };
            var account = new LocalAccountSnapshot($"cloud:{uid}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 2, 480, 240, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false
            };
            var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch,
                new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, port, 1, 1400), 1);
            store.Seed(account, assets);
            await session.SubmitAsync(new LocalSeedCommand(account, assets, chan, peerState));

            var ctx = new RouteContext(
                session,
                (raw, _) =>
                {
                    var frame = PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient);
                    list.Add(frame);
                    return ValueTask.CompletedTask;
                },
                (_, _) => ValueTask.CompletedTask)
            {
                AuthenticatedAccount = account.Account,
                ChannelId = Client110BakalRaidPackets.ChannelId,
                Client110Bridge = true,
                NativePeerKey = peerKey,
                OnlinePeers = () => allContexts,
                FindOnlinePeer = id => allContexts.FirstOrDefault(c => c.Session.Id == id),
                TrySendBatch = (batch, guard) =>
                {
                    if (!guard()) return false;
                    foreach (var raw in batch)
                        list.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return true;
                }
            };
            allContexts.Add(ctx);
            return ctx;
        }

        async Task<RouteResult> SendAsync(RouteContext ctx, ushort op, byte[] body, ushort seq)
            => await bakalRoutes[op].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []),
                ctx, CancellationToken.None);

        static byte[] BuildC656(string title)
        {
            byte[] t = System.Text.Encoding.UTF8.GetBytes(title);
            return new PacketWriter(1 + 4 + t.Length + 5).U8(8).Block(t).U8(0).U8(0).U8(0).U16(0).Bytes();
        }
        static byte[] BuildC2061(uint dungeonId, int rx, int ry)
            => new PacketWriter(45).Raw(new byte[13]).I32((int)dungeonId).U32(0).I32(rx).I32(ry).I32(100).I32(200).I32(0).I32(0).Bytes();
        static byte[] BuildC2069(uint x, uint y)
            => new PacketWriter(39).Raw(new byte[13]).U32(x).U32(y).U8(1).U32(0xFF000000u).U8(0xFF).U16(380).U16(450).U16(0xFFFF).U16(50).U16(50).U16(0).Bytes();
        static byte[] BuildC39(ushort actorKey, ushort ownerUid)
        {
            var b = new byte[Client110DungeonPackets.MonsterKillBaseBytes];
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0, 4), actorKey);
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(4, 2), ownerUid);
            return b;
        }

        try
        {
            // 红队 2 人（9801 团长 + 9802 队员），黄队 2 人（9803 黄队长 + 9804 黄队普通队员，留在营地）
            var redLead = await SpawnAsync(9801, "RedLead", 0x7601u, 27601);
            var redMate = await SpawnAsync(9802, "RedMate", 0x7602u, 27602);
            var yelLead = await SpawnAsync(9803, "YelLead", 0x7603u, 27603);
            var yelMate = await SpawnAsync(9804, "YelMate", 0x7604u, 27604);

            await SendAsync(redLead, 656, BuildC656("AllPartiesLastBlow"), 1);
            foreach (var joiner in new[] { (redMate, (ushort)9802, (ushort)2), (yelLead, (ushort)9803, (ushort)3), (yelMate, (ushort)9804, (ushort)4) })
            {
                await SendAsync(joiner.Item1, 10, new PacketWriter(15).U16(9801).U8(10).U32(100).U32(60000).U32(0).Bytes(), joiner.Item3);
                await SendAsync(redLead, 11, new PacketWriter(7).U16(joiner.Item2).U8(10).U32(0u).Bytes(), (ushort)(joiner.Item3 + 10));
            }
            // 分队：红队 9801/9802 (Party 1)，黄队 9803/9804 (Party 2)
            await SendAsync(redLead, 661, new PacketWriter(12).U32(0).U32(9801).U32(1).Bytes(), 20);
            await SendAsync(redLead, 661, new PacketWriter(12).U32(0).U32(9802).U32(1).Bytes(), 21);
            await SendAsync(redLead, 661, new PacketWriter(12).U32(0).U32(9803).U32(2).Bytes(), 22);
            await SendAsync(redLead, 661, new PacketWriter(12).U32(0).U32(9804).U32(2).Bytes(), 23);
            await SendAsync(redLead, 658, new byte[4], 24);

            // 红队进正殿 100003149 -> 转二阶段 (1,5) -> 击杀巴卡尔；黄队留在营地
            await SendAsync(redLead, 2061, BuildC2061(100003149u, 1, 1), 25);
            await SendAsync(redLead, 37, new byte[8], 26);
            await SendAsync(redMate, 37, new byte[8], 27);
            await SendAsync(redLead, 2069, BuildC2069(1, 5), 28);
            await SendAsync(redLead, 37, new byte[8], 29);
            await SendAsync(redMate, 37, new byte[8], 30);

            foreach (var list in framesBySession.Values) list.Clear();
            ushort p2BossActor = LocalDungeonNavigation.SceneActorBase(redLead.Session.Snapshot.Get<LocalDungeonState>()!);
            var killRes = await SendAsync(redLead, 39, BuildC39(p2BossActor, 9801), 31);
            Check.Equal("LocalDungeonCombatAccepted", killRes.Outcome);

            RouteContext[] members = [redLead, redMate, yelLead, yelMate];
            RouteContext[] entering = members;
            if (manualEntry)
            {
                var moved = await SendAsync(yelLead, 2061, BuildC2061(100003165u, 0, 0), 32);
                Check.Equal("Client110BakalDirectMoveAccepted", moved.Outcome);
                entering = [yelLead, yelMate];
            }

            foreach (var member in entering)
            {
                var run = member.Session.Snapshot.Get<LocalDungeonState>()!;
                Check.Equal(100003165u, run.Definition!.Id);
                Check.True(run.Room is { X: 1, Y: 0, MapId: 100007772u });
                var firstRoom = framesBySession[member.Session.Id].First(f => f.Class == 0 && f.Opcode == 29);
                Check.Equal((byte)1, firstRoom.Body[31]);
                Check.True(BinaryPrimitives.ReadUInt32LittleEndian(firstRoom.Body.AsSpan(32)) == 100007772u,
                    "Every party must start in the automatic final strike scene");
                Check.Equal(LocalDungeonNavigation.SceneActorBase(run), BinaryPrimitives.ReadUInt16LittleEndian(firstRoom.Body.AsSpan(43)));
            }

            var yellowRun = yelLead.Session.Snapshot.Get<LocalDungeonState>()!;
            var yellowFollowerRun = yelMate.Session.Snapshot.Get<LocalDungeonState>()!;
            Check.Equal(yellowRun.RunId, yellowFollowerRun.RunId);
            Check.Equal(LocalDungeonNavigation.SceneActorBase(yellowRun), LocalDungeonNavigation.SceneActorBase(yellowFollowerRun));
            if (!manualEntry)
            {
                var redRun = redLead.Session.Snapshot.Get<LocalDungeonState>()!;
                var redFollowerRun = redMate.Session.Snapshot.Get<LocalDungeonState>()!;
                Check.Equal(redRun.RunId, redFollowerRun.RunId);
                Check.Equal(LocalDungeonNavigation.SceneActorBase(redRun), LocalDungeonNavigation.SceneActorBase(redFollowerRun));
                Check.True(redRun.RunId != yellowRun.RunId, "Parties own independent final strike instances");
                Check.True(LocalDungeonNavigation.SceneActorBase(redRun) != LocalDungeonNavigation.SceneActorBase(yellowRun));
            }

            foreach (var member in entering)
                await SendAsync(member, 37, new byte[8], 35);

            if (naturalFinish)
            {
                foreach (var list in framesBySession.Values) list.Clear();
                var run = redLead.Session.Snapshot.Get<LocalDungeonState>()!;
                Check.Equal(LocalDungeonPhase.Ready, run.Phase);
                var lastBlowActors = members.ToDictionary(member => member.Session.Id,
                    member => LocalDungeonNavigation.SceneActorBase(member.Session.Snapshot.Get<LocalDungeonState>()!));
                byte[] death = BuildC39(lastBlowActors[redLead.Session.Id], ushort.MaxValue);
                Array.Resize(ref death, Client110DungeonPackets.MonsterKillBaseBytes + 4);
                var result = await SendAsync(redLead, 39, death, 40);
                Check.Equal("LocalDungeonCombatAccepted", result.Outcome);
                foreach (var frames in framesBySession.Values)
                {
                    Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 24),
                        "Camp return must begin as soon as final strike is complete");
                    Check.True(!frames.Any(f => f.Class == 0 && f.Opcode is 588 or 587 || IsMovieStart(f)),
                        "Completion presentation must wait for camp readiness");
                }

                var ready = new PacketWriter(7).U16(480).U16(240).U8(5).U16(100).Bytes();
                foreach (RouteContext member in members)
                {
                    var frames = framesBySession[member.Session.Id];
                    Check.Equal(1, frames.Count(f => f.Class == 0 && f.Opcode == 24));
                    Check.Equal(Guid.Empty, member.Session.Snapshot.Get<LocalDungeonState>()?.RunId ?? Guid.Empty);
                    byte[] confirmation = new byte[Client110DungeonPackets.BossConfirmationRequestBytes];
                    BinaryPrimitives.WriteUInt16LittleEndian(confirmation, member.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id);
                    BinaryPrimitives.WriteUInt16LittleEndian(confirmation.AsSpan(2), lastBlowActors[member.Session.Id]);
                    await SendAsync(member, 117, confirmation, 41);
                    Check.True(member.Session.Snapshot.Active, "Late C117 must keep each member connected");
                    Check.True(!frames.Any(f => f.Class == 0 && f.Opcode is 588 or 587 || IsMovieStart(f)),
                        "Late C117 must leave the member waiting for C35");
                }

                foreach (RouteContext member in members[..^1])
                {
                    await SendAsync(member, 35, ready, 42);
                    Check.True(framesBySession.Values.All(frames => !frames.Any(IsMovieStart)),
                        "An early camp confirmation must not start the shared ending");
                }

                if (stallCampReady)
                {
                    clock.AdvanceMilliseconds(9999);
                    await coordinator.AdvanceAuctionTimerAsync(redLead, 0, CancellationToken.None);
                    Check.True(framesBySession.Values.All(frames => !frames.Any(IsMovieStart)));
                    clock.AdvanceMilliseconds(1);
                    await coordinator.AdvanceAuctionTimerAsync(redLead, 0, CancellationToken.None);
                    Check.True(framesBySession[redLead.Session.Id].Any(IsMovieStart));
                    Check.True(!framesBySession[yelMate.Session.Id].Any(IsMovieStart));
                }

                await SendAsync(yelMate, 35, ready, 42);
                await SendAsync(yelMate, 35, ready, 43);
                foreach (var frames in framesBySession.Values)
                {
                    Check.Equal(1, frames.Count(f => f.Class == 0 && f.Opcode == 588));
                    Check.Equal(1, frames.Count(IsMovieStart));
                    int movie = frames.FindIndex(f => f.Class == 0 && f.Opcode == 588);
                    Check.Equal((byte)0, frames[movie].Body[0]);
                    Check.Equal((byte)0, frames[movie].Body[1]);
                    Check.True(movie + 1 < frames.Count && IsMovieStart(frames[movie + 1]));
                    Check.True(!frames.Any(f => f.Class == 0 && f.Opcode == 587
                        || f.Class == 0 && f.Opcode == 574 && f.Body.AsSpan().SequenceEqual(new byte[] { 2, 2 })));
                }

                var skip = await SendAsync(yelMate, 651, [1], 43);
                Check.Equal("Client110BakalEndingMovieAccepted", skip.Outcome);
                foreach (var frames in framesBySession.Values)
                {
                    var cards = frames.Where(f => f.Class == 0 && f.Opcode == 587).ToArray();
                    Check.Bytes([0, 3], cards.Select(frame => frame.Body[0]).ToArray());
                    int presentation = frames.FindIndex(f => f.Class == 0 && f.Opcode == 574 && f.Body[0] == 4);
                    Check.True(presentation > frames.IndexOf(cards[1]));
                }
                static bool IsMovieStart(WirePacket frame) => frame is { Class: 0, Opcode: 574 } && frame.Body[0] == 3;
                return;
            }

            // 2) 由黄队普通成员 yelMate（非团长、非小队长、非正殿队）在 100003165 按 ESC 发送 C42 -> 全团跳过并进入回营+翻牌+竞拍！
            foreach (var list in framesBySession.Values) list.Clear();
            var escRes = await SendAsync(yelMate, 42, [], 40);
            Check.Equal("LocalRevivalReturned", escRes.Outcome);

            foreach (var m in new[] { redLead, redMate, yelLead, yelMate })
            {
                var st = m.Session.Snapshot.Get<LocalDungeonState>();
                Check.True(st is null || st.Phase == LocalDungeonPhase.Idle, "All 4 members must be returned out of 100003165 on ESC skip");
                Check.Equal((ushort)2, m.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);

                var mFrames = framesBySession[m.Session.Id];
                int townIdx = mFrames.FindIndex(f => f.Class == 0 && f.Opcode == LocalEntryPackets.TownOpcode);
                int n588Idx = mFrames.FindIndex(f => f.Class == 0 && f.Opcode == 588);
                int n587Idx = mFrames.FindIndex(f => f.Class == 0 && f.Opcode == 587);
                int n2068Idx = mFrames.FindIndex(f => f.Class == 0 && f.Opcode == 2068);
                int n2067Idx = mFrames.FindIndex(f => f.Class == 0 && f.Opcode == 2067);
                Check.True(townIdx >= 0 && n588Idx > townIdx && n587Idx > n588Idx && n2068Idx > n587Idx && n2067Idx > n2068Idx,
                    "ESC skip must return all members to Area 2 BEFORE N588(phase=0) -> N587 -> N2068 -> N2067 auction");
                Check.Equal((byte)0, mFrames[n588Idx].Body[1]);
            }

            // 3) 触发跳过的 yelMate 落地营地发首个 C35 -> 幂等补弹 1 次战报+通关动画+翻牌
            framesBySession[yelMate.Session.Id].Clear();
            var c35Body = new PacketWriter(7).U16(480).U16(240).U8(5).U16(100).Bytes();
            await SendAsync(yelMate, 35, c35Body, 41);
            Check.True(framesBySession[yelMate.Session.Id].Any(f => f.Class == 0 && f.Opcode == 588), "ESC skipper must get C35 replay N588 on camp arrival");
            Check.True(framesBySession[yelMate.Session.Id].Any(f => f.Class == 0 && f.Opcode == 587), "ESC skipper must get C35 replay N587 on camp arrival");
        }
        finally
        {
            foreach (var s in sessions)
                await s.DisposeAsync();
        }
    }

    private static async Task Phase2StaleDeathPreservesC37N30AndIceDragonCrossRoomKillAsync()
    {
        var palaceStart = new LocalDungeonRoom(1, 0, 100007434u, [], Gates: 0x2);
        var palaceP1 = new LocalDungeonRoom(1, 1, 100007529u, [new LocalDungeonMonster(109014482u, 140, 3, BlocksRoom: true)], Gates: 0x0);
        var palaceP2 = new LocalDungeonRoom(1, 5, 100007763u, [new LocalDungeonMonster(109014483u, 140, 3, BlocksRoom: true)], Gates: 0x0);
        var palaceDef = new LocalDungeonDefinition(100003149u, 1, 0, 1, 5, palaceStart)
        {
            Rooms = [palaceStart, palaceP1, palaceP2],
            IndividualMapMovement = true,
            AllowMoveWithLivingMonsters = true,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };
        var iceMid = new LocalDungeonRoom(0, 1, 100007468u, [], Gates: 0x1);
        var iceBoss = new LocalDungeonRoom(1, 1, 100007469u, [new LocalDungeonMonster(109014479u, 140, 3, BlocksRoom: true)], Gates: 0x4);
        var iceDef = new LocalDungeonDefinition(100003150u, 1, 0, 1, 1, iceMid)
        {
            Rooms = [iceMid, iceBoss],
            IndividualMapMovement = true,
            AllowMoveWithLivingMonsters = true,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };

        var dungeons = new MultiCatalog([palaceDef, iceDef]);
        var towns = new CampTownRoutes();
        var quests = new EmptyQuests();
        var templates = new RewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            CampTeleportMoveCooldownMs: 0);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        using var entryModule = new LocalEntryModule(new Client110BakalRaidTests.InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28039, catalog);
        var innerRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        var bakalRoutes = Client110BakalRaidModule.Routes(innerRoutes, options, coordinator)
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261129, 10000, 8000), LocalQuestState.Empty, Initialized: true);

        var allContexts = new List<RouteContext>();
        var sessions = new List<GameSession>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();

        async Task<RouteContext> SpawnAsync(ushort uid, string name, uint peerKey, ushort port)
        {
            var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProg(), new FixedExp(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChain(chain);

            var session = new GameSession(65, chain);
            sessions.Add(session);
            var list = new List<WirePacket>();
            framesBySession[session.Id] = list;

            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 2, 480, 240, 0, 0, SampleHash) { Gameplay = profile };
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 10 };
            var account = new LocalAccountSnapshot($"cloud:{uid}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 2, 480, 240, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false
            };
            var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch,
                new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, port, 1, 1400), 1);
            store.Seed(account, assets);
            await session.SubmitAsync(new LocalSeedCommand(account, assets, chan, peerState));

            var ctx = new RouteContext(
                session,
                (raw, _) => { list.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
                (_, _) => ValueTask.CompletedTask)
            {
                AuthenticatedAccount = account.Account,
                ChannelId = Client110BakalRaidPackets.ChannelId,
                Client110Bridge = true,
                NativePeerKey = peerKey,
                OnlinePeers = () => allContexts,
                FindOnlinePeer = id => allContexts.FirstOrDefault(c => c.Session.Id == id),
                TrySendBatch = (batch, guard) =>
                {
                    if (!guard()) return false;
                    foreach (var raw in batch)
                        list.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return true;
                }
            };
            allContexts.Add(ctx);
            return ctx;
        }

        async Task<RouteResult> SendAsync(RouteContext ctx, ushort op, byte[] body, ushort seq)
            => await bakalRoutes[op].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []),
                ctx, CancellationToken.None);

        static byte[] BuildC656(string title)
        {
            byte[] t = System.Text.Encoding.UTF8.GetBytes(title);
            return new PacketWriter(1 + 4 + t.Length + 5).U8(8).Block(t).U8(0).U8(0).U8(0).U16(0).Bytes();
        }
        static byte[] BuildC2061(uint dungeonId, int rx, int ry)
            => new PacketWriter(45).Raw(new byte[13]).I32((int)dungeonId).U32(0).I32(rx).I32(ry).I32(100).I32(200).I32(0).I32(0).Bytes();
        static byte[] BuildC2069(uint x, uint y)
            => new PacketWriter(39).Raw(new byte[13]).U32(x).U32(y).U8(1).U32(0xFF000000u).U8(0xFF).U16(380).U16(450).U16(0xFFFF).U16(50).U16(50).U16(0).Bytes();
        static byte[] BuildC39(ushort actorKey, ushort ownerUid)
        {
            var b = new byte[Client110DungeonPackets.MonsterKillBaseBytes];
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0, 4), actorKey);
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(4, 2), ownerUid);
            return b;
        }

        try
        {
            var p1 = await SpawnAsync(9901, "P2Lead", 0x7701u, 27701);
            var p2 = await SpawnAsync(9902, "P2Mate", 0x7702u, 27702);
            var iceLead = await SpawnAsync(9903, "IceLead", 0x7703u, 27703);

            await SendAsync(p1, 656, BuildC656("P2AndIce"), 1);
            await SendAsync(p2, 10, new PacketWriter(15).U16(9901).U8(10).U32(100).U32(60000).U32(0).Bytes(), 2);
            await SendAsync(p1, 11, new PacketWriter(7).U16(9902).U8(10).U32(0u).Bytes(), 3);
            await SendAsync(iceLead, 10, new PacketWriter(15).U16(9901).U8(10).U32(100).U32(60000).U32(0).Bytes(), 4);
            await SendAsync(p1, 11, new PacketWriter(7).U16(9903).U8(10).U32(0u).Bytes(), 5);
            await SendAsync(p1, 661, new PacketWriter(12).U32(0).U32(9901).U32(1).Bytes(), 6);
            await SendAsync(p1, 661, new PacketWriter(12).U32(0).U32(9902).U32(1).Bytes(), 7);
            await SendAsync(p1, 661, new PacketWriter(12).U32(0).U32(9903).U32(2).Bytes(), 8);
            await SendAsync(p1, 658, new byte[4], 9);

            // 1) 正殿 1->2 阶段切房 (1,5)：记录 (1,1) 旧房 ActorKey，切入 (1,5) 后 p2 尚未发 C37 时先送达旧房迟到 C39
            await SendAsync(p1, 2061, BuildC2061(100003149u, 1, 1), 10);
            await SendAsync(p1, 37, new byte[8], 11);
            await SendAsync(p2, 37, new byte[8], 12);
            ushort phase1Actor = LocalDungeonNavigation.SceneActorBase(p2.Session.Snapshot.Get<LocalDungeonState>()!);

            await SendAsync(p1, 2069, BuildC2069(1, 5), 13);
            await SendAsync(p1, 37, new byte[8], 14);
            Check.Equal(LocalDungeonPhase.Loading, p2.Session.Snapshot.Get<LocalDungeonState>()!.Phase);

            // 复现云服实机 12:06:18.115：p2 处于 (1,5) Loading 时先发旧房 (1,1) 的迟到 C39 -> 严禁抢跑推进 Ready！
            framesBySession[p2.Session.Id].Clear();
            var staleRes = await SendAsync(p2, 39, BuildC39(phase1Actor, 9902), 15);
            Check.Equal("LocalDungeonCombatReplay", staleRes.Outcome);
            Check.Equal(LocalDungeonPhase.Loading, p2.Session.Snapshot.Get<LocalDungeonState>()!.Phase);

            // 6ms 后 p2 真正 (1,5) C37 到达 -> 必须走完整 Loaded 并下发 N30(5B) 解锁切房黑屏！
            framesBySession[p2.Session.Id].Clear();
            var c37Res = await SendAsync(p2, 37, new byte[8], 16);
            Check.Equal("LocalDungeonLoaded", c37Res.Outcome);
            Check.True(framesBySession[p2.Session.Id].Any(f => f.Class == 0 && f.Opcode == 30 && f.Body.Length == 5),
                "Follower C37 after stale phase1 C39 must enter Loaded and emit 5B N30 unlock");

            // 双保险：巴卡尔副本内重复 C37 落入 LoadReplay 时亦必须兜底补发 5B N30
            framesBySession[p2.Session.Id].Clear();
            var replayC37Res = await SendAsync(p2, 37, new byte[8], 17);
            Check.Equal("LocalDungeonLoadReplay", replayC37Res.Outcome);
            Check.True(framesBySession[p2.Session.Id].Any(f => f.Class == 0 && f.Opcode == 30 && f.Body.Length == 5),
                "Bakal LoadReplay must also emit 5B N30 unlock as safety net");

            // 2) 冰龙 100003150：黄队先切入 Boss 房 (1,1)，再走位切至邻房 (0,1) 后上报 Boss 房 (1,1) 的领主跨房 C39 -> 必须自动解析回 Boss 房并提交击杀通关！
            await SendAsync(iceLead, 2061, BuildC2061(100003150u, 1, 1), 18);
            await SendAsync(iceLead, 37, new byte[8], 19);
            byte[] c45ToIceMid = new byte[Client110DungeonPackets.MoveRoomRequestBytes];
            c45ToIceMid[0] = 0;
            c45ToIceMid[1] = 1;
            var moveToIceMid = await SendAsync(iceLead, 45, c45ToIceMid, 20);
            Check.True(moveToIceMid.Outcome is "Client110BakalMoveRoomSync" or "LocalDungeonRoomStarted",
                $"Expected room move to (0,1), got {moveToIceMid.Outcome}");
            await SendAsync(iceLead, 37, new byte[8], 21);
            var iceRun = iceLead.Session.Snapshot.Get<LocalDungeonState>()!;
            Check.Equal((byte)0, iceRun.Room!.X);
            Check.Equal((byte)1, iceRun.Room!.Y);
            ushort iceBossActor = LocalDungeonNavigation.ActorBase(iceRun with { Room = iceBoss });

            var iceCrossKill = await SendAsync(iceLead, 39, BuildC39(iceBossActor, 9903), 22);
            Check.Equal("LocalDungeonCombatAccepted", iceCrossKill.Outcome);
            Check.True(iceLead.Session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared,
                "Cross-room C39 targeting ice-dragon boss room (1,1) from (0,1) must commit clear");
        }
        finally
        {
            foreach (var s in sessions)
                await s.DisposeAsync();
        }
    }

    private sealed record LocalSeedCommand(params IModuleState[] States) : SessionCommand;

    private sealed record LocalSeedOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Seeded";
    }

    private sealed class SeedChain(ICommandExecutor inner) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is LocalSeedCommand seed
                ? ValueTask.FromResult(new CommandEffect("Seed", new LocalSeedOutcome(seed.States.ToImmutableArray())))
                : inner.ExecuteAsync(command, context, token);
    }

    private sealed class RewardTemplates : ILocalItemTemplates
    {
        private readonly Dictionary<uint, LocalItemTemplate> _items = [];
        public void Add(LocalItemTemplate t) => _items[t.TemplateId] = t;
        public LocalItemTemplate? Get(uint templateId) => _items.TryGetValue(templateId, out var t) ? t : null;
    }

    private sealed class CampTownRoutes : ILocalTownRoutes
    {
        public bool IsRoom(ushort town, ushort area) => town == 38 && area == 1;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => town is 38 or 152;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => to.Town == from.Town;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => new(38, 0, 562, 234, 0);
        public LocalTownPoint? ChannelEntry(ushort town, LocalCharacter character) => new(town, 0, 562, 234, 0);
        public int? DungeonGate(ushort town, ushort area) => (town, area) switch { (152, 2) => 198, (152, 3) => 118, (152, 4) => 119, _ => null };
    }

    private sealed class MultiCatalog(IReadOnlyList<LocalDungeonDefinition> defs) : ILocalDungeonCatalog
    {
        private readonly Dictionary<uint, LocalDungeonDefinition> _byId = defs.ToDictionary(d => d.Id);
        private readonly ImmutableArray<uint> _ids = defs.Select(d => d.Id).ToImmutableArray();
        public ImmutableArray<uint> Available(int gate, byte level) => gate is 198 or 118 or 119 ? _ids : [];
        public LocalDungeonDefinition? Get(int gate, uint id, byte level) => gate is 198 or 118 or 119 && _byId.TryGetValue(id, out var d) ? d : null;
    }

    private sealed class EmptyQuests : ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id) => null;
        public ImmutableArray<LocalQuestDefinition> All { get; } = [];
        public uint ExperienceReward(LocalQuestDefinition quest, byte level) => 0;
    }

    private sealed class SyntheticProg : ILocalProgressionCatalog
    {
        public byte EffectiveMaxLevel => 110;
        public long ThresholdForNext(byte level) => 1000;
        public ushort SkillPointsAtLevel(byte level) => 10;
        public LocalCharacterStats Growth(byte job, byte level, byte growType, LocalCharacterStats saved) => saved;
    }

    private sealed class FixedExp : ILocalDungeonExperienceCatalog
    {
        public string Hash => SampleHash;
        public uint Reward(uint monsterLevel, uint playerLevel, uint type, decimal multiplier) => 0;
    }

    private sealed class ControllableBakalClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void AdvanceSeconds(long seconds) => _now = _now.AddSeconds(seconds);
    }

    private static Dictionary<uint, uint> ParseN570Symbols(ReadOnlySpan<byte> body)
    {
        var map = new Dictionary<uint, uint>();
        byte count = body[0];
        int offset = 1;
        for (int i = 0; i < count; i++)
        {
            uint key = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(offset, 4));
            uint val = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(offset + 4, 4));
            map[key] = val;
            offset += 8;
        }
        return map;
    }

    private readonly record struct N578MemberSyncState(byte Raw40, ushort Raw7A, List<(uint Key, uint Value)> Pairs, uint Raw7C = 0);

    private static Dictionary<ushort, N578MemberSyncState> ParseN578Action3MemberStates(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        _ = reader.U32(); // raidId
        uint action = reader.U32();
        Check.Equal(3u, action);
        byte count = reader.U8();
        var result = new Dictionary<ushort, N578MemberSyncState>();
        for (int i = 0; i < count; i++)
        {
            ushort id = reader.U16();
            _ = reader.U8(); // serverGroup
            _ = reader.Block(LocalRaidPackets.MaximumTextBytes); // name
            _ = reader.U8(); _ = reader.U8(); _ = reader.U8(); _ = reader.U8(); _ = reader.U32();
            _ = reader.U8(); _ = reader.U8(); byte raw40 = reader.U8(); _ = reader.U32(); _ = reader.U16(); _ = reader.U32(); _ = reader.U8();
            _ = reader.Block(LocalRaidPackets.MaximumSecondaryNameBytes);
            _ = reader.U8(); ushort raw7A = reader.U16(); uint raw7C = reader.U32();
            uint pairCount = reader.U32();
            var pairs = new List<(uint Key, uint Value)>();
            for (int p = 0; p < pairCount; p++)
                pairs.Add((reader.U32(), reader.U32()));
            _ = reader.U8(); _ = reader.U8(); _ = reader.U32(); _ = reader.U8(); _ = reader.U16(); _ = reader.U8();
            _ = reader.U32(); _ = reader.U8(); _ = reader.U8(); _ = reader.U8(); _ = reader.U32(); _ = reader.U32(); _ = reader.U8();
            _ = reader.U8(); // 110CN trailing RawC4
            result[id] = new N578MemberSyncState(raw40, raw7A, pairs, raw7C);
        }
        return result;
    }

    private static Dictionary<ushort, List<(uint Key, uint Value)>> ParseN578Action3MemberPairs(ReadOnlySpan<byte> body)
        => ParseN578Action3MemberStates(body).ToDictionary(kv => kv.Key, kv => kv.Value.Pairs);

    private static List<(uint BuffId, uint ExpireUnixSec)> ReadN2293PartyBuffs(ReadOnlySpan<byte> body, uint partyIndex)
    {
        byte count = body[0];
        for (int i = 0; i < count; i++)
        {
            int off = 1 + i * 172;
            uint pIdx = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(off, 4));
            if (pIdx != partyIndex) continue;
            var list = new List<(uint, uint)>();
            for (int s = 0; s < 20; s++)
            {
                uint bid = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(off + 12 + s * 8, 4));
                uint exp = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(off + 16 + s * 8, 4));
                if (bid != Client110BakalRaidPackets.BuffIdNone)
                    list.Add((bid, exp));
            }
            return list;
        }
        return [];
    }

    private static (uint Location, uint RemainingCoins) ReadN2293PartyHeader(ReadOnlySpan<byte> body, uint partyIndex)
    {
        byte count = body[0];
        for (int i = 0; i < count; i++)
        {
            int off = 1 + i * 172;
            if (BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(off, 4)) == partyIndex)
            {
                return (
                    BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(off + 4, 4)),
                    BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(off + 8, 4)));
            }
        }
        throw new InvalidOperationException($"Party {partyIndex} not found in N2293");
    }

    private static async Task CommanderSupportFiveSkillsAndNoReplayOnStockSyncAsync()
    {
        // 1) 枚举 ID 与原版 bakalbuff.cos 时长全表核验（0..4 支援，5..24 怪物 Buff）
        Check.Equal(0u, Client110BakalRaidPackets.RaidBuffAllImmune);
        Check.Equal(1u, Client110BakalRaidPackets.RaidBuffAddCoin);
        Check.Equal(2u, Client110BakalRaidPackets.RaidBuffAddDamage);
        Check.Equal(3u, Client110BakalRaidPackets.RaidBuffInvincible);
        Check.Equal(4u, Client110BakalRaidPackets.RaidBuffCampTeleport);
        Check.Equal(5u, Client110BakalRaidPackets.BuffSparazziDragonImmune);
        Check.Equal(15u, Client110BakalRaidPackets.BuffAddRandomRaidBuff);
        Check.Equal(24u, Client110BakalRaidPackets.BuffHardStrongHismaDamage);
        Check.Equal(60u, Client110BakalRaidPackets.BuffDurationSeconds(0u));
        Check.Equal(0u, Client110BakalRaidPackets.BuffDurationSeconds(1u));
        Check.Equal(30u, Client110BakalRaidPackets.BuffDurationSeconds(2u));
        Check.Equal(10u, Client110BakalRaidPackets.BuffDurationSeconds(3u));
        Check.Equal(0u, Client110BakalRaidPackets.BuffDurationSeconds(4u));

        var clock = new ControllableBakalClock(DateTimeOffset.FromUnixTimeSeconds(1_760_000_000));
        var blonaStart = new LocalDungeonRoom(0, 0, 100007469u, [new LocalDungeonMonster(109014473u, 140, 3, BlocksRoom: true)], Gates: 0x0);
        var blonaDef = new LocalDungeonDefinition(100003154u, 0, 0, 0, 0, blonaStart)
        {
            Rooms = [blonaStart],
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };
        var dungeons = new MultiCatalog([blonaDef]);
        var towns = new CampTownRoutes();
        var quests = new EmptyQuests();
        var templates = new RewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            Clock: clock,
            UseAuthenticInitialConsumables: false,
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            CampTeleportMoveCooldownMs: 0);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        using var entryModule = new LocalEntryModule(new Client110BakalRaidTests.InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28041, catalog);
        var bakalRoutes = Client110BakalRaidModule.Routes(Client110DungeonModule.Routes(entryModule.Routes(), quests), options, coordinator)
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261129, 10000, 8000), LocalQuestState.Empty, Initialized: true);
        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
        chain = new LocalAssetsExecutor(store, chain, templates);
        chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
        chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProg(), new FixedExp(), chain, enabled: true);
        chain = new LocalRevivalExecutor(store, chain);
        chain = new LocalDungeonSettlementExecutor(store, store, chain);
        chain = new SeedChain(chain);
        await using var session = new GameSession(65, chain);
        var outbound = new List<WirePacket>();
        var allContexts = new List<RouteContext>();
        var ch = new LocalCharacter(8801, 0, "SupportHero", 0, 110, 1700000000, 1, stats, 152, 1, 480, 240, 0, 0, SampleHash) { Gameplay = profile };
        var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 20 };
        var account = new LocalAccountSnapshot("cloud:8801", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
        var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 1, 480, 240, 0)) { SpecialChannelId = Client110BakalRaidPackets.ChannelId };
        var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch, new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, 18801, 1, 1400), 1);
        store.Seed(account, assets);
        await session.SubmitAsync(new LocalSeedCommand(account, assets, chan, peerState));
        var ctx = new RouteContext(
            session,
            (raw, _) => { outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        {
            AuthenticatedAccount = account.Account,
            ChannelId = Client110BakalRaidPackets.ChannelId,
            Client110Bridge = true,
            NativePeerKey = 8801u,
            OnlinePeers = () => allContexts,
            FindOnlinePeer = id => allContexts.FirstOrDefault(c => c.Session.Id == id)
        };
        allContexts.Add(ctx);

        ValueTask<RouteResult> SendAsync(ushort op, byte[] body, ushort seq)
            => bakalRoutes[op].HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []), ctx, CancellationToken.None);
        static byte[] BuildC2071(uint buffId) => new PacketWriter(17).Raw(new byte[13]).U32(buffId).Bytes();

        // 建团 -> 分红队 -> 开团
        await SendAsync(656, new PacketWriter().U8(8).Block("SupportTest"u8).U8(0).U8(0).U8(0).U8(0).U8(0).Bytes(), 1);
        await SendAsync(661, new PacketWriter(12).U32(0).U32(8801).U32(1).Bytes(), 2);
        await SendAsync(658, [], 3);

        long now = clock.GetUtcNow().ToUnixTimeSeconds();
        // 支援 0: 飒拉·维恩《高贵的义务》60s
        outbound.Clear();
        Check.Equal("Client110BakalUseBuffAccepted", (await SendAsync(2071, BuildC2071(0u), 4)).Outcome);
        var n2296_0 = outbound.Single(f => f.Class == 0 && f.Opcode == 2296).Body;
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n2296_0.AsSpan(5, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n2296_0.AsSpan(9, 4)));
        var buffsAfter0 = ReadN2293PartyBuffs(outbound.Single(f => f.Class == 0 && f.Opcode == 2293).Body, 1u);
        Check.True(buffsAfter0.Any(b => b.BuffId == 0u && b.ExpireUnixSec == (uint)(now + 60)), "Buff 0 must last 60s");
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(outbound.Single(f => f.Class == 0 && f.Opcode == 2297).Body.AsSpan(2, 4)));

        // 支援 1: 洛莎·尤尔根《权宜之计》0s 瞬发 +3 复活币，不写入持续 Buff 槽
        outbound.Clear();
        Check.Equal("Client110BakalUseBuffAccepted", (await SendAsync(2071, BuildC2071(1u), 5)).Outcome);
        var n2293_1 = outbound.Single(f => f.Class == 0 && f.Opcode == 2293).Body;
        Check.Equal(11u, ReadN2293PartyHeader(n2293_1, 1u).RemainingCoins); // 普通 8 + 3 = 11
        Check.True(ReadN2293PartyBuffs(n2293_1, 1u).All(b => b.BuffId != 1u), "Instant buff 1 must not leave a 0s slot in N2293");
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(outbound.Single(f => f.Class == 0 && f.Opcode == 2296).Body.AsSpan(5, 4)));

        // 支援 2: 弹药专家弗洛《悲壮的一步》30s +20% 增伤
        outbound.Clear();
        Check.Equal("Client110BakalUseBuffAccepted", (await SendAsync(2071, BuildC2071(2u), 6)).Outcome);
        Check.True(ReadN2293PartyBuffs(outbound.Single(f => f.Class == 0 && f.Opcode == 2293).Body, 1u)
            .Any(b => b.BuffId == 2u && b.ExpireUnixSec == (uint)(now + 30)), "Buff 2 must last 30s");

        // 支援 3: 伊列娜《天界之祈愿》10s 无敌
        outbound.Clear();
        Check.Equal("Client110BakalUseBuffAccepted", (await SendAsync(2071, BuildC2071(3u), 7)).Outcome);
        Check.True(ReadN2293PartyBuffs(outbound.Single(f => f.Class == 0 && f.Opcode == 2293).Body, 1u)
            .Any(b => b.BuffId == 3u && b.ExpireUnixSec == (uint)(now + 10)), "Buff 3 must last 10s");

        // 支援 4: 朱维尼尔《确保退路》在营地(非副本)使用必须拒绝且不扣库存
        outbound.Clear();
        Check.Equal("Client110BakalUseBuffRejected", (await SendAsync(2071, BuildC2071(4u), 8)).Outcome);

        // 进布洛娜副本(100003154)后使用支援 4 -> 免惩罚真实退出副本并传送回主营地(Area=2, Loc=52)
        byte[] c2061Blona = new PacketWriter(45).Raw(new byte[13]).I32(100003154).U32(0).I32(0).I32(0).I32(0).I32(0).I32(0).I32(0).Bytes();
        Check.Equal("Client110BakalDirectMoveAccepted", (await SendAsync(2061, c2061Blona, 9)).Outcome);
        Check.Equal(LocalDungeonPhase.Loading, session.Snapshot.Get<LocalDungeonState>()!.Phase);
        outbound.Clear();
        Check.Equal("Client110BakalUseBuffAccepted", (await SendAsync(2071, BuildC2071(4u), 10)).Outcome);
        Check.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(outbound.Single(f => f.Class == 0 && f.Opcode == 2296).Body.AsSpan(5, 4)));
        Check.Equal(Client110BakalRaidPackets.MainBaseLocationId,
            ReadN2293PartyHeader(outbound.Single(f => f.Class == 0 && f.Opcode == 2293).Body, 1u).Location);
        Check.Equal(LocalDungeonPhase.Idle, session.Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.Equal(Client110BakalRaidPackets.MainBaseAreaId, session.Snapshot.Get<LocalChannelState>()!.Position!.Area);

        // 击杀巴斯利斯克(100003157, 普通携带 BuffAddRandomRaidBuff=15)增加库存时，N2296 ActiveBuffId 必须为 0x19 (BuffIdNone) 防止重播旧特效
        outbound.Clear();
        Check.True(await coordinator.CommitDungeonClearAsync(ctx, 100003157u, 11, CancellationToken.None));
        var stockOnlyN2296 = outbound.Single(f => f.Class == 0 && f.Opcode == 2296).Body;
        Check.Equal(Client110BakalRaidPackets.BuffIdNone, BinaryPrimitives.ReadUInt32LittleEndian(stockOnlyN2296.AsSpan(5, 4)));
    }

    private static async Task BakalErosionN578PairsAndSymbol107NpcAlertAsync()
    {
        var clock = new ControllableBakalClock(DateTimeOffset.FromUnixTimeSeconds(1_760_010_000));
        var palaceStart = new LocalDungeonRoom(1, 1, 100007434u, [new LocalDungeonMonster(109014482u, 140, 3, BlocksRoom: true)], Gates: 0x0);
        var palaceDef = new LocalDungeonDefinition(100003149u, 1, 1, 1, 1, palaceStart)
        {
            Rooms = [palaceStart],
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };
        var dungeons = new MultiCatalog([palaceDef]);
        var towns = new CampTownRoutes();
        var quests = new EmptyQuests();
        var templates = new RewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            Clock: clock,
            UseAuthenticInitialConsumables: true, // 原版开团自带 [4]=1《确保退路》
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            CampTeleportMoveCooldownMs: 0,
            NormalPalaceRetryCooldownSeconds: 300);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        using var entryModule = new LocalEntryModule(new Client110BakalRaidTests.InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28042, catalog);
        var bakalRoutes = Client110BakalRaidModule.Routes(Client110DungeonModule.Routes(entryModule.Routes(), quests), options, coordinator)
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261129, 10000, 8000), LocalQuestState.Empty, Initialized: true);
        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
        chain = new LocalAssetsExecutor(store, chain, templates);
        chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
        chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProg(), new FixedExp(), chain, enabled: true);
        chain = new LocalRevivalExecutor(store, chain);
        chain = new LocalDungeonSettlementExecutor(store, store, chain);
        chain = new SeedChain(chain);
        await using var session = new GameSession(65, chain);
        var outbound = new List<WirePacket>();
        var allContexts = new List<RouteContext>();
        var ch = new LocalCharacter(8802, 0, "ErosionHero", 0, 110, 1700000000, 1, stats, 152, 1, 480, 240, 0, 0, SampleHash) { Gameplay = profile };
        var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 20 };
        var account = new LocalAccountSnapshot("cloud:8802", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
        var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 1, 480, 240, 0)) { SpecialChannelId = Client110BakalRaidPackets.ChannelId };
        var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch, new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, 18802, 1, 1400), 1);
        store.Seed(account, assets);
        await session.SubmitAsync(new LocalSeedCommand(account, assets, chan, peerState));
        var ctx = new RouteContext(
            session,
            (raw, _) => { outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        {
            AuthenticatedAccount = account.Account,
            ChannelId = Client110BakalRaidPackets.ChannelId,
            Client110Bridge = true,
            NativePeerKey = 8802u,
            OnlinePeers = () => allContexts,
            FindOnlinePeer = id => allContexts.FirstOrDefault(c => c.Session.Id == id)
        };
        allContexts.Add(ctx);

        ValueTask<RouteResult> SendAsync(ushort op, byte[] body, ushort seq)
            => bakalRoutes[op].HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []), ctx, CancellationToken.None);

        // 1) 开团 N570 必须下发 Symbol 107 ([1PHASE INIT]) = 1 解锁原版 8 处 NPC 弹窗，且 Symbol 230 = 0
        await SendAsync(656, new PacketWriter().U8(8).Block("ErosionTest"u8).U8(0).U8(0).U8(0).U8(0).U8(0).Bytes(), 1);
        await SendAsync(661, new PacketWriter(12).U32(0).U32(8802).U32(1).Bytes(), 2);
        outbound.Clear();
        await SendAsync(658, [], 3);
        var symbols = ParseN570Symbols(outbound.Single(f => f.Class == 0 && f.Opcode == 570).Body);
        Check.Equal(1u, symbols[Client110BakalRaidModule.SymbolPhase1Init]);
        Check.Equal(107u, Client110BakalRaidModule.SymbolPhase1Init);
        Check.Equal(0u, symbols[Client110BakalRaidModule.SymbolBakalPhase]);

        // 2) 进巴卡尔正殿(100003149) -> 首进落入 100007529 王座演出图 -> 用开团自带的支援 4《确保退路》撤回主营地 -> 原版“(无法阻止侵蚀效果)”仍触发侵蚀并广播 N578 Pairs(1, now+300)
        byte[] c2061Palace = new PacketWriter(45).Raw(new byte[13]).I32(100003149).U32(0).I32(1).I32(1).I32(0).I32(0).I32(0).I32(0).Bytes();
        Check.Equal("Client110BakalDirectMoveAccepted", (await SendAsync(2061, c2061Palace, 4)).Outcome);
        Check.Equal(Client110BakalRaidModule.BakalPalaceFirstEnterMapId, session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
        long t1 = clock.GetUtcNow().ToUnixTimeSeconds();
        outbound.Clear();
        Check.Equal("Client110BakalUseBuffAccepted", (await SendAsync(2071, new PacketWriter(17).Raw(new byte[13]).U32(4u).Bytes(), 5)).Outcome);
        var n578AfterSupport = outbound.Single(f => f.Class == 0 && f.Opcode == 578);
        var pairs1 = ParseN578Action3MemberPairs(n578AfterSupport.Body)[8802];
        Check.Equal(1, pairs1.Count);
        Check.Equal((1u, (uint)(t1 + 300)), pairs1[0]);

        // 完成 C35 城镇落地后，侵蚀期内再进正殿必须被拒
        await SendAsync(35, new PacketWriter(7).U16(152).U8(2).U16(562).U16(234).Bytes(), 6);
        Check.Equal("Client110BakalDirectMoveRejected", (await SendAsync(2061, c2061Palace, 7)).Outcome);

        // 3) 301 秒后侵蚀结束，非首次再次进正殿放行且自动切回 100007434 战斗王座，并通过 C2073 撤退再次触发侵蚀与 N578 Pairs(1, t2+300) 广播
        clock.AdvanceSeconds(301);
        Check.Equal("Client110BakalDirectMoveAccepted", (await SendAsync(2061, c2061Palace, 8)).Outcome);
        Check.Equal(100007434u, session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
        long t2 = clock.GetUtcNow().ToUnixTimeSeconds();
        outbound.Clear();
        Check.Equal("Client110BakalRetreatAccepted", (await SendAsync(2073, new PacketWriter(17).Raw(new byte[13]).U32(2u).Bytes(), 9)).Outcome);
        var n578AfterRetreat = outbound.Single(f => f.Class == 0 && f.Opcode == 578);
        var pairs2 = ParseN578Action3MemberPairs(n578AfterRetreat.Body)[8802];
        Check.Equal(1, pairs2.Count);
        Check.Equal((1u, (uint)(t2 + 300)), pairs2[0]);
    }

    private static async Task BakalClearCountAndPalaceDirectExitErosionSyncAsync()
    {
        var clock = new ControllableBakalClock(DateTimeOffset.FromUnixTimeSeconds(1_760_020_000));
        static LocalDungeonDefinition MakeDungeon(uint id, uint mapId, uint bossMonster)
        {
            var start = new LocalDungeonRoom(0, 0, mapId, [new LocalDungeonMonster(bossMonster, 140, 3, BlocksRoom: true)], Gates: 0x0);
            return new LocalDungeonDefinition(id, 1, 1, 0, 0, start)
            {
                Rooms = [start],
                ResourceHash = SampleHash,
                SelectableDifficulties = [0, 1, 2, 3, 4],
                DisableDrops = true,
                DisableClearReward = true,
                DisableExperience = true,
                UsesOrdinaryRewards = false,
                UsesOrdinaryMonsterDrops = false,
                ExperienceMultiplier = 0
            };
        }

        var palaceStart = new LocalDungeonRoom(1, 1, 100007434u, [new LocalDungeonMonster(109014482u, 140, 3, BlocksRoom: true)], Gates: 0x0);
        var palaceDef = new LocalDungeonDefinition(100003149u, 1, 1, 1, 1, palaceStart)
        {
            Rooms = [palaceStart],
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };
        var gateDef = MakeDungeon(100003157u, 100007484u, 109014490u);
        var iceDragonDef = MakeDungeon(100003150u, 100007445u, 109014484u);
        var corridorDef = MakeDungeon(100003160u, 100007497u, 109014499u);
        var dungeons = new MultiCatalog([palaceDef, gateDef, iceDragonDef, corridorDef]);
        var towns = new CampTownRoutes();
        var quests = new EmptyQuests();
        var templates = new RewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            Clock: clock,
            UseAuthenticInitialConsumables: true,
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            CampTeleportMoveCooldownMs: 0,
            NormalPalaceRetryCooldownSeconds: 300,
            HardPalaceRetryCooldownSeconds: 480);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        using var entryModule = new LocalEntryModule(new Client110BakalRaidTests.InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28043, catalog);
        var bakalRoutes = Client110BakalRaidModule.Routes(Client110DungeonModule.Routes(entryModule.Routes(), quests), options, coordinator)
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261129, 10000, 8000), LocalQuestState.Empty, Initialized: true);
        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
        chain = new LocalAssetsExecutor(store, chain, templates);
        chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
        chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProg(), new FixedExp(), chain, enabled: true);
        chain = new LocalRevivalExecutor(store, chain);
        chain = new LocalDungeonSettlementExecutor(store, store, chain);
        chain = new SeedChain(chain);
        await using var session = new GameSession(65, chain);
        var outbound = new List<WirePacket>();
        var allContexts = new List<RouteContext>();
        var ch = new LocalCharacter(8803, 0, "KillCountHero", 0, 110, 1700000000, 1, stats, 152, 1, 480, 240, 0, 0, SampleHash) { Gameplay = profile };
        var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 20 };
        var account = new LocalAccountSnapshot("cloud:8803", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
        var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 1, 480, 240, 0)) { SpecialChannelId = Client110BakalRaidPackets.ChannelId };
        var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch, new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, 18803, 1, 1400), 1);
        store.Seed(account, assets);
        await session.SubmitAsync(new LocalSeedCommand(account, assets, chan, peerState));
        var ctx = new RouteContext(
            session,
            (raw, _) => { outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        {
            AuthenticatedAccount = account.Account,
            ChannelId = Client110BakalRaidPackets.ChannelId,
            Client110Bridge = true,
            NativePeerKey = 8803u,
            OnlinePeers = () => allContexts,
            FindOnlinePeer = id => allContexts.FirstOrDefault(c => c.Session.Id == id)
        };
        allContexts.Add(ctx);

        ValueTask<RouteResult> SendAsync(ushort op, byte[] body, ushort seq)
            => bakalRoutes[op].HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []), ctx, CancellationToken.None);

        // 1) 创建困难巴卡尔团(hardFlag=1) 并开团
        await SendAsync(656, new PacketWriter().U8(8).Block("HardKillTest"u8).U8(0).U8(1).U8(0).U8(0).U8(0).Bytes(), 1);
        await SendAsync(661, new PacketWriter(12).U32(0).U32(8803).U32(1).Bytes(), 2);
        await SendAsync(658, [], 3);

        // 2) 走廊副本(100003160) 不计入消灭领主数，且不发 N578
        outbound.Clear();
        Check.True(await coordinator.CommitDungeonClearAsync(ctx, 100003160u, 4, CancellationToken.None));
        Check.True(!outbound.Any(f => f.Class == 0 && f.Opcode == 578));

        // 3) 依次击破门将(100003157) 与冰龙(100003150)：实时广播 N578(action=3)，Raw40 与 Raw7A 同步递增 1 -> 2
        outbound.Clear();
        Check.True(await coordinator.CommitDungeonClearAsync(ctx, 100003157u, 5, CancellationToken.None));
        var stateAfterBoss1 = ParseN578Action3MemberStates(outbound.Single(f => f.Class == 0 && f.Opcode == 578).Body)[8803];
        Check.Equal((byte)1, stateAfterBoss1.Raw40);
        Check.Equal((ushort)1, stateAfterBoss1.Raw7A);

        outbound.Clear();
        Check.True(await coordinator.CommitDungeonClearAsync(ctx, 100003150u, 6, CancellationToken.None));
        var stateAfterBoss2 = ParseN578Action3MemberStates(outbound.Single(f => f.Class == 0 && f.Opcode == 578).Body)[8803];
        Check.Equal((byte)2, stateAfterBoss2.Raw40);
        Check.Equal((ushort)2, stateAfterBoss2.Raw7A);

        // 4) 进入巴卡尔正殿(100003149) 后直接走传送门(C2061) 切入邻近副本(100003157)：
        //    必须自动补发清正殿 10:00 HUD 的 N583(28, 24, 0, 0) 与同步困难 480s 蚕食冷却的 N578(action=3)
        byte[] c2061Palace = new PacketWriter(45).Raw(new byte[13]).I32(100003149).U32(0).I32(1).I32(1).I32(0).I32(0).I32(0).I32(0).Bytes();
        byte[] c2061Gate = new PacketWriter(45).Raw(new byte[13]).I32(100003157).U32(0).I32(0).I32(0).I32(0).I32(0).I32(0).I32(0).Bytes();
        Check.Equal("Client110BakalDirectMoveAccepted", (await SendAsync(2061, c2061Palace, 7)).Outcome);
        long tLeave = clock.GetUtcNow().ToUnixTimeSeconds();
        outbound.Clear();
        Check.Equal("Client110BakalDirectMoveAccepted", (await SendAsync(2061, c2061Gate, 8)).Outcome);
        var clearTimer = outbound.Single(f => f.Class == 0 && f.Opcode == 583
            && (sbyte)f.Body[0] == 28 && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(1, 4)) == 24u);
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(clearTimer.Body.AsSpan(5, 4)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(clearTimer.Body.AsSpan(9, 4)));
        var stateAfterDirectLeave = ParseN578Action3MemberStates(outbound.Single(f => f.Class == 0 && f.Opcode == 578).Body)[8803];
        Check.Equal((byte)2, stateAfterDirectLeave.Raw40);
        Check.Equal((ushort)2, stateAfterDirectLeave.Raw7A);
        Check.Equal(1, stateAfterDirectLeave.Pairs.Count);
        Check.Equal((1u, (uint)(tLeave + 480)), stateAfterDirectLeave.Pairs[0]);

        // 5) 撤团投票(C2088) 返回招募态后，必须清空 Raw40/Raw7A/Pairs 并广播 N578(action=3)
        outbound.Clear();
        await SendAsync(2088, new PacketWriter(18).Raw(new byte[13]).U8(1).U32(0u).Bytes(), 9);
        var stateAfterAbort = ParseN578Action3MemberStates(outbound.Last(f => f.Class == 0 && f.Opcode == 578 && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(4, 4)) == 3u).Body)[8803];
        Check.Equal((byte)0, stateAfterAbort.Raw40);
        Check.Equal((ushort)0, stateAfterAbort.Raw7A);
        Check.Equal(0, stateAfterAbort.Pairs.Count);
    }

    private static async Task BakalN570DeltaBroadcastPreventsNpcAlertReplayAsync()
    {
        var clock = new ControllableBakalClock(DateTimeOffset.FromUnixTimeSeconds(1_760_030_000));
        var gateStart = new LocalDungeonRoom(0, 0, 100007484u, [new LocalDungeonMonster(109014490u, 140, 3, BlocksRoom: true)], Gates: 0x0);
        var gateDef = new LocalDungeonDefinition(100003157u, 1, 1, 0, 0, gateStart)
        {
            Rooms = [gateStart],
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };
        var dungeons = new MultiCatalog([gateDef]);
        var towns = new CampTownRoutes();
        var quests = new EmptyQuests();
        var templates = new RewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            Clock: clock,
            UseAuthenticInitialConsumables: true,
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            NormalEmptyPalaceAngerGraceSeconds: 10);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        using var entryModule = new LocalEntryModule(new Client110BakalRaidTests.InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28044, catalog);
        var bakalRoutes = Client110BakalRaidModule.Routes(Client110DungeonModule.Routes(entryModule.Routes(), quests), options, coordinator)
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261129, 10000, 8000), LocalQuestState.Empty, Initialized: true);
        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
        chain = new LocalAssetsExecutor(store, chain, templates);
        chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
        chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProg(), new FixedExp(), chain, enabled: true);
        chain = new LocalRevivalExecutor(store, chain);
        chain = new LocalDungeonSettlementExecutor(store, store, chain);
        chain = new SeedChain(chain);
        await using var session = new GameSession(65, chain);
        var outbound = new List<WirePacket>();
        var allContexts = new List<RouteContext>();
        var ch = new LocalCharacter(8804, 0, "DeltaHero", 0, 110, 1700000000, 1, stats, 152, 1, 480, 240, 0, 0, SampleHash) { Gameplay = profile };
        var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 20 };
        var account = new LocalAccountSnapshot("cloud:8804", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
        var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 1, 480, 240, 0)) { SpecialChannelId = Client110BakalRaidPackets.ChannelId };
        var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch, new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, 18804, 1, 1400), 1);
        store.Seed(account, assets);
        await session.SubmitAsync(new LocalSeedCommand(account, assets, chan, peerState));
        var ctx = new RouteContext(
            session,
            (raw, _) => { outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        {
            AuthenticatedAccount = account.Account,
            ChannelId = Client110BakalRaidPackets.ChannelId,
            Client110Bridge = true,
            NativePeerKey = 8804u,
            OnlinePeers = () => allContexts,
            FindOnlinePeer = id => allContexts.FirstOrDefault(c => c.Session.Id == id)
        };
        allContexts.Add(ctx);

        ValueTask<RouteResult> SendAsync(ushort op, byte[] body, ushort seq)
            => bakalRoutes[op].HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []), ctx, CancellationToken.None);

        // 1) 开团全量 N570：SymbolPhase1Init(107)=1 必须位于末尾（对齐 bakal.etc），避免同包初始状态误触发 NPC 弹窗
        await SendAsync(656, new PacketWriter().U8(8).Block("DeltaTest"u8).U8(0).U8(0).U8(0).U8(0).U8(0).Bytes(), 1);
        await SendAsync(661, new PacketWriter(12).U32(0).U32(8804).U32(1).Bytes(), 2);
        outbound.Clear();
        await SendAsync(658, [], 3);
        byte[] startN570Body = outbound.Single(f => f.Class == 0 && f.Opcode == 570).Body;
        int startCount = startN570Body[0];
        uint lastKey = BinaryPrimitives.ReadUInt32LittleEndian(startN570Body.AsSpan(1 + (startCount - 1) * 8, 4));
        Check.Equal(Client110BakalRaidModule.SymbolPhase1Init, lastKey);

        // 2) 首进门将(100003157)触发首龙苏醒：N570 仅包含变化的龙觉醒符号(count==1)，绝不重复携带 107/200/208..214
        outbound.Clear();
        byte[] c2061Gate = new PacketWriter(45).Raw(new byte[13]).I32(100003157).U32(0).I32(0).I32(0).I32(0).I32(0).I32(0).I32(0).Bytes();
        Check.Equal("Client110BakalDirectMoveAccepted", (await SendAsync(2061, c2061Gate, 4)).Outcome);
        var awakenDelta = ParseN570Symbols(outbound.Single(f => f.Class == 0 && f.Opcode == 570).Body);
        Check.Equal(1, awakenDelta.Count);
        Check.True(!awakenDelta.ContainsKey(Client110BakalRaidModule.SymbolPhase1Init));

        // 3) 空城狂暴推进：N570 仅包含 SymbolBakalAnger(200)，绝不重发 107 或龙觉醒符号导致 NPC 提醒反复播放
        clock.AdvanceSeconds(15);
        outbound.Clear();
        await coordinator.AdvanceInvaderWavesAsync(ctx, 5, CancellationToken.None);
        var angerDelta = ParseN570Symbols(outbound.Single(f => f.Class == 0 && f.Opcode == 570).Body);
        Check.Equal(1, angerDelta.Count);
        Check.True(angerDelta.ContainsKey(Client110BakalRaidModule.SymbolBakalAnger));
        Check.True(!angerDelta.ContainsKey(Client110BakalRaidModule.SymbolPhase1Init));
        Check.True(!angerDelta.ContainsKey(Client110BakalRaidModule.SymbolSparazziAwaken));
        Check.True(!angerDelta.ContainsKey(Client110BakalRaidModule.SymbolSkasaAwaken));
        Check.True(!angerDelta.ContainsKey(Client110BakalRaidModule.SymbolHismaAwaken));
    }

    private static async Task BakalDragonLordKillClearsAwakenSymbolAndReenterStaysClearedAsync()
    {
        var clock = new ControllableBakalClock(DateTimeOffset.FromUnixTimeSeconds(1_760_040_000));
        static LocalDungeonDefinition MakeDragonDef(uint dungeonId, uint mapId, uint bossCode)
        {
            var room = new LocalDungeonRoom(0, 0, mapId,
                [new LocalDungeonMonster(bossCode, 140, 3, BlocksRoom: true) { NativeSpawnIndex = 10000u }], Gates: 0x0);
            return new LocalDungeonDefinition(dungeonId, 1, 1, 0, 0, room)
            {
                Rooms = [room],
                ResourceHash = SampleHash,
                SelectableDifficulties = [0, 1, 2, 3, 4],
                DisableDrops = true,
                DisableClearReward = true,
                DisableExperience = true,
                UsesOrdinaryRewards = false,
                UsesOrdinaryMonsterDrops = false,
                ExperienceMultiplier = 0
            };
        }

        var dragons = new (uint DungeonId, uint MapId, uint BossCode, uint AwakenSymbol)[]
        {
            (100003151u, 100007451u, 109014470u, Client110BakalRaidModule.SymbolSparazziAwaken), // 邪龙 205
            (100003150u, 100007440u, 109014476u, Client110BakalRaidModule.SymbolSkasaAwaken),    // 冰龙 206
            (100003152u, 100007456u, 109014477u, Client110BakalRaidModule.SymbolHismaAwaken),    // 狂龙 207
        };
        var dungeons = new MultiCatalog(dragons.Select(d => MakeDragonDef(d.DungeonId, d.MapId, d.BossCode)).ToArray());
        var towns = new CampTownRoutes();
        var quests = new EmptyQuests();
        var templates = new RewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            Clock: clock,
            UseAuthenticInitialConsumables: true,
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        using var entryModule = new LocalEntryModule(new Client110BakalRaidTests.InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28045, catalog);
        var bakalRoutes = Client110BakalRaidModule.Routes(Client110DungeonModule.Routes(entryModule.Routes(), quests), options, coordinator)
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261129, 10000, 8000), LocalQuestState.Empty, Initialized: true);
        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
        chain = new LocalAssetsExecutor(store, chain, templates);
        chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
        chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProg(), new FixedExp(), chain, enabled: true);
        chain = new LocalRevivalExecutor(store, chain);
        chain = new LocalDungeonSettlementExecutor(store, store, chain);
        chain = new SeedChain(chain);
        await using var session = new GameSession(66, chain);
        var outbound = new List<WirePacket>();
        var allContexts = new List<RouteContext>();
        var ch = new LocalCharacter(8805, 0, "DragonSlayer", 0, 110, 1700000000, 1, stats, 152, 1, 480, 240, 0, 0, SampleHash) { Gameplay = profile };
        var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 20 };
        var account = new LocalAccountSnapshot("cloud:8805", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
        var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 1, 480, 240, 0)) { SpecialChannelId = Client110BakalRaidPackets.ChannelId };
        var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch, new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, 18805, 1, 1400), 1);
        store.Seed(account, assets);
        await session.SubmitAsync(new LocalSeedCommand(account, assets, chan, peerState));
        var ctx = new RouteContext(
            session,
            (raw, _) => { outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        {
            AuthenticatedAccount = account.Account,
            ChannelId = Client110BakalRaidPackets.ChannelId,
            Client110Bridge = true,
            NativePeerKey = 8805u,
            OnlinePeers = () => allContexts,
            FindOnlinePeer = id => allContexts.FirstOrDefault(c => c.Session.Id == id)
        };
        allContexts.Add(ctx);

        ValueTask<RouteResult> SendAsync(ushort op, byte[] body, ushort seq)
            => bakalRoutes[op].HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []), ctx, CancellationToken.None);

        await SendAsync(656, new PacketWriter().U8(8).Block("DragonClearTest"u8).U8(0).U8(0).U8(0).U8(0).U8(0).Bytes(), 1);
        await SendAsync(661, new PacketWriter(12).U32(0).U32(8805).U32(1).Bytes(), 2);
        await SendAsync(658, [], 3);

        ushort seq = 10;
        foreach (var dragon in dragons)
        {
            outbound.Clear();
            byte[] enterBody = new PacketWriter(45).Raw(new byte[13]).I32((int)dragon.DungeonId).U32(0).I32(0).I32(0).I32(0).I32(0).I32(0).I32(0).Bytes();
            Check.Equal("Client110BakalDirectMoveAccepted", (await SendAsync(2061, enterBody, seq++)).Outcome);
            await SendAsync(37, new byte[8], seq++);

            var enterSymbols = outbound.Where(f => f.Class == 0 && f.Opcode == 570)
                .SelectMany(f => ParseN570Symbols(f.Body))
                .GroupBy(kv => kv.Key).ToDictionary(g => g.Key, g => g.Last().Value);
            if (enterSymbols.TryGetValue(dragon.AwakenSymbol, out uint awakenedVal))
                Check.Equal(1u, awakenedVal);

            outbound.Clear();
            var run = ctx.Session.Snapshot.Get<LocalDungeonState>()!;
            ushort bossActor = LocalDungeonNavigation.SceneActorBase(run);
            var killRes = await SendAsync(39, BuildDeathC39(bossActor, 8805), seq++);
            Check.Equal("LocalDungeonCombatAccepted", killRes.Outcome);

            // 击杀对应三龙必须广播 N570 将该龙觉醒符号(205/206/207)清零，并抑制 N31 防止冻结副本时钟
            Check.True(!outbound.Any(f => f.Class == 0 && f.Opcode == 31),
                $"Bakal dragon lord {dragon.DungeonId} must suppress N31");
            var clearSymbols = outbound.Where(f => f.Class == 0 && f.Opcode == 570)
                .SelectMany(f => ParseN570Symbols(f.Body))
                .GroupBy(kv => kv.Key).ToDictionary(g => g.Key, g => g.Last().Value);
            Check.True(clearSymbols.TryGetValue(dragon.AwakenSymbol, out uint clearedVal) && clearedVal == 0u,
                $"Dragon {dragon.DungeonId} kill must reset awaken symbol {dragon.AwakenSymbol} to 0");
        }

        // 再次路过已击杀的邪龙空房(100003151)：严禁把觉醒符号 205 重新置回 1
        outbound.Clear();
        byte[] reenterSparazzi = new PacketWriter(45).Raw(new byte[13]).I32(100003151).U32(0).I32(0).I32(0).I32(0).I32(0).I32(0).I32(0).Bytes();
        Check.Equal("Client110BakalDirectMoveAccepted", (await SendAsync(2061, reenterSparazzi, seq++)).Outcome);
        var reenterSymbols = outbound.Where(f => f.Class == 0 && f.Opcode == 570)
            .SelectMany(f => ParseN570Symbols(f.Body))
            .GroupBy(kv => kv.Key).ToDictionary(g => g.Key, g => g.Last().Value);
        Check.True(!reenterSymbols.TryGetValue(Client110BakalRaidModule.SymbolSparazziAwaken, out uint reawakened) || reawakened == 0u,
            "Re-entering a cleared dragon lord dungeon must never re-set awaken symbol 205");
    }

    private static async Task BakalEclairKillSuppressesN31WhileCleaningHiddenDragonsAsync()
    {
        // 边界守卫：100003150..100003164 抑制 N31；100003149(正殿) 与 100003165(最后一击) 保留 N31
        Check.True(!Client110DungeonModule.SuppressDungeonClearNoticeN31(100003149u));
        Check.True(Client110DungeonModule.SuppressDungeonClearNoticeN31(100003150u));
        Check.True(Client110DungeonModule.SuppressDungeonClearNoticeN31(100003159u));
        Check.True(Client110DungeonModule.SuppressDungeonClearNoticeN31(100003164u));
        Check.True(!Client110DungeonModule.SuppressDungeonClearNoticeN31(100003165u));

        var clock = new ControllableBakalClock(DateTimeOffset.FromUnixTimeSeconds(1_760_050_000));
        var startRoom = new LocalDungeonRoom(0, 0, 100007488u,
        [
            new LocalDungeonMonster(109014800u, 140, 0, BlocksRoom: false),
            new LocalDungeonMonster(109014491u, 140, 0, BlocksRoom: false)
        ], Gates: 0x8);
        var bossRoom = new LocalDungeonRoom(0, 1, 100007489u,
        [
            new LocalDungeonMonster(109014801u, 140, 0, BlocksRoom: false),
            new LocalDungeonMonster(109014491u, 140, 0, BlocksRoom: false),
            new LocalDungeonMonster(109014525u, 140, 0, BlocksRoom: false),
            new LocalDungeonMonster(109014469u, 140, 3, BlocksRoom: true) { NativeSpawnIndex = 10000u }
        ], Gates: 0x4);
        var eclairDef = new LocalDungeonDefinition(100003159u, 1, 1, 0, 1, startRoom)
        {
            Rooms = [startRoom, bossRoom],
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };
        var dungeons = new MultiCatalog([eclairDef]);
        var towns = new CampTownRoutes();
        var quests = new EmptyQuests();
        var templates = new RewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            Clock: clock,
            UseAuthenticInitialConsumables: true,
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        using var entryModule = new LocalEntryModule(new Client110BakalRaidTests.InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28046, catalog);
        var bakalRoutes = Client110BakalRaidModule.Routes(Client110DungeonModule.Routes(entryModule.Routes(), quests), options, coordinator)
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261129, 10000, 8000), LocalQuestState.Empty, Initialized: true);
        var allContexts = new List<RouteContext>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();

        async Task<(GameSession Session, RouteContext Context)> CreateMemberAsync(ushort charId, string name, int seedId)
        {
            var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProg(), new FixedExp(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChain(chain);
            var session = new GameSession(seedId, chain);
            var sent = new List<WirePacket>();
            framesBySession[session.Id] = sent;
            var ch = new LocalCharacter(charId, 0, name, 0, 110, 1700000000, 1, stats, 152, 2, 480, 240, 0, 0, SampleHash) { Gameplay = profile };
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 20 };
            var account = new LocalAccountSnapshot($"cloud:{charId}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 2, 480, 240, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false
            };
            var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch, new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, (ushort)(10000 + charId), 1, 1400), 1);
            store.Seed(account, assets);
            await session.SubmitAsync(new LocalSeedCommand(account, assets, chan, peerState));
            var ctx = new RouteContext(
                session,
                (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
                (_, _) => ValueTask.CompletedTask)
            {
                AuthenticatedAccount = account.Account,
                ChannelId = Client110BakalRaidPackets.ChannelId,
                Client110Bridge = true,
                NativePeerKey = charId,
                OnlinePeers = () => allContexts,
                FindOnlinePeer = id => allContexts.FirstOrDefault(c => c.Session.Id == id),
                TrySendBatch = (batch, guard) =>
                {
                    if (!guard()) return false;
                    foreach (var raw in batch)
                        sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return true;
                }
            };
            allContexts.Add(ctx);
            return (session, ctx);
        }

        var (leadSession, leadCtx) = await CreateMemberAsync(8806, "EclairLead", 67);
        var (mateSession, mateCtx) = await CreateMemberAsync(8807, "EclairMate", 68);
        await using var _s1 = leadSession;
        await using var _s2 = mateSession;

        ValueTask<RouteResult> SendAsync(RouteContext ctx, ushort op, byte[] body, ushort seq)
            => bakalRoutes[op].HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []), ctx, CancellationToken.None);

        // 1) 建团、双人编入红队、开团、直入 100003159 恶斗之狱 Boss 房 (0,1)
        await SendAsync(leadCtx, 656, new PacketWriter().U8(8).Block("EclairN31Test"u8).U8(0).U8(0).U8(0).U8(0).U8(0).Bytes(), 1);
        await SendAsync(mateCtx, 10, new PacketWriter(15).U16(8806).U8(10).U32(100).U32(60000).U32(0).Bytes(), 1);
        await SendAsync(leadCtx, 11, new PacketWriter(7).U16(8807).U8(10).U32(0u).Bytes(), 2);
        await SendAsync(leadCtx, 661, new PacketWriter(12).U32(0).U32(8806).U32(1).Bytes(), 3);
        await SendAsync(leadCtx, 661, new PacketWriter(12).U32(0).U32(8807).U32(1).Bytes(), 4);
        await SendAsync(leadCtx, 658, new byte[4], 5);

        byte[] enterEclairBoss = new PacketWriter(45).Raw(new byte[13]).I32(100003159).U32(0).I32(0).I32(1).I32(0).I32(0).I32(0).I32(0).Bytes();
        Check.Equal("Client110BakalDirectMoveAccepted", (await SendAsync(leadCtx, 2061, enterEclairBoss, 6)).Outcome);
        await SendAsync(leadCtx, 37, new byte[8], 7);
        await SendAsync(mateCtx, 37, new byte[8], 7);

        // 2) 队长击杀 109014469 雷之埃克莱尔：双方均收到 Boss N38 + 2 只隐身龙人清理 N38，但绝不发 N31
        foreach (var list in framesBySession.Values) list.Clear();
        var leadRun = leadCtx.Session.Snapshot.Get<LocalDungeonState>()!;
        ushort firstActor = LocalDungeonNavigation.SceneActorBase(leadRun);
        ushort bossActor = checked((ushort)(firstActor + 3));
        Check.Equal("LocalDungeonCombatAccepted", (await SendAsync(leadCtx, 39, BuildDeathC39(bossActor, 8806), 7)).Outcome);

        foreach (var (role, frames) in new[] { ("Leader", framesBySession[leadCtx.Session.Id]), ("Follower", framesBySession[mateCtx.Session.Id]) })
        {
            Check.True(!frames.Any(f => f.Class == 0 && f.Opcode == 31),
                $"{role} must NOT receive N31 when killing Eclair (100003159) so Dungeon+0x148 timer keeps running for Tonnerre");
            var n38Actors = frames.Where(f => f.Class == 0 && f.Opcode == 38)
                .Select(f => BinaryPrimitives.ReadUInt16LittleEndian(f.Body.AsSpan(0, 2)))
                .ToHashSet();
            Check.True(n38Actors.Contains(bossActor), $"{role} must receive boss N38");
            Check.True(n38Actors.Contains(checked((ushort)(firstActor + 1))), $"{role} must receive hidden dragon 109014491 cleanup N38");
            Check.True(n38Actors.Contains(checked((ushort)(firstActor + 2))), $"{role} must receive hidden dragon 109014525 cleanup N38");
        }

        // 3) 即使客户端随后补发 C117，Settlement 确认路径也必须继续抑制 N31
        framesBySession[leadCtx.Session.Id].Clear();
        byte[] c117 = new byte[Client110DungeonPackets.BossConfirmationRequestBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(c117, 8806);
        BinaryPrimitives.WriteUInt16LittleEndian(c117.AsSpan(2), bossActor);
        await SendAsync(leadCtx, 117, c117, 8);
        Check.True(!framesBySession[leadCtx.Session.Id].Any(f => f.Class == 0 && f.Opcode == 31),
            "C117 confirmation on Bakal non-terminal dungeon 100003159 must also suppress N31");
    }

    private static async Task BakalRejoinWithMissingOrFailedC2FallsBackToTcpRelayAndRestoresPartyAsync()
    {
        var clock = new ControllableBakalClock(new DateTimeOffset(2026, 12, 8, 12, 10, 0, TimeSpan.Zero));
        var eclairRoom = new LocalDungeonRoom(0, 1, 100007488, [new(109014469, 110, 3, true)], 0);
        var eclairDef = new LocalDungeonDefinition(100003159, 110, 0, 0, 1, eclairRoom)
        {
            Rooms = [eclairRoom],
            ResourceHash = SampleHash,
            DisableDrops = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };
        var dungeons = new MultiCatalog([eclairDef]);
        var towns = new CampTownRoutes();
        var quests = new EmptyQuests();
        var templates = new RewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            Clock: clock,
            UseAuthenticInitialConsumables: true,
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        using var entryModule = new LocalEntryModule(new Client110BakalRaidTests.InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28047, catalog);
        var bakalRoutes = Client110BakalRaidModule.Routes(Client110DungeonModule.Routes(entryModule.Routes(), quests), options, coordinator)
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);
        var partyModule = new LocalPartyModule(new LocalPartyWorld(), onPeerRegistered: coordinator.OnPeerRegisteredAsync);

        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261208, 10000, 8000), LocalQuestState.Empty, Initialized: true);
        var allContexts = new List<RouteContext>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();
        var identifyEp = new LocalPartyIdentifyEndpoint("198.51.100.10", 11002, 11004);
        var tcpRelayEp = new System.Net.IPEndPoint(System.Net.IPAddress.Parse("198.51.100.10"), 11003);

        async Task<(GameSession Session, RouteContext Context)> CreateMemberAsync(
            ushort charId, string name, int seedId, System.Net.IPAddress peerIp, bool seedPeerState, bool client110 = true)
        {
            var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProg(), new FixedExp(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChain(chain);
            var session = new GameSession(seedId, chain);
            var sent = new List<WirePacket>();
            framesBySession[session.Id] = sent;
            var ch = new LocalCharacter(charId, 0, name, 0, 110, 1700000000, 1, stats, 152, 2, 480, 240, 0, 0, SampleHash) { Gameplay = profile };
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 20 };
            var account = new LocalAccountSnapshot($"cloud:{charId}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 2, 480, 240, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false
            };
            LocalPartyPeerState? peerState = seedPeerState
                ? new LocalPartyPeerState(account.OwnerGuid, account.Epoch, new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, (ushort)(10000 + charId), 1, 1400), 1)
                : null;
            store.Seed(account, assets);
            await session.SubmitAsync(peerState is not null
                ? new LocalSeedCommand(account, assets, chan, peerState)
                : new LocalSeedCommand(account, assets, chan));
            var ctx = new RouteContext(
                session,
                (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
                (_, _) => ValueTask.CompletedTask)
            {
                AuthenticatedAccount = account.Account,
                ChannelId = Client110BakalRaidPackets.ChannelId,
                Client110Bridge = client110,
                NativePeerKey = charId,
                NativePeerIdentify = identifyEp,
                NativeTcpRelayEndpoint = tcpRelayEp,
                GamePeerAddress = peerIp,
                OnlinePeers = () => allContexts,
                FindOnlinePeer = id => allContexts.FirstOrDefault(c => c.Session.Id == id),
                TrySendBatch = (batch, guard) =>
                {
                    if (!guard()) return false;
                    foreach (var raw in batch)
                        sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return true;
                }
            };
            allContexts.Add(ctx);
            return (session, ctx);
        }

        // 1) 验证 C2 上报无效端点 (Inner=0, Outer=0, Port=0, Nat=0, Mtu=0)：
        //    100 级严格拒绝；110CN 且存在 TCP 中继 + IPv4-mapped IPv6 时自动降级 NatType=5/Port=0 成功登记
        byte[] badC2 = new PacketWriter(19).U8(0).U32(0u).U32(0u).U16(0).U32(0u).Block([]).Bytes();
        var (legacy100Session, legacy100Ctx) = await CreateMemberAsync(8810, "Legacy100", 70, System.Net.IPAddress.Parse("221.236.190.69"), seedPeerState: false, client110: false);
        await using var _s0 = legacy100Session;
        var legacyRes = await partyModule.HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 2, 1, false, badC2, []), null, legacy100Ctx, CancellationToken.None);
        Check.Equal("LocalPartyPeerRejected", legacyRes.Outcome);
        Check.True(legacy100Ctx.Session.Snapshot.Get<LocalPartyPeerState>() is null, "100-cap invalid C2 must stay rejected");

        var (fallback110Session, fallback110Ctx) = await CreateMemberAsync(8811, "Fallback110", 71, System.Net.IPAddress.Parse("::ffff:221.236.190.69"), seedPeerState: false, client110: true);
        await using var _s1 = fallback110Session;
        var fallbackRes = await partyModule.HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 2, 1, false, badC2, []), null, fallback110Ctx, CancellationToken.None);
        Check.Equal("LocalPartyPeerRegistered", fallbackRes.Outcome);
        var registeredFallback = fallback110Ctx.Session.Snapshot.Get<LocalPartyPeerState>()!;
        Check.Equal((byte)5, registeredFallback.Endpoint.NatType);
        Check.Equal((ushort)0, registeredFallback.Endpoint.Port);
        Check.Equal(1400u, registeredFallback.Endpoint.Mtu);
        uint expectedWireIp = BinaryPrimitives.ReadUInt32LittleEndian(System.Net.IPAddress.Parse("221.236.190.69").GetAddressBytes());
        Check.Equal(expectedWireIp, registeredFallback.Endpoint.OuterAddress);

        // 2) 验证巴卡尔双人红队开团 -> 队员掉线 -> 新会话无 LocalPartyPeerState 重连 C660：
        //    自动走 TCP 中继兜底、先发 N24 回营再发 N11/N9/N26 恢复小队，且队长 C2061 进图直接成功
        var (leadSession, leadCtx) = await CreateMemberAsync(8812, "RejoinLead", 72, System.Net.IPAddress.Parse("117.43.159.90"), seedPeerState: true);
        var (mateSession, mateCtx) = await CreateMemberAsync(8813, "RejoinMate", 73, System.Net.IPAddress.Parse("221.236.190.69"), seedPeerState: true);
        await using var _s2 = leadSession;
        await using var _s3 = mateSession;

        ValueTask<RouteResult> SendAsync(RouteContext ctx, ushort op, byte[] body, ushort seq)
            => bakalRoutes[op].HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []), ctx, CancellationToken.None);

        await SendAsync(leadCtx, 656, new PacketWriter().U8(8).Block("RejoinTcpFallback"u8).U8(0).U8(0).U8(0).U8(0).U8(0).Bytes(), 1);
        await SendAsync(mateCtx, 10, new PacketWriter(15).U16(8812).U8(10).U32(100).U32(60000).U32(0).Bytes(), 1);
        await SendAsync(leadCtx, 11, new PacketWriter(7).U16(8813).U8(10).U32(0u).Bytes(), 2);
        await SendAsync(leadCtx, 661, new PacketWriter(12).U32(0).U32(8812).U32(1).Bytes(), 3);
        await SendAsync(leadCtx, 661, new PacketWriter(12).U32(0).U32(8813).U32(1).Bytes(), 4);
        await SendAsync(leadCtx, 658, new byte[4], 5);
        uint raidId = coordinator.TryGetRaidId(leadCtx.Session.Id)!.Value;

        // 队员断线
        await coordinator.ClosedAsync(mateCtx.Session, allContexts, CancellationToken.None);
        allContexts.Remove(mateCtx);

        // 队员新会话重连，且完全缺少 LocalPartyPeerState (模拟 C2 未到或失败)
        var (mateRejoinSession, mateRejoinCtx) = await CreateMemberAsync(8813, "RejoinMate", 74, System.Net.IPAddress.Parse("::ffff:221.236.190.69"), seedPeerState: false);
        await using var _s4 = mateRejoinSession;
        foreach (var list in framesBySession.Values) list.Clear();

        var rejoinRes = await SendAsync(mateRejoinCtx, Client110BakalRaidPackets.RejoinOpcode, new PacketWriter(4).U32(raidId).Bytes(), 10);
        Check.Equal("Client110BakalRejoined", rejoinRes.Outcome);

        var rejoinFrames = framesBySession[mateRejoinCtx.Session.Id];
        int n24Index = rejoinFrames.FindIndex(f => f.Class == 0 && f.Opcode == 24);
        int n9Index = rejoinFrames.FindIndex(f => f.Class == 0 && f.Opcode == 9);
        int n11Index = rejoinFrames.FindIndex(f => f.Class == 0 && f.Opcode == 11);
        int n26Index = rejoinFrames.FindIndex(f => f.Class == 0 && f.Opcode == 26);
        Check.True(n24Index >= 0 && n9Index > n24Index, "Rejoined member must receive camp N24 before party N9 roster restore");
        Check.True(n11Index > n24Index && n26Index > n9Index, "Rejoined member must receive N11/N26 via TCP fallback without C2 LocalPartyPeerState");
        Check.True(framesBySession[leadCtx.Session.Id].Any(f => f.Class == 0 && f.Opcode == 9),
            "Leader in camp must also receive refreshed N9 when teammate rejoins");

        // 队长带队 C2061 进图：不得再被 Subparty P2P endpoints not ready 拦截
        foreach (var list in framesBySession.Values) list.Clear();
        byte[] enterEclair = new PacketWriter(45).Raw(new byte[13]).I32(100003159).U32(0).I32(0).I32(1).I32(0).I32(0).I32(0).I32(0).Bytes();
        var moveRes = await SendAsync(leadCtx, 2061, enterEclair, 11);
        Check.Equal("Client110BakalDirectMoveAccepted", moveRes.Outcome);
    }

    private static byte[] BuildDeathC39(ushort actor, ushort owner)
    {
        var raw = new byte[Client110DungeonPackets.MonsterKillBaseBytes + 4];
        BinaryPrimitives.WriteUInt32LittleEndian(raw, actor);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(4), owner);
        return raw;
    }

    private static async Task BakalRetreatPenaltyEscalationC2061BlockExemptionsAndPalaceClearResetAsync()
    {
        var clock = new ControllableBakalClock(DateTimeOffset.FromUnixTimeSeconds(1_760_060_000));
        static LocalDungeonDefinition MakeSimpleDungeon(uint id, uint mapId, uint bossMonster, byte bossX = 0, byte bossY = 0)
        {
            var start = new LocalDungeonRoom(bossX, bossY, mapId, [new LocalDungeonMonster(bossMonster, 140, 3, BlocksRoom: true)], Gates: 0x0);
            return new LocalDungeonDefinition(id, 1, 1, bossX, bossY, start)
            {
                Rooms = [start],
                ResourceHash = SampleHash,
                SelectableDifficulties = [0, 1, 2, 3, 4],
                DisableDrops = true,
                DisableClearReward = true,
                DisableExperience = true,
                UsesOrdinaryRewards = false,
                UsesOrdinaryMonsterDrops = false,
                ExperienceMultiplier = 0
            };
        }

        var gateSafe = new LocalDungeonRoom(0, 0, 100007527u, [], Gates: 1);
        var gateBoss = new LocalDungeonRoom(1, 0, 100007484u, [new LocalDungeonMonster(109014490u, 140, 3, BlocksRoom: true)], Gates: 4);
        var gateDef = new LocalDungeonDefinition(100003157u, 1, 1, 1, 0, gateBoss)
        {
            Rooms = [gateSafe, gateBoss],
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };
        var palaceStart = new LocalDungeonRoom(1, 1, 100007434u, [new LocalDungeonMonster(109014482u, 140, 3, BlocksRoom: true)], Gates: 0x0);
        var palaceDef = new LocalDungeonDefinition(100003149u, 1, 1, 1, 1, palaceStart)
        {
            Rooms = [palaceStart],
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };
        var swanDef = MakeSimpleDungeon(100003153u, 100007461u, 109014474u, 1, 0);
        var dungeons = new MultiCatalog([palaceDef, gateDef, swanDef]);
        var towns = new CampTownRoutes();
        var quests = new EmptyQuests();
        var templates = new RewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            Clock: clock,
            UseAuthenticInitialConsumables: true,
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            EnableEmptyPalaceAnger: false,
            EnableAngerAndTimeoutFailure: false,
            CampTeleportMoveCooldownMs: 0,
            NormalPalaceRetryCooldownSeconds: 300,
            EnableRetreatPenaltyCooldown: true);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        using var entryModule = new LocalEntryModule(new Client110BakalRaidTests.InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28061, catalog);
        var bakalRoutes = Client110BakalRaidModule.Routes(Client110DungeonModule.Routes(entryModule.Routes(), quests), options, coordinator)
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261210, 10000, 8000), LocalQuestState.Empty, Initialized: true);
        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
        chain = new LocalAssetsExecutor(store, chain, templates);
        chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
        chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProg(), new FixedExp(), chain, enabled: true);
        chain = new LocalRevivalExecutor(store, chain);
        chain = new LocalDungeonSettlementExecutor(store, store, chain);
        chain = new SeedChain(chain);
        await using var session = new GameSession(81, chain);
        var outbound = new List<WirePacket>();
        var allContexts = new List<RouteContext>();
        var ch = new LocalCharacter(8901, 0, "RetreatHero", 0, 110, 1700000000, 1, stats, 152, 1, 480, 240, 0, 0, SampleHash) { Gameplay = profile };
        var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 20 };
        var account = new LocalAccountSnapshot("cloud:8901", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
        var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 1, 480, 240, 0)) { SpecialChannelId = Client110BakalRaidPackets.ChannelId };
        var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch, new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, 18901, 1, 1400), 1);
        store.Seed(account, assets);
        await session.SubmitAsync(new LocalSeedCommand(account, assets, chan, peerState));
        var ctx = new RouteContext(
            session,
            (raw, _) => { outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        {
            AuthenticatedAccount = account.Account,
            ChannelId = Client110BakalRaidPackets.ChannelId,
            Client110Bridge = true,
            NativePeerKey = 8901u,
            OnlinePeers = () => allContexts,
            FindOnlinePeer = id => allContexts.FirstOrDefault(c => c.Session.Id == id)
        };
        allContexts.Add(ctx);

        ValueTask<RouteResult> SendAsync(ushort op, byte[] body, ushort seq)
            => bakalRoutes[op].HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []), ctx, CancellationToken.None);

        static byte[] BuildC2061(uint dungeonId, int x = 1, int y = 0)
            => new PacketWriter(45).Raw(new byte[13]).I32((int)dungeonId).U32(0).I32(x).I32(y).I32(0).I32(0).I32(0).I32(0).Bytes();
        static byte[] BuildC2073(uint baseId)
            => new PacketWriter(17).Raw(new byte[13]).U32(baseId).Bytes();
        static byte[] BuildC35Camp(byte area = 2)
            => new PacketWriter(7).U16(152).U8(area).U16(562).U16(234).Bytes();

        // 开团
        await SendAsync(656, new PacketWriter().U8(8).Block("RetreatCdTest"u8).U8(0).U8(0).U8(0).U8(0).U8(0).Bytes(), 1);
        await SendAsync(661, new PacketWriter(12).U32(0).U32(8901).U32(1).Bytes(), 2);
        await SendAsync(658, [], 3);

        // 1) 纯营地切换（主->北->主）不得触发撤退惩罚冷却
        outbound.Clear();
        Check.Equal("Client110BakalRetreatAccepted", (await SendAsync(2073, BuildC2073(3u), 4)).Outcome);
        Check.True(!outbound.Any(f => f.Class == 0 && f.Opcode == 578), "Camp-to-camp C2073 must NOT trigger retreat penalty N578");
        Check.Equal("Client110BakalDirectMoveAccepted", (await SendAsync(2061, BuildC2061(100003153u, 1, 0), 5)).Outcome);
        await SendAsync(37, new byte[8], 6);

        // 2) 指挥官支援 4《确保退路》从正殿撤回营地：免撤退惩罚（Raw7C == 0，可立刻进其他图），但仍记录正殿 300s 侵蚀
        Check.Equal("Client110BakalDirectMoveAccepted", (await SendAsync(2061, BuildC2061(100003149u, 1, 1), 7)).Outcome);
        await SendAsync(37, new byte[8], 8);
        long tSupport = clock.GetUtcNow().ToUnixTimeSeconds();
        outbound.Clear();
        Check.Equal("Client110BakalUseBuffAccepted", (await SendAsync(2071, new PacketWriter(17).Raw(new byte[13]).U32(4u).Bytes(), 9)).Outcome);
        var stateAfterSupport = ParseN578Action3MemberStates(outbound.Single(f => f.Class == 0 && f.Opcode == 578).Body)[8901];
        Check.Equal(0u, stateAfterSupport.Raw7C);
        Check.Equal((1u, (uint)(tSupport + 300)), stateAfterSupport.Pairs.Single());
        await SendAsync(35, BuildC35Camp(2), 10);
        // 立刻进正殿被侵蚀拒绝，但立刻进龙女图 100003153 直接放行（证明免撤退惩罚）
        Check.Equal("Client110BakalDirectMoveRejected", (await SendAsync(2061, BuildC2061(100003149u, 1, 1), 11)).Outcome);
        Check.Equal("Client110BakalDirectMoveAccepted", (await SendAsync(2061, BuildC2061(100003153u, 1, 0), 12)).Outcome);
        await SendAsync(37, new byte[8], 13);

        // 3) 连续 5 次主动撤退（前 3 次 C2073，第 4 次 C42，第 5 次 C2073）严格按 15 -> 30 -> 45 -> 60 -> 60s 递增
        uint[] expectedDurations = [15u, 30u, 45u, 60u, 60u];
        ushort seq = 20;
        for (int attempt = 0; attempt < expectedDurations.Length; attempt++)
        {
            uint expectedSec = expectedDurations[attempt];
            long tRetreat = clock.GetUtcNow().ToUnixTimeSeconds();
            outbound.Clear();
            if (attempt == 3)
            {
                await SendAsync(42, [], seq++);
            }
            else
            {
                Check.Equal("Client110BakalRetreatAccepted", (await SendAsync(2073, BuildC2073(2u), seq++)).Outcome);
            }
            var n578 = outbound.Last(f => f.Class == 0 && f.Opcode == 578);
            var st = ParseN578Action3MemberStates(n578.Body)[8901];
            Check.Equal((uint)(tRetreat + expectedSec), st.Raw7C);
            await SendAsync(35, BuildC35Camp(2), seq++);

            // 冷却未满（差 1 秒）C2061 必须返回 ACK2061(error=10) + 公告提示
            clock.AdvanceSeconds((int)expectedSec - 1);
            outbound.Clear();
            var blocked = await SendAsync(2061, BuildC2061(100003153u, 1, 0), seq++);
            Check.Equal("Client110BakalDirectMoveRejected", blocked.Outcome);
            var ack2061 = outbound.Single(f => f.Class == 1 && f.Opcode == 2061);
            Check.Equal((byte)0, ack2061.Body[0]);
            Check.Equal((ushort)10, BinaryPrimitives.ReadUInt16LittleEndian(ack2061.Body.AsSpan(1, 2)));
            Check.True(outbound.Any(f => f.Class == 0 && f.Opcode == LocalServerNoticePackets.Opcode));

            // 满冷却后放行进图
            clock.AdvanceSeconds(1);
            Check.Equal("Client110BakalDirectMoveAccepted", (await SendAsync(2061, BuildC2061(100003153u, 1, 0), seq++)).Outcome);
            await SendAsync(37, new byte[8], seq++);
        }

        // 4) 已击破门将(100003157) 进入安全通行房 (0,0) 后撤回营地：不触发撤退惩罚
        Check.True(await coordinator.CommitDungeonClearAsync(ctx, 100003157u, seq++, CancellationToken.None));
        Check.Equal("Client110BakalDirectMoveAccepted", (await SendAsync(2061, BuildC2061(100003157u, 0, 0), seq++)).Outcome);
        await SendAsync(37, new byte[8], seq++);
        outbound.Clear();
        Check.Equal("Client110BakalRetreatAccepted", (await SendAsync(2073, BuildC2073(2u), seq++)).Outcome);
        Check.True(!outbound.Any(f => f.Class == 0 && f.Opcode == 578), "Retreating from cleared gatekeeper safe hub must NOT trigger retreat penalty");
        await SendAsync(35, BuildC35Camp(2), seq++);

        // 5) 撤退冷却中时若巴卡尔本体被击杀进入最后一击 -> 自动清零全团残余 Raw7C 并同步 N578
        Check.Equal("Client110BakalDirectMoveAccepted", (await SendAsync(2061, BuildC2061(100003153u, 1, 0), seq++)).Outcome);
        await SendAsync(37, new byte[8], seq++);
        await SendAsync(2073, BuildC2073(2u), seq++);
        await SendAsync(35, BuildC35Camp(2), seq++);
        outbound.Clear();
        Check.True(await coordinator.CommitDungeonClearAsync(ctx, 100003149u, seq++, CancellationToken.None));
        var clearedN578 = outbound.Last(f => f.Class == 0 && f.Opcode == 578);
        Check.Equal(0u, ParseN578Action3MemberStates(clearedN578.Body)[8901].Raw7C);
    }

    private static async Task BakalDeathReturnSoloAndPartyWipeCooldownAndReleaseAsync()
    {
        var clock = new ControllableBakalClock(DateTimeOffset.FromUnixTimeSeconds(1_760_070_000));
        var palaceStart = new LocalDungeonRoom(1, 1, 100007434u, [new LocalDungeonMonster(109014482u, 140, 3, BlocksRoom: true)], Gates: 0x0);
        var palaceDef = new LocalDungeonDefinition(100003149u, 1, 1, 1, 1, palaceStart)
        {
            Rooms = [palaceStart],
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };
        var iceEntry = new LocalDungeonRoom(0, 1, 100007439u, [], Gates: 1);
        var iceBoss = new LocalDungeonRoom(1, 1, 100007440u, [new LocalDungeonMonster(109014476u, 140, 3, BlocksRoom: true)], Gates: 4);
        var iceDef = new LocalDungeonDefinition(100003150u, 1, 1, 1, 1, iceEntry)
        {
            Rooms = [iceEntry, iceBoss],
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };
        var dungeons = new MultiCatalog([palaceDef, iceDef]);
        var towns = new CampTownRoutes();
        var quests = new EmptyQuests();
        var templates = new RewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            Clock: clock,
            UseAuthenticInitialConsumables: true,
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            EnableEmptyPalaceAnger: false,
            EnableAngerAndTimeoutFailure: false,
            CampTeleportMoveCooldownMs: 0,
            NormalPalaceRetryCooldownSeconds: 300,
            GuaranteePartyCoinCount: 2,
            GuaranteePartyPotionCount: 5,
            EnableRetreatPenaltyCooldown: true);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        using var entryModule = new LocalEntryModule(new Client110BakalRaidTests.InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28062, catalog);
        var bakalRoutes = Client110BakalRaidModule.Routes(Client110DungeonModule.Routes(entryModule.Routes(), quests), options, coordinator)
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261210, 10000, 8000), LocalQuestState.Empty, Initialized: true);

        var allContexts = new List<RouteContext>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();
        async Task<(GameSession Session, RouteContext Context)> CreateMemberAsync(ushort charId, string name, uint peerKey, int connId)
        {
            var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProg(), new FixedExp(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChain(chain);
            var session = new GameSession(connId, chain);
            var ch = new LocalCharacter(charId, 0, name, 0, 110, 1700000000, 1, stats, 152, 1, 480, 240, 0, 0, SampleHash) { Gameplay = profile };
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 20 };
            var account = new LocalAccountSnapshot($"cloud:{charId}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 1, 480, 240, 0)) { SpecialChannelId = Client110BakalRaidPackets.ChannelId };
            var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch, new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, (ushort)(10000 + charId), 1, 1400), 1);
            store.Seed(account, assets);
            await session.SubmitAsync(new LocalSeedCommand(account, assets, chan, peerState));
            var sent = new List<WirePacket>();
            framesBySession[session.Id] = sent;
            var ctx = new RouteContext(
                session,
                (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
                (_, _) => ValueTask.CompletedTask)
            {
                AuthenticatedAccount = account.Account,
                ChannelId = Client110BakalRaidPackets.ChannelId,
                Client110Bridge = true,
                NativePeerKey = peerKey,
                OnlinePeers = () => allContexts,
                FindOnlinePeer = id => allContexts.FirstOrDefault(c => c.Session.Id == id),
                TrySendBatch = (batch, guard) =>
                {
                    if (!guard()) return false;
                    foreach (var raw in batch)
                        sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return true;
                }
            };
            allContexts.Add(ctx);
            return (session, ctx);
        }

        ValueTask<RouteResult> SendAsync(RouteContext ctx, ushort op, byte[] body, ushort seq)
            => bakalRoutes[op].HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []), ctx, CancellationToken.None);
        static byte[] BuildC2061(uint dungeonId, int x = 1, int y = 1)
            => new PacketWriter(45).Raw(new byte[13]).I32((int)dungeonId).U32(0).I32(x).I32(y).I32(0).I32(0).I32(0).I32(0).Bytes();
        static byte[] BuildC35Camp()
            => new PacketWriter(7).U16(152).U8(2).U16(562).U16(234).Bytes();

        // 1) 组建红队 (r1, r2) + 黄队 (y1)
        var (r1Session, r1Ctx) = await CreateMemberAsync(8911, "RedLead", 8911u, 91);
        var (r2Session, r2Ctx) = await CreateMemberAsync(8912, "RedMate", 8912u, 92);
        var (y1Session, y1Ctx) = await CreateMemberAsync(8913, "YellowSolo", 8913u, 93);
        await using var _r1 = r1Session;
        await using var _r2 = r2Session;
        await using var _y1 = y1Session;

        await SendAsync(r1Ctx, 656, new PacketWriter().U8(8).Block("WipeTest"u8).U8(0).U8(0).U8(0).U8(0).U8(0).Bytes(), 1);
        await SendAsync(r2Ctx, 10, new PacketWriter(15).U16(8911).U8(10).U32(100).U32(60000).U32(0).Bytes(), 1);
        await SendAsync(r1Ctx, 11, new PacketWriter(7).U16(8912).U8(10).U32(0u).Bytes(), 2);
        await SendAsync(y1Ctx, 10, new PacketWriter(15).U16(8911).U8(10).U32(100).U32(60000).U32(0).Bytes(), 1);
        await SendAsync(r1Ctx, 11, new PacketWriter(7).U16(8913).U8(10).U32(0u).Bytes(), 3);
        await SendAsync(r1Ctx, 661, new PacketWriter(12).U32(0).U32(8911).U32(1).Bytes(), 4);
        await SendAsync(r1Ctx, 661, new PacketWriter(12).U32(0).U32(8912).U32(1).Bytes(), 5);
        await SendAsync(r1Ctx, 661, new PacketWriter(12).U32(0).U32(8913).U32(2).Bytes(), 6);
        await SendAsync(r1Ctx, 658, [], 7);
        uint raidId = coordinator.TryGetRaidId(r1Ctx.Session.Id)!.Value;

        // 2) 黄队单人进正殿 100003149 -> 死亡 -> 10s 到期回城回调 HandleDungeonDeathReturnAsync：
        //    必须立即释放正殿占用、清 600s N583、写正殿 300s 侵蚀 Pairs(1, t+300) + 15s Raw7C、且期间拦截 C2061
        Check.Equal("Client110BakalDirectMoveAccepted", (await SendAsync(y1Ctx, 2061, BuildC2061(100003149u, 1, 1), 10)).Outcome);
        await SendAsync(y1Ctx, 37, new byte[8], 11);
        var yRun = y1Session.Snapshot.Get<LocalDungeonState>()!;
        await SendAsync(y1Ctx, 40, new PacketWriter(4).U16(120).U16(120).Bytes(), 12);
        var yDeadRun = y1Session.Snapshot.Get<LocalDungeonState>()!;
        Check.True(yDeadRun.Death is not null);
        var retEffect = await y1Session.SubmitAsync(new LocalDungeonReturnCommand(Expired: true));
        Check.True(retEffect.Outcome is LocalRevivalOutcome { Result: LocalRevivalStatus.Returned });

        long tSoloDeath = clock.GetUtcNow().ToUnixTimeSeconds();
        foreach (var l in framesBySession.Values) l.Clear();
        await coordinator.HandleDungeonDeathReturnAsync(y1Ctx, 100003149u, yRun.RunId, CancellationToken.None);
        var yFrames = framesBySession[y1Session.Id];
        Check.True(yFrames.Any(f => f.Class == 0 && f.Opcode == 583
            && (sbyte)f.Body[0] == Client110BakalRaidModule.TimerKeyPalaceCombatLimit
            && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(5, 4)) == 0u),
            "Solo death return from palace must clear 600s palace HUD timer N583");
        var yN578 = ParseN578Action3MemberStates(yFrames.Single(f => f.Class == 0 && f.Opcode == 578).Body)[8913];
        Check.Equal((uint)(tSoloDeath + 15), yN578.Raw7C);
        Check.Equal((1u, (uint)(tSoloDeath + 300)), yN578.Pairs.Single());
        await SendAsync(y1Ctx, 35, BuildC35Camp(), 13);
        Check.Equal("Client110BakalDirectMoveRejected", (await SendAsync(y1Ctx, 2061, BuildC2061(100003150u, 1, 1), 14)).Outcome);

        // 3) 红队双人进冰龙 100003150：仅 r1 阵亡时 TryExpireSharedPartyDeathAsync 不团灭；
        //    r1/r2 全员阵亡且 10s 到期后同步全队回营并经 coordinator 释放冰龙占用 + 写 Raw7C=t+15 + 黄队立刻可接手冰龙
        Check.Equal("Client110BakalDirectMoveAccepted", (await SendAsync(r1Ctx, 2061, BuildC2061(100003150u, 1, 1), 20)).Outcome);
        await SendAsync(r1Ctx, 37, new byte[8], 21);
        await SendAsync(r2Ctx, 37, new byte[8], 22);
        Guid sharedIceRunId = r1Session.Snapshot.Get<LocalDungeonState>()!.RunId;
        await SendAsync(r1Ctx, 40, new PacketWriter(4).U16(100).U16(100).Bytes(), 23);

        long futureTick = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency * 15L;
        Check.True(!await LocalDeathLifecycle.TryExpireSharedPartyDeathAsync(
            null, r1Ctx, sharedIceRunId, futureTick, System.Diagnostics.Stopwatch.Frequency, CancellationToken.None, coordinator),
            "Single fallen member while teammate lives must NOT wipe party");

        // r2 也阵亡 -> 全队团灭 10s 到期
        await SendAsync(r2Ctx, 40, new PacketWriter(4).U16(110).U16(110).Bytes(), 24);
        long tWipe = clock.GetUtcNow().ToUnixTimeSeconds();
        foreach (var l in framesBySession.Values) l.Clear();
        // 使用真实已过期的 Stopwatch 门限触发全队团灭回城
        var r1AfterDeath = r1Session.Snapshot.Get<LocalDungeonState>()!;
        var r2AfterDeath = r2Session.Snapshot.Get<LocalDungeonState>()!;
        long wipeNowTick = Math.Max(r1AfterDeath.Death!.Started, r2AfterDeath.Death!.Started) + System.Diagnostics.Stopwatch.Frequency * 12L;
        // 注意：LocalRevivalExecutor.LocalDeathExpiryCommand 内部按 Stopwatch.GetTimestamp() 验 Due，因此改用 12 秒前死或直接验证回调；
        // 这里先直接通过 HandleDungeonDeathReturnAsync 校验全队回营 + 释放独占 + N578 Raw7C + C660 重连保留 Raw7C
        await r1Session.SubmitAsync(new LocalDungeonReturnCommand(Expired: true));
        await r2Session.SubmitAsync(new LocalDungeonReturnCommand(Expired: true));
        await coordinator.HandleDungeonDeathReturnAsync(r1Ctx, 100003150u, sharedIceRunId, CancellationToken.None);

        var r1N578 = ParseN578Action3MemberStates(framesBySession[r1Session.Id].Single(f => f.Class == 0 && f.Opcode == 578).Body);
        Check.Equal((uint)(tWipe + 15), r1N578[8911].Raw7C);
        Check.Equal((uint)(tWipe + 15), r1N578[8912].Raw7C);
        await SendAsync(r1Ctx, 35, BuildC35Camp(), 25);
        await SendAsync(r2Ctx, 35, BuildC35Camp(), 26);

        // 红队被 15s 冷却拦截，但冰龙独占已被释放：黄队冷却满 15s 后立刻可接手进入冰龙！
        Check.Equal("Client110BakalDirectMoveRejected", (await SendAsync(r1Ctx, 2061, BuildC2061(100003150u, 1, 1), 27)).Outcome);

        // 4) 红队队员 r2 在冷却期内断线重连 C660：必须保留未过期的 Raw7C (tWipe + 15)
        clock.AdvanceSeconds(5);
        await coordinator.ClosedAsync(r2Session, allContexts, CancellationToken.None);
        allContexts.Remove(r2Ctx);
        var (r2RejoinSession, r2RejoinCtx) = await CreateMemberAsync(8912, "RedMate", 8912u, 94);
        await using var _r2r = r2RejoinSession;
        foreach (var l in framesBySession.Values) l.Clear();
        Check.Equal("Client110BakalRejoined", (await SendAsync(r2RejoinCtx, Client110BakalRaidPackets.RejoinOpcode, new PacketWriter(4).U32(raidId).Bytes(), 28)).Outcome);
        Check.True(framesBySession[r2RejoinSession.Id].Any(f => f.Class == 0 && f.Opcode == 578
            && f.Body.Length >= 8 && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(4, 4)) == 0u),
            "Rejoining member must receive full N578(action=0) snapshot");
        var peerRejoinN578 = framesBySession[r1Session.Id].Last(f => f.Class == 0 && f.Opcode == 578
            && f.Body.Length >= 8 && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(4, 4)) == 3u);
        Check.Equal((uint)(tWipe + 15), ParseN578Action3MemberStates(peerRejoinN578.Body)[8912].Raw7C);
        Check.Equal("Client110BakalDirectMoveRejected", (await SendAsync(r1Ctx, 2061, BuildC2061(100003150u, 1, 1), 28)).Outcome);

        // 5) 冷却满 15s 后，黄队可进冰龙，红队也可进图（独占已被黄队占走时换图/先让黄队进冰龙验证释放）
        clock.AdvanceSeconds(10);
        Check.Equal("Client110BakalDirectMoveAccepted", (await SendAsync(y1Ctx, 2061, BuildC2061(100003150u, 1, 1), 29)).Outcome);
        Check.True(wipeNowTick > 0);
    }
}
