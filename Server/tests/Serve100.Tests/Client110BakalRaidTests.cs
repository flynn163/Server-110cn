using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>
/// 110CN 机械崛起：巴卡尔攻坚战（RaidType=8, 频道 83, TownId=152, 17 图 100003149~100003165）全链路验证：
/// 1. Client110PacketCodec 巴卡尔全套 C2S 零填充裁剪往返（C656 +1B/255B标题、C662 +1B、C825、C1634、C1901、
///    C2069~C2071/C2073/C2088 跳过 13B 栈垃圾头、C2120 1B 无哑头）；
/// 2. 全部 5 处 100->110 共享攻坚差异与 11 个巴卡尔专属 S2C 精确字节布局断言；
/// 3. 单人巴卡尔攻坚战端到端完整闭环（建团->改团->搜索->开团->标记->增益->营地传送->血量->投票->击杀巴卡尔->翻牌->竞拍）；
/// 4. 严格门槛模式（StrictGates=true）与非频道 83 透传零副作用守卫。
/// </summary>
public static partial class Client110BakalRaidTests
{
    private static readonly string SampleHash = new('B', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN PacketCodec trims Bakal C656/C662/C825/C1634/C1901/C2069~C2088/C2120 padding and skips 13B header",
            CodecTrimsBakalC2SPadding);
        yield return ("110CN Bakal 5 shared raid diffs and 11 exclusive S2C notices match exact wire layouts",
            BakalWireLayoutsMatchExactSpecs);
        yield return ("110CN Bakal raid difficulty selects the normal or hard balance table on creation, update and start",
            BakalRaidDifficultySelectsBalanceTable);
        yield return ("110CN Bakal Raid (ch83, RaidType=8) solo end-to-end create->start->map->buff->camp->vote->clear->cards->auction",
            () => BakalSoloEndToEndFullLoop());
        string pvf = Environment.GetEnvironmentVariable("DNF110_PVF_PATH") ?? @"C:\Games\110CN\110CN\Script.pvf";
        string profile = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")
            ?? @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (File.Exists(pvf) && File.Exists(profile))
        {
            yield return ("110CN Bakal native PVF flip pools, smart weapons and delivery",
                () => NativeFlipRewards(pvf, profile));
            yield return ("110CN Bakal native monster buffs vary by spawn and match the hard raid board and clear grant",
                () => NativeMonsterBuffs(pvf, profile));
        }
        yield return ("110CN Bakal final auction timeout sends the result and closes the window",
            BakalFinalAuctionTimeoutSendsResultAndClose);
        yield return ("110CN Bakal Raid enforces strict gates when enabled and passes through non-Bakal channels untouched",
            BakalStrictGatesAndNonBakalPassThrough);
        yield return ("110CN Bakal Raid flip and auction rewards persist via system mail, push 188B N97+N99 idempotently and claim via C95",
            () => BakalFlipAndAuctionRewardsPersistViaSystemMailAndPush188N97());
        yield return ("110CN Bakal keeps earned flip rewards when the raid ends while the presentation is pending",
            () => BakalFlipAndAuctionRewardsPersistViaSystemMailAndPush188N97(disbandDuringPresentation: true));
        yield return ("110CN Bakal Raid full pipeline unlocks open-events/quests, syncs camp position on start/warp, and clears dungeon back to camp",
            BakalFullPipelineUnlockCampSyncDungeonAndReturn);
        yield return ("110CN Bakal Raid C2061 camp/cross-grid direct move, C2072 finish loading, C2073 in-dungeon retreat, and StateRaw=2/5 Ins map gate",
            BakalDirectMoveCampCrossGridRetreatAndStateGate);
        yield return ("110CN Bakal Raid N572=0 open gate, N570 dragon HP/init symbols, and 3-lane invader waves advancing to camps",
            BakalN572OpenN570DragonHpAndInvaderWaves);
        yield return ("110CN Bakal Raid N2294 monster buff slots match bakalmonster.cos and grant identical clear buffs",
            () => BakalMonsterBuffSlotsAndClearRewardMatch());
        yield return ("110CN Bakal Raid multi-party recruit (C10/C11/C883), 4-cap assign, N11->N9->N11->N26 P2P, C2061 co-op, camp isolation and disconnect handoff",
            BakalMultiPartyRecruitAssignP2pDirectMoveCampIsolationAndDisconnect);
        yield return ("110CN Bakal Raid plan-B multi-party C39/C45 sync, guards, exclusive entry, clear-return, auto-auction gold debit/dividend, respawn and anger/timeout fail",
            BakalPlanBMultiPartySyncGuardsAuctionRespawnAndFail);
        yield return ("110CN Bakal Raid audit-8: vote/fail camp return, auction grace, kick/leave cleanup, cleared auto-detach, revive cap, leader guards, empty-palace anger & C660 reconnect",
            BakalAudit8ItemsEndToEnd);
        yield return ("110CN Bakal Raid production GameplayRoutes chain (with outer LocalPlayerTradeModule): 15B C10 invite/apply, 32-bit fame N7, Mode0/Mode1 sync, 7B/9B C11 accept/decline, assign & start",
            BakalProductionRouteChainRecruitInviteApplyAcceptDeclineAndTradeIsolation);
        yield return ("110CN Bakal Raid 4-fixes: pre-start C36 camp gate, 3s countdown two-phase start, C2061 zero P2P reset, and teammate-attributed C39 kill -> C45 room clear",
            BakalFourFixesCampGateCountdownNoP2pResetAndTeammateKillMoveRoom);
        yield return ("110CN Bakal Raid regression: co-op C2061/C2072 N2/N3, bidirectional C45 N29+N36, corridor non-lock, (0,0) dead-room guard, C657 P2P/2-player, C42/C2073 guards, C654 HP lock & C1289/C1786/C2068",
            BakalCoopProjectionBidirectionalMoveDeadRoomLeaveRetreatHpLockAndSilentOpcodes);
        yield return ("110CN Bakal Raid regression: authentic CN mechanics (consumables, palace anger/600s kick/retry cd, 15/30/45/60s revive cd, 100003149->100003165 last blow, minimal clear count 2 & dragon awaken)",
            BakalAuthenticCnMechanicsDragonAwakenAngerPalaceLimitReviveCooldownLastBlowAndClearCount);
        yield return ("110CN Bakal Raid regression: multi-party N29 recipientSlot(0..3), bidirectional C2072/C37 N3, corridor invader N29 entity spawn, kill intercept & occupied-slot wave lock",
            BakalMultiPartyGateRecipientSlotBidirectionalN3AndInvaderRoomSpawnLock);
        yield return ("110CN Bakal Raid regression: solo party N26/slot0, N2309 countdown suppression, phase2 109014483, hard counter weapons, N583 timers, C2068->N2308 report & buff purge",
            BakalPhase2N583N2308CounterWeaponsSoloSlotAndBuffPurge);
        yield return ("110CN Bakal Raid Phase A party architecture: frozen slots, in-dungeon N26 handoff, reconnect camp rejoin, C121/C14/C10(kind=0)/C7, two-phase C2061 normalization, empty grace & pet growth safety",
            BakalPhaseAPartyArchitectureRegression);
        yield return ("110CN Bakal Raid gatekeeper C2069 after-move to (0,0) safe hub, settlement unlock, 870s cooldown safe-hub reentry & post-respawn battle reentry",
            BakalGatekeeperAfterMoveMapSafeHubAndRespawnReentryRegression);
        yield return ("110CN Bakal Raid palace dual-phase (100007529 first-enter cutscene, Symbol[230] 0->1 on C2069(1,5)), N2299 potion limit, N2293.+0x08 revive coins & individual map movement",
            BakalPalaceDualPhaseFirstEnterCutscenePotionsReviveAndIndividualMoveRegression);
        yield return ("110CN Bakal Raid real ticket N585 broadcast/auto-refresh, N576 disconnect ordering & cross-dungeon reconnect N2 Mode0 + N571/N585 snapshot",
            BakalEntryCostRealInventoryBroadcastN576DisconnectAndReconnectN2SnapshotRegression);
        yield return ("110CN Bakal Raid 5-fixes: chariot occupied-lock & C2070(flag=0) hp-carry/unblock, palace (1,1) cutscene, no revive cd, Client110PotionUsed N2299 & shared-RunId party wipe",
            BakalFiveFixesChariotPalaceRevivePotionAndSharedPartyDeathRegression);
        yield return ("110CN Bakal Raid member identity & reconnect fixes: Mode0 Set4b4 ServerGroup=1, SpecialLobby Loading->Ready C120 restore with N2309(0) + Area2 teleport, and C121 delegated party leader C2071 buff",
            BakalMemberClaimMode0ServerGroupTwoPhaseC120ReconnectN2309AndDelegatedLeaderRegression);
        yield return ("110CN Bakal Raid 4-bug fixes: C72/C2073 retreat preserves LocalTownRecovery & no premature N2/N120 + non-leader C72 reject, C2069(1,5) indiv peer-before-self N29+18B RoomExtension, ice dragon direct (1,1) boss room & C822 silent",
            BakalFourBugsRetreatTownRecoveryPhase2RoomExtIceDragonDirectAndC822Regression);
        yield return ("110CN Bakal Raid Plan-B revive: no 10s C41 lock in Bakal (normal dungeon unchanged), per-party coin pools, targeted RaidBuffAddCoin & guarantee 2 coins on camp/safe-hub",
            BakalPlanBReviveNo10sLockPerPartyCoinsAndGuaranteeCoinRegression);
        yield return ("110CN Bakal Raid C2069 normal direct entry, solo self N29, straggler recovery & non-indiv 0xFF",
            () => BakalPalacePhase2MoveRegression(false));
        yield return ("110CN Bakal Raid hard phase 2 direct entry clears overlay and sends the opening only on first shift",
            () => BakalPalacePhase2MoveRegression(true));
        yield return ("110CN Bakal Raid hard phase 2 ignores late duplicate movement after combat resumes",
            () => BakalPalacePhase2MoveRegression(true, resumedCombat: true));
        yield return ("110CN Bakal Raid hard phase 2 without the counter weapon does not signal the opening",
            () => BakalPalacePhase2MoveRegression(true, counterWeapon: false));
        yield return ("110CN Bakal Raid 4-player Boss host alignment (LeaderSlot=0/2 for ice dragon & palace P1/P2), first-room N29 0xFF wildcard, skip 100007529 & leader-C37 deferred N570(Symbol 230=1)",
            BakalFourPlayerBossHostAlignmentFirstRoomWildcardAndDeferredPhase2Regression);
        yield return ("110CN Bakal Raid C2061 door spawn coordinates (leader+follower & redirect fallback) and C45 18B RoomExtension passthrough",
            BakalDirectMoveSpawnCoordinatesAndC45RoomExtensionRegression);
    }

    private static byte[] Make13ByteGarbage(byte seed)
    {
        byte[] buf = new byte[13];
        for (int i = 0; i < 13; i++) buf[i] = (byte)(seed + i * 29);
        return buf;
    }

    private static byte[] BuildC656(byte raidType, string title, byte single = 0, byte hard = 0, byte modeRadio = 0)
    {
        byte[] titleBytes = Encoding.UTF8.GetBytes(title);
        return new PacketWriter(1 + 4 + titleBytes.Length + 5)
            .U8(raidType)
            .Block(titleBytes)
            .U8(single)
            .U8(hard)
            .U8(0)
            .U8(0)
            .U8(modeRadio)
            .Bytes();
    }

    private static byte[] BuildC662(byte raidType, string title, byte option = 0, byte modeRadio = 1)
    {
        byte[] titleBytes = Encoding.UTF8.GetBytes(title);
        return new PacketWriter(1 + 4 + titleBytes.Length + 2)
            .U8(raidType)
            .Block(titleBytes)
            .U8(option)
            .U8(modeRadio)
            .Bytes();
    }

    // -------------------------------------------------------------------------
    // Case 1: Codec zero-padding trimming for all Bakal C2S opcodes
    // -------------------------------------------------------------------------
    private static Task CodecTrimsBakalC2SPadding()
    {
        byte[] material = Enumerable.Range(0, LocalChannelInformationPackets.CodecMaterialLength)
            .Select(i => (byte)((i * 23 + 11) & 0xFF))
            .ToArray();
        using var crypto = new Client110PacketCrypto(material);

        WirePacket RoundTrip(ushort opcode, byte[] logical, ushort seq)
        {
            byte[] wire = Client110PacketCodec.EncodeGameC2S(1, opcode, seq, logical, crypto);
            var decoded = Client110PacketCodec.DecodeGameC2S(wire, crypto);
            Check.Equal(opcode, decoded.Opcode);
            Check.Bytes(logical, decoded.Body);
            return decoded;
        }

        Check.Equal((byte)0, Client110BakalRaidPackets.ReadEndingMovie(RoundTrip(651, [0], 21).Body));
        Check.Equal((byte)1, Client110BakalRaidPackets.ReadEndingMovie(RoundTrip(651, [1], 22).Body));
        Check.Throws<ProtocolException>(() => Client110BakalRaidPackets.ReadEndingMovie([]));
        Check.Throws<ProtocolException>(() => Client110BakalRaidPackets.ReadEndingMovie([1, 1]));

        string longTitle = new('B', 90);
        var d656 = RoundTrip(656, BuildC656(8, longTitle, hard: 1, modeRadio: 1), 1);
        var p656 = Client110BakalRaidPackets.ReadCreate110(d656.Body);
        Check.Equal((byte)8, p656.RaidType);
        Check.Equal(90, p656.TitleBytes.Length);
        Check.True(p656.IsBakalHard);

        var d662 = RoundTrip(662, BuildC662(8, "BakalHard", option: 0, modeRadio: 1), 2);
        var p662 = Client110BakalRaidPackets.ReadUpdate110(d662.Body);
        Check.Equal((byte)8, p662.RaidType);
        Check.Equal((byte)1, p662.ModeRadioOrHardFlag);

        RoundTrip(825, [1], 3);
        byte[] c825Search = new PacketWriter(13 + 4 + 5).U8(0).Raw(new byte[12]).Block("Bakal"u8).Bytes();
        RoundTrip(825, c825Search, 4);

        byte[] c1634 = new PacketWriter(12).U32(8).U32(1).U32(15).Bytes();
        var p1634 = Client110BakalRaidPackets.ReadLeaderTargetMark(RoundTrip(1634, c1634, 5).Body);
        Check.Equal(15u, p1634.AreaKeyRaw);

        byte[] c1901 = new PacketWriter(5).U8(0).U32(150_000u).Bytes();
        var p1901 = Client110BakalRaidPackets.ReadBid(RoundTrip(1901, c1901, 6).Body);
        Check.Equal((byte)0, p1901.KindRaw);
        Check.Equal(150_000u, p1901.Price);

        byte[] c2069 = new PacketWriter(39)
            .Raw(Make13ByteGarbage(0x11))
            .U32(1).U32(2).U8(1).U32(0xFF000000u).U8(0xFF)
            .U16(3).U16(4).U16(0xFFFF).U16(5).U16(6).U16(0)
            .Bytes();
        var p2069 = Client110BakalRaidPackets.ReadDungeonOrCombatSync(RoundTrip(2069, c2069, 7).Body);
        Check.Equal(1u, p2069.Param0);
        Check.Equal((ushort)6, p2069.Arg6);

        byte[] c2070 = new PacketWriter(23)
            .Raw(Make13ByteGarbage(0x22))
            .U8(1).U32(1).U32(6500).U8(0)
            .Bytes();
        var p2070 = Client110BakalRaidPackets.ReadMonsterHpReport(RoundTrip(2070, c2070, 8).Body);
        Check.Equal(1u, p2070.LocationId);
        Check.Equal(6500u, p2070.HpPer10000);

        byte[] c2071 = new PacketWriter(17).Raw(Make13ByteGarbage(0x33)).U32(2).Bytes();
        Check.Equal(2u, Client110BakalRaidPackets.ReadUseBuffOrItem(RoundTrip(2071, c2071, 9).Body).BakalBuffOrItemId);

        byte[] c2073 = new PacketWriter(17).Raw(Make13ByteGarbage(0x44)).U32(3).Bytes();
        Check.Equal(3u, Client110BakalRaidPackets.ReadRetreatOrBaseMove(RoundTrip(2073, c2073, 10).Body).TargetBaseId);

        byte[] c2088 = new PacketWriter(18).Raw(Make13ByteGarbage(0x55)).U8(1).U32(7).Bytes();
        var p2088 = Client110BakalRaidPackets.ReadVoteRequestOrCast(RoundTrip(2088, c2088, 11).Body);
        Check.Equal((byte)1, p2088.ActionOrChoice);
        Check.Equal(7u, p2088.VoteId);

        var d2120 = RoundTrip(2120, [0], 12);
        Check.Equal((byte)0, Client110BakalRaidPackets.ReadRefreshQuery(d2120.Body).Flag);

        byte[] c1353 = new PacketWriter(5).U8(2).U32(0x01520001u).Bytes();
        var p1353 = Client110BakalRaidPackets.ReadRequestRaidInfo(RoundTrip(1353, c1353, 13).Body);
        Check.Equal((byte)2, p1353.Mode);
        Check.Equal(0x01520001u, p1353.RaidId);

        byte[] c2061 = new PacketWriter(45)
            .Raw(Make13ByteGarbage(0x66))
            .U32(100003161u)
            .U32(0u)
            .U32(3u)
            .U32(0u)
            .U32(1396u)
            .U32(270u)
            .U32(80u)
            .U32(80u)
            .Bytes();
        var p2061 = Client110BakalRaidPackets.ReadDungeonDirectMove(RoundTrip(2061, c2061, 14).Body);
        Check.Equal(100003161, p2061.DungeonId);
        Check.Equal(0u, p2061.Difficulty);
        Check.Equal(3, p2061.StartRoomX);
        Check.Equal(0, p2061.StartRoomY);
        Check.Equal(1396, p2061.SpawnPixelX);

        Client110BakalRaidPackets.ReadBakalFinishLoading(RoundTrip(2072, [], 15).Body);
        Client110BakalRaidPackets.ReadBakalFinishLoading(new byte[16]);

        return Task.CompletedTask;
    }

    // -------------------------------------------------------------------------
    // Case 2: Exact wire layout checks for DIFF-02/03/04 & 11 Bakal S2C notices
    // -------------------------------------------------------------------------
    private static Task BakalWireLayoutsMatchExactSpecs()
    {
        var card1 = new Client110RaidRewardCardView(1, 10337792u, 2, 0);
        var card2 = new Client110RaidRewardCardView(2, 10337799u, 1, 1);
        byte[] name = "Leader"u8.ToArray();
        var player = new Client110RaidRewardPlayerView(1001, 0, name, 0, [card1, card2]);
        byte[] n587 = Client110BakalRaidPackets.RewardCards110(8, [player]);
        Check.Equal(2 + 2 + 1 + 4 + name.Length + 1 + 1 + 2 * 37, n587.Length);

        byte[] n588 = Client110BakalRaidPackets.Result110(8, 1, 0, 1234, 1);
        Check.Equal(10, n588.Length);

        var plainLot = new Client110BiddingItemView(10337823u, 1, HasItemCore188: 0);
        var coreLot = new Client110BiddingItemView(
            10337799u,
            1,
            HasItemCore188: 1,
            ItemCore188: Client110BakalRaidPackets.BuildDefaultBiddingItemCore188(10337799u, 1));
        byte[] n2068 = Client110BakalRaidPackets.BiddingItems110([plainLot, coreLot]);
        // U32(count=2) + 12B(plain) + 200B(12B + 188B ItemCore) = 216B
        Check.Equal(4 + 12 + 200, n2068.Length);

        byte[] n2293 = Client110BakalRaidPackets.BakalPartyInfoN2293([
            new Client110BakalPartyInfoView(1, 52, 0),
            new Client110BakalPartyInfoView(2, 53, 0),
            new Client110BakalPartyInfoView(3, 54, 0)
        ]);
        Check.Equal(1 + 3 * 172, n2293.Length);

        byte[] n2294 = Client110BakalRaidPackets.BakalMonsterInfoN2294([
            new Client110BakalMonsterInfoView(1, 1, 1, 10000),
            new Client110BakalMonsterInfoView(2, 2, 1, 10000)
        ]);
        Check.Equal(1 + 2 * 19, n2294.Length);

        byte[] n2296 = Client110BakalRaidPackets.BakalConsumableSyncN2296(
            new Client110BakalConsumableSyncView(2, 2, 1, 1, 1, Client110BakalRaidPackets.BuffIdNone, 0));
        Check.Equal(13, n2296.Length);

        byte[] n2297 = Client110BakalRaidPackets.BakalBattleLogN2297(new Client110BakalBattleLogView(1, 1, 100003149u));
        Check.Equal(18, n2297.Length);

        Check.Equal(12, Client110BakalRaidPackets.BakalMapNodeVisualEventN2298(12, 2).Length);
        Check.Equal(12, Client110BakalRaidPackets.BakalMapNodeVisualEventN2298(11, 12).Length);
        Check.Equal(12, Client110BakalRaidPackets.BakalMapNodeVisualEventN2298(22, 13).Length);
        Check.Equal(12, Client110BakalRaidPackets.BakalMapNodeVisualEventN2298(51, 13).Length);
        Check.Throws<ProtocolException>(() => Client110BakalRaidPackets.BakalMapNodeVisualEventN2298(1, 12));
        Check.Throws<ProtocolException>(() => Client110BakalRaidPackets.BakalMapNodeVisualEventN2298(26, 12));
        Check.Throws<ProtocolException>(() => Client110BakalRaidPackets.BakalMapNodeVisualEventN2298(28, 12));
        Check.Throws<ProtocolException>(() => Client110BakalRaidPackets.BakalMapNodeVisualEventN2298(7, 13));
        Check.Equal(4, Client110BakalRaidPackets.BakalReviveCoinUsedN2299(2).Length);
        Check.Equal(1, Client110BakalRaidPackets.RaidFlag3F0N2309(1).Length);
        Check.Equal(1, Client110BakalRaidPackets.ClearStageCacheN2310(0).Length);
        Check.Equal(0, Client110BakalRaidPackets.ForceCleanupN2353().Length);

        var vote = new Client110BakalVoteView(1, 1, [new Client110BakalVoteSlot(1001, 1)]);
        byte[] n2351 = Client110BakalRaidPackets.BakalVoteOpenN2351(vote);
        byte[] n2352 = Client110BakalRaidPackets.BakalVoteUpdateN2352(vote);
        Check.Equal(181, n2351.Length);
        Check.Equal(181, n2352.Length);
        for (int i = 0; i < 13; i++)
        {
            Check.Equal((byte)0, n2351[i]);
            Check.Equal((byte)0, n2352[i]);
        }
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n2351.AsSpan(13, 4)));

        return Task.CompletedTask;
    }

    // -------------------------------------------------------------------------
    // Case 3: Solo Bakal Raid end-to-end full lifecycle
    // -------------------------------------------------------------------------
    private static async Task NativeFlipRewards(string pvfPath, string profilePath)
    {
        using var pvf = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var templates = new LocalPvfItemTemplates(pvf);
        var clear = new Client110ClearRewardCatalog(pvf, templates);
        foreach (var content in Enum.GetValues<Client110ClearContent>())
        {
            int tiers = content switch
            {
                Client110ClearContent.PreBakal => 1,
                Client110ClearContent.Ispins or Client110ClearContent.Noblesse => 3,
                _ => 4
            };
            for (int tier = 0; tier < tiers; tier++)
            {
                var low = clear.Draw(content, tier, 0, 1, _ => 0);
                var high = clear.Draw(content, tier, 0, 1, n => n - 1);
                Check.True(low.Length > 0 && high.Length > 0);
                Check.True(low.Concat(high).All(i => i.Count > 0 && i.Id != 490000001 && templates.Get(i.Id) != null));
            }
        }
        Check.True(clear.Draw(Client110ClearContent.GaeBolg, 0, 0, 0, _ => 0).Any(i => i.Id == 10341835 && i.Count == 449));
        Check.True(clear.Draw(Client110ClearContent.Noblesse, 0, 0, 0, _ => 0).Any(i => i.Id == 10333178 && i.Count == 6));
        var gae = clear.Draw(Client110ClearContent.GaeBolg, 3, 0, 0, _ => 0);
        Check.True(gae.Any(i => i.Id == 10341836 && i.Count == 4) && gae.Any(i => i.Id == 10336701));
        Check.True(clear.Draw(Client110ClearContent.GaeBolg, 0, 0, 0, n => n - 1).Any(i => i.Id == 10343455 && i.Gold == 1));
        var war = clear.Draw(Client110ClearContent.PreBakal, 0, 0, 1, _ => 0);
        Check.True(war.Any(i => i.Rule != null) && war.All(i => i.Id is not (10336742 or 10336743)));
        Check.Equal(60u, (uint)clear.Draw(Client110ClearContent.Ispins, 0, 0, 1, _ => 0)
            .Where(i => i.Id == 10334652).Sum(i => i.Count));
        var flips = Client110BakalFlipCatalog.Load(pvf, templates);
        foreach (bool hard in new[] { false, true })
        {
            var first = flips.Draw(hard, false, 0, 1, _ => 0);
            Check.Equal(4, first.Count(i => i.Id == 101001027 && i.Rule is not null));
            Check.True(first.Any(i => i.Id == 10336284 && i.Count == 62));
            var last = flips.Draw(hard, false, 0, 1, n => n - 1);
            Check.Equal(hard ? 4 : 8, last.Count(i => i.Rule is not null));
            Check.True(last.All(i => i.Id is not (10337809 or 10337810 or 490000001)));
            var team = flips.Draw(hard, true, 0, 1, _ => 0);
            Check.True(team.Any(i => i.Id == 10336284 && i.Count == 135));
            var gold = flips.Draw(hard, true, 0, 1, n => n - 1);
            Check.True(gold.Any(i => i.Gold == 1 && i.Id == 100290751));
        }
        var preferred = flips.Draw(false, false, 0, 1, n => n == 30000 ? 11100u : 0u);
        Check.Equal(4, preferred.Count(i => i.Id == 401040101));
        var boundary = flips.Draw(false, false, 0, 1, n => n == 973400 ? 47400u : 0u);
        Check.Equal(4, boundary.Count(i => i.Id == 100051172));
        Check.Throws<InvalidDataException>(() => flips.Draw(false, false, 0, 1, n => n));
        await BakalSoloEndToEndFullLoop(flips: flips);
        await BakalFlipAndAuctionRewardsPersistViaSystemMailAndPush188N97(native: templates, flips: flips);
    }

    private static async Task NativeMonsterBuffs(string pvfPath, string profilePath)
    {
        using var pvf = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var buffs = Client110BakalMonsterBuffCatalog.Load(pvf);
        const sbyte none = Client110BakalMonsterBuffCatalog.NoBuff;
        Check.Equal(((sbyte)0, (sbyte)1, none), buffs.Draw(2, hard: false, random: _ => 0));
        Check.Equal(((sbyte)3, (sbyte)4, none), buffs.Draw(2, hard: false, random: max => max - 1));
        Check.Equal((none, none, none), buffs.Draw(2, hard: true));
        Check.Equal(((sbyte)7, (sbyte)8, none), buffs.Draw(9, hard: false, excluded: 6, random: _ => 0));
        Check.Equal(((sbyte)16, (sbyte)14, none), buffs.Draw(7, hard: true, excluded: 18, random: max => max - 1));
        Check.Equal(((sbyte)11, none, none), buffs.Draw(14, hard: true));
        Check.Equal(60u, buffs.Duration(0));
        Check.Equal(0u, buffs.Duration(1));
        Check.Equal(30u, buffs.Duration(2));
        Check.Equal(10u, buffs.Duration(3));
        Check.Equal(0u, buffs.Duration(4));
        Check.Equal(360u, buffs.Duration(12));
        Check.Equal(0u, buffs.Duration(15));
        await BakalSoloEndToEndFullLoop(buffs);
        await BakalMonsterBuffSlotsAndClearRewardMatch(buffs);
    }

    private static async Task BakalRaidDifficultySelectsBalanceTable()
    {
        static void AssertDifficulty(WirePacket notice, int metadataOffset, byte expected)
        {
            // RaidId + title block + type/state/substate + Raw40, followed by 12 flag bytes.
            int titleLength = BinaryPrimitives.ReadInt32LittleEndian(notice.Body.AsSpan(metadataOffset + 4));
            var flags = notice.Body.AsSpan(metadataOffset + 8 + titleLength + 7, 12);
            Check.Equal(expected, flags[1]);  // raid + 0x13A
            Check.Equal(expected, flags[11]); // raid + 0x146, dungeon balance table index
        }

        var options = new Client110BakalRaidOptions(StrictGates: false);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        await using var harness = await CreateHarnessAsync(82, 152, 1, options, coordinator);
        var frames = await harness.SendAsync(656, BuildC656(8, "Hard", hard: 1, modeRadio: 1), 1);
        AssertDifficulty(frames.Single(f => f.Class == 0 && f.Opcode == 578), 8, 1);
        AssertDifficulty(frames.Single(f => f.Class == 0 && f.Opcode == 577), 4, 1);

        frames = await harness.SendAsync(662, BuildC662(8, "Normal", modeRadio: 0), 2);
        AssertDifficulty(frames.Single(f => f.Class == 0 && f.Opcode == 578), 8, 0);
        AssertDifficulty(frames.Single(f => f.Class == 0 && f.Opcode == 577), 4, 0);

        frames = await harness.SendAsync(662, BuildC662(8, "Hard again", modeRadio: 1), 3);
        AssertDifficulty(frames.Single(f => f.Class == 0 && f.Opcode == 578), 8, 1);
        await harness.SendAsync(661, new PacketWriter(12).U32(0).U32(1001).U32(1).Bytes(), 4);
        frames = await harness.SendAsync(658, [], 5);
        AssertDifficulty(frames.Single(f => f.Class == 0 && f.Opcode == 578), 8, 1);
    }

    private static async Task BakalSoloEndToEndFullLoop(Client110BakalMonsterBuffCatalog? buffCatalog = null, Client110BakalFlipCatalog? flips = null)
    {
        var options = new Client110BakalRaidOptions(
            FlipCatalog: flips,
            StrictGates: false,
            MonsterBuffCatalog: buffCatalog,
            UseAuthenticInitialConsumables: false,
            MinimalDungeonClearCount: 0,
            EnableLastBlowTransition: false);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        await using var harness = await CreateHarnessAsync(channelId: 82, townId: 152, area: 1, options: options, coordinator: coordinator);

        var frames = await harness.SendAsync(656, BuildC656(8, "SoloBakalHard", hard: 1, modeRadio: 1), seq: 1);
        Check.True(frames.Any(f => f.Class == 1 && f.Opcode == 656 && f.Body.Length == 5 && f.Body[0] == 1));
        Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 578));
        Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 577));

        frames = await harness.SendAsync(662, BuildC662(8, "SoloBakalUpdated", option: 0, modeRadio: 1), seq: 2);
        Check.True(frames.Any(f => f.Class == 1 && f.Opcode == 662 && f.Body[0] == 1));
        // C825 kind=1 -> N742 waiting list; kind=0 -> N743 search results
        frames = await harness.SendAsync(825, [1], seq: 3);
        Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 742));
        byte[] c825Kind0 = new PacketWriter(13 + 4 + 5).U8(0).Raw(new byte[12]).Block("Bakal"u8).Bytes();
        frames = await harness.SendAsync(825, c825Kind0, seq: 4);
        Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 743));

        // 严格 100 级逻辑：建团后团长初始未分配(0)，未分队直接开团应被拒绝，分配到红队(1)后可正常开团
        frames = await harness.SendAsync(658, [], seq: 4);
        Check.True(frames.Any(f => f.Class == 1 && f.Opcode == 658 && f.Body[0] == 0), "C658 before assigning red/yellow/green must be rejected");
        frames = await harness.SendAsync(661, new PacketWriter(12).U32(0).U32(1001).U32(1).Bytes(), seq: 5);
        Check.True(frames.Any(f => f.Class == 1 && f.Opcode == 661 && f.Body[0] == 1));
        Check.True(!frames.Any(f => f.Class == 0 && f.Opcode == 9), "Recruiting C661 must not emit N9 party before start");

        frames = await harness.SendAsync(658, [], seq: 6);
        Check.True(frames.Any(f => f.Class == 1 && f.Opcode == 658 && f.Body[0] == 1));
        Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 574 && f.Body.Length == 2
            && f.Body[0] == Client110BakalRaidModule.RaidStateRunning),
            "N574 on C658 start must emit StateRaw=2 so client Ins key (0x1411f89f0) opens 0x28d map");
        var startN572 = frames.Single(f => f.Class == 0 && f.Opcode == 572);
        // 原生 0x1411f8b84: N572 每个地下城状态必须为 0 (DungeonStateOpen)，否则副本内跨格门提示“无法进入”
        byte dungeonCount = startN572.Body[1];
        Check.Equal((byte)17, dungeonCount);
        for (int i = 0; i < dungeonCount; i++)
            Check.Equal(Client110BakalRaidModule.DungeonStateOpen, startN572.Body[2 + i * 5 + 4]);

        var startN570 = frames.Single(f => f.Class == 0 && f.Opcode == 570);
        var startSymbols = ParseSymbolsN570(startN570.Body);
        Check.Equal(0u, startSymbols[Client110BakalRaidModule.SymbolBakalPhase]);
        Check.Equal(10000u, startSymbols[Client110BakalRaidModule.SymbolBakalHp]);
        Check.Equal(10000u, startSymbols[Client110BakalRaidModule.SymbolSparazziHp]);
        Check.Equal(10000u, startSymbols[Client110BakalRaidModule.SymbolSkasaHp]);
        Check.Equal(10000u, startSymbols[Client110BakalRaidModule.SymbolHismaHp]);
        Check.Equal(0u, startSymbols[Client110BakalRaidModule.SymbolBakalAnger]);
        Check.Equal(1u, startSymbols[Client110BakalRaidModule.SymbolIsExistSwan]);
        Check.Equal(1u, startSymbols[Client110BakalRaidModule.SymbolIsExistSteich]);
        Check.Equal(1u, startSymbols[Client110BakalRaidModule.SymbolIsExistEclair]);
        Check.Equal(1u, startSymbols[Client110BakalRaidModule.SymbolIsExistBasilisk]);
        Check.Equal(1u, startSymbols[Client110BakalRaidModule.SymbolIsExistBlona]);
        Check.Equal(1u, startSymbols[Client110BakalRaidModule.SymbolIsExistGerda]);
        Check.Equal(1u, startSymbols[Client110BakalRaidModule.SymbolIsExistNympha]);
        Check.Equal(3u, startSymbols[Client110BakalRaidModule.SymbolBakalHpUnlockGrade]);

        var startN2293 = frames.Single(f => f.Class == 0 && f.Opcode == 2293 && f.Body.Length == 1 + 3 * 172);
        Check.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(startN2293.Body.AsSpan(1 + 8, 4)));
        var startN2294 = frames.Single(f => f.Class == 0 && f.Opcode == 2294 && f.Body.Length == 1 + 11 * 19);
        // 实证国服 bakal.etc + 0x14121f564/0x1412191eb：开团初始 11 只怪(4龙+4守门将+3龙女)，objectState=0 且无Buff槽=25(0x19)
        var firstBuffs = new Dictionary<uint, byte>(11);
        for (int i = 0; i < 11; i++)
        {
            int off = 1 + i * 19;
            uint monType = BinaryPrimitives.ReadUInt32LittleEndian(startN2294.Body.AsSpan(off, 4));
            firstBuffs.Add(monType, startN2294.Body[off + 16]);
            uint monLoc = BinaryPrimitives.ReadUInt32LittleEndian(startN2294.Body.AsSpan(off + 4, 4));
            uint monState = BinaryPrimitives.ReadUInt32LittleEndian(startN2294.Body.AsSpan(off + 8, 4));
            Check.True(monType is >= 1 and <= 11, $"Start N2294 monsterType must be within 1..11, got {monType}");
            Check.Equal(0u, monState);
            // 困难模式：巴卡尔与三龙(1..4)无 Buff 图标(25)；守门将/龙女(5..11)携带 bakalmonster.cos 真实 Buff 图标(0..24)，空槽填 25
            Check.True(startN2294.Body[off + 16] <= 25, $"AuxSigned0 out of range: {startN2294.Body[off + 16]}");
            Check.True(startN2294.Body[off + 17] <= 25, $"AuxSigned1 out of range: {startN2294.Body[off + 17]}");
            Check.Equal((byte)25, startN2294.Body[off + 18]);
            if (monType <= 4)
            {
                Check.Equal((byte)25, startN2294.Body[off + 16]);
                Check.Equal((byte)25, startN2294.Body[off + 17]);
            }
            else
            {
                Check.True(startN2294.Body[off + 16] < 25, $"Hard gatekeeper/elite {monType} must display real buff icon");
            }
            if (monLoc == 12) Check.Equal(2u, monType);      // 邪龙 sparazzi
            else if (monLoc == 26) Check.Equal(3u, monType); // 冰龙 skasa
            else if (monLoc == 40) Check.Equal(4u, monType); // 狂龙 hisma
            else if (monLoc == 23) Check.Equal(5u, monType); // 巴斯利斯克 basilisk
        }
        if (buffCatalog is not null)
        {
            Check.True(firstBuffs[6] is (byte)Client110BakalRaidPackets.BuffHard6MSkasaImmune or (byte)Client110BakalRaidPackets.BuffHard6MHismaImmune
                && firstBuffs[9] is (byte)Client110BakalRaidPackets.BuffHard6MSkasaImmune or (byte)Client110BakalRaidPackets.BuffHard6MHismaImmune);
            Check.True(firstBuffs[6] != firstBuffs[9] && firstBuffs[7] != firstBuffs[10] && firstBuffs[8] != firstBuffs[11]);
        }
        Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 2296 && f.Body.Length == 13));
        var startN2299 = frames.Single(f => f.Class == 0 && f.Opcode == 2299 && f.Body.Length == 4);
        Check.Equal(10u, BinaryPrimitives.ReadUInt32LittleEndian(startN2299.Body));

        frames = await harness.SendAsync(1634, new PacketWriter(12).U32(8).U32(0).U32(1).Bytes(), seq: 5);
        Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 1583));

        frames = await harness.SendAsync(2071, new PacketWriter(17).Raw(Make13ByteGarbage(0x01)).U32(0).Bytes(), seq: 6);
        Check.True(frames.Any(f => f.Class == 1 && f.Opcode == 2071 && f.Body[0] == 1));
        var buffN2296 = frames.Single(f => f.Class == 0 && f.Opcode == 2296 && f.Body.Length == 13);
        Check.Equal(Client110BakalRaidPackets.RaidBuffAllImmune, BinaryPrimitives.ReadUInt32LittleEndian(buffN2296.Body.AsSpan(5, 4)));
        Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 2297 && f.Body.Length == 18));

        // C2071 RaidBuffAddCoin (1) adds +3 revive coins per bakalbuff.cos [SERVER VALUE] 3 and broadcasts N2293.+0x08 (not N2299)
        frames = await harness.SendAsync(2071, new PacketWriter(17).Raw(Make13ByteGarbage(0x11)).U32(Client110BakalRaidPackets.RaidBuffAddCoin).Bytes(), seq: 60);
        Check.True(frames.Any(f => f.Class == 1 && f.Opcode == 2071 && f.Body[0] == 1));
        var addCoinN2293 = frames.Single(f => f.Class == 0 && f.Opcode == 2293 && f.Body.Length == 1 + 3 * 172);
        Check.Equal(7u, BinaryPrimitives.ReadUInt32LittleEndian(addCoinN2293.Body.AsSpan(1 + 8, 4)));
        Check.True(!frames.Any(f => f.Class == 0 && f.Opcode == 2299), "RaidBuffAddCoin must update N2293.+0x08 instead of overwriting potion count N2299");

        frames = await harness.SendAsync(2073, new PacketWriter(17).Raw(Make13ByteGarbage(0x02)).U32(3).Bytes(), seq: 7);
        Check.True(frames.Any(f => f.Class == 1 && f.Opcode == 2073 && f.Body[0] == 1));
        Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 23));
        Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 24));

        frames = await harness.SendAsync(2070, new PacketWriter(23).Raw(Make13ByteGarbage(0x03)).U8(1).U32(2).U32(4200).U8(0).Bytes(), seq: 8);
        Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 2294));

        // Clear gatekeeper Blona (100003154) in Hard mode -> grants Hard 6M Skasa immune buff (BUFF COUNT 1 in bakalmonster.cos)
        harness.ClearOutbound();
        Check.True(await coordinator.CommitDungeonClearAsync(harness.Context, 100003154u, sequence: 9, CancellationToken.None));
        Check.True(harness.Outbound.Any(f => f.Class == 0 && f.Opcode == 2293));
        var blonaLog = harness.Outbound.Single(f => f.Class == 0 && f.Opcode == 2297 && f.Body.Length == 18);
        Check.Equal((uint)firstBuffs[6], BinaryPrimitives.ReadUInt32LittleEndian(blonaLog.Body.AsSpan(6, 4)));
        Check.Equal(Client110BakalRaidPackets.BuffIdNone, BinaryPrimitives.ReadUInt32LittleEndian(blonaLog.Body.AsSpan(10, 4)));

        // Clear intermediate dragon Skasa (100003150, loc=26) -> must NOT emit N2298(loc=26, 12) (crashes open BakalMapUI at 0x11f2636),
        // while still emitting N2294 clear, the weapon unlock in N570, and N2297. Hard dragons grant no commander stock.
        harness.ClearOutbound();
        Check.True(await coordinator.CommitDungeonClearAsync(harness.Context, 100003150u, sequence: 10, CancellationToken.None));
        Check.True(!harness.Outbound.Any(f => f.Class == 0 && f.Opcode == 2298),
            "Clearing non-camp-adjacent dungeon 100003150 must never emit N2298(mode=2)");
        Check.True(harness.Outbound.Any(f => f.Class == 0 && f.Opcode == 2294));
        Check.True(!harness.Outbound.Any(f => f.Class == 0 && f.Opcode == 2296));
        Check.True(harness.Outbound.Any(f => f.Class == 0 && f.Opcode == 570));
        Check.True(harness.Outbound.Any(f => f.Class == 0 && f.Opcode == 2297 && f.Body.Length == 18));

        harness.ClearOutbound();
        Check.True(await coordinator.CommitDungeonClearAsync(harness.Context, 100003149u, sequence: 11, CancellationToken.None));
        Check.True(harness.Outbound.Any(f => f.Class == 0 && f.Opcode == 574 && f.Body.Length == 2
            && f.Body[0] == Client110BakalRaidModule.RaidStateCleared),
            "N574 on Bakal clear must emit StateRaw=5 matching native 0x2d mask");
        Check.True(harness.Outbound.Any(f => f.Class == 0 && f.Opcode == 588 && f.Body.Length == 10));
        Check.True(harness.Outbound.Any(f => f.Class == 0 && f.Opcode == 587));
        Check.True(harness.Outbound.Any(f => f.Class == 0 && f.Opcode == 2068));
        Check.True(harness.Outbound.Any(f => f.Class == 0 && f.Opcode == 2067));

        frames = await harness.SendAsync(652, [0, 0], seq: 12);
        Check.True(frames.Any(f => f.Class == 1 && f.Opcode == 652 && f.Body[0] == 1));

        frames = await harness.SendAsync(1901, new PacketWriter(5).U8(0).U32(200_000u).Bytes(), seq: 13);
        Check.True(frames.Any(f => f.Class == 1 && f.Opcode == 1901 && f.Body[0] == 1));

        Check.True(await coordinator.SettleCurrentAuctionLotAsync(harness.Context, sequence: 14, CancellationToken.None));

        // Verify C2088 solo vote abort path on a fresh raid -> N2351(181B, 13B zero head) + N2352(181B) + N588(10B) + N574
        var voteCoordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        await using var voteHarness = await CreateHarnessAsync(channelId: 82, townId: 152, area: 1, options: options, coordinator: voteCoordinator);
        await voteHarness.SendAsync(656, BuildC656(8, "SoloVoteTest", hard: 0, modeRadio: 0), seq: 1);
        await voteHarness.SendAsync(661, new PacketWriter(12).U32(0).U32(1001).U32(1).Bytes(), seq: 2);
        await voteHarness.SendAsync(658, [], seq: 3);
        frames = await voteHarness.SendAsync(2088, new PacketWriter(18).Raw(Make13ByteGarbage(0x04)).U8(1).U32(0).Bytes(), seq: 3);
        var voteFrames = frames.Where(f => f.Class == 0 && f.Opcode is 2351 or 2352).ToArray();
        Check.Equal(2, voteFrames.Length);
        foreach (var vf in voteFrames)
        {
            Check.Equal(181, vf.Body.Length);
            for (int i = 0; i < 13; i++) Check.Equal((byte)0, vf.Body[i]);
        }
        Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 588 && f.Body.Length == 10));
        Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 574));

        // Verify C657 leave while running emits N2353(0B) force cleanup
        await voteHarness.SendAsync(658, [], seq: 4);
        frames = await voteHarness.SendAsync(657, [0, 0], seq: 5);
        Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 2353 && f.Body.Length == 0));
    }

    // -------------------------------------------------------------------------
    // Case 4: Strict gates and non-Bakal channel pass-through
    // -------------------------------------------------------------------------
    private static async Task BakalStrictGatesAndNonBakalPassThrough()
    {
        var strictOptions = new Client110BakalRaidOptions(StrictGates: true);
        await using var strictHarness = await CreateHarnessAsync(
            channelId: 82,
            townId: 152,
            area: 1,
            options: strictOptions,
            coordinator: new Client110BakalRaidModule.Client110BakalRaidCoordinator(strictOptions),
            level: 100);
        var rejected = await strictHarness.SendAsync(656, BuildC656(8, "LowLevel", hard: 1, modeRadio: 1), seq: 1);
        Check.True(rejected.Any(f => f.Class == 1 && f.Opcode == 656 && f.Body[0] == 0));

        bool innerCalled = false;
        var ordinaryOptions = new Client110BakalRaidOptions(StrictGates: false);
        await using var ordinaryHarness = await CreateHarnessAsync(
            channelId: 1,
            townId: 2,
            area: 0,
            options: ordinaryOptions,
            coordinator: new Client110BakalRaidModule.Client110BakalRaidCoordinator(ordinaryOptions),
            innerFallback: (_, _) =>
            {
                innerCalled = true;
                return ValueTask.FromResult(new RouteResult("OrdinaryPassThrough"));
            });
        var passthrough = await ordinaryHarness.SendAsync(16, [0, 0, 0, 0], seq: 2);
        Check.True(innerCalled);
        Check.Equal(0, passthrough.Count);
    }

    private static async Task BakalFinalAuctionTimeoutSendsResultAndClose()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 27, 11, 0, 0, TimeSpan.Zero));
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            MinimalDungeonClearCount: 0,
            EnableLastBlowTransition: false,
            Clock: clock);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        var finalFrames = new TaskCompletionSource<WirePacket[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var timerFrames = new List<WirePacket>();
        await using var harness = await CreateHarnessAsync(82, 152, 1, options, coordinator,
            observeOutbound: frame =>
            {
                if (frame.Sequence != 0)
                    return;
                timerFrames.Add(frame);
                if (frame.Class == 0 && frame.Opcode == Client110BakalRaidPackets.BiddingStartNoticeOpcode
                    && frame.Body.All(value => value == 0))
                {
                    finalFrames.TrySetResult(timerFrames.ToArray());
                }
            });

        await harness.SendAsync(656, BuildC656(8, "AuctionTimeout", hard: 0, modeRadio: 0), seq: 1);
        await harness.SendAsync(661, new PacketWriter(12).U32(0).U32(1001).U32(1).Bytes(), seq: 2);
        await harness.SendAsync(658, [], seq: 3);
        Check.True(await coordinator.CommitDungeonClearAsync(harness.Context, 100003149u, sequence: 4, CancellationToken.None));

        var auctionItems = harness.Outbound.Single(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.BiddingItemsNoticeOpcode);
        uint lotCount = BinaryPrimitives.ReadUInt32LittleEndian(auctionItems.Body);
        Check.True(lotCount > 0);
        for (uint i = 1; i < lotCount; i++)
            Check.True(await coordinator.SettleCurrentAuctionLotAsync(harness.Context, sequence: 5, CancellationToken.None));

        clock.AdvanceSeconds(options.AuctionInitialGraceSeconds + options.AuctionBidSeconds + 1);
        var frames = await finalFrames.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check.True(frames.Any(frame => frame.Class == 1 && frame.Opcode == Client110BakalRaidPackets.BiddingBidOpcode
            && frame.Body[^1] == 2), "The final auction timeout must report a passed lot before closing the window.");
    }

    // -------------------------------------------------------------------------
    // Minimal test harness
    // -------------------------------------------------------------------------
    private sealed record SeedStateCommand(params IModuleState[] States) : SessionCommand;

    private sealed record SeedStateOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Seeded";
    }

    private sealed class SeedExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is SeedStateCommand seed)
                return ValueTask.FromResult(new CommandEffect("Seed", new SeedStateOutcome(seed.States.ToImmutableArray())));
            return ValueTask.FromResult(new CommandEffect("NoOp", new SeedStateOutcome([])));
        }
    }

    private sealed class BakalHarness(
        GameSession session,
        Dictionary<ushort, IFrameHandler> routes,
        RouteContext context,
        List<WirePacket> outbound) : IAsyncDisposable
    {
        public RouteContext Context => context;
        public List<WirePacket> Outbound => outbound;
        public void ClearOutbound() => outbound.Clear();

        public async Task<List<WirePacket>> SendAsync(ushort opcode, byte[] body, ushort seq)
        {
            outbound.Clear();
            Check.True(routes.TryGetValue(opcode, out var handler));
            var packet = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, body);
            await handler!.HandleAsync(packet, context, CancellationToken.None);
            return outbound.ToList();
        }

        public ValueTask DisposeAsync() => session.DisposeAsync();
    }

    private static async Task<BakalHarness> CreateHarnessAsync(
        int channelId,
        ushort townId,
        byte area,
        Client110BakalRaidOptions options,
        Client110BakalRaidModule.Client110BakalRaidCoordinator coordinator,
        byte level = 110,
        Func<WirePacket, RouteContext, ValueTask<RouteResult>>? innerFallback = null,
        Action<WirePacket>? observeOutbound = null)
    {
        var session = new GameSession(64, new SeedExecutor());
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var progression = new LocalProgressionState(
            Experience: 0, Sp: 50, Tp: 0, GrowType: 1,
            Fatigue: 156, FatigueLimit: 156, FatigueDay: 20261124, Hp: 10000, Mp: 8000);
        var profile = new LocalGameplayProfile(
            Skills: [new LocalLearnedSkill(1, 1, 0)],
            Progression: progression,
            Quests: new LocalQuestState(
                ImmutableDictionary<ushort, LocalActiveQuest>.Empty,
                ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true);
        var character = new LocalCharacter(
            Id: 1001, StorageSlot: 0, Name: "BakalSlayer", Job: 0, Level: level,
            Created: 1700000000, Revision: 1, Stats: stats,
            Town: townId, Area: area, X: 562, Y: 234, Direction: 0, State: 0,
            StoredResourceHash: SampleHash)
        {
            Gameplay = profile
        };
        var account = new LocalAccountSnapshot(
            LocalAccountSnapshot.LocalAccount,
            session.Id,
            Epoch: 1,
            channelId == 1 ? LocalEntryPhase.TownReady : LocalEntryPhase.Selected,
            [character],
            character);
        var channel = new LocalChannelState(
            channelId == 1 ? LocalChannelKind.Town : LocalChannelKind.SpecialLobby,
            Ready: true,
            Position: new LocalTownPoint(townId, area, 562, 234, 0))
        {
            SpecialChannelId = channelId == 1 ? (ushort)0 : checked((ushort)channelId),
            PendingPlacement = false
        };
        await session.SubmitAsync(new SeedStateCommand(account, channel));

        var outbound = new List<WirePacket>();
        ValueTask SendAsync(byte[] raw, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var frame = PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient);
            outbound.Add(frame);
            observeOutbound?.Invoke(frame);
            return ValueTask.CompletedTask;
        }

        var context = new RouteContext(session, SendAsync, (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = channelId,
            Client110Bridge = true
        };

        var inner = new List<KeyValuePair<RouteKey, IFrameHandler>>();
        if (innerFallback is not null)
        {
            var fallback = new DelegateHandler(innerFallback);
            foreach (ushort op in new ushort[] { 16, 36, 39, 41, 42, 46, 72, 120, 143 })
                inner.Add(new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, op), fallback));
        }

        var map = Client110BakalRaidModule.Routes(inner, options, coordinator)
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        return new BakalHarness(session, map, context, outbound);
    }

    // -------------------------------------------------------------------------
    // Case 5: Bakal flip + auction reward persistence via LocalSystemMailCommand + 188B N97/N99 + C95 claim
    // -------------------------------------------------------------------------
    private static async Task BakalFlipAndAuctionRewardsPersistViaSystemMailAndPush188N97(bool disbandDuringPresentation = false,
        LocalPvfItemTemplates? native = null, Client110BakalFlipCatalog? flips = null)
    {
        var store = new InMemoryBakalMailStore();
        var synthetic = new BakalRewardTemplates();
        ILocalItemTemplates templates = native is null ? synthetic : native;
        var preparedIds = new List<uint>();

        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            synthetic.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));

        ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates());
        chain = new LocalAssetsExecutor(store, chain, templates);
        chain = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, chain);
        chain = new LocalMailboxPresentationExecutor(chain);
        chain = new SeedChainExecutor(chain);

        await using var session = new GameSession(64, chain);
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var progression = new LocalProgressionState(
            Experience: 0, Sp: 50, Tp: 0, GrowType: 1,
            Fatigue: 156, FatigueLimit: 156, FatigueDay: 20261124, Hp: 10000, Mp: 8000);
        var profile = new LocalGameplayProfile(
            Skills: [new LocalLearnedSkill(1, 1, 0)],
            Progression: progression,
            Quests: new LocalQuestState(
                ImmutableDictionary<ushort, LocalActiveQuest>.Empty,
                ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true);
        var character = new LocalCharacter(
            Id: 1001, StorageSlot: 0, Name: "BakalWinner", Job: 0, Level: 110,
            Created: 1700000000, Revision: 1, Stats: stats,
            Town: Client110BakalRaidPackets.TownId, Area: Client110BakalRaidPackets.MainBaseAreaId, X: 562, Y: 234, Direction: 0, State: 0,
            StoredResourceHash: SampleHash)
        {
            Gameplay = profile
        };
        var initAssets = new LocalAssetsSnapshot(session.Id, 1, character.Id, character.Revision, [])
        {
            Gold = 500_000,
            Coin = 10
        };
        var initAccount = new LocalAccountSnapshot(
            LocalAccountSnapshot.LocalAccount,
            session.Id,
            Epoch: 1,
            LocalEntryPhase.TownReady,
            [character],
            character);
        store.Seed(initAccount, initAssets);

        var channel = new LocalChannelState(
            LocalChannelKind.Town,
            Ready: true,
            Position: new LocalTownPoint(Client110BakalRaidPackets.TownId, Client110BakalRaidPackets.MainBaseAreaId, 562, 234, 0))
        {
            SpecialChannelId = Client110BakalRaidPackets.ChannelId,
            PendingPlacement = false
        };
        await session.SubmitAsync(new SeedStateCommand(initAccount, initAssets, channel));

        var outbound = new List<WirePacket>();
        var context = new RouteContext(
            session,
            (raw, _) =>
            {
                outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = Client110BakalRaidPackets.ChannelId,
            Client110Bridge = true
        };

        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            ItemTemplates: templates,
            PrepareItems: ids => preparedIds.AddRange(ids),
            FlipCatalog: flips,
            MinimalDungeonClearCount: 0,
            EnableAuctionTimer: !disbandDuringPresentation,
            EventDrivenEndingEnabled: disbandDuringPresentation,
            ReconnectHoldSeconds: disbandDuringPresentation ? 0u : new Client110BakalRaidOptions().ReconnectHoldSeconds);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);

        var passthrough = new DelegateHandler((_, _) => ValueTask.FromResult(new RouteResult("Passthrough")));
        var inner = new List<KeyValuePair<RouteKey, IFrameHandler>>();
        foreach (ushort op in new ushort[] { 16, 36, 39, 41, 42, 46, 72, 120, 143 })
            inner.Add(new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, op), passthrough));

        var withMail = Client110AssetsSkillsModule.Routes(inner);
        var routes = Client110BakalRaidModule.Routes(withMail, options, coordinator)
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        async Task<List<WirePacket>> SendAsync(ushort op, byte[] body, ushort seq)
        {
            outbound.Clear();
            var pkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, body);
            await routes[op].HandleAsync(pkt, context, CancellationToken.None);
            return outbound.ToList();
        }

        // 1) Create -> Assign Red(1) -> Start -> Defeat Bakal
        await SendAsync(Client110BakalRaidPackets.CreateOpcode, BuildC656(8, "BakalMailTest", hard: 0, modeRadio: 0), 1);
        await SendAsync(Client110BakalRaidPackets.ManagerOpcode, new PacketWriter(12).U32(0).U32(character.Id).U32(1).Bytes(), 2);
        await SendAsync(Client110BakalRaidPackets.StartOpcode, [], 3);
        outbound.Clear();
        bool cleared = await coordinator.CommitDungeonClearAsync(context, Client110BakalRaidModule.BakalFinalStrikeDungeonId, 3, CancellationToken.None);
        Check.True(cleared);

        if (disbandDuringPresentation)
        {
            Check.True(coordinator.HasPendingRewards(context));
            await coordinator.FlushPendingRewardsIfReadyAsync(context, 0, CancellationToken.None);
            var selectionFrames = await SendAsync(Client110BakalRaidPackets.SelectRewardCardOpcode, [0, 0], 4);
            Check.True(selectionFrames.All(frame => frame.Class != 0 || frame.Opcode is not (14 or 97 or 99)));
            Check.True(!LocalItemRules.All(store.CurrentAssets).Any(row => row.Template.TemplateId == 10336284u));

            await coordinator.ClosedAsync(session, [], CancellationToken.None);
            var town = context with { ChannelId = 1 };
            outbound.Clear();
            await coordinator.FlushPendingRewardsIfReadyAsync(town, 0, CancellationToken.None);
            Check.True(outbound.Any(frame => frame.Class == 0 && frame.Opcode == 14));
            Check.True(!coordinator.HasPendingRewards(town));
            await coordinator.FlushPendingRewardsIfReadyAsync(town, 0, CancellationToken.None);
            Check.Equal(1, outbound.Count(frame => frame.Class == 0 && frame.Opcode == 14));
            Check.Equal(197u, LocalItemRules.All(store.CurrentAssets).Single(row => row.Template.TemplateId == 10336284u).Count);
            return;
        }

        // 2) Flip reward card (C652) while TownReady -> delivers flip items directly to bag + pushes N14 (no mail)
        var flipFrames = await SendAsync(Client110BakalRaidPackets.SelectRewardCardOpcode, [0, 0], 4);
        Check.True(preparedIds.Contains(10336284u), "PrepareItems must be invoked for flip reward items");
        Check.Equal(0, store.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        var bagAfterFlip = LocalItemRules.All(store.CurrentAssets);
        if (native is not null)
        {
            Check.True(bagAfterFlip.Count(r => r.Template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment) >= 4);
            Check.True(preparedIds.All(id => id is not (10337809 or 10337810 or 490000001)));
        }
        Check.Equal(197u, bagAfterFlip.Single(r => r.Template.TemplateId == 10336284u).Count);
        Check.Equal(66u, bagAfterFlip.Single(r => r.Template.TemplateId == 10337789u).Count);
        Check.Equal(31u, bagAfterFlip.Single(r => r.Template.TemplateId == 10336285u).Count);
        Check.True(flipFrames.Any(p => p.Class == 0 && p.Opcode == 14), "Flip direct delivery must push N14");

        // 3) Solo bid on first auction lot (C1901, price=100,000) auto-settles -> persists auction mail + pushes 188B N97 + N99(1)
        byte[] bidBody = new PacketWriter(5).U8(0).U32(options.BiddingStartPrice).Bytes();
        var bidFrames = await SendAsync(Client110BakalRaidPackets.BiddingBidOpcode, bidBody, 5);
        var allMails = store.Account.Selected!.Gameplay.Mailbox.Mails;
        Check.Equal(1, allMails.Length);
        var auctionMail = allMails.Single(m => m.Sender == "巴卡尔攻坚战竞拍");
        Check.Equal(1, auctionMail.Attachments.Length);
        Check.Equal(10336319u, auctionMail.Attachments[0].Asset.Template.TemplateId);
        Check.Equal(5u, auctionMail.Attachments[0].Asset.Count);

        Check.True(bidFrames.Any(p => p.Class == 0 && p.Opcode == Client110SkillsMailPackets.MailListNoticeOpcode), "Auction settle must push 188B N97");
        var bidN99 = bidFrames.Single(p => p.Class == 0 && p.Opcode == 99);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(bidN99.Body));

        // 4) Idempotency: repeat C652 + C36 must not create duplicate mails or duplicate bag items
        await SendAsync(Client110BakalRaidPackets.SelectRewardCardOpcode, [0, 0], 6);
        await SendAsync(36, new byte[25], 7);
        Check.Equal(1, store.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        Check.Equal(197u, LocalItemRules.All(store.CurrentAssets).Single(r => r.Template.TemplateId == 10336284u).Count);

        // 5) Claim auction attachment via 110CN C95 -> ACK95 + 188B N14 ordinary bag delta refresh
        long auctionClaimId = auctionMail.Attachments[0].ClaimId;
        byte[] c95 = new PacketWriter(13).U8(0).U32(1).I64(auctionClaimId).Bytes();
        var claimFrames = await SendAsync(Client110SkillsMailPackets.ReceiveMailOpcode, c95, 8);
        var bag14 = claimFrames.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(bag14.Body.AsSpan(1)));
        Check.Equal(3 + Client110AssetsPackets.ItemRowBytes, bag14.Body.Length);
        Check.Equal(10336319u, BinaryPrimitives.ReadUInt32LittleEndian(bag14.Body.AsSpan(3 + 2)));
        Check.Equal(10u, BinaryPrimitives.ReadUInt32LittleEndian(bag14.Body.AsSpan(3 + 6)));

        // 6) Verify re-creating a raid directly after clear succeeds with 110CN ServerGroup=1 (wireRaidId>>24 & MatchRaw04),
        //    and ch82 (PreBakal, RaidType=8) town entry sync emits N1220 + N577 so raid list never stalls.
        var recreateFrames = await SendAsync(Client110BakalRaidPackets.CreateOpcode, BuildC656(8, "BakalRound2", hard: 1, modeRadio: 0), 9);
        var ack656Round2 = recreateFrames.Single(p => p.Class == 1 && p.Opcode == Client110BakalRaidPackets.CreateOpcode);
        Check.Equal((byte)1, ack656Round2.Body[0]);
        uint round2RaidId = BinaryPrimitives.ReadUInt32LittleEndian(ack656Round2.Body.AsSpan(1, 4));
        Check.Equal((byte)Client110ChannelDirectoryPackets.DefaultServerGroup, (byte)(round2RaidId >> 24));
        var n578Round2 = recreateFrames.Single(p => p.Class == 0 && p.Opcode == Client110BakalRaidPackets.RaidChangedNoticeOpcode);
        // N578 layout: U32(id) + U32(0) + U32(id) + U32(titleLen) + title + 3*U8 + U32 + 12*U8 + Leader[U16(uid) + U8(MatchRaw04)]
        int titleLen = BinaryPrimitives.ReadInt32LittleEndian(n578Round2.Body.AsSpan(12, 4));
        int leaderMatchRaw04Offset = 16 + titleLen + 3 + 4 + 12 + 2;
        Check.Equal((byte)Client110ChannelDirectoryPackets.DefaultServerGroup, n578Round2.Body[leaderMatchRaw04Offset]);

        // ch82 (PreBakal, Town 161) town entry C120 must emit N1220 (SearchReady) + N577 (RaidList)
        var ch82Outbound = new List<WirePacket>();
        await using var ch82Session = new GameSession(9, chain);
        var ch82Char = character with { Town = 161, Area = 1 };
        var ch82Account = initAccount with { OwnerGuid = ch82Session.Id, Characters = [ch82Char], Selected = ch82Char };
        var ch82Channel = new LocalChannelState(
            LocalChannelKind.SpecialLobby,
            Ready: true,
            Position: new LocalTownPoint(161, 1, 562, 234, 0))
        { SpecialChannelId = LocalChannelCatalog.PreBakalId, PendingPlacement = false };
        await ch82Session.SubmitAsync(new SeedStateCommand(ch82Account, initAssets, ch82Channel));
        var ch82Ctx = new RouteContext(
            ch82Session,
            (raw, _) => { ch82Outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { ChannelId = LocalChannelCatalog.PreBakalId, Client110Bridge = true };
        await routes[120].HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 120, 10, false, [], []), ch82Ctx, CancellationToken.None);
        Check.True(ch82Outbound.Any(p => p.Class == 0 && p.Opcode == Client110BakalRaidPackets.SearchReadyNoticeOpcode),
            "ch82 town entry must emit N1220 SearchReady");
        Check.True(ch82Outbound.Any(p => p.Class == 0 && p.Opcode == Client110BakalRaidPackets.RaidListNoticeOpcode),
            "ch82 town entry must emit N577 RaidList");

        Check.Equal((int?)198, LocalSpecialChannelRules.Client110ResolvedDungeonGate(82, null));
        Check.Equal((int?)118, LocalSpecialChannelRules.Client110ResolvedDungeonGate(82, 118));
        Check.Equal((int?)339, LocalSpecialChannelRules.Client110ResolvedDungeonGate(83, null));
        Check.Equal((int?)347, LocalSpecialChannelRules.Client110ResolvedDungeonGate(84, 330));
        // Bakal ch82 camp must allow native C12 sub-party ("Party : 1") creation after C658 raid start
        Check.True(LocalSpecialChannelRules.IsClient110PartyChannel(82), "Bakal ch82 must allow sub-party C12");
        var bakalLobbyAccount = initAccount with { Phase = LocalEntryPhase.Selected };
        var bakalLobbyChannel = channel with { Kind = LocalChannelKind.SpecialLobby, SpecialChannelId = 82 };
        Check.True(LocalSpecialChannelRules.IsClient110PartyLobby(bakalLobbyAccount, bakalLobbyChannel), "Bakal ch82 Town 152 camp must qualify as party lobby");
        Check.Equal((int?)359, LocalSpecialChannelRules.Client110ResolvedDungeonGate(91, 330));
        Check.Equal((int?)330, LocalSpecialChannelRules.Client110ResolvedDungeonGate(81, 330));
    }

    private sealed class SeedChainExecutor(ICommandExecutor inner) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is SeedStateCommand seed
                ? ValueTask.FromResult(new CommandEffect("Seed", new SeedStateOutcome(seed.States.ToImmutableArray())))
                : inner.ExecuteAsync(command, context, token);
    }

    private sealed class BakalRewardTemplates : ILocalItemTemplates
    {
        private readonly Dictionary<uint, LocalItemTemplate> _items = [];
        public void Add(LocalItemTemplate template) => _items[template.TemplateId] = template;
        public LocalItemTemplate? Get(uint template) => _items.GetValueOrDefault(template);
    }

    internal sealed class DummyCommerceCatalog : ILocalCommerceCatalog
    {
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template) => throw new InvalidDataException("Unused");
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity) => throw new InvalidDataException("Unused");
        public uint SalePrice(uint template) => 0;
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null) => ImmutableDictionary<uint, uint>.Empty;
        public void RequireNpc(LocalCharacter character, uint npc) => throw new InvalidDataException("Unused");
    }

    internal sealed class InMemoryBakalMailStore : ILocalEntryStore, ILocalAssetsStore
    {
        private readonly Dictionary<ushort, LocalAssetsSnapshot> _assetsByChar = [];
        public LocalAccountSnapshot Account { get; private set; } = null!;
        public LocalAssetsSnapshot CurrentAssets => _assetsByChar[Account.Selected!.Id];

        public void Seed(LocalAccountSnapshot account, LocalAssetsSnapshot assets)
        {
            Account = account;
            _assetsByChar[assets.CharacterId] = assets;
        }

        public Task InitializeLocalEntryAsync(CancellationToken token) => Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner, long epoch, CancellationToken token) => Task.FromResult(Account);
        public Task<bool> IsLocalNameAvailableAsync(LocalAccountSnapshot expected, string name, CancellationToken token) => Task.FromResult(true);
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner, CancellationToken token) => throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected, string name, LocalCharacterTemplate template, uint created, CancellationToken token) => throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected, LocalAccountSnapshot next, bool release, CancellationToken token)
            => ValueTask.FromResult<IPreparedLocalEntryWrite>(new EntryWrite(this, next));
        public Task ReleaseOwnerAsync(Guid owner, CancellationToken token) => Task.CompletedTask;

        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
        {
            var selected = expected.Selected ?? throw new LocalEntryLeaseException();
            var stored = _assetsByChar[selected.Id] with
            {
                Owner = expected.OwnerGuid,
                Epoch = expected.Epoch,
                CharacterId = selected.Id,
                Revision = selected.Revision,
                AccountRevision = expected.AssetRevision
            };
            return Task.FromResult(stored);
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
        {
            var actualAssets = MaterializeAssets(before, next);
            var actualAccount = LocalAssetsRules.ProposedGameplayAccount(expected, before, expected.Selected!, actualAssets);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new AssetsWrite(this, actualAccount, actualAssets));
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, CancellationToken token)
        {
            var actualAssets = MaterializeAssets(before, next);
            var materializedCharacter = MaterializeMailbox(nextCharacter);
            var actualAccount = LocalAssetsRules.ProposedGameplayAccount(expected, before, materializedCharacter, actualAssets);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new AssetsWrite(this, actualAccount, actualAssets));
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareTownSceneGameplayChangeAsync(
            LocalAccountSnapshot expected,
            LocalAssetsSnapshot before,
            LocalCharacter nextCharacter,
            LocalAssetsSnapshot next,
            LocalChannelTownScene scene,
            CancellationToken token)
            => PrepareGameplayChangeAsync(expected, before, nextCharacter, next, token);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassCombatAsync(
            LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter character, LocalAssetsSnapshot next,
            LocalBattlePassCombatProof proof, LocalPetGrowthPlan? petGrowth, CancellationToken token)
            => PrepareGameplayChangeAsync(expected, before, character, next, token);

        private static LocalAssetsSnapshot MaterializeAssets(LocalAssetsSnapshot before, LocalAssetsSnapshot planned)
        {
            var all = LocalItemRules.All(planned);
            var materialized = all.Any(r => r.InstanceId == Guid.Empty)
                ? LocalItemRules.WithItems(planned, all.Select(r => r.InstanceId == Guid.Empty ? r with { InstanceId = Guid.NewGuid() } : r)) with { LastMove = planned.LastMove }
                : planned;
            bool sharedChanged = before.AccountCargoGold != planned.AccountCargoGold || before.Cera != planned.Cera
                || before.AccountCargoCapacity != planned.AccountCargoCapacity || !LocalItemRules.SameSharedAssets(before, planned);
            materialized = materialized with { Revision = checked(before.Revision + 1), AccountRevision = before.AccountRevision + (sharedChanged ? 1 : 0) };
            var grants = LocalAssetMutations.Granted(before, materialized);
            return LocalReceiptChanges.MapNewReceipts(before, materialized, receipt =>
                receipt with
                {
                    Revision = materialized.Revision,
                    Grants = LocalReceiptChanges.MaterializedGrants(receipt, materialized, grants)
                });
        }

        private static LocalCharacter MaterializeMailbox(LocalCharacter character)
        {
            var mails = character.Gameplay.Mailbox.Mails;
            if (!mails.Any(m => m.Attachments.Any(a => a.Asset.InstanceId == Guid.Empty)))
                return character;
            var updated = mails.Select(m => m with
            {
                Attachments = m.Attachments.Select(a => a.Asset.InstanceId == Guid.Empty
                    ? a with { Asset = a.Asset with { InstanceId = Guid.NewGuid() } }
                    : a).ToImmutableArray()
            }).ToImmutableArray();
            return character with { Gameplay = character.Gameplay with { Mailbox = character.Gameplay.Mailbox with { Mails = updated } } };
        }

        private sealed class EntryWrite(InMemoryBakalMailStore store, LocalAccountSnapshot proposed) : IPreparedLocalEntryWrite
        {
            public LocalAccountSnapshot Proposed => proposed;
            public void Commit() => store.Account = proposed;
            public void Dispose() { }
        }

        private sealed class AssetsWrite(InMemoryBakalMailStore store, LocalAccountSnapshot account, LocalAssetsSnapshot assets) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount => account;
            public LocalAssetsSnapshot ProposedAssets => assets;
            public void Commit()
            {
                store.Account = account;
                store._assetsByChar[assets.CharacterId] = assets;
            }
            public void Dispose() { }
        }
    }

    private sealed class DelegateHandler(Func<WirePacket, RouteContext, ValueTask<RouteResult>> fn) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => fn(packet, context);
    }

    // -------------------------------------------------------------------------
    // Case 6: Full Bakal pipeline (channel/event/quest unlock + camp sync + C15/C16/C37/C39/C117/C46/C72/C35)
    // -------------------------------------------------------------------------
    private static async Task BakalFullPipelineUnlockCampSyncDungeonAndReturn()
    {
        // 1) 110CN channel script relaxes special/raid channel min level to 1..110 while keeping 100-cap unchanged
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string script110 = Encoding.GetEncoding(54936).GetString(catalog.ChannelScriptFor(client110Bridge: true));
        string category = catalog.Entries.Any(row => row.Id == 23) ? "[none]" : "[elven_guard]";
        Check.True(script110.Contains($"82 `巴卡尔攻坚战` 82 `{category}` 0 0 0 0 0 1 110", StringComparison.Ordinal),
            "110CN channel 82 script must allow Lv.1..110");
        Check.True(script110.Contains($"83 `机械崛起：开战` 83 `{category}` 0 0 0 0 0 1 110", StringComparison.Ordinal),
            "110CN channel 83 Pre-Bakal script must allow Lv.1..110");
        string script100 = Encoding.GetEncoding(54936).GetString(catalog.ChannelScriptFor(client110Bridge: false));
        Check.True(!script100.Contains("82 `巴卡尔攻坚战`", StringComparison.Ordinal)
            && script100.Contains("72 `流放者山脉` 72 `[elven_guard]` 0 0 0 0 0 100 100", StringComparison.Ordinal),
            "Legacy 100-cap channel script must stay isolated from 110CN channels and retain its original level range");

        // 2) All raid open_event switches are permanently open & prerequisite quest 21019 is unlocked in N342
        foreach (ushort ev in new ushort[] { 640, 641, 776, 621, 2449, 414, 462, 482, 642 })
            Check.True(Client110FestivalItemsPackets.AlwaysOpenEndgameEventIds.Contains(ev), $"Missing always-open event {ev}");

        // 3) End-to-end camp position sync + real C15/C16/C37/C39/C117/C46/C72/C35 dungeon loop in ch83 Town 152
        var store = new InMemoryBakalMailStore();
        var templates = new BakalRewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));

        var towns = new BakalCampTownRoutes();
        var bakalBoss = new LocalDungeonMonster(Client110BakalRaidModule.BakalPalacePhase2MonsterCode, 140, Type: 3, BlocksRoom: true);
        var throneRoom = new LocalDungeonRoom(0, 0, 100007763u, [bakalBoss], 0);
        var bakalDef = new LocalDungeonDefinition(100003149u, 1, 0, 0, 0, throneRoom)
        {
            Rooms = [throneRoom],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };
        var dungeons = new SingleBakalDungeonCatalog(bakalDef);
        var quests = new EmptyQuestCatalog();

        ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
        chain = new LocalAssetsExecutor(store, chain, templates);
        chain = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, chain);
        chain = new LocalMailboxPresentationExecutor(chain);
        chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
        chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
        chain = new LocalRevivalExecutor(store, chain);
        chain = new LocalDungeonSettlementExecutor(store, store, chain);
        chain = new SeedChainExecutor(chain);

        await using var session = new GameSession(64, chain);
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261124, 10000, 8000);
        var profile = new LocalGameplayProfile(
            Skills: [new LocalLearnedSkill(1, 1, 0)],
            Progression: progression,
            Quests: LocalQuestState.Empty,
            Initialized: true);
        // Character persisted town is ordinary Seria room (38, 1), currently inside ch83 Town 152 Area 1 waiting room
        var character = new LocalCharacter(
            Id: 1001, StorageSlot: 0, Name: "BakalRunner", Job: 0, Level: 110,
            Created: 1700000000, Revision: 1, Stats: stats,
            Town: 38, Area: 1, X: 562, Y: 234, Direction: 0, State: 0,
            StoredResourceHash: SampleHash)
        {
            Gameplay = profile
        };
        Check.True(
            !Client110QuestsCommerceModule.BuildClearedQuestIds(character, unlockSpecialChannelQuests: true).Contains(21019u),
            "N342 must not fabricate 110 mainline endpoint quest 21019 so clients see real Bakal mainline progression");
        Check.True(
            !Client110QuestsCommerceModule.BuildClearedQuestIds(character, unlockSpecialChannelQuests: true).Contains(12422u),
            "Special channel projection must not complete the Ozma story and hide its NPCs");
        Check.True(
            !Client110QuestsCommerceModule.BuildClearedQuestIds(character, unlockSpecialChannelQuests: false).Contains(21019u),
            "Strict/default N342 projection must not fabricate quest 21019");

        var initAssets = new LocalAssetsSnapshot(session.Id, 1, character.Id, character.Revision, []) { Gold = 500_000, Coin = 10 };
        var initAccount = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, session.Id, 1, LocalEntryPhase.Selected, [character], character);
        var initChannel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 1, 562, 234, 0))
        {
            SpecialChannelId = 82,
            PendingPlacement = false
        };
        store.Seed(initAccount, initAssets);
        await session.SubmitAsync(new SeedStateCommand(initAccount, initAssets, initChannel));

        var outbound = new List<WirePacket>();
        var context = new RouteContext(
            session,
            (raw, _) =>
            {
                outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = 82,
            Client110Bridge = true
        };

        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            ItemTemplates: templates,
            MinimalDungeonClearCount: 0,
            EnableLastBlowTransition: false,
            EnableRetreatPenaltyCooldown: false);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        var entryModule = new LocalEntryModule(store, catalog.ChannelScriptFor(true), () => 28019, catalog);
        var dungeonRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        var innerBakalRoutes = Client110BakalRaidModule.Routes(dungeonRoutes, options, coordinator);
        // Wrap with LocalRaidSharedModule to prove ch83 110CN C652/C660 bypass legacy 100-cap shared raid hijacking.
        var bakalRoutes = new LocalRaidSharedModule(null!, null!, null!, null!).Routes(innerBakalRoutes)
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        async Task<List<WirePacket>> SendAsync(ushort opcode, byte[] body, ushort seq)
        {
            int before = outbound.Count;
            var pkt = PacketCodec.Decode(
                PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, opcode, seq, body),
                TransportKind.Game,
                PacketDirection.ClientToServer);
            await bakalRoutes[opcode].HandleAsync(pkt, context, CancellationToken.None);
            return outbound.Skip(before).ToList();
        }

        // Create raid (C656) -> Assign Red(1) (C661) -> Start raid (C658) -> server LocalChannelState.Position moves from Area 1 to MainBase Area 2!
        await SendAsync(656, BuildC656(8, "FullPipelineBakal", hard: 0, modeRadio: 0), seq: 1);
        await SendAsync(661, new PacketWriter(12).U32(0).U32(character.Id).U32(1).Bytes(), seq: 2);
        var startFrames = await SendAsync(658, [], seq: 3);
        Check.True(startFrames.Any(f => f.Class == 1 && f.Opcode == 658 && f.Body[0] == 1), "C658 must succeed");
        Check.True(startFrames.Any(f => f.Class == 0 && f.Opcode == 23), "C658 must move client into main camp (N23)");
        Check.True(startFrames.Any(f => f.Class == 0 && f.Opcode == 24), "C658 must move client into main camp (N24)");
        Check.Equal((ushort)2, session.Snapshot.Get<LocalChannelState>()!.Position!.Area);

        // Camp warp C2073 -> North camp (Area 3) then back to Main camp (Area 2)
        await SendAsync(2073, new PacketWriter(17).Raw(Make13ByteGarbage(0x05)).U32(3).Bytes(), seq: 3);
        Check.Equal((ushort)3, session.Snapshot.Get<LocalChannelState>()!.Position!.Area);
        await SendAsync(2073, new PacketWriter(17).Raw(Make13ByteGarbage(0x06)).U32(2).Bytes(), seq: 4);
        Check.Equal((ushort)2, session.Snapshot.Get<LocalChannelState>()!.Position!.Area);

        // Select (C15) & Enter (C16) Bakal Palace 100003149 from Area 2 (Gate 198)
        var selFrames = await SendAsync(15, new PacketWriter(4).U32(0).Bytes(), seq: 5);
        Check.True(selFrames.Any(f => f.Class == 1 && f.Opcode == 15 && f.Body[0] == 1), "C15 selector must succeed in Bakal camp");
        Check.True(selFrames.Any(f => f.Class == 0 && f.Opcode == 5), "C15 must send N5 dungeon permissions");

        byte[] enterBody = new PacketWriter(25)
            .U32(100003149u)
            .U8(0)
            .U16(0).U8(0).U8(0).U16(0).U32(0).U8(0).U32(0).U8(0).U32(0)
            .Bytes();
        var enterFrames = await SendAsync(16, enterBody, seq: 6);
        Check.True(enterFrames.Any(f => f.Class == 1 && f.Opcode == 16 && f.Body[0] == 1), "C16 Bakal dungeon entry must succeed");
        Check.True(enterFrames.Any(f => f.Class == 0 && f.Opcode == 28), "C16 must emit N28 dungeon start");
        Check.True(enterFrames.Any(f => f.Class == 0 && f.Opcode == 29), "C16 must emit N29 room/monster spawn");

        var loadedFrames = await SendAsync(37, new byte[8], seq: 7);
        Check.True(loadedFrames.Any(f => f.Class == 1 && f.Opcode == 37 && f.Body[0] == 1), "C37 load ack must succeed");

        // Kill Bakal Boss via 110CN 70B C39 -> DungeonCleared + automatic Bakal raid clear (N588 + N587 + N2068 + N2067)
        ushort bossActor = LocalDungeonNavigation.ActorBase(session.Snapshot.Get<LocalDungeonState>()!);
        byte[] deathBody = new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes)
            .U32(bossActor)
            .U16(character.Id)
            .U64(0).U32(0).U64(0).U32(0)
            .U8(0)
            .Raw(new byte[39])
            .Bytes();
        var killFrames = await SendAsync(39, deathBody, seq: 8);
        Check.True(session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared, "Killing Bakal boss must mark dungeon cleared");
        Check.True(killFrames.Any(f => f.Class == 0 && f.Opcode == 588 && f.Body.Length == 10), "Clearing 100003149 must auto-trigger N588 raid clear");
        Check.True(killFrames.Any(f => f.Class == 0 && f.Opcode == 587), "Clearing 100003149 must emit N587 reward cards");
        Check.True(killFrames.Any(f => f.Class == 0 && f.Opcode == 2068), "Clearing 100003149 must open N2068 auction");

        // Settlement C117(39B) -> C46(49B) -> C72(3B) returns cleanly to Town 152 Area 2 with RaidChannel=83 recovery, then C35(7B) restores camp
        byte[] c117 = new byte[Client110DungeonPackets.BossConfirmationRequestBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(c117.AsSpan(0, 2), character.Id);
        BinaryPrimitives.WriteUInt16LittleEndian(c117.AsSpan(2, 2), bossActor);
        await SendAsync(117, c117, seq: 9);

        byte[] c46 = new byte[42 + 7];
        c46[3] = 1; // member count
        c46[10] = 88; // SSS rank point
        var c46Frames = await SendAsync(46, c46, seq: 10);
        Check.True(!c46Frames.Any(f => f.Class == 0 && (f.Opcode == 34 || f.Opcode == 35)),
            "Bakal raid dungeons (disable clear reward) must suppress ordinary N34/N35 settlement cards");

        var c72Frames = await SendAsync(72, [1, 2, 1], seq: 11);
        Check.True(c72Frames.Any(f => f.Class == 1 && f.Opcode == 72), "C72 exit must reply ACK72");
        var n24Return = c72Frames.Single(f => f.Class == 0 && f.Opcode == 24);
        Check.Equal(152u, BinaryPrimitives.ReadUInt32LittleEndian(n24Return.Body.AsSpan(0, 4)));
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(n24Return.Body.AsSpan(4, 4)));
        var recovery = session.Snapshot.Get<LocalTownRecovery>();
        Check.True(recovery is { RaidChannel: 82 } && recovery.Current(session.Snapshot.Get<LocalAccountSnapshot>()!),
            "C72 return in Bakal ch82 must publish RaidChannel=82 LocalTownRecovery");

        byte[] c35 = new PacketWriter(7).U16(480).U16(240).U8(5).U16(100).Bytes();
        var c35Frames = await SendAsync(35, c35, seq: 12);
        Check.True(c35Frames.Any(f => f.Class == 0 && f.Opcode == 2), "C35 in Bakal camp must restore actor state (N2)");
        Check.True(c35Frames.Any(f => f.Class == 0 && f.Opcode == Client110QuestPackets.ClearedQuestsOpcode), "C35 in Bakal camp must refresh N342");
        Check.True(session.Snapshot.Get<LocalTownRecovery>()?.RunId == Guid.Empty, "C35 must clear pending LocalTownRecovery");

        // C652 reward card flip through LocalRaidSharedModule outer wrapper must reach Bakal coordinator cleanly
        var flipFrames = await SendAsync(652, [0, 0], seq: 13);
        Check.True(flipFrames.Any(f => f.Class == 1 && f.Opcode == 652 && f.Body[0] == 1),
            "C652 in Bakal ch83 must bypass LocalRaidSharedModule and succeed");
    }

    // -------------------------------------------------------------------------
    // Case 7: Real-client C2061 camp pod entry + startRoomOverride + C2072 loading
    //         + C2073 in-dungeon retreat + C2061 cross-dungeon portal + C1353 + mail
    // -------------------------------------------------------------------------
    private static async Task BakalDirectMoveCampCrossGridRetreatAndStateGate()
    {
        var store = new InMemoryBakalMailStore();
        var templates = new BakalRewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));

        var towns = new BakalCampTownRoutes();
        // 1) 主营地悬空港 -> 爆龙王御道 (100003160, 格 19)
        var bruteBoss = new LocalDungeonMonster(109014471u, 140, Type: 3, BlocksRoom: true);
        var roadRoom0 = new LocalDungeonRoom(0, 0, 100007440u, [bruteBoss], 0);
        var roadDef = new LocalDungeonDefinition(100003160u, 1, 0, 0, 0, roadRoom0)
        {
            Rooms = [roadRoom0],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };

        // 2) 北营地传送舱 -> 龙牙廊入口 (100003161, 格 8)，默认 Start=(0,0) 隔断房，实机 C2061 传 StartRoom=(3,0)！
        var steelDragonBoss = new LocalDungeonMonster(109014479u, 140, Type: 3, BlocksRoom: true);
        var isolatedRoom = new LocalDungeonRoom(0, 0, 100007450u, [], 0);
        var northEntryRoom = new LocalDungeonRoom(3, 0, 100007451u, [steelDragonBoss], 0);
        var northDef = new LocalDungeonDefinition(100003161u, 1, 0, 3, 0, isolatedRoom)
        {
            Rooms = [isolatedRoom, northEntryRoom],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };

        // 3) 跨格传送门 -> 爆龙王正殿 (100003149, 格 24)，1 阶段对齐 100003149_bakal.dgn [start map] 强制落入王座 (1,1)
        var bakalBoss = new LocalDungeonMonster(109014482u, 140, Type: 3, BlocksRoom: true);
        var palaceWaitRoom = new LocalDungeonRoom(0, 0, 100007430u, [], 0);
        var palaceBattleRoom = new LocalDungeonRoom(1, 1, 100007434u, [bakalBoss], 0);
        var palacePhaseTwo = new LocalDungeonRoom(1, 5, 100007763u,
            [new LocalDungeonMonster(Client110BakalRaidModule.BakalPalacePhase2MonsterCode, 140, Type: 3, BlocksRoom: true)], 0);
        var palaceDef = new LocalDungeonDefinition(100003149u, 1, 1, 1, 5, palaceWaitRoom)
        {
            Rooms = [palaceWaitRoom, palaceBattleRoom, palacePhaseTwo],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };

        var dungeons = new MultiBakalDungeonCatalog([roadDef, northDef, palaceDef]);
        var quests = new EmptyQuestCatalog();
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);

        ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
        chain = new LocalAssetsExecutor(store, chain, templates);
        chain = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, chain);
        chain = new LocalMailboxPresentationExecutor(chain);
        chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
        chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
        chain = new LocalRevivalExecutor(store, chain);
        chain = new LocalDungeonSettlementExecutor(store, store, chain);
        chain = new SeedChainExecutor(chain);

        await using var session = new GameSession(65, chain);
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261125, 10000, 8000);
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], progression, LocalQuestState.Empty, Initialized: true);
        var character = new LocalCharacter(
            1002, 0, "BakalPodTester", 0, 110, 1700000000, 1, stats,
            38, 1, 562, 234, 0, 0, SampleHash) { Gameplay = profile };

        var initAssets = new LocalAssetsSnapshot(session.Id, 1, character.Id, character.Revision, []) { Gold = 500_000, Coin = 10 };
        var initAccount = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, session.Id, 1, LocalEntryPhase.Selected, [character], character);
        var initChannel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 1, 562, 234, 0))
        {
            SpecialChannelId = 82,
            PendingPlacement = false
        };
        store.Seed(initAccount, initAssets);
        await session.SubmitAsync(new SeedStateCommand(initAccount, initAssets, initChannel));

        var outbound = new List<WirePacket>();
        var context = new RouteContext(
            session,
            (raw, _) =>
            {
                outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = 82,
            Client110Bridge = true
        };

        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            ItemTemplates: templates,
            MinimalDungeonClearCount: 0,
            EnableLastBlowTransition: false,
            EnableRetreatPenaltyCooldown: false);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        var entryModule = new LocalEntryModule(store, catalog.ChannelScriptFor(true), () => 28019, catalog);
        var dungeonRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        var bakalRoutes = Client110BakalRaidModule.Routes(dungeonRoutes, options, coordinator)
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        async Task<List<WirePacket>> SendAsync(ushort opcode, byte[] body, ushort seq)
        {
            int before = outbound.Count;
            var pkt = PacketCodec.Decode(
                PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, opcode, seq, body),
                TransportKind.Game,
                PacketDirection.ClientToServer);
            await bakalRoutes[opcode].HandleAsync(pkt, context, CancellationToken.None);
            return outbound.Skip(before).ToList();
        }

        static byte[] BuildC2061(uint dungeonId, uint diff, int startX, int startY)
            => new PacketWriter(45)
                .Raw(Make13ByteGarbage(0x77))
                .U32(dungeonId)
                .U32(diff)
                .U32(unchecked((uint)startX))
                .U32(unchecked((uint)startY))
                .U32(300u).U32(250u).U32(100u).U32(100u)
                .Bytes();

        // 1) 建团 + C1353 查询 + 未开团前提前发 C2061 必须拒绝（防越权）
        var createFrames = await SendAsync(656, BuildC656(8, "DirectMoveRaid", hard: 0, modeRadio: 0), 1);
        uint wireRaidId = BinaryPrimitives.ReadUInt32LittleEndian(
            createFrames.Single(f => f.Class == 1 && f.Opcode == 656).Body.AsSpan(1, 4));
        await SendAsync(1353, new PacketWriter(5).U8(2).U32(wireRaidId).Bytes(), 2);

        var premature2061 = await SendAsync(2061, BuildC2061(100003160u, 0, 0, 0), 3);
        Check.True(premature2061.Any(f => f.Class == 1 && f.Opcode == 2061 && f.Body[0] == 0),
            "C2061 before C658 raid start must be rejected");

        // 2) 分队 C661 -> 开团 C658 -> N574(StateRaw=2) & N578(StateRaw=2) & 传送至主营地 Area 2
        await SendAsync(661, new PacketWriter(12).U32(0).U32(character.Id).U32(1).Bytes(), 4);
        var startFrames = await SendAsync(658, [], 5);
        var startN574 = startFrames.Single(f => f.Class == 0 && f.Opcode == 574);
        Check.Equal(Client110BakalRaidModule.RaidStateRunning, startN574.Body[0]);
        var startN578 = startFrames.Single(f => f.Class == 0 && f.Opcode == 578);
        int startTitleLen = BinaryPrimitives.ReadInt32LittleEndian(startN578.Body.AsSpan(12, 4));
        Check.Equal(Client110BakalRaidModule.RaidStateRunning, startN578.Body[16 + startTitleLen + 1]);
        Check.Equal((ushort)2, session.Snapshot.Get<LocalChannelState>()!.Position!.Area);

        // 3) 主营地点击普鲁克悬空港发送 C2061 进入 100003160 (0,0) + 仅发 C2072 完成加载
        var enterRoadFrames = await SendAsync(2061, BuildC2061(100003160u, 0, 0, 0), 5);
        Check.True(enterRoadFrames.Any(f => f.Class == 1 && f.Opcode == 2061 && f.Body.Length == 1 && f.Body[0] == 1), "ACK2061 must succeed");
        Check.True(enterRoadFrames.Any(f => f.Class == 0 && f.Opcode == 27), "C2061 must emit N27 loader scene activation");
        Check.True(enterRoadFrames.Any(f => f.Class == 0 && f.Opcode == 28), "C2061 must emit N28 dungeon info");
        Check.True(enterRoadFrames.Any(f => f.Class == 0 && f.Opcode == 29), "C2061 must emit N29 room state");
        Check.True(enterRoadFrames.Any(f => f.Class == 0 && f.Opcode == 2293), "C2061 must broadcast N2293 party location=19");
        Check.Equal(LocalDungeonPhase.Loading, session.Snapshot.Get<LocalDungeonState>()!.Phase);

        var load2072Frames = await SendAsync(2072, [], 6);
        Check.True(load2072Frames.Any(f => f.Class == 1 && f.Opcode == 2072 && f.Body[0] == 1), "ACK2072 must succeed");
        Check.Equal(LocalDungeonPhase.Ready, session.Snapshot.Get<LocalDungeonState>()!.Phase);

        // 4) 在活跃副本内点战况板撤退回北营地（C2073 targetBaseId=3）-> 自动退出副本且无残留 LocalTownRecovery
        var retreatFrames = await SendAsync(2073, new PacketWriter(17).Raw(Make13ByteGarbage(0x88)).U32(3).Bytes(), 7);
        Check.True(retreatFrames.Any(f => f.Class == 1 && f.Opcode == 2073 && f.Body[0] == 1));
        Check.Equal(LocalDungeonPhase.Idle, session.Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.Equal((ushort)3, session.Snapshot.Get<LocalChannelState>()!.Position!.Area);

        // 5) 在北营地点击传送舱发送 C2061 进入 100003161，指定出生房 (3, 0) -> 精准落位 (3, 0) 而非默认 (0, 0)！
        var enterNorthFrames = await SendAsync(2061, BuildC2061(100003161u, 0, 3, 0), 8);
        Check.True(enterNorthFrames.Any(f => f.Class == 1 && f.Opcode == 2061 && f.Body[0] == 1));
        var northRun = session.Snapshot.Get<LocalDungeonState>()!;
        Check.Equal(100003161u, northRun.Definition!.Id);
        Check.Equal((byte)3, northRun.Room!.X);
        Check.Equal((byte)0, northRun.Room!.Y);

        await SendAsync(37, new byte[8], 9);
        await SendAsync(2072, [], 10);

        // 击杀龙牙廊钢铁巨龙 (100003161)，但不回城，直接走出口跨格传送门发送 C2061 切入爆龙王正殿 100003149 (1, 0)！
        ushort northBossActor = LocalDungeonNavigation.ActorBase(session.Snapshot.Get<LocalDungeonState>()!);
        byte[] killNorth = new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes)
            .U32(northBossActor).U16(character.Id).U64(0).U32(0).U64(0).U32(0).U8(0).Raw(new byte[39]).Bytes();
        var killNorthFrames = await SendAsync(39, killNorth, 11);
        Check.True(!killNorthFrames.Any(f => f.Class == 0 && f.Opcode == 2298),
            "Killing 100003161 boss must NOT emit N2298(mode=2) to prevent BakalMapUI +0xd18 OOB crash");
        Check.True(killNorthFrames.Any(f => f.Class == 0 && f.Opcode == 2297),
            "Killing 100003161 boss must still emit N2297 battle log");

        var crossMoveFrames = await SendAsync(2061, BuildC2061(100003149u, 0, 1, 0), 12);
        Check.True(crossMoveFrames.Any(f => f.Class == 1 && f.Opcode == 2061 && f.Body[0] == 1),
            "Cross-dungeon C2061 while previous Bakal dungeon is still active/cleared must succeed seamlessly");
        var palaceRun = session.Snapshot.Get<LocalDungeonState>()!;
        Check.Equal(100003149u, palaceRun.Definition!.Id);
        Check.Equal((byte)1, palaceRun.Room!.X);
        Check.Equal((byte)1, palaceRun.Room!.Y);
        Check.Equal(Client110BakalRaidModule.BakalPalaceFirstEnterMapId, palaceRun.Room!.MapId);

        // 6) 切换并击杀二阶段巴卡尔，通关后回主营地领取翻牌奖励。
        await SendAsync(37, new byte[8], 13);
        byte[] phaseShift = new PacketWriter(39).Raw(Make13ByteGarbage(0x77)).U32(1).U32(5).U8(1)
            .U32(0xFF000000u).U8(0xFF).U16(380).U16(450).U16(0xFFFF).U16(50).U16(50).U16(0).Bytes();
        await SendAsync(2069, phaseShift, 14);
        await SendAsync(37, new byte[8], 15);
        var phaseTwoRun = session.Snapshot.Get<LocalDungeonState>()!;
        Check.Equal(100007763u, phaseTwoRun.Room!.MapId);
        ushort bakalActor = LocalDungeonNavigation.ActorBase(phaseTwoRun);
        byte[] killBakal = new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes)
            .U32(bakalActor).U16(character.Id).U64(0).U32(0).U64(0).U32(0).U8(0).Raw(new byte[39]).Bytes();
        var killBakalFrames = await SendAsync(39, killBakal, 16);
        Check.True(killBakalFrames.Any(f => f.Class == 0 && f.Opcode == 574 && f.Body[0] == Client110BakalRaidModule.RaidStateCleared));
        Check.True(killBakalFrames.Any(f => f.Class == 0 && f.Opcode == 588));

        byte[] c117 = new byte[Client110DungeonPackets.BossConfirmationRequestBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(c117.AsSpan(0, 2), character.Id);
        BinaryPrimitives.WriteUInt16LittleEndian(c117.AsSpan(2, 2), bakalActor);
        await SendAsync(117, c117, 17);
        byte[] c46 = new byte[49]; c46[3] = 1; c46[10] = 95;
        await SendAsync(46, c46, 18);
        await SendAsync(72, [1, 2, 1], 19);

        byte[] c35 = new PacketWriter(7).U16(480).U16(240).U8(5).U16(100).Bytes();
        var landFrames = await SendAsync(35, c35, 20);
        Check.True(landFrames.Any(f => f.Class == 0 && f.Opcode == 14),
            "First C35 after returning from cleared Bakal raid must immediately deliver flip reward directly to bag (N14)");
        Check.Equal(0, store.Account.Selected!.Gameplay.Mailbox.Mails.Length);
    }

    // -------------------------------------------------------------------------
    // Case 8: N572=0 open gate, N570 dragon HP/init/anger sync, and 3-lane invader waves
    // -------------------------------------------------------------------------
    private static Dictionary<uint, uint> ParseSymbolsN570(byte[] body)
    {
        var map = new Dictionary<uint, uint>();
        byte count = body[0];
        for (int i = 0; i < count; i++)
        {
            uint key = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1 + i * 8, 4));
            uint val = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(5 + i * 8, 4));
            map[key] = val;
        }
        return map;
    }

    internal sealed class ManualTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _utc = initialUtc;
        public override DateTimeOffset GetUtcNow() => _utc;
        public void AdvanceSeconds(long seconds) => _utc = _utc.AddSeconds(seconds);
        public void AdvanceMilliseconds(long milliseconds) => _utc = _utc.AddMilliseconds(milliseconds);
    }

    private static async Task BakalN572OpenN570DragonHpAndInvaderWaves()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            Clock: clock,
            EnableInvaderWaveTimer: false,
            EnableEmptyPalaceAnger: false);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        await using var harness = await CreateHarnessAsync(channelId: 83, townId: 152, area: 1, options: options, coordinator: coordinator);

        await harness.SendAsync(656, BuildC656(8, "WaveTest", hard: 0, modeRadio: 0), seq: 1);
        await harness.SendAsync(661, new PacketWriter(12).U32(0).U32(1001).U32(1).Bytes(), seq: 2);
        var startFrames = await harness.SendAsync(658, [], seq: 3);
        Check.True(startFrames.Any(f => f.Class == 0 && f.Opcode == 570));

        // 1) 上报巴卡尔血量 (slot 24 -> 7200) 必须同步广播 N570 (Symbol 201 = 7200)
        var hpFrames = await harness.SendAsync(2070, new PacketWriter(23).Raw(Make13ByteGarbage(0x09)).U8(1).U32(24).U32(7200).U8(0).Bytes(), seq: 3);
        var hpSyms = ParseSymbolsN570(hpFrames.Single(f => f.Class == 0 && f.Opcode == 570).Body);
        Check.Equal(7200u, hpSyms[Client110BakalRaidModule.SymbolBakalHp]);

        // 2) 开团 +5s：三路守门将同步出兵 (slot 8 黄路 / slot 19 红路 / slot 48 绿路)
        clock.AdvanceSeconds(5);
        harness.ClearOutbound();
        Check.True(await coordinator.AdvanceInvaderWavesAsync(harness.Context, sequence: 4, CancellationToken.None) > 0);
        var spawnN2294 = harness.Outbound.Single(f => f.Class == 0 && f.Opcode == 2294);
        Check.Equal((byte)3, spawnN2294.Body[0]);
        uint[] spawnedLocs = Enumerable.Range(0, 3)
            .Select(i => BinaryPrimitives.ReadUInt32LittleEndian(spawnN2294.Body.AsSpan(1 + i * 19 + 4, 4)))
            .OrderBy(x => x)
            .ToArray();
        Check.Equal(8u, spawnedLocs[0]);
        Check.Equal(19u, spawnedLocs[1]);
        Check.Equal(48u, spawnedLocs[2]);

        // 3) 连续 3 次 +60s 推进到营地前一格 (11 / 22 / 51)
        for (int step = 0; step < 3; step++)
        {
            clock.AdvanceSeconds(60);
            harness.ClearOutbound();
            Check.True(await coordinator.AdvanceInvaderWavesAsync(harness.Context, sequence: (ushort)(5 + step), CancellationToken.None) > 0);
            var moveN2294 = harness.Outbound.Single(f => f.Class == 0 && f.Opcode == 2294);
            Check.Equal((byte)6, moveN2294.Body[0]); // 3 条路线各 1 条旧格清除 + 1 条新格刷新
        }

        // 4) 再 +60s 撞击三大营地 -> N2298(event=13) × 3 + N570(BAKAL ANGER = 6000)
        clock.AdvanceSeconds(60);
        harness.ClearOutbound();
        Check.True(await coordinator.AdvanceInvaderWavesAsync(harness.Context, sequence: 8, CancellationToken.None) > 0);
        Check.Equal(3, harness.Outbound.Count(f => f.Class == 0 && f.Opcode == 2298));
        var angerSyms = ParseSymbolsN570(harness.Outbound.Single(f => f.Class == 0 && f.Opcode == 570).Body);
        Check.Equal(6000u, angerSyms[Client110BakalRaidModule.SymbolBakalAnger]);

        // 5) 击杀巴斯利斯克 (100003157)：N573 保持 Open(0)、N570 置 SymbolIsExistBasilisk=0，且下一波仅黄/绿 2 路出兵
        harness.ClearOutbound();
        Check.True(await coordinator.CommitDungeonClearAsync(harness.Context, 100003157u, sequence: 9, CancellationToken.None));
        var basiliskN573 = harness.Outbound.Single(f => f.Class == 0 && f.Opcode == 573);
        Check.Equal(Client110BakalRaidModule.DungeonStateOpen, basiliskN573.Body[5]);
        var basiliskSyms = ParseSymbolsN570(harness.Outbound.Single(f => f.Class == 0 && f.Opcode == 570).Body);
        Check.Equal(0u, basiliskSyms[Client110BakalRaidModule.SymbolIsExistBasilisk]);

        clock.AdvanceSeconds(390);
        harness.ClearOutbound();
        Check.True(await coordinator.AdvanceInvaderWavesAsync(harness.Context, sequence: 10, CancellationToken.None) > 0);
        var nextWaveN2294 = harness.Outbound.Single(f => f.Class == 0 && f.Opcode == 2294);
        Check.Equal((byte)2, nextWaveN2294.Body[0]);
        uint[] nextLocs = Enumerable.Range(0, 2)
            .Select(i => BinaryPrimitives.ReadUInt32LittleEndian(nextWaveN2294.Body.AsSpan(1 + i * 19 + 4, 4)))
            .OrderBy(x => x)
            .ToArray();
        Check.Equal(8u, nextLocs[0]);
        Check.Equal(48u, nextLocs[1]);
    }

    // -------------------------------------------------------------------------
    // Case 9: N2294 monster AuxSigned0..2 buff icons match bakalmonster.cos and grant identical buffs on clear
    // -------------------------------------------------------------------------
    private static async Task BakalMonsterBuffSlotsAndClearRewardMatch(Client110BakalMonsterBuffCatalog? buffCatalog = null)
    {
        static Dictionary<uint, (uint MonsterType, sbyte B0, sbyte B1, sbyte B2)> ParseMonsterBuffsN2294(byte[] body)
        {
            byte count = body[0];
            var map = new Dictionary<uint, (uint, sbyte, sbyte, sbyte)>(count);
            for (int i = 0; i < count; i++)
            {
                int off = 1 + i * 19;
                uint monType = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(off, 4));
                uint loc = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(off + 4, 4));
                sbyte b0 = unchecked((sbyte)body[off + 16]);
                sbyte b1 = unchecked((sbyte)body[off + 17]);
                sbyte b2 = unchecked((sbyte)body[off + 18]);
                map[loc] = (monType, b0, b1, b2);
            }
            return map;
        }

        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 25, 13, 0, 0, TimeSpan.Zero));
        var options = new Client110BakalRaidOptions(StrictGates: false, Clock: clock, EnableInvaderWaveTimer: false, MonsterBuffCatalog: buffCatalog);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        await using var harness = await CreateHarnessAsync(channelId: 83, townId: 152, area: 1, options: options, coordinator: coordinator);

        // 普通模式建团 -> 分配红队 -> 开团
        await harness.SendAsync(656, BuildC656(8, "BuffIconNormal", hard: 0, modeRadio: 0), seq: 1);
        await harness.SendAsync(661, new PacketWriter(12).U32(0).U32(1001).U32(1).Bytes(), seq: 2);
        var startFrames = await harness.SendAsync(658, [], seq: 3);
        var n2294 = startFrames.Single(f => f.Class == 0 && f.Opcode == 2294);
        var byLoc = ParseMonsterBuffsN2294(n2294.Body);

        const sbyte None = (sbyte)Client110BakalRaidPackets.BuffIdNone;
        // 巴卡尔(24): 无 Buff
        Check.Equal((1u, None, None, None), byLoc[24u]);
        if (buffCatalog is null)
        {
            // 邪龙(12) / 冰龙(26) / 狂龙(40): 普通给 2 个团长支援技能图标 (22, 20)
            Check.Equal((2u, (sbyte)Client110BakalRaidPackets.RaidBuffAddDamage, (sbyte)Client110BakalRaidPackets.RaidBuffAllImmune, None), byLoc[12u]);
            Check.Equal((3u, (sbyte)Client110BakalRaidPackets.RaidBuffAddDamage, (sbyte)Client110BakalRaidPackets.RaidBuffAllImmune, None), byLoc[26u]);
            Check.Equal((4u, (sbyte)Client110BakalRaidPackets.RaidBuffAddDamage, (sbyte)Client110BakalRaidPackets.RaidBuffAllImmune, None), byLoc[40u]);
            // 巴斯利斯克(23): 随机团长支援(10); 格尔达(25): 邪龙免疫(0)+防御提升(7)
            Check.Equal((5u, (sbyte)Client110BakalRaidPackets.BuffAddRandomRaidBuff, None, None), byLoc[23u]);
            Check.Equal((7u, (sbyte)Client110BakalRaidPackets.BuffSparazziDragonImmune, (sbyte)Client110BakalRaidPackets.BuffAddDefense, None), byLoc[25u]);
            // 布洛娜(7): 冰龙免疫(1); 宁帕(47): 邪龙免疫(0)
            Check.Equal((6u, (sbyte)Client110BakalRaidPackets.BuffSkasaDragonImmune, None, None), byLoc[7u]);
            Check.Equal((8u, (sbyte)Client110BakalRaidPackets.BuffSparazziDragonImmune, None, None), byLoc[47u]);
        }
        else
        {
            foreach (uint loc in new[] { 12u, 26u, 40u })
            {
                var dragon = byLoc[loc];
                Check.True(dragon.B0 is >= 0 and <= 4 && dragon.B1 is >= 0 and <= 4 && dragon.B0 != dragon.B1);
            }
            Check.Equal((sbyte)Client110BakalRaidPackets.BuffAddRandomRaidBuff, byLoc[23u].B0);
            Check.True(byLoc[7u].B0 is (sbyte)Client110BakalRaidPackets.BuffSkasaDragonImmune or (sbyte)Client110BakalRaidPackets.BuffHismaDragonImmune);
        }

        // 推进 +5s 刷出三路进攻小怪：钢龙(13)->防御提升/CD/药水/随机支援(12..15)
        clock.AdvanceSeconds(5);
        harness.ClearOutbound();
        Check.True(await coordinator.AdvanceInvaderWavesAsync(harness.Context, sequence: 3, CancellationToken.None) > 0);
        var waveMap = ParseMonsterBuffsN2294(harness.Outbound.Single(f => f.Class == 0 && f.Opcode == 2294).Body);
        if (buffCatalog is null)
            Check.Equal((13u, (sbyte)Client110BakalRaidPackets.BuffAddDefense, None, None), waveMap[8u]);
        else
            Check.True(waveMap[8u] is { MonsterType: 13u, B0: >= 12 and <= 15, B1: None, B2: None });
        clock.AdvanceSeconds(60);
        harness.ClearOutbound();
        Check.True(await coordinator.AdvanceInvaderWavesAsync(harness.Context, sequence: 4, CancellationToken.None) > 0);
        var progressed = ParseMonsterBuffsN2294(harness.Outbound.Single(f => f.Class == 0 && f.Opcode == 2294).Body);
        Check.Equal(waveMap[8u], progressed[9u]);

        // 击杀布洛娜(100003154, slot 7)：N2297 战报中的 BuffId1 必须等于怪物显示的 BuffSkasaDragonImmune(1)，且清空怪物槽位回 BuffIdNone
        harness.ClearOutbound();
        Check.True(await coordinator.CommitDungeonClearAsync(harness.Context, 100003154u, sequence: 4, CancellationToken.None));
        var clearMon = ParseMonsterBuffsN2294(harness.Outbound.Single(f => f.Class == 0 && f.Opcode == 2294).Body);
        Check.Equal((0u, None, None, None), clearMon[7u]);
        var n2297 = harness.Outbound.Single(f => f.Class == 0 && f.Opcode == 2297);
        uint logBuff1 = BinaryPrimitives.ReadUInt32LittleEndian(n2297.Body.AsSpan(6, 4));
        Check.Equal((uint)byLoc[7u].B0, logBuff1);
    }

    // -------------------------------------------------------------------------
    // Case 10: Multi-party Bakal recruit, 4-member cap, N11->N9->N11->N26 P2P,
    //          C2061 subparty co-op entry, camp raid isolation, leader handoff & disconnect
    // -------------------------------------------------------------------------
    private static async Task BakalMultiPartyRecruitAssignP2pDirectMoveCampIsolationAndDisconnect()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 26, 16, 0, 0, TimeSpan.Zero));
        var options = new Client110BakalRaidOptions(StrictGates: false, Clock: clock, EnableInvaderWaveTimer: false);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);

        var templates = new BakalRewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        var towns = new BakalCampTownRoutes();
        var quests = new EmptyQuestCatalog();

        var blonaBoss = new LocalDungeonMonster(109014472u, 140, Type: 3, BlocksRoom: true);
        var blonaRoom = new LocalDungeonRoom(0, 0, 100007525u, [blonaBoss], 0);
        var blonaDef = new LocalDungeonDefinition(100003154u, 1, 0, 0, 0, blonaRoom)
        {
            Rooms = [blonaRoom], BasisLevel = 140, ResourceHash = SampleHash, SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0, RoomFatigueCost = 0, DisableDrops = true, DisableClearReward = true,
            DisableExperience = true, UsesOrdinaryRewards = false, UsesOrdinaryMonsterDrops = false, ExperienceMultiplier = 0
        };
        var basiliskBoss = new LocalDungeonMonster(109014473u, 140, Type: 3, BlocksRoom: true);
        var basiliskRoom = new LocalDungeonRoom(0, 0, 100007484u, [basiliskBoss], 0);
        var basiliskDef = new LocalDungeonDefinition(100003157u, 1, 0, 0, 0, basiliskRoom)
        {
            Rooms = [basiliskRoom], BasisLevel = 140, ResourceHash = SampleHash, SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0, RoomFatigueCost = 0, DisableDrops = true, DisableClearReward = true,
            DisableExperience = true, UsesOrdinaryRewards = false, UsesOrdinaryMonsterDrops = false, ExperienceMultiplier = 0
        };
        var dungeons = new MultiBakalDungeonCatalog([blonaDef, basiliskDef]);
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);

        var entryModule = new LocalEntryModule(new InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);
        var baseRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        baseRoutes = Client110BakalRaidModule.Routes(baseRoutes, options, coordinator);
        baseRoutes = Client110SocialModule.Routes(baseRoutes, bakalRaid: coordinator);
        var routeMap = baseRoutes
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
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261126, 10000, 8000);
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], progression, LocalQuestState.Empty, Initialized: true);

        var allContexts = new List<RouteContext>();
        var sessions = new List<GameSession>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();

        async Task<RouteContext> SpawnPlayerAsync(ushort uid, string name, uint peerKey, ushort port)
        {
            var store = new InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChainExecutor(chain);

            var session = new GameSession(65, chain);
            sessions.Add(session);
            var list = new List<WirePacket>();
            framesBySession[session.Id] = list;

            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 1, 500, 220, 0, 0, SampleHash) { Gameplay = profile };
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 10 };
            var account = new LocalAccountSnapshot($"cloud:{uid}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 1, 500, 220, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false
            };
            var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch,
                new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, port, 1, 1400), 1);
            store.Seed(account, assets);
            await session.SubmitAsync(new SeedStateCommand(account, assets, chan, peerState));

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

        async Task DispatchAsync(RouteContext ctx, ushort opcode, byte[] body, ushort seq)
        {
            await routeMap[opcode].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, []),
                ctx, CancellationToken.None);
        }

        void ClearAllFrames()
        {
            foreach (var list in framesBySession.Values) list.Clear();
        }

        try
        {
            var p1 = await SpawnPlayerAsync(2101, "RedLead", 1001u, 15001);
            var p2 = await SpawnPlayerAsync(2102, "RedTwo", 1002u, 15002);
            var p3 = await SpawnPlayerAsync(2103, "RedThree", 1003u, 15003);
            var p4 = await SpawnPlayerAsync(2104, "RedFour", 1004u, 15004);
            var p5 = await SpawnPlayerAsync(2105, "YellowLead", 1005u, 15005);
            var p6 = await SpawnPlayerAsync(2106, "YellowTwo", 1006u, 15006);
            var outsider = await SpawnPlayerAsync(2107, "SoloGuest", 1007u, 15007);
            var raidBLead = await SpawnPlayerAsync(2108, "RaidBLead", 1008u, 15008);

            // 1. P1 建团（初始未分配 0，招募期不发 N9）；P2..P5 通过 13B/15B C10(kind=10) 申请入团，测试团长拒绝(9B C11->N8)与同意(7B C11)
            await DispatchAsync(p1, Client110BakalRaidPackets.CreateOpcode, BuildC656(8, "MultiTeamRaid", hard: 0, modeRadio: 0), 1);
            Check.True(!framesBySession[p1.Session.Id].Any(f => f.Class == 0 && f.Opcode == 9), "Recruiting C656 must not emit N9 party before start");
            uint raidAId = coordinator.TryGetRaidId(p1.Session.Id)!.Value;

            // 先测试 P2 申请 -> 团长用 9B C11(0x85) 拒绝 -> P2 收到 N8(kind=10)
            ClearAllFrames();
            await DispatchAsync(p2, LocalRaidRecruitPackets.ApplyOpcode,
                new PacketWriter(15).U16(2101).U8(10).U32(55000).U32(1).U32(0).Bytes(), 8);
            ClearAllFrames();
            await DispatchAsync(p1, LocalRaidRecruitPackets.ReplyOpcode,
                new PacketWriter(9).U16(2102).U8(10).U32(0).U16(0x85).Bytes(), 9);
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 1 && f.Opcode == 11 && f.Body[0] == 1));
            Check.True(framesBySession[p2.Session.Id].Any(f => f.Class == 0 && f.Opcode == 8 && f.Body.Length == 7 && f.Body[2] == 10),
                "Declining Bakal applicant via 9B C11(0x85) must notify applicant with N8(kind=10)");
            Check.Equal((uint?)null, coordinator.TryGetRaidId(p2.Session.Id));

            // P2..P5 正常申请并由团长同意入团（严格 100 级：招募期不发 N9）
            RouteContext[] applicants = [p2, p3, p4, p5];
            for (int i = 0; i < applicants.Length; i++)
            {
                ClearAllFrames();
                byte[] applyBody = i % 2 == 0
                    ? new PacketWriter(15).U16(2101).U8(10).U32(55000).U32(1).U32(0).Bytes() // 110CN 15B form
                    : new PacketWriter(13).U16(2101).U8(10).U32(55000).U16(1).U32(0).Bytes(); // 13B legacy form
                await DispatchAsync(applicants[i], LocalRaidRecruitPackets.ApplyOpcode, applyBody, (ushort)(10 + i));
                Check.True(framesBySession[applicants[i].Session.Id].Any(f => f.Class == 1 && f.Opcode == 10 && f.Body[0] == 1));
                var leaderN7 = framesBySession[p1.Session.Id].Single(f => f.Class == 0 && f.Opcode == 7);
                Check.Equal(LocalRaidRecruitPackets.RequestedBytes110, leaderN7.Body.Length);
                Check.Equal((ushort)(2102 + i), BinaryPrimitives.ReadUInt16LittleEndian(leaderN7.Body));

                ClearAllFrames();
                byte[] replyBody = new PacketWriter(7).U16((ushort)(2102 + i)).U8(10).U32(0).Bytes();
                await DispatchAsync(p1, LocalRaidRecruitPackets.ReplyOpcode, replyBody, (ushort)(20 + i));
                Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 1 && f.Opcode == 11 && f.Body[0] == 1));
                Check.True(framesBySession[applicants[i].Session.Id].Any(f => f.Class == 0 && f.Opcode == 578));
                Check.True(!framesBySession[applicants[i].Session.Id].Any(f => f.Class == 0 && f.Opcode == 9),
                    "Recruiting approval must not emit N9 party before raid start");
            }

            // 测试团长主动邀请无团玩家 P6：C10(kind=10, target=2106) -> P6 收到 Mode0 + 19B N7 -> P6 先拒绝(9B C11->P1 收 N8) -> 再邀请并 7B C11 接受入团
            ClearAllFrames();
            await DispatchAsync(p1, LocalRaidRecruitPackets.ApplyOpcode,
                new PacketWriter(15).U16(2106).U8(10).U32(55000).U32(1).U32(0).Bytes(), 25);
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 1 && f.Opcode == 10 && f.Body[0] == 1), "Leader invite C10 must succeed");
            var inviteeN7 = framesBySession[p6.Session.Id].Single(f => f.Class == 0 && f.Opcode == 7);
            Check.Equal(LocalRaidRecruitPackets.RequestedBytes110, inviteeN7.Body.Length);
            Check.Equal((ushort)2101, BinaryPrimitives.ReadUInt16LittleEndian(inviteeN7.Body));

            ClearAllFrames();
            await DispatchAsync(p6, LocalRaidRecruitPackets.ReplyOpcode,
                new PacketWriter(9).U16(2101).U8(10).U32(0).U16(0x85).Bytes(), 26);
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 0 && f.Opcode == 8 && f.Body[2] == 10), "Leader must receive N8 when invitee declines");
            Check.Equal((uint?)null, coordinator.TryGetRaidId(p6.Session.Id));

            ClearAllFrames();
            await DispatchAsync(p1, LocalRaidRecruitPackets.ApplyOpcode,
                new PacketWriter(15).U16(2106).U8(10).U32(55000).U32(1).U32(0).Bytes(), 27);
            ClearAllFrames();
            await DispatchAsync(p6, LocalRaidRecruitPackets.ReplyOpcode,
                new PacketWriter(7).U16(2101).U8(10).U32(0).Bytes(), 28);
            Check.True(framesBySession[p6.Session.Id].Any(f => f.Class == 1 && f.Opcode == 11 && f.Body[0] == 1));
            Check.True(framesBySession[p6.Session.Id].Any(f => f.Class == 0 && f.Opcode == 578));
            Check.Equal(raidAId, coordinator.TryGetRaidId(p6.Session.Id));

            // C883 查询目标攻坚队信息
            ClearAllFrames();
            await DispatchAsync(outsider, LocalRaidRecruitPackets.TargetInfoOpcode, new PacketWriter(4).U8(1).U16(2101).U8(0).Bytes(), 30);
            var ack883 = framesBySession[outsider.Session.Id].Single(f => f.Class == 1 && f.Opcode == 883);
            Check.Equal((byte)1, ack883.Body[0]);
            Check.Equal(raidAId, BinaryPrimitives.ReadUInt32LittleEndian(ack883.Body.AsSpan(1, 4)));
            Check.Equal((ushort)2101, BinaryPrimitives.ReadUInt16LittleEndian(ack883.Body.AsSpan(5, 2)));
            Check.Equal((byte)6, ack883.Body[7]);

            // 2. 分队编组：严格 100 级模式——P1..P6 初始均在待编队(0)，未全员分队时点 C658 必须被拒
            ClearAllFrames();
            await DispatchAsync(p1, 658, [], 30);
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 1 && f.Opcode == 658 && f.Body[0] == 0),
                "C658 with unassigned raid members must be rejected");

            static byte[] BuildC661(uint action, uint uid, uint party)
                => new PacketWriter(12).U32(action).U32(uid).U32(party).Bytes();
            await DispatchAsync(p1, 661, BuildC661(0, 2101, 1), 31);
            await DispatchAsync(p1, 661, BuildC661(0, 2102, 1), 32);
            await DispatchAsync(p1, 661, BuildC661(0, 2103, 1), 33);
            await DispatchAsync(p1, 661, BuildC661(0, 2104, 1), 34);
            await DispatchAsync(p1, 661, BuildC661(0, 2105, 2), 35);
            await DispatchAsync(p1, 661, BuildC661(0, 2106, 2), 36);

            // 验证 C661 Value=0 可将队员移回待编队区(0)，再重新分配回黄队(2)
            await DispatchAsync(p1, 661, BuildC661(0, 2106, 0), 37);
            Check.True(!coordinator.AreSamePartyPeers(p5.Session.Id, p6.Session.Id), "Moving P6 to unassigned (0) must remove from yellow party");
            await DispatchAsync(p1, 661, BuildC661(0, 2106, 2), 38);

            ClearAllFrames();
            await DispatchAsync(p1, 661, BuildC661(0, 2105, 1), 39);
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 1 && f.Opcode == 661 && f.Body[0] == 0), "5th member in red party must be rejected");
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 0 && f.Opcode == LocalServerNoticePackets.Opcode));

            // 校验同小队判定与招募期尚未建游戏内小队
            Check.True(coordinator.AreSamePartyPeers(p1.Session.Id, p2.Session.Id));
            Check.True(coordinator.AreSamePartyPeers(p5.Session.Id, p6.Session.Id));
            Check.True(!coordinator.AreSamePartyPeers(p1.Session.Id, p5.Session.Id));
            Check.Equal((ushort?)null, coordinator.TryGetActivePartyWireId(p1.Session.Id));

            // 3. 开团 C658 -> 按分队正式组成游戏内小队（N11->N9->N11->N26 + N581），全员入主营地 Area 2 并互发营地同屏 N2 Mode0 + N23(State|1)
            ClearAllFrames();
            await DispatchAsync(p1, 658, [], 40);
            Check.True(coordinator.TryGetActivePartyWireId(p1.Session.Id) is > 0);
            var p2StartPartySeq = framesBySession[p2.Session.Id]
                .Where(f => f.Class == 0 && f.Opcode is 11 or 9 or 26)
                .Select(f => f.Opcode)
                .ToArray();
            Check.True(p2StartPartySeq.SequenceEqual(new ushort[] { 11, 9, 11, 26 }),
                $"Expected N11->N9->N11->N26 on raid start, got [{string.Join(",", p2StartPartySeq)}]");
            Check.True(framesBySession[p2.Session.Id].Any(f => f.Class == 0 && f.Opcode == 581), "N581 must be sent on raid start");
            Check.True(framesBySession[p2.Session.Id].Any(f => f.Class == 0 && f.Opcode == 23 && f.Body.Length == 16 && (f.Body[15] & 1) == 1),
                "Camp visibility must broadcast N23 with AreaState bit0 to teammates upon raid start");

            // 承接 N581 触发的自动 C11(kind=0) 入队确认
            ClearAllFrames();
            await DispatchAsync(p2, 11, new PacketWriter(7).U16(2101).U8(0).U32(0).Bytes(), 40);
            Check.True(framesBySession[p2.Session.Id].Any(f => f.Class == 1 && f.Opcode == 11 && f.Body[0] == 1),
                "Auto C11(kind=0) after N581 must be acknowledged cleanly by Bakal coordinator");

            // 运行期 C2 P2P 重注册刷新仍遵循 N11->N9->N11->N26
            ClearAllFrames();
            await coordinator.OnPeerRegisteredAsync(p1, CancellationToken.None);
            var p2Sequence = framesBySession[p2.Session.Id]
                .Where(f => f.Class == 0 && f.Opcode is 11 or 9 or 26)
                .Select(f => f.Opcode)
                .ToArray();
            Check.True(p2Sequence.SequenceEqual(new ushort[] { 11, 9, 11, 26 }),
                $"Expected N11->N9->N11->N26 order, got [{string.Join(",", p2Sequence)}]");

            static byte[] BuildC2061(int dungeonId, uint diff = 0, int startX = -1, int startY = -1)
                => new PacketWriter(45)
                    .Raw(Make13ByteGarbage(7))
                    .I32(dungeonId).U32(diff).I32(startX).I32(startY)
                    .I32(0).I32(0).I32(0).I32(0)
                    .Bytes();

            ClearAllFrames();
            await DispatchAsync(p2, 2061, BuildC2061(100003154), 41);
            Check.True(framesBySession[p2.Session.Id].Any(f => f.Class == 1 && f.Opcode == 2061 && f.Body[0] == 0), "Non-leader follower cannot initiate C2061");

            ClearAllFrames();
            await DispatchAsync(p1, 2061, BuildC2061(100003154), 42);
            var redLeaderRun = p1.Session.Snapshot.Get<LocalDungeonState>()!;
            foreach (var red in new[] { p1, p2, p3, p4 })
            {
                var redRun = red.Session.Snapshot.Get<LocalDungeonState>()!;
                Check.Equal(100003154u, redRun.Definition?.Id);
                Check.Equal(redLeaderRun.RunId, redRun.RunId);
                Check.Equal(redLeaderRun.Seed, redRun.Seed);
                Check.True(framesBySession[red.Session.Id].Any(f => f.Class == 0 && f.Opcode == 26));
                Check.True(framesBySession[red.Session.Id].Any(f => f.Class == 0 && f.Opcode == 27));
            }
            Check.Equal((LocalDungeonState?)null, p5.Session.Snapshot.Get<LocalDungeonState>());
            Check.Equal((LocalDungeonState?)null, p6.Session.Snapshot.Get<LocalDungeonState>());

            ClearAllFrames();
            await DispatchAsync(p5, 2061, BuildC2061(100003157), 43);
            foreach (var yellow in new[] { p5, p6 })
            {
                Check.Equal(100003157u, yellow.Session.Snapshot.Get<LocalDungeonState>()?.Definition?.Id);
                Check.True(framesBySession[yellow.Session.Id].Any(f => f.Class == 0 && f.Opcode == 27));
            }

            // 红队队长 C2073 撤退主营地 -> 红队 4 人全部退出副本回到营地 Area 2，黄队 2 人留在 100003157 不受影响
            ClearAllFrames();
            byte[] c2073MainBase = new PacketWriter(17).Raw(Make13ByteGarbage(9)).U32(2).Bytes();
            await DispatchAsync(p1, 2073, c2073MainBase, 44);
            foreach (var red in new[] { p1, p2, p3, p4 })
            {
                var runState = red.Session.Snapshot.Get<LocalDungeonState>();
                Check.True(runState is null || runState.Phase == LocalDungeonPhase.Idle);
                Check.Equal((ushort)2, red.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);
            }
            Check.Equal(100003157u, p5.Session.Snapshot.Get<LocalDungeonState>()?.Definition?.Id);
            Check.Equal(100003157u, p6.Session.Snapshot.Get<LocalDungeonState>()?.Definition?.Id);

            // 4. 巴卡尔营地隔离：未入团路人 C36 切入 Area=2 被拒；B 团分队后开团进 Area=2，A 团在 Area=2 移动仅同团看见，B 团收到 0 帧
            ClearAllFrames();
            byte[] c36Camp2 = new PacketWriter(25).U32(152).U32(2).U16(500).U16(220).U8(5).U32(152).U16(1).U32(0).U8(0).U8(0).Bytes();
            await DispatchAsync(outsider, LocalEntryPackets.TownChangeOpcode, c36Camp2, 50);
            Check.True(framesBySession[outsider.Session.Id].Any(f => f.Class == 1 && f.Opcode == LocalEntryPackets.TownChangeOpcode && f.Body[0] == 0));
            Check.True(framesBySession[outsider.Session.Id].Any(f => f.Class == 0 && f.Opcode == LocalServerNoticePackets.Opcode));

            await DispatchAsync(raidBLead, Client110BakalRaidPackets.CreateOpcode, BuildC656(8, "RaidB", hard: 0, modeRadio: 0), 51);
            await DispatchAsync(raidBLead, 661, BuildC661(0, 2108, 1), 52);
            await DispatchAsync(raidBLead, 658, [], 53);
            Check.Equal((ushort)2, raidBLead.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);
            // 验证单人小队开团后自动发出的 C12 也被巴卡尔协调器幂等确认
            ClearAllFrames();
            byte[] autoC12 = new PacketWriter(19).U8(0).U8(1).U8(4).U32(0xFFFFFFFFu).U8(5).U16(0).U8(0).U8(0).U16(0).U8(7).U32(0xFFFFFFFFu).Bytes();
            await DispatchAsync(raidBLead, 12, autoC12, 54);
            Check.True(framesBySession[raidBLead.Session.Id].Any(f => f.Class == 1 && f.Opcode == 12 && f.Body[0] == 1),
                "Auto C12 after N581 for solo Bakal subparty must be acknowledged cleanly");

            ClearAllFrames();
            byte[] c35Move = new PacketWriter(7).U16(520).U16(225).U8(5).U16(100).Bytes();
            // The first C35 after C2073 completes town recovery and reintroduces the actor.
            Check.True(p1.Session.Snapshot.Get<LocalTownRecovery>()?.Current(p1.Session.Snapshot.Get<LocalAccountSnapshot>()!) == true);
            await DispatchAsync(p1, 35, c35Move, 53);
            Check.True(framesBySession[p2.Session.Id].Any(f => f.Class == 0 && f.Opcode == LocalEntryPackets.RosterOpcode),
                "Same raid member must see the returning actor");
            Check.True(framesBySession[p2.Session.Id].Any(f => f.Class == 0 && f.Opcode == 23),
                "Returning camp member must be projected to same raid");
            Check.Equal(0, framesBySession[raidBLead.Session.Id].Count);
            ClearAllFrames();
            await DispatchAsync(p1, 35, new PacketWriter(7).U16(524).U16(225).U8(5).U16(100).Bytes(), 55);
            Check.True(framesBySession[p2.Session.Id].Any(f => f.Class == 0 && f.Opcode == LocalEntryPackets.PositionOpcode), "Same raid member in camp must see movement");
            Check.Equal(0, framesBySession[raidBLead.Session.Id].Count);

            // 5. 团长主动离团顺延 + 新团长断线清理
            ClearAllFrames();
            await DispatchAsync(p1, 657, new PacketWriter(2).U16(2101).Bytes(), 60);
            Check.Equal((uint?)null, coordinator.TryGetRaidId(p1.Session.Id));
            Check.Equal(raidAId, coordinator.TryGetRaidId(p2.Session.Id));
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 0 && f.Opcode == 9));
            Check.True(framesBySession[p2.Session.Id].Any(f => f.Class == 0 && f.Opcode == 578));

            ClearAllFrames();
            await coordinator.ClosedAsync(p2.Session, allContexts, CancellationToken.None);
            Check.Equal((uint?)null, coordinator.TryGetRaidId(p2.Session.Id));
            Check.Equal(raidAId, coordinator.TryGetRaidId(p3.Session.Id));
            Check.True(framesBySession[p3.Session.Id].Any(f => f.Class == 0 && f.Opcode == 578));
        }
        finally
        {
            foreach (var session in sessions)
                await session.DisposeAsync();
        }
    }

    private static async Task BakalPlanBMultiPartySyncGuardsAuctionRespawnAndFail()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 27, 11, 0, 0, TimeSpan.Zero));
        var templates = new BakalRewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            Clock: clock,
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            AuctionBidSeconds: 10,
            AuctionBreakSeconds: 5,
            MiniBossRespawnSeconds: 300,
            GatekeeperRespawnSeconds: 870,
            EnableAngerAndTimeoutFailure: true,
            MinimalDungeonClearCount: 0,
            EnableLastBlowTransition: false);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);

        var towns = new BakalCampTownRoutes();
        var quests = new EmptyQuestCatalog();

        // 多房间副本 100003153 (斯万)：(0,0) 有阻塞小怪 -> 东门通向 (1,0) Boss 房
        var swanMob = new LocalDungeonMonster(109015360u, 140, Type: 0, BlocksRoom: true);
        var swanBoss = new LocalDungeonMonster(109014474u, 140, Type: 3, BlocksRoom: true);
        var swanRoom0 = new LocalDungeonRoom(0, 0, 100007460u, [swanMob], Gates: 1);
        var swanRoom1 = new LocalDungeonRoom(1, 0, 100007461u, [swanBoss], Gates: 4);
        var swanDef = new LocalDungeonDefinition(100003153u, 1, 0, 1, 0, swanRoom0)
        {
            Rooms = [swanRoom0, swanRoom1], BasisLevel = 140, ResourceHash = SampleHash, SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0, RoomFatigueCost = 0, DisableDrops = true, DisableClearReward = true,
            DisableExperience = true, UsesOrdinaryRewards = false, UsesOrdinaryMonsterDrops = false, ExperienceMultiplier = 0
        };
        var bakalBoss = new LocalDungeonMonster(109014482u, 140, Type: 3, BlocksRoom: true);
        var bakalRoom = new LocalDungeonRoom(0, 0, 100007430u, [bakalBoss], Gates: 0);
        var bakalDef = new LocalDungeonDefinition(100003149u, 1, 0, 0, 0, bakalRoom)
        {
            Rooms = [bakalRoom], BasisLevel = 140, ResourceHash = SampleHash, SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0, RoomFatigueCost = 0, DisableDrops = true, DisableClearReward = true,
            DisableExperience = true, UsesOrdinaryRewards = false, UsesOrdinaryMonsterDrops = false, ExperienceMultiplier = 0
        };
        var dungeons = new MultiBakalDungeonCatalog([swanDef, bakalDef]);
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var entryModule = new LocalEntryModule(new InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);
        var baseRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        baseRoutes = Client110BakalRaidModule.Routes(baseRoutes, options, coordinator);
        var routeMap = baseRoutes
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
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261127, 10000, 8000);
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], progression, LocalQuestState.Empty, Initialized: true);

        var allContexts = new List<RouteContext>();
        var sessions = new List<GameSession>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();

        async Task<RouteContext> SpawnAsync(ushort uid, string name, uint peerKey, ushort port, long gold = 500_000)
        {
            var store = new InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, chain);
            chain = new LocalMailboxPresentationExecutor(chain);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChainExecutor(chain);

            var session = new GameSession(65, chain);
            sessions.Add(session);
            var list = new List<WirePacket>();
            framesBySession[session.Id] = list;

            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 1, 500, 220, 0, 0, SampleHash) { Gameplay = profile };
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = gold, Coin = 10 };
            var account = new LocalAccountSnapshot($"cloud:{uid}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 1, 500, 220, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false
            };
            var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch,
                new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, port, 1, 1400), 1);
            store.Seed(account, assets);
            await session.SubmitAsync(new SeedStateCommand(account, assets, chan, peerState));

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

        async Task DispatchAsync(RouteContext ctx, ushort opcode, byte[] body, ushort seq)
            => await routeMap[opcode].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, []),
                ctx, CancellationToken.None);

        void ClearAll() { foreach (var l in framesBySession.Values) l.Clear(); }
        static byte[] BuildC661(uint action, uint uid, uint val) => new PacketWriter(12).U32(action).U32(uid).U32(val).Bytes();
        static byte[] BuildC2061(int dungeonId) => new PacketWriter(45).Raw(Make13ByteGarbage(7)).I32(dungeonId).U32(0).I32(-1).I32(-1).I32(0).I32(0).I32(0).I32(0).Bytes();
        static byte[] BuildC39Death(ushort actorKey, ushort ownerKey)
        {
            byte[] body = new byte[74];
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0, 4), actorKey);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4, 2), ownerKey);
            return body;
        }
        static byte[] BuildC45Move(byte x, byte y)
        {
            byte[] body = new byte[118];
            body[0] = x;
            body[1] = y;
            return body;
        }

        try
        {
            var p1 = await SpawnAsync(3101, "RedLead", 2001u, 16001, gold: 500_000);
            var p2 = await SpawnAsync(3102, "RedMate", 2002u, 16002, gold: 500_000);
            var p3 = await SpawnAsync(3103, "YelLead", 2003u, 16003, gold: 500_000);

            // 建团 -> p2/p3 入团 -> 红队(p1,p2) 黄队(p3) -> 开团
            await DispatchAsync(p1, 656, BuildC656(8, "PlanBRaid", hard: 0, modeRadio: 0), 1);
            await DispatchAsync(p2, 10, new PacketWriter(15).U16(3101).U8(10).U32(55000).U32(1).U32(0).Bytes(), 2);
            await DispatchAsync(p1, 11, new PacketWriter(7).U16(3102).U8(10).U32(0).Bytes(), 3);
            await DispatchAsync(p3, 10, new PacketWriter(15).U16(3101).U8(10).U32(55000).U32(1).U32(0).Bytes(), 4);
            await DispatchAsync(p1, 11, new PacketWriter(7).U16(3103).U8(10).U32(0).Bytes(), 5);
            await DispatchAsync(p1, 661, BuildC661(0, 3101, 1), 6);
            await DispatchAsync(p1, 661, BuildC661(0, 3102, 1), 7);
            await DispatchAsync(p1, 661, BuildC661(0, 3103, 2), 8);

            ClearAll();
            await DispatchAsync(p1, 658, [], 9);

            // 1. 验证开团 N2293 三队初始位置均为 52 (MainBaseLocationId)
            var startN2293 = framesBySession[p1.Session.Id].Single(f => f.Class == 0 && f.Opcode == 2293);
            for (int pi = 0; pi < 3; pi++)
                Check.Equal(52u, BinaryPrimitives.ReadUInt32LittleEndian(startN2293.Body.AsSpan(1 + pi * 172 + 4, 4)));

            // 2. 运行期 C661 企图将成员移回待编队(0) 必须被拒，杜绝数组越界
            ClearAll();
            await DispatchAsync(p1, 661, BuildC661(0, 3102, 0), 10);
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 1 && f.Opcode == 661 && f.Body[0] == 0));

            // 3. 红队 p1 C2061 进多房间斯万(100003153)，黄队 p3 企图同进 100003153 必须被 [PARTY MAX] 1 拒绝
            ClearAll();
            await DispatchAsync(p1, 2061, BuildC2061(100003153), 11);
            await DispatchAsync(p1, 37, new byte[8], 12);
            await DispatchAsync(p2, 37, new byte[8], 13);

            ClearAll();
            await DispatchAsync(p3, 2061, BuildC2061(100003153), 14);
            Check.True(framesBySession[p3.Session.Id].Any(f => f.Class == 1 && f.Opcode == 2061 && f.Body[0] == 0),
                "Second party entering occupied exclusive Bakal dungeon must be rejected");

            // 4. 红队非队长 p2 发 C2073 撤退必须被拒
            ClearAll();
            await DispatchAsync(p2, 2073, new PacketWriter(17).Raw(Make13ByteGarbage(5)).U32(2).Bytes(), 15);
            Check.True(framesBySession[p2.Session.Id].Any(f => f.Class == 1 && f.Opcode == 2073 && f.Body[0] == 0),
                "Follower C2073 retreat must be rejected");

            // 5. 仅红队队长 p1 发 C39 杀 (0,0) 阻塞怪 -> 队员 p2 服务端必须自动镜像击杀 -> 队长 C45 切房到 (1,0) 零异常且 p2 同步到达 (1,0)
            ushort mobActor = checked((ushort)p1.Session.Snapshot.Get<LocalDungeonState>()!.ActorFirst);
            ClearAll();
            await DispatchAsync(p1, 39, BuildC39Death(mobActor, 3101), 16);
            var p2AfterKill = p2.Session.Snapshot.Get<LocalDungeonState>()!;
            Check.True(p2AfterKill.DeadActors.Contains(mobActor), "Follower must mirror leader's C39 monster death");
            Check.True(p2AfterKill.ClearedRooms.Contains((0, 0)), "Follower room (0,0) must be marked cleared after mirrored C39");

            await DispatchAsync(p1, 45, BuildC45Move(1, 0), 17);
            Check.Equal((byte)1, p1.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            Check.Equal((byte)1, p2.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);

            // 6. 黄队 p3 进巴卡尔(100003149) 并通关 -> 仍在 100003153 的红队 p1/p2 被自动无惩罚拉回主营地 Area 2，
            //    而击败巴卡尔本队 p3 保留结算态（走正常 C117/C46/C72/C652 流程），退图后全团收齐 N588 与 N2067。
            await DispatchAsync(p3, 2061, BuildC2061(100003149), 18);
            await DispatchAsync(p3, 37, new byte[8], 19);
            ClearAll();
            Check.True(await coordinator.CommitDungeonClearAsync(p3, 100003149u, 20, CancellationToken.None));
            foreach (var other in new[] { p1, p2 })
            {
                var st = other.Session.Snapshot.Get<LocalDungeonState>();
                Check.True(st is null || st.Phase == LocalDungeonPhase.Idle, "Other parties in dungeons must auto-exit on Bakal clear");
                Check.Equal((ushort)2, other.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);
            }
            Check.Equal(LocalDungeonPhase.Ready, p3.Session.Snapshot.Get<LocalDungeonState>()!.Phase);
            foreach (var member in new[] { p1, p2, p3 })
            {
                Check.True(framesBySession[member.Session.Id].Any(f => f.Class == 0 && f.Opcode == 588));
                Check.True(framesBySession[member.Session.Id].Any(f => f.Class == 0 && f.Opcode == 2067));
            }
            await DispatchAsync(p3, 72, [1, 2, 1], 20);
            await DispatchAsync(p3, 35, new PacketWriter(7).U16(480).U16(240).U8(5).U16(100).Bytes(), 20);
            // p1/p2 被拉回营地后同样保留 LocalTownRecovery 屏障直至发 C35 进营地确认
            await DispatchAsync(p1, 35, new PacketWriter(7).U16(480).U16(240).U8(5).U16(100).Bytes(), 20);
            await DispatchAsync(p2, 35, new PacketWriter(7).U16(480).U16(240).U8(5).U16(100).Bytes(), 20);

            // 7. 多人竞拍：余额不足拒出价 -> p1 出价 100,000（不秒成交）-> 推进 10s 自动结标扣 p1 100,000 金币并给 p2/p3 各发 50,000 金币分红邮件
            ClearAll();
            await DispatchAsync(p1, 1901, new PacketWriter(5).U8(0).U32(600_000).Bytes(), 21);
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 1 && f.Opcode == 1901 && f.Body[0] == 0),
                "Bid exceeding player's gold balance must be rejected");

            ClearAll();
            await DispatchAsync(p1, 1901, new PacketWriter(5).U8(0).U32(100_000).Bytes(), 22);
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 1 && f.Opcode == 1901 && f.Body[0] == 1 && f.Body[^1] == 0),
                "Multi-player regular bid must emit outcome=0 without instant settle");

            clock.AdvanceSeconds(10);
            ClearAll();
            Check.True(await coordinator.AdvanceAuctionTimerAsync(p1, 23, CancellationToken.None));
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 1 && f.Opcode == 1901 && f.Body[0] == 1 && f.Body[^1] == 1),
                "Auction timer expiry must settle lot with outcome=1");
            Check.Equal(400_000L, p1.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
            var p2DivMail = p2.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails
                .FirstOrDefault(m => m.Gold == 50_000u);
            var p3DivMail = p3.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails
                .FirstOrDefault(m => m.Gold == 50_000u);
            Check.True(p2DivMail is not null && p3DivMail is not null, "Non-buyer raid members must receive equal gold dividend mail (50,000 each)");

            // 5s 间隔后推第 2 件拍品 -> 无人出价 10s 自动流拍 (Outcome=2) -> 5s 推第 3 件 -> 10s 流拍并关闭竞拍 N2067(0,0,0)
            clock.AdvanceSeconds(5);
            ClearAll();
            Check.True(await coordinator.AdvanceAuctionTimerAsync(p1, 24, CancellationToken.None));
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 0 && f.Opcode == 2067
                && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(0, 4)) != 0));

            clock.AdvanceSeconds(10);
            ClearAll();
            Check.True(await coordinator.AdvanceAuctionTimerAsync(p1, 25, CancellationToken.None));
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 1 && f.Opcode == 1901 && f.Body[^1] == 2),
                "Unbid lot must auto-pass with outcome=2");

            clock.AdvanceSeconds(5);
            Check.True(await coordinator.AdvanceAuctionTimerAsync(p1, 26, CancellationToken.None));
            clock.AdvanceSeconds(10);
            ClearAll();
            Check.True(await coordinator.AdvanceAuctionTimerAsync(p1, 27, CancellationToken.None));
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 0 && f.Opcode == 2067
                && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(0, 4)) == 0),
                "Final lot settlement must emit closing N2067(0,0,0)");

            // 8. 独立验证：三龙女 300s 重生、门将 870s 重生，以及困难模式狂暴满 7000 自动炸团
            static Dictionary<uint, uint> ParseMonsterTypesN2294(byte[] body)
            {
                byte count = body[0];
                var map = new Dictionary<uint, uint>(count);
                for (int i = 0; i < count; i++)
                {
                    int off = 1 + i * 19;
                    uint monType = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(off, 4));
                    uint loc = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(off + 4, 4));
                    map[loc] = monType;
                }
                return map;
            }

            var failClock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero));
            var failOpts = new Client110BakalRaidOptions(
                Clock: failClock,
                EnableInvaderWaveTimer: false,
                EnableAuctionTimer: false,
                MiniBossRespawnSeconds: 300,
                GatekeeperRespawnSeconds: 870,
                EnableAngerAndTimeoutFailure: true,
                RequireMultiPartyForEmptyPalaceAnger: true);
            var failCoord = new Client110BakalRaidModule.Client110BakalRaidCoordinator(failOpts);
            await using var failHarness = await CreateHarnessAsync(channelId: 82, townId: 152, area: 1, options: failOpts, coordinator: failCoord);
            await failHarness.SendAsync(656, BuildC656(8, "HardAngerRaid", hard: 1, modeRadio: 1), 1);
            await failHarness.SendAsync(661, new PacketWriter(12).U32(0).U32(1001).U32(1).Bytes(), 2);
            await failHarness.SendAsync(658, [], 3);

            // 击杀斯万(100003153, slot 2 = 100007461 (1,0)) 与巴斯利斯克(100003157, slot 23)
            Check.True(await failCoord.CommitDungeonClearAsync(failHarness.Context, 100003153u, 4, CancellationToken.None));
            Check.True(await failCoord.CommitDungeonClearAsync(failHarness.Context, 100003157u, 5, CancellationToken.None));

            // 推进 300s：斯万(slot 2) 必须重生，巴斯利斯克(slot 23) 尚未到期不重生
            failClock.AdvanceSeconds(300);
            failHarness.ClearOutbound();
            Check.True(await failCoord.AdvanceInvaderWavesAsync(failHarness.Context, 6, CancellationToken.None) > 0);
            var respawn300 = ParseMonsterTypesN2294(failHarness.Outbound.Single(f => f.Class == 0 && f.Opcode == 2294).Body);
            Check.True(respawn300.TryGetValue(2u, out uint mon2) && mon2 == 9u, "Swan (slot 2) must respawn after 300s");
            Check.True(!respawn300.ContainsKey(23u), "Basilisk (slot 23) must not respawn at 300s");

            // 推进至 870s：巴斯利斯克(slot 23) 重生且 SymbolIsExistBasilisk 恢复为 1
            failClock.AdvanceSeconds(570);
            failHarness.ClearOutbound();
            Check.True(await failCoord.AdvanceInvaderWavesAsync(failHarness.Context, 7, CancellationToken.None) > 0);
            var respawn870 = ParseMonsterTypesN2294(failHarness.Outbound.Single(f => f.Class == 0 && f.Opcode == 2294).Body);
            Check.True(respawn870.TryGetValue(23u, out uint mon23) && mon23 == 5u, "Basilisk (slot 23) must respawn after 870s");
            var sym870 = ParseSymbolsN570(failHarness.Outbound.Single(f => f.Class == 0 && f.Opcode == 570).Body);
            Check.Equal(1u, sym870[Client110BakalRaidModule.SymbolIsExistBasilisk]);

            // 持续推进三路小怪进攻撞击营地（每次 +2000 狂暴值），在困难模式狂暴达到 7000 阈值时必须自然触发炸团 N588(Failure) + N574(Recruiting)
            bool failedByAnger = false;
            for (int step = 0; step < 30 && !failedByAnger; step++)
            {
                failClock.AdvanceSeconds(60);
                failHarness.ClearOutbound();
                await failCoord.AdvanceInvaderWavesAsync(failHarness.Context, (ushort)(10 + step), CancellationToken.None);
                if (failHarness.Outbound.Any(f => f.Class == 0 && f.Opcode == 588 && f.Body[0] == LocalRaidStagePackets.ResultFailure))
                {
                    failedByAnger = true;
                    Check.True(failHarness.Outbound.Any(f => f.Class == 0 && f.Opcode == 574 && f.Body[0] == Client110BakalRaidModule.RaidStateRecruiting),
                        "Failed raid must transition state back to Recruiting");
                }
            }
            Check.True(failedByAnger, "Hard mode Bakal anger >= 7000 from camp attacks must fail the raid");
        }
        finally
        {
            foreach (var session in sessions)
                await session.DisposeAsync();
        }
    }

    private static async Task BakalAudit8ItemsEndToEnd()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 27, 14, 0, 0, TimeSpan.Zero));
        var templates = new BakalRewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            Clock: clock,
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            AuctionBidSeconds: 10,
            AuctionBreakSeconds: 5,
            AuctionInitialGraceSeconds: 15,
            EnforceReviveCoinLimit: true,
            EnableEmptyPalaceAnger: true,
            EmptyPalaceAngerGraceSeconds: 180,
            EmptyPalaceAngerPerSecond: 10,
            ReconnectHoldSeconds: 300,
            EnableAngerAndTimeoutFailure: true,
            OccupiedPalaceAngerPerSecond: 0,
            HardEmptyPalaceAngerGraceSeconds: 180,
            UseAuthenticInitialConsumables: false,
            MinimalDungeonClearCount: 0,
            EnableRevivalCooldown: false,
            EnableLastBlowTransition: false);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);

        var towns = new BakalCampTownRoutes();
        var quests = new EmptyQuestCatalog();
        var swanMob = new LocalDungeonMonster(109015360u, 140, Type: 0, BlocksRoom: true);
        var swanBoss = new LocalDungeonMonster(109014474u, 140, Type: 3, BlocksRoom: true);
        var swanRoom0 = new LocalDungeonRoom(0, 0, 100007460u, [swanMob], Gates: 1);
        var swanRoom1 = new LocalDungeonRoom(1, 0, 100007461u, [swanBoss], Gates: 4);
        var swanDef = new LocalDungeonDefinition(100003153u, 1, 0, 1, 0, swanRoom0)
        {
            Rooms = [swanRoom0, swanRoom1], BasisLevel = 140, ResourceHash = SampleHash, SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0, RoomFatigueCost = 0, DisableDrops = true, DisableClearReward = true,
            DisableExperience = true, UsesOrdinaryRewards = false, UsesOrdinaryMonsterDrops = false, ExperienceMultiplier = 0
        };
        var bakalBoss = new LocalDungeonMonster(109014482u, 140, Type: 3, BlocksRoom: true);
        var bakalRoom = new LocalDungeonRoom(0, 0, 100007430u, [bakalBoss], Gates: 0);
        var bakalDef = new LocalDungeonDefinition(100003149u, 1, 0, 0, 0, bakalRoom)
        {
            Rooms = [bakalRoom], BasisLevel = 140, ResourceHash = SampleHash, SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0, RoomFatigueCost = 0, DisableDrops = true, DisableClearReward = true,
            DisableExperience = true, UsesOrdinaryRewards = false, UsesOrdinaryMonsterDrops = false, ExperienceMultiplier = 0
        };
        var dungeons = new MultiBakalDungeonCatalog([swanDef, bakalDef]);
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var entryModule = new LocalEntryModule(new InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);
        var baseRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        baseRoutes = Client110BakalRaidModule.Routes(baseRoutes, options, coordinator);
        var routeMap = baseRoutes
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
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261127, 10000, 8000);
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], progression, LocalQuestState.Empty, Initialized: true);

        var allContexts = new List<RouteContext>();
        var sessions = new List<GameSession>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();

        async Task<RouteContext> SpawnAsync(ushort uid, string name, uint peerKey, ushort port, uint coins = 20)
        {
            var store = new InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, chain);
            chain = new LocalMailboxPresentationExecutor(chain);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChainExecutor(chain);

            var session = new GameSession(65, chain);
            sessions.Add(session);
            var list = new List<WirePacket>();
            framesBySession[session.Id] = list;

            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 1, 500, 220, 0, 0, SampleHash) { Gameplay = profile };
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = coins };
            var account = new LocalAccountSnapshot($"cloud:{uid}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 1, 500, 220, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false
            };
            var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch,
                new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, port, 1, 1400), 1);
            store.Seed(account, assets);
            await session.SubmitAsync(new SeedStateCommand(account, assets, chan, peerState));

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

        async Task DispatchAsync(RouteContext ctx, ushort opcode, byte[] body, ushort seq)
            => await routeMap[opcode].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, []),
                ctx, CancellationToken.None);

        void ClearAll() { foreach (var l in framesBySession.Values) l.Clear(); }
        static byte[] BuildC661(uint action, uint uid, uint val) => new PacketWriter(12).U32(action).U32(uid).U32(val).Bytes();
        static byte[] BuildC2061(int dungeonId) => new PacketWriter(45).Raw(Make13ByteGarbage(7)).I32(dungeonId).U32(0).I32(-1).I32(-1).I32(0).I32(0).I32(0).I32(0).Bytes();
        static byte[] BuildC2071(uint buffId) => new PacketWriter(17).Raw(Make13ByteGarbage(3)).U32(buffId).Bytes();
        static byte[] BuildC2088(byte choice, uint voteId) => new PacketWriter(18).Raw(Make13ByteGarbage(4)).U8(choice).U32(voteId).Bytes();

        try
        {
            var p1 = await SpawnAsync(4101, "AuditLead", 3001u, 17001);
            var p2 = await SpawnAsync(4102, "AuditMate", 3002u, 17002);
            var p3 = await SpawnAsync(4103, "AuditYel", 3003u, 17003);
            var p4 = await SpawnAsync(4104, "AuditNew", 3004u, 17004);

            // 创建困难巴卡尔团（全团复活币上限 = 4），红队(p1,p2) + 黄队(p3) -> 开团
            await DispatchAsync(p1, 656, BuildC656(8, "AuditHard", hard: 1, modeRadio: 1), 1);
            uint raidId = coordinator.TryGetRaidId(p1.Session.Id)!.Value;
            await DispatchAsync(p2, 10, new PacketWriter(15).U16(4101).U8(10).U32(55000).U32(1).U32(0).Bytes(), 2);
            await DispatchAsync(p1, 11, new PacketWriter(7).U16(4102).U8(10).U32(0).Bytes(), 3);
            await DispatchAsync(p3, 10, new PacketWriter(15).U16(4101).U8(10).U32(55000).U32(1).U32(0).Bytes(), 4);
            await DispatchAsync(p1, 11, new PacketWriter(7).U16(4103).U8(10).U32(0).Bytes(), 5);
            await DispatchAsync(p1, 661, BuildC661(0, 4101, 1), 6);
            await DispatchAsync(p1, 661, BuildC661(0, 4102, 1), 7);
            await DispatchAsync(p1, 661, BuildC661(0, 4103, 2), 8);
            await DispatchAsync(p1, 658, [], 9);

            // [项 6] 非团长普通队员 p2 发 C1634 / C2071 均须被拒；团长 p1 与黄队小队长 p3 发 C2071 成功
            ClearAll();
            await DispatchAsync(p2, 1634, new PacketWriter(12).U32(0).U32(0).U32(24).Bytes(), 10);
            Check.True(!framesBySession[p1.Session.Id].Any(f => f.Class == 0 && f.Opcode == 1583), "Non-leader C1634 must be ignored");
            ClearAll();
            await DispatchAsync(p2, 2071, BuildC2071(Client110BakalRaidPackets.RaidBuffAllImmune), 11);
            Check.True(framesBySession[p2.Session.Id].Any(f => f.Class == 1 && f.Opcode == 2071 && f.Body[0] == 0), "Non-leader follower C2071 must be rejected");
            ClearAll();
            await DispatchAsync(p3, 2071, BuildC2071(Client110BakalRaidPackets.RaidBuffAllImmune), 12);
            Check.True(framesBySession[p3.Session.Id].Any(f => f.Class == 1 && f.Opcode == 2071 && f.Body[0] == 1), "Subparty leader C2071 must succeed");

            // [项 5] 困难模式 4 枚共享复活币上限拦截 + 团长支援 RaidBuffAddCoin(21) 恢复 1 枚后放行
            await DispatchAsync(p1, 2061, BuildC2061(100003153), 13);
            await DispatchAsync(p1, 37, new byte[8], 14);
            await DispatchAsync(p2, 37, new byte[8], 15);
            for (int r = 0; r < 4; r++)
            {
                await DispatchAsync(p1, 40, new PacketWriter(4).U16(200).U16(200).Bytes(), (ushort)(20 + r * 2));
                await DispatchAsync(p1, 41, new PacketWriter(2).U16(4101).Bytes(), (ushort)(21 + r * 2));
            }
            long coinsAfter4 = p1.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Coin;
            await DispatchAsync(p1, 40, new PacketWriter(4).U16(200).U16(200).Bytes(), 30);
            ClearAll();
            await DispatchAsync(p1, 41, new PacketWriter(2).U16(4101).Bytes(), 31);
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 1 && f.Opcode == 41 && f.Body[0] == 0),
                "5th revive in Hard Bakal (cap=4) must be rejected");
            Check.Equal(coinsAfter4, p1.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Coin);

            // 团长释放 RaidBuffAddCoin(21) 恢复 1 枚团本复活币 -> 第 5 次复活放行
            await DispatchAsync(p1, 2071, BuildC2071(Client110BakalRaidPackets.RaidBuffAddCoin), 32);
            ClearAll();
            await DispatchAsync(p1, 41, new PacketWriter(2).U16(4101).Bytes(), 33);
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 1 && f.Opcode == 41 && f.Body[0] == 1),
                "Revive after RaidBuffAddCoin must succeed");

            // [项 7] 2 支活跃小队过 180s 宽限期后巴卡尔正殿空房狂暴上涨（+600），黄队 p3 进 100003149 驻守后停止上涨
            clock.AdvanceSeconds(240); // 180s 宽限 + 60s 空房
            ClearAll();
            Check.True(await coordinator.AdvanceInvaderWavesAsync(p1, 34, CancellationToken.None) > 0);
            var symAfterEmpty = ParseSymbolsN570(framesBySession[p1.Session.Id].Last(f => f.Class == 0 && f.Opcode == 570).Body);
            uint angerAfter60Empty = symAfterEmpty[Client110BakalRaidModule.SymbolBakalAnger];
            Check.True(angerAfter60Empty >= 600u, $"Empty palace must grow Bakal anger >= 600, got {angerAfter60Empty}");

            await DispatchAsync(p3, 2061, BuildC2061(100003149), 35);
            await DispatchAsync(p3, 37, new byte[8], 36);
            clock.AdvanceSeconds(30);
            ClearAll();
            await coordinator.AdvanceInvaderWavesAsync(p1, 37, CancellationToken.None);
            // 正殿驻守期间，空房狂暴不得再上涨（此处 30s 无小怪撞营地，不应触发因空房带来的 N570 狂暴提升）
            var n570WhileOccupied = framesBySession[p1.Session.Id].LastOrDefault(f => f.Class == 0 && f.Opcode == 570);
            if (n570WhileOccupied is not null)
                Check.Equal(angerAfter60Empty, ParseSymbolsN570(n570WhileOccupied.Body)[Client110BakalRaidModule.SymbolBakalAnger]);

            // [项 8] 红队队员 p2 掉线 -> 保留 5 分钟坑位 -> 新会话 p2New 发 C660 重连回红队并传回主营地 Area 2
            ClearAll();
            await coordinator.ClosedAsync(p2.Session, allContexts, CancellationToken.None);
            Check.Equal((uint?)null, coordinator.TryGetRaidId(p2.Session.Id));
            allContexts.Remove(p2);

            var p2New = await SpawnAsync(4102, "AuditMate", 3002u, 17012);
            ClearAll();
            await DispatchAsync(p2New, 660, new PacketWriter(4).U32(raidId).Bytes(), 38);
            Check.True(framesBySession[p2New.Session.Id].Any(f => f.Class == 1 && f.Opcode == 660 && f.Body[0] == 1),
                "Reconnected session C660 must restore held disconnected slot");
            Check.Equal(raidId, coordinator.TryGetRaidId(p2New.Session.Id));
            Check.True(coordinator.AreSamePartyPeers(p1.Session.Id, p2New.Session.Id), "Reconnected member must return to original red party");
            Check.Equal((ushort)2, p2New.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);

            // 验证进城同步 (C120/C143 -> HandleTownEntrySyncAsync) 自动恢复断线保坑（无需玩家手点 C660）
            await coordinator.ClosedAsync(p2New.Session, allContexts, CancellationToken.None);
            allContexts.Remove(p2New);
            var p2Auto = await SpawnAsync(4102, "AuditMate", 3002u, 17022);
            ClearAll();
            await coordinator.HandleTownEntrySyncAsync(0, p2Auto, CancellationToken.None);
            Check.Equal(raidId, coordinator.TryGetRaidId(p2Auto.Session.Id));
            Check.True(coordinator.AreSamePartyPeers(p1.Session.Id, p2Auto.Session.Id), "Town entry sync must auto-restore disconnected member to original party");
            Check.Equal((ushort)2, p2Auto.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);

            // [项 3] 攻坚进行中：被团长踢出（p2Auto）与副本内退团（黄队 p3）均须退副本回 Area 1 且空队立即释放正殿占用
            ClearAll();
            await DispatchAsync(p1, 661, BuildC661(5, 4102, 0), 39);
            Check.Equal((uint?)null, coordinator.TryGetRaidId(p2Auto.Session.Id));
            Check.True(framesBySession[p2Auto.Session.Id].Any(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.ForceCleanupNoticeOpcode),
                "Kicked member during active raid must receive N2353 cleanup");
            Check.Equal((ushort)1, p2Auto.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);

            ClearAll();
            await DispatchAsync(p3, 657, new PacketWriter(2).U16(4103).Bytes(), 40);
            Check.Equal((uint?)null, coordinator.TryGetRaidId(p3.Session.Id));
            var p3AfterLeave = p3.Session.Snapshot.Get<LocalDungeonState>();
            Check.True(p3AfterLeave is null || p3AfterLeave.Phase == LocalDungeonPhase.Idle, "Leaving raid mid-dungeon must exit LocalDungeonState");
            Check.Equal((ushort)1, p3.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);

            // [项 1] 投票放弃 C2088：把 p3 重新拉回团开一局，p1 进 100003153、p3 站营地 Area 2 -> 投票通过 -> 两人均回 Area 1 且 p1 退副本
            await DispatchAsync(p1, 2088, BuildC2088(1, 0), 41); // 单人 p1 先放弃回招募态
            Check.Equal((ushort)1, p1.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);
            Check.True(p1.Session.Snapshot.Get<LocalDungeonState>() is null or { Phase: LocalDungeonPhase.Idle },
                "Solo vote abort must exit active dungeon");

            await DispatchAsync(p3, 10, new PacketWriter(15).U16(4101).U8(10).U32(55000).U32(1).U32(0).Bytes(), 42);
            await DispatchAsync(p1, 11, new PacketWriter(7).U16(4103).U8(10).U32(0).Bytes(), 43);
            await DispatchAsync(p1, 661, BuildC661(0, 4103, 2), 44);
            await DispatchAsync(p1, 658, [], 45);
            await DispatchAsync(p1, 2061, BuildC2061(100003153), 46);
            await DispatchAsync(p1, 37, new byte[8], 47);
            Check.Equal((ushort)2, p3.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);

            ClearAll();
            await DispatchAsync(p1, 2088, BuildC2088(1, 0), 48);
            var n2351 = framesBySession[p1.Session.Id].Single(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.VoteOpenNoticeOpcode);
            uint voteId = BinaryPrimitives.ReadUInt32LittleEndian(n2351.Body.AsSpan(13, 4));
            ClearAll();
            await DispatchAsync(p3, 2088, BuildC2088(1, voteId), 49);
            Check.True(p1.Session.Snapshot.Get<LocalDungeonState>() is null or { Phase: LocalDungeonPhase.Idle },
                "Multi-party vote abort must exit leader's dungeon");
            Check.Equal((ushort)1, p1.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);
            Check.Equal((ushort)1, p3.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);
            Check.True(framesBySession[p3.Session.Id].Any(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.ForceCleanupNoticeOpcode),
                "Camp-standing teammate must also receive N2353 and warp to WaitingArea on vote abort");

            // [项 2 & 项 4] 重开并通关 -> 首件拍品有 15s 初始缓冲（10s 不流拍，满 25s 才流拍）；已通关团内成员 p3 可无需退团直接 C10 申请 p4 新团
            await DispatchAsync(p1, 658, [], 50);
            Check.True(await coordinator.CommitDungeonClearAsync(p1, 100003149u, 51, CancellationToken.None));
            clock.AdvanceSeconds(10);
            Check.True(!await coordinator.AdvanceAuctionTimerAsync(p1, 52, CancellationToken.None),
                "First auction lot must honor 15s initial grace period before timing out");
            clock.AdvanceSeconds(15);
            Check.True(await coordinator.AdvanceAuctionTimerAsync(p1, 53, CancellationToken.None),
                "First auction lot must auto-pass after grace + bid seconds (25s)");

            // [项 2 & 加固 1/4] 推 5s 间隔进入第 2 件拍品(困难起拍 400,000)：
            //   - p1 出价 400,000 后禁止自己再次普通加价(kind=0)
            //   - p3 加价 450,000 后在倒计时期间断线 -> 到期必须流拍(outcome=2)，绝不免单发物或凭空分红
            clock.AdvanceSeconds(5);
            Check.True(await coordinator.AdvanceAuctionTimerAsync(p1, 54, CancellationToken.None));
            ClearAll();
            await DispatchAsync(p1, 1901, new PacketWriter(5).U8(0).U32(400_000).Bytes(), 55);
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 1 && f.Opcode == 1901 && f.Body[0] == 1 && f.Body[^1] == 0));
            ClearAll();
            await DispatchAsync(p1, 1901, new PacketWriter(5).U8(0).U32(450_000).Bytes(), 56);
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 1 && f.Opcode == 1901 && f.Body[0] == 0),
                "Current highest bidder must not self-outbid via regular bid");

            ClearAll();
            await DispatchAsync(p3, 1901, new PacketWriter(5).U8(0).U32(450_000).Bytes(), 57);
            Check.True(framesBySession[p3.Session.Id].Any(f => f.Class == 1 && f.Opcode == 1901 && f.Body[0] == 1 && f.Body[^1] == 0));
            await coordinator.ClosedAsync(p3.Session, allContexts, CancellationToken.None);
            allContexts.Remove(p3);
            clock.AdvanceSeconds(10);
            ClearAll();
            Check.True(await coordinator.AdvanceAuctionTimerAsync(p1, 58, CancellationToken.None));
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 1 && f.Opcode == 1901 && f.Body[^1] == 2),
                "Disconnected highest bidder must cause lot to pass (outcome=2) instead of free loot/gold exploit");
            Check.True(!p1.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Any(m => m.Gold > 0),
                "Passed auction due to offline bidder must not mint dividend gold");

            // [项 4 & 加固 3] 已通关团成员 p1 直接申请 p4 新团并同进红队，验证慢加载(Loading)队员随队长 C45 同步切房
            await DispatchAsync(p4, 656, BuildC656(8, "FreshRecruit", hard: 0, modeRadio: 0), 59);
            ClearAll();
            await DispatchAsync(p1, 10, new PacketWriter(15).U16(4104).U8(10).U32(55000).U32(1).U32(0).Bytes(), 60);
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 1 && f.Opcode == 10 && f.Body[0] == 1),
                "Member in cleared Bakal raid must auto-detach and apply to a new recruiting raid cleanly");
            await DispatchAsync(p4, 11, new PacketWriter(7).U16(4101).U8(10).U32(0).Bytes(), 61);
            await DispatchAsync(p4, 661, BuildC661(0, 4104, 1), 62);
            await DispatchAsync(p4, 661, BuildC661(0, 4101, 1), 63);
            await DispatchAsync(p4, 658, [], 64);
            await DispatchAsync(p4, 2061, BuildC2061(100003153), 65);
            await DispatchAsync(p4, 37, new byte[8], 66);
            // 故意不给 p1 发 C37（保持 Loading），队长 p4 击杀 (0,0) 小怪并 C45 切入 (1,0) -> p1 须自动加载并同步切到 (1,0)
            Check.Equal(LocalDungeonPhase.Loading, p1.Session.Snapshot.Get<LocalDungeonState>()!.Phase);
            ushort mob4 = checked((ushort)p4.Session.Snapshot.Get<LocalDungeonState>()!.ActorFirst);
            byte[] killBody = new byte[74];
            BinaryPrimitives.WriteUInt32LittleEndian(killBody.AsSpan(0, 4), mob4);
            BinaryPrimitives.WriteUInt16LittleEndian(killBody.AsSpan(4, 2), 4104);
            await DispatchAsync(p4, 39, killBody, 67);
            byte[] moveBody = new byte[118];
            moveBody[0] = 1;
            moveBody[1] = 0;
            await DispatchAsync(p4, 45, moveBody, 68);
            Check.Equal((byte)1, p1.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
        }
        finally
        {
            foreach (var session in sessions)
                await session.DisposeAsync();
        }
    }

    // -------------------------------------------------------------------------
    // Case 13: 生产完整路由链（GameplayRoutes.Create(..., raidLobbies: true, client110Bridge: true)）
    // 含最外层 LocalPlayerTradeModule + LocalRaidRecruitDelivery + LocalRaidSharedModule + Client110BakalRaidModule
    // 验证 15B C10(kind=10) 邀请/申请穿透外层交易拦截、32位名望 N7、巴卡尔坐标 Mode0/Mode1、7B/9B C11 同意/拒绝、分队与开团。
    // -------------------------------------------------------------------------
    private static async Task BakalProductionRouteChainRecruitInviteApplyAcceptDeclineAndTradeIsolation()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero));
        var options = new Client110BakalRaidOptions(StrictGates: false, Clock: clock, EnableInvaderWaveTimer: false);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);

        var templates = new BakalRewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        var towns = new BakalCampTownRoutes();
        var quests = new EmptyQuestCatalog();

        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        using var entryModule = new LocalEntryModule(new InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);

        var players = new LocalPlayerConnections(16);
        await using var recruiting = new LocalRaidRecruiting(new EmptyProdRaidLobbyCatalog(), new EmptyProdRaidParticipants(), 16);
        await using var delivery = new LocalRaidRecruitDelivery(players, recruiting, new NoopProdLifecycle());
        var rewards = new LocalRaidRewardsModule(delivery);
        var tradeModule = new LocalPlayerTradeModule(null!, null!, clock);
        var provider = new BakalProductionServiceProvider(entryModule, quests, options, coordinator, delivery, rewards, tradeModule);

        // 严格按生产装配链构建全部路由（含最外层 LocalPlayerTradeModule）
        var productionRoutes = GameplayRoutes.Create(provider, delegatedCombat: true, raidLobbies: true, client110Bridge: true)
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        byte[] material = Enumerable.Range(0, LocalChannelInformationPackets.CodecMaterialLength)
            .Select(i => (byte)((i * 19 + 7) & 0xFF))
            .ToArray();
        using var crypto = new Client110PacketCrypto(material);

        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261127, 10000, 8000);
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], progression, LocalQuestState.Empty, Initialized: true);

        var allContexts = new List<RouteContext>();
        var sessions = new List<GameSession>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();

        async Task<RouteContext> SpawnPlayerAsync(ushort uid, string name, uint peerKey, ushort port, ushort lobbyX, ushort lobbyY)
        {
            var store = new InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new NoopRaidRewardClaimExecutor(chain);
            chain = new SeedChainExecutor(chain);

            var session = new GameSession(65, chain);
            sessions.Add(session);
            var list = new List<WirePacket>();
            framesBySession[session.Id] = list;

            // 刻意让角色基础城镇停留在普通城镇(Town=1, Area=0, X=111, Y=222)，验证巴卡尔招募投影使用频道 82 实时坐标(Town=152, Area=1, lobbyX, lobbyY)
            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 1, 0, 111, 222, 0, 0, SampleHash) { Gameplay = profile };
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 10 };
            var account = new LocalAccountSnapshot($"cloud:{uid}", session.Id, 1, LocalEntryPhase.TownReady, [ch], ch);
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 1, lobbyX, lobbyY, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false
            };
            var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch,
                new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, port, 1, 1400), 1);
            store.Seed(account, assets);
            await session.SubmitAsync(new SeedStateCommand(account, assets, chan, peerState));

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

        async Task<RouteResult> DispatchViaCodecAsync(RouteContext ctx, ushort opcode, byte[] logicalBody, ushort seq)
        {
            byte[] wire = Client110PacketCodec.EncodeGameC2S(1, opcode, seq, logicalBody, crypto);
            var decoded = Client110PacketCodec.DecodeGameC2S(wire, crypto);
            return await productionRoutes[opcode].HandleAsync(decoded, ctx, CancellationToken.None);
        }

        void ClearAll()
        {
            foreach (var list in framesBySession.Values) list.Clear();
        }

        try
        {
            var leader = await SpawnPlayerAsync(5101, "BakalLead", 2001u, 16001, 561, 234);
            var invitee = await SpawnPlayerAsync(5102, "BakalInv", 2002u, 16002, 610, 240);
            var applicant = await SpawnPlayerAsync(5103, "BakalApp", 2003u, 16003, 640, 250);

            // 1. 团长 C656 建团
            var createResult = await DispatchViaCodecAsync(leader, 656, BuildC656(8, "ProdRecruitTest", hard: 0, modeRadio: 0), 1);
            Check.Equal("Client110BakalRaidCreated", createResult.Outcome);

            // 2. 团长发 15B C10(kind=10) 邀请 invitee（携带 >65535 的 32 位名望 72000，必须穿透外层 LocalPlayerTradeModule）
            ClearAll();
            byte[] c10Invite = new PacketWriter(15).U16(5102).U8(10).U32(126).U32(72000).U32(0).Bytes();
            var inviteResult = await DispatchViaCodecAsync(leader, 10, c10Invite, 2);
            Check.Equal("Client110BakalInvited", inviteResult.Outcome);
            Check.True(framesBySession[leader.Session.Id].Any(f => f.Class == 1 && f.Opcode == 10 && f.Body.Length == 1 && f.Body[0] == 1),
                "Leader must receive ACK10=1 on Bakal invite through production GameplayRoutes");

            var inviteeFrames = framesBySession[invitee.Session.Id];
            Check.True(inviteeFrames.Any(f => f.Class == 0 && f.Opcode == 2 && f.Body.Length > 0 && f.Body[0] == 0),
                "Invitee must receive N2 Mode0 actor projection before N7");
            Check.True(!inviteeFrames.Any(f => f.Class == 0 && f.Opcode == 2 && f.Body.Length > 0 && f.Body[0] == 1),
                "110CN town recruit invite must not attach N2 Mode1");
            var inviteN7 = inviteeFrames.Single(f => f.Class == 0 && f.Opcode == 7);
            Check.Equal(19, inviteN7.Body.Length);
            Check.Equal((ushort)5101, BinaryPrimitives.ReadUInt16LittleEndian(inviteN7.Body.AsSpan(0, 2)));
            Check.Equal((byte)10, inviteN7.Body[2]);
            Check.Equal(126u, BinaryPrimitives.ReadUInt32LittleEndian(inviteN7.Body.AsSpan(3, 4)));
            Check.Equal(72000u, BinaryPrimitives.ReadUInt32LittleEndian(inviteN7.Body.AsSpan(11, 4)));

            // 3. 被邀请人先发 9B C11(kind=10, 0x85) 拒绝邀请 -> 团长收到 N8，再重新邀请并 7B 同意
            ClearAll();
            byte[] c11Decline = new PacketWriter(9).U16(5101).U8(10).U32(0).U16(0x85).Bytes();
            var declineInviteResult = await DispatchViaCodecAsync(invitee, 11, c11Decline, 3);
            Check.Equal("Client110BakalInviteDeclined", declineInviteResult.Outcome);
            Check.True(framesBySession[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode == 8 && BinaryPrimitives.ReadUInt16LittleEndian(f.Body.AsSpan(0, 2)) == 5102),
                "Leader must receive N8 when invitee declines");

            ClearAll();
            var reinviteResult = await DispatchViaCodecAsync(leader, 10, c10Invite, 4);
            Check.Equal("Client110BakalInvited", reinviteResult.Outcome);
            ClearAll();
            byte[] c11AcceptInvite = new PacketWriter(7).U16(5101).U8(10).U32(0).Bytes();
            var acceptInviteResult = await DispatchViaCodecAsync(invitee, 11, c11AcceptInvite, 5);
            Check.Equal("Client110BakalInviteAccepted", acceptInviteResult.Outcome);
            Check.True(framesBySession[invitee.Session.Id].Any(f => f.Class == 1 && f.Opcode == 11 && f.Body[0] == 1),
                "Invitee must receive ACK11 accept");
            Check.True(framesBySession[invitee.Session.Id].Any(f => f.Class == 0 && f.Opcode == 578),
                "Invitee must receive N578 Created upon accepting Bakal invitation");
            Check.True(framesBySession[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode == 578),
                "Leader must receive N578 Members update when invitee accepts");

            // 4. 无团玩家 applicant 发 15B C10(kind=10) 申请加入攻坚队（名望 68500）-> 穿透外层交易拦截 -> 团长先拒绝再二次申请批准
            ClearAll();
            byte[] c10Apply = new PacketWriter(15).U16(5101).U8(10).U32(3576).U32(68500).U32(0).Bytes();
            var applyResult = await DispatchViaCodecAsync(applicant, 10, c10Apply, 6);
            Check.Equal("Client110BakalApplied", applyResult.Outcome);
            Check.True(framesBySession[applicant.Session.Id].Any(f => f.Class == 1 && f.Opcode == 10 && f.Body.Length == 1 && f.Body[0] == 1),
                "Applicant must receive ACK10=1 on Bakal apply through production GameplayRoutes");

            var leaderFrames = framesBySession[leader.Session.Id];
            Check.True(leaderFrames.Any(f => f.Class == 0 && f.Opcode == 2 && f.Body.Length > 0 && f.Body[0] == 0),
                "Leader must receive applicant N2 Mode0 projection before N7");
            Check.True(!leaderFrames.Any(f => f.Class == 0 && f.Opcode == 2 && f.Body.Length > 0 && f.Body[0] == 1),
                "110CN town recruit apply must not attach N2 Mode1");
            var applyN7 = leaderFrames.Single(f => f.Class == 0 && f.Opcode == 7);
            Check.Equal(19, applyN7.Body.Length);
            Check.Equal((ushort)5103, BinaryPrimitives.ReadUInt16LittleEndian(applyN7.Body.AsSpan(0, 2)));
            Check.Equal(68500u, BinaryPrimitives.ReadUInt32LittleEndian(applyN7.Body.AsSpan(11, 4)));

            ClearAll();
            byte[] c11DeclineApplicant = new PacketWriter(9).U16(5103).U8(10).U32(0).U16(0x85).Bytes();
            var declineAppResult = await DispatchViaCodecAsync(leader, 11, c11DeclineApplicant, 7);
            Check.Equal("Client110BakalApplicantDeclined", declineAppResult.Outcome);
            Check.True(framesBySession[applicant.Session.Id].Any(f => f.Class == 0 && f.Opcode == 8 && BinaryPrimitives.ReadUInt16LittleEndian(f.Body.AsSpan(0, 2)) == 5101),
                "Applicant must receive N8 when leader declines");

            ClearAll();
            var reapplyResult = await DispatchViaCodecAsync(applicant, 10, c10Apply, 8);
            Check.Equal("Client110BakalApplied", reapplyResult.Outcome);
            ClearAll();
            byte[] c11Approve = new PacketWriter(7).U16(5103).U8(10).U32(0).Bytes();
            var approveResult = await DispatchViaCodecAsync(leader, 11, c11Approve, 9);
            Check.Equal("Client110BakalApproved", approveResult.Outcome);
            Check.True(framesBySession[applicant.Session.Id].Any(f => f.Class == 0 && f.Opcode == 578),
                "Approved applicant must receive N578 Created");
            Check.True(framesBySession[applicant.Session.Id].Count(f => f.Class == 0 && f.Opcode == 2 && f.Body.Length > 0 && f.Body[0] == 0) >= 2,
                "Approved applicant must receive N2 Mode0 projections for both existing raid members");
            Check.True(!framesBySession[applicant.Session.Id].Any(f => f.Class == 0 && f.Opcode == 2 && f.Body.Length > 0 && f.Body[0] == 1),
                "110CN town recruit approval must not attach N2 Mode1");
            Check.True(framesBySession[invitee.Session.Id].Any(f => f.Class == 0 && f.Opcode == 578),
                "Existing non-leader raid member must receive N578 Members update when applicant is approved");

            // 5. 接续编队(C661) + 开团(C658) 完整闭环
            static byte[] BuildC661(uint action, uint uid, uint val) => new PacketWriter(12).U32(action).U32(uid).U32(val).Bytes();
            await DispatchViaCodecAsync(leader, 661, BuildC661(0, 5101, 1), 10);
            await DispatchViaCodecAsync(leader, 661, BuildC661(0, 5102, 1), 11);
            await DispatchViaCodecAsync(leader, 661, BuildC661(0, 5103, 1), 12);
            ClearAll();
            var startResult = await DispatchViaCodecAsync(leader, 658, [], 13);
            Check.Equal("Client110BakalRaidStarted", startResult.Outcome);

            // 6. 回归保护：普通玩家交易 C10(mode=1, 11B) 依然必须由外层 LocalPlayerTradeModule 处理（目标离线返回 LocalPlayerTradeRejected）
            ClearAll();
            byte[] c10Trade = new PacketWriter(11).U16(9999).U8(1).U32(0).U32(0).Bytes();
            var tradeResult = await DispatchViaCodecAsync(leader, 10, c10Trade, 14);
            Check.Equal("LocalPlayerTradeRejected", tradeResult.Outcome);
        }
        finally
        {
            foreach (var session in sessions)
                await session.DisposeAsync();
        }
    }

    private sealed class BakalProductionServiceProvider(
        LocalEntryModule entry,
        ILocalQuestCatalog quests,
        Client110BakalRaidOptions bakalOptions,
        Client110BakalRaidModule.Client110BakalRaidCoordinator bakalCoordinator,
        LocalRaidRecruitDelivery raidDelivery,
        LocalRaidRewardsModule raidRewards,
        LocalPlayerTradeModule playerTrade) : IServiceProvider
    {
        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(LocalEntryModule)) return entry;
            if (serviceType == typeof(ILocalQuestCatalog)) return quests;
            if (serviceType == typeof(Client110BakalRaidOptions)) return bakalOptions;
            if (serviceType == typeof(Client110BakalRaidModule.Client110BakalRaidCoordinator)) return bakalCoordinator;
            if (serviceType == typeof(LocalRaidRecruitDelivery)) return raidDelivery;
            if (serviceType == typeof(LocalRaidRewardsModule)) return raidRewards;
            if (serviceType == typeof(LocalPlayerTradeModule)) return playerTrade;
            return null;
        }
    }

    private sealed class EmptyProdRaidLobbyCatalog : ILocalRaidLobbyCatalog
    {
        public ImmutableArray<LocalRaidLobbyDefinition> Lobbies => [];
        public LocalRaidLobbyDefinition? Get(byte raidType) => null;
    }

    private sealed class EmptyProdRaidParticipants : ILocalRaidParticipants
    {
        public bool TryGetIdentity(GameSession session, out LocalPlayerIdentity identity) { identity = null!; return false; }
        public bool TryGetIdentity(Guid sessionId, out LocalPlayerIdentity identity) { identity = null!; return false; }
        public bool IsCurrent(LocalPlayerIdentity identity) => false;
    }

    private sealed class NoopProdLifecycle : IConnectionLifecycle
    {
        public ValueTask OpenedAsync(TransportKind transport, RouteContext context, CancellationToken token) => ValueTask.CompletedTask;
        public ValueTask ClosedAsync(TransportKind transport, GameSession session) => ValueTask.CompletedTask;
    }

    private sealed class NoopRaidRewardClaimExecutor(ICommandExecutor inner) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken cancellationToken)
        {
            if (command is LocalRaidRewardClaimNextCommand)
            {
                var account = context.Snapshot.Get<LocalAccountSnapshot>()!;
                var outcome = new LocalRaidRewardClaimOutcome(LocalRaidRewardClaimStatus.None, account);
                return ValueTask.FromResult(new CommandEffect("NoopRaidRewardClaim", outcome));
            }
            return inner.ExecuteAsync(command, context, cancellationToken);
        }
    }

    // -------------------------------------------------------------------------
    // Case 14: 巴卡尔 4 项核心实测修复全闭环验证：
    //   1) 未开团(含招募期/3秒倒计时中)禁止 C36 切入作战营地 Area 2/3/4；
    //   2) 开团 3 秒倒计时两阶段拆发：阶段1仅发 State=1 + N581 + N573(mode=1,3s) + 小队建连，不提前弹战况/不提前进营地；
    //      阶段2倒计时结束后再发 State=2 + N2293/N2294/N2296/N2299 战况详情并传进主营地 Area 2；
    //   3) C2061 进图不再重复下发 N11/N9 重置 P2P 隧道；
    //   4) 巴卡尔多人副本 Host 上报队友最后一击 C39(ReportedOwnerKey=队友) 归属归一化、重复上报幂等回空 N38、顺利 C45 过图。
    // -------------------------------------------------------------------------
    private static async Task BakalFourFixesCampGateCountdownNoP2pResetAndTeammateKillMoveRoom()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 27, 12, 30, 0, TimeSpan.Zero));
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            Clock: clock,
            EnableInvaderWaveTimer: false,
            StartCountdownSeconds: 3);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);

        var templates = new BakalRewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        var towns = new BakalCampTownRoutes();
        var quests = new EmptyQuestCatalog();

        ImmutableArray<LocalDungeonMonster> room0Mobs =
        [
            new LocalDungeonMonster(109014472u, 140, Type: 0, BlocksRoom: true),
            new LocalDungeonMonster(109014473u, 140, Type: 0, BlocksRoom: true)
        ];
        var room1Boss = new LocalDungeonMonster(109014474u, 140, Type: 3, BlocksRoom: true);
        var room0 = new LocalDungeonRoom(0, 0, 100007497u, room0Mobs, Gates: 1);
        var room1 = new LocalDungeonRoom(1, 0, 100007498u, [room1Boss], Gates: 4);
        var corridorDef = new LocalDungeonDefinition(100003160u, 1, 0, 1, 0, room0)
        {
            Rooms = [room0, room1],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };
        var dungeons = new MultiBakalDungeonCatalog([corridorDef]);

        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        using var entryModule = new LocalEntryModule(new InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);

        var baseRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        baseRoutes = Client110BakalRaidModule.Routes(baseRoutes, options, coordinator);
        var routeMap = baseRoutes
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
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261127, 10000, 8000);
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], progression, LocalQuestState.Empty, Initialized: true);

        var allContexts = new List<RouteContext>();
        var sessions = new List<GameSession>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();

        async Task<RouteContext> SpawnPlayerAsync(ushort uid, string name, uint peerKey, ushort port)
        {
            var store = new InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChainExecutor(chain);

            var session = new GameSession(65, chain);
            sessions.Add(session);
            var list = new List<WirePacket>();
            framesBySession[session.Id] = list;

            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 1, 500, 220, 0, 0, SampleHash) { Gameplay = profile };
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 10 };
            var account = new LocalAccountSnapshot($"cloud:{uid}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 1, 500, 220, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false
            };
            var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch,
                new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, port, 1, 1400), 1);
            store.Seed(account, assets);
            await session.SubmitAsync(new SeedStateCommand(account, assets, chan, peerState));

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

        async Task<RouteResult> DispatchAsync(RouteContext ctx, ushort opcode, byte[] body, ushort seq)
            => await routeMap[opcode].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, []),
                ctx, CancellationToken.None);

        void ClearAll()
        {
            foreach (var list in framesBySession.Values) list.Clear();
        }

        static byte[] BuildC36(uint town, uint area, ushort x, ushort y, uint prevTown, ushort prevArea)
            => new PacketWriter(25)
                .U32(town).U32(area).U16(x).U16(y).U8(0)
                .U32(prevTown).U16(prevArea).U8(0).U8(0).U32(0)
                .Bytes();

        static byte[] BuildC661(uint action, uint uid, uint val)
            => new PacketWriter(12).U32(action).U32(uid).U32(val).Bytes();

        static byte[] BuildC2061(int dungeonId)
            => new PacketWriter(45)
                .Raw(Make13ByteGarbage(0x44))
                .I32(dungeonId).U32(0).I32(0).I32(0).I32(100).I32(200).I32(0).I32(0)
                .Bytes();

        try
        {
            var p1 = await SpawnPlayerAsync(6101, "BakalHost", 3001u, 17001);
            var p2 = await SpawnPlayerAsync(6102, "BakalMate", 3002u, 17002);

            // 1. 未入团散人严禁通过 C36 进入备战房间 Area 2 / 北营地 Area 3 / 南营地 Area 4
            ClearAll();
            var blockedNoRaid = await DispatchAsync(p1, 36, BuildC36(152, 2, 480, 240, 152, 1), 1);
            Check.Equal("Client110BakalCampAreaBlocked", blockedNoRaid.Outcome);
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 1 && f.Opcode == 36 && f.Body[0] == 0),
                "Unstarted player without raid must receive ACK36 rejected when entering waiting room area 2");
            Check.Equal((ushort)1, p1.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);

            await DispatchAsync(p1, 656, BuildC656(8, "FourFixesRaid", hard: 0, modeRadio: 0), 2);
            await DispatchAsync(p2, 10, new PacketWriter(15).U16(6101).U8(10).U32(100).U32(50000).U32(0).Bytes(), 3);
            await DispatchAsync(p1, 11, new PacketWriter(7).U16(6102).U8(10).U32(0).Bytes(), 4);
            await DispatchAsync(p1, 661, BuildC661(0, 6101, 1), 5);
            await DispatchAsync(p1, 661, BuildC661(0, 6102, 1), 6);

            // 已加入攻坚队（招募期）：允许团长进入备战房间 Area 2（点开战 NPC），但禁止未开团进入北/南营地 Area 3/4
            ClearAll();
            var enterWaitingRoom = await DispatchAsync(p1, 36, BuildC36(152, 2, 480, 240, 152, 1), 7);
            Check.True(enterWaitingRoom.Outcome != "Client110BakalCampAreaBlocked",
                "Recruiting raid member must be allowed to enter waiting room Area 2");
            Check.Equal((ushort)2, p1.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);

            var blockedRecruitingNorth = await DispatchAsync(p2, 36, BuildC36(152, 3, 480, 240, 152, 1), 8);
            Check.Equal("Client110BakalCampAreaBlocked", blockedRecruitingNorth.Outcome);

            // 2. 点击开始攻坚(C658)：阶段 1 必须先发 N2309(flag=1) 抑制 0x11ff7a0 提前弹详情窗，再发 N584(key=1, 3) -> N581；
            //    严禁在倒计时第 0 秒发 N574/N578/N2293/N2294 导致 3 秒未结束就弹出攻坚详情面板！
            ClearAll();
            var startResult = await DispatchAsync(p1, 658, [], 9);
            Check.Equal("Client110BakalRaidStarted", startResult.Outcome);
            var p1Stage1 = framesBySession[p1.Session.Id];
            int idxN2309Lock = p1Stage1.FindIndex(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.RaidFlag3F0NoticeOpcode && f.Body is [1]);
            int idxN584Countdown = p1Stage1.FindIndex(f => f.Class == 0 && f.Opcode == 584 && f.Body.Length == 5 && f.Body[0] == 1);
            int idxN581Prepare = p1Stage1.FindIndex(f => f.Class == 0 && f.Opcode == 581);
            Check.True(idxN2309Lock >= 0 && idxN584Countdown > idxN2309Lock && idxN581Prepare > idxN584Countdown,
                "Stage 1 of C658 must emit N2309(1) -> N584(key=1) -> N581 in strict order");
            Check.True(!p1Stage1.Any(f => f.Class == 0 && f.Opcode is 574 or 578 or 2293 or 2294 or 2296 or 2299),
                "Stage 1 countdown must NOT emit N574/N578/N2293/N2294/N2296/N2299 before countdown finishes");
            Check.Equal((ushort)2, p1.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);
            Check.Equal((ushort)1, p2.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);

            // 倒计时期间仍禁止 C36 进入北/南营地，但允许 C11(kind=0) 自动组队确认与 C2115 建连仲裁组查询
            var blockedPreparingSouth = await DispatchAsync(p2, 36, BuildC36(152, 4, 480, 240, 152, 1), 10);
            Check.Equal("Client110BakalCampAreaBlocked", blockedPreparingSouth.Outcome);
            Check.True(coordinator.TryGetActivePartyConnectGroup(p1.Session.Id, out _, out var connectMembers) && connectMembers.Count == 2,
                "C2115 party connect arbitration must be available during 3s countdown");
            var autoConfirm = await DispatchAsync(p2, 11, new PacketWriter(7).U16(6101).U8(0).U32(0).Bytes(), 11);
            Check.Equal("Client110BakalAutoPartyConfirmed", autoConfirm.Outcome);

            // 阶段 2：3 秒倒计时结束 -> 先发 N2309(flag=0) 解锁详情 UI，再切 State=2、下发战况详情与初始 N583 倒计时；
            //        已在 Area 2 的 p1 不重复传送，仍在 Area 1 的 p2 传进主营地 Area 2
            ClearAll();
            uint raidId = coordinator.TryGetRaidId(p1.Session.Id)!.Value;
            Check.True(await coordinator.CompleteStartCountdownAsync(raidId, p1, CancellationToken.None));
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.RaidFlag3F0NoticeOpcode && f.Body is [0]),
                "Stage 2 after countdown must emit N2309(0) to unlock Bakal UI");
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 0 && f.Opcode == 574 && f.Body[0] == Client110BakalRaidModule.RaidStateRunning),
                "Stage 2 after countdown must emit N574(State=2 Running)");
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 0 && f.Opcode == 583),
                "Stage 2 after countdown must emit initial N583 timers");
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 0 && f.Opcode == 2293),
                "Stage 2 after countdown must emit N2293 party battle info");
            Check.True(framesBySession[p2.Session.Id].Any(f => f.Class == 0 && f.Opcode == 2294),
                "Stage 2 after countdown must broadcast N2294 monster info to all members");
            Check.True(!framesBySession[p1.Session.Id].Any(f => f.Class == 0 && f.Opcode == 24),
                "Player already in waiting room Area 2 must NOT receive redundant N24 teleport");
            Check.Equal((ushort)2, p1.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);
            Check.Equal((ushort)2, p2.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);

            // 3. C2061 进图：因开团阶段已发布相同 P2P 签名，进图绝不重复发 N11/N9 重置已建好的 P2P 隧道
            ClearAll();
            var enterResult = await DispatchAsync(p1, 2061, BuildC2061(100003160), 11);
            Check.Equal("Client110BakalDirectMoveAccepted", enterResult.Outcome);
            Check.True(!framesBySession[p1.Session.Id].Any(f => f.Class == 0 && f.Opcode is 9 or 11),
                "C2061 entry must not re-send N9/N11 when P2P roster signature is unchanged");
            Check.True(!framesBySession[p2.Session.Id].Any(f => f.Class == 0 && f.Opcode is 9 or 11),
                "C2061 follower entry must not re-send N9/N11 when P2P roster signature is unchanged");

            // 4. 巴卡尔多人副本：Host p1 上报队友 p2(UID=6102) 最后一击的 C39 必须归一化放行 -> 重复上报幂等 -> C45 顺利过图到 (1,0)
            ushort mob0 = checked((ushort)p1.Session.Snapshot.Get<LocalDungeonState>()!.ActorFirst);
            ushort mob1 = checked((ushort)(mob0 + 1));

            static byte[] BuildC39(uint actorKey, ushort reportedOwnerKey)
            {
                byte[] body = new byte[74];
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0, 4), actorKey);
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4, 2), reportedOwnerKey);
                return body;
            }

            ClearAll();
            var kill0 = await DispatchAsync(p1, 39, BuildC39(mob0, 6102), 12);
            Check.Equal("LocalDungeonCombatAccepted", kill0.Outcome);
            Check.True(p1.Session.Snapshot.Get<LocalDungeonState>()!.DeadActors.Contains(mob0),
                "Host DeadActors must record teammate-attributed C39 kill");
            Check.True(p2.Session.Snapshot.Get<LocalDungeonState>()!.DeadActors.Contains(mob0),
                "Follower DeadActors must mirror teammate-attributed C39 kill");

            // 队友 p2 再重复上报同一只怪 mob0，必须幂等回空 N38 而不回 ACK39 拒绝
            ClearAll();
            var dupKill0 = await DispatchAsync(p2, 39, BuildC39(mob0, 6102), 13);
            Check.Equal("LocalDungeonCombatReplay", dupKill0.Outcome);
            Check.True(framesBySession[p2.Session.Id].Any(f => f.Class == 0 && f.Opcode == 38),
                "Duplicate mirrored C39 must emit empty N38");
            Check.True(!framesBySession[p2.Session.Id].Any(f => f.Class == 1 && f.Opcode == 39),
                "Duplicate mirrored C39 must never emit ACK39 rejection");

            // 击杀第 2 只怪（同样归属队友 6102），再 C45 切房到 (1,0)
            var kill1 = await DispatchAsync(p1, 39, BuildC39(mob1, 6102), 14);
            Check.Equal("LocalDungeonCombatAccepted", kill1.Outcome);

            byte[] moveRoomBody = new byte[118];
            moveRoomBody[0] = 1;
            moveRoomBody[1] = 0;
            var moveRes = await DispatchAsync(p1, 45, moveRoomBody, 15);
            Check.Equal("LocalDungeonRoomStarted", moveRes.Outcome);
            Check.Equal((byte)1, p1.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            Check.Equal((byte)1, p2.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
        }
        finally
        {
            foreach (var session in sessions)
                await session.DisposeAsync();
        }
    }

    // -------------------------------------------------------------------------
    // Case 15: 巴卡尔专项回归（组队协作 + 双向切房 + 通路不锁死 + 死房防呆 + 退团防断连
    //          + C42/C2073 保护 + C654 跨队同步与三龙锁血 + C1289/C1786/C2068 编解码与静默路由）
    // -------------------------------------------------------------------------
    private static async Task BakalCoopProjectionBidirectionalMoveDeadRoomLeaveRetreatHpLockAndSilentOpcodes()
    {
        // (9) 三条协议均去填充，C1786 由神器装扮模块独占。
        {
            byte[] material = Enumerable.Range(0, LocalChannelInformationPackets.CodecMaterialLength)
                .Select(i => (byte)((i * 31 + 5) & 0xFF))
                .ToArray();
            using var crypto = new Client110PacketCrypto(material);
            var bridgeRoutes = Client110BridgeModule.Routes()
                .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
                .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

            await using var silentSession = new GameSession(8, new SeedChainExecutor(new LocalEntryExecutor(new InMemoryBakalMailStore(), new LocalEntryTests.SyntheticTemplates())));
            var silentOutbound = new List<byte[]>();
            var silentCtx = new RouteContext(
                silentSession,
                (raw, _) => { silentOutbound.Add(raw); return ValueTask.CompletedTask; },
                (_, _) => ValueTask.CompletedTask)
            {
                Client110Bridge = true,
                ChannelId = Client110BakalRaidPackets.ChannelId
            };

            foreach (var (opcode, expectedLen) in new (ushort Opcode, int Len)[] { (1289, 10), (1786, 20), (2068, 121) })
            {
                byte[] logical = Enumerable.Range(0, expectedLen).Select(i => (byte)((i % 251) + 1)).ToArray();
                byte[] wire = Client110PacketCodec.EncodeGameC2S(1, opcode, 77, logical, crypto);
                var decoded = Client110PacketCodec.DecodeGameC2S(wire, crypto);
                Check.Equal(opcode, decoded.Opcode);
                Check.Equal(expectedLen, decoded.Body.Length);
                Check.Bytes(logical, decoded.Body);

                if (opcode == 1786)
                {
                    Check.True(!bridgeRoutes.ContainsKey(opcode));
                    continue;
                }
                Check.True(bridgeRoutes.TryGetValue(opcode, out var handler), $"Silent route C{opcode} must be registered in Client110BridgeModule");
                silentOutbound.Clear();
                var res = await handler!.HandleAsync(decoded, silentCtx, CancellationToken.None);
                Check.Equal("Client110AuxiliaryObserved", res.Outcome);
                Check.Equal(0, silentOutbound.Count);
            }
        }

        // 构建涵盖通路图 (100003160/100003162)、冰龙 (100003150)、格尔达 (100003156) 的多人完整管线
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 27, 15, 0, 0, TimeSpan.Zero));
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            Clock: clock,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            EnableEmptyPalaceAnger: false,
            CampTeleportMoveCooldownMs: 1500,
            EnforceDragonHpLock: true);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);

        var templates = new BakalRewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        var towns = new BakalCampTownRoutes();
        var quests = new EmptyQuestCatalog();

        // 100003160 爆龙王御道：(0,0)->(1,0)->(2,0)，其中 BossX=1, BossY=0 且 (1,0) 含非 Type3 阻塞怪（验证不触发 DungeonCleared）
        var roadR0 = new LocalDungeonRoom(0, 0, 100007497u, [new LocalDungeonMonster(109014471u, 140, Type: 0, BlocksRoom: true)], Gates: 1);
        var roadR1 = new LocalDungeonRoom(1, 0, 100007498u, [new LocalDungeonMonster(109014471u, 140, Type: 0, BlocksRoom: true)], Gates: 5);
        var roadR2 = new LocalDungeonRoom(2, 0, 100007499u, [new LocalDungeonMonster(109014471u, 140, Type: 0, BlocksRoom: false)], Gates: 4);
        var roadDef = new LocalDungeonDefinition(100003160u, 1, 0, 1, 0, roadR0)
        {
            Rooms = [roadR0, roadR1, roadR2],
            BasisLevel = 140, ResourceHash = SampleHash, SelectableDifficulties = [0, 1, 2, 3, 4],
            Client110RelaxedStory = true,
            EntryFatigueCost = 0, RoomFatigueCost = 0, DisableDrops = true, DisableClearReward = true,
            DisableExperience = true, UsesOrdinaryRewards = false, UsesOrdinaryMonsterDrops = false, ExperienceMultiplier = 0
        };

        // 100003162 龙牙廊（南）：(0,0)<->(1,0)<->(2,0)<->(3,0)，BossX=1, BossY=0，验证从 (3,0) 进图保留合法入口且清完 (1,0) 不锁死
        var southR0 = new LocalDungeonRoom(0, 0, 100007505u, [], Gates: 1);
        var southR1 = new LocalDungeonRoom(1, 0, 100007506u, [new LocalDungeonMonster(109014481u, 140, Type: 0, BlocksRoom: true)], Gates: 5);
        var southR2 = new LocalDungeonRoom(2, 0, 100007507u, [], Gates: 5);
        var southR3 = new LocalDungeonRoom(3, 0, 100007508u, [], Gates: 4);
        var southDef = new LocalDungeonDefinition(100003162u, 1, 0, 1, 0, southR0)
        {
            Rooms = [southR0, southR1, southR2, southR3],
            BasisLevel = 140, ResourceHash = SampleHash, SelectableDifficulties = [0, 1, 2, 3, 4],
            Client110RelaxedStory = true,
            EntryFatigueCost = 0, RoomFatigueCost = 0, DisableDrops = true, DisableClearReward = true,
            DisableExperience = true, UsesOrdinaryRewards = false, UsesOrdinaryMonsterDrops = false, ExperienceMultiplier = 0
        };

        // 100003150 冰龙的彻寒堂：(0,0) 无门死房，(0,1) 可达战斗入口 Start -> (1,1) Boss 房
        var skasaDead00 = new LocalDungeonRoom(0, 0, 100007439u, [], Gates: 0);
        var skasaEntry01 = new LocalDungeonRoom(0, 1, 100007440u, [], Gates: 1);
        var skasaBoss11 = new LocalDungeonRoom(1, 1, 100007441u, [new LocalDungeonMonster(109014476u, 140, Type: 3, BlocksRoom: true)], Gates: 4);
        var skasaDef = new LocalDungeonDefinition(100003150u, 1, 0, 1, 1, skasaEntry01)
        {
            Rooms = [skasaDead00, skasaEntry01, skasaBoss11],
            BasisLevel = 140, ResourceHash = SampleHash, SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0, RoomFatigueCost = 0, DisableDrops = true, DisableClearReward = true,
            DisableExperience = true, UsesOrdinaryRewards = false, UsesOrdinaryMonsterDrops = false, ExperienceMultiplier = 0
        };

        // 100003156 永滞之湖（格尔达）：(0,0) 无门死房，(0,1) 可达战斗入口 Start
        var gerdaDead00 = new LocalDungeonRoom(0, 0, 100007482u, [], Gates: 0);
        var gerdaEntry01 = new LocalDungeonRoom(0, 1, 100007483u, [new LocalDungeonMonster(109014472u, 140, Type: 3, BlocksRoom: true)], Gates: 0);
        var gerdaDef = new LocalDungeonDefinition(100003156u, 1, 0, 0, 1, gerdaEntry01)
        {
            Rooms = [gerdaDead00, gerdaEntry01],
            BasisLevel = 140, ResourceHash = SampleHash, SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0, RoomFatigueCost = 0, DisableDrops = true, DisableClearReward = true,
            DisableExperience = true, UsesOrdinaryRewards = false, UsesOrdinaryMonsterDrops = false, ExperienceMultiplier = 0
        };

        var dungeons = new MultiBakalDungeonCatalog([roadDef, southDef, skasaDef, gerdaDef]);

        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        using var entryModule = new LocalEntryModule(new InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);
        var baseRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        baseRoutes = Client110BakalRaidModule.Routes(baseRoutes, options, coordinator);
        var routeMap = baseRoutes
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
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261127, 10000, 8000);
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], progression, LocalQuestState.Empty, Initialized: true);

        var allContexts = new List<RouteContext>();
        var sessions = new List<GameSession>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();

        async Task<RouteContext> SpawnAsync(ushort uid, string name, uint peerKey, ushort port)
        {
            var store = new InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChainExecutor(chain);

            var session = new GameSession(65, chain);
            sessions.Add(session);
            var list = new List<WirePacket>();
            framesBySession[session.Id] = list;

            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 1, 500, 220, 0, 0, SampleHash) { Gameplay = profile };
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 10 };
            var account = new LocalAccountSnapshot($"cloud:{uid}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 1, 500, 220, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false
            };
            var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch,
                new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, port, 1, 1400), 1);
            store.Seed(account, assets);
            await session.SubmitAsync(new SeedStateCommand(account, assets, chan, peerState));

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

        async Task<RouteResult> DispatchAsync(RouteContext ctx, ushort opcode, byte[] body, ushort seq)
            => await routeMap[opcode].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, []),
                ctx, CancellationToken.None);

        void ClearAll() { foreach (var l in framesBySession.Values) l.Clear(); }
        static byte[] BuildC661(uint action, uint uid, uint val) => new PacketWriter(12).U32(action).U32(uid).U32(val).Bytes();
        static byte[] BuildC2061(int dungeonId, int startX = -1, int startY = -1)
            => new PacketWriter(45).Raw(Make13ByteGarbage(0x21)).I32(dungeonId).U32(0).I32(startX).I32(startY).I32(0).I32(0).I32(0).I32(0).Bytes();
        static byte[] BuildC39(uint actorKey, ushort ownerKey)
        {
            byte[] body = new byte[74];
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0, 4), actorKey);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4, 2), ownerKey);
            return body;
        }
        static byte[] BuildC45(byte x, byte y)
        {
            byte[] body = new byte[118];
            body[0] = x;
            body[1] = y;
            return body;
        }
        static byte[] BuildC654(uint key, uint val, byte mode = 0)
            => new PacketWriter(9).U32(key).U32(val).U8(mode).Bytes();
        static Dictionary<uint, (uint State, uint Hp)> ParseMonsterHpN2294(byte[] body)
        {
            byte count = body[0];
            var map = new Dictionary<uint, (uint, uint)>(count);
            for (int i = 0; i < count; i++)
            {
                int off = 1 + i * 19;
                uint loc = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(off + 4, 4));
                uint st = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(off + 8, 4));
                uint hp = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(off + 12, 4));
                map[loc] = (st, hp);
            }
            return map;
        }

        try
        {
            var p1 = await SpawnAsync(7101, "CoopRed1", 7001u, 18001);
            var p2 = await SpawnAsync(7102, "CoopRed2", 7002u, 18002);
            var p3 = await SpawnAsync(7103, "CoopRed3", 7003u, 18003);
            var p4 = await SpawnAsync(7104, "CoopYel1", 7004u, 18004);

            // 建团并编队：红队 (p1, p2, p3)，黄队 (p4) -> 开团
            await DispatchAsync(p1, 656, BuildC656(8, "CoopRegressionRaid", hard: 0, modeRadio: 0), 1);
            foreach (var mate in new[] { p2, p3, p4 })
            {
                ushort uid = mate.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id;
                await DispatchAsync(mate, 10, new PacketWriter(15).U16(7101).U8(10).U32(55000).U32(1).U32(0).Bytes(), 2);
                await DispatchAsync(p1, 11, new PacketWriter(7).U16(uid).U8(10).U32(0).Bytes(), 3);
            }
            await DispatchAsync(p1, 661, BuildC661(0, 7101, 1), 4);
            await DispatchAsync(p1, 661, BuildC661(0, 7102, 1), 5);
            await DispatchAsync(p1, 661, BuildC661(0, 7103, 1), 6);
            await DispatchAsync(p1, 661, BuildC661(0, 7104, 2), 7);
            await DispatchAsync(p1, 658, [], 8);

            void CheckCorridorPanelLocation(uint redSlot)
            {
                foreach (var observer in new[] { p1, p2, p3, p4 })
                {
                    var frames = framesBySession[observer.Session.Id];
                    var notices = frames.Where(f => f.Class == 0 && f.Opcode == 2293).ToArray();
                    Check.True(notices.Length == 1,
                        $"C45 crossing into slot {redSlot} must update the attack panel once for every raid member. Notices: {notices.Length}");
                    var body = notices[0].Body;
                    Check.Equal(redSlot, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1 + 4, 4)));
                    Check.Equal(52u, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1 + 172 + 4, 4)));
                    if (observer != p4)
                    {
                        int room = frames.FindIndex(f => f.Class == 0 && f.Opcode == 29);
                        Check.True(room >= 0 && room < frames.IndexOf(notices[0]),
                            "Same-party members must receive the room change before the panel location");
                    }
                }
                Check.True(!framesBySession[p4.Session.Id].Any(f => f.Class == 0 && f.Opcode == 29),
                    "A different party must receive the new panel position without moving its own room");
            }

            // (1) 多人 C2061 进图队友投影：严格对齐军团真机验证帧序
            //     队友 N2 Mode0 + N2 PeerMode1 -> 全员 N3 State -> N26 -> N27 -> N28 -> N29
            //     同时验证走廊图 100003160 传 StartRoomOverride=(0,0) 保持合法入口 (0,0)
            ClearAll();
            var enterRoad = await DispatchAsync(p1, 2061, BuildC2061(100003160, 0, 0), 9);
            Check.Equal("Client110BakalDirectMoveAccepted", enterRoad.Outcome);
            ushort[] redUids = [7101, 7102, 7103];
            foreach (var red in new[] { p1, p2, p3 })
            {
                var run = red.Session.Snapshot.Get<LocalDungeonState>()!;
                Check.Equal((byte)0, run.Room!.X);
                Check.Equal((byte)0, run.Room!.Y);
                var list = framesBySession[red.Session.Id];
                int idx26 = list.FindIndex(f => f.Class == 0 && f.Opcode == 26);
                int idx27 = list.FindIndex(f => f.Class == 0 && f.Opcode == 27);
                int idx28 = list.FindIndex(f => f.Class == 0 && f.Opcode == 28);
                int idx29 = list.FindIndex(f => f.Class == 0 && f.Opcode == 29);
                int firstN2Before26 = list.FindIndex(0, idx26 > 0 ? idx26 : 0, f => f.Class == 0 && f.Opcode == 2);
                int firstN3Before26 = list.FindIndex(0, idx26 > 0 ? idx26 : 0, f => f.Class == 0 && f.Opcode == 3);
                Check.True(idx26 >= 0 && idx27 > idx26 && idx28 > idx27 && idx29 > idx28,
                    "Co-op C2061 must emit N26 -> N27 -> N28 -> N29 in order for every party member");
                Check.True(firstN2Before26 >= 0 && firstN3Before26 > firstN2Before26 && firstN3Before26 < idx26,
                    "Co-op C2061 must emit teammate N2 Mode0/PeerMode1 and full-party N3 State before N26 -> N27 -> N28 -> N29");

                var n2Before26 = list.Take(idx26).Where(f => f.Class == 0 && f.Opcode == 2).ToList();
                Check.Equal(2, n2Before26.Count(f => f.Body.Length > 0 && f.Body[0] == 0));
                Check.Equal(2, n2Before26.Count(f => f.Body.Length > 0 && f.Body[0] == 1));

                var n3ActorIds = list.Take(idx26)
                    .Where(f => f.Class == 0 && f.Opcode == 3 && f.Body.Length >= 3)
                    .Select(f => BinaryPrimitives.ReadUInt16LittleEndian(f.Body.AsSpan(1, 2)))
                    .ToHashSet();
                foreach (ushort uid in redUids)
                    Check.True(n3ActorIds.Contains(uid), $"Co-op C2061 N3 missing member uid={uid}");
            }

            // (1) C2072 推进 Loading -> Ready 时补发全员 N3
            ClearAll();
            Check.Equal(LocalDungeonPhase.Loading, p2.Session.Snapshot.Get<LocalDungeonState>()!.Phase);
            var finishP2 = await DispatchAsync(p2, 2072, [], 10);
            Check.Equal("Client110BakalFinishLoadingAccepted", finishP2.Outcome);
            Check.Equal(LocalDungeonPhase.Ready, p2.Session.Snapshot.Get<LocalDungeonState>()!.Phase);
            var p2LoadN3Ids = framesBySession[p2.Session.Id]
                .Where(f => f.Class == 0 && f.Opcode == 3 && f.Body.Length >= 3)
                .Select(f => BinaryPrimitives.ReadUInt16LittleEndian(f.Body.AsSpan(1, 2)))
                .ToHashSet();
            foreach (ushort uid in redUids)
                Check.True(p2LoadN3Ids.Contains(uid), $"C2072 Loading->Ready must emit N3 for in-dungeon member uid={uid}");

            // 让 p1 与 p3 也进入 Ready，随后使 p3 倒地，测试 (2) 双向切房同步 + (3) 通路图 100003160 (1,0) 不锁死
            await DispatchAsync(p1, 37, new byte[8], 11);
            await DispatchAsync(p3, 37, new byte[8], 12);
            await DispatchAsync(p3, 40, new PacketWriter(4).U16(200).U16(200).Bytes(), 13);
            Check.True(p3.Session.Snapshot.Get<LocalDungeonState>()!.Death is not null, "p3 must be dead before leader room move");

            ushort roadMob0 = LocalDungeonNavigation.ActorBase(p1.Session.Snapshot.Get<LocalDungeonState>()!);
            await DispatchAsync(p1, 39, BuildC39(roadMob0, 7101), 14);

            // (2a) 队长切房到 (1,0)：滞后队友 p2（存活）与 p3（倒地）均推进至 (1,0) 且真实收到 N29 + N36（不发伪 ACK45）
            ClearAll();
            var leadMove10 = await DispatchAsync(p1, 45, BuildC45(1, 0), 15);
            Check.Equal("LocalDungeonRoomStarted", leadMove10.Outcome);
            foreach (var mate in new[] { p2, p3 })
            {
                var st = mate.Session.Snapshot.Get<LocalDungeonState>()!;
                Check.Equal((byte)1, st.Room!.X);
                Check.Equal((byte)0, st.Room!.Y);
                Check.True(framesBySession[mate.Session.Id].Any(f => f.Class == 0 && f.Opcode == 29), "Follower must receive N29 on leader C45");
                Check.True(framesBySession[mate.Session.Id].Any(f => f.Class == 0 && f.Opcode == 36), "Follower must receive N36 on leader C45");
                Check.True(!framesBySession[mate.Session.Id].Any(f => f.Class == 1 && f.Opcode == 45), "Follower must not receive spurious ACK45");
            }
            CheckCorridorPanelLocation(21u);

            // (3a) 通路图 100003160 清光 (1,0) 阻塞怪后 DungeonCleared == false，且由 (2b) 队员 p2 先发 C45 过图到 (2,0) 正常成功！
            ushort roadMob1 = LocalDungeonNavigation.ActorBase(p2.Session.Snapshot.Get<LocalDungeonState>()!);
            await DispatchAsync(p2, 39, BuildC39(roadMob1, 7102), 16);
            Check.True(p2.Session.Snapshot.Get<LocalDungeonState>()!.ClearedRooms.Contains((1, 0)));
            Check.True(!p2.Session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared,
                "Bakal corridor 100003160 clearing (1,0) must NOT set DungeonCleared=true");
            Check.True(!p1.Session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared,
                "Mirrored corridor 100003160 clear on leader must NOT set DungeonCleared=true");

            // (2b) 队员 p2 先切房到 (2,0)：滞后队长 p1 与倒地队友 p3 均同步推进到 (2,0) 并真实收到 N29 + N36
            ClearAll();
            var mateMove20 = await DispatchAsync(p2, 45, BuildC45(2, 0), 17);
            Check.Equal("LocalDungeonRoomStarted", mateMove20.Outcome);
            foreach (var lagging in new[] { p1, p3 })
            {
                var st = lagging.Session.Snapshot.Get<LocalDungeonState>()!;
                Check.Equal((byte)2, st.Room!.X);
                Check.Equal((byte)0, st.Room!.Y);
                Check.True(framesBySession[lagging.Session.Id].Any(f => f.Class == 0 && f.Opcode == 29), "Lagging leader/dead mate must receive N29 on teammate-first C45");
                Check.True(framesBySession[lagging.Session.Id].Any(f => f.Class == 0 && f.Opcode == 36), "Lagging leader/dead mate must receive N36 on teammate-first C45");
            }
            CheckCorridorPanelLocation(20u);

            // (6a) 副本内非队长 C42 拦截 + 提示；队长 C42 仍带全队撤退
            await DispatchAsync(p1, 37, new byte[8], 18);
            await DispatchAsync(p2, 37, new byte[8], 18);
            ClearAll();
            var blockedC42 = await DispatchAsync(p2, 42, [], 18);
            Check.Equal("Client110BakalRetreatBlocked", blockedC42.Outcome);
            Check.True(framesBySession[p2.Session.Id].Any(f => f.Class == 0 && f.Opcode == LocalServerNoticePackets.Opcode),
                "Blocked non-leader C42 must emit announcement notice");
            Check.Equal(LocalDungeonPhase.Ready, p2.Session.Snapshot.Get<LocalDungeonState>()!.Phase);

            ClearAll();
            await DispatchAsync(p1, 42, [], 19);
            foreach (var red in new[] { p1, p2, p3 })
            {
                var st = red.Session.Snapshot.Get<LocalDungeonState>();
                Check.True(st is null || st.Phase == LocalDungeonPhase.Idle, "Leader C42 must retreat whole party out of dungeon");
            }

            // (6b) 多人 C2073 切营地后立即 C2061 在 1500ms 冷却窗内被保护拒绝、过窗后放行
            clock.AdvanceSeconds(15);
            ClearAll();
            await DispatchAsync(p1, 2073, new PacketWriter(17).Raw(Make13ByteGarbage(0x31)).U32(3).Bytes(), 20);
            Check.Equal((ushort)3, p1.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);
            Check.Equal((ushort)3, p2.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);

            ClearAll();
            var blockedMove = await DispatchAsync(p1, 2061, BuildC2061(100003162, 3, 0), 21);
            Check.Equal("Client110BakalDirectMoveRejected", blockedMove.Outcome);
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 1 && f.Opcode == 2061 && f.Body[0] == 0));
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 0 && f.Opcode == LocalServerNoticePackets.Opcode));

            clock.AdvanceMilliseconds(1500);
            ClearAll();
            // (3b & 4b) 过窗放行进走廊图 100003162 传 StartRoomOverride=(3,0) -> 保持合法入口 (3,0)，走到 (1,0) 清光阻塞怪后不锁死且可切 (0,0)
            var enterSouth = await DispatchAsync(p1, 2061, BuildC2061(100003162, 3, 0), 22);
            Check.Equal("Client110BakalDirectMoveAccepted", enterSouth.Outcome);
            Check.Equal((byte)3, p1.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            Check.Equal((byte)0, p1.Session.Snapshot.Get<LocalDungeonState>()!.Room!.Y);
            await DispatchAsync(p1, 37, new byte[8], 23);
            await DispatchAsync(p2, 37, new byte[8], 24);
            await DispatchAsync(p3, 37, new byte[8], 25);
            await DispatchAsync(p1, 45, BuildC45(2, 0), 26);
            await DispatchAsync(p1, 45, BuildC45(1, 0), 27);
            ushort southMob1 = LocalDungeonNavigation.ActorBase(p1.Session.Snapshot.Get<LocalDungeonState>()!);
            await DispatchAsync(p1, 39, BuildC39(southMob1, 7101), 28);
            Check.True(!p1.Session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared,
                "Bakal corridor 100003162 clearing (1,0) must NOT set DungeonCleared=true");
            var southMove0 = await DispatchAsync(p1, 45, BuildC45(0, 0), 29);
            Check.Equal("LocalDungeonRoomStarted", southMove0.Outcome);

            // (4a) 冰龙 100003150 存活时传 (0,0) 直达冰龙真身 Boss 房 (1,1)；非冰龙核心图仍防呆回退到合法入口
            // 同时验证 (7) C654(217..228) 跨队血量同步与三龙锁血
            ClearAll();
            var enterSkasa = await DispatchAsync(p1, 2061, BuildC2061(100003150, 0, 0), 30);
            Check.Equal("Client110BakalDirectMoveAccepted", enterSkasa.Outcome);
            foreach (var red in new[] { p1, p2, p3 })
            {
                var st = red.Session.Snapshot.Get<LocalDungeonState>()!;
                Check.Equal((byte)1, st.Room!.X);
                Check.Equal((byte)1, st.Room!.Y);
            }

            // (7a) 红队(A队)打冰龙发 C654(223, 4000) -> Symbols[203]=6000 + N570 + N2294(ObjectState=0, Hp=6000)
            ClearAll();
            await DispatchAsync(p1, 654, BuildC654(223u, 4000u), 31);
            var n570AfterA = ParseSymbolsN570(framesBySession[p1.Session.Id].Single(f => f.Class == 0 && f.Opcode == 570).Body);
            Check.Equal(6000u, n570AfterA[Client110BakalRaidModule.SymbolSkasaHp]);
            var n2294AfterA = ParseMonsterHpN2294(framesBySession[p1.Session.Id].Single(f => f.Class == 0 && f.Opcode == 2294).Body);
            Check.Equal((0u, 6000u), n2294AfterA[26u]);
            // 黄队(B队)也实时收到广播
            Check.Equal((0u, 6000u), ParseMonsterHpN2294(framesBySession[p4.Session.Id].Single(f => f.Class == 0 && f.Opcode == 2294).Body)[26u]);

            // (7b) 3 龙存活时，对巴卡尔发 C654(217, 8000) 必须被三龙锁血至 5500
            ClearAll();
            await DispatchAsync(p1, 654, BuildC654(217u, 8000u), 32);
            var n570BakalLock = ParseSymbolsN570(framesBySession[p1.Session.Id].Single(f => f.Class == 0 && f.Opcode == 570).Body);
            Check.Equal(5500u, n570BakalLock[Client110BakalRaidModule.SymbolBakalHp]);
            var n2294BakalLock = ParseMonsterHpN2294(framesBySession[p1.Session.Id].Single(f => f.Class == 0 && f.Opcode == 2294).Body);
            Check.Equal((0u, 5500u), n2294BakalLock[24u]);

            // (5a) 战斗中退团不冲断图内 P2P：红队 3 人在 100003150 作战，p3 发 C657 退团 -> 图内队友 p1/p2 不收 N9 重置
            ClearAll();
            await DispatchAsync(p3, 657, new PacketWriter(2).U16(7103).Bytes(), 33);
            Check.Equal((uint?)null, coordinator.TryGetRaidId(p3.Session.Id));
            foreach (var stillIn in new[] { p1, p2 })
            {
                Check.True(!framesBySession[stillIn.Session.Id].Any(f => f.Class == 0 && f.Opcode == 9),
                    "Mid-dungeon C657 leave must NOT send N9 P2P reset to teammates still in dungeon");
                Check.True(framesBySession[stillIn.Session.Id].Any(f => f.Class == 0 && f.Opcode == 578),
                    "Remaining teammates must receive N578 member update");
            }

            // 红队撤退后，黄队(B队) p4 进冰龙 100003150 -> 直达 (1,1) Boss 房且 N2294 与 N570 仍保持残血 6000
            await DispatchAsync(p1, 2073, new PacketWriter(17).Raw(Make13ByteGarbage(0x32)).U32(2).Bytes(), 34);
            ClearAll();
            await DispatchAsync(p4, 2061, BuildC2061(100003150, 0, 0), 35);
            Check.Equal((byte)1, p4.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            Check.Equal((byte)1, p4.Session.Snapshot.Get<LocalDungeonState>()!.Room!.Y);
            var n2294BEnter = ParseMonsterHpN2294(framesBySession[p4.Session.Id].Last(f => f.Class == 0 && f.Opcode == 2294).Body);
            Check.Equal((0u, 6000u), n2294BEnter[26u]);
            // C654 增量同步：非血量自定义符号 299 仅下发变更键 299，不重发未变化的静态符号（防 NPC 提醒复读）；
            // 冰龙残血 6000 已由上方 N2294 与重连快照完整保留
            ClearAll();
            await DispatchAsync(p4, 654, BuildC654(299u, 1u), 36);
            var customDelta = ParseSymbolsN570(framesBySession[p4.Session.Id].Single(f => f.Class == 0 && f.Opcode == 570).Body);
            Check.Equal(1u, customDelta[299u]);
            Check.True(!customDelta.ContainsKey(Client110BakalRaidModule.SymbolPhase1Init));

            // (5b) 2 人团退 1 人不漏广播 N578/N2293/N571（先让 p2 退团留下 p1+p4 共 2 人，随后在冰龙副本中的 p4 退团 -> 唯一剩余成员 p1 收到 N578+N2293+N571）
            await DispatchAsync(p2, 657, new PacketWriter(2).U16(7102).Bytes(), 37);
            ClearAll();
            await DispatchAsync(p4, 657, new PacketWriter(2).U16(7104).Bytes(), 38);
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 0 && f.Opcode == 578),
                "2-player raid leave must broadcast N578 to the sole remaining member");
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 0 && f.Opcode == 2293),
                "2-player raid leave emptying active party must broadcast N2293 to the sole remaining member");
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 0 && f.Opcode == 571),
                "2-player raid leave from active dungeon must broadcast N571 to the sole remaining member");

            // (4a 续) 进 100003156（格尔达）传 StartRoomOverride=(0,0) -> 实际落点回退至 (0,1)
            clock.AdvanceSeconds(30);
            ClearAll();
            var enterGerda = await DispatchAsync(p1, 2061, BuildC2061(100003156, 0, 0), 39);
            Check.Equal("Client110BakalDirectMoveAccepted", enterGerda.Outcome);
            var gerdaRun = p1.Session.Snapshot.Get<LocalDungeonState>()!;
            Check.Equal((byte)0, gerdaRun.Room!.X);
            Check.Equal((byte)1, gerdaRun.Room!.Y);
        }
        finally
        {
            foreach (var session in sessions)
                await session.DisposeAsync();
        }
    }

    // -------------------------------------------------------------------------
    // Case 16: 国服核心机制端到端校验（初始支援库存、单队正殿狂暴/600s超时/300s&480s冷却、
    //          15/30/45/60s 递增复活冷却、100003149->100003165 最后一击与180s超时、
    //          翻牌最低通关 2 次门槛与竞拍分红资格、首进门将触发三龙苏醒与 60s +50 狂暴）
    // -------------------------------------------------------------------------
    private static async Task BakalAuthenticCnMechanicsDragonAwakenAngerPalaceLimitReviveCooldownLastBlowAndClearCount()
    {
        static Dictionary<uint, byte> ParseDungeonStatesN572(byte[] body)
        {
            byte count = body[1];
            var map = new Dictionary<uint, byte>(count);
            for (int i = 0; i < count; i++)
            {
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(2 + i * 5, 4));
                byte st = body[2 + i * 5 + 4];
                map[id] = st;
            }
            return map;
        }

        static Dictionary<ushort, (byte FlagRaw, byte CardCount, (uint ItemId, ushort Count)[] Cards)> ParseRewardCardsN587(byte[] body)
        {
            var map = new Dictionary<ushort, (byte, byte, (uint, ushort)[])>();
            int pos = 1;
            byte playerCount = body[pos++];
            for (int i = 0; i < playerCount; i++)
            {
                ushort uid = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(pos, 2));
                pos += 2;
                pos += 1; // slot
                int nameLen = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(pos, 4));
                pos += 4 + nameLen;
                byte flagRaw = body[pos++];
                byte cardCount = body[pos++];
                var cards = new (uint ItemId, ushort Count)[cardCount];
                for (int j = 0; j < cards.Length; j++)
                {
                    cards[j] = (BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(pos + 1)),
                        BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(pos + 5)));
                    pos += Client110BakalRaidPackets.RewardCardBytes;
                }
                map.Add(uid, (flagRaw, cardCount, cards));
            }
            Check.Equal(body.Length, pos);
            return map;
        }

        static Dictionary<ushort, bool> ParseBiddingJoinN2069(byte[] body)
        {
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(0, 4));
            var map = new Dictionary<ushort, bool>((int)count);
            for (int i = 0; i < count; i++)
            {
                ushort uid = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(4 + i * 3, 2));
                bool eligible = body[4 + i * 3 + 2] != 0;
                map[uid] = eligible;
            }
            return map;
        }

        static byte[] BuildC661(uint action, uint uid, uint val) => new PacketWriter(12).U32(action).U32(uid).U32(val).Bytes();
        static byte[] BuildC2061(int dungeonId) => new PacketWriter(45).Raw(Make13ByteGarbage(0x55)).I32(dungeonId).U32(0).I32(-1).I32(-1).I32(0).I32(0).I32(0).I32(0).Bytes();

        var templates = new BakalRewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        var towns = new BakalCampTownRoutes();
        var quests = new EmptyQuestCatalog();

        LocalDungeonDefinition MakeSingleRoomDef(uint dungeonId, uint mapId, uint bossCode)
        {
            var r0 = new LocalDungeonRoom(0, 0, mapId, [new LocalDungeonMonster(bossCode, 140, Type: 3, BlocksRoom: true)], Gates: 0);
            return new LocalDungeonDefinition(dungeonId, 1, 0, 0, 0, r0)
            {
                Rooms = [r0], BasisLevel = 140, ResourceHash = SampleHash, SelectableDifficulties = [0, 1, 2, 3, 4],
                EntryFatigueCost = 0, RoomFatigueCost = 0, DisableDrops = true, DisableClearReward = true,
                DisableExperience = true, UsesOrdinaryRewards = false, UsesOrdinaryMonsterDrops = false, ExperienceMultiplier = 0
            };
        }

        var dungeons = new MultiBakalDungeonCatalog([
            MakeSingleRoomDef(100003149u, 100007430u, 109014482u), // 爆龙王正殿
            MakeSingleRoomDef(100003153u, 100007460u, 109014474u), // 斯万
            MakeSingleRoomDef(100003154u, 100007525u, 109014473u), // 布洛娜（门将）
            MakeSingleRoomDef(100003155u, 100007472u, 109014468u), // 雾中楼阁
            MakeSingleRoomDef(100003165u, 100007430u, 109014482u)  // 最后一击
        ]);

        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261127, 10000, 8000);
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], progression, LocalQuestState.Empty, Initialized: true);

        async Task<(Client110BakalRaidModule.Client110BakalRaidCoordinator Coordinator,
            Dictionary<ushort, IFrameHandler> RouteMap,
            List<RouteContext> AllContexts,
            List<GameSession> Sessions,
            Dictionary<Guid, List<WirePacket>> Frames,
            Func<ushort, string, uint, ushort, long, Task<RouteContext>> SpawnAsync)> CreateWorldAsync(
            ManualTimeProvider clock,
            Client110BakalRaidOptions opts)
        {
            var coord = new Client110BakalRaidModule.Client110BakalRaidCoordinator(opts);
            var entryMod = new LocalEntryModule(new InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);
            var routes = Client110DungeonModule.Routes(entryMod.Routes(), quests);
            routes = Client110BakalRaidModule.Routes(routes, opts, coord);
            var map = routes
                .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
                .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

            var allContexts = new List<RouteContext>();
            var sessions = new List<GameSession>();
            var frames = new Dictionary<Guid, List<WirePacket>>();

            async Task<RouteContext> SpawnAsync(ushort uid, string name, uint peerKey, ushort port, long gold)
            {
                var store = new InMemoryBakalMailStore();
                ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
                chain = new LocalAssetsExecutor(store, chain, templates);
                chain = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, chain);
                chain = new LocalMailboxPresentationExecutor(chain);
                chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
                chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
                chain = new LocalRevivalExecutor(store, chain);
                chain = new LocalDungeonSettlementExecutor(store, store, chain);
                chain = new SeedChainExecutor(chain);

                var session = new GameSession(65, chain);
                sessions.Add(session);
                var list = new List<WirePacket>();
                frames[session.Id] = list;

                var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 1, 500, 220, 0, 0, SampleHash) { Gameplay = profile };
                var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = gold, Coin = 20 };
                var account = new LocalAccountSnapshot($"cloud:{uid}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
                var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 1, 500, 220, 0))
                {
                    SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                    PendingPlacement = false
                };
                var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch,
                    new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, port, 1, 1400), 1);
                store.Seed(account, assets);
                await session.SubmitAsync(new SeedStateCommand(account, assets, chan, peerState));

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

            await Task.CompletedTask;
            return (coord, map, allContexts, sessions, frames, SpawnAsync);
        }

        // ---------------------------------------------------------------------
        // Part A: 初始支援库存(普通[0,0,0,0,1] / 困难[0,0,0,0,2])、单队正殿狂暴(120s宽限/10s空城/1s有人)、
        //         600s 超时无惩罚踢出 + 300s/480s 再入场冷却、15/30/45/60s 递增复活冷却
        // ---------------------------------------------------------------------
        {
            var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 27, 16, 0, 0, TimeSpan.Zero));
            var opts = new Client110BakalRaidOptions(
                Clock: clock,
                ItemTemplates: templates,
                EnableInvaderWaveTimer: false,
                EnableAuctionTimer: false,
                EnableRevivalCooldown: true);
            var (coord, routes, _, sessions, frames, spawn) = await CreateWorldAsync(clock, opts);
            try
            {
                var pNormal = await spawn(8101, "NormSolo", 8001u, 19001, 500_000);
                async Task<RouteResult> SendAsync(RouteContext c, ushort op, byte[] body, ushort seq)
                    => await routes[op].HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []), c, CancellationToken.None);

                await SendAsync(pNormal, 656, BuildC656(8, "AuthenticNormal", hard: 0, modeRadio: 0), 1);
                await SendAsync(pNormal, 661, BuildC661(0, 8101, 1), 2);
                frames[pNormal.Session.Id].Clear();
                await SendAsync(pNormal, 658, [], 3);

                // 1) 普通模式初始库存 [0,0,0,0,1]，且 100003165 初始锁定
                var normN2296 = frames[pNormal.Session.Id].Single(f => f.Class == 0 && f.Opcode == 2296);
                Check.Bytes([0, 0, 0, 0, 1], normN2296.Body.AsSpan(0, 5).ToArray());
                var normN572 = ParseDungeonStatesN572(frames[pNormal.Session.Id].Single(f => f.Class == 0 && f.Opcode == 572).Body);
                Check.Equal(Client110BakalRaidModule.DungeonStateLocked, normN572[Client110BakalRaidModule.BakalFinalStrikeDungeonId]);

                // 2) 单队正殿狂暴：120s 宽限期内无空城狂暴 -> 130s (+10s 空城) 涨 +100
                clock.AdvanceSeconds(120);
                frames[pNormal.Session.Id].Clear();
                await coord.AdvanceInvaderWavesAsync(pNormal, 4, CancellationToken.None);
                var n570At120 = frames[pNormal.Session.Id].LastOrDefault(f => f.Class == 0 && f.Opcode == 570);
                Check.True(n570At120 is null || ParseSymbolsN570(n570At120.Body)[Client110BakalRaidModule.SymbolBakalAnger] == 0u,
                    "No empty palace anger during 120s normal grace period");

                clock.AdvanceSeconds(10);
                frames[pNormal.Session.Id].Clear();
                await coord.AdvanceInvaderWavesAsync(pNormal, 5, CancellationToken.None);
                uint angerAt130 = ParseSymbolsN570(frames[pNormal.Session.Id].Last(f => f.Class == 0 && f.Opcode == 570).Body)[Client110BakalRaidModule.SymbolBakalAnger];
                Check.Equal(100u, angerAt130);

                // 3) 进正殿 100003149 -> 推进 30s 有人狂暴 1/s (+30 => 130)
                await SendAsync(pNormal, 2061, BuildC2061(100003149), 6);
                await SendAsync(pNormal, 37, new byte[8], 7);
                clock.AdvanceSeconds(30);
                frames[pNormal.Session.Id].Clear();
                await coord.AdvanceInvaderWavesAsync(pNormal, 8, CancellationToken.None);
                uint angerAt160 = ParseSymbolsN570(frames[pNormal.Session.Id].Last(f => f.Class == 0 && f.Opcode == 570).Body)[Client110BakalRaidModule.SymbolBakalAnger];
                Check.Equal(130u, angerAt160);

                // 4) 15 / 30 / 45 / 60s 递增复活冷却校验（在正殿内连死 4 次）
                uint[] expectedWaits = [15u, 30u, 45u, 60u];
                for (int r = 0; r < expectedWaits.Length; r++)
                {
                    uint wait = expectedWaits[r];
                    await SendAsync(pNormal, 40, new PacketWriter(4).U16(200).U16(200).Bytes(), (ushort)(20 + r * 4));
                    clock.AdvanceSeconds(wait - 1);
                    frames[pNormal.Session.Id].Clear();
                    var earlyRevive = await SendAsync(pNormal, 41, new PacketWriter(2).U16(8101).Bytes(), (ushort)(21 + r * 4));
                    Check.Equal("Client110BakalReviveCooldown", earlyRevive.Outcome);
                    Check.True(frames[pNormal.Session.Id].Any(f => f.Class == 1 && f.Opcode == 41 && f.Body[0] == 0));

                    clock.AdvanceSeconds(1);
                    frames[pNormal.Session.Id].Clear();
                    var okRevive = await SendAsync(pNormal, 41, new PacketWriter(2).U16(8101).Bytes(), (ushort)(22 + r * 4));
                    Check.Equal("LocalRevivalRevived", okRevive.Outcome);
                }

                // 5) 推进至在正殿满 600s -> 超时无惩罚踢回主营地 Area 2，且 300s 普通再入场冷却拦截（299s 拒，300s 放行）
                // 当前已在正殿 30 + (15+30+45+60) = 180s，再推进 420s 恰好满 600s
                clock.AdvanceSeconds(420);
                frames[pNormal.Session.Id].Clear();
                await coord.AdvanceInvaderWavesAsync(pNormal, 40, CancellationToken.None);
                Check.Equal(LocalDungeonPhase.Idle, pNormal.Session.Snapshot.Get<LocalDungeonState>()!.Phase);
                Check.Equal((ushort)2, pNormal.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);

                clock.AdvanceSeconds(299);
                frames[pNormal.Session.Id].Clear();
                var retryBlocked = await SendAsync(pNormal, 2061, BuildC2061(100003149), 41);
                Check.Equal("Client110BakalDirectMoveRejected", retryBlocked.Outcome);
                Check.True(frames[pNormal.Session.Id].Any(f => f.Class == 1 && f.Opcode == 2061 && f.Body[0] == 0));

                clock.AdvanceSeconds(1);
                frames[pNormal.Session.Id].Clear();
                var retryAllowed = await SendAsync(pNormal, 2061, BuildC2061(100003149), 42);
                Check.Equal("Client110BakalDirectMoveAccepted", retryAllowed.Outcome);

                // 6) 困难模式：初始库存 [0,0,0,0,2]，正殿撤退后 480s 再入场冷却拦截（479s 拒，480s 放行）
                var pHard = await spawn(8102, "HardSolo", 8002u, 19002, 500_000);
                await SendAsync(pHard, 656, BuildC656(8, "AuthenticHard", hard: 1, modeRadio: 1), 50);
                await SendAsync(pHard, 661, BuildC661(0, 8102, 1), 51);
                frames[pHard.Session.Id].Clear();
                await SendAsync(pHard, 658, [], 52);
                var hardN2296 = frames[pHard.Session.Id].Single(f => f.Class == 0 && f.Opcode == 2296);
                Check.Bytes([0, 0, 0, 0, 2], hardN2296.Body.AsSpan(0, 5).ToArray());

                await SendAsync(pHard, 2061, BuildC2061(100003149), 53);
                await SendAsync(pHard, 2073, new PacketWriter(17).Raw(Make13ByteGarbage(0x66)).U32(2).Bytes(), 54);
                clock.AdvanceSeconds(479);
                var hardRetryBlocked = await SendAsync(pHard, 2061, BuildC2061(100003149), 55);
                Check.Equal("Client110BakalDirectMoveRejected", hardRetryBlocked.Outcome);
                clock.AdvanceSeconds(1);
                var hardRetryOk = await SendAsync(pHard, 2061, BuildC2061(100003149), 56);
                Check.Equal("Client110BakalDirectMoveAccepted", hardRetryOk.Outcome);
            }
            finally
            {
                foreach (var s in sessions) await s.DisposeAsync();
            }
        }

        // ---------------------------------------------------------------------
        // Part B: 100003149 解锁 100003165 -> 主动通关 100003165 结算 + [MINIMAL DUNGEON CLEAR COUNT]=2
        //         (2次达标有牌/Eligible=true/可出价分红；0/1次 FlagRaw=0/无牌/Eligible=false/出价被拒/不分红)
        //         + 100003165 180s 超时自动结算
        // ---------------------------------------------------------------------
        {
            var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 27, 17, 0, 0, TimeSpan.Zero));
            var opts = new Client110BakalRaidOptions(
                Clock: clock,
                ItemTemplates: templates,
                EnableInvaderWaveTimer: false,
                EnableAuctionTimer: false,
                EnableEmptyPalaceAnger: false,
                AuctionBidSeconds: 10,
                AuctionInitialGraceSeconds: 0);
            var (coord, routes, _, sessions, frames, spawn) = await CreateWorldAsync(clock, opts);
            try
            {
                async Task<RouteResult> SendAsync(RouteContext c, ushort op, byte[] body, ushort seq)
                    => await routes[op].HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []), c, CancellationToken.None);

                var r1 = await spawn(8201, "RedLead", 8101u, 19101, 500_000);
                var r2 = await spawn(8202, "RedMate", 8102u, 19102, 500_000);
                var y1 = await spawn(8203, "YelOne",  8103u, 19103, 500_000);
                var g1 = await spawn(8204, "GrnZero", 8104u, 19104, 500_000);

                await SendAsync(r1, 656, BuildC656(8, "LastBlowAndMinClear", hard: 0, modeRadio: 0), 1);
                foreach (var mate in new[] { r2, y1, g1 })
                {
                    ushort uid = mate.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id;
                    await SendAsync(mate, 10, new PacketWriter(15).U16(8201).U8(10).U32(55000).U32(1).U32(0).Bytes(), 2);
                    await SendAsync(r1, 11, new PacketWriter(7).U16(uid).U8(10).U32(0).Bytes(), 3);
                }
                await SendAsync(r1, 661, BuildC661(0, 8201, 1), 4);
                await SendAsync(r1, 661, BuildC661(0, 8202, 1), 5);
                await SendAsync(r1, 661, BuildC661(0, 8203, 2), 6);
                await SendAsync(r1, 661, BuildC661(0, 8204, 3), 7);
                await SendAsync(r1, 658, [], 8);

                // 红队(r1,r2) 通关斯万(100003153, +1次)；黄队(y1) 通关雾中楼阁(100003155, +1次)；绿队(g1) 0次
                Check.True(await coord.CommitDungeonClearAsync(r1, 100003153u, 9, CancellationToken.None));
                Check.True(await coord.CommitDungeonClearAsync(y1, 100003155u, 10, CancellationToken.None));

                // 红队击杀 100003149（r1,r2 累计 2次）-> 先解锁 100003165，绝不直接发 N588/N587/N2068
                foreach (var l in frames.Values) l.Clear();
                Check.True(await coord.CommitDungeonClearAsync(r1, 100003149u, 11, CancellationToken.None));
                Check.True(!frames[r1.Session.Id].Any(f => f.Class == 0 && f.Opcode is 588 or 587 or 2068),
                    "Killing 100003149 with EnableLastBlowTransition must unlock 100003165 instead of settling immediately");
                var statesAfter149 = ParseDungeonStatesN572(frames[r1.Session.Id].Single(f => f.Class == 0 && f.Opcode == 572).Body);
                Check.Equal(Client110BakalRaidModule.DungeonStateOpen, statesAfter149[Client110BakalRaidModule.BakalFinalStrikeDungeonId]);

                // 红队通关 100003165（最后一击）-> 正式结算 N588 + N587 + N2068 + N2069 + N2067
                foreach (var l in frames.Values) l.Clear();
                Check.True(await coord.CommitDungeonClearAsync(r1, 100003165u, 12, CancellationToken.None));
                Check.True(frames[r1.Session.Id].Any(f => f.Class == 0 && f.Opcode == 588));
                var cardFrames = frames[r1.Session.Id].Where(f => f.Class == 0 && f.Opcode == 587).ToArray();
                Check.Bytes([0, 3], cardFrames.Select(frame => frame.Body[0]).ToArray());
                var n587 = ParseRewardCardsN587(cardFrames[0].Body);
                var squad = ParseRewardCardsN587(cardFrames[1].Body);
                Check.True(n587.Keys.SequenceEqual(squad.Keys));
                foreach (ushort uid in new ushort[] { 8201, 8202 })
                {
                    Check.Equal((byte)1, squad[uid].FlagRaw);
                    Check.Equal((10336284u, (ushort)62), n587[uid].Cards[0]);
                    Check.Equal((10336285u, (ushort)10), n587[uid].Cards[1]);
                    Check.Equal((10336284u, (ushort)135), squad[uid].Cards[0]);
                    Check.Equal((10336285u, (ushort)21), squad[uid].Cards[1]);
                    Check.True(n587[uid].Cards.Contains((10337789u, (ushort)66)));
                    Check.True(!squad[uid].Cards.Any(item => item.ItemId == 10337789u));
                }
                foreach (ushort uid in new ushort[] { 8203, 8204 })
                {
                    Check.Equal((byte)0, squad[uid].FlagRaw);
                    Check.Equal((byte)0, squad[uid].CardCount);
                }
                var n2069 = ParseBiddingJoinN2069(frames[r1.Session.Id].Single(f => f.Class == 0 && f.Opcode == 2069).Body);

                // r1/r2 (>=2次): FlagRaw=1, Cards>0, Eligible=true
                Check.Equal((byte)1, n587[8201].FlagRaw);
                Check.True(n587[8201].CardCount > 0);
                Check.Equal((byte)1, n587[8202].FlagRaw);
                Check.True(n587[8202].CardCount > 0);
                Check.True(n2069[8201] && n2069[8202], "Members with >=2 dungeon clears must be Eligible=true");

                // y1 (1次) & g1 (0次): FlagRaw=0, Cards=0, Eligible=false
                Check.Equal((byte)0, n587[8203].FlagRaw);
                Check.Equal((byte)0, n587[8203].CardCount);
                Check.Equal((byte)0, n587[8204].FlagRaw);
                Check.Equal((byte)0, n587[8204].CardCount);
                Check.True(!n2069[8203] && !n2069[8204], "Members with 0 or 1 clear must be Eligible=false");

                // 未达标成员 y1(1次) 与 g1(0次) 出价必须被拒
                foreach (var ineligible in new[] { y1, g1 })
                {
                    frames[ineligible.Session.Id].Clear();
                    var bidReject = await SendAsync(ineligible, 1901, new PacketWriter(5).U8(0).U32(100_000).Bytes(), 13);
                    Check.Equal("Client110BakalBidRejected", bidReject.Outcome);
                    Check.True(frames[ineligible.Session.Id].Any(f => f.Class == 1 && f.Opcode == 1901 && f.Body[0] == 0));
                }

                // 达标成员 r1 出价 100,000 并推进 10s 结标 -> 仅另一位达标成员 r2 分得全部 100,000 分红，y1/g1 不分红
                await SendAsync(r1, 1901, new PacketWriter(5).U8(0).U32(100_000).Bytes(), 14);
                clock.AdvanceSeconds(10);
                Check.True(await coord.AdvanceAuctionTimerAsync(r1, 15, CancellationToken.None));
                Check.Equal(400_000L, r1.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
                Check.True(r2.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Any(m => m.Gold == 100_000u),
                    "Eligible non-buyer r2 must receive full 100,000 gold dividend");
                Check.True(!y1.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Any(m => m.Gold > 0),
                    "Ineligible 1-clear member y1 must NOT receive auction dividend");
                Check.True(!g1.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Any(m => m.Gold > 0),
                    "Ineligible 0-clear member g1 must NOT receive auction dividend");

                // 另开一局验证 100003165 180s 超时自动触发正式结算
                var t1 = await spawn(8205, "TimeoutLead", 8105u, 19105, 500_000);
                await SendAsync(t1, 656, BuildC656(8, "LastBlowTimeout", hard: 0, modeRadio: 0), 20);
                await SendAsync(t1, 661, BuildC661(0, 8205, 1), 21);
                await SendAsync(t1, 658, [], 22);
                Check.True(await coord.CommitDungeonClearAsync(t1, 100003153u, 23, CancellationToken.None));
                Check.True(await coord.CommitDungeonClearAsync(t1, 100003149u, 24, CancellationToken.None));

                clock.AdvanceSeconds(179);
                frames[t1.Session.Id].Clear();
                await coord.AdvanceInvaderWavesAsync(t1, 25, CancellationToken.None);
                Check.True(!frames[t1.Session.Id].Any(f => f.Class == 0 && f.Opcode == 588),
                    "Last blow 100003165 must not auto-settle at 179s");

                clock.AdvanceSeconds(1);
                frames[t1.Session.Id].Clear();
                await coord.AdvanceInvaderWavesAsync(t1, 26, CancellationToken.None);
                Check.True(frames[t1.Session.Id].Any(f => f.Class == 0 && f.Opcode == 588),
                    "Last blow 100003165 must auto-settle after 180s timeout");
                Check.True(frames[t1.Session.Id].Any(f => f.Class == 0 && f.Opcode == 587));
            }
            finally
            {
                foreach (var s in sessions) await s.DisposeAsync();
            }
        }

        // Native presentation must also run for last-blow completion and its timeout.
        foreach (bool timedOut in new[] { false, true })
        {
            var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 27, 17, 30, 0, TimeSpan.Zero));
            var opts = new Client110BakalRaidOptions(
                Clock: clock,
                ItemTemplates: templates,
                EnableInvaderWaveTimer: false,
                EnableAuctionTimer: false,
                EnableEmptyPalaceAnger: false,
                EventDrivenEndingEnabled: true);
            var (coord, routes, _, sessions, frames, spawn) = await CreateWorldAsync(clock, opts);
            try
            {
                var leader = await spawn(8206, "NativeEnding", 8106u, 19106, 500_000);
                async Task<RouteResult> SendAsync(ushort op, byte[] body, ushort seq)
                    => await routes[op].HandleAsync(
                        new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []),
                        leader, CancellationToken.None);

                await SendAsync(656, BuildC656(8, "NativeLastBlow", hard: 0, modeRadio: 0), 1);
                await SendAsync(661, BuildC661(0, 8206, 1), 2);
                await SendAsync(658, [], 3);
                var notices = frames[leader.Session.Id];
                notices.Clear();
                Check.True(await coord.CommitDungeonClearAsync(leader, 100003149u, 4, CancellationToken.None));
                Check.True(!notices.Any(f => f.Class == 0 && f.Opcode is 588 or 587 or 2067),
                    "Palace clear must unlock the last blow without starting the ending");

                notices.Clear();
                if (timedOut)
                {
                    clock.AdvanceSeconds(179);
                    await coord.AdvanceInvaderWavesAsync(leader, 5, CancellationToken.None);
                    Check.True(!notices.Any(f => f.Class == 0 && f.Opcode == 588));
                    clock.AdvanceSeconds(1);
                    await coord.AdvanceInvaderWavesAsync(leader, 6, CancellationToken.None);
                }
                else
                {
                    Check.True(await coord.CommitDungeonClearAsync(leader, 100003165u, 6, CancellationToken.None));
                }

                var result = notices.FindIndex(f => f.Class == 0 && f.Opcode == 588);
                var movie = notices.FindIndex(f => f.Class == 0 && f.Opcode == 574 && f.Body[0] == 3);
                Check.True(result >= 0 && movie > result, "Last blow must publish the native movie to a ready camp member");
                Check.True(!notices.Any(f => f.Class == 0 && f.Opcode is 587 or 2067),
                    "Cards and auction must wait for the native movie");
            }
            finally
            {
                foreach (var session in sessions) await session.DisposeAsync();
            }
        }

        // ---------------------------------------------------------------------
        // Part C: 首进门将图触发三龙苏醒（普通 0/900/1800s、困难立刻 3 龙全醒）+ 60s +50 狂暴
        // ---------------------------------------------------------------------
        {
            var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 27, 18, 0, 0, TimeSpan.Zero));
            var opts = new Client110BakalRaidOptions(
                Clock: clock,
                ItemTemplates: templates,
                EnableInvaderWaveTimer: false,
                EnableAuctionTimer: false,
                EnableEmptyPalaceAnger: false,
                EnableAngerAndTimeoutFailure: false);
            var (coord, routes, _, sessions, frames, spawn) = await CreateWorldAsync(clock, opts);
            try
            {
                async Task<RouteResult> SendAsync(RouteContext c, ushort op, byte[] body, ushort seq)
                    => await routes[op].HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []), c, CancellationToken.None);

                static int CountAwakened(Dictionary<uint, uint> syms)
                    => (syms.GetValueOrDefault(Client110BakalRaidModule.SymbolSparazziAwaken) != 0 ? 1 : 0)
                     + (syms.GetValueOrDefault(Client110BakalRaidModule.SymbolSkasaAwaken) != 0 ? 1 : 0)
                     + (syms.GetValueOrDefault(Client110BakalRaidModule.SymbolHismaAwaken) != 0 ? 1 : 0);

                // 普通模式：首进门将图 100003154 -> 立刻唤醒 1 条龙 -> +60s 狂暴 +50 -> +900s 唤醒第 2 条龙 -> +1800s 唤醒第 3 条龙
                var pn = await spawn(8301, "DragonNorm", 8201u, 19201, 500_000);
                await SendAsync(pn, 656, BuildC656(8, "DragonAwakenNorm", hard: 0, modeRadio: 0), 1);
                await SendAsync(pn, 661, BuildC661(0, 8301, 1), 2);
                await SendAsync(pn, 658, [], 3);

                frames[pn.Session.Id].Clear();
                await SendAsync(pn, 2061, BuildC2061(100003154), 4);
                var normalClientSyms = new Dictionary<uint, uint>();
                void MergeDelta(Dictionary<uint, uint> target, Dictionary<uint, uint> delta)
                {
                    foreach (var kv in delta) target[kv.Key] = kv.Value;
                }
                var symsT0 = ParseSymbolsN570(frames[pn.Session.Id].Last(f => f.Class == 0 && f.Opcode == 570).Body);
                MergeDelta(normalClientSyms, symsT0);
                Check.Equal(1, CountAwakened(normalClientSyms));

                clock.AdvanceSeconds(60);
                frames[pn.Session.Id].Clear();
                await coord.AdvanceInvaderWavesAsync(pn, 5, CancellationToken.None);
                var symsT60 = ParseSymbolsN570(frames[pn.Session.Id].Last(f => f.Class == 0 && f.Opcode == 570).Body);
                MergeDelta(normalClientSyms, symsT60);
                Check.Equal(50u, symsT60[Client110BakalRaidModule.SymbolBakalAnger]);
                Check.Equal(0, CountAwakened(symsT60)); // 怒气增量不重发已觉醒龙符号

                clock.AdvanceSeconds(840); // 合计 +900s
                frames[pn.Session.Id].Clear();
                await coord.AdvanceInvaderWavesAsync(pn, 6, CancellationToken.None);
                var symsT900 = ParseSymbolsN570(frames[pn.Session.Id].Last(f => f.Class == 0 && f.Opcode == 570).Body);
                MergeDelta(normalClientSyms, symsT900);
                Check.Equal(1, CountAwakened(symsT900)); // 仅下发新苏醒的第 2 条龙
                Check.Equal(2, CountAwakened(normalClientSyms));

                clock.AdvanceSeconds(900); // 合计 +1800s
                frames[pn.Session.Id].Clear();
                await coord.AdvanceInvaderWavesAsync(pn, 7, CancellationToken.None);
                var symsT1800 = ParseSymbolsN570(frames[pn.Session.Id].Last(f => f.Class == 0 && f.Opcode == 570).Body);
                MergeDelta(normalClientSyms, symsT1800);
                Check.Equal(1, CountAwakened(symsT1800)); // 仅下发新苏醒的第 3 条龙
                Check.Equal(3, CountAwakened(normalClientSyms));

                // 困难模式：首进门将图 100003154 -> 立刻 3 龙全醒 -> +60s 狂暴 +150 (3 * 50)
                var ph = await spawn(8302, "DragonHard", 8202u, 19202, 500_000);
                await SendAsync(ph, 656, BuildC656(8, "DragonAwakenHard", hard: 1, modeRadio: 1), 10);
                await SendAsync(ph, 661, BuildC661(0, 8302, 1), 11);
                await SendAsync(ph, 658, [], 12);

                frames[ph.Session.Id].Clear();
                await SendAsync(ph, 2061, BuildC2061(100003154), 13);
                var hardSymsT0 = ParseSymbolsN570(frames[ph.Session.Id].Last(f => f.Class == 0 && f.Opcode == 570).Body);
                Check.Equal(3, CountAwakened(hardSymsT0));

                clock.AdvanceSeconds(60);
                frames[ph.Session.Id].Clear();
                await coord.AdvanceInvaderWavesAsync(ph, 14, CancellationToken.None);
                var hardSymsT60 = ParseSymbolsN570(frames[ph.Session.Id].Last(f => f.Class == 0 && f.Opcode == 570).Body);
                Check.Equal(150u, hardSymsT60[Client110BakalRaidModule.SymbolBakalAnger]);
            }
            finally
            {
                foreach (var s in sessions) await s.DisposeAsync();
            }
        }
    }

    // -------------------------------------------------------------------------
    // 回归 17：巴卡尔多人过门契约（N29 recipientSlot 0..3 + C2072/C37 双向 N3）与
    //          攻城怪走廊房间动态刷出（N29 team=100 实体）、击杀拦截清除及防割裂推进锁
    // -------------------------------------------------------------------------
    private static async Task BakalMultiPartyGateRecipientSlotBidirectionalN3AndInvaderRoomSpawnLock()
    {
        static List<(uint SpawnIndex, ushort ActorKey, uint Code, byte Level, byte Category, uint Team)> ParseN29Spawns(byte[] body, out byte recipientSlot)
        {
            Check.True(body.Length >= 34, "N29 body too short");
            recipientSlot = body[^1];
            var result = new List<(uint, ushort, uint, byte, byte, uint)>();
            byte createRoom = body[31];
            if (createRoom == 0)
                return result;
            byte count = body[36];
            int pos = 37;
            for (int i = 0; i < count; i++)
            {
                uint spawnIdx = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(pos + 2, 4));
                ushort actorKey = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(pos + 6, 2));
                uint code = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(pos + 8, 4));
                byte level = body[pos + 12];
                byte category = body[pos + 13];
                uint team = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(pos + 17, 4));
                result.Add((spawnIdx, actorKey, code, level, category, team));
                pos += 22;
            }
            return result;
        }

        static List<ushort> ParseN3ActorIds(IEnumerable<WirePacket> packets)
            => packets
                .Where(f => f.Class == 0 && f.Opcode == 3 && f.Body.Length >= 4)
                .Select(f => BinaryPrimitives.ReadUInt16LittleEndian(f.Body.AsSpan(1, 2)))
                .ToList();

        static List<(uint MonsterType, uint Location, uint ObjectState)> ParseMonsterInfosN2294(byte[] body)
        {
            var list = new List<(uint, uint, uint)>();
            if (body.Length < 1) return list;
            byte count = body[0];
            int pos = 1;
            for (int i = 0; i < count && pos + Client110BakalRaidPackets.MonsterInfoRecordBytes <= body.Length; i++)
            {
                uint monType = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(pos, 4));
                uint loc = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(pos + 4, 4));
                uint state = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(pos + 8, 4));
                list.Add((monType, loc, state));
                pos += Client110BakalRaidPackets.MonsterInfoRecordBytes;
            }
            return list;
        }

        static byte[] BuildC661(uint action, uint uid, uint val) => new PacketWriter(12).U32(action).U32(uid).U32(val).Bytes();
        static byte[] BuildC2061(int dungeonId, int startX = 0, int startY = 0)
            => new PacketWriter(45).Raw(Make13ByteGarbage(0x71)).I32(dungeonId).U32(0).I32(startX).I32(startY).I32(0).I32(0).I32(0).I32(0).Bytes();
        static byte[] BuildC45(byte x, byte y)
        {
            byte[] buf = new byte[118];
            buf[0] = x;
            buf[1] = y;
            return buf;
        }
        static byte[] BuildC39(ushort actorKey, ushort ownerUid)
        {
            byte[] buf = new byte[74];
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0, 2), actorKey);
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), ownerUid);
            return buf;
        }

        // 构造爆龙王御道 100003160 四格走廊：(0,0)->slot22(100007497) <-> (1,0)->slot21(100007498) <-> (2,0)->slot20(100007499) <-> (3,0)->slot19(100007500)
        var r22 = new LocalDungeonRoom(0, 0, 100007497u, [new LocalDungeonMonster(109014451u, 140, Type: 0, BlocksRoom: true)], Gates: 1);
        var r21 = new LocalDungeonRoom(1, 0, 100007498u, [new LocalDungeonMonster(109014451u, 140, Type: 0, BlocksRoom: true)], Gates: 5);
        var r20 = new LocalDungeonRoom(2, 0, 100007499u, [new LocalDungeonMonster(109014451u, 140, Type: 0, BlocksRoom: true)], Gates: 5);
        var r19 = new LocalDungeonRoom(3, 0, 100007500u, [new LocalDungeonMonster(109014451u, 140, Type: 0, BlocksRoom: true)], Gates: 4);
        var kingsRoad = new LocalDungeonDefinition(100003160u, 1, 0, 3, 0, r22)
        {
            Rooms = [r22, r21, r20, r19],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };
        var gatekeeperRoom = new LocalDungeonRoom(0, 1, 100007480u, [new LocalDungeonMonster(109014472u, 140, Type: 3, BlocksRoom: true)], Gates: 0);
        var gatekeeper = new LocalDungeonDefinition(100003157u, 1, 0, 0, 1, gatekeeperRoom)
        {
            Rooms = [gatekeeperRoom],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };
        var finalStrikeRoom = new LocalDungeonRoom(0, 0, 100007520u, [new LocalDungeonMonster(109015394u, 140, Type: 3, BlocksRoom: true)], Gates: 0);
        var finalStrike = new LocalDungeonDefinition(100003165u, 1, 0, 0, 0, finalStrikeRoom)
        {
            Rooms = [finalStrikeRoom],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };
        var dungeons = new MultiBakalDungeonCatalog([kingsRoad, gatekeeper, finalStrike]);

        var templates = new BakalRewardTemplates();
        var towns = new BakalCampTownRoutes();
        var quests = new EmptyQuestCatalog();
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261128, 10000, 8000);
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], progression, LocalQuestState.Empty, Initialized: true);

        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero));
        var opts = new Client110BakalRaidOptions(
            Clock: clock,
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            EnableEmptyPalaceAnger: false,
            EnableAngerAndTimeoutFailure: false);
        var coord = new Client110BakalRaidModule.Client110BakalRaidCoordinator(opts);
        var entryMod = new LocalEntryModule(new InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);
        var routes = Client110DungeonModule.Routes(entryMod.Routes(), quests);
        routes = Client110BakalRaidModule.Routes(routes, opts, coord);
        var routeMap = routes
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        var allContexts = new List<RouteContext>();
        var sessions = new List<GameSession>();
        var frames = new Dictionary<Guid, List<WirePacket>>();

        async Task<RouteContext> SpawnAsync(ushort uid, string name, uint peerKey, ushort port)
        {
            var store = new InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, chain);
            chain = new LocalMailboxPresentationExecutor(chain);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChainExecutor(chain);

            var session = new GameSession(65, chain);
            sessions.Add(session);
            var list = new List<WirePacket>();
            frames[session.Id] = list;

            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 1, 500, 220, 0, 0, SampleHash) { Gameplay = profile };
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 20 };
            var account = new LocalAccountSnapshot($"cloud:{uid}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 1, 500, 220, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false
            };
            var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch,
                new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, port, 1, 1400), 1);
            store.Seed(account, assets);
            await session.SubmitAsync(new SeedStateCommand(account, assets, chan, peerState));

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

        async Task<RouteResult> SendAsync(RouteContext c, ushort op, byte[] body, ushort seq)
            => await routeMap[op].HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []), c, CancellationToken.None);

        try
        {
            var leader = await SpawnAsync(9101, "RedLead", 9001u, 19301);
            var mate = await SpawnAsync(9102, "RedMate", 9002u, 19302);

            await SendAsync(leader, 656, BuildC656(8, "GateAndInvader", hard: 0, modeRadio: 0), 1);
            await SendAsync(mate, 10, new PacketWriter(15).U16(9101).U8(10).U32(55000).U32(1).U32(0).Bytes(), 2);
            await SendAsync(leader, 11, new PacketWriter(7).U16(9102).U8(10).U32(0).Bytes(), 3);
            await SendAsync(leader, 661, BuildC661(0, 9101, 1), 4);
            await SendAsync(leader, 661, BuildC661(0, 9102, 1), 5);
            await SendAsync(leader, 658, [], 6);

            // 1) 2 人进入爆龙王御道 100003160@(0,0) [slot 22]：验证双端 N27 为 [0,0]（营地首进）且 N29 recipientSlot 为 0 / 1（绝非 0xFF）
            frames[leader.Session.Id].Clear();
            frames[mate.Session.Id].Clear();
            var enterRes = await SendAsync(leader, 2061, BuildC2061(100003160, 0, 0), 7);
            Check.Equal("Client110BakalDirectMoveAccepted", enterRes.Outcome);

            var leadEnterN27 = frames[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 27).Body;
            var mateEnterN27 = frames[mate.Session.Id].Single(f => f.Class == 0 && f.Opcode == 27).Body;
            Check.Equal((byte)0, leadEnterN27[0]);
            Check.Equal((byte)0, leadEnterN27[1]);
            Check.Equal((byte)0, mateEnterN27[0]);
            Check.Equal((byte)0, mateEnterN27[1]);

            var leadEnterN29 = frames[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 29);
            var mateEnterN29 = frames[mate.Session.Id].Single(f => f.Class == 0 && f.Opcode == 29);
            var leadEnterSpawns = ParseN29Spawns(leadEnterN29.Body, out byte leadEnterSlot);
            ParseN29Spawns(mateEnterN29.Body, out byte mateEnterSlot);
            Check.Equal((byte)0xFF, leadEnterSlot);
            Check.Equal((byte)0xFF, mateEnterSlot);
            int mateN29Idx = frames[mate.Session.Id].FindIndex(f => f.Class == 0 && f.Opcode == 29);
            var matePostN29N3 = ParseN3ActorIds(frames[mate.Session.Id].Skip(mateN29Idx + 1));
            Check.True(matePostN29N3.Contains(9101) && matePostN29N3.Contains(9102),
                "Follower C2061 entry must append post-N29 full-party N3 State frames");

            // 2) 队长发 C2072 -> 队员必须收到队长的 N3(9101) 与 N2293；队员发 C37 -> 队长必须收到队员的 N3(9102) 且队员自身收到 N3(9101)
            frames[leader.Session.Id].Clear();
            frames[mate.Session.Id].Clear();
            await SendAsync(leader, 2072, [], 8);
            Check.True(ParseN3ActorIds(frames[mate.Session.Id]).Contains(9101),
                "Leader C2072 must broadcast leader N3 State to party follower");
            Check.True(frames[mate.Session.Id].Any(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.PartyInfoNoticeOpcode),
                "Leader C2072 must mirror N2293 party info to in-dungeon party followers");
            Check.True(ParseN3ActorIds(frames[leader.Session.Id]).Contains(9102),
                "Leader C2072 must project follower N3 State to leader");

            frames[leader.Session.Id].Clear();
            frames[mate.Session.Id].Clear();
            await SendAsync(mate, 37, new byte[8], 9);
            Check.True(ParseN3ActorIds(frames[leader.Session.Id]).Contains(9102),
                "Follower C37 must broadcast follower N3 State to party leader");
            Check.True(ParseN3ActorIds(frames[mate.Session.Id]).Contains(9101),
                "Follower C37 must project leader N3 State to follower");

            // 3) 推进攻城怪：5s 刷在 slot 19 -> +60s 进 slot 20 -> +60s 进 slot 21 -> 再 +60s 时因 slot 22 有红队驻守，必须冻结在 slot 21 绝不空降进 slot 22
            clock.AdvanceSeconds(5);
            await coord.AdvanceInvaderWavesAsync(leader, 10, CancellationToken.None);
            clock.AdvanceSeconds(60);
            await coord.AdvanceInvaderWavesAsync(leader, 11, CancellationToken.None);
            clock.AdvanceSeconds(60);
            await coord.AdvanceInvaderWavesAsync(leader, 12, CancellationToken.None);

            frames[leader.Session.Id].Clear();
            clock.AdvanceSeconds(60);
            await coord.AdvanceInvaderWavesAsync(leader, 13, CancellationToken.None);
            var blockedN2294 = frames[leader.Session.Id].Where(f => f.Class == 0 && f.Opcode == 2294).ToList();
            Check.True(!blockedN2294.Any(f => ParseMonsterInfosN2294(f.Body).Any(m => m.Location == 22u && m.ObjectState == 0u)),
                "Invader must NOT advance into slot 22 while an active party is already inside slot 22");

            // 4) 队员击杀 (0,0) 怪物发 C39 -> 验证队长立即收到服务端镜像广播的 9B N38（对齐 100 团本 Shared.cs:386），
            //    随后队长发 C45 过门进入 (1,0) [slot 21 攻城怪所在格]：
            //    验证双端 N29 尾字节为 0/1，且双端房间内都动态刷出攻城怪实体（109014479, lv140, type=3, spawnIdx=10000, team=100）且 ActorKey 一致
            frames[leader.Session.Id].Clear();
            frames[mate.Session.Id].Clear();
            await SendAsync(mate, 39, BuildC39(leadEnterSpawns[0].ActorKey, 9102), 14);
            var mirroredLeaderN38 = frames[leader.Session.Id].SingleOrDefault(f => f.Class == 0 && f.Opcode == 38);
            Check.True(mirroredLeaderN38 is not null && mirroredLeaderN38.Body.Length == 9,
                "Follower C39 monster death must broadcast 9B N38 confirmation to in-room party peers");
            Check.Equal(leadEnterSpawns[0].ActorKey, BinaryPrimitives.ReadUInt16LittleEndian(mirroredLeaderN38!.Body.AsSpan(0, 2)));
            frames[leader.Session.Id].Clear();
            frames[mate.Session.Id].Clear();
            var moveRes = await SendAsync(leader, 45, BuildC45(1, 0), 15);
            Check.Equal("LocalDungeonRoomStarted", moveRes.Outcome);

            var leadMoveN29 = frames[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 29);
            var mateMoveN29 = frames[mate.Session.Id].Single(f => f.Class == 0 && f.Opcode == 29);
            var leadMoveSpawns = ParseN29Spawns(leadMoveN29.Body, out byte leadMoveSlot);
            var mateMoveSpawns = ParseN29Spawns(mateMoveN29.Body, out byte mateMoveSlot);
            Check.Equal((byte)0, leadMoveSlot);
            Check.Equal((byte)1, mateMoveSlot);

            var leadInvader = leadMoveSpawns.Single(s => s.Code is 109014471u or 109014479u);
            var mateInvader = mateMoveSpawns.Single(s => s.Code is 109014471u or 109014479u);
            Check.Equal(10000u, leadInvader.SpawnIndex);
            Check.Equal((byte)140, leadInvader.Level);
            Check.Equal((byte)3, leadInvader.Category);
            Check.Equal(100u, leadInvader.Team);
            Check.Equal(leadInvader.ActorKey, mateInvader.ActorKey);
            Check.Equal(leadInvader.Code, mateInvader.Code);

            // 5) 双方正在 slot 21 与攻城怪交战时，推进 60s 攻城怪必须冻结在 slot 21 不脱离也不移动
            await SendAsync(leader, 37, new byte[8], 16);
            await SendAsync(mate, 37, new byte[8], 17);
            frames[leader.Session.Id].Clear();
            clock.AdvanceSeconds(60);
            await coord.AdvanceInvaderWavesAsync(leader, 18, CancellationToken.None);
            Check.True(!frames[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode == 2294
                && ParseMonsterInfosN2294(f.Body).Any(m => m.Location == 21u && m.ObjectState == 3u)),
                "Invader engaged in combat at slot 21 must remain frozen in place");

            // 6) 击杀攻城怪实体 -> 立刻触发大地图拦截清除（N2294 slot21 ObjectState=3），且严禁发 N2298(21, 12) 避免大地图越界崩溃
            frames[leader.Session.Id].Clear();
            var killInvaderRes = await SendAsync(leader, 39, BuildC39(leadInvader.ActorKey, 9101), 19);
            Check.Equal("LocalDungeonCombatAccepted", killInvaderRes.Outcome);
            Check.True(frames[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode == 2294
                && ParseMonsterInfosN2294(f.Body).Any(m => m.Location == 21u && m.ObjectState == 3u)),
                "Killing injected invader entity must immediately clear slot 21 on Bakal Ins map");
            Check.True(!frames[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode == 2298),
                "Intercepting invader at non-camp-adjacent slot 21 must NOT emit N2298(mode=2)");

            // 7) 小队撤回营地后，等待新一波攻城怪刷新并推进到 slot 22 (0,0)，再 C2061 直接进入 100003160@(0,0) -> 验证首房 N29 即刻注入攻城怪实体
            await SendAsync(leader, 2073, new PacketWriter(17).Raw(Make13ByteGarbage(0x72)).U32(2).Bytes(), 20);
            clock.AdvanceSeconds(390);
            await coord.AdvanceInvaderWavesAsync(leader, 21, CancellationToken.None); // spawn at slot 19
            clock.AdvanceSeconds(60);
            await coord.AdvanceInvaderWavesAsync(leader, 22, CancellationToken.None); // slot 20
            clock.AdvanceSeconds(60);
            await coord.AdvanceInvaderWavesAsync(leader, 23, CancellationToken.None); // slot 21
            clock.AdvanceSeconds(60);
            await coord.AdvanceInvaderWavesAsync(leader, 24, CancellationToken.None); // slot 22

            frames[leader.Session.Id].Clear();
            frames[mate.Session.Id].Clear();
            var reenterRes = await SendAsync(leader, 2061, BuildC2061(100003160, 0, 0), 25);
            Check.Equal("Client110BakalDirectMoveAccepted", reenterRes.Outcome);
            var reenterLeadN27 = frames[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 27).Body;
            var reenterMateN27 = frames[mate.Session.Id].Single(f => f.Class == 0 && f.Opcode == 27).Body;
            Check.Equal((byte)0, reenterLeadN27[0]);
            Check.Equal((byte)0, reenterLeadN27[1]);
            Check.Equal((byte)0, reenterMateN27[0]);
            Check.Equal((byte)0, reenterMateN27[1]);
            var reenterLeadSpawns = ParseN29Spawns(frames[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 29).Body, out byte reLeadSlot);
            var reenterMateSpawns = ParseN29Spawns(frames[mate.Session.Id].Single(f => f.Class == 0 && f.Opcode == 29).Body, out byte reMateSlot);
            Check.Equal((byte)0xFF, reLeadSlot);
            Check.Equal((byte)0xFF, reMateSlot);
            var entryInvaderLead = reenterLeadSpawns.Single(s => s.Code is 109014471u or 109014479u);
            var entryInvaderMate = reenterMateSpawns.Single(s => s.Code is 109014471u or 109014479u);
            Check.Equal(10000u, entryInvaderLead.SpawnIndex);
            Check.Equal(100u, entryInvaderLead.Team);
            Check.Equal(entryInvaderLead.ActorKey, entryInvaderMate.ActorKey);

            // 8) 副本内跨格 C2061 从走廊 100003160 直接进入门将 100003157：双端 N27[0..1] 必须为 [0x01, 0x3F]（保留 Buff/召唤物/HP·MP/技能CD/次数/死亡态）；
            //    跨格切入最后一击 100003165（PVF 未配置 [direct move keep state]）：双端 N27[0..1] 必须为 [0x00, 0x00]
            frames[leader.Session.Id].Clear();
            frames[mate.Session.Id].Clear();
            var crossGateRes = await SendAsync(leader, 2061, BuildC2061(100003157, 0, 1), 26);
            Check.Equal("Client110BakalDirectMoveAccepted", crossGateRes.Outcome);
            var crossLeadN27 = frames[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 27).Body;
            var crossMateN27 = frames[mate.Session.Id].Single(f => f.Class == 0 && f.Opcode == 27).Body;
            Check.Equal((byte)1, crossLeadN27[0]);
            Check.Equal(Client110DungeonPackets.DirectMoveKeepAllStateMask, crossLeadN27[1]);
            Check.Equal((byte)1, crossMateN27[0]);
            Check.Equal(Client110DungeonPackets.DirectMoveKeepAllStateMask, crossMateN27[1]);

            frames[leader.Session.Id].Clear();
            frames[mate.Session.Id].Clear();
            var finalStrikeRes = await SendAsync(leader, 2061, BuildC2061(100003165, 0, 0), 27);
            Check.Equal("Client110BakalDirectMoveAccepted", finalStrikeRes.Outcome);
            var finalLeadN27 = frames[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 27).Body;
            var finalMateN27 = frames[mate.Session.Id].Single(f => f.Class == 0 && f.Opcode == 27).Body;
            Check.Equal((byte)0, finalLeadN27[0]);
            Check.Equal((byte)0, finalLeadN27[1]);
            Check.Equal((byte)0, finalMateN27[0]);
            Check.Equal((byte)0, finalMateN27[1]);
        }
        finally
        {
            foreach (var s in sessions) await s.DisposeAsync();
        }
    }

    // -------------------------------------------------------------------------
    // 回归 18：1人小队 N26+slot0、清图后 C45 双保险、正殿1->2阶段(109014483)、
    //          困难三龙对策武器(240/241/242)、N583 倒计时、C2068->N2308 1296B 战报与过期 Buff 清理
    // -------------------------------------------------------------------------
    private static async Task BakalPhase2N583N2308CounterWeaponsSoloSlotAndBuffPurge()
    {
        static Dictionary<uint, uint> ParseSymbolsN570(byte[] body)
        {
            var dict = new Dictionary<uint, uint>();
            if (body.Length < 1) return dict;
            byte cnt = body[0];
            for (int i = 0; i < cnt && 1 + (i + 1) * 8 <= body.Length; i++)
            {
                uint k = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1 + i * 8, 4));
                uint v = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(5 + i * 8, 4));
                dict[k] = v;
            }
            return dict;
        }

        static byte[] BuildC2061(int dungeonId, int sx = 0, int sy = 0)
            => new PacketWriter(45).Raw(Make13ByteGarbage(0x41)).I32(dungeonId).U32(0).I32(sx).I32(sy).I32(0).I32(0).I32(0).I32(0).Bytes();
        static byte[] BuildC2070(uint loc, uint hp)
            => new PacketWriter(23).Raw(Make13ByteGarbage(0x42)).U8(1).U32(loc).U32(hp).U8(4).Bytes();
        static byte[] BuildC2068(ulong stat0, ulong stat11)
        {
            var w = new PacketWriter(121).Raw(Make13ByteGarbage(0x43)).I32(-1).U32(100003149u).U32(1u);
            for (int i = 0; i < 12; i++)
                w.U64(i == 0 ? stat0 : i == 11 ? stat11 : (ulong)(i + 1));
            return w.Bytes();
        }
        static byte[] BuildC45(byte x, byte y)
        {
            var b = new byte[118];
            b[0] = x;
            b[1] = y;
            return b;
        }
        static byte[] BuildC39(ushort actorKey, ushort ownerUid)
        {
            var b = new byte[Client110DungeonPackets.MonsterKillBaseBytes];
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0, 4), actorKey);
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(4, 2), ownerUid);
            return b;
        }
        static byte[] BuildC117(ushort actorKey, ushort ownerUid)
        {
            var b = new byte[39];
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(0, 2), ownerUid);
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(2, 2), actorKey);
            return b;
        }

        // 正殿含原生一、二阶段王座，其他副本使用两房夹具。
        LocalDungeonDefinition MakeTwoRoom(uint id, uint bossCode)
        {
            var r0 = new LocalDungeonRoom(0, 0, id + 1000u, [], Gates: 1);
            var r1 = new LocalDungeonRoom(1, 0, id + 2000u, [new LocalDungeonMonster(bossCode, 140, Type: 3, BlocksRoom: true) { NativeSpawnIndex = 10000u }], Gates: 4);
            if (id == Client110BakalRaidModule.BakalPalaceDungeonId)
            {
                r0 = r1 with { Y = 1, MapId = 100007434u };
                r1 = new LocalDungeonRoom(1, 5, 100007763u,
                    [new LocalDungeonMonster(Client110BakalRaidModule.BakalPalacePhase2MonsterCode, 140, Type: 3, BlocksRoom: true) { NativeSpawnIndex = 10000u }], Gates: 0);
            }
            return new LocalDungeonDefinition(id, 1, 0, r1.X, r1.Y, r0)
            {
                Rooms = [r0, r1],
                BasisLevel = 140,
                ResourceHash = SampleHash,
                SelectableDifficulties = [0, 1, 2, 3, 4],
                EntryFatigueCost = 0,
                RoomFatigueCost = 0,
                DisableDrops = true,
                DisableClearReward = true,
                DisableExperience = true,
                UsesOrdinaryRewards = false,
                UsesOrdinaryMonsterDrops = false,
                ExperienceMultiplier = 0
            };
        }

        var dungeons = new MultiBakalDungeonCatalog([
            MakeTwoRoom(100003149u, Client110BakalRaidModule.BakalPalacePhase1MonsterCode),
            MakeTwoRoom(100003151u, 109014470u),
            MakeTwoRoom(100003153u, 109014474u),
            MakeTwoRoom(100003165u, 109015394u)
        ]);

        var templates = new BakalRewardTemplates();
        var towns = new BakalCampTownRoutes();
        var quests = new EmptyQuestCatalog();
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261128, 10000, 8000);
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], progression, LocalQuestState.Empty, Initialized: true);

        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        var opts = new Client110BakalRaidOptions(
            Clock: clock,
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            EnableEmptyPalaceAnger: true,
            EnableAngerAndTimeoutFailure: false,
            EnforceDragonHpLock: false,
            MiniBossRespawnSeconds: 300,
            HardPalaceRetryCooldownSeconds: 480);
        var coord = new Client110BakalRaidModule.Client110BakalRaidCoordinator(opts);
        var entryMod = new LocalEntryModule(new InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);
        var routes = Client110DungeonModule.Routes(entryMod.Routes(), quests);
        routes = Client110BakalRaidModule.Routes(routes, opts, coord);
        var routeMap = routes
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        var store = new InMemoryBakalMailStore();
        ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
        chain = new LocalAssetsExecutor(store, chain, templates);
        chain = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, chain);
        chain = new LocalMailboxPresentationExecutor(chain);
        chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
        chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
        chain = new LocalRevivalExecutor(store, chain);
        chain = new LocalDungeonSettlementExecutor(store, store, chain);
        chain = new SeedChainExecutor(chain);

        await using var session = new GameSession(64, chain);
        var ch = new LocalCharacter(7101, 0, "困难单刷团长", 0, 110, 1700000000, 1, stats, 152, 2, 500, 240, 0, 0, SampleHash) { Gameplay = profile };
        var acc = new LocalAccountSnapshot("cloud:7101", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
        var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 100_000, Coin = 20 };
        var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 2, 500, 240, 0))
        {
            SpecialChannelId = Client110BakalRaidPackets.ChannelId,
            PendingPlacement = false,
            RelaxedClient110Admission = true
        };
        var peerState = new LocalPartyPeerState(acc.OwnerGuid, acc.Epoch,
            new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, 19401, 1, 1400), 1);
        store.Seed(acc, assets);
        await session.SubmitAsync(new SeedStateCommand(acc, assets, chan, peerState));

        var sent = new List<WirePacket>();
        var ctx = new RouteContext(
            session,
            (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        {
            AuthenticatedAccount = acc.Account,
            ChannelId = Client110BakalRaidPackets.ChannelId,
            Client110Bridge = true,
            NativePeerKey = 9001u,
            OnlinePeers = () => [],
            FindOnlinePeer = _ => null,
            TrySendBatch = (batch, guard) =>
            {
                if (!guard()) return false;
                foreach (var b in batch) sent.Add(PacketCodec.Decode(b, TransportKind.Game, PacketDirection.ServerToClient));
                return true;
            }
        };

        async Task<RouteResult> SendAsync(ushort op, byte[] body, ushort seq)
        {
            var pkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []);
            return await routeMap[op].HandleAsync(pkt, ctx, CancellationToken.None);
        }

        static ushort ReadFirstN29ActorKey(IEnumerable<WirePacket> packets)
        {
            var body = packets.Last(f => f.Class == 0 && f.Opcode == 29).Body;
            Check.True(body.Length >= 37 + 22 && body[36] >= 1, "Boss room N29 must spawn at least one actor");
            return BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(37 + 6, 2));
        }

        // 1. 创建困难巴卡尔团并开团 -> 必发 N2309(0) + N583(空房狂暴倒计时 key=27, slot=24)
        byte[] c656Hard = BuildC656(8, "HardBakal", hard: 1, modeRadio: 1);
        await SendAsync(656, c656Hard, 1);
        await SendAsync(661, new PacketWriter(12).U32(0).U32(7101).U32(1).Bytes(), 2);
        sent.Clear();
        await SendAsync(658, [], 3);
        Check.True(sent.Any(f => f.Class == 0 && f.Opcode == 2309 && f.Body is [0]), "Start must emit N2309(0)");
        Check.True(sent.Any(f => f.Class == 0 && f.Opcode == 583 && f.Body.Length == 13 && (sbyte)f.Body[0] == Client110BakalRaidModule.TimerKeyEmptyPalaceAnger),
            "Start must emit N583 empty-palace anger timer");

        // 2. 1人小队进巴卡尔正殿 100003149 -> 必发 N26(Host=0) 且首房 N29 尾字节为 0xFF（首房全队注册）
        sent.Clear();
        await SendAsync(2061, BuildC2061(100003149), 4);
        Check.True(sent.Any(f => f.Class == 0 && f.Opcode == 26 && f.Body is [0]), "Solo party in Bakal must receive N26(Host=0)");
        var palaceN29 = sent.Single(f => f.Class == 0 && f.Opcode == 29).Body;
        Check.Equal((byte)0xFF, palaceN29[^1]);

        // 3. C2070 只同步残血，C2069 迁入 (1,5) 后等 C37 就绪再发布二阶段过场标记 N570(Symbol 230=1)。
        sent.Clear();
        await SendAsync(2070, BuildC2070(24u, 4400u), 5);
        var hpSymbols = ParseSymbolsN570(sent.Single(f => f.Class == 0 && f.Opcode == 570).Body);
        Check.Equal(4400u, hpSymbols[Client110BakalRaidModule.SymbolBakalHp]);
        Check.True(hpSymbols.GetValueOrDefault(Client110BakalRaidModule.SymbolBakalPhase) == 0u, "C2070 must keep phase one until C2069");
        Check.True(!sent.Any(f => f.Class == 0 && f.Opcode == LocalServerNoticePackets.Opcode), "C2070 must not announce phase two");
        await SendAsync(37, new byte[8], 5);
        sent.Clear();
        byte[] phase2Move = new PacketWriter(39)
            .Raw(Make13ByteGarbage(0x69)).U32(1).U32(5)
            .U8(1).U32(0xFF000000u).U8(0xFF)
            .U16(380).U16(450).U16(0xFFFF).U16(50).U16(50).U16(0).Bytes();
        var moved = await SendAsync(2069, phase2Move, 5);
        Check.Equal("Client110BakalAfterMoveMap", moved.Outcome);
        Check.True(!sent.Any(f => f.Class == 0 && f.Opcode == 570), "C2069(1,5) must defer N570(Symbol 230=1) until C37 loaded");
        sent.Clear();
        await SendAsync(37, new byte[8], 6);
        Check.Equal(1u, ParseSymbolsN570(sent.Single(f => f.Class == 0 && f.Opcode == 570).Body)[Client110BakalRaidModule.SymbolBakalPhase]);
        Check.True(!sent.Any(f => f.Class == 0 && f.Opcode == LocalServerNoticePackets.Opcode), "Phase-two transition must not emit modal server notice popup");
        await SendAsync(2073, new PacketWriter(17).Raw(Make13ByteGarbage(0x44)).U32(2u).Bytes(), 7);
        clock.AdvanceSeconds(15);

        // 先用龙女100003153测 N583 重生计时与清图后 C45 放行
        sent.Clear();
        await SendAsync(2061, BuildC2061(100003153), 7);
        await SendAsync(37, new byte[8], 8);
        sent.Clear();
        await SendAsync(45, BuildC45(1, 0), 9); // 进 Boss 房
        ushort ladyBossKey = ReadFirstN29ActorKey(sent);
        await SendAsync(37, new byte[8], 10);
        sent.Clear();
        await SendAsync(39, BuildC39(ladyBossKey, 7101), 11);
        Check.True(session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared, "Killing dragon lady boss must mark DungeonCleared");
        Check.True(sent.Any(f => f.Class == 0 && f.Opcode == 583 && (sbyte)f.Body[0] == Client110BakalRaidModule.TimerKeySwanRespawn),
            "Clearing dragon lady must emit N583 respawn timer");

        // 清图后（DungeonCleared == true 且尚未 C117 进结算）在巴卡尔副本内走回 (0,0) 不应被 LocalDungeon.cs:1230 拦截
        var backtrackAfterClear = await SendAsync(45, BuildC45(0, 0), 12);
        Check.True(backtrackAfterClear.Outcome != "LocalDungeonRejected",
            $"Cleared Bakal dungeon must allow C45 gate movement (detail={backtrackAfterClear.Detail})");
        await SendAsync(117, BuildC117(ladyBossKey, 7101), 13);

        // 4. 困难模式击杀邪龙 100003151 -> N570 置位 SymbolSparazziCounterWeapon(240)=1 且 N583 清零苏醒计时
        await SendAsync(2061, BuildC2061(100003151), 14);
        await SendAsync(37, new byte[8], 15);
        sent.Clear();
        await SendAsync(45, BuildC45(1, 0), 16);
        ushort sparazziKey = ReadFirstN29ActorKey(sent);
        await SendAsync(37, new byte[8], 17);
        sent.Clear();
        await SendAsync(39, BuildC39(sparazziKey, 7101), 18);
        await SendAsync(117, BuildC117(sparazziKey, 7101), 19);
        var symsAfterSparazzi = ParseSymbolsN570(sent.Last(f => f.Class == 0 && f.Opcode == 570).Body);
        Check.Equal(1u, symsAfterSparazzi[Client110BakalRaidModule.SymbolSparazziCounterWeapon]);
        Check.True(sent.Any(f => f.Class == 0 && f.Opcode == 583 && (sbyte)f.Body[0] == Client110BakalRaidModule.TimerKeySparazziAwaken
            && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(5, 4)) == 0u),
            "Killing Sparazzi must clear N583 awaken timer");

        // 5. C2068 121B 战斗统计聚合 -> 无 ACK2068 且广播 1296B N2308
        sent.Clear();
        await SendAsync(2068, BuildC2068(9876543210UL, 123456UL), 20);
        Check.True(!sent.Any(f => f.Class == 1 && f.Opcode == 2068), "C2068 must NOT emit ACK");
        var n2308 = sent.Single(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.CombatReportResultNoticeOpcode).Body;
        Check.Equal(1296, n2308.Length);
        Check.Equal(7101u, BinaryPrimitives.ReadUInt32LittleEndian(n2308.AsSpan(0, 4)));
        Check.Equal(9876543210UL, BinaryPrimitives.ReadUInt64LittleEndian(n2308.AsSpan(12, 8)));
        Check.Equal(123456UL, BinaryPrimitives.ReadUInt64LittleEndian(n2308.AsSpan(12 + 11 * 8, 8)));

        // 6. 推进 481s 解除正殿冷却并重进二阶段正殿 100003149 -> Boss 房实体必为二阶段 109014483，击破后必发 N583(TimerKeyLastBlow=28)
        //    同时检验过期 Buff 在 AdvanceInvaderWavesAsync 中自动清理并推送 N2293
        clock.AdvanceSeconds(481);
        sent.Clear();
        await coord.AdvanceInvaderWavesAsync(ctx, 21, CancellationToken.None);
        Check.True(sent.Any(f => f.Class == 0 && f.Opcode == 2293), "Expired party buffs must be purged and push N2293");

        sent.Clear();
        await SendAsync(2061, BuildC2061(100003149), 22);
        Check.True(sent.Any(f => f.Class == 0 && f.Opcode == 583 && f.Body.Length == 13
            && (sbyte)f.Body[0] == Client110BakalRaidModule.TimerKeyPalaceCombatLimit
            && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(1, 4)) == Client110BakalRaidModule.TimerSlotPalaceCombatLimit
            && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(9, 4)) == 600u),
            "Entering Bakal palace must emit N583(28, 24, 600s) combat time limit timer");
        await SendAsync(37, new byte[8], 23);
        ushort p2BossKey = ReadFirstN29ActorKey(sent);
        var p2BossRun = session.Snapshot.Get<LocalDungeonState>()!;
        Check.Equal(Client110BakalRaidModule.BakalPalacePhase2MonsterCode, p2BossRun.Room!.Monsters.Single().Code);
        await SendAsync(37, new byte[8], 25);
        sent.Clear();
        await SendAsync(39, BuildC39(p2BossKey, 7101), 26);
        await SendAsync(117, BuildC117(p2BossKey, 7101), 27);
        Check.True(sent.Any(f => f.Class == 0 && f.Opcode == 583 && f.Body.Length == 13
            && (sbyte)f.Body[0] == Client110BakalRaidModule.TimerKeyPalaceCombatLimit
            && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(1, 4)) == Client110BakalRaidModule.TimerSlotPalaceCombatLimit
            && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(5, 4)) == 0u
            && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(9, 4)) == 0u),
            "Clearing Bakal palace must clear N583(28, 24) combat time limit timer");
        Check.True(sent.Any(f => f.Class == 0 && f.Opcode == 583 && f.Body.Length == 13
            && (sbyte)f.Body[0] == Client110BakalRaidModule.TimerKeyLastBlow
            && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(1, 4)) == Client110BakalRaidModule.TimerSlotLastBlow
            && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(9, 4)) == 180u),
            "Clearing Bakal palace must emit N583(28, 56, 180s) last-blow timer");
    }

    // -------------------------------------------------------------------------
    // Case 19: Phase A 巴卡尔组队架构全量回归：
    //   1) 战斗中队长(slot 0)掉线 -> 冻结现存槽位(1/2不平移)、图内严禁重发 N9、必发 N26(1)、slot 1 立刻接管队长并解锁 C42；
    //   2) 原 slot 0 在图内战斗期间 C660 重连 -> 恢复回原物理槽位 0、图内仍禁发 N9、收等待汇合公告；新队长 C2073 回营地自动刷新 N9+N26(1)；
    //   3) 营地 C121 委任小队长(1->0)广播 N9+N26(0) 且权限实时生效；C14 踢人回 3B ACK14 拒绝；C10(kind=0) 散队邀请回 4B ACK10 拒绝；
    //   4) 队员发 C7 返回选角自动清理团员身份，不遗留僵尸团员；
    //   5) 两阶段原子进图归一化：p3(Hp=0 + TownRecovery) 与 p2(残留 Selecting) 随新队长 C2061 一次全员进图，且验证物理槽位仍精确为 0/1/2；
    //      另验证跟随者 Enter 失败（疲劳不足）必回滚 Selecting -> Idle 并向队长与队员发中文公告；
    //   6) 全员断线在 ReconnectHoldSeconds 宽限期内可 C660 恢复；超时后空团自动清理不可见；
    //   7) LocalPetGrowthRules.Plan 在 110CN SpecialLobby 多人攻城怪房缺其他怪本地 DeathReceipt 时平滑返回 null 不抛异常，非 110CN 仍严格抛异常。
    // -------------------------------------------------------------------------
    private static async Task BakalPhaseAPartyArchitectureRegression()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 28, 19, 30, 0, TimeSpan.Zero));
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            Clock: clock,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            ReconnectHoldSeconds: 180,
            CampTeleportMoveCooldownMs: 0);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);

        var templates = new BakalRewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        var towns = new BakalCampTownRoutes();
        var quests = new EmptyQuestCatalog();

        static LocalDungeonDefinition MakeCorridor(uint id, uint map0, uint map1, byte entryFatigueCost = 0)
        {
            var r0 = new LocalDungeonRoom(0, 0, map0, [new LocalDungeonMonster(109014472u, 140, Type: 0, BlocksRoom: true)], Gates: 1);
            var r1 = new LocalDungeonRoom(1, 0, map1, [new LocalDungeonMonster(109014474u, 140, Type: 3, BlocksRoom: true)], Gates: 4);
            return new LocalDungeonDefinition(id, 1, 0, 1, 0, r0)
            {
                Rooms = [r0, r1],
                BasisLevel = 140,
                ResourceHash = SampleHash,
                SelectableDifficulties = [0, 1, 2, 3, 4],
                EntryFatigueCost = entryFatigueCost,
                RoomFatigueCost = 0,
                DisableDrops = true,
                DisableClearReward = true,
                DisableExperience = true,
                UsesOrdinaryRewards = false,
                UsesOrdinaryMonsterDrops = false,
                ExperienceMultiplier = 0
            };
        }

        var dungeons = new MultiBakalDungeonCatalog([
            MakeCorridor(100003160u, 100007497u, 100007498u, entryFatigueCost: 0),
            MakeCorridor(100003161u, 100007501u, 100007502u, entryFatigueCost: 5)
        ]);

        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        using var entryModule = new LocalEntryModule(new InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);

        var routes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        routes = Client110BakalRaidModule.Routes(routes, options, coordinator);
        var routeMap = routes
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
        var baseProgression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261128, 10000, 8000);
        var baseProfile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], baseProgression, LocalQuestState.Empty, Initialized: true);

        var allContexts = new List<RouteContext>();
        var sessions = new List<GameSession>();
        var storesBySession = new Dictionary<Guid, InMemoryBakalMailStore>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();

        async Task<RouteContext> SpawnPlayerAsync(ushort uid, string name, uint peerKey, ushort port)
        {
            var store = new InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChainExecutor(chain);

            var session = new GameSession(65, chain);
            sessions.Add(session);
            storesBySession[session.Id] = store;
            var list = new List<WirePacket>();
            framesBySession[session.Id] = list;

            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 1, 500, 220, 0, 0, SampleHash) { Gameplay = baseProfile };
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 10 };
            var account = new LocalAccountSnapshot($"cloud:{uid}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 1, 500, 220, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false
            };
            var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch,
                new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, port, 1, 1400), 1);
            store.Seed(account, assets);
            await session.SubmitAsync(new SeedStateCommand(account, assets, chan, peerState));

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

        async Task<RouteResult> DispatchAsync(RouteContext ctx, ushort opcode, byte[] body, ushort seq)
            => await routeMap[opcode].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, []),
                ctx, CancellationToken.None);

        void ClearAll()
        {
            foreach (var list in framesBySession.Values) list.Clear();
        }

        static byte[] BuildC661(uint action, uint uid, uint val)
            => new PacketWriter(12).U32(action).U32(uid).U32(val).Bytes();

        static byte[] BuildC2061(int dungeonId)
            => new PacketWriter(45)
                .Raw(Make13ByteGarbage(0x5A))
                .I32(dungeonId).U32(0).I32(0).I32(0).I32(100).I32(200).I32(0).I32(0)
                .Bytes();

        static byte[] BuildC2073(uint baseIndex)
            => new PacketWriter(17).Raw(Make13ByteGarbage(0x5B)).U32(baseIndex).Bytes();

        try
        {
            var p1 = await SpawnPlayerAsync(8101, "RedLead", 4001u, 18101);
            var p2 = await SpawnPlayerAsync(8102, "RedMate1", 4002u, 18102);
            var p3 = await SpawnPlayerAsync(8103, "RedMate2", 4003u, 18103);
            var p4 = await SpawnPlayerAsync(8104, "YellowSolo", 4004u, 18104);

            // 建团 -> 招 3 人入团 -> p1/p2/p3 进红队 1，p4 进黄队 2 -> 开团
            await DispatchAsync(p1, 656, BuildC656(8, "PhaseARaid", hard: 0, modeRadio: 0), 1);
            uint raidId = coordinator.TryGetRaidId(p1.Session.Id)!.Value;
            foreach (var (mate, uid, seqBase) in new[] { (p2, (ushort)8102, (ushort)2), (p3, (ushort)8103, (ushort)4), (p4, (ushort)8104, (ushort)6) })
            {
                await DispatchAsync(mate, 10, new PacketWriter(15).U16(8101).U8(10).U32(100).U32(60000).U32(0).Bytes(), seqBase);
                await DispatchAsync(p1, 11, new PacketWriter(7).U16(uid).U8(10).U32(0).Bytes(), (ushort)(seqBase + 1));
            }
            await DispatchAsync(p1, 661, BuildC661(0, 8101, 1), 10);
            await DispatchAsync(p1, 661, BuildC661(0, 8102, 1), 11);
            await DispatchAsync(p1, 661, BuildC661(0, 8103, 1), 12);
            await DispatchAsync(p1, 661, BuildC661(0, 8104, 2), 13);
            await DispatchAsync(p1, 658, [], 14);

            // [1] 红队 3 人一起进 100003160，随后队长 p1(slot 0) 战斗中掉线
            ClearAll();
            var enter1 = await DispatchAsync(p1, 2061, BuildC2061(100003160), 15);
            Check.Equal("Client110BakalDirectMoveAccepted", enter1.Outcome);
            foreach (var red in new[] { p1, p2, p3 })
                Check.Equal(100003160u, red.Session.Snapshot.Get<LocalDungeonState>()?.Definition?.Id);
            Check.Equal((byte)0xFF, framesBySession[p1.Session.Id].Last(f => f.Class == 0 && f.Opcode == 29).Body[^1]);
            Check.Equal((byte)0xFF, framesBySession[p2.Session.Id].Last(f => f.Class == 0 && f.Opcode == 29).Body[^1]);
            Check.Equal((byte)0xFF, framesBySession[p3.Session.Id].Last(f => f.Class == 0 && f.Opcode == 29).Body[^1]);

            ClearAll();
            await coordinator.ClosedAsync(p1.Session, allContexts, CancellationToken.None);
            allContexts.Remove(p1);
            Check.Equal((uint?)null, coordinator.TryGetRaidId(p1.Session.Id));

            // 战斗内掉线：严禁发 N9，必发 N26(1) 将 Host 无缝交接给冻结在 slot 1 的 p2
            foreach (var survivor in new[] { p2, p3 })
            {
                var survivorFrames = framesBySession[survivor.Session.Id];
                Check.True(!survivorFrames.Any(f => f.Class == 0 && f.Opcode == 9),
                    "In-dungeon disconnect must NEVER emit N9");
                Check.True(survivorFrames.Any(f => f.Class == 0 && f.Opcode == 26 && f.Body is [1]),
                    "In-dungeon leader disconnect must emit N26(1) for frozen slot 1");
            }
            // 此时 p3(slot 2) 仍非队长 -> C42 被拒
            ClearAll();
            var p3RetreatBlocked = await DispatchAsync(p3, 42, [0], 16);
            Check.Equal("Client110BakalRetreatBlocked", p3RetreatBlocked.Outcome);

            // [2] 原队长 p1 在队友仍在副本内战斗期间通过新会话 C660 重连 -> 恢复回原槽 0、不破图内 N9、收等待汇合提示
            byte[] c660Body = new PacketWriter(4).U32(raidId).Bytes();
            var p1Reconnected = await SpawnPlayerAsync(8101, "RedLead", 4101u, 18201);
            ClearAll();
            var rejoinRes = await DispatchAsync(p1Reconnected, Client110BakalRaidPackets.RejoinOpcode, c660Body, 17);
            Check.Equal("Client110BakalRejoined", rejoinRes.Outcome);
            Check.Equal(raidId, coordinator.TryGetRaidId(p1Reconnected.Session.Id));
            Check.True(!framesBySession[p2.Session.Id].Any(f => f.Class == 0 && f.Opcode == 9),
                "Reconnect while party is fighting must NOT emit N9 to in-dungeon teammates");
            Check.True(framesBySession[p1Reconnected.Session.Id].Any(f => f.Class == 0 && f.Opcode == LocalServerNoticePackets.Opcode),
                "Reconnected member must receive camp rejoin announcement while party is in dungeon");

            // 新队长 p2(slot 1) 发 C2073 撤退回主营地 -> p2/p3 尚未 C35 落地前严禁抢跑发 N9（避免切城吞 C2115 导致全队降级 TCP 中继）；
            // 待 p2、p3 全员发来 C35 落地营地后，自动刷新挂起 PendingRosterRefresh 推送 N9 + N26(1) 完成汇合
            ClearAll();
            var retreatToCamp = await DispatchAsync(p2, 2073, BuildC2073(2), 18);
            Check.Equal("Client110BakalRetreatAccepted", retreatToCamp.Outcome);
            foreach (var red in new[] { p1Reconnected, p2, p3 })
            {
                Check.True(!framesBySession[red.Session.Id].Any(f => f.Class == 0 && f.Opcode == 9),
                    "Camp return must NOT prematurely emit N9 while returning members still have LocalTownRecovery pending");
            }

            byte[] c35CampReady = new PacketWriter(7).U16(480).U16(240).U8(5).U16(100).Bytes();
            ClearAll();
            await DispatchAsync(p2, 35, c35CampReady, 181);
            Check.True(!framesBySession[p1Reconnected.Session.Id].Any(f => f.Class == 0 && f.Opcode == 9),
                "Partial C35 (p3 still recovering) must still hold N9 until all online members land in camp");
            await DispatchAsync(p3, 35, c35CampReady, 182);
            foreach (var red in new[] { p1Reconnected, p2, p3 })
            {
                var redFrames = framesBySession[red.Session.Id];
                Check.True(redFrames.Any(f => f.Class == 0 && f.Opcode == 9),
                    "Camp return C35 landing of all online members must flush pending N9 roster to all 3 party members");
                Check.True(redFrames.Any(f => f.Class == 0 && f.Opcode == 26 && f.Body is [1]),
                    "Camp return C35 flush must keep LeaderSlot=1 (p2) in N26");
            }
            Check.True(!framesBySession[p1Reconnected.Session.Id].Any(f => f.Class == 0 && f.Opcode == 2 && f.Body.Length > 0 && f.Body[0] == 1),
                "Camp N9 publish to already-in-camp member must NOT emit Peer N2 Mode1");

            // [3] C121 委任小队长（p3 非队长被拒；p2 移交给原槽 0 的 p1Reconnected 成功并下发 N9 + N26(0)，且营地 N9 严禁附发 PeerMode1）
            ClearAll();
            var c121Denied = await DispatchAsync(p3, LocalPartyPeerPackets.TransferLeaderOpcode, [0], 19);
            Check.Equal("Client110BakalPartyLeaderTransferRejected", c121Denied.Outcome);

            ClearAll();
            var c121Ok = await DispatchAsync(p2, LocalPartyPeerPackets.TransferLeaderOpcode, [0], 20);
            Check.Equal("Client110BakalPartyLeaderTransferred", c121Ok.Outcome);
            foreach (var red in new[] { p1Reconnected, p2, p3 })
            {
                var redFrames = framesBySession[red.Session.Id];
                Check.True(redFrames.Any(f => f.Class == 0 && f.Opcode == 9),
                    "Camp C121 leader transfer must broadcast N9");
                Check.True(redFrames.Any(f => f.Class == 0 && f.Opcode == 26 && f.Body is [0]),
                    "Camp C121 leader transfer must broadcast N26(0)");
                Check.True(!redFrames.Any(f => f.Class == 0 && f.Opcode == 2 && f.Body.Length > 0 && f.Body[0] == 1),
                    "Camp C121 N9 publish must NOT emit Peer N2 Mode1");
            }
            // 旧队长 p2 此时发 C2061 必须被拒
            ClearAll();
            var oldLeaderEnter = await DispatchAsync(p2, 2061, BuildC2061(100003160), 21);
            Check.Equal("Client110BakalDirectMoveRejected", oldLeaderEnter.Outcome);

            // C14 踢人与 C10(kind=0) 普通散队邀请必须被巴卡尔协调器拦截并回规范 ACK
            ClearAll();
            var c14Res = await DispatchAsync(p1Reconnected, 14, [1], 22);
            Check.Equal("Client110BakalPartyKickRejected", c14Res.Outcome);
            var ack14 = framesBySession[p1Reconnected.Session.Id].Single(f => f.Class == 1 && f.Opcode == 14);
            Check.Equal(3, ack14.Body.Length);
            Check.Equal((byte)0, ack14.Body[0]);

            ClearAll();
            var c10Ordinary = await DispatchAsync(p1Reconnected, 10, new PacketWriter(15).U16(8104).U8(0).U32(0).U32(0).U32(0).Bytes(), 23);
            Check.Equal("Client110BakalOrdinaryPartyBlocked", c10Ordinary.Outcome);
            var ack10Ord = framesBySession[p1Reconnected.Session.Id].Single(f => f.Class == 1 && f.Opcode == 10);
            Check.Equal(4, ack10Ord.Body.Length);
            Check.Equal((byte)0, ack10Ord.Body[0]);
            Check.Equal((byte)0, ack10Ord.Body[3]);

            // [4] 黄队成员 p4 发 C7 返回选角 -> 自动从巴卡尔攻坚团清理，无僵尸团员
            ClearAll();
            Check.Equal(raidId, coordinator.TryGetRaidId(p4.Session.Id));
            await DispatchAsync(p4, 7, [], 24);
            Check.Equal((uint?)null, coordinator.TryGetRaidId(p4.Session.Id));

            // [5] 两阶段原子进图归一化：
            //     - 把 p3 置为持久化 Hp=0（模拟阵亡未回血）
            //     - 把 p2 置为残留 LocalDungeonPhase.Selecting
            //     新队长 p1Reconnected 发 C2061(100003160) -> 三人全部成功进图，且物理槽位严格保持 p1=0, p2=1, p3=2！
            var p3Store = storesBySession[p3.Session.Id];
            var p3AccBefore = p3.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var p3DeadChar = p3AccBefore.Selected! with
            {
                Gameplay = p3AccBefore.Selected.Gameplay with
                {
                    Progression = p3AccBefore.Selected.Gameplay.Progression with { Hp = 0, Mp = 0 }
                }
            };
            var p3DeadAcc = p3AccBefore with { Characters = [p3DeadChar], Selected = p3DeadChar };
            var p3Assets = p3.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
            p3Store.Seed(p3DeadAcc, p3Assets);
            await p3.Session.SubmitAsync(new SeedStateCommand(
                p3DeadAcc,
                p3Assets,
                p3.Session.Snapshot.Get<LocalChannelState>()!,
                p3.Session.Snapshot.Get<LocalPartyPeerState>()!));
            Check.Equal(0L, p3.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Hp);

            await p2.Session.SubmitAsync(new LocalDungeonSelectCommand(100003160u) { DirectMoveReplaceActive = true });
            Check.Equal(LocalDungeonPhase.Selecting, p2.Session.Snapshot.Get<LocalDungeonState>()!.Phase);

            clock.AdvanceSeconds(15);
            ClearAll();
            var normalizedEnter = await DispatchAsync(p1Reconnected, 2061, BuildC2061(100003160), 25);
            Check.Equal("Client110BakalDirectMoveAccepted", normalizedEnter.Outcome);
            var p1Run = p1Reconnected.Session.Snapshot.Get<LocalDungeonState>()!;
            Check.Equal(LocalDungeonPhase.Loading, p1Run.Phase);
            Check.Equal(LocalDungeonPhase.Loading, p2.Session.Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.Equal(LocalDungeonPhase.Loading, p3.Session.Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.Equal(p1Run.RunId, p2.Session.Snapshot.Get<LocalDungeonState>()!.RunId);
            Check.Equal(p1Run.RunId, p3.Session.Snapshot.Get<LocalDungeonState>()!.RunId);
            Check.True(p3.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Hp > 0,
                "Hp=0 follower must be normalized back to full town HP before C2061 dungeon entry");
            Check.Equal((byte)0xFF, framesBySession[p1Reconnected.Session.Id].Last(f => f.Class == 0 && f.Opcode == 29).Body[^1]);
            Check.Equal((byte)0xFF, framesBySession[p2.Session.Id].Last(f => f.Class == 0 && f.Opcode == 29).Body[^1]);
            Check.Equal((byte)0xFF, framesBySession[p3.Session.Id].Last(f => f.Class == 0 && f.Opcode == 29).Body[^1]);

            // 撤回营地后验证跟随者 Enter 失败（100003161 需要 5 点疲劳，把 p3 疲劳置 0）必回滚 Selecting -> Idle 并双向发公告
            await DispatchAsync(p1Reconnected, 2073, BuildC2073(2), 26);
            var p3AccNow = p3.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var p3NoFtChar = p3AccNow.Selected! with
            {
                Gameplay = p3AccNow.Selected.Gameplay with
                {
                    Progression = p3AccNow.Selected.Gameplay.Progression with { Fatigue = 0 }
                }
            };
            var p3NoFtAcc = p3AccNow with { Characters = [p3NoFtChar], Selected = p3NoFtChar };
            var p3AssetsNow = p3.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
            p3Store.Seed(p3NoFtAcc, p3AssetsNow);
            await p3.Session.SubmitAsync(new SeedStateCommand(
                p3NoFtAcc,
                p3AssetsNow,
                p3.Session.Snapshot.Get<LocalChannelState>()!,
                p3.Session.Snapshot.Get<LocalPartyPeerState>()!));

            clock.AdvanceSeconds(30);
            ClearAll();
            await DispatchAsync(p1Reconnected, 2061, BuildC2061(100003161), 27);
            var p3StateAfterFail = p3.Session.Snapshot.Get<LocalDungeonState>();
            Check.True(p3StateAfterFail is null || p3StateAfterFail.Phase == LocalDungeonPhase.Idle,
                $"Follower failed Enter must roll back Selecting to Idle, got {p3StateAfterFail?.Phase}");
            Check.True(framesBySession[p1Reconnected.Session.Id].Any(f => f.Class == 0 && f.Opcode == LocalServerNoticePackets.Opcode),
                "Leader must receive notice when a follower fails to enter dungeon");
            Check.True(framesBySession[p3.Session.Id].Any(f => f.Class == 0 && f.Opcode == LocalServerNoticePackets.Opcode),
                "Failed follower must receive notice explaining entry failure");

            // [6] 全员断线宽限期：3 人全部 ClosedAsync 后，10s 内新会话 C660 仍可恢复；再次全员断线超 181s 后自动清理空团
            await coordinator.ClosedAsync(p1Reconnected.Session, allContexts, CancellationToken.None);
            allContexts.Remove(p1Reconnected);
            await coordinator.ClosedAsync(p2.Session, allContexts, CancellationToken.None);
            allContexts.Remove(p2);
            await coordinator.ClosedAsync(p3.Session, allContexts, CancellationToken.None);
            allContexts.Remove(p3);

            clock.AdvanceSeconds(10);
            var p1GraceRejoin = await SpawnPlayerAsync(8101, "RedLead", 4201u, 18301);
            ClearAll();
            var graceRes = await DispatchAsync(p1GraceRejoin, Client110BakalRaidPackets.RejoinOpcode, c660Body, 28);
            Check.Equal("Client110BakalRejoined", graceRes.Outcome);
            Check.Equal(raidId, coordinator.TryGetRaidId(p1GraceRejoin.Session.Id));

            await coordinator.ClosedAsync(p1GraceRejoin.Session, allContexts, CancellationToken.None);
            allContexts.Remove(p1GraceRejoin);
            clock.AdvanceSeconds(181);
            var p1TooLate = await SpawnPlayerAsync(8101, "RedLead", 4301u, 18401);
            ClearAll();
            var tooLateRes = await DispatchAsync(p1TooLate, Client110BakalRaidPackets.RejoinOpcode, c660Body, 29);
            Check.True(tooLateRes.Outcome != "Client110BakalRejoined",
                "Expired empty raid past ReconnectHoldSeconds must be cleaned up and not rejoinable");

            // [7] 110CN SpecialLobby 多人攻城怪宠物成长防炸：
            //     怪 402 已在 DeadActors 中但无本地 DeathReceipt，本次击杀怪 403 清房：
            //     - Client110SpecialLobbyEntry=true 时平滑返回 null 不抛 InvalidDataException；
            //     - Client110SpecialLobbyEntry=false 时维持原防作弊不变量抛出 InvalidDataException。
            var petCatalog = new BakalPhaseAPetGrowthCatalog();
            var petTemplate = SpecialAssetsTests.Template(LocalSpecialItemKind.Pet, id: 100330838) with { ResourceHash = SampleHash };
            var petProfile = LocalSpecialAssetsRules.PlanGrant(baseProfile, [LocalGiftSpecialRewards.Pet(petTemplate, clock.GetUtcNow(), "Bobi")]);
            var grantedPet = petProfile.SpecialAssets.Items.Single();
            var petItem = grantedPet with
            {
                InstanceId = Guid.NewGuid(),
                Location = 3,
                Slot = 26,
                Pet = grantedPet.Pet! with { DetailId = Guid.NewGuid(), NativeSerial = 1 }
            };
            petProfile = petProfile with { SpecialAssets = petProfile.SpecialAssets with { Items = [petItem] } };
            var petChar = new LocalCharacter(8999, 0, "PetTester", 0, 110, 1700000000, 1, stats, 152, 2, 500, 220, 0, 0, SampleHash)
            {
                Gameplay = petProfile
            };
            var petAcc = new LocalAccountSnapshot("cloud:8999", p1TooLate.Session.Id, 1, LocalEntryPhase.TownReady, [petChar], petChar);
            var petBefore = new LocalAssetsSnapshot(petAcc.OwnerGuid, petAcc.Epoch, petChar.Id, petChar.Revision, []);
            long nowMs = clock.GetUtcNow().ToUnixTimeMilliseconds();
            var carePlan = LocalPetCareRules.Plan(petAcc, petBefore, petCatalog, nowMs, LocalPetClockMode.Spending, false);
            petChar = carePlan.Character;
            petAcc = petAcc with { Characters = [petChar], Selected = petChar };
            var petRoom = new LocalDungeonRoom(0, 0, 100007506u,
                [new LocalDungeonMonster(109014472u, 140, 0, BlocksRoom: true), new LocalDungeonMonster(109014473u, 140, 0, BlocksRoom: true)],
                Gates: 1);
            var petDef = new LocalDungeonDefinition(100003162u, 1, 0, 1, 0, petRoom)
            {
                Rooms = [petRoom],
                BasisLevel = 140,
                ResourceHash = SampleHash,
                UsesOrdinaryRewards = true
            };
            var baseRun = new LocalDungeonState(petAcc.OwnerGuid, petAcc.Epoch, petChar.Id, LocalDungeonPhase.Ready, 198, [100003162u], petDef)
            {
                RunId = Guid.NewGuid(),
                ActorFirst = 402,
                Room = petRoom,
                InitializedRooms = ImmutableHashSet.Create(((byte)0, (byte)0)),
                DeadActors = ImmutableHashSet.Create((ushort)402),
                PartyMemberCount = 1
            };
            string deathKey403 = LocalDungeonCombatRules.DeathKey(baseRun, petRoom, 403);
            var petNext = petBefore with
            {
                Receipts = petBefore.Receipts.Add(deathKey403, new LocalRewardReceipt(deathKey403, "{}", "{}"))
            };
            var bakalRun = baseRun with { Client110SpecialLobbyEntry = true };
            var planBakal = LocalPetGrowthRules.Plan(petAcc, petBefore, petChar, petNext, bakalRun, 403, nowMs, petCatalog);
            Check.Equal((LocalPetGrowthPlan?)null, planBakal);

            var nonBakalRun = baseRun with { Client110SpecialLobbyEntry = false };
            Check.Throws<InvalidDataException>(() =>
                LocalPetGrowthRules.Plan(petAcc, petBefore, petChar, petNext, nonBakalRun, 403, nowMs, petCatalog));
        }
        finally
        {
            foreach (var session in sessions)
                await session.DisposeAsync();
        }
    }

    // -------------------------------------------------------------------------
    // Case 20: 门将(100003157 巴萨利斯克)国服机制全闭环回归：
    //   1) 门将存活时进图落入 (0,1) Boss 战斗房 100007484（即使客户端误传 (0,0) 亦回退 (0,1)）；
    //   2) 击破门将并模拟触发 C46 进入 LocalDungeonSettlementState 后，队长发 C2069(0,0) ->
    //      全小队(队长+队员)同步切至 (0,0) 安全补给通行房 100007527、各收带自己物理槽位的 N29 且无伪 ACK45、同时清除 Settlement 状态；
    //   3) 全队撤回营地后在 870s 冷却期内再次 C2061 重进 100003157 -> 强制直达 (0,0) 安全房(0 Boss)，不再重刷活门将；
    //   4) 推进 871s 触发门将重生(Symbol 211=1)后再次 C2061 重进 100003157 -> 自动恢复进入 (0,1) 战斗房。
    // -------------------------------------------------------------------------
    private static async Task BakalGatekeeperAfterMoveMapSafeHubAndRespawnReentryRegression()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 28, 21, 0, 0, TimeSpan.Zero));
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            Clock: clock,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            GatekeeperRespawnSeconds: 30,
            CampTeleportMoveCooldownMs: 0);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);

        var templates = new BakalRewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        var towns = new BakalCampTownRoutes();
        var quests = new EmptyQuestCatalog();

        // 原生 100003157_basilisk.dgn 结构：(0,0)=100007527 安全补给通行房（无 Boss），(0,1)=100007484 Boss 战斗房（无普通门互通）
        var safeHubRoom = new LocalDungeonRoom(0, 0, 100007527u, [], Gates: 0);
        var bossRoom = new LocalDungeonRoom(0, 1, 100007484u, [new LocalDungeonMonster(109014480u, 140, Type: 3, BlocksRoom: true)], Gates: 0);
        var basiliskDgn = new LocalDungeonDefinition(100003157u, 1, 0, 0, 1, bossRoom)
        {
            Rooms = [safeHubRoom, bossRoom],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };
        var dungeons = new MultiBakalDungeonCatalog([basiliskDgn]);

        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        using var entryModule = new LocalEntryModule(new InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);
        var routes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        routes = Client110BakalRaidModule.Routes(routes, options, coordinator);
        var routeMap = routes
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
        var baseProgression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261128, 10000, 8000);
        var baseProfile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], baseProgression, LocalQuestState.Empty, Initialized: true);

        var allContexts = new List<RouteContext>();
        var sessions = new List<GameSession>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();

        async Task<RouteContext> SpawnAsync(ushort uid, string name, uint peerKey, ushort port)
        {
            var store = new InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChainExecutor(chain);

            var session = new GameSession(65, chain);
            sessions.Add(session);
            var list = new List<WirePacket>();
            framesBySession[session.Id] = list;

            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 1, 500, 220, 0, 0, SampleHash) { Gameplay = baseProfile };
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 10 };
            var account = new LocalAccountSnapshot($"cloud:{uid}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 1, 500, 220, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false
            };
            var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch,
                new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, port, 1, 1400), 1);
            store.Seed(account, assets);
            await session.SubmitAsync(new SeedStateCommand(account, assets, chan, peerState));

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
            => await routeMap[op].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []),
                ctx, CancellationToken.None);

        static byte[] BuildC10Apply(ushort leaderUid)
            => new PacketWriter(15).U16(leaderUid).U8(10).U32(100).U32(60000).U32(0).Bytes();
        static byte[] BuildC11Approve(ushort memberUid, bool accept)
            => new PacketWriter(7).U16(memberUid).U8(10).U32(accept ? 0u : 1u).Bytes();
        static byte[] BuildC661(uint action, uint uid, uint val)
            => new PacketWriter(12).U32(action).U32(uid).U32(val).Bytes();
        static byte[] BuildC2061(uint dungeonId, int roomX, int roomY)
            => new PacketWriter(45)
                .Raw(Make13ByteGarbage(0x61))
                .I32((int)dungeonId).U32(0).I32(roomX).I32(roomY).I32(100).I32(200).I32(0).I32(0)
                .Bytes();
        static byte[] BuildC2069(uint targetRoomX, uint targetRoomY)
            => new PacketWriter(39)
                .Raw(Make13ByteGarbage(0x69))
                .U32(targetRoomX).U32(targetRoomY)
                .U8(1).U32(0xFF000000u).U8(0xFF)
                .U16(100).U16(200).U16(0xFFFF).U16(0).U16(0).U16(0)
                .Bytes();
        static byte[] BuildC2073(uint baseIndex)
            => new PacketWriter(17).Raw(Make13ByteGarbage(0x73)).U32(baseIndex).Bytes();
        static byte[] BuildC39(ushort actorKey, ushort ownerUid)
        {
            var b = new byte[Client110DungeonPackets.MonsterKillBaseBytes];
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0, 4), actorKey);
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(4, 2), ownerUid);
            return b;
        }
        static byte[] BuildC117(ushort actorKey, ushort ownerUid)
        {
            var b = new byte[39];
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(0, 2), ownerUid);
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(2, 2), actorKey);
            return b;
        }
        static byte[] BuildC46() => new byte[46];
        static ushort ReadFirstN29ActorKey(IEnumerable<WirePacket> packets)
        {
            var body = packets.Last(f => f.Class == 0 && f.Opcode == 29).Body;
            Check.True(body.Length >= 37 + 22 && body[36] >= 1, "Boss room N29 must spawn at least one actor");
            return BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(37 + 6, 2));
        }

        try
        {
            var leader = await SpawnAsync(9201, "GateLead", 0x7101u, 27101);
            var mate = await SpawnAsync(9202, "GateMate", 0x7102u, 27102);

            await SendAsync(leader, 656, BuildC656(8, "GatekeeperSafeHub"), 1);
            await SendAsync(mate, 10, BuildC10Apply(9201), 2);
            await SendAsync(leader, 11, BuildC11Approve(9202, accept: true), 3);
            await SendAsync(leader, 661, BuildC661(0, 9201, 1), 4);
            await SendAsync(leader, 661, BuildC661(0, 9202, 1), 5);
            await SendAsync(leader, 658, new byte[4], 6);

            // 1) 门将存活时：即使传入 (0,0) 也应回退进入 (0,1) Boss 战斗房 100007484
            framesBySession[leader.Session.Id].Clear();
            framesBySession[mate.Session.Id].Clear();
            var enterAlive = await SendAsync(leader, 2061, BuildC2061(100003157u, 0, 0), 7);
            Check.Equal("Client110BakalDirectMoveAccepted", enterAlive.Outcome);
            Check.Equal((byte)0, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            Check.Equal((byte)1, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.Y);
            Check.Equal(100007484u, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
            Check.Equal(100007484u, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);

            ushort bossKey = ReadFirstN29ActorKey(framesBySession[leader.Session.Id]);
            await SendAsync(leader, 37, new byte[8], 8);
            await SendAsync(mate, 37, new byte[8], 9);

            // 2) 击杀巴萨利斯克并走 C117 + C46 使双方进入 LocalDungeonSettlementState
            await SendAsync(leader, 39, BuildC39(bossKey, 9201), 10);
            await SendAsync(leader, 117, BuildC117(bossKey, 9201), 11);
            await SendAsync(leader, 46, BuildC46(), 12);
            await SendAsync(mate, 46, BuildC46(), 13);
            Check.True(leader.Session.Snapshot.Get<LocalDungeonSettlementState>()?.Current(
                leader.Session.Snapshot.Get<LocalAccountSnapshot>()!,
                leader.Session.Snapshot.Get<LocalDungeonState>()!) == true,
                "Settlement state must be active before C2069");

            // 队长发 C2069(0,0) -> 全队切至 (0,0) 安全房 100007527、无伪 ACK45、且清除 Settlement 锁
            framesBySession[leader.Session.Id].Clear();
            framesBySession[mate.Session.Id].Clear();
            var c2069SafeBody = BuildC2069(0, 0);
            var expectedSafeExt = c2069SafeBody.AsSpan(21, 18).ToArray();
            var afterMove = await SendAsync(leader, 2069, c2069SafeBody, 14);
            Check.Equal("Client110BakalAfterMoveMap", afterMove.Outcome);
            Check.Equal((byte)0, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            Check.Equal((byte)0, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.Y);
            Check.Equal(100007527u, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
            Check.Equal(100007527u, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
            Check.True(!framesBySession[leader.Session.Id].Any(f => f.Class == 1 && f.Opcode == 45), "C2069 must not emit fake ACK45 to leader");
            Check.True(!framesBySession[mate.Session.Id].Any(f => f.Class == 1 && f.Opcode == 45), "C2069 must not emit fake ACK45 to mate");
            var leadSafeN29 = framesBySession[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 29).Body;
            var mateSafeN29 = framesBySession[mate.Session.Id].Single(f => f.Class == 0 && f.Opcode == 29).Body;
            Check.Equal((byte)0xFF, leadSafeN29[^1]);
            Check.Equal((byte)0xFF, mateSafeN29[^1]);
            Check.True(leadSafeN29.AsSpan(13, 18).SequenceEqual(expectedSafeExt), "Leader safe-hub N29 must preserve C2069 18B RoomExtension");
            Check.True(mateSafeN29.AsSpan(13, 18).SequenceEqual(expectedSafeExt), "Mate safe-hub N29 must preserve C2069 18B RoomExtension");
            Check.True(leader.Session.Snapshot.Get<LocalDungeonSettlementState>()?.Current(
                leader.Session.Snapshot.Get<LocalAccountSnapshot>()!,
                leader.Session.Snapshot.Get<LocalDungeonState>()!) != true,
                "C2069 after-move must clear Settlement state on leader");
            Check.True(mate.Session.Snapshot.Get<LocalDungeonSettlementState>()?.Current(
                mate.Session.Snapshot.Get<LocalAccountSnapshot>()!,
                mate.Session.Snapshot.Get<LocalDungeonState>()!) != true,
                "C2069 after-move must clear Settlement state on mate");

            // 3) 撤回营地后，在 870s 冷却期内重进 100003157 -> 强制落入 (0,0) 安全房 100007527（零 Boss）
            await SendAsync(leader, 2073, BuildC2073(1), 15);
            var reentryCooldown = await SendAsync(leader, 2061, BuildC2061(100003157u, 0, 0), 16);
            Check.Equal("Client110BakalDirectMoveAccepted", reentryCooldown.Outcome);
            Check.Equal(100007527u, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
            Check.Equal(0, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.Monsters.Length);
            Check.Equal(100007527u, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);

            // 4) 推进 31s 门将复活后，再重进 100003157 -> 自动恢复进入 (0,1) Boss 战斗房 100007484
            await SendAsync(leader, 2073, BuildC2073(1), 17);
            clock.AdvanceSeconds(31);
            await coordinator.AdvanceInvaderWavesAsync(leader, 18, CancellationToken.None);
            var reentryRespawned = await SendAsync(leader, 2061, BuildC2061(100003157u, 0, 1), 19);
            Check.Equal("Client110BakalDirectMoveAccepted", reentryRespawned.Outcome);
            Check.Equal(100007484u, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
            Check.Equal(1, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.Monsters.Length);
            Check.Equal(100007484u, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
        }
        finally
        {
            foreach (var session in sessions)
                await session.DisposeAsync();
        }
    }

    // -------------------------------------------------------------------------
    // Case 21: 巴卡尔正殿 100003149 双阶段与核心机制全量回归：
    //   1) 开团 N2293.+0x08=8（剩余复活币）、N2299=10（剩余药水）、N570 Symbol[230]=0（1阶段）；
    //   2) 2 人队首次经门将东门 C2061(100003149, 2, 1) 进入正殿 -> 落地 (2,1) 100007435；
    //   3) [individual map movement]：队长单独 C45(1,1) 进入王座 -> MapId 自动替换为首进过场图 100007529、怪为 109014482；
    //      队友仍留在 (2,1) 不被强拉切房，同时收到尾字节=0(队长槽位)的 N29；
    //      队友单独 C45(1,1) 进入王座、队长再单独 C45(0,1) 搬陨石 -> 队友仍留 (1,1) 并收到尾字节=0 的 N29；
    //   4) 1 转 2 阶段 C2069(1,5)：不误触发通关结算，先广播 N570 Symbol[230]=1，全队同步切入 (1,5) 100007763 对战 109014483；
    //   5) 副本内 C44 喝受限恢复药水扣减并推 N2299(9..0)，耗尽后拦截回 Rejected + N2299(0)；C41 复活扣币推 N2293.+0x08=7（不误发 N2299）；
    //   6) 撤退回营地后药水次数保底回补至 5 并推送 N2299(5)；非首次重进正殿 1 阶段 (1,1) 保持原生 100007434 跳过过场。
    // -------------------------------------------------------------------------
    private sealed class StubPotionSuccessHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var use = LocalPotionPackets.Read(packet.Body);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, 44, packet.Sequence, LocalPotionPackets.Accepted(use)), token);
            return new("LocalPotionUsed", "stub");
        }
    }

    private static async Task BakalPalaceDualPhaseFirstEnterCutscenePotionsReviveAndIndividualMoveRegression()
    {
        const uint testPotionId = 2600008u;
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 28, 23, 30, 0, TimeSpan.Zero));
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            Clock: clock,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            CampTeleportMoveCooldownMs: 0,
            EnableRevivalCooldown: false,
            NormalPalaceRetryCooldownSeconds: 0,
            MaxPotionCount: 10,
            GuaranteePartyPotionCount: 5,
            LimitedPotionItemIds: [testPotionId]);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);

        var templates = new BakalRewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        var towns = new BakalCampTownRoutes();
        var quests = new EmptyQuestCatalog();

        // 构造真实 100003149 双阶段正殿定义（含 (0,1)/(1,1)/(2,1) 上半区 + (1,5) 下半区，IndividualMapMovement=true, AllowMoveWithLivingMonsters=true）
        var r01 = new LocalDungeonRoom(0, 1, 100007433u, [], Gates: 1); // 右门通 (1,1)
        var r11 = new LocalDungeonRoom(1, 1, 100007434u, [new LocalDungeonMonster(109014482u, 140, Type: 3, BlocksRoom: true) { NativeSpawnIndex = 10000u }], Gates: 5); // 左右门通 (0,1)/(2,1)
        var r21 = new LocalDungeonRoom(2, 1, 100007435u, [], Gates: 4); // 左门通 (1,1)
        var r15 = new LocalDungeonRoom(1, 5, 100007763u, [new LocalDungeonMonster(109014483u, 140, Type: 3, BlocksRoom: true) { NativeSpawnIndex = 10000u }], Gates: 0); // 2阶段王座
        var palaceDef = new LocalDungeonDefinition(100003149u, 1, 0, 1, 5, r11)
        {
            Rooms = [r01, r11, r21, r15],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0,
            AllowMoveWithLivingMonsters = true,
            IndividualMapMovement = true
        };
        var dungeons = new SingleBakalDungeonCatalog(palaceDef);

        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        using var entryModule = new LocalEntryModule(new InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);
        var baseRoutes = entryModule.Routes()
            .Concat([new KeyValuePair<RouteKey, IFrameHandler>(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 44), new StubPotionSuccessHandler())]);
        var dungeonRoutes = Client110DungeonModule.Routes(baseRoutes, quests);
        var routeMap = Client110BakalRaidModule.Routes(dungeonRoutes, options, coordinator)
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
        var baseProgression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261128, 10000, 8000);
        var baseProfile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], baseProgression, LocalQuestState.Empty, Initialized: true);

        var allContexts = new List<RouteContext>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();
        var sessions = new List<GameSession>();

        async Task<RouteContext> SpawnAsync(ushort uid, string name, uint peerKey, ushort port)
        {
            var store = new InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChainExecutor(chain);

            var session = new GameSession(65, chain);
            sessions.Add(session);
            var list = new List<WirePacket>();
            framesBySession[session.Id] = list;

            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 2, 480, 240, 0, 0, SampleHash) { Gameplay = baseProfile };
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
            await session.SubmitAsync(new SeedStateCommand(account, assets, chan, peerState));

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
            => await routeMap[op].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []),
                ctx, CancellationToken.None);

        static byte[] BuildC10Apply(ushort leaderUid)
            => new PacketWriter(15).U16(leaderUid).U8(10).U32(100).U32(60000).U32(0).Bytes();
        static byte[] BuildC11Approve(ushort memberUid)
            => new PacketWriter(7).U16(memberUid).U8(10).U32(0u).Bytes();
        static byte[] BuildC661(uint action, uint uid, uint val)
            => new PacketWriter(12).U32(action).U32(uid).U32(val).Bytes();
        static byte[] BuildC2061(uint dungeonId, int roomX, int roomY)
            => new PacketWriter(45).Raw(Make13ByteGarbage(0x61)).I32((int)dungeonId).U32(0).I32(roomX).I32(roomY).I32(100).I32(200).I32(0).I32(0).Bytes();
        static byte[] BuildC45(byte x, byte y)
        {
            var b = new byte[118];
            b[0] = x;
            b[1] = y;
            return b;
        }
        static byte[] BuildC2069(uint x, uint y)
            => new PacketWriter(39).Raw(Make13ByteGarbage(0x69)).U32(x).U32(y).U8(1).U32(0xFF000000u).U8(0xFF).U16(100).U16(200).U16(0xFFFF).U16(0).U16(0).U16(0).Bytes();
        static byte[] BuildC44(uint templateId)
            => new PacketWriter(15).U16(0).U8(0).U32(1).U32(templateId).U32(0).Bytes();

        try
        {
            var leader = await SpawnAsync(9301, "PalLead", 0x7201u, 27201);
            var mate = await SpawnAsync(9302, "PalMate", 0x7202u, 27202);

            // 1) 普通模式开团：验证 N2293.+0x08 == 8（复活币）、N2299 == 10（药水）、Symbol[230] == 0（1阶段）
            await SendAsync(leader, 656, BuildC656(8, "PalaceDualPhase", hard: 0), 1);
            await SendAsync(mate, 10, BuildC10Apply(9301), 2);
            await SendAsync(leader, 11, BuildC11Approve(9302), 3);
            await SendAsync(leader, 661, BuildC661(0, 9301, 1), 4);
            await SendAsync(leader, 661, BuildC661(0, 9302, 1), 5);
            framesBySession[leader.Session.Id].Clear();
            await SendAsync(leader, 658, new byte[4], 6);

            var startN2293 = framesBySession[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 2293);
            Check.Equal(8u, BinaryPrimitives.ReadUInt32LittleEndian(startN2293.Body.AsSpan(1 + 8, 4)));
            var startN2299 = framesBySession[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 2299);
            Check.Equal(10u, BinaryPrimitives.ReadUInt32LittleEndian(startN2299.Body));
            var startSyms = ParseSymbolsN570(framesBySession[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 570).Body);
            Check.Equal(0u, startSyms[Client110BakalRaidModule.SymbolBakalPhase]);

            // 2) 首次经门将东门 C2061(100003149, 2, 1) 进入正殿 -> 1 阶段强制直接全队落地王座 (1,1) 首进演出图 100007529 + 109014482
            framesBySession[leader.Session.Id].Clear();
            framesBySession[mate.Session.Id].Clear();
            var enterPalace = await SendAsync(leader, 2061, BuildC2061(100003149u, 2, 1), 7);
            Check.Equal("Client110BakalDirectMoveAccepted", enterPalace.Outcome);
            var leadThroneRun = leader.Session.Snapshot.Get<LocalDungeonState>()!;
            Check.Equal((byte)1, leadThroneRun.Room!.X);
            Check.Equal((byte)1, leadThroneRun.Room!.Y);
            Check.Equal(Client110BakalRaidModule.BakalPalaceFirstEnterMapId, leadThroneRun.Room!.MapId);
            Check.Equal(Client110BakalRaidModule.BakalPalacePhase1MonsterCode, leadThroneRun.Room!.Monsters.Single().Code);
            Check.Equal((byte)1, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            Check.Equal((byte)1, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.Y);
            Check.Equal(Client110BakalRaidModule.BakalPalaceFirstEnterMapId, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
            await SendAsync(leader, 37, new byte[8], 8);
            await SendAsync(mate, 37, new byte[8], 9);

            // 3) [individual map movement]：队长单独 C45(0,1) 搬陨石 -> 队长切入 (0,1)、队友留在王座 (1,1)，
            //    且队友收到尾字节=0(moverSlot) 的安全 N29 + 紧随 5B N30 清零全局锁 0x14b4d0ec1（让 Host/队友感知跨房放火与打图标）；
            //    随后队友单独 C45(2,1) 亦同理，且双端切回已建王座 (1,1) 时对异房仅发 34B CreateRoom=0 N29 + N30 绝不覆写房间
            framesBySession[leader.Session.Id].Clear();
            framesBySession[mate.Session.Id].Clear();
            await SendAsync(leader, 45, BuildC45(0, 1), 10);
            Check.Equal((byte)0, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            Check.Equal((byte)1, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            Check.Equal((byte)0, framesBySession[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 29).Body[^1]);
            var mateSyncN29 = framesBySession[mate.Session.Id].Single(f => f.Class == 0 && f.Opcode == 29);
            Check.Equal((byte)0, mateSyncN29.Body[^1]);
            Check.True(framesBySession[mate.Session.Id].Any(f => f.Class == 0 && f.Opcode == 30),
                "Individual-movement C45 must pair peer N29(moverSlot) with N30 unlock");

            framesBySession[leader.Session.Id].Clear();
            framesBySession[mate.Session.Id].Clear();
            await SendAsync(mate, 45, BuildC45(2, 1), 11);
            Check.Equal((byte)2, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            Check.Equal((byte)0, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            Check.Equal((byte)1, framesBySession[mate.Session.Id].Single(f => f.Class == 0 && f.Opcode == 29).Body[^1]);
            var leadSyncN29 = framesBySession[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 29);
            Check.Equal((byte)1, leadSyncN29.Body[^1]);
            Check.True(framesBySession[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode == 30),
                "Individual-movement C45 must pair leader peer N29(moverSlot) with N30 unlock");

            framesBySession[mate.Session.Id].Clear();
            await SendAsync(leader, 45, BuildC45(1, 1), 12);
            await SendAsync(mate, 45, BuildC45(1, 1), 12);
            Check.Equal((byte)1, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            Check.Equal((byte)1, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);

            // 4) 1 转 2 阶段 C2069(1,5)：不误结算通关，多人组队走 DirectMoveN27(0x3F) + 首房 N29(1,5, tail=0xFF) 无缝重入 100007763 对战 109014483，
            //    全员上报 C37 后广播 N570 Symbol[230]=1 且不弹 N488 模态框
            framesBySession[leader.Session.Id].Clear();
            framesBySession[mate.Session.Id].Clear();
            byte[] c2069Phase2 = BuildC2069(1, 5);
            byte[] expectedSpawnExt = Client110DungeonPackets.BuildRoomExtensionForSpawn(100, 200, 0, 0);
            var phase2Shift = await SendAsync(leader, 2069, c2069Phase2, 13);
            Check.Equal("Client110BakalAfterMoveMap", phase2Shift.Outcome);
            Check.True(!framesBySession[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode == 588), "Phase 2 shift C2069(1,5) must not trigger raid clear");
            Check.True(!framesBySession[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode == 570), "Phase 2 shift C2069(1,5) must defer N570(Symbol 230=1) until all party members finish C37");
            foreach (var m in new[] { leader, mate })
            {
                var n27 = framesBySession[m.Session.Id].Single(f => f.Class == 0 && f.Opcode == 27).Body;
                Check.Equal((byte)1, n27[0]);
                Check.Equal(Client110DungeonPackets.DirectMoveKeepAllStateMask, n27[1]);
                var p2N29s = framesBySession[m.Session.Id].Where(f => f.Class == 0 && f.Opcode == 29).Select(f => f.Body).ToList();
                Check.Equal(1, p2N29s.Count);
                Check.Equal((byte)0xFF, p2N29s[0][^1]);
                Check.Equal((byte)1, p2N29s[0][31]);
                Check.True(p2N29s[0].AsSpan(13, 18).SequenceEqual(expectedSpawnExt), "Phase2 DirectMove N29 must carry clean spawn RoomExtension");
                Check.True(!framesBySession[m.Session.Id].Any(f => f.Class == 0 && f.Opcode == 30), "Moving member must unlock via C37->N30, not premature N30");
                Check.True(!framesBySession[m.Session.Id].Any(f => f.Class == 0 && f.Opcode == LocalServerNoticePackets.Opcode), "Phase2 shift must not emit modal popup");
            }
            Check.Equal(100007763u, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
            Check.Equal(Client110BakalRaidModule.BakalPalacePhase2MonsterCode, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.Monsters.Single().Code);
            Check.Equal(100007763u, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
            framesBySession[leader.Session.Id].Clear();
            framesBySession[mate.Session.Id].Clear();
            await SendAsync(leader, 37, new byte[8], 14);
            Check.True(!framesBySession[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode == 570),
                "Leader C37 alone must wait for teammate C37 before publishing phase-two N570");
            Check.True(!framesBySession[mate.Session.Id].Any(f => f.Class == 0 && f.Opcode == 570),
                "Mate must not receive premature N570 before finishing (1,5) C37");
            await SendAsync(mate, 37, new byte[8], 15);
            var p2Syms = ParseSymbolsN570(framesBySession[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 570).Body);
            Check.Equal(1u, p2Syms[Client110BakalRaidModule.SymbolBakalPhase]);
            Check.Equal(1u, ParseSymbolsN570(framesBySession[mate.Session.Id].Single(f => f.Class == 0 && f.Opcode == 570).Body)[Client110BakalRaidModule.SymbolBakalPhase]);
            Check.True(!framesBySession[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode == LocalServerNoticePackets.Opcode));
            Check.True(!framesBySession[mate.Session.Id].Any(f => f.Class == 0 && f.Opcode == LocalServerNoticePackets.Opcode));

            // 5) 副本内 C44 喝恢复药水 10 次递减至 0，第 11 次拦截；C41 复活扣币推 N2293.+0x08=7 且不误发 N2299
            for (uint expectedRemain = 9; ; expectedRemain--)
            {
                framesBySession[leader.Session.Id].Clear();
                var drinkRes = await SendAsync(leader, 44, BuildC44(testPotionId), (ushort)(20 + (9 - expectedRemain)));
                Check.Equal("LocalPotionUsed", drinkRes.Outcome);
                var pN2299 = framesBySession[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 2299);
                Check.Equal(expectedRemain, BinaryPrimitives.ReadUInt32LittleEndian(pN2299.Body));
                if (expectedRemain == 0) break;
            }
            framesBySession[leader.Session.Id].Clear();
            var drinkExhausted = await SendAsync(leader, 44, BuildC44(testPotionId), 35);
            Check.Equal("Client110BakalPotionRejected", drinkExhausted.Outcome);
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(framesBySession[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 2299).Body));

            // 队长死亡 + C41 复活 -> N2293.+0x08 降为 7，不误发 N2299
            await SendAsync(leader, 40, new PacketWriter(4).U16(9301).U16(0).Bytes(), 36);
            framesBySession[leader.Session.Id].Clear();
            var revRes = await SendAsync(leader, 41, new PacketWriter(2).U16(9301).Bytes(), 37);
            Check.Equal("LocalRevivalRevived", revRes.Outcome);
            var revN2293 = framesBySession[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 2293);
            Check.Equal(7u, BinaryPrimitives.ReadUInt32LittleEndian(revN2293.Body.AsSpan(1 + 8, 4)));
            Check.True(!framesBySession[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode == 2299), "C41 revive must broadcast N2293.+0x08 instead of N2299");

            // 6) 撤退回营地 -> 队长药水剩余 0 保底回补至 5 并推 N2299(5)
            framesBySession[leader.Session.Id].Clear();
            await SendAsync(leader, 42, [], 38);
            var campN2299 = framesBySession[leader.Session.Id].Last(f => f.Class == 0 && f.Opcode == 2299);
            Check.Equal(5u, BinaryPrimitives.ReadUInt32LittleEndian(campN2299.Body));
        }
        finally
        {
            foreach (var session in sessions)
                await session.DisposeAsync();
        }
    }

    // -------------------------------------------------------------------------
    // Case 22: 110CN 巴卡尔真实门票统计与全团 N585 广播/自动刷新、掉线 N576 先序通知与跨图断线重连 N2 Mode0 + N571/N585 完整快照回归
    // -------------------------------------------------------------------------
    private sealed class StubGiftBoxGrantTicketHandler(Func<RouteContext, ValueTask> onHandle) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            await onHandle(context);
            return new("LocalGiftBoxOpened", "stub");
        }
    }

    private sealed class StubNoopInventoryHandler : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => ValueTask.FromResult(new RouteResult("LocalInventoryMoved", "stub"));
    }

    private static List<(ushort MemberUid, byte ReadyFlag, ushort OwnedCount)> ParseN585Rows(byte[] body)
    {
        Check.True(body.Length >= 4, "N585 body must have 4-byte count header");
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(body);
        Check.Equal(4 + (int)count * 5, body.Length);
        var rows = new List<(ushort, byte, ushort)>((int)count);
        for (int i = 0; i < count; i++)
        {
            int off = 4 + i * 5;
            ushort uid = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(off, 2));
            byte ready = body[off + 2];
            ushort owned = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(off + 3, 2));
            rows.Add((uid, ready, owned));
        }
        return rows;
    }

    private static async Task BakalEntryCostRealInventoryBroadcastN576DisconnectAndReconnectN2SnapshotRegression()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 29, 7, 30, 0, TimeSpan.Zero));
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            Clock: clock,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            CampTeleportMoveCooldownMs: 0,
            EnableRevivalCooldown: false,
            EntryTicketItemId: Client110EndgameEntryCostHelper.BakalEntryTicketItemId,
            EnforceEntryTicket: true);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        await using var partyWorld = new LocalPartyWorld();
        var party = new LocalPartyModule(partyWorld, bakalRaid: coordinator);

        var ticketTemplate = new LocalItemTemplate(
            Client110EndgameEntryCostHelper.BakalEntryTicketItemId,
            LocalItemKind.Stackable,
            121,
            176,
            ushort.MaxValue,
            1000,
            0,
            1,
            0xFFFF,
            SampleHash);
        var templates = new BakalRewardTemplates();
        templates.Add(ticketTemplate);
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));

        var towns = new BakalCampTownRoutes();
        var quests = new EmptyQuestCatalog();
        var kingsRoadRoom = new LocalDungeonRoom(0, 0, 100007410u, [], Gates: 0);
        var kingsRoadDef = new LocalDungeonDefinition(100003160u, 1, 0, 0, 0, kingsRoadRoom)
        {
            Rooms = [kingsRoadRoom],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };
        var dungeons = new SingleBakalDungeonCatalog(kingsRoadDef);

        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        using var entryModule = new LocalEntryModule(new InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);

        var allContexts = new List<RouteContext>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();
        var sessions = new List<GameSession>();
        var storesBySession = new Dictionary<Guid, InMemoryBakalMailStore>();

        LocalAssetsSnapshot BuildAssetsWithTickets(GameSession s, LocalCharacter ch, uint ticketCount)
        {
            var items = ticketCount > 0
                ? ImmutableArray.Create(new LocalItemAsset(
                    Guid.NewGuid(),
                    ticketTemplate,
                    ticketCount,
                    Location: 0,
                    Slot: 121,
                    new LocalItemAttributes(0, 0),
                    ImmutableArray.Create(new byte[119]),
                    ImmutableArray<byte>.Empty))
                : ImmutableArray<LocalItemAsset>.Empty;
            return new LocalAssetsSnapshot(s.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 20, Items = items };
        }

        // C160 模拟开礼盒给操作者背包发放 1 张不灭之火花意志
        var baseRoutes = entryModule.Routes().Concat(
        [
            new KeyValuePair<RouteKey, IFrameHandler>(
                new(TransportKind.Game, PacketDirection.ClientToServer, 1, 160),
                new StubGiftBoxGrantTicketHandler(async ctx =>
                {
                    var acc = ctx.Session.Snapshot.Get<LocalAccountSnapshot>()!;
                    var ch = acc.Selected!;
                    var chan = ctx.Session.Snapshot.Get<LocalChannelState>()!;
                    var peer = ctx.Session.Snapshot.Get<LocalPartyPeerState>()!;
                    var nextAssets = BuildAssetsWithTickets(ctx.Session, ch, ticketCount: 1);
                    storesBySession[ctx.Session.Id].Seed(acc, nextAssets);
                    await ctx.Session.SubmitAsync(new SeedStateCommand(acc, nextAssets, chan, peer));
                })),
            new KeyValuePair<RouteKey, IFrameHandler>(
                new(TransportKind.Game, PacketDirection.ClientToServer, 1, 18),
                new StubNoopInventoryHandler())
        ]);
        var dungeonRoutes = Client110DungeonModule.Routes(baseRoutes, quests);
        var routeMap = Client110BakalRaidModule.Routes(dungeonRoutes, options, coordinator)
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
        var baseProgression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261129, 10000, 8000);
        var baseProfile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], baseProgression, LocalQuestState.Empty, Initialized: true);

        async Task<RouteContext> SpawnAsync(ushort uid, string name, uint ticketCount, uint peerKey, ushort port, ushort area = 1)
        {
            var store = new InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, chain);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChainExecutor(chain);

            var session = new GameSession(65, chain);
            sessions.Add(session);
            storesBySession[session.Id] = store;
            var list = new List<WirePacket>();
            framesBySession[session.Id] = list;

            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, area, 480, 240, 0, 0, SampleHash) { Gameplay = baseProfile };
            var assets = BuildAssetsWithTickets(session, ch, ticketCount);
            var account = new LocalAccountSnapshot($"cloud:{uid}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, area, 480, 240, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false
            };
            var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch,
                new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, port, 1, 1400), 1);
            store.Seed(account, assets);
            await session.SubmitAsync(new SeedStateCommand(account, assets, chan, peerState));

            RouteContext ctx = new(
                session,
                (raw, _) =>
                {
                    list.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return ValueTask.CompletedTask;
                },
                (_, _) => ValueTask.CompletedTask)
            {
                AuthenticatedAccount = account.Account,
                ChannelId = Client110BakalRaidPackets.ChannelId,
                Client110Bridge = true,
                NativeChannelInformation = true,
                NativePartyNotices = true,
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

        void ClearAll()
        {
            foreach (var list in framesBySession.Values) list.Clear();
        }

        ValueTask<RouteResult> DispatchAsync(RouteContext ctx, ushort opcode, byte[] body, ushort seq)
            => routeMap[opcode].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, []),
                ctx, CancellationToken.None);

        static byte[] BuildC10Apply110(ushort leaderUid)
            => new PacketWriter(15).U16(leaderUid).U8(10).U32(100).U32(60000).U32(0).Bytes();
        static byte[] BuildC11Reply(ushort memberUid, bool accepted)
            => accepted
                ? new PacketWriter(7).U16(memberUid).U8(10).U32(0u).Bytes()
                : new PacketWriter(9).U16(memberUid).U8(10).U32(1u).U16(0).Bytes();
        static byte[] BuildC661(uint action, uint uid, uint val)
            => new PacketWriter(12).U32(action).U32(uid).U32(val).Bytes();
        static byte[] BuildC2061(uint dungeonId)
            => new PacketWriter(45).Raw(Make13ByteGarbage(0x61)).I32((int)dungeonId).U32(0).I32(0).I32(0).I32(100).I32(200).I32(0).I32(0).Bytes();

        try
        {
            // [1] 成员 A 持有 2 张不灭之火花意志，成员 B 持有 0 张
            var pA = await SpawnAsync(9201, "TicketLead", ticketCount: 2, peerKey: 5201u, port: 19201);
            var pB = await SpawnAsync(9202, "TicketMate", ticketCount: 0, peerKey: 5202u, port: 19202, area: 0);

            // A 建团 -> 立刻收到真实门票 N585 [(9201, ready=1, owned=2)]
            var createRes = await DispatchAsync(pA, Client110BakalRaidPackets.CreateOpcode, BuildC656(8, "TicketPanelTest"), 1);
            Check.Equal("Client110BakalRaidCreated", createRes.Outcome);
            uint raidId = coordinator.TryGetRaidId(pA.Session.Id)!.Value;
            var createRows = ParseN585Rows(framesBySession[pA.Session.Id].Last(f => f.Class == 0 && f.Opcode == 585).Body);
            Check.Equal(1, createRows.Count);
            Check.Equal((ushort)9201, createRows[0].MemberUid);
            Check.Equal((byte)1, createRows[0].ReadyFlag);
            Check.Equal((ushort)2, createRows[0].OwnedCount);

            ClearAll();
            var unspecificCost = await DispatchAsync(pB, 650, [0], 80);
            Check.Equal("Client110BakalCostsPreview", unspecificCost.Outcome);
            Check.True(framesBySession[pB.Session.Id].All(f => f.Opcode != 585));
            ClearAll();
            await DispatchAsync(pB, 1353, new PacketWriter(5).U8(1).U32(raidId).Bytes(), 81);
            Check.True(!framesBySession[pB.Session.Id].Any(f => f.Class == 1 && f.Opcode == 1353));
            await DispatchAsync(pB, 650, [0], 82);
            var preview = framesBySession[pB.Session.Id].Where(f => f.Opcode is 650 or 585).ToArray();
            Check.Equal(2, preview.Length);
            Check.Equal((ushort)650, preview[0].Opcode);
            Check.True(preview[0].Body.AsSpan().SequenceEqual(new byte[]{1}));
            Check.Equal((ushort)585, preview[1].Opcode);
            Check.Equal(((ushort)9201, (byte)1, (ushort)2), ParseN585Rows(preview[1].Body).Single());
            Check.True(!framesBySession[pA.Session.Id].Any(f => f.Opcode == 585));

            ValueTask<RouteResult> PreviewApplicant()
                => party.HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 10, 83,
                    false, new PacketWriter(13).U16(9202).U8(15).U32(0).U16(0).U32(0).Bytes(), []),
                    null, pA, CancellationToken.None);

            Check.Equal("LocalNearbyMenuRejected", (await PreviewApplicant()).Outcome);
            // B 申请并由 A 批准入团 -> A 和 B 同时收到全团最新 N585：A(1,2) + B(0,0)
            ClearAll();
            await DispatchAsync(pB, LocalRaidRecruitPackets.ApplyOpcode, BuildC10Apply110(9201), 2);
            ClearAll();
            Check.Equal("LocalNearbyMenuQueued", (await PreviewApplicant()).Outcome);
            Check.True(framesBySession[pA.Session.Id].Any(f => f is { Class: 0, Opcode: 7 } && f.Body[2] == 15));
            Check.Equal(0, framesBySession[pB.Session.Id].Count);
            ClearAll();
            var approveRes = await DispatchAsync(pA, LocalRaidRecruitPackets.ReplyOpcode, BuildC11Reply(9202, accepted: true), 3);
            Check.Equal("Client110BakalApproved", approveRes.Outcome);

            foreach (var member in new[] { pA, pB })
            {
                var n585 = framesBySession[member.Session.Id].LastOrDefault(f => f.Class == 0 && f.Opcode == 585);
                Check.True(n585 is not null, $"Member {member.Session.Id} must receive N585 on recruit approve");
                var rows = ParseN585Rows(n585!.Body);
                Check.Equal(2, rows.Count);
                Check.Equal(((ushort)9201, (byte)1, (ushort)2), rows[0]);
                Check.Equal(((ushort)9202, (byte)0, (ushort)0), rows[1]);
            }

            // [2] A 发 C650 查询门票 -> 全团（含 B）均收到最新 N585 广播
            ClearAll();
            var costRes = await DispatchAsync(pA, Client110BakalRaidPackets.EntryCostOpcode, [0], 4);
            Check.Equal("Client110BakalCosts", costRes.Outcome);
            Check.True(framesBySession[pA.Session.Id].Any(f => f.Class == 0 && f.Opcode == 585), "C650 caller must receive N585");
            Check.True(framesBySession[pB.Session.Id].Any(f => f.Class == 0 && f.Opcode == 585), "C650 must broadcast N585 to all raid peers");

            // [3] B 在招募期开礼盒(C160)获得 1 张门票 -> 自动向全团广播 N585 [(9201,1,2), (9202,1,1)]
            ClearAll();
            await DispatchAsync(pB, 160, [0], 5);
            foreach (var member in new[] { pA, pB })
            {
                var n585 = framesBySession[member.Session.Id].LastOrDefault(f => f.Class == 0 && f.Opcode == 585);
                Check.True(n585 is not null, "Opening ticket gift box in recruiting raid must auto-broadcast N585 to whole raid");
                var rows = ParseN585Rows(n585!.Body);
                Check.Equal(2, rows.Count);
                Check.Equal(((ushort)9201, (byte)1, (ushort)2), rows[0]);
                Check.Equal(((ushort)9202, (byte)1, (ushort)1), rows[1]);
            }

            // 再次做无门票变化的背包移动(C18) -> 精确去重，不重复刷 N585
            ClearAll();
            await DispatchAsync(pB, 18, [0], 6);
            Check.True(!framesBySession[pA.Session.Id].Any(f => f.Class == 0 && f.Opcode == 585), "Noop inventory move must not spam duplicate N585");
            Check.True(!framesBySession[pB.Session.Id].Any(f => f.Class == 0 && f.Opcode == 585), "Noop inventory move must not spam duplicate N585");

            // [4] 分队到红队并开团(C658) -> 进入副本 100003160 作战
            await DispatchAsync(pA, Client110BakalRaidPackets.ManagerOpcode, BuildC661(1, 9201, 1), 7);
            await DispatchAsync(pA, Client110BakalRaidPackets.ManagerOpcode, BuildC661(1, 9202, 1), 8);
            ClearAll();
            var startRes = await DispatchAsync(pA, Client110BakalRaidPackets.StartOpcode, [], 9);
            Check.Equal("Client110BakalRaidStarted", startRes.Outcome);
            Check.True(framesBySession[pA.Session.Id].Any(f => f.Class == 0 && f.Opcode == 585), "Start raid must include N585");
            Check.True(framesBySession[pB.Session.Id].Any(f => f.Class == 0 && f.Opcode == 585), "Start raid must broadcast N585 to teammates");

            var enterRes = await DispatchAsync(pA, Client110BakalRaidPackets.DungeonDirectMoveOpcode, BuildC2061(100003160), 10);
            Check.Equal("Client110BakalDirectMoveAccepted", enterRes.Outcome);
            Check.Equal(100003160u, pA.Session.Snapshot.Get<LocalDungeonState>()?.Definition?.Id);

            // [5] 副本作战中 B 掉线 -> 战斗中的 A 必须先收到 N576(9202, 0)，再收到 N578(Members) 和 N585
            ClearAll();
            await coordinator.ClosedAsync(pB.Session, allContexts, CancellationToken.None);
            allContexts.Remove(pB);

            var aDiscFrames = framesBySession[pA.Session.Id];
            int idxN576 = aDiscFrames.FindIndex(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.MemberStateNoticeOpcode);
            int idxN578 = aDiscFrames.FindIndex(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.RaidChangedNoticeOpcode);
            int idxN585 = aDiscFrames.FindIndex(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.CostInfoNoticeOpcode);
            Check.True(idxN576 >= 0, "Disconnect must emit N576(RAID_MEMBER_STATE) to remaining teammates");
            Check.True(idxN578 > idxN576, "N576(uid, 0) MUST precede N578(Members) so DNF.exe 0x39a7f20 finds uid in [g_RaidMgr+0x38]");
            Check.True(idxN585 > idxN578, "Disconnect must refresh N585 after N578");
            Check.Equal(3, aDiscFrames[idxN576].Body.Length);
            Check.Equal((ushort)9202, BinaryPrimitives.ReadUInt16LittleEndian(aDiscFrames[idxN576].Body.AsSpan(0, 2)));
            Check.Equal(Client110BakalRaidPackets.MemberStateDisconnected, aDiscFrames[idxN576].Body[2]);

            // [6] A 仍在副本 100003160 内作战期间，B 用新会话发 C660 断线重连：
            //   - B 必须先收到副本中 A 的 N2 Mode0（严禁 PeerMode1），再收 N578(Created) + N571(含 100003160) + N585(双人 ready=1)
            //   - 仍在副本内的 A 必须先收到重连者 B 的 N2 Mode0，再收 N578(Members) + N585
            var pBReconnected = await SpawnAsync(9202, "TicketMate", ticketCount: 0, peerKey: 5203u, port: 19203);
            ClearAll();
            var rejoinRes = await DispatchAsync(pBReconnected, Client110BakalRaidPackets.RejoinOpcode, new PacketWriter(4).U32(raidId).Bytes(), 11);
            Check.Equal("Client110BakalRejoined", rejoinRes.Outcome);

            var bFrames = framesBySession[pBReconnected.Session.Id];
            int bIdxMode0 = bFrames.FindIndex(f => f.Class == 0 && f.Opcode == LocalEntryPackets.RosterOpcode && f.Body.Length > 0 && f.Body[0] == 0);
            int bIdxN578 = bFrames.FindIndex(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.RaidChangedNoticeOpcode);
            int bIdxN571 = bFrames.FindIndex(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.ParticipationNoticeOpcode);
            int bIdxN585 = bFrames.FindIndex(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.CostInfoNoticeOpcode);
            Check.True(bIdxMode0 >= 0, "Reconnected member MUST receive N2 Mode0 of in-dungeon teammate A");
            Check.True(bIdxN578 > bIdxMode0, "Reconnected member MUST receive teammate N2 Mode0 BEFORE N578");
            Check.True(bIdxN571 > bIdxN578, "Reconnected snapshot MUST include N571 active dungeon participation");
            Check.True(bIdxN585 > bIdxN578, "Reconnected snapshot MUST include N585 ticket statuses");
            Check.True(!bFrames.Any(f => f.Class == 0 && f.Opcode == LocalEntryPackets.RosterOpcode && f.Body.Length > 0 && f.Body[0] == 1),
                "Reconnected member in camp MUST NOT receive Peer N2 Mode1");
            var bRejoinCosts = ParseN585Rows(bFrames[bIdxN585].Body);
            Check.Equal(2, bRejoinCosts.Count);
            Check.True(bRejoinCosts.All(r => r.ReadyFlag == 1), "Active raid reconnect N585 must show all members ready=1");

            var aRejoinFrames = framesBySession[pA.Session.Id];
            int aIdxMode0 = aRejoinFrames.FindIndex(f => f.Class == 0 && f.Opcode == LocalEntryPackets.RosterOpcode && f.Body.Length > 0 && f.Body[0] == 0);
            int aIdxN578 = aRejoinFrames.FindIndex(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.RaidChangedNoticeOpcode);
            int aIdxN585 = aRejoinFrames.FindIndex(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.CostInfoNoticeOpcode);
            Check.True(aIdxMode0 >= 0, "In-dungeon teammate A MUST receive reconnected member B's N2 Mode0");
            Check.True(aIdxN578 > aIdxMode0, "In-dungeon teammate A MUST receive reconnected B's N2 Mode0 BEFORE N578");
            Check.True(aIdxN585 > aIdxN578, "In-dungeon teammate A MUST receive updated N585 after B reconnects");

            // [7] 重连后发 C2120 面板刷新 -> 同样先补全团 N2 Mode0，再发 N577 + N578 + N571 + N585
            ClearAll();
            var refreshRes = await DispatchAsync(pBReconnected, Client110BakalRaidPackets.RefreshQueryOpcode, [0], 12);
            Check.Equal("Client110BakalRefreshed", refreshRes.Outcome);
            var refFrames = framesBySession[pBReconnected.Session.Id];
            int rIdxMode0 = refFrames.FindIndex(f => f.Class == 0 && f.Opcode == LocalEntryPackets.RosterOpcode && f.Body.Length > 0 && f.Body[0] == 0);
            int rIdxN578 = refFrames.FindIndex(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.RaidChangedNoticeOpcode);
            int rIdxN571 = refFrames.FindIndex(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.ParticipationNoticeOpcode);
            int rIdxN585 = refFrames.FindIndex(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.CostInfoNoticeOpcode);
            Check.True(rIdxMode0 >= 0 && rIdxN578 > rIdxMode0, "C2120 refresh must emit teammate N2 Mode0 before N578");
            Check.True(rIdxN571 > rIdxN578 && rIdxN585 > rIdxN578, "C2120 refresh in running raid must emit N571 and N585");
        }
        finally
        {
            foreach (var session in sessions)
                await session.DisposeAsync();
        }
    }

    // -------------------------------------------------------------------------
    // Case 23: 本轮 5 项回归（钢铁龙战车占格锁与 C2070(flag=0) 残血推进/解阻挡、正殿首进强制(1,1)过场动画、
    //          默认关闭复活币冷却、110CN 16B C44 Client110PotionUsed 扣减 N2299、无 LocalPartyWorld 共享 RunId 全队团灭才回基地）
    // -------------------------------------------------------------------------
    private sealed class StubClient110PotionHandler : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => ValueTask.FromResult(new RouteResult("Client110PotionUsed", "stub-110cn-potion"));
    }

    private static async Task BakalFiveFixesChariotPalaceRevivePotionAndSharedPartyDeathRegression()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 29, 3, 0, 0, TimeSpan.Zero));
        long revivalTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        long freq = System.Diagnostics.Stopwatch.Frequency;
        var towns = new BakalCampTownRoutes();
        var quests = new EmptyQuestCatalog();

        // 1) 爆龙王御道 (100003160)：(0,0)=slot22(100007497) -> (1,0)=slot21(100007498) -> (2,0)=slot20(100007499) -> (3,0)=slot19(100007500)
        var r22 = new LocalDungeonRoom(0, 0, 100007497u, [], Gates: 1); // 右门
        var r21 = new LocalDungeonRoom(1, 0, 100007498u, [], Gates: 5); // 左右门
        var r20 = new LocalDungeonRoom(2, 0, 100007499u, [], Gates: 5); // 左右门
        var r19 = new LocalDungeonRoom(3, 0, 100007500u, [], Gates: 4); // 左门
        var roadDef = new LocalDungeonDefinition(100003160u, 3, 0, 3, 0, r22)
        {
            Rooms = [r22, r21, r20, r19],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };

        // 2) 巴卡尔正殿 (100003149)：(1,1) 王座 + (2,1) 东侧外围格
        var throneRoom = new LocalDungeonRoom(1, 1, 100007434u, [new LocalDungeonMonster(109014482u, 140, Type: 3, BlocksRoom: true)], Gates: 1);
        var eastRoom = new LocalDungeonRoom(2, 1, 100007435u, [], Gates: 4);
        var palaceDef = new LocalDungeonDefinition(100003149u, 1, 1, 1, 1, throneRoom)
        {
            Rooms = [throneRoom, eastRoom],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0,
            IndividualMapMovement = true
        };

        var dungeons = new MultiBakalDungeonCatalog([roadDef, palaceDef]);
        var templates = new BakalRewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);

        // 验证默认配置 EnableRevivalCooldown == false
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            Clock: clock,
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            CampTeleportMoveCooldownMs: 0);
        Check.True(!options.EnableRevivalCooldown, "Default Client110BakalRaidOptions.EnableRevivalCooldown must be false");

        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        using var entryModule = new LocalEntryModule(new InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);
        var baseRoutes = entryModule.Routes()
            .Concat([new KeyValuePair<RouteKey, IFrameHandler>(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 44), new StubClient110PotionHandler())]);
        var innerRoutes = Client110DungeonModule.Routes(baseRoutes, quests);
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
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261129, 10000, 8000);
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], progression, LocalQuestState.Empty, Initialized: true);

        var allContexts = new List<RouteContext>();
        var sessions = new List<GameSession>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();

        async Task<RouteContext> SpawnAsync(ushort uid, string name, uint peerKey, ushort port)
        {
            var store = new InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, chain);
            chain = new LocalMailboxPresentationExecutor(chain);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain, clock: () => revivalTicks);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChainExecutor(chain);

            var session = new GameSession(65, chain);
            sessions.Add(session);
            var list = new List<WirePacket>();
            framesBySession[session.Id] = list;

            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 2, 562, 234, 0, 0, SampleHash) { Gameplay = profile };
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 20 };
            var account = new LocalAccountSnapshot($"cloud:{uid}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 2, 562, 234, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false
            };
            var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch,
                new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, port, 1, 1400), 1);
            store.Seed(account, assets);
            await session.SubmitAsync(new SeedStateCommand(account, assets, chan, peerState));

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
        {
            var pkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []);
            return await bakalRoutes[op].HandleAsync(pkt, ctx, CancellationToken.None);
        }

        static byte[] BuildC10Apply(ushort leaderUid)
            => new PacketWriter(15).U16(leaderUid).U8(10).U32(100).U32(60000).U32(0).Bytes();
        static byte[] BuildC11Approve(ushort memberUid)
            => new PacketWriter(7).U16(memberUid).U8(10).U32(0u).Bytes();
        static byte[] BuildC661(uint action, uint uid, uint val)
            => new PacketWriter(12).U32(action).U32(uid).U32(val).Bytes();
        static byte[] BuildC2061(uint dungeonId, int roomX, int roomY)
            => new PacketWriter(45).Raw(Make13ByteGarbage(0x61)).I32((int)dungeonId).U32(0).I32(roomX).I32(roomY).I32(100).I32(200).I32(0).I32(0).Bytes();
        static byte[] BuildC45(byte x, byte y)
        {
            var b = new byte[118];
            b[0] = x;
            b[1] = y;
            return b;
        }
        static byte[] BuildC2070(byte flag, uint loc, uint hp)
            => new PacketWriter(23).Raw(new byte[13]).U8(flag).U32(loc).U32(hp).U8(4).Bytes();
        static byte[] BuildPadded16ByteC44(uint templateId)
            => new PacketWriter(16).U16(0).U8(0).U32(1).U32(templateId).U32(0).U8(0).Bytes();
        static List<(uint MonsterType, uint LocationId, uint ObjectState, uint HpPer10000)> ParseN2294(byte[] body)
        {
            var list = new List<(uint, uint, uint, uint)>();
            byte count = body[0];
            int off = 1;
            for (int i = 0; i < count; i++)
            {
                uint monType = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(off, 4));
                uint loc = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(off + 4, 4));
                uint state = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(off + 8, 4));
                uint hp = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(off + 12, 4));
                list.Add((monType, loc, state, hp));
                off += 19;
            }
            return list;
        }

        try
        {
            var leader = await SpawnAsync(9401, "FixLeader", 9401u, 19401);
            var mate = await SpawnAsync(9402, "FixMate", 9402u, 19402);

            await SendAsync(leader, 656, BuildC656(8, "FiveFixesRaid", hard: 0), 1);
            await SendAsync(mate, 10, BuildC10Apply(9401), 2);
            await SendAsync(leader, 11, BuildC11Approve(9402), 3);
            await SendAsync(leader, 661, BuildC661(0, 9401, 1), 4);
            await SendAsync(leader, 661, BuildC661(0, 9402, 1), 5);
            await SendAsync(leader, 658, new byte[4], 6);

            // [Fix 1] 刷出红路钢铁龙战车到格 19(100007500) -> 进房占格后推进定时器不逃跑 ->
            //         C2070(flag=1, hp=4200) 改 ObjectState=2 后再收 C2070(flag=0, hp=3100) 突破推进至格 20 并保留 3100 残血、自动解除格 19 房间阻挡
            clock.AdvanceSeconds(100);
            await coordinator.AdvanceInvaderWavesAsync(leader, 7, CancellationToken.None);

            // 队长带队直接进爆龙王御道 (3,0)=格 19(100007500)
            var enterRoad = await SendAsync(leader, 2061, BuildC2061(100003160u, 3, 0), 8);
            Check.Equal("Client110BakalDirectMoveAccepted", enterRoad.Outcome);
            var roadRun = leader.Session.Snapshot.Get<LocalDungeonState>()!;
            Check.Equal(100007500u, roadRun.Room!.MapId);
            Check.True(roadRun.Room!.Monsters.Any(m => m.Code == 109014479u), "Chariot 109014479 must spawn in slot 19");
            await SendAsync(leader, 37, new byte[8], 9);
            await SendAsync(mate, 37, new byte[8], 10);

            // 对战期间推进 120s：双重占格锁必须冻结战车留在格 19，严禁逃跑
            framesBySession[leader.Session.Id].Clear();
            clock.AdvanceSeconds(120);
            await coordinator.AdvanceInvaderWavesAsync(leader, 11, CancellationToken.None);
            bool chariotMovedAway = framesBySession[leader.Session.Id]
                .Where(f => f.Class == 0 && f.Opcode == 2294)
                .SelectMany(f => ParseN2294(f.Body))
                .Any(m => m.LocationId == 20u && m.MonsterType == 13u);
            Check.True(!chariotMovedAway, "Chariot MUST NOT leave slot 19 while party is actively fighting inside slot 19");

            // C2070(flag=1, loc=19, hp=4200) 常规残血上报（ObjectState -> 2），然后 C2070(flag=0, loc=19, hp=3100) 突破防线
            var hpNormal = await SendAsync(leader, 2070, BuildC2070(1, 19u, 4200u), 12);
            Check.Equal("Client110BakalHpReported", hpNormal.Outcome);

            framesBySession[leader.Session.Id].Clear();
            var retreatRes = await SendAsync(leader, 2070, BuildC2070(0, 19u, 3100u), 13);
            Check.Equal("Client110BakalInvaderRetreated", retreatRes.Outcome);
            var retreatN2294 = framesBySession[leader.Session.Id]
                .Where(f => f.Class == 0 && f.Opcode == 2294)
                .SelectMany(f => ParseN2294(f.Body))
                .ToList();
            Check.True(retreatN2294.Any(m => m.LocationId == 19u && m.MonsterType == 0u && m.HpPer10000 == 0u), "Slot 19 must clear on C2070(flag=0)");
            Check.True(retreatN2294.Any(m => m.LocationId == 20u && m.MonsterType == 13u && m.HpPer10000 == 3100u), "Slot 20 must inherit remaining HP 3100");
            Check.True(leader.Session.Snapshot.Get<LocalDungeonState>()!.ClearedRooms.Contains((3, 0)), "Slot 19 room must be unblocked in ClearedRooms");
            Check.True(mate.Session.Snapshot.Get<LocalDungeonState>()!.ClearedRooms.Contains((3, 0)), "Teammate slot 19 room must also be unblocked");

            // 队长现在可以立刻向左穿门进入格 20 (2,0)，且格 20 动态注入战车 109014479
            await SendAsync(leader, 45, BuildC45(2, 0), 14);
            Check.Equal((byte)2, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            Check.True(leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.Monsters.Any(m => m.Code == 109014479u),
                "Chasing into slot 20 must spawn chariot entity even after HP refresh/retreat");

            // [Fix 2] 进巴卡尔正殿带右下角坐标 (2,1) -> 强制全队落地 (1,1) 首进王座演出图 100007529
            var enterPalace = await SendAsync(leader, 2061, BuildC2061(100003149u, 2, 1), 15);
            Check.Equal("Client110BakalDirectMoveAccepted", enterPalace.Outcome);
            Check.Equal((byte)1, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            Check.Equal((byte)1, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.Y);
            Check.Equal(Client110BakalRaidModule.BakalPalaceFirstEnterMapId, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
            Check.Equal((byte)1, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            Check.Equal((byte)1, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.Y);
            Check.Equal(Client110BakalRaidModule.BakalPalaceFirstEnterMapId, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
            await SendAsync(leader, 37, new byte[8], 16);
            await SendAsync(mate, 37, new byte[8], 17);

            // [Fix 3] 默认无复活币冷却：阵亡后 1 秒发 C41 立刻成功复活
            await SendAsync(leader, 40, new PacketWriter(4).U16(9401).U16(0).Bytes(), 18);
            clock.AdvanceSeconds(1);
            revivalTicks += freq;
            var fastRevive = await SendAsync(leader, 41, new PacketWriter(2).U16(9401).Bytes(), 19);
            Check.Equal("LocalRevivalRevived", fastRevive.Outcome);

            // [Fix 4] 16B 零填充 C44 喝 490703929（雷米的祝福），内层返回 Client110PotionUsed -> 扣减次数并推送 N2299(9..0)，第 11 次拒绝
            for (uint expected = 9; ; expected--)
            {
                framesBySession[leader.Session.Id].Clear();
                var pRes = await SendAsync(leader, 44, BuildPadded16ByteC44(490703929u), (ushort)(20 + (9 - expected)));
                Check.Equal("Client110PotionUsed", pRes.Outcome);
                var n2299 = framesBySession[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 2299);
                Check.Equal(expected, BinaryPrimitives.ReadUInt32LittleEndian(n2299.Body));
                if (expected == 0) break;
            }
            framesBySession[leader.Session.Id].Clear();
            var pRejected = await SendAsync(leader, 44, BuildPadded16ByteC44(490703929u), 35);
            Check.Equal("Client110BakalPotionRejected", pRejected.Outcome);
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(framesBySession[leader.Session.Id].Single(f => f.Class == 0 && f.Opcode == 2299).Body));

            // [Fix 5] 无 LocalPartyWorld 的巴卡尔 2 人共享 RunId 团灭判定：
            //   - 队长阵亡满 10 秒但队友仍存活 -> 队长留在副本观战，绝不踢回基地
            //   - 队友随后阵亡但仅 5 秒 -> 依然不触发团灭，全队留在副本
            //   - 推进至全员满 10 秒 -> 全队同步退出副本回到基地
            Guid sharedRunId = leader.Session.Snapshot.Get<LocalDungeonState>()!.RunId;
            Check.Equal(sharedRunId, mate.Session.Snapshot.Get<LocalDungeonState>()!.RunId);
            Check.True(LocalDeathLifecycle.HasSharedPartyRunPeers(null, leader, sharedRunId),
                "Bakal raid co-op members sharing RunId MUST be recognized as shared party peers even without LocalPartyWorld");

            await SendAsync(leader, 40, new PacketWriter(4).U16(9401).U16(0).Bytes(), 36);
            var leaderDeath = leader.Session.Snapshot.Get<LocalDungeonState>()!.Death!;
            revivalTicks = leaderDeath.Started + 15L * freq;

            bool expiredWhileMateAlive = await LocalDeathLifecycle.TryExpireSharedPartyDeathAsync(
                null, leader, sharedRunId, revivalTicks, freq, CancellationToken.None);
            Check.True(!expiredWhileMateAlive, "Leader dead >10s MUST NOT return to camp while teammate is alive");
            Check.Equal(LocalDungeonPhase.Ready, leader.Session.Snapshot.Get<LocalDungeonState>()!.Phase);

            await SendAsync(mate, 40, new PacketWriter(4).U16(9402).U16(0).Bytes(), 37);
            var mateDeath = mate.Session.Snapshot.Get<LocalDungeonState>()!.Death!;
            revivalTicks = mateDeath.Started + 5L * freq;
            bool expiredWhileMateCounting = await LocalDeathLifecycle.TryExpireSharedPartyDeathAsync(
                null, leader, sharedRunId, revivalTicks, freq, CancellationToken.None);
            Check.True(!expiredWhileMateCounting, "Party MUST NOT wipe before the last dead teammate's 10s countdown expires");
            Check.Equal(LocalDungeonPhase.Ready, leader.Session.Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.Equal(LocalDungeonPhase.Ready, mate.Session.Snapshot.Get<LocalDungeonState>()!.Phase);

            revivalTicks = Math.Max(leaderDeath.Started + 15L * freq, mateDeath.Started + 15L * freq);
            framesBySession[leader.Session.Id].Clear();
            framesBySession[mate.Session.Id].Clear();
            bool wiped = await LocalDeathLifecycle.TryExpireSharedPartyDeathAsync(
                null, leader, sharedRunId, revivalTicks, freq, CancellationToken.None);
            Check.True(wiped, "Party MUST return to camp together once all teammates are dead and expired");
            Check.Equal(LocalDungeonPhase.Idle, leader.Session.Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.Equal(LocalDungeonPhase.Idle, mate.Session.Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.True(framesBySession[leader.Session.Id].Count > 0, "Leader must receive wipe return frames");
            Check.True(framesBySession[mate.Session.Id].Count > 0, "Teammate must receive wipe return frames");
            foreach (var member in new[] { leader, mate })
                Check.True(!framesBySession[member.Session.Id].Any(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 0),
                    "Bakal shared wipe must preserve each member's ordinary bag");
        }
        finally
        {
            foreach (var session in sessions)
                await session.DisposeAsync();
        }
    }

    // -------------------------------------------------------------------------
    // Case 24: 非队长战况表/Boss血条根因回归：
    //   1) N2 Mode0 尾部 0x43073ed -> Set4b4 必须写入 character.ServerGroup(=1)，匹配 N578 MatchRaw04(=1)；
    //   2) 特殊频道 83 两次 C120（Loading Ready=false -> Ready=true）仅在 Ready=true 时触发断线重连恢复，
    //      按 N578(0) -> N2309(0) -> N574(2) 下发且真正提交 Area 2 落盘；
    //   3) C121 委任出的非 slot0 小队长可正常使用 C2071 支援技能，交出队长的原 slot0 队员被正确拒绝。
    // -------------------------------------------------------------------------
    private static async Task BakalMemberClaimMode0ServerGroupTwoPhaseC120ReconnectN2309AndDelegatedLeaderRegression()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 29, 12, 30, 0, TimeSpan.Zero));
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            Clock: clock,
            UseAuthenticInitialConsumables: false,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            CampTeleportMoveCooldownMs: 0,
            EnableRevivalCooldown: false);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);

        var templates = new BakalRewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));

        var towns = new BakalCampTownRoutes();
        var quests = new EmptyQuestCatalog();
        var kingsRoadRoom = new LocalDungeonRoom(0, 0, 100007410u, [], Gates: 0);
        var kingsRoadDef = new LocalDungeonDefinition(100003160u, 1, 0, 0, 0, kingsRoadRoom)
        {
            Rooms = [kingsRoadRoom],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };
        var dungeons = new SingleBakalDungeonCatalog(kingsRoadDef);

        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        using var entryModule = new LocalEntryModule(new InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);
        var dungeonRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        var routeMap = Client110BakalRaidModule.Routes(dungeonRoutes, options, coordinator)
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        var allContexts = new List<RouteContext>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();
        var sessions = new List<GameSession>();

        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var baseProgression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261129, 10000, 8000);
        var baseProfile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], baseProgression, LocalQuestState.Empty, Initialized: true);

        async Task<RouteContext> SpawnAsync(ushort uid, string name, uint peerKey, ushort port, bool specialLobbyReady = true)
        {
            var store = new InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChainExecutor(chain);

            var session = new GameSession(65, chain);
            sessions.Add(session);
            var list = new List<WirePacket>();
            framesBySession[session.Id] = list;

            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 1, 480, 240, 0, 0, SampleHash) { Gameplay = baseProfile };
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 20 };
            var account = new LocalAccountSnapshot($"cloud:{uid}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: specialLobbyReady, Position: new LocalTownPoint(152, 1, 480, 240, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = !specialLobbyReady
            };
            var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch,
                new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, port, 1, 1400), 1);
            store.Seed(account, assets);
            await session.SubmitAsync(new SeedStateCommand(account, assets, chan, peerState));

            RouteContext ctx = new(
                session,
                (raw, _) =>
                {
                    list.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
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

        void ClearAll()
        {
            foreach (var list in framesBySession.Values) list.Clear();
        }

        ValueTask<RouteResult> DispatchAsync(RouteContext ctx, ushort opcode, byte[] body, ushort seq)
            => routeMap[opcode].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, []),
                ctx, CancellationToken.None);

        static byte[] BuildC10Apply110(ushort leaderUid)
            => new PacketWriter(15).U16(leaderUid).U8(10).U32(100).U32(60000).U32(0).Bytes();
        static byte[] BuildC11Accept(ushort memberUid)
            => new PacketWriter(7).U16(memberUid).U8(10).U32(0u).Bytes();
        static byte[] BuildC661(uint action, uint uid, uint val)
            => new PacketWriter(12).U32(action).U32(uid).U32(val).Bytes();
        static byte[] BuildC2071(uint buffId)
            => new PacketWriter(17).Raw(Make13ByteGarbage(0x71)).U32(buffId).Bytes();

        try
        {
            // 红队: pA (团长)；黄队: pB (slot=0 原队长), pC (slot=1 队员)
            var pA = await SpawnAsync(9501, "RedLead", 5501u, 19501);
            var pB = await SpawnAsync(9502, "YellowOld", 5502u, 19502);
            var pC = await SpawnAsync(9503, "YellowNew", 5503u, 19503);

            Check.Equal("Client110BakalRaidCreated",
                (await DispatchAsync(pA, Client110BakalRaidPackets.CreateOpcode, BuildC656(8, "ClaimAndLeaderTest"), 1)).Outcome);

            // [1] 招募审批入团 -> 下发给新队员的 N2 Mode0 尾部 0x43073ed (倒数第 26 字节) 必须等于 DefaultServerGroup(1)
            await DispatchAsync(pB, LocalRaidRecruitPackets.ApplyOpcode, BuildC10Apply110(9501), 2);
            ClearAll();
            Check.Equal("Client110BakalApproved",
                (await DispatchAsync(pA, LocalRaidRecruitPackets.ReplyOpcode, BuildC11Accept(9502), 3)).Outcome);
            var bRecruitMode0 = framesBySession[pB.Session.Id]
                .FirstOrDefault(f => f.Class == 0 && f.Opcode == LocalEntryPackets.RosterOpcode && f.Body.Length > 30 && f.Body[0] == 0);
            Check.True(bRecruitMode0 is not null, "Approved recruit must receive N2 Mode0");
            Check.Equal((byte)Client110ChannelDirectoryPackets.DefaultServerGroup, bRecruitMode0!.Body[3]);
            Check.Equal((byte)Client110ChannelDirectoryPackets.DefaultServerGroup, bRecruitMode0.Body[bRecruitMode0.Body.Length - 26]);

            await DispatchAsync(pC, LocalRaidRecruitPackets.ApplyOpcode, BuildC10Apply110(9501), 4);
            Check.Equal("Client110BakalApproved",
                (await DispatchAsync(pA, LocalRaidRecruitPackets.ReplyOpcode, BuildC11Accept(9503), 5)).Outcome);

            // 分队：pA -> 红队(1)，pB/pC -> 黄队(2) 并开团
            await DispatchAsync(pA, Client110BakalRaidPackets.ManagerOpcode, BuildC661(1, 9501, 1), 6);
            await DispatchAsync(pA, Client110BakalRaidPackets.ManagerOpcode, BuildC661(1, 9502, 2), 7);
            await DispatchAsync(pA, Client110BakalRaidPackets.ManagerOpcode, BuildC661(1, 9503, 2), 8);
            Check.Equal("Client110BakalRaidStarted",
                (await DispatchAsync(pA, Client110BakalRaidPackets.StartOpcode, [], 9)).Outcome);

            // [2] 模拟 pB 掉线后在特殊频道 83 经历两次 C120（Loading Ready=false -> Ready=true）
            await coordinator.ClosedAsync(pB.Session, allContexts, CancellationToken.None);
            allContexts.Remove(pB);

            var pBReconnected = await SpawnAsync(9502, "YellowOld", 5504u, 19504, specialLobbyReady: false);
            ClearAll();
            await coordinator.HandleTownEntrySyncAsync(sequence: 10, pBReconnected, CancellationToken.None);
            Check.True(coordinator.TryGetRaidId(pBReconnected.Session.Id) is null,
                "First C120 (SpecialLobby Ready=false) MUST NOT consume disconnected slot prematurely");
            Check.True(!framesBySession[pBReconnected.Session.Id].Any(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.RaidChangedNoticeOpcode),
                "First C120 (SpecialLobby Ready=false) MUST NOT emit N578 reconnect snapshot");

            // 切到第 2 次 C120 (SpecialLobby Ready=true) -> 完整恢复 + N578(0)->N2309(0)->N574(2) + Area 2 落盘
            var readyAcc = pBReconnected.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var readyAssets = pBReconnected.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
            var readyPeer = pBReconnected.Session.Snapshot.Get<LocalPartyPeerState>()!;
            var readyChan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 1, 480, 240, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false
            };
            await pBReconnected.Session.SubmitAsync(new SeedStateCommand(readyAcc, readyAssets, readyChan, readyPeer));

            ClearAll();
            await coordinator.HandleTownEntrySyncAsync(sequence: 11, pBReconnected, CancellationToken.None);
            Check.True(coordinator.TryGetRaidId(pBReconnected.Session.Id) is not null,
                "Second C120 (SpecialLobby Ready=true) MUST restore disconnected raid member");

            var reconFrames = framesBySession[pBReconnected.Session.Id];
            int idxMode0 = reconFrames.FindIndex(f => f.Class == 0 && f.Opcode == LocalEntryPackets.RosterOpcode && f.Body.Length > 30 && f.Body[0] == 0);
            int idxN578 = reconFrames.FindIndex(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.RaidChangedNoticeOpcode);
            int idxN2309 = reconFrames.FindIndex(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.RaidFlag3F0NoticeOpcode);
            int idxN574 = reconFrames.FindIndex(f => f.Class == 0 && f.Opcode == Client110BakalRaidPackets.StateNoticeOpcode);
            Check.True(idxMode0 >= 0, "Reconnect restore must send N2 Mode0 before N578");
            Check.Equal((byte)Client110ChannelDirectoryPackets.DefaultServerGroup, reconFrames[idxMode0].Body[reconFrames[idxMode0].Body.Length - 26]);
            Check.True(idxN578 > idxMode0, "N578(0) must follow N2 Mode0");
            Check.True(idxN2309 > idxN578 && idxN574 > idxN2309, "Running raid reconnect must emit N578(0) -> N2309(0) -> N574(2)");
            Check.Equal((byte)0, reconFrames[idxN2309].Body[0]);
            Check.Equal((ushort)Client110BakalRaidPackets.MainBaseAreaId,
                pBReconnected.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);

            // [3] C121 委任黄队队长给 slot=1 的 pC：原 slot=0(pBReconnected) 发 C2071 被拒，委任队长 pC 发 C2071 成功
            // 先由当前黄队队长（pC 已在 pB 掉线时顺延为黄队队长）直接验证非 slot0 小队长权限，
            // 再委任回 slot=0(pBReconnected) 并再次委任给 slot=1(pC)，彻底验证双方 C121 交接与 C2071 权限一致。
            var transferToSlot0 = await DispatchAsync(pC, LocalPartyPeerPackets.TransferLeaderOpcode, [0], 12);
            Check.Equal("Client110BakalPartyLeaderTransferred", transferToSlot0.Outcome);
            var transferToSlot1 = await DispatchAsync(pBReconnected, LocalPartyPeerPackets.TransferLeaderOpcode, [1], 13);
            Check.Equal("Client110BakalPartyLeaderTransferred", transferToSlot1.Outcome);

            var oldLeaderRejected = await DispatchAsync(pBReconnected, Client110BakalRaidPackets.UseBuffOrItemOpcode,
                BuildC2071(Client110BakalRaidPackets.RaidBuffInvincible), 14);
            Check.Equal("Client110BakalUseBuffRejected", oldLeaderRejected.Outcome);

            var delegatedLeaderAccepted = await DispatchAsync(pC, Client110BakalRaidPackets.UseBuffOrItemOpcode,
                BuildC2071(Client110BakalRaidPackets.RaidBuffInvincible), 15);
            Check.Equal("Client110BakalUseBuffAccepted", delegatedLeaderAccepted.Outcome);
        }
        finally
        {
            foreach (var session in sessions)
                await session.DisposeAsync();
        }
    }

    // -------------------------------------------------------------------------
    // 回归 22：巴卡尔 4 项实机故障定向回归
    //   1) 冰龙 100003150 存活直达 (1,1) Boss 房（100007440），击破后进 (0,0) 安全房（100007445）；
    //   2) 非队长 C72 [1,2,0] 战斗撤退被拦截并回 ACK72 拒绝帧；队长 C72/C2073 撤退时队友与队长均保留 LocalTownRecovery
    //      且绝不在 N23/N24 前提前灌 N2/N120，随后各自发 C35 才恢复城镇并触发营地同屏广播；
    //   3) 正殿二阶段 C2069(1,5) 向双端统一发 recipientSlot=0xFF + 原样透传 18B ST_MOVE_MAP_OPTION；
    //   4) C822 经 Client110BridgeModule 静音观察零回包。
    // -------------------------------------------------------------------------
    private static async Task BakalFourBugsRetreatTownRecoveryPhase2RoomExtIceDragonDirectAndC822Regression()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 29, 6, 0, 0, TimeSpan.Zero));
        var itemCatalog = new BakalRewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            itemCatalog.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        itemCatalog.Add(new LocalItemTemplate(10337790u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        var towns = new BakalCampTownRoutes();
        var quests = new EmptyQuestCatalog();

        var options = new Client110BakalRaidOptions(
            Clock: clock,
            ItemTemplates: itemCatalog,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            EnableAngerAndTimeoutFailure: false,
            EnableEmptyPalaceAnger: false,
            EnableDragonAwakenAnger: false,
            EnforceDragonHpLock: false,
            CampTeleportMoveCooldownMs: 0);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);

        // 冰龙 100003150：对齐 100003150_icedragon.dgn，含 (0,0) 安全房、(0,1) 空前室、(1,1) 冰龙真身房、(2,1) 右翼室
        var iceSafe00 = new LocalDungeonRoom(0, 0, 100007445u, [], Gates: 0);
        var iceEntry01 = new LocalDungeonRoom(0, 1, 100007439u, [], Gates: 1);
        var iceBoss11 = new LocalDungeonRoom(1, 1, 100007440u, [new LocalDungeonMonster(109014476u, 140, Type: 3, BlocksRoom: true)], Gates: 5);
        var iceRight21 = new LocalDungeonRoom(2, 1, 100007441u, [], Gates: 4);
        var iceDef = new LocalDungeonDefinition(100003150u, 1, 0, 1, 1, iceEntry01)
        {
            Rooms = [iceSafe00, iceEntry01, iceBoss11, iceRight21],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0,
            IndividualMapMovement = true
        };

        // 正殿 100003149：含 (1,1) P1 与 (1,5) P2
        var palP1 = new LocalDungeonRoom(1, 1, 100007434u, [new LocalDungeonMonster(Client110BakalRaidModule.BakalPalacePhase1MonsterCode, 140, Type: 3, BlocksRoom: true)], Gates: 15);
        var palP2 = new LocalDungeonRoom(1, 5, 100007763u, [new LocalDungeonMonster(Client110BakalRaidModule.BakalPalacePhase2MonsterCode, 140, Type: 3, BlocksRoom: true)], Gates: 15);
        var palDef = new LocalDungeonDefinition(100003149u, 1, 0, 1, 5, palP1)
        {
            Rooms = [palP1, palP2],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0,
            AllowMoveWithLivingMonsters = true,
            IndividualMapMovement = true
        };

        var dungeons = new MultiBakalDungeonCatalog([iceDef, palDef]);
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        using var entryModule = new LocalEntryModule(new InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);
        var dungeonRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        var bakalRoutes = Client110BakalRaidModule.Routes(dungeonRoutes, options, coordinator);
        var routeMap = new Dictionary<ushort, IFrameHandler>();
        foreach (var kv in Client110BridgeModule.Routes(includeUdpReport: false, includeGuildMembersFallback: false, includeBakalCombatReport: false))
        {
            if (kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
                routeMap[kv.Key.Opcode] = kv.Value;
        }
        foreach (var kv in bakalRoutes)
        {
            if (kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
                routeMap[kv.Key.Opcode] = kv.Value;
        }

        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var baseProgression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261129, 10000, 8000);
        var baseProfile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], baseProgression, LocalQuestState.Empty, Initialized: true);

        var allContexts = new List<RouteContext>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();
        var sessions = new List<GameSession>();

        async Task<RouteContext> SpawnAsync(ushort uid, string name, uint peerKey, ushort port)
        {
            var store = new InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, itemCatalog);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChainExecutor(chain);

            var session = new GameSession(65, chain);
            sessions.Add(session);
            var list = new List<WirePacket>();
            framesBySession[session.Id] = list;

            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 2, 480, 240, 0, 0, SampleHash) { Gameplay = baseProfile };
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
            await session.SubmitAsync(new SeedStateCommand(account, assets, chan, peerState));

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
            => await routeMap[op].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []),
                ctx, CancellationToken.None);

        static byte[] BuildC10Apply(ushort leaderUid)
            => new PacketWriter(15).U16(leaderUid).U8(10).U32(100).U32(60000).U32(0).Bytes();
        static byte[] BuildC11Approve(ushort memberUid)
            => new PacketWriter(7).U16(memberUid).U8(10).U32(0u).Bytes();
        static byte[] BuildC661(uint action, uint uid, uint val)
            => new PacketWriter(12).U32(action).U32(uid).U32(val).Bytes();
        static byte[] BuildC2061(uint dungeonId, int roomX, int roomY)
            => new PacketWriter(45).Raw(Make13ByteGarbage(0x61)).I32((int)dungeonId).U32(0).I32(roomX).I32(roomY).I32(100).I32(200).I32(0).I32(0).Bytes();
        static byte[] BuildC35TownMove(ushort x, ushort y)
            => new PacketWriter(7).U16(x).U16(y).U8(5).U16(100).Bytes();

        try
        {
            var leader = await SpawnAsync(9501, "FixLead", 0x7501u, 27501);
            var mate = await SpawnAsync(9502, "FixMate", 0x7502u, 27502);

            await SendAsync(leader, 656, BuildC656(8, "Bakal4Fixes", hard: 0), 1);
            await SendAsync(mate, 10, BuildC10Apply(9501), 2);
            await SendAsync(leader, 11, BuildC11Approve(9502), 3);
            await SendAsync(leader, 661, BuildC661(0, 9501, 1), 4);
            await SendAsync(leader, 661, BuildC661(0, 9502, 1), 5);
            await SendAsync(leader, 658, new byte[4], 6);

            // 1) 冰龙 100003150 存活时传 C2061(100003150, 0, 1) -> 全队一步直达冰龙真身房 (1,1) (100007440)
            framesBySession[leader.Session.Id].Clear();
            framesBySession[mate.Session.Id].Clear();
            var enterIce = await SendAsync(leader, 2061, BuildC2061(100003150u, 0, 1), 7);
            Check.Equal("Client110BakalDirectMoveAccepted", enterIce.Outcome);
            Check.Equal((byte)1, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            Check.Equal((byte)1, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.Y);
            Check.Equal(100007440u, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
            Check.Equal((byte)1, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            Check.Equal((byte)1, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.Y);
            Check.Equal(100007440u, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
            await SendAsync(leader, 37, new byte[8], 8);
            await SendAsync(mate, 37, new byte[8], 9);

            // 2a) 非队长在冰龙战斗中按 ESC 撤退 C72 [1,2,0] -> 被拦截，回 ACK72 拒绝帧且不撕裂小队
            framesBySession[mate.Session.Id].Clear();
            var mateC72Blocked = await SendAsync(mate, 72, [1, 2, 0], 10);
            Check.Equal("Client110BakalRetreatBlocked", mateC72Blocked.Outcome);
            var mateAck72 = framesBySession[mate.Session.Id].Single(f => f.Class == 1 && f.Opcode == 72);
            Check.True(mateAck72.Body.SequenceEqual(LocalDungeonSettlementPackets.ExitRejected(2)),
                "Blocked non-leader C72 must reply ACK72 rejected frame");
            Check.Equal(LocalDungeonPhase.Ready, mate.Session.Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.Equal(LocalDungeonPhase.Ready, leader.Session.Snapshot.Get<LocalDungeonState>()!.Phase);

            // 2b) 队长发 C72 [1,2,0] 撤退 -> 队长与队友都退回 Idle 且保留 LocalTownRecovery；
            //     队友只收 N23 + N24 + N13（+ N2293），绝不在回城前提前灌入 N2 或 N120！
            framesBySession[leader.Session.Id].Clear();
            framesBySession[mate.Session.Id].Clear();
            var leaderC72 = await SendAsync(leader, 72, [1, 2, 0], 11);
            Check.Equal("LocalRevivalReturned", leaderC72.Outcome);
            Check.Equal(LocalDungeonPhase.Idle, leader.Session.Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.Equal(LocalDungeonPhase.Idle, mate.Session.Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.True(leader.Session.Snapshot.Get<LocalTownRecovery>()?.Current(leader.Session.Snapshot.Get<LocalAccountSnapshot>()!) == true,
                "Leader C72 retreat must retain LocalTownRecovery until real C35");
            Check.True(mate.Session.Snapshot.Get<LocalTownRecovery>()?.Current(mate.Session.Snapshot.Get<LocalAccountSnapshot>()!) == true,
                "Follower kicked by leader C72 retreat must retain LocalTownRecovery until real C35");
            var mateRetreatFrames = framesBySession[mate.Session.Id];
            Check.True(mateRetreatFrames.Any(f => f.Class == 0 && f.Opcode == 23), "Follower must receive N23 camp area");
            Check.True(mateRetreatFrames.Any(f => f.Class == 0 && f.Opcode == 24), "Follower must receive N24 camp town");
            Check.True(mateRetreatFrames.Any(f => f.Class == 0 && f.Opcode == 13), "Follower must receive N13 bag snapshot");
            Check.True(!mateRetreatFrames.Any(f => f.Class == 0 && f.Opcode == 2),
                "Follower must NOT receive premature N2 before exiting SCENE_DUNGEON");
            Check.True(!mateRetreatFrames.Any(f => f.Class == 0 && f.Opcode == 120),
                "Follower must NOT receive premature N120 before exiting SCENE_DUNGEON");

            // 2c) 队长和队友先后发 C35 进营地 -> 各自解除 LocalTownRecovery 完成城镇恢复，且第 2 人到达后互相看见彼此 (N2+N23)
            framesBySession[leader.Session.Id].Clear();
            framesBySession[mate.Session.Id].Clear();
            await SendAsync(leader, 35, BuildC35TownMove(480, 240), 12);
            Check.True(leader.Session.Snapshot.Get<LocalTownRecovery>()?.Current(leader.Session.Snapshot.Get<LocalAccountSnapshot>()!) != true,
                "Leader C35 must clear LocalTownRecovery");
            Check.True(framesBySession[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode == 120),
                "Leader C35 must trigger town recovery N120");
            framesBySession[leader.Session.Id].Clear();
            framesBySession[mate.Session.Id].Clear();
            await SendAsync(mate, 35, BuildC35TownMove(485, 240), 13);
            Check.True(mate.Session.Snapshot.Get<LocalTownRecovery>()?.Current(mate.Session.Snapshot.Get<LocalAccountSnapshot>()!) != true,
                "Follower C35 must clear LocalTownRecovery");
            Check.True(framesBySession[mate.Session.Id].Any(f => f.Class == 0 && f.Opcode == 120),
                "Follower C35 must trigger town recovery N120");
            Check.True(framesBySession[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode == 2),
                "Leader in camp must receive follower camp visibility N2 after follower C35");

            // 2d) 队长在副本内发 C2073 撤退同样严守帧序（双方保留 LocalTownRecovery，不提前灌 N2/N120）
            clock.AdvanceSeconds(15);
            await SendAsync(leader, 2061, BuildC2061(100003150u, 0, 1), 14);
            await SendAsync(leader, 37, new byte[8], 15);
            await SendAsync(mate, 37, new byte[8], 16);
            framesBySession[leader.Session.Id].Clear();
            framesBySession[mate.Session.Id].Clear();
            var c2073Retreat = await SendAsync(leader, 2073, new PacketWriter(17).Raw(Make13ByteGarbage(0x73)).U32(2).Bytes(), 17);
            Check.Equal("Client110BakalRetreatAccepted", c2073Retreat.Outcome);
            Check.True(leader.Session.Snapshot.Get<LocalTownRecovery>()?.Current(leader.Session.Snapshot.Get<LocalAccountSnapshot>()!) == true,
                "Leader C2073 dungeon retreat must preserve LocalTownRecovery");
            Check.True(mate.Session.Snapshot.Get<LocalTownRecovery>()?.Current(mate.Session.Snapshot.Get<LocalAccountSnapshot>()!) == true,
                "Follower C2073 dungeon retreat must preserve LocalTownRecovery");
            Check.True(!framesBySession[leader.Session.Id].Any(f => f.Class == 0 && f.Opcode is 2 or 120),
                "Leader C2073 dungeon retreat must NOT emit premature N2/N120");
            Check.True(!framesBySession[mate.Session.Id].Any(f => f.Class == 0 && f.Opcode is 2 or 120),
                "Follower C2073 dungeon retreat must NOT emit premature N2/N120");
            await SendAsync(leader, 35, BuildC35TownMove(480, 240), 18);
            await SendAsync(mate, 35, BuildC35TownMove(480, 240), 19);

            // 3) 冰龙击破后再次进 100003150 -> 全队落入 (0,0) 安全通行房 (100007445)
            clock.AdvanceSeconds(30);
            Check.True(await coordinator.CommitDungeonClearAsync(leader, 100003150u, 20, CancellationToken.None),
                "CommitDungeonClearAsync for ice dragon must succeed");
            var enterIceSafe = await SendAsync(leader, 2061, BuildC2061(100003150u, 0, 1), 21);
            Check.Equal("Client110BakalDirectMoveAccepted", enterIceSafe.Outcome);
            Check.Equal((byte)0, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            Check.Equal((byte)0, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.Y);
            Check.Equal(100007445u, leader.Session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
            Check.Equal((byte)0, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            Check.Equal((byte)0, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.Y);
            Check.Equal(100007445u, mate.Session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);

            // 4) 正殿二阶段 C2069(1,5) 携带原生 PhaseShiftObject 18B (spawn=380,450 width=50,50) ->
            //    [individual map movement] 下双端先收异人 N29(peerSlot, CreateRoom=1, 18B) 再收本机 N29(selfSlot, CreateRoom=0, 18B)
            await SendAsync(leader, 2061, BuildC2061(100003149u, 1, 1), 22);
            await SendAsync(leader, 37, new byte[8], 23);
            await SendAsync(mate, 37, new byte[8], 24);
            framesBySession[leader.Session.Id].Clear();
            framesBySession[mate.Session.Id].Clear();
            await SendAsync(leader, 654, new PacketWriter(9).U32(217u).U32(5600u).U8(0).Bytes(), 24);
            foreach (var member in new[] { leader, mate })
            {
                var frames = framesBySession[member.Session.Id];
                var damageSymbols = ParseSymbolsN570(frames.Single(f => f.Class == 0 && f.Opcode == 570).Body);
                Check.Equal(4400u, damageSymbols[Client110BakalRaidModule.SymbolBakalHp]);
                Check.True(damageSymbols.GetValueOrDefault(Client110BakalRaidModule.SymbolBakalPhase) == 0u, "C654 must keep phase one until C2069");
                frames.Clear();
            }
            byte[] nativePhase2C2069 = new PacketWriter(39)
                .Raw(Make13ByteGarbage(0x69))
                .U32(1).U32(5)
                .U8(1).U32(0xFF000000u).U8(0xFF)
                .U16(380).U16(450).U16(0xFFFF)
                .U16(50).U16(50).U16(0)
                .Bytes();
            byte[] expectedSpawnExt = Client110DungeonPackets.BuildRoomExtensionForSpawn(380, 450, 50, 50);
            var phase2Move = await SendAsync(leader, 2069, nativePhase2C2069, 25);
            Check.Equal("Client110BakalAfterMoveMap", phase2Move.Outcome);
            var leadN29s = framesBySession[leader.Session.Id].Where(f => f.Class == 0 && f.Opcode == 29).Select(f => f.Body).ToList();
            var mateN29s = framesBySession[mate.Session.Id].Where(f => f.Class == 0 && f.Opcode == 29).Select(f => f.Body).ToList();
            Check.Equal(1, leadN29s.Count);
            Check.Equal((byte)0xFF, leadN29s[0][^1]);
            Check.Equal((byte)1, leadN29s[0][31]);
            Check.Equal(1, mateN29s.Count);
            Check.Equal((byte)0xFF, mateN29s[0][^1]);
            Check.Equal((byte)1, mateN29s[0][31]);
            Check.True(leadN29s[0].AsSpan(13, 18).SequenceEqual(expectedSpawnExt),
                "Leader Phase2 DirectMove start-room N29 must carry clean spawn RoomExtension (380,450 / width 50,50)");
            Check.True(mateN29s[0].AsSpan(13, 18).SequenceEqual(expectedSpawnExt),
                "Mate Phase2 DirectMove start-room N29 must carry clean spawn RoomExtension (380,450 / width 50,50)");

            foreach (var member in new[] { leader, mate })
            {
                var frames = framesBySession[member.Session.Id];
                var n27 = frames.Single(f => f.Class == 0 && f.Opcode == 27).Body;
                Check.Equal((byte)1, n27[0]);
                Check.Equal(Client110DungeonPackets.DirectMoveKeepAllStateMask, n27[1]);
                int loadIndex = frames.FindLastIndex(f => f.Class == 0 && f.Opcode == 36);
                Check.True(loadIndex > frames.FindLastIndex(f => f.Class == 0 && f.Opcode == 29),
                    "Both peers must receive N29 followed by N36 on C2069(1,5)");
                Check.True(!frames.Any(f => f.Class == 0 && f.Opcode == 570),
                    "C2069(1,5) must defer N570(Symbol 230=1) until all party members finish C37");
                Check.True(!frames.Any(f => f.Class == 0 && f.Opcode == LocalServerNoticePackets.Opcode),
                    "C2069(1,5) must not emit modal server notice popup");
                frames.Clear();
            }
            await SendAsync(leader, 37, new byte[8], 26);
            Check.Equal(0, framesBySession[leader.Session.Id].Count(f => f.Class == 0 && f.Opcode == 570));
            Check.Equal(0, framesBySession[mate.Session.Id].Count(f => f.Class == 0 && f.Opcode == 570));
            await SendAsync(mate, 37, new byte[8], 27);
            foreach (var member in new[] { leader, mate })
            {
                var phaseFrame = framesBySession[member.Session.Id].Single(f => f.Class == 0 && f.Opcode == 570);
                Check.Equal(1u, ParseSymbolsN570(phaseFrame.Body)[Client110BakalRaidModule.SymbolBakalPhase]);
                Check.True(!framesBySession[member.Session.Id].Any(f => f.Class == 0 && f.Opcode == LocalServerNoticePackets.Opcode),
                    "Phase-two C37 completion must not emit modal server notice popup");
            }
            framesBySession[leader.Session.Id].Clear();
            framesBySession[mate.Session.Id].Clear();
            await SendAsync(mate, 2069, nativePhase2C2069, 25);
            foreach (var member in new[] { leader, mate })
                Check.True(!framesBySession[member.Session.Id].Any(f => f.Class == 0 && (f.Opcode == 570 || f.Opcode == LocalServerNoticePackets.Opcode)),
                    "A duplicate C2069 must not publish another phase change");

            // 5) C822 (ENUM_CMDPACKET_MOVE_MAP_OBJECT) 经 Client110BridgeModule 静音观察零回包
            framesBySession[mate.Session.Id].Clear();
            var c822Res = await SendAsync(mate, 822, new byte[17], 26);
            Check.Equal("Client110AuxiliaryObserved", c822Res.Outcome);
            Check.Equal(0, framesBySession[mate.Session.Id].Count);
        }
        finally
        {
            foreach (var s in sessions)
                await s.DisposeAsync();
        }
    }

    private static async Task BakalPlanBReviveNo10sLockPerPartyCoinsAndGuaranteeCoinRegression()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
        long revivalTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        long freq = System.Diagnostics.Stopwatch.Frequency;
        var towns = new BakalCampTownRoutes();
        var quests = new EmptyQuestCatalog();

        var throneRoom = new LocalDungeonRoom(1, 1, 100007434u, [new LocalDungeonMonster(109014482u, 140, Type: 3, BlocksRoom: true)], Gates: 1);
        var palaceDef = new LocalDungeonDefinition(100003149u, 1, 1, 1, 1, throneRoom)
        {
            Rooms = [throneRoom],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0,
            IndividualMapMovement = true
        };

        var iceBossRoom = new LocalDungeonRoom(1, 1, 100007443u, [new LocalDungeonMonster(109014476u, 140, Type: 3, BlocksRoom: true)], Gates: 0);
        var iceDef = new LocalDungeonDefinition(100003150u, 1, 1, 1, 1, iceBossRoom)
        {
            Rooms = [iceBossRoom],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };

        // 门将图 100003154：(0,0) 安全补给房 + (1,0) 领主房
        var blonaSafeHub = new LocalDungeonRoom(0, 0, 100007450u, [], Gates: 1);
        var blonaBossRoom = new LocalDungeonRoom(1, 0, 100007451u, [new LocalDungeonMonster(109014473u, 140, Type: 3, BlocksRoom: true)], Gates: 4);
        var blonaDef = new LocalDungeonDefinition(100003154u, 1, 0, 1, 0, blonaBossRoom)
        {
            Rooms = [blonaSafeHub, blonaBossRoom],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };

        // 非巴卡尔普通副本用于对照组（验证 10 秒倒计时契约零回归）
        var normalRoom = new LocalDungeonRoom(0, 0, 9999001u, [new LocalDungeonMonster(109014473u, 110, Type: 3, BlocksRoom: true)], Gates: 0);
        var normalDef = new LocalDungeonDefinition(100003999u, 0, 0, 0, 0, normalRoom)
        {
            Rooms = [normalRoom],
            BasisLevel = 110,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };

        var dungeons = new MultiBakalDungeonCatalog([palaceDef, iceDef, blonaDef, normalDef]);
        var templates = new BakalRewardTemplates();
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
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            CampTeleportMoveCooldownMs: 0,
            EnforceReviveCoinLimit: true,
            UseAuthenticInitialConsumables: false,
            GuaranteePartyCoinCount: 2);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
        using var entryModule = new LocalEntryModule(new InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);
        var innerRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        var routes = Client110BakalRaidModule.Routes(innerRoutes, options, coordinator)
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
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261129, 10000, 8000);
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], progression, LocalQuestState.Empty, Initialized: true);

        var allContexts = new List<RouteContext>();
        var sessions = new List<GameSession>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();

        async Task<RouteContext> SpawnAsync(ushort uid, string name, uint peerKey, ushort port)
        {
            var store = new InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, chain);
            chain = new LocalMailboxPresentationExecutor(chain);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain, clock: () => revivalTicks);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChainExecutor(chain);

            var session = new GameSession(65, chain);
            sessions.Add(session);
            var list = new List<WirePacket>();
            framesBySession[session.Id] = list;

            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 2, 562, 234, 0, 0, SampleHash) { Gameplay = profile };
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 500_000, Coin = 30 };
            var account = new LocalAccountSnapshot($"cloud:{uid}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 2, 562, 234, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false
            };
            var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch,
                new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, port, 1, 1400), 1);
            store.Seed(account, assets);
            await session.SubmitAsync(new SeedStateCommand(account, assets, chan, peerState));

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

        void ClearAll()
        {
            foreach (var l in framesBySession.Values) l.Clear();
        }

        ValueTask<RouteResult> SendAsync(RouteContext ctx, ushort opcode, byte[] body, ushort seq)
            => routes[opcode].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, []),
                ctx, CancellationToken.None);

        static byte[] BuildC10Apply(ushort leaderUid)
            => new PacketWriter(15).U16(leaderUid).U8(10).U32(100).U32(60000).U32(0).Bytes();
        static byte[] BuildC11Accept(ushort memberUid)
            => new PacketWriter(7).U16(memberUid).U8(10).U32(0u).Bytes();
        static byte[] BuildC661(uint action, uint uid, uint val)
            => new PacketWriter(12).U32(action).U32(uid).U32(val).Bytes();
        static byte[] BuildC2061(uint dungeonId)
            => new PacketWriter(45).Raw(Make13ByteGarbage(0x61)).I32((int)dungeonId).U32(0).I32(0).I32(0).I32(100).I32(200).I32(0).I32(0).Bytes();
        static byte[] BuildC2071(uint buffId)
            => new PacketWriter(17).Raw(Make13ByteGarbage(0x71)).U32(buffId).Bytes();
        static byte[] BuildC2073(uint targetBaseId)
            => new PacketWriter(17).Raw(Make13ByteGarbage(0x73)).U32(targetBaseId).Bytes();
        static byte[] BuildC2069Move(byte targetX, byte targetY)
            => new PacketWriter(39).Raw(Make13ByteGarbage(0x69)).U32(targetX).U32(targetY).Raw(new byte[18]).Bytes();
        static (uint Red, uint Yellow, uint Green) ReadN2293PartyCoins(byte[] body)
            => (BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1 + 0 * 172 + 8, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1 + 1 * 172 + 8, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1 + 2 * 172 + 8, 4)));

        try
        {
            var p1 = await SpawnAsync(9601, "RedLead", 5601u, 19601);
            var p2 = await SpawnAsync(9602, "RedMate", 5602u, 19602);
            var p3 = await SpawnAsync(9603, "YellowLead", 5603u, 19603);
            var pControl = await SpawnAsync(9604, "NormalCtrl", 5604u, 19604);

            // 1) 创建困难模式巴卡尔（每队独立 4 币，回营/安全房保底 2 币），p1+p2 红队、p3 黄队
            await SendAsync(p1, Client110BakalRaidPackets.CreateOpcode, BuildC656(8, "PlanBRevive", single: 0, hard: 1, modeRadio: 1), 1);
            await SendAsync(p2, LocalRaidRecruitPackets.ApplyOpcode, BuildC10Apply(9601), 2);
            await SendAsync(p1, LocalRaidRecruitPackets.ReplyOpcode, BuildC11Accept(9602), 3);
            await SendAsync(p3, LocalRaidRecruitPackets.ApplyOpcode, BuildC10Apply(9601), 4);
            await SendAsync(p1, LocalRaidRecruitPackets.ReplyOpcode, BuildC11Accept(9603), 5);
            await SendAsync(p1, Client110BakalRaidPackets.ManagerOpcode, BuildC661(1, 9601, 1), 6);
            await SendAsync(p1, Client110BakalRaidPackets.ManagerOpcode, BuildC661(1, 9602, 1), 7);
            await SendAsync(p1, Client110BakalRaidPackets.ManagerOpcode, BuildC661(1, 9603, 2), 8);
            ClearAll();
            await SendAsync(p1, Client110BakalRaidPackets.StartOpcode, [], 9);

            var initN2293 = framesBySession[p1.Session.Id].Last(f => f.Class == 0 && f.Opcode == 2293);
            Check.Equal((4u, 4u, 4u), ReadN2293PartyCoins(initN2293.Body));

            // 2) 红队进入巴卡尔正殿 100003149 -> p1 阵亡后拖过 15 秒（>10s 窗口）-> 发 C41 必须正常扣币原地复活，绝不报过期也不踢回城
            await SendAsync(p1, Client110BakalRaidPackets.DungeonDirectMoveOpcode, BuildC2061(100003149u), 10);
            await SendAsync(p1, 37, new byte[8], 11);
            await SendAsync(p2, 37, new byte[8], 12);
            long p1CoinsBefore = p1.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Coin;
            await SendAsync(p1, 40, new PacketWriter(4).U16(200).U16(200).Bytes(), 13);
            Check.True(p1.Session.Snapshot.Get<LocalDungeonState>()?.Death is not null);

            revivalTicks += 15 * freq;
            ClearAll();
            var lateRevive = await SendAsync(p1, 41, new PacketWriter(2).U16(9601).Bytes(), 14);
            Check.Equal("LocalRevivalRevived", lateRevive.Outcome);
            Check.True(framesBySession[p1.Session.Id].Any(f => f.Class == 1 && f.Opcode == 41 && f.Body[0] == 1),
                "Bakal C41 after 15s (>10s) must succeed without BakalPartyMemberRevivalWindowExpired");
            Check.True(p1.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Ready, Death: null });
            Check.Equal(p1CoinsBefore - 1, p1.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Coin);
            var afterRed1 = framesBySession[p1.Session.Id].Last(f => f.Class == 0 && f.Opcode == 2293);
            Check.Equal((3u, 4u, 4u), ReadN2293PartyCoins(afterRed1.Body));

            // 3) 对照组：非巴卡尔普通副本倒地 15 秒发 C41 仍按原 10 秒超时契约退图（零回归）
            await pControl.Session.SubmitAsync(new LocalDungeonSelectCommand(100003999u));
            await pControl.Session.SubmitAsync(new LocalDungeonEnterCommand(100003999u, true, 0, false));
            await SendAsync(pControl, 37, new byte[8], 15);
            await SendAsync(pControl, 40, new PacketWriter(4).U16(100).U16(100).Bytes(), 16);
            revivalTicks += 15 * freq;
            var normalLateRevive = await SendAsync(pControl, 41, new PacketWriter(2).U16(9604).Bytes(), 17);
            Check.Equal("LocalRevivalReturned", normalLateRevive.Outcome);

            // 4) 红队继续耗尽剩余 3 币（共 4 币）-> 红队第 5 次被拒，而黄队独立满 4 币可正常复活
            for (int r = 0; r < 3; r++)
            {
                await SendAsync(p1, 40, new PacketWriter(4).U16(200).U16(200).Bytes(), (ushort)(20 + r * 2));
                await SendAsync(p1, 41, new PacketWriter(2).U16(9601).Bytes(), (ushort)(21 + r * 2));
            }
            await SendAsync(p1, 40, new PacketWriter(4).U16(200).U16(200).Bytes(), 28);
            ClearAll();
            var redExhausted = await SendAsync(p1, 41, new PacketWriter(2).U16(9601).Bytes(), 29);
            Check.Equal("Client110BakalReviveRejected", redExhausted.Outcome);

            // 黄队 p3 进入冰龙 100003150，红队已 0 币但黄队仍满 4 币且超 10 秒也能复活
            await SendAsync(p3, Client110BakalRaidPackets.DungeonDirectMoveOpcode, BuildC2061(100003150u), 30);
            await SendAsync(p3, 37, new byte[8], 31);
            await SendAsync(p3, 40, new PacketWriter(4).U16(120).U16(120).Bytes(), 32);
            revivalTicks += 15 * freq;
            ClearAll();
            var yellowRevive = await SendAsync(p3, 41, new PacketWriter(2).U16(9603).Bytes(), 33);
            Check.Equal("LocalRevivalRevived", yellowRevive.Outcome);
            var afterYellow1 = framesBySession[p1.Session.Id].Last(f => f.Class == 0 && f.Opcode == 2293);
            Check.Equal((0u, 3u, 4u), ReadN2293PartyCoins(afterYellow1.Body));

            // 5) 团长（红队 p1）释放 RaidBuffAddCoin(1) -> 仅给红队 +3（红3 / 黄3 / 绿4），红队连续消耗 3 币降至 0 币
            ClearAll();
            await SendAsync(p1, 2071, BuildC2071(Client110BakalRaidPackets.RaidBuffAddCoin), 34);
            var afterBuff = framesBySession[p1.Session.Id].Last(f => f.Class == 0 && f.Opcode == 2293);
            Check.Equal((3u, 3u, 4u), ReadN2293PartyCoins(afterBuff.Body));
            var redAfterBuffRevive = await SendAsync(p1, 41, new PacketWriter(2).U16(9601).Bytes(), 35);
            Check.Equal("LocalRevivalRevived", redAfterBuffRevive.Outcome);
            // 再死两次消耗剩余 2 币回到 0 币，验证步骤 6 撤退回营保底补 2 币
            await SendAsync(p1, 40, new PacketWriter(4).U16(120).U16(120).Bytes(), 135);
            Check.Equal("LocalRevivalRevived", (await SendAsync(p1, 41, new PacketWriter(2).U16(9601).Bytes(), 136)).Outcome);
            await SendAsync(p1, 40, new PacketWriter(4).U16(120).U16(120).Bytes(), 137);
            Check.Equal("LocalRevivalRevived", (await SendAsync(p1, 41, new PacketWriter(2).U16(9601).Bytes(), 138)).Outcome);
            Check.Equal((0u, 3u, 4u), ReadN2293PartyCoins(framesBySession[p1.Session.Id].Last(f => f.Class == 0 && f.Opcode == 2293).Body));

            // 6) 红队 0 币通过 C2073 撤退回主营地 -> 保底补回 2 币（红2 / 黄3 / 绿4，不影响已 >=2 的黄绿队）
            ClearAll();
            var retreatRes = await SendAsync(p1, 2073, BuildC2073(2u), 36);
            Check.Equal("Client110BakalRetreatAccepted", retreatRes.Outcome);
            var afterCamp = framesBySession[p1.Session.Id].Last(f => f.Class == 0 && f.Opcode == 2293);
            Check.Equal((2u, 3u, 4u), ReadN2293PartyCoins(afterCamp.Body));
            // 完成城镇恢复以便继续进门将图
            byte[] c35Camp = new PacketWriter(7).U16(152).U8(2).U16(562).U16(234).Bytes();
            await SendAsync(p1, 35, c35Camp, 37);
            await SendAsync(p2, 35, c35Camp, 38);

            // 7) 红队进入门将图 100003154，消耗 1 币降至 1 币 -> 击破并经 C2069 切入 (0,0) 安全补给房 -> 再次保底补至 2 币
            clock.AdvanceSeconds(15);
            await SendAsync(p1, Client110BakalRaidPackets.DungeonDirectMoveOpcode, BuildC2061(100003154u), 39);
            await SendAsync(p1, 37, new byte[8], 40);
            await SendAsync(p2, 37, new byte[8], 41);
            await SendAsync(p1, 40, new PacketWriter(4).U16(150).U16(150).Bytes(), 42);
            await SendAsync(p1, 41, new PacketWriter(2).U16(9601).Bytes(), 43);
            Check.Equal((1u, 3u, 4u), ReadN2293PartyCoins(framesBySession[p1.Session.Id].Last(f => f.Class == 0 && f.Opcode == 2293).Body));

            Check.True(await coordinator.CommitDungeonClearAsync(p1, 100003154u, 44, CancellationToken.None));
            ClearAll();
            var safeMoveRes = await SendAsync(p1, 2069, BuildC2069Move(0, 0), 45);
            Check.Equal("Client110BakalAfterMoveMap", safeMoveRes.Outcome);
            var afterSafeHub = framesBySession[p1.Session.Id].Last(f => f.Class == 0 && f.Opcode == 2293);
            Check.Equal((2u, 3u, 4u), ReadN2293PartyCoins(afterSafeHub.Body));
        }
        finally
        {
            foreach (var s in sessions)
                await s.DisposeAsync();
        }
    }

    private static async Task BakalPalacePhase2MoveRegression(bool hard, bool resumedCombat = false, bool counterWeapon = true)
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 29, 14, 0, 0, TimeSpan.Zero));
        var itemCatalog = new BakalRewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            itemCatalog.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        itemCatalog.Add(new LocalItemTemplate(10337790u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        var towns = new BakalCampTownRoutes();
        var quests = new EmptyQuestCatalog();

        var palP1 = new LocalDungeonRoom(1, 1, 100007434u, [new LocalDungeonMonster(Client110BakalRaidModule.BakalPalacePhase1MonsterCode, 140, Type: 3, BlocksRoom: true)], Gates: 15);
        var palP2 = new LocalDungeonRoom(1, 5, 100007763u, [new LocalDungeonMonster(Client110BakalRaidModule.BakalPalacePhase2MonsterCode, 140, Type: 3, BlocksRoom: true)], Gates: 15);
        var palDef = new LocalDungeonDefinition(100003149u, 1, 0, 1, 5, palP1)
        {
            Rooms = [palP1, palP2],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0,
            AllowMoveWithLivingMonsters = true,
            IndividualMapMovement = true
        };

        var gateSafe00 = new LocalDungeonRoom(0, 0, 100007481u, [], Gates: 2);
        var gateBoss01 = new LocalDungeonRoom(0, 1, 100007482u, [new LocalDungeonMonster(109014474u, 140, Type: 3, BlocksRoom: true)], Gates: 8);
        var gateDef = new LocalDungeonDefinition(100003156u, 1, 0, 0, 1, gateBoss01)
        {
            Rooms = [gateSafe00, gateBoss01],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0,
            IndividualMapMovement = false
        };

        var dungeons = new MultiBakalDungeonCatalog([palDef, gateDef]);
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var baseProgression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261129, 10000, 8000);
        var baseProfile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], baseProgression, LocalQuestState.Empty, Initialized: true);

        static byte[] BuildC10Apply(ushort leaderUid)
            => new PacketWriter(15).U16(leaderUid).U8(10).U32(100).U32(60000).U32(0).Bytes();
        static byte[] BuildC11Approve(ushort memberUid)
            => new PacketWriter(7).U16(memberUid).U8(10).U32(0u).Bytes();
        static byte[] BuildC661(uint action, uint uid, uint val)
            => new PacketWriter(12).U32(action).U32(uid).U32(val).Bytes();
        static byte[] BuildC2061(uint dungeonId, int roomX, int roomY)
            => new PacketWriter(45).Raw(Make13ByteGarbage(0x61)).I32((int)dungeonId).U32(0).I32(roomX).I32(roomY).I32(100).I32(200).I32(0).I32(0).Bytes();
        static byte[] BuildC2069(uint x, uint y, ushort spawnX = 380, ushort spawnY = 450)
            => new PacketWriter(39)
                .Raw(Make13ByteGarbage(0x69))
                .U32(x).U32(y)
                .U8(1).U32(0xFF000000u).U8(0xFF)
                .U16(spawnX).U16(spawnY).U16(0xFFFF)
                .U16(50).U16(50).U16(0)
                .Bytes();

        var sessions = new List<GameSession>();
        try
        {
            var options = new Client110BakalRaidOptions(
                Clock: clock,
                ItemTemplates: itemCatalog,
                EnableInvaderWaveTimer: false,
                EnableAuctionTimer: false,
                EnableAngerAndTimeoutFailure: false,
                EnableEmptyPalaceAnger: false,
                EnableDragonAwakenAnger: false,
                CampTeleportMoveCooldownMs: 0,
                NormalPalaceRetryCooldownSeconds: 0);
            var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);
            using var entryModule = new LocalEntryModule(new InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28021, catalog);
            var routeMap = new Dictionary<ushort, IFrameHandler>();
            foreach (var kv in Client110BakalRaidModule.Routes(Client110DungeonModule.Routes(entryModule.Routes(), quests), options, coordinator))
            {
                if (kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
                    routeMap[kv.Key.Opcode] = kv.Value;
            }

            var allContexts = new List<RouteContext>();
            var framesBySession = new Dictionary<Guid, List<WirePacket>>();

            async Task<RouteContext> SpawnAsync(ushort uid, string name, uint peerKey, ushort port)
            {
                var store = new InMemoryBakalMailStore();
                ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
                chain = new LocalAssetsExecutor(store, chain, itemCatalog);
                chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
                chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
                chain = new LocalRevivalExecutor(store, chain);
                chain = new LocalDungeonSettlementExecutor(store, store, chain);
                chain = new SeedChainExecutor(chain);

                var session = new GameSession(65, chain);
                sessions.Add(session);
                var list = new List<WirePacket>();
                framesBySession[session.Id] = list;

                var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 2, 480, 240, 0, 0, SampleHash) { Gameplay = baseProfile };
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
                await session.SubmitAsync(new SeedStateCommand(account, assets, chan, peerState));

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
                => await routeMap[op].HandleAsync(
                    new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []),
                    ctx, CancellationToken.None);

            // 场景 A：红队 3 人正殿 C2069(1,5) + 重复 C2069 幂等；黄队 1 人单人正殿 C2069(1,5)；绿队 2 人非独立切房门将 100003156 C2069(0,0)
            var r0 = await SpawnAsync(9701, "Red0", 0x7701u, 27701);
            var r1 = await SpawnAsync(9702, "Red1", 0x7702u, 27702);
            var r2 = await SpawnAsync(9703, "Red2", 0x7703u, 27703);
            var y0 = await SpawnAsync(9704, "Yel0", 0x7704u, 27704);
            var g0 = await SpawnAsync(9705, "Grn0", 0x7705u, 27705);
            var g1 = await SpawnAsync(9706, "Grn1", 0x7706u, 27706);

            byte difficulty = hard ? (byte)1 : (byte)0;
            await SendAsync(r0, 656, BuildC656(8, "IndivC2069Order", hard: difficulty, modeRadio: difficulty), 1);
            foreach (var (m, s) in new[] { (r1, (ushort)2), (r2, (ushort)3), (y0, (ushort)4), (g0, (ushort)5), (g1, (ushort)6) })
            {
                await SendAsync(m, 10, BuildC10Apply(9701), s);
                await SendAsync(r0, 11, BuildC11Approve(m.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id), (ushort)(s + 10));
            }
            // 红队(party 1): r0(slot0), r1(slot1), r2(slot2); 黄队(party 2): y0(slot0); 绿队(party 3): g0(slot0), g1(slot1)
            await SendAsync(r0, 661, BuildC661(0, 9701, 1), 21);
            await SendAsync(r0, 661, BuildC661(0, 9702, 1), 22);
            await SendAsync(r0, 661, BuildC661(0, 9703, 1), 23);
            await SendAsync(r0, 661, BuildC661(0, 9704, 2), 24);
            await SendAsync(r0, 661, BuildC661(0, 9705, 3), 25);
            await SendAsync(r0, 661, BuildC661(0, 9706, 3), 26);
            await SendAsync(r0, 658, new byte[4], 27);
            if (hard && counterWeapon)
                await SendAsync(r0, 654, new PacketWriter(9).U32(240).U32(1).U8(0).Bytes(), 27);

            // 1) 红队 3 人进正殿 100003149 -> 全团必收正殿作战限时 N583(28, 24, 600s)；随后 C2069(1,5) 两阶段建房时序
            framesBySession[r0.Session.Id].Clear();
            framesBySession[r1.Session.Id].Clear();
            framesBySession[r2.Session.Id].Clear();
            framesBySession[y0.Session.Id].Clear();
            await SendAsync(r0, 2061, BuildC2061(100003149u, 1, 1), 28);
            foreach (var checkCtx in new[] { r0, r1, r2, y0 })
            {
                Check.True(framesBySession[checkCtx.Session.Id].Any(f => f.Class == 0 && f.Opcode == 583 && f.Body.Length == 13
                    && (sbyte)f.Body[0] == Client110BakalRaidModule.TimerKeyPalaceCombatLimit
                    && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(1, 4)) == Client110BakalRaidModule.TimerSlotPalaceCombatLimit
                    && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(9, 4)) == 600u),
                    "Entering Bakal palace must broadcast N583(28, 24, 600s) combat timer to raid members");
            }
            await SendAsync(r0, 37, new byte[8], 29);
            await SendAsync(r1, 37, new byte[8], 30);
            await SendAsync(r2, 37, new byte[8], 31);
            framesBySession[r0.Session.Id].Clear();
            framesBySession[r1.Session.Id].Clear();
            framesBySession[r2.Session.Id].Clear();

            byte[] p2Req = BuildC2069(1, 5, 380, 450);
            byte[] p2Ext = p2Req.AsSpan(21, 18).ToArray();
            byte[] p2SpawnExt = Client110DungeonPackets.BuildRoomExtensionForSpawn(380, 450, 50, 50);
            var firstRun = r0.Session.Snapshot.Get<LocalDungeonState>()!.RunId;
            var rShift = await SendAsync(r0, 2069, p2Req, 32);
            Check.Equal("Client110BakalAfterMoveMap", rShift.Outcome);

            bool ReceivedOpening(RouteContext member) => framesBySession[member.Session.Id]
                .Any(f => f.Class == 0 && f.Opcode == 570 && ParseSymbolsN570(f.Body).ContainsKey(256));
            Check.True(!new[] { y0, g0, g1 }.Any(ReceivedOpening));
            if (!hard || !counterWeapon)
                Check.True(!new[] { r0, r1, r2 }.Any(ReceivedOpening));

            if (hard && counterWeapon)
            {
                RouteContext[] red = [r0, r1, r2];
                Guid nextRun = r0.Session.Snapshot.Get<LocalDungeonState>()!.RunId;
                Check.True(nextRun != firstRun);
                foreach (var ctx in red)
                {
                    var run = ctx.Session.Snapshot.Get<LocalDungeonState>()!;
                    Check.Equal(nextRun, run.RunId);
                    Check.Equal(100007763u, run.Room!.MapId);
                    Check.Equal(Client110BakalRaidModule.BakalPalacePhase2MonsterCode, run.Room.Monsters.Single().Code);
                    var frames = framesBySession[ctx.Session.Id];
                    var opening = frames.Single(f => f.Class == 0 && f.Opcode == 570);
                    Check.Bytes([1,0,1,0,0,1,0,0,0], opening.Body);
                    var direct = frames.Single(f => f.Class == 0 && f.Opcode == 27);
                    Check.True(frames.IndexOf(opening) < frames.IndexOf(direct));
                    Check.Equal((byte)0x3F, direct.Body[1]);
                    var room = frames.Single(f => f.Class == 0 && f.Opcode == 29).Body;
                    Check.Equal((byte)0xFF, room[^1]);
                    Check.Equal((byte)1, room[31]);
                    Check.True(room.AsSpan(13, 18).SequenceEqual(p2SpawnExt));
                    frames.Clear();
                }
                // 乱序加载，最后一名成员就绪时才向全团发布阶段，不依赖第二次 C2069。
                foreach (var ctx in new[] { r2, r0, r1 })
                {
                    await SendAsync(ctx, 37, new byte[8], 33);
                    var frames = framesBySession[ctx.Session.Id];
                    Check.True(!frames.Any(f => f.Class == 0 && f.Opcode == 29));
                    Check.Equal(ctx == r1, frames.Any(f => f.Class == 0 && f.Opcode == 570));
                }
                foreach (var member in red)
                {
                    var frames = framesBySession[member.Session.Id];
                    Check.Equal(1u, ParseSymbolsN570(frames.Single(f => f.Class == 0 && f.Opcode == 570).Body)[230]);
                    frames.Clear();
                }
                await SendAsync(r1, 2069, p2Req, 36);
                Check.True(red.All(c => framesBySession[c.Session.Id].Count == 0));
                if (resumedCombat)
                {
                    await SendAsync(r0, 654, new PacketWriter(9).U32(217).U32(5028).U8(0).Bytes(), 36);
                    foreach (var member in red)
                        framesBySession[member.Session.Id].Clear();
                }
                clock.AdvanceSeconds(26);
                await SendAsync(r0, 2069, p2Req, 37);
                Check.Equal(nextRun, r0.Session.Snapshot.Get<LocalDungeonState>()!.RunId);
                Check.True(red.All(c => framesBySession[c.Session.Id].Count == 0));
                var spoof = await SendAsync(r1, 654, new PacketWriter(9).U32(256).U32(1).U8(0).Bytes(), 38);
                Check.Equal("Client110BakalSymbolIgnored", spoof.Outcome);
                await SendAsync(r0, 72, [1,2,0], 39);
                foreach (var member in red)
                {
                    await SendAsync(member, 35, new PacketWriter(7).U16(480).U16(240).U8(5).U16(100).Bytes(), 40);
                    framesBySession[member.Session.Id].Clear();
                }
                clock.AdvanceSeconds(481);
                await SendAsync(r0, 2061, BuildC2061(100003149u, 1, 1), 41);
                foreach (var member in red)
                {
                    var frames = framesBySession[member.Session.Id];
                    var reset = frames.Single(f => f.Class == 0 && f.Opcode == 570 && ParseSymbolsN570(f.Body).ContainsKey(256));
                    Check.Bytes([1,0,1,0,0,0,0,0,0], reset.Body);
                    Check.True(frames.IndexOf(reset) < frames.FindIndex(f => f.Class == 0 && f.Opcode == 27));
                    Check.Equal(100007763u, member.Session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
                }
                return;
            }

            // 多人正殿 C2069(1,5)：3 名红队成员全部收到 DirectMoveN27(0x3F) + 1 帧首房 N29(1,5, CreateRoom=1, tail=0xFF, spawn=380,450)
            foreach (var (ctx, selfSlot) in new[]
            {
                (r0, (byte)0),
                (r1, (byte)1),
                (r2, (byte)2)
            })
            {
                var n27 = framesBySession[ctx.Session.Id].Single(f => f.Class == 0 && f.Opcode == 27).Body;
                Check.Equal((byte)1, n27[0]);
                Check.Equal(Client110DungeonPackets.DirectMoveKeepAllStateMask, n27[1]);
                var n29s = framesBySession[ctx.Session.Id].Where(f => f.Class == 0 && f.Opcode == 29).Select(f => f.Body).ToList();
                Check.Equal(1, n29s.Count);
                Check.Equal((byte)0xFF, n29s[0][^1]);
                Check.Equal((byte)1, n29s[0][31]);
                Check.True(n29s[0].AsSpan(13, 18).SequenceEqual(p2SpawnExt), $"slot={selfSlot} start-room N29 must carry clean spawn RoomExtension");
                Check.True(!framesBySession[ctx.Session.Id].Any(f => f.Class == 0 && f.Opcode == 30),
                    "Moving members must not receive premature N30 before C37");
                Check.Equal((byte)5, ctx.Session.Snapshot.Get<LocalDungeonState>()!.Room!.Y);
            }

            if (hard && !counterWeapon)
                return;

            // 3 名成员依次完成 (1,5) 首房加载上报 C37 -> 各自收到 N30 解锁，最后 1 人 C37 触发全团 N570(Symbol 230=1) 且无额外异人 N29 或 N488 弹窗
            foreach (var (ctx, selfSlot) in new[]
            {
                (r0, (byte)0),
                (r1, (byte)1),
                (r2, (byte)2)
            })
            {
                framesBySession[ctx.Session.Id].Clear();
                await SendAsync(ctx, 37, new byte[8], (ushort)(130 + selfSlot));
                Check.Equal(0, framesBySession[ctx.Session.Id].Count(f => f.Class == 0 && f.Opcode == 29));
                Check.True(framesBySession[ctx.Session.Id].Any(f => f.Class == 0 && f.Opcode == 30),
                    $"slot={selfSlot} must receive N30 after C37");
                Check.True(!framesBySession[ctx.Session.Id].Any(f => f.Class == 0 && f.Opcode == LocalServerNoticePackets.Opcode));

                framesBySession[ctx.Session.Id].Clear();
                await SendAsync(ctx, 37, new byte[8], (ushort)(140 + selfSlot));
                Check.Equal(0, framesBySession[ctx.Session.Id].Count(f => f.Class == 0 && f.Opcode == 29));
            }

            // 1b) 全员已在 (1,5) 后重复收到 C2069(1,5) -> 幂等跳过，绝不再发二次 N29 且不污染 CurrentLocation
            framesBySession[r0.Session.Id].Clear();
            framesBySession[r1.Session.Id].Clear();
            framesBySession[r2.Session.Id].Clear();
            var dupShift = await SendAsync(r0, 2069, p2Req, 33);
            Check.Equal("Client110BakalAfterMoveMap", dupShift.Outcome);
            Check.Equal(0, framesBySession[r0.Session.Id].Count(f => f.Class == 0 && f.Opcode == 29));
            Check.Equal(0, framesBySession[r1.Session.Id].Count(f => f.Class == 0 && f.Opcode == 29));

            // 2) 黄队 1 人单人正殿（撤回红队后全团收 N583(28, 24, 0, 0) 清零正殿限时，再由黄队进正殿） -> 单帧本机 N29(slot=0, CreateRoom=1, 18B)
            framesBySession[r0.Session.Id].Clear();
            framesBySession[y0.Session.Id].Clear();
            await SendAsync(r0, 72, [1, 2, 0], 34);
            Check.True(framesBySession[y0.Session.Id].Any(f => f.Class == 0 && f.Opcode == 583 && f.Body.Length == 13
                && (sbyte)f.Body[0] == Client110BakalRaidModule.TimerKeyPalaceCombatLimit
                && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(1, 4)) == Client110BakalRaidModule.TimerSlotPalaceCombatLimit
                && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(5, 4)) == 0u
                && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(9, 4)) == 0u),
                "Retreating from Bakal palace must broadcast N583(28, 24, 0, 0) clear timer");
            await SendAsync(y0, 2061, BuildC2061(100003149u, 1, 1), 35);
            await SendAsync(y0, 37, new byte[8], 36);
            if (y0.Session.Snapshot.Get<LocalDungeonState>()!.Room!.Y == 5)
            {
                await y0.Session.SubmitAsync(new LocalDungeonMoveCommand(1, 1) { AllowBakalAfterMoveMap = true });
                await y0.Session.SubmitAsync(new LocalDungeonLoadedCommand());
            }
            framesBySession[y0.Session.Id].Clear();
            var soloShift = await SendAsync(y0, 2069, p2Req, 37);
            Check.Equal("Client110BakalAfterMoveMap", soloShift.Outcome);
            var soloN29s = framesBySession[y0.Session.Id].Where(f => f.Class == 0 && f.Opcode == 29).Select(f => f.Body).ToList();
            Check.Equal(1, soloN29s.Count);
            Check.Equal((byte)0, soloN29s[0][^1]);
            Check.True(soloN29s[0].AsSpan(13, 18).SequenceEqual(p2Ext), "Solo N29 must preserve 18B RoomExtension");

            // 3) 绿队 2 人非独立切房门将 100003156 -> C2069(0,0) 仍保持双端各单帧 0xFF 零回归
            await SendAsync(g0, 2061, BuildC2061(100003156u, 0, 1), 38);
            await SendAsync(g0, 37, new byte[8], 39);
            await SendAsync(g1, 37, new byte[8], 40);
            framesBySession[g0.Session.Id].Clear();
            framesBySession[g1.Session.Id].Clear();
            byte[] gateReq = BuildC2069(0, 0, 120, 240);
            byte[] gateExt = gateReq.AsSpan(21, 18).ToArray();
            var gateShift = await SendAsync(g0, 2069, gateReq, 41);
            Check.Equal("Client110BakalAfterMoveMap", gateShift.Outcome);
            var g0N29 = framesBySession[g0.Session.Id].Single(f => f.Class == 0 && f.Opcode == 29).Body;
            var g1N29 = framesBySession[g1.Session.Id].Single(f => f.Class == 0 && f.Opcode == 29).Body;
            Check.Equal((byte)0xFF, g0N29[^1]);
            Check.Equal((byte)0xFF, g1N29[^1]);
            Check.Equal((byte)1, g0N29[31]);
            Check.Equal((byte)1, g1N29[31]);
            Check.True(g0N29.AsSpan(13, 18).SequenceEqual(gateExt), "Non-indiv gatekeeper leader N29 must preserve 18B RoomExtension");
            Check.True(g1N29.AsSpan(13, 18).SequenceEqual(gateExt), "Non-indiv gatekeeper mate N29 must preserve 18B RoomExtension");

            // 4) 掉队补迁入：红队重进正殿后模拟 r0 在 (1,5)、r1/r2 滞留 (1,1) -> 再收 C2069(1,5) 全队通过 DirectMoveN27(0x3F) 统一收敛至同一 RunId (1,5)
            byte[] c35Camp = new PacketWriter(7).U16(480).U16(240).U8(5).U16(100).Bytes();
            await SendAsync(r0, 35, c35Camp, 42);
            await SendAsync(r1, 35, c35Camp, 43);
            await SendAsync(r2, 35, c35Camp, 44);
            await SendAsync(y0, 72, [1, 2, 0], 45);
            clock.AdvanceSeconds(15);
            await SendAsync(r0, 2061, BuildC2061(100003149u, 2, 1), 46);
            Check.Equal(100007763u, r0.Session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
            await SendAsync(r0, 37, new byte[8], 47);
            await SendAsync(r1, 37, new byte[8], 48);
            await SendAsync(r2, 37, new byte[8], 49);
            await r1.Session.SubmitAsync(new LocalDungeonMoveCommand(1, 1) { AllowBakalAfterMoveMap = true });
            await r1.Session.SubmitAsync(new LocalDungeonLoadedCommand());
            await r2.Session.SubmitAsync(new LocalDungeonMoveCommand(1, 1) { AllowBakalAfterMoveMap = true });
            await r2.Session.SubmitAsync(new LocalDungeonLoadedCommand());
            framesBySession[r0.Session.Id].Clear();
            framesBySession[r1.Session.Id].Clear();
            framesBySession[r2.Session.Id].Clear();

            var stragglerShift = await SendAsync(r0, 2069, p2Req, 50);
            Check.Equal("Client110BakalAfterMoveMap", stragglerShift.Outcome);
            Guid convergedRunId = r0.Session.Snapshot.Get<LocalDungeonState>()!.RunId;
            foreach (var memberCtx in new[] { r0, r1, r2 })
            {
                var st = memberCtx.Session.Snapshot.Get<LocalDungeonState>()!;
                Check.Equal(convergedRunId, st.RunId);
                Check.Equal((byte)5, st.Room!.Y);
                Check.Equal((byte)0xFF, framesBySession[memberCtx.Session.Id].Single(f => f.Class == 0 && f.Opcode == 29).Body[^1]);
            }
        }
        finally
        {
            foreach (var s in sessions)
                await s.DisposeAsync();
        }
    }

    // -------------------------------------------------------------------------
    // Case 28: 4 人小队 Boss 控权对齐队长 (ActorId % 4 == LeaderSlot)、首房 N29=0xFF、
    //          首进正殿跳过 100007529 直落 100007434、以及 C2069(1,5) 延后至队长 C37 发布 N570(Symbol 230=1)
    // -------------------------------------------------------------------------
    private static async Task BakalFourPlayerBossHostAlignmentFirstRoomWildcardAndDeferredPhase2Regression()
    {
        static byte[] BuildC661(uint action, uint uid, uint val) => new PacketWriter(12).U32(action).U32(uid).U32(val).Bytes();
        static byte[] BuildC2061(uint dungeonId, int startX = 0, int startY = 0)
            => new PacketWriter(45).Raw(Make13ByteGarbage(0x91)).U32(dungeonId).U32(0).I32(startX).I32(startY).I32(0).I32(0).I32(0).I32(0).Bytes();
        static byte[] BuildC2069(uint x, uint y)
            => new PacketWriter(39)
                .Raw(Make13ByteGarbage(0x69))
                .U32(x).U32(y)
                .U8(1).U32(0xFF000000u).U8(0xFF)
                .U16(380).U16(450).U16(0xFFFF)
                .U16(50).U16(50).U16(0)
                .Bytes();
        static byte[] BuildC2073(uint loc) => new PacketWriter(17).Raw(Make13ByteGarbage(0x73)).U32(loc).Bytes();
        static ushort ReadFirstN29ActorKey(byte[] n29Body)
        {
            Check.Equal((byte)1, n29Body[31]);
            Check.True(n29Body[36] >= 1, "Expected at least one monster in N29");
            return BinaryPrimitives.ReadUInt16LittleEndian(n29Body.AsSpan(37 + 6, 2));
        }

        // 冰龙 100003150：(0,1) 前室 + (1,1) 冰龙 Boss 房
        var iceFront = new LocalDungeonRoom(0, 1, 100007439u, [], Gates: 1);
        var iceBoss = new LocalDungeonRoom(1, 1, 100007440u,
            [new LocalDungeonMonster(109014466u, 140, Type: 3, BlocksRoom: true) { NativeSpawnIndex = 10000u }], Gates: 4);
        var iceDragon = new LocalDungeonDefinition(100003150u, 1, 0, 1, 1, iceFront)
        {
            Rooms = [iceFront, iceBoss],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            IndividualMapMovement = true,
            AllowMoveWithLivingMonsters = true,
            EntryFatigueCost = 0, RoomFatigueCost = 0,
            DisableDrops = true, DisableClearReward = true, DisableExperience = true,
            UsesOrdinaryRewards = false, UsesOrdinaryMonsterDrops = false, ExperienceMultiplier = 0
        };

        // 巴卡尔正殿 100003149：双阶段 (1,1) 109014482 + (1,5) 109014483
        var p1Room = new LocalDungeonRoom(1, 1, 100007434u,
            [new LocalDungeonMonster(Client110BakalRaidModule.BakalPalacePhase1MonsterCode, 140, Type: 3, BlocksRoom: true) { NativeSpawnIndex = 10000u }], Gates: 0);
        var p1Side = new LocalDungeonRoom(2, 1, 100007435u, [], Gates: 4);
        var p2Room = new LocalDungeonRoom(1, 5, 100007763u,
            [new LocalDungeonMonster(Client110BakalRaidModule.BakalPalacePhase2MonsterCode, 140, Type: 3, BlocksRoom: true) { NativeSpawnIndex = 10000u }], Gates: 0);
        var palace = new LocalDungeonDefinition(100003149u, 1, 0, 1, 5, p1Room)
        {
            Rooms = [p1Room, p1Side, p2Room],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            IndividualMapMovement = true,
            AllowMoveWithLivingMonsters = true,
            EntryFatigueCost = 0, RoomFatigueCost = 0,
            DisableDrops = true, DisableClearReward = true, DisableExperience = true,
            UsesOrdinaryRewards = false, UsesOrdinaryMonsterDrops = false, ExperienceMultiplier = 0
        };

        var dungeons = new MultiBakalDungeonCatalog([iceDragon, palace]);
        var templates = new BakalRewardTemplates();
        var towns = new BakalCampTownRoutes();
        var quests = new EmptyQuestCatalog();
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261201, 10000, 8000);
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], progression, LocalQuestState.Empty, Initialized: true);

        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero));
        var opts = new Client110BakalRaidOptions(
            Clock: clock,
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            EnableEmptyPalaceAnger: false,
            EnableAngerAndTimeoutFailure: false);
        var coord = new Client110BakalRaidModule.Client110BakalRaidCoordinator(opts);
        var entryMod = new LocalEntryModule(new InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);
        var routes = Client110DungeonModule.Routes(entryMod.Routes(), quests);
        routes = Client110BakalRaidModule.Routes(routes, opts, coord);
        var routeMap = routes
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        var allContexts = new List<RouteContext>();
        var sessions = new List<GameSession>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();

        async Task<RouteContext> SpawnAsync(ushort uid, string name, ushort udpPort, int initialNextActor)
        {
            var store = new InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, chain);
            chain = new LocalMailboxPresentationExecutor(chain);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChainExecutor(chain);

            var session = new GameSession(64, chain);
            sessions.Add(session);
            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 2, 500, 240, 0, 0, SampleHash) { Gameplay = profile };
            var acc = new LocalAccountSnapshot($"cloud:{uid}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 100_000, Coin = 20 };
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 2, 500, 240, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false,
                RelaxedClient110Admission = true
            };
            var peerState = new LocalPartyPeerState(acc.OwnerGuid, acc.Epoch,
                new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, udpPort, 1, 1400), 1);
            var actorSpace = new LocalDungeonActorSpace(session.Id, initialNextActor);
            store.Seed(acc, assets);
            await session.SubmitAsync(new SeedStateCommand(acc, assets, chan, peerState));
            await session.SubmitAsync(new SeedStateCommand(actorSpace));

            var sent = new List<WirePacket>();
            framesBySession[session.Id] = sent;
            var ctx = new RouteContext(
                session,
                (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
                (_, _) => ValueTask.CompletedTask)
            {
                AuthenticatedAccount = acc.Account,
                ChannelId = Client110BakalRaidPackets.ChannelId,
                Client110Bridge = true,
                TrySendBatch = (batch, guard) =>
                {
                    if (!guard()) return false;
                    foreach (var raw in batch)
                        sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return true;
                },
                FindOnlinePeer = sid => allContexts.FirstOrDefault(c => c.Session.Id == sid),
                OnlinePeers = () => allContexts
            };
            allContexts.Add(ctx);
            return ctx;
        }

        async Task<RouteResult> SendAsync(RouteContext ctx, ushort op, byte[] body, ushort seq)
        {
            var pkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []);
            return await routeMap[op].HandleAsync(pkt, ctx, CancellationToken.None);
        }

        try
        {
            // 刻意给队长设置非对齐的初始 NextActor = 1381（1381 % 4 == 1），复现 850a 实机偏移
            var p0 = await SpawnAsync(9701, "Red0", 19701, initialNextActor: 1381);
            var p1 = await SpawnAsync(9702, "Red1", 19702, initialNextActor: 402);
            var p2 = await SpawnAsync(9703, "Red2", 19703, initialNextActor: 402);
            var p3 = await SpawnAsync(9704, "Red3", 19704, initialNextActor: 402);
            var party = new[] { p0, p1, p2, p3 };

            await SendAsync(p0, 656, BuildC656(8, "4P-HostAlign"), 1);
            for (int i = 1; i < 4; i++)
            {
                ushort uid = (ushort)(9701 + i);
                await SendAsync(party[i], 10, new PacketWriter(15).U16(9701).U8(10).U32(100).U32(60000).U32(0).Bytes(), (ushort)(2 + i * 2));
                await SendAsync(p0, 11, new PacketWriter(7).U16(uid).U8(10).U32(0).Bytes(), (ushort)(3 + i * 2));
            }
            for (int i = 0; i < 4; i++)
                await SendAsync(p0, 661, BuildC661(0, (uint)(9701 + i), 1), (ushort)(20 + i));
            await SendAsync(p0, 658, new byte[4], 30);

            // 1) 4 人队（LeaderSlot=0）进冰龙 100003150：
            //    - 4 人首房 N29 尾字节全为 0xFF（避免 0x46c02de 跳过队友）
            //    - 冰龙 Boss ActorId % 8 == 0（对齐 DNF.exe 0x471f5a0 模数 8，归队长 P0 控制）
            foreach (var m in party) framesBySession[m.Session.Id].Clear();
            var enterIce = await SendAsync(p0, 2061, BuildC2061(100003150u, 0, 1), 31);
            Check.Equal("Client110BakalDirectMoveAccepted", enterIce.Outcome);
            ushort iceBossActor = 0;
            foreach (var m in party)
            {
                var n29 = framesBySession[m.Session.Id].Single(f => f.Class == 0 && f.Opcode == 29).Body;
                Check.Equal((byte)0xFF, n29[^1]);
                ushort key = ReadFirstN29ActorKey(n29);
                if (iceBossActor == 0) iceBossActor = key;
                Check.Equal(iceBossActor, key);
            }
            Check.Equal(0, iceBossActor % 8);
            foreach (var m in party) await SendAsync(m, 37, new byte[8], 32);

            // 2) 撤退后通过 C121 将队长委任给槽 2 的 P2，4 人首进巴卡尔正殿 100003149：
            //    - 首进落入 100007529.map 王座登场演出图（Boss 控权归队长 P2）；
            //    - 4 人首房 N29 尾字节全为 0xFF；
            //    - 一阶段巴卡尔 (1,1) ActorId % 8 == 2（归新队长 P2）；
            //    - 二阶段 C2069(1,5) 巴卡尔 ActorId % 8 == 2（步进 8 对齐，依然归新队长 P2）；
            //    - C2069(1,5) 当场不抢发 N570；P1、P2、P0 陆续发 C37 仍等待未就绪的 P3；最后一名在线成员 P3 发 C37 后一次性向全团广播 N570(Symbol 230=1)！
            await SendAsync(p0, 2073, BuildC2073(2), 33);
            byte[] c35Camp = new PacketWriter(7).U16(480).U16(240).U8(5).U16(100).Bytes();
            foreach (var m in party) await SendAsync(m, 35, c35Camp, 34);
            var transfer = await SendAsync(p0, LocalPartyPeerPackets.TransferLeaderOpcode, [2], 35);
            Check.Equal("Client110BakalPartyLeaderTransferred", transfer.Outcome);
            clock.AdvanceSeconds(15);

            foreach (var m in party) framesBySession[m.Session.Id].Clear();
            var enterPalace = await SendAsync(p2, 2061, BuildC2061(100003149u, 2, 1), 36);
            Check.Equal("Client110BakalDirectMoveAccepted", enterPalace.Outcome);
            ushort bakalP1Actor = 0;
            foreach (var m in party)
            {
                var run = m.Session.Snapshot.Get<LocalDungeonState>()!;
                Check.Equal(Client110BakalRaidModule.BakalPalaceFirstEnterMapId, run.Room!.MapId);
                var n29 = framesBySession[m.Session.Id].Single(f => f.Class == 0 && f.Opcode == 29).Body;
                Check.Equal((byte)0xFF, n29[^1]);
                ushort key = ReadFirstN29ActorKey(n29);
                if (bakalP1Actor == 0) bakalP1Actor = key;
                Check.Equal(bakalP1Actor, key);
            }
            Check.Equal(2, bakalP1Actor % 8);
            foreach (var m in party) await SendAsync(m, 37, new byte[8], 37);

            foreach (var m in party) framesBySession[m.Session.Id].Clear();
            var shift = await SendAsync(p2, 2069, BuildC2069(1, 5), 38);
            Check.Equal("Client110BakalAfterMoveMap", shift.Outcome);
            ushort bakalP2Actor = 0;
            foreach (var m in party)
            {
                var n27 = framesBySession[m.Session.Id].Single(f => f.Class == 0 && f.Opcode == 27).Body;
                Check.Equal((byte)1, n27[0]);
                Check.Equal(Client110DungeonPackets.DirectMoveKeepAllStateMask, n27[1]);
                var n29 = framesBySession[m.Session.Id].Single(f => f.Class == 0 && f.Opcode == 29).Body;
                Check.Equal((byte)0xFF, n29[^1]);
                ushort key = ReadFirstN29ActorKey(n29);
                if (bakalP2Actor == 0) bakalP2Actor = key;
                Check.Equal(bakalP2Actor, key);
                Check.True(!framesBySession[m.Session.Id].Any(f => f.Class == 0 && f.Opcode == 570),
                    "C2069(1,5) must not publish N570(Symbol 230=1) before all party members finish C37");
                Check.True(!framesBySession[m.Session.Id].Any(f => f.Class == 0 && f.Opcode == LocalServerNoticePackets.Opcode),
                    "C2069(1,5) must not emit modal server notice popup");
            }
            Check.True(bakalP2Actor > bakalP1Actor);
            Check.Equal(2, bakalP2Actor % 8);

            // P1、队长 P2、P0 先后完成 (1,5) 加载，但 P3 仍在 Loading -> 暂不抢发 N570(Symbol 230=1)
            foreach (var m in party) framesBySession[m.Session.Id].Clear();
            await SendAsync(p1, 37, new byte[8], 39);
            await SendAsync(p2, 37, new byte[8], 40);
            await SendAsync(p0, 37, new byte[8], 41);
            foreach (var m in party)
                Check.True(!framesBySession[m.Session.Id].Any(f => f.Class == 0 && f.Opcode == 570),
                    "N570(Symbol 230=1) must wait until every online party member in (1,5) finishes C37");

            // 最后一名队友 P3 完成 (1,5) 加载 -> 一次性向 4 人广播 N570(Symbol 230=1)，且不弹模态提示框
            await SendAsync(p3, 37, new byte[8], 42);
            foreach (var m in party)
            {
                var n570 = framesBySession[m.Session.Id].Single(f => f.Class == 0 && f.Opcode == 570);
                Check.Equal(1u, ParseSymbolsN570(n570.Body)[Client110BakalRaidModule.SymbolBakalPhase]);
                Check.True(!framesBySession[m.Session.Id].Any(f => f.Class == 0 && f.Opcode == LocalServerNoticePackets.Opcode),
                    "Final teammate C37 on (1,5) must not emit modal server notice popup");
            }

            // 重复上报 C37 -> 幂等不重复广播 N570
            foreach (var m in party) framesBySession[m.Session.Id].Clear();
            await SendAsync(p2, 37, new byte[8], 43);
            foreach (var m in party)
                Check.True(!framesBySession[m.Session.Id].Any(f => f.Class == 0 && f.Opcode == 570),
                    "Duplicate C37 must not duplicate phase-two N570");

            // 3) 校验 DNF.exe 0x471f5a0 控权槽位映射与 3 人队（复现 930%8=2 vs 942%8=6 分裂场景）及稀疏槽位 [0,2] 对齐：
            Check.Equal(2, Client110BakalRaidModule.Client110BakalRaidCoordinator.ResolveClientControlHostSlot(930, [0, 1, 2]));
            Check.Equal(0, Client110BakalRaidModule.Client110BakalRaidCoordinator.ResolveClientControlHostSlot(942, [0, 1, 2]));
            Check.Equal(0, Client110BakalRaidModule.Client110BakalRaidCoordinator.ResolveClientControlHostSlot(1668, [0, 1]));
            Check.Equal(2, Client110BakalRaidModule.Client110BakalRaidCoordinator.ResolveClientControlHostSlot(938, [0, 2]));

            // 独立 3 人攻坚团：初始 NextActor=929（旧 %3 对齐会选 930 导致 930%8=2 落到第 3 人），现必须对齐 936 (%8==0) 归队长 Y0！
            var y0 = await SpawnAsync(9711, "Yel0", 19711, initialNextActor: 929);
            var y1 = await SpawnAsync(9712, "Yel1", 19712, initialNextActor: 402);
            var y2 = await SpawnAsync(9713, "Yel2", 19713, initialNextActor: 402);
            await SendAsync(y0, 656, BuildC656(8, "3P-And-Sparse"), 49);
            foreach (ushort yUid in new ushort[] { 9712, 9713 })
            {
                var applicant = yUid == 9712 ? y1 : y2;
                await SendAsync(applicant, 10, new PacketWriter(15).U16(9711).U8(10).U32(100).U32(60000).U32(0).Bytes(), 50);
                await SendAsync(y0, 11, new PacketWriter(7).U16(yUid).U8(10).U32(0).Bytes(), 51);
            }
            foreach (ushort yUid in new ushort[] { 9711, 9712, 9713 })
                await SendAsync(y0, 661, BuildC661(0, yUid, 1), 52);
            await SendAsync(y0, 658, new byte[4], 53);

            foreach (var ym in new[] { y0, y1, y2 }) framesBySession[ym.Session.Id].Clear();
            var yelIce = await SendAsync(y0, 2061, BuildC2061(100003150u, 0, 1), 55);
            Check.Equal("Client110BakalDirectMoveAccepted", yelIce.Outcome);
            ushort yelIceBoss = ReadFirstN29ActorKey(framesBySession[y0.Session.Id].Single(f => f.Class == 0 && f.Opcode == 29).Body);
            Check.Equal(0, yelIceBoss % 8);
            Check.Equal(0, Client110BakalRaidModule.Client110BakalRaidCoordinator.ResolveClientControlHostSlot(yelIceBoss, [0, 1, 2]));
            foreach (var ym in new[] { y0, y1, y2 }) await SendAsync(ym, 37, new byte[8], 56);
            await SendAsync(y0, 2073, BuildC2073(2), 57);
            foreach (var ym in new[] { y0, y1, y2 }) await SendAsync(ym, 35, c35Camp, 58);
            clock.AdvanceSeconds(10);

            // 制造稀疏物理槽位 [0, 2] 且队长在 slot=2（将队长转给 Y2 后让 slot=1 的 Y1 发 C657 退团，触发冻结槽位空洞 [0, 2]）
            var yelTransfer = await SendAsync(y0, LocalPartyPeerPackets.TransferLeaderOpcode, [2], 59);
            Check.Equal("Client110BakalPartyLeaderTransferred", yelTransfer.Outcome);
            await SendAsync(y1, 657, new PacketWriter(2).U16(9712).Bytes(), 60);
            clock.AdvanceSeconds(10);
            foreach (var ym in new[] { y0, y2 }) framesBySession[ym.Session.Id].Clear();
            var sparseDragon = await SendAsync(y2, 2061, BuildC2061(100003150u, 0, 1), 61);
            Check.Equal("Client110BakalDirectMoveAccepted", sparseDragon.Outcome);
            ushort sparseBoss = ReadFirstN29ActorKey(framesBySession[y2.Session.Id].Single(f => f.Class == 0 && f.Opcode == 29).Body);
            Check.Equal(2, sparseBoss % 8);
            Check.Equal(2, Client110BakalRaidModule.Client110BakalRaidCoordinator.ResolveClientControlHostSlot(sparseBoss, [0, 2]));

            // 4) 慢队友 3 秒超时兜底验证（使用短超时 50ms 独立攻坚实例）：队长已 C37、队友卡在 Loading 超时后仍向全团兜底发布 N570(Symbol 230=1)
            var fastTimeoutOpts = opts with { Phase2PublishTimeoutMs = 50 };
            var fastCoord = new Client110BakalRaidModule.Client110BakalRaidCoordinator(fastTimeoutOpts);
            var fastRoutes = Client110DungeonModule.Routes(entryMod.Routes(), quests);
            fastRoutes = Client110BakalRaidModule.Routes(fastRoutes, fastTimeoutOpts, fastCoord);
            var fastMap = fastRoutes
                .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
                .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);
            Task<RouteResult> SendFastAsync(RouteContext ctx, ushort op, byte[] body, ushort seq)
                => fastMap[op].HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []), ctx, CancellationToken.None).AsTask();

            var t0 = await SpawnAsync(9721, "Time0", 19721, initialNextActor: 929);
            var t1 = await SpawnAsync(9722, "Time1", 19722, initialNextActor: 402);
            await SendFastAsync(t0, 656, BuildC656(8, "TimeoutFallback"), 70);
            await SendFastAsync(t1, 10, new PacketWriter(15).U16(9721).U8(10).U32(100).U32(60000).U32(0).Bytes(), 71);
            await SendFastAsync(t0, 11, new PacketWriter(7).U16(9722).U8(10).U32(0).Bytes(), 72);
            await SendFastAsync(t0, 661, BuildC661(0, 9721, 1), 73);
            await SendFastAsync(t0, 661, BuildC661(0, 9722, 1), 74);
            await SendFastAsync(t0, 658, new byte[4], 75);
            await SendFastAsync(t0, 2061, BuildC2061(100003149u, 2, 1), 76);
            await SendFastAsync(t0, 37, new byte[8], 77);
            await SendFastAsync(t1, 37, new byte[8], 78);

            framesBySession[t0.Session.Id].Clear();
            framesBySession[t1.Session.Id].Clear();
            await SendFastAsync(t0, 2069, BuildC2069(1, 5), 79);
            framesBySession[t0.Session.Id].Clear();
            framesBySession[t1.Session.Id].Clear();
            // 仅队长 t0 上报 C37，t1 模拟卡加载迟迟不报 C37
            await SendFastAsync(t0, 37, new byte[8], 80);
            Check.True(!framesBySession[t0.Session.Id].Any(f => f.Class == 0 && f.Opcode == 570),
                "Before timeout, N570 must still wait for stalled teammate t1");

            // 等待超时兜底触发
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (DateTime.UtcNow < deadline && !framesBySession[t0.Session.Id].Any(f => f.Class == 0 && f.Opcode == 570))
                await Task.Delay(15);

            foreach (var tm in new[] { t0, t1 })
            {
                var fallbackN570 = framesBySession[tm.Session.Id].Single(f => f.Class == 0 && f.Opcode == 570);
                Check.Equal(1u, ParseSymbolsN570(fallbackN570.Body)[Client110BakalRaidModule.SymbolBakalPhase]);
            }
            // 超时发布后慢队友 t1 再补报 C37 -> 幂等不再重复发 N570
            framesBySession[t0.Session.Id].Clear();
            framesBySession[t1.Session.Id].Clear();
            await SendFastAsync(t1, 37, new byte[8], 81);
            Check.Equal(0, framesBySession[t0.Session.Id].Count(f => f.Class == 0 && f.Opcode == 570));
            Check.Equal(0, framesBySession[t1.Session.Id].Count(f => f.Class == 0 && f.Opcode == 570));
        }
        finally
        {
            foreach (var s in sessions)
                await s.DisposeAsync();
        }
    }

    private static async Task BakalDirectMoveSpawnCoordinatesAndC45RoomExtensionRegression()
    {
        // 1. 协议单元：BuildRoomExtensionForSpawn 精确对齐 DNF.exe 0x4a016c0 18B 布局与安全回退
        byte[] extCamp = Client110DungeonPackets.BuildRoomExtensionForSpawn(1396, 270, 80, 60);
        Check.Equal(18, extCamp.Length);
        Check.Equal((byte)0xFF, extCamp[4]);
        Check.Equal((byte)0xFF, extCamp[5]);
        Check.Equal((short)1396, BinaryPrimitives.ReadInt16LittleEndian(extCamp.AsSpan(6, 2)));
        Check.Equal((short)270, BinaryPrimitives.ReadInt16LittleEndian(extCamp.AsSpan(8, 2)));
        Check.Equal((short)-1, BinaryPrimitives.ReadInt16LittleEndian(extCamp.AsSpan(10, 2)));
        Check.Equal((short)80, BinaryPrimitives.ReadInt16LittleEndian(extCamp.AsSpan(12, 2)));
        Check.Equal((short)60, BinaryPrimitives.ReadInt16LittleEndian(extCamp.AsSpan(14, 2)));
        Check.Equal((short)0, BinaryPrimitives.ReadInt16LittleEndian(extCamp.AsSpan(16, 2)));
        Check.Equal(0, Client110DungeonPackets.BuildRoomExtensionForSpawn(0, 0, 0, 0).Length);
        Check.Equal(0, Client110DungeonPackets.BuildRoomExtensionForSpawn(-1, 200, 50, 50).Length);
        Check.Equal(0, Client110DungeonPackets.BuildRoomExtensionForSpawn(40000, 200, 50, 50).Length);

        static byte[] BuildC2061(int dungeonId, int startX, int startY, int spawnX, int spawnY, int widthX, int widthY)
            => new PacketWriter(45)
                .Raw(Make13ByteGarbage(0x61))
                .I32(dungeonId).U32(0)
                .I32(startX).I32(startY)
                .I32(spawnX).I32(spawnY)
                .I32(widthX).I32(widthY)
                .Bytes();

        static byte[] BuildC45WithExt(byte x, byte y, ReadOnlySpan<byte> ext18)
        {
            byte[] buf = new byte[118];
            buf[0] = x;
            buf[1] = y;
            ext18.CopyTo(buf.AsSpan(100, 18));
            return buf;
        }

        // 构造走廊 100003160 (0,0)<->(1,0) 与冰龙 100003150 (0,1)<->(1,1)
        var corr0 = new LocalDungeonRoom(0, 0, 100007497u, [], Gates: 1);
        var corr1 = new LocalDungeonRoom(1, 0, 100007498u, [], Gates: 4);
        var kingsRoad = new LocalDungeonDefinition(100003160u, 1, 0, 1, 0, corr0)
        {
            Rooms = [corr0, corr1],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0, RoomFatigueCost = 0,
            DisableDrops = true, DisableClearReward = true, DisableExperience = true,
            UsesOrdinaryRewards = false, UsesOrdinaryMonsterDrops = false, ExperienceMultiplier = 0
        };
        var icePre = new LocalDungeonRoom(0, 1, 100007439u, [], Gates: 1);
        var iceBoss = new LocalDungeonRoom(1, 1, 100007440u,
            [new LocalDungeonMonster(109014474u, 140, Type: 3, BlocksRoom: true) { NativeSpawnIndex = 10000u }], Gates: 4);
        var iceDragon = new LocalDungeonDefinition(100003150u, 1, 0, 1, 1, icePre)
        {
            Rooms = [icePre, iceBoss],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            IndividualMapMovement = true,
            AllowMoveWithLivingMonsters = true,
            EntryFatigueCost = 0, RoomFatigueCost = 0,
            DisableDrops = true, DisableClearReward = true, DisableExperience = true,
            UsesOrdinaryRewards = false, UsesOrdinaryMonsterDrops = false, ExperienceMultiplier = 0
        };

        var dungeons = new MultiBakalDungeonCatalog([kingsRoad, iceDragon]);
        var templates = new BakalRewardTemplates();
        var towns = new BakalCampTownRoutes();
        var quests = new EmptyQuestCatalog();
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261202, 10000, 8000);
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], progression, LocalQuestState.Empty, Initialized: true);

        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 2, 5, 0, 0, TimeSpan.Zero));
        var opts = new Client110BakalRaidOptions(
            Clock: clock,
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            EnableEmptyPalaceAnger: false,
            EnableAngerAndTimeoutFailure: false);
        var coord = new Client110BakalRaidModule.Client110BakalRaidCoordinator(opts);
        var entryMod = new LocalEntryModule(new InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);
        var routes = Client110DungeonModule.Routes(entryMod.Routes(), quests);
        routes = Client110BakalRaidModule.Routes(routes, opts, coord);
        var routeMap = routes
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        var allContexts = new List<RouteContext>();
        var sessions = new List<GameSession>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();

        async Task<RouteContext> SpawnAsync(ushort uid, string name, ushort udpPort)
        {
            var store = new InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, chain);
            chain = new LocalMailboxPresentationExecutor(chain);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            chain = new SeedChainExecutor(chain);

            var session = new GameSession(64, chain);
            sessions.Add(session);
            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 2, 500, 240, 0, 0, SampleHash) { Gameplay = profile };
            var acc = new LocalAccountSnapshot($"cloud:{uid}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = 100_000, Coin = 20 };
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 2, 500, 240, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false,
                RelaxedClient110Admission = true
            };
            var peerState = new LocalPartyPeerState(acc.OwnerGuid, acc.Epoch,
                new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, udpPort, 1, 1400), 1);
            store.Seed(acc, assets);
            await session.SubmitAsync(new SeedStateCommand(acc, assets, chan, peerState));

            var sent = new List<WirePacket>();
            framesBySession[session.Id] = sent;
            var ctx = new RouteContext(
                session,
                (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
                (_, _) => ValueTask.CompletedTask)
            {
                AuthenticatedAccount = acc.Account,
                ChannelId = Client110BakalRaidPackets.ChannelId,
                Client110Bridge = true,
                TrySendBatch = (batch, guard) =>
                {
                    if (!guard()) return false;
                    foreach (byte[] raw in batch)
                        sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return true;
                },
                FindOnlinePeer = sid => allContexts.FirstOrDefault(c => c.Session.Id == sid),
                OnlinePeers = () => allContexts
            };
            allContexts.Add(ctx);
            return ctx;
        }

        async Task<RouteResult> SendAsync(RouteContext ctx, ushort op, byte[] body, ushort seq)
        {
            var pkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []);
            return await routeMap[op].HandleAsync(pkt, ctx, CancellationToken.None);
        }

        try
        {
            var leader = await SpawnAsync(2301, "DoorLead", 23301);
            var member = await SpawnAsync(2302, "DoorMate", 23302);
            await SendAsync(leader, 656, BuildC656(8, "DoorSpawn"), 1);
            await SendAsync(member, 10, new PacketWriter(15).U16(2301).U8(10).U32(100).U32(60000).U32(0).Bytes(), 2);
            await SendAsync(leader, 11, new PacketWriter(7).U16(2302).U8(10).U32(0).Bytes(), 3);
            await SendAsync(leader, 661, new PacketWriter(12).U32(0).U32(2301u).U32(1).Bytes(), 4);
            await SendAsync(leader, 661, new PacketWriter(12).U32(0).U32(2302u).U32(1).Bytes(), 5);
            await SendAsync(leader, 658, new byte[4], 6);

            // 2. C2061 跨图进入走廊 100003160 (0,0) 带门坐标 (3, 252, 100, 100) -> 队长与跟随队友首房 N29 均写入精确落点
            framesBySession[leader.Session.Id].Clear();
            framesBySession[member.Session.Id].Clear();
            var enterCorr = await SendAsync(leader, 2061, BuildC2061(100003160, 0, 0, 3, 252, 100, 100), 10);
            Check.Equal("Client110BakalDirectMoveAccepted", enterCorr.Outcome);
            foreach (var ctx in new[] { leader, member })
            {
                var n29 = framesBySession[ctx.Session.Id].Last(f => f.Class == 0 && f.Opcode == 29);
                Check.Equal((byte)0, n29.Body[0]);
                Check.Equal((byte)0, n29.Body[1]);
                Check.Equal((short)3, BinaryPrimitives.ReadInt16LittleEndian(n29.Body.AsSpan(13 + 6, 2)));
                Check.Equal((short)252, BinaryPrimitives.ReadInt16LittleEndian(n29.Body.AsSpan(13 + 8, 2)));
                Check.Equal((short)-1, BinaryPrimitives.ReadInt16LittleEndian(n29.Body.AsSpan(13 + 10, 2)));
                Check.Equal((short)100, BinaryPrimitives.ReadInt16LittleEndian(n29.Body.AsSpan(13 + 12, 2)));
                Check.Equal((short)100, BinaryPrimitives.ReadInt16LittleEndian(n29.Body.AsSpan(13 + 14, 2)));
            }
            await SendAsync(leader, 37, new byte[8], 11);
            await SendAsync(member, 37, new byte[8], 12);

            // 3. C45 走廊内切房 (0,0)->(1,0) 携带自定义 18B RoomExtension -> 队长与队友同步 N29 均原样透传
            byte[] customC45Ext = Client110DungeonPackets.BuildRoomExtensionForSpawn(420, 180, 60, 40);
            customC45Ext[4] = 2; // 模拟从上门进入的 dir1=2
            framesBySession[leader.Session.Id].Clear();
            framesBySession[member.Session.Id].Clear();
            await SendAsync(leader, 45, BuildC45WithExt(1, 0, customC45Ext), 13);
            foreach (var ctx in new[] { leader, member })
            {
                var n29 = framesBySession[ctx.Session.Id].Last(f => f.Class == 0 && f.Opcode == 29);
                Check.Equal((byte)1, n29.Body[0]);
                Check.Equal((byte)0, n29.Body[1]);
                Check.True(n29.Body.AsSpan(13, 18).SequenceEqual(customC45Ext),
                    "C45 18B RoomExtension must be passed through verbatim to both mover and synced teammate N29");
            }
            await SendAsync(leader, 37, new byte[8], 14);
            await SendAsync(member, 37, new byte[8], 15);

            // 4. C2061 请求冰龙 100003150 (0,1) 带坐标 (999, 333, 80, 80)，因服务端重定向直达 (1,1) -> 必须安全回退 DefaultRoomExtension
            framesBySession[leader.Session.Id].Clear();
            framesBySession[member.Session.Id].Clear();
            await SendAsync(leader, 2061, BuildC2061(100003150, 0, 1, 999, 333, 80, 80), 16);
            foreach (var ctx in new[] { leader, member })
            {
                var n29 = framesBySession[ctx.Session.Id].Last(f => f.Class == 0 && f.Opcode == 29);
                Check.Equal((byte)1, n29.Body[0]);
                Check.Equal((byte)1, n29.Body[1]);
                Check.True(n29.Body.AsSpan(13, 18).SequenceEqual(Client110DungeonPackets.DefaultRoomExtension),
                    "Redirected C2061 target room must fall back to DefaultRoomExtension instead of applying old room pixels");
            }
        }
        finally
        {
            foreach (var s in sessions)
                await s.DisposeAsync();
        }
    }

    private sealed class BakalPhaseAPetGrowthCatalog : ILocalPetGrowthCatalog, ILocalPetCareCatalog
    {
        private const string Table = "2 5 9 15 23 33 44 57 71 88 106 126 148 171 196 223 252 283 315 350 388 429 472 517 565 615 668 725 785 849 918 993 1073 1158 1245 1335 1430 1532 1642 1759 1879 2011 2151 2301 2464 2639 2829 3049 3294 3564 3879 4229 4629 5079 5579";
        public bool IsClient110 => true;
        public LocalPetCareDefinition Pet { get; } = new(100330838, SampleHash, 258, SampleHash, 1, 20, 1, 20, 60, 360, 100, 10, SampleHash);
        public LocalPetGrowthDefinition Definition => Serve100.Infrastructure.Resources.LocalPetGrowthCatalog.Parse(Pet, Table, SampleHash);
        public LocalPetGrowthDefinition? Get(uint id) => id == 100330838 ? Definition : null;
        public LocalPetCareDefinition? GetPet(uint id) => id == 100330838 ? Pet : null;
        public LocalPetFeedDefinition? GetFeed(uint id) => null;
    }

    private sealed class BakalCampTownRoutes : ILocalTownRoutes
    {
        public bool IsRoom(ushort town, ushort area) => town == 38 && area == 1;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => town is 38 or 152;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => to.Town == from.Town;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => new(38, 0, 562, 234, 0);
        public LocalTownPoint? ChannelEntry(ushort town, LocalCharacter character) => new(town, 0, 562, 234, 0);
        public int? DungeonGate(ushort town, ushort area) => (town, area) switch
        {
            (152, 2) => 198,
            (152, 3) => 118,
            (152, 4) => 119,
            _ => null
        };
    }

    private sealed class SingleBakalDungeonCatalog(LocalDungeonDefinition definition) : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate, byte level)
            => gate is 198 or 118 or 119 ? [definition.Id] : [];
        public LocalDungeonDefinition? Get(int gate, uint id, byte level)
            => gate is 198 or 118 or 119 && id == definition.Id ? definition : null;
    }

    private sealed class MultiBakalDungeonCatalog(IReadOnlyList<LocalDungeonDefinition> definitions) : ILocalDungeonCatalog
    {
        private readonly Dictionary<uint, LocalDungeonDefinition> _byId = definitions.ToDictionary(d => d.Id);
        private readonly ImmutableArray<uint> _ids = definitions.Select(d => d.Id).ToImmutableArray();

        public ImmutableArray<uint> Available(int gate, byte level)
            => gate is 198 or 118 or 119 ? _ids : [];

        public LocalDungeonDefinition? Get(int gate, uint id, byte level)
            => gate is 198 or 118 or 119 && _byId.TryGetValue(id, out var def) ? def : null;
    }

    private sealed class EmptyQuestCatalog : ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id) => null;
        public ImmutableArray<LocalQuestDefinition> All { get; } = [];
        public uint ExperienceReward(LocalQuestDefinition quest, byte level) => 0;
    }

    private sealed class SyntheticProgressionCatalog : ILocalProgressionCatalog
    {
        public byte EffectiveMaxLevel => 110;
        public long ThresholdForNext(byte level) => 1000;
        public ushort SkillPointsAtLevel(byte level) => 10;
        public LocalCharacterStats Growth(byte job, byte level, byte growType, LocalCharacterStats saved) => saved;
    }

    private sealed class FixedExpCatalog : ILocalDungeonExperienceCatalog
    {
        public string Hash => SampleHash;
        public uint Reward(uint monsterLevel, uint playerLevel, uint type, decimal multiplier) => 0;
    }
}
