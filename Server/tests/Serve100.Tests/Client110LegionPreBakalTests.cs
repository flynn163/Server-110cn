using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>
/// 110CN 军团本（81 伊斯大陆四小龙、84 大魔法师的次元回廊）与机械崛起：开战（82）全链路验证：
/// 1. Client110PacketCodec AES 块零填充裁剪往返验证（C2042~C2046/C2079 含 13B 栈垃圾头 + C1645）；
/// 2. 全部 S2C Notice 与 ACK 精确字节数断言（N2260=1772B, N2261=1605B, N2262=84B, N2263=79B, N2264=3B,
///    N2322=107B, N2323=3B, N2324=805B, N2290=256B, N2291=12B, N2292 变长 29B/件, ACK2064 成功 0B/失败 20B）；
/// 3. 伊斯大陆（81）四小龙单刷端到端状态机闭环（含 C2042/C2046/C2044/C2058/C1645/C2045 + 结算奖励）；
/// 4. 次元回廊（84）含超越 4 档单刷端到端状态机闭环（含 C2042/C2079/C2044/C2045 + N2322/N2324）；
/// 5. 机械崛起：开战（82）单刷端到端状态机闭环（C2064 反转 0B ACK -> N2290/N2291 + 严格模式 20B 失败 + 透传）；
/// 6. 频道 81~84 目录发布与 100 级零回归 + C39 跨版本旧任务容错验证（TolerateCrossVersionActive）。
/// </summary>
public static partial class Client110LegionPreBakalTests
{
    private const int EmbeddedHeaderBytes = 13;
    private static readonly string SampleHash = new('A', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Pre-Bakal named board cells select their native maps and dynamic actors keep later room identities stable",
            PreBakalNamedMapsAndDynamicActorRanges);
        yield return ("110CN Pre-Bakal two sessions countdown entry first combat room leader and follower kills open the next door",
            PreBakalTwoPlayerFirstCombatRoom);
        yield return ("110CN Legion party portrait reflects each slot's fatigue and weekly eligibility", LegionPartyPortrait);
        yield return ("110CN Pre-Bakal ghost relay of Spirazzi death clears the dragon zone and revives the spectator",
            () => PreBakalGhostDragon(true));
        yield return ("110CN Pre-Bakal living peer allows late coin before Spirazzi and shared revive is charged once",
            () => PreBakalGhostDragon(false));
        yield return ("110CN PacketCodec trims Legion/PreBakal C2S zero padding and skips 13B stack header",
            CodecTrimsLegionAndPreBakalC2SPadding);
        yield return ("110CN Legion/PreBakal S2C notice and ACK wire layouts match exact byte specifications",
            WireLayoutsMatchExactSpecifications);
        yield return ("110CN Ispins (ch81) four-dragon solo lifecycle C2042->C2046->C2044->C2058->C1645->C2045 completes",
            IspinsSoloFullLifecycleCompletes);
        yield return ("110CN Ispins recovery limits follow the selected card on entry to Itrenog",
            IspinsRecoveryLimitFollowsSelectedCard);
        yield return ("110CN Dimension Cloister (ch84) transcendence solo lifecycle C2042->C2079->C2044->C2045 completes",
            DimensionCloisterSoloLifecycleCompletes);
        yield return ("110CN Pre-Bakal (ch82) C2064 inverted ACK and non-special pass-through verify cleanly",
            PreBakalSoloLifecycleAndNonSpecialPassThrough);
        yield return ("110CN special channels 81~84 catalog isolation and C39 cross-version quest tolerance preserve 100-cap behavior",
            SpecialChannelsAndCrossVersionQuestTolerance);
        yield return ("110CN Legion clear reward persists via system mail, pushes 188B N97+N99, resists missing templates and claims via C95",
            LegionSystemMailPersistencePushAndClaimFlow);
        yield return ("110CN Dusky Island (ch91) C2142 codec, N2468/N2469 layout, merged N108 and 3-phase lifecycle complete",
            DuskyIslandEndToEndLifecycleAndCodec);
        yield return ("110CN Legion ch81 Area3 party C12(SemiRaidType=16) -> C2044 drives real LocalDungeon entry -> C39 clear -> SpecialLobby mail",
            LegionSpecialLobbyPartyC12AndC2044DrivenRealDungeonEntryClearAndMail);
        yield return ("110CN Pre-Bakal ch82 party C12(SemiRaidType=17) -> gate339 fallback -> 3-dragon clear triggers DungeonCleared and N2292",
            PreBakalThreeDragonClearAndRealPvfAlignment);
        yield return ("110CN Ispins ch81 death countdown expiry and unsettled C72 [1,2,0] retreat return to camp cleanly without disconnect",
            IspinsDeathExpiryAndUnsettledC72Retreat);
        yield return ("110CN Ispins fixes: alive C2058 keeps buffs (no N32), Nemaug/Nagor C45 door move while boss alive, and C70 pushes N2260/N2261 without N34/N35",
            IspinsPhaseBuffNemaugDoorAndLegionRewardSettlement);
        yield return ("110CN Pre-Bakal ch83 syncs N537 (3/3 weekly entries) and N1434 (raidType=8 reward used=0/1) to unblock party creation",
            PreBakalChannelSyncPushesN537AndN1434EntryAndRewardCounts);
        yield return ("110CN Legion NPC start requires contentState=0 on sync, resets Finished(5)->0 on C72/C2043, and supports round-2 Cloister & C70 N2324",
            LegionNpcStartIdleZeroAndFullClearResetAndAbandon);
        yield return ("110CN Legion ch81 4-player party C1396 search, leader gate, C2044 co-op N26 entry, 4-slot rewards, follower C46/C70/C72 & bag grants",
            LegionFourPlayerPartySearchEnterAndPerMemberReward);
        yield return ("110CN Pre-Bakal ch83 multi-player C1396 search, C2064 broadcast, leader-only C16(100003219) co-op N26 entry, C45 sync & N2292 rewards",
            PreBakalMultiPlayerPartyEntryMazeAndReward);
        yield return ("110CN Legion waiting area (Area>=2) C14 kick and C13 leave auto-evict removed members to lobby Area=1 with N23+N12 and N6 ghosts cleared",
            LegionWaitingAreaKickAndLeaveEvictsToLobbyAndClearsGhosts);
        yield return ("110CN Ispins C2045 carrying post-clear advanced phaseIndex (1/2/3) marks cleared dragon by active dungeonId and keeps 4th purple dragon playable",
            IspinsAdvancedC2045PhaseDoesNotSkipFourthPurpleDragon);
        yield return ("110CN Pre-Bakal N2290 anti-crash cell layout, native DragonId 1..3, coin/gauge bounds & full C117/C46/C70/C1645/C72 round-2 flow",
            PreBakalCrashFixWireLayoutAndFullSettlementLifecycle);
        yield return ("110CN Legion oper-select sends future unix deadlines (30s/60s), real PVF card IDs (no 0) and resets selected oper after Cloister phase-1 clear",
            LegionCardSelectionDeadlinesRealPvfIdsAndCloisterPhase1Reset);
        yield return ("110CN Cloister 1-player party C2044 sends N26(Host 0) + N29(slot 0), unpartied keeps 0xFF, and first C46 pushes N2260/N2324 while replay does not",
            CloisterSoloPartyEntryAlignsN26N29SlotAndC46PushesClearRewardWithoutReplaySpam);
        yield return ("110CN Cloister 3-player party passes real LocalPartyAdmissionExecutor, shares RunId/Seed/ActorFirst, and mirrors C39 boss kill to all members",
            () => CloisterThreePlayerPartyEntrySharedIdentityAndKillMirrorUnderAdmissionGate(false));
        yield return ("110CN Cloister 3-player party merges mirrored damage once per participant",
            () => CloisterThreePlayerPartyEntrySharedIdentityAndKillMirrorUnderAdmissionGate(true));
        yield return ("110CN Cloister 2-player full lifecycle: N1474 timer, N30 Ready, C45 room move N29 broadcast, and leader C72 retreat returns all members",
            CloisterTwoPlayerFullLifecycleTimerRoomMoveAndRetreatSync);
        yield return ("110CN All 3 legions enforce CN per-phase card selection: C2042 auto-prompts ACK, C35 next-phase prompt is idempotent/lobby-safe, and reroll writes tail slot",
            LegionAllThreeStrictPerPhaseOperSelectAutoPromptAndMultiplayerSync);
        yield return ("110CN Cloister 2-player live crash & visibility regression: peer Mode1 spawn, real C37 Loaded, dual C39 no-revive idempotency, peer-attributed C117, and <=7 popup slots",
            CloisterTwoPlayerLiveRegressionPeerMode1DualC39AndPopupSlotBound);
        yield return ("110CN Cloister 2-player death spectate & full wipe: 10s expiry keeps dead leader in dungeon while peer alive, blocks late C41 kick, follows C45 move & clear, and returns all on full wipe",
            CloisterTwoPlayerDeathSpectateFollowMoveClearAndFullWipe);
        yield return ("110CN Dusky Island phase-2 (100003432) arcade scroll move C45 same-room replays stay Loading until real C37 sends N30 and clears Boss",
            DuskyIslandArcadeScrollMoveReplayPreservesLoadingUntilRealC37);
        yield return ("110CN Pre-Bakal Plan-B full mechanics: C1645/C42 auto-return to (161,2) for 0x229 flip, retreat inherit + 30/60s cooldown, revive coins, auto-revive, maze Named/Brute/Hidden/Morale & 2100s timeout",
            PreBakalPlanBFlipRewardRetreatInheritCooldownReviveTimeoutAndMazeMechanics);
        yield return ("110CN Pre-Bakal C2064 two-phase countdown (state=1) auto-advances to state=2 and teleports into 100003219 without second NPC click",
            PreBakalCountdownState1AutoTeleportsIntoDungeon);
        yield return ("110CN Dusky Island liberation 15->16->17 stageSlots/OperParam layout, pre-N29 sync and 2-player LeaderSlot%8 boss control align",
            DuskyIslandLiberationStageSlotsOperParamAndPartyBossControlAlign);
        yield return ("110CN Dusky 2-player leader post-clear C72 returns follower to waiting room, unblocks phase-2 C2044, blocks non-leader retreat & aligns C45/C37",
            DuskyTwoPlayerClearedLeaderC72ReturnsFollowerAndBlocksNonLeaderRetreat);
        yield return ("110CN Legion clear cards use N2260 independent slots {0,1,6,10}, emit gold-card Field0C=1, and grant 1 valor trace per phase",
            LegionClearCardsIndependentSlotsGoldFlagAndPerPhaseValorTrace);
        yield return ("110CN Ispins Nemaug (100002987) 2-player [individual map movement] C45 moves only mover, emits peer N29(moverSlot)+N30 and deduplicates CreateRoom",
            IspinsNemaugTwoPlayerIndividualDoorMoveDoesNotDragTeammate);
        yield return ("110CN Pre-Bakal (100003219) 2-player room moves sync N38 deaths, LoadReplay N30 unlock, 18B RoomExtension, and pre-N27 C15 peer sync",
            PreBakalTwoPlayerRoomMoveN38N30AndRoomExtensionSync);
    }

    private static Task IspinsPhaseBuffNemaugDoorAndLegionRewardSettlement()
    {
        // 1) Nemaug (100002987) & Nagor (100002988) allow C45 moving from center Boss room (1,1) to mechanic room (1,0) while Boss is alive
        foreach (uint dragonId in new[] { 100002987u, 100002988u })
        {
            var top = new LocalDungeonRoom(1, 0, 100006473u, [new(109014139u, 110, 0, true)], Gates: 8);
            var center = new LocalDungeonRoom(1, 1, 100006476u, [new(109014133u, 110, 3, true)], Gates: 2);
            var def = new LocalDungeonDefinition(dragonId, 110, 0, 1, 1, center)
            {
                Rooms = [top, center],
                ResourceHash = SampleHash
            };
            var run = LocalDungeonState.Empty with { Phase = LocalDungeonPhase.Ready, Definition = def, Room = center, ActorFirst = 402 };
            var moved = LocalDungeonNavigation.Destination(run, 1, 0);
            Check.Equal(100006473u, moved.MapId);
        }

        // Ordinary dungeon still rejects C45 move while blocking boss is alive
        {
            var top = new LocalDungeonRoom(1, 0, 100001u, [], Gates: 8);
            var center = new LocalDungeonRoom(1, 1, 100002u, [new(999u, 110, 3, true)], Gates: 2);
            var def = new LocalDungeonDefinition(100000001u, 110, 0, 1, 1, center)
            {
                Rooms = [top, center],
                ResourceHash = SampleHash
            };
            var run = LocalDungeonState.Empty with { Phase = LocalDungeonPhase.Ready, Definition = def, Room = center, ActorFirst = 402 };
            Check.Throws<InvalidDataException>(() => LocalDungeonNavigation.Destination(run, 1, 0));
        }

        return Task.CompletedTask;
    }

    private static async Task IspinsAdvancedC2045PhaseDoesNotSkipFourthPurpleDragon()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        uint currentDungeonId = 0;
        await using var harness = await CreateHarnessAsync(
            channelId: 81,
            townId: 146,
            catalog: catalog,
            strictGates: false,
            rewardGranter: (_, _, _) => ValueTask.FromResult(true),
            innerFallback: async (pkt, ctx) =>
            {
                if (pkt.Opcode == 39 && currentDungeonId != 0)
                {
                    var room = new LocalDungeonRoom(0, 0, currentDungeonId, []);
                    var def = new LocalDungeonDefinition(currentDungeonId, 110, 0, 0, 0, room);
                    var clearedRun = new LocalDungeonState(ctx.Session.Id, 1, 1001, LocalDungeonPhase.Ready, -81, [currentDungeonId], def, 1)
                    {
                        RunId = Guid.NewGuid(),
                        Room = room,
                        DungeonCleared = true,
                        ClearElapsedMilliseconds = 30_000,
                        Client110SpecialLobbyEntry = true
                    };
                    await ctx.Session.SubmitAsync(new SeedStateCommand(clearedRun));
                }
                else if (pkt.Opcode == 72)
                {
                    await ctx.Session.SubmitAsync(new SeedStateCommand(LocalDungeonState.Empty));
                }
                return new RouteResult("Simulated");
            });

        // 启动伊斯大陆并选定作战卡
        var startFrames = await harness.SendAsync(2042, BuildC2042(101u), seq: 1);
        var startN2263 = startFrames.Single(f => f.Class == 0 && f.Opcode == 2263 && f.Body.Length == 79);
        short tier1Card = BinaryPrimitives.ReadInt16LittleEndian(startN2263.Body.AsSpan(0x33, 2));
        _ = await harness.SendAsync(2046, BuildC2046OrC2079(action: 2u, operIndex: tier1Card), seq: 2);

        uint[] dragonDungeons = [100002985u, 100002986u, 100002987u, 100002988u];
        ushort seq = 10;

        // 复现线上实机时序：前 3 条龙（火/真/金）通关后 C39 推进 N2263 phaseIndex，
        // 客户端随后发送带推进后 phaseIndex = 1/2/3 的 C2045，再 C72 退回准备区。
        for (int phase = 0; phase < 3; phase++)
        {
            currentDungeonId = dragonDungeons[phase];
            var enterFrames = await harness.SendAsync(2044, BuildC2044(101u, phase), seq: seq++);
            Check.True(enterFrames.Any(f => f.Class == 1 && f.Opcode == 2044 && f.Body.Length == 13 && f.Body[0] == 1));

            // C39 触发击杀通关与 N2263 推进
            var clearFrames = await harness.SendAsync(39, [0, 0], seq: seq++);
            var clearN2263 = clearFrames.Last(f => f.Class == 0 && f.Opcode == 2263 && f.Body.Length == 79);
            int advancedPhase = BinaryPrimitives.ReadInt32LittleEndian(clearN2263.Body.AsSpan(0x0b, 4));
            Check.Equal(phase + 1, advancedPhase);

            // 客户端在结算 10s 后按被推进的 phaseIndex 发送 C2045（第 3 条金龙后发 phase=3, boss=3）
            var c2045Frames = await harness.SendAsync(2045, BuildC2045(101u, advancedPhase, (byte)advancedPhase), seq: seq++);
            var ack2045 = c2045Frames.Single(f => f.Class == 1 && f.Opcode == 2045 && f.Body.Length == 14 && f.Body[0] == 1);
            Check.Equal(advancedPhase, BinaryPrimitives.ReadInt32LittleEndian(ack2045.Body.AsSpan(9, 4)));
            Check.Equal((byte)advancedPhase, ack2045.Body[13]);

            var after2045N2263 = c2045Frames.Last(f => f.Class == 0 && f.Opcode == 2263 && f.Body.Length == 79);
            uint contentState = BinaryPrimitives.ReadUInt32LittleEndian(after2045N2263.Body.AsSpan(0x03, 4));
            int clearedDragonState = BinaryPrimitives.ReadInt32LittleEndian(after2045N2263.Body.AsSpan(0x17 + phase * 8, 4));
            int nextDragonState = BinaryPrimitives.ReadInt32LittleEndian(after2045N2263.Body.AsSpan(0x17 + (phase + 1) * 8, 4));
            Check.Equal(6u, contentState);
            Check.Equal(2, clearedDragonState);
            Check.Equal(1, nextDragonState);

            // C72 退回准备区，第 4 条紫龙（打完第 3 条金龙后）处于 WAIT_OPER_SELECT(6) 且状态为 1，不得提前重置回 IDLE(0)
            var leaveFrames = await harness.SendAsync(72, [0, 0, 0], seq: seq++);
            var lobbyN2263 = leaveFrames.Last(f => f.Class == 0 && f.Opcode == 2263 && f.Body.Length == 79);
            Check.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(lobbyN2263.Body.AsSpan(0x03, 4)));
            Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(lobbyN2263.Body.AsSpan(0x17 + (phase + 1) * 8, 4)));
        }

        // 进入第 4 条黑龙/紫龙 (100002988) 并正常通关全通
        currentDungeonId = dragonDungeons[3];
        var enterPurple = await harness.SendAsync(2044, BuildC2044(101u, 3), seq: seq++);
        Check.True(enterPurple.Any(f => f.Class == 1 && f.Opcode == 2044 && f.Body.Length == 13 && f.Body[0] == 1));
        _ = await harness.SendAsync(39, [0, 0], seq: seq++);
        var finish2045 = await harness.SendAsync(2045, BuildC2045(101u, 3, 3), seq: seq++);
        var finishN2263 = finish2045.Last(f => f.Class == 0 && f.Opcode == 2263 && f.Body.Length == 79);
        Check.Equal(5u, BinaryPrimitives.ReadUInt32LittleEndian(finishN2263.Body.AsSpan(0x03, 4)));
        for (int i = 0; i < 4; i++)
            Check.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(finishN2263.Body.AsSpan(0x17 + i * 8, 4)));

        // 全通后 C72 退回准备区，重置为 IDLE(0)
        var resetFrames = await harness.SendAsync(72, [0, 0, 0], seq: seq++);
        var resetN2263 = resetFrames.Last(f => f.Class == 0 && f.Opcode == 2263 && f.Body.Length == 79);
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(resetN2263.Body.AsSpan(0x03, 4)));
    }

    private static byte[] Make13ByteGarbagePrefix(byte seed)
    {
        byte[] prefix = new byte[EmbeddedHeaderBytes];
        for (int i = 0; i < prefix.Length; i++)
            prefix[i] = (byte)(seed + i * 17);
        return prefix;
    }

    private static byte[] BuildC2042(uint legionType, byte garbageSeed = 0xA1)
        => new PacketWriter(Client110LegionPreBakalPackets.C2042Bytes)
            .Raw(Make13ByteGarbagePrefix(garbageSeed))
            .U32(legionType)
            .Bytes();

    private static byte[] BuildC2043(uint reason, byte garbageSeed = 0xB2)
        => new PacketWriter(Client110LegionPreBakalPackets.C2043Bytes)
            .Raw(Make13ByteGarbagePrefix(garbageSeed))
            .U32(reason)
            .Bytes();

    private static byte[] BuildC2044(uint legionType, int phaseIndex, byte garbageSeed = 0xC3)
        => new PacketWriter(Client110LegionPreBakalPackets.C2044Bytes)
            .Raw(Make13ByteGarbagePrefix(garbageSeed))
            .U32(legionType)
            .I32(phaseIndex)
            .Bytes();

    private static byte[] BuildC2045(uint legionType, int phaseIndex, byte bossId, byte garbageSeed = 0xD4)
        => new PacketWriter(Client110LegionPreBakalPackets.C2045Bytes)
            .Raw(Make13ByteGarbagePrefix(garbageSeed))
            .U32(legionType)
            .I32(phaseIndex)
            .U8(bossId)
            .Bytes();

    private static byte[] BuildC2046OrC2079(uint action, short operIndex, byte garbageSeed = 0xE5)
        => new PacketWriter(Client110LegionPreBakalPackets.C2046Bytes)
            .Raw(Make13ByteGarbagePrefix(garbageSeed))
            .U32(action)
            .U16(unchecked((ushort)operIndex))
            .Bytes();

    // -------------------------------------------------------------------------
    // Case 1: Codec zero-padding trimming + 13B uninitialized stack header
    // -------------------------------------------------------------------------
    private static Task CodecTrimsLegionAndPreBakalC2SPadding()
    {
        byte[] material = Enumerable.Range(0, LocalChannelInformationPackets.CodecMaterialLength)
            .Select(i => (byte)((i * 19 + 3) & 0xFF))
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

        var d2042 = RoundTrip(2042, BuildC2042(101u), 1);
        Check.Equal(101u, Client110LegionPreBakalPackets.ReadC2042(d2042.Body).LegionType);

        var d2043 = RoundTrip(2043, BuildC2043(2u), 2);
        Check.Equal(2u, Client110LegionPreBakalPackets.ReadC2043(d2043.Body).Reason);

        var d2044 = RoundTrip(2044, BuildC2044(101u, 2), 3);
        var p2044 = Client110LegionPreBakalPackets.ReadC2044(d2044.Body);
        Check.Equal(101u, p2044.LegionType);
        Check.Equal(2, p2044.PhaseIndex);

        var d2045 = RoundTrip(2045, BuildC2045(102u, 1, 3), 4);
        var p2045 = Client110LegionPreBakalPackets.ReadC2045(d2045.Body);
        Check.Equal(102u, p2045.LegionType);
        Check.Equal(1, p2045.PhaseIndex);
        Check.Equal((byte)3, p2045.BossId);

        var d2046 = RoundTrip(2046, BuildC2046OrC2079(1u, 2), 5);
        var p2046 = Client110LegionPreBakalPackets.ReadC2046(d2046.Body);
        Check.Equal(1u, p2046.Action);
        Check.Equal((short)2, p2046.OperIndex);

        var d2079 = RoundTrip(2079, BuildC2046OrC2079(4u, 3), 6);
        var p2079 = Client110LegionPreBakalPackets.ReadC2079(d2079.Body);
        Check.Equal(4u, p2079.Action);
        Check.Equal((short)3, p2079.OperIndex);

        var d1645 = RoundTrip(1645, [1], 7);
        Check.Equal((byte)1, Client110LegionPreBakalPackets.ReadC1645(d1645.Body).SkipFlag);

        var d2058 = RoundTrip(2058, [], 8);
        Check.Equal(0, d2058.Body.Length);
        var d2064 = RoundTrip(2064, [], 9);
        Check.Equal(0, d2064.Body.Length);

        // Live-observed 110CN dungeon load C585 subtype=48 (40B: U32(48)+U32(1)+32B 0xFF)
        byte[] c585Sub48 = new byte[40];
        BinaryPrimitives.WriteUInt32LittleEndian(c585Sub48.AsSpan(0, 4), 48u);
        BinaryPrimitives.WriteUInt32LittleEndian(c585Sub48.AsSpan(4, 4), 1u);
        Array.Fill(c585Sub48, (byte)0xFF, 8, 32);
        var d585 = RoundTrip(585, c585Sub48, 10);
        var parsed585 = LocalClientReportPackets.Read(585, d585.Body, client110: true);
        Check.Equal(48u, parsed585.Subtype!.Value);
        Check.Equal(32, parsed585.Opaque.Length);
        bool strict585Threw = false;
        try { _ = LocalClientReportPackets.Read(585, d585.Body, client110: false); }
        catch (ProtocolException) { strict585Threw = true; }
        Check.True(strict585Threw);

        return Task.CompletedTask;
    }

    // -------------------------------------------------------------------------
    // Case 2: Exact wire byte length assertions for all Legion/PreBakal S2C & ACK
    // -------------------------------------------------------------------------
    private static Task WireLayoutsMatchExactSpecifications()
    {
        Check.Equal(4, Client110LegionPreBakalPackets.Ack2042(0).Length);
        Check.Equal(8, Client110LegionPreBakalPackets.Ack2043(0, -1).Length);
        Check.Equal(12, Client110LegionPreBakalPackets.Ack2044(0, 101, 0).Length);
        Check.Equal(13, Client110LegionPreBakalPackets.Ack2045(0, 101, 0, 0).Length);
        Check.Equal(19, Client110LegionPreBakalPackets.Ack2046(1, 2, 1).Length);
        Check.Equal(19, Client110LegionPreBakalPackets.Ack2079(1, 3, 1).Length);

        // ACK 2064 inverted semantics: success = 0B, failure = 20B
        Check.Equal(0, Client110LegionPreBakalPackets.Ack2064Success().Length);
        byte[] fail2064 = Client110LegionPreBakalPackets.Ack2064Failure(0xd9u, [10u, 0u, 20u, 0u]);
        Check.Equal(20, fail2064.Length);
        Check.Equal(0xd9u, BinaryPrimitives.ReadUInt32LittleEndian(fail2064.AsSpan(0, 4)));
        Check.Equal(10u, BinaryPrimitives.ReadUInt32LittleEndian(fail2064.AsSpan(4, 4)));
        Check.Equal(20u, BinaryPrimitives.ReadUInt32LittleEndian(fail2064.AsSpan(12, 4)));

        byte[] wrappedSuccess = Client110LegionPreBakalPackets.WrapClass1AckSuccess(Client110LegionPreBakalPackets.Ack2064Success());
        Check.Bytes([1], wrappedSuccess);
        byte[] wrappedFail = Client110LegionPreBakalPackets.WrapClass1AckFailure(0xd9, fail2064);
        Check.Equal(23, wrappedFail.Length);
        Check.Equal((byte)0, wrappedFail[0]);

        var rewardItem = new Client110LegionRewardItem(10332470u, 1u);
        byte[] n2260 = Client110LegionPreBakalPackets.Notice2260([[rewardItem]], 123_456UL, [0, 1, 1, 1]);
        Check.Equal(1772, n2260.Length);
        Check.Equal(123_456UL, BinaryPrimitives.ReadUInt64LittleEndian(n2260.AsSpan(1760, 8)));

        byte[] n2261 = Client110LegionPreBakalPackets.Notice2261(true, [[rewardItem]], [0, 1, 1, 1]);
        Check.Equal(1605, n2261.Length);
        Check.Equal((byte)1, n2261[0]);

        byte[] n2262 = Client110LegionPreBakalPackets.Notice2262(
            [new Client110LegionEntrySlot(1, 1, 0, 0, 0)],
            [[0, 1, 2, 3], [0, 1, 2, -1], [-1, -1, -1, -1]]);
        Check.Equal(84, n2262.Length);
        Check.Equal((short)0, BinaryPrimitives.ReadInt16LittleEndian(n2262.AsSpan(60, 2)));
        Check.Equal((short)3, BinaryPrimitives.ReadInt16LittleEndian(n2262.AsSpan(66, 2)));
        Check.Equal((short)-1, BinaryPrimitives.ReadInt16LittleEndian(n2262.AsSpan(74, 2)));

        byte[] n2263 = Client110LegionPreBakalPackets.Notice2263(
            usedRerollOrRetryCount: 0,
            activeOperSlot: 2,
            contentState: 2,
            subState: 0,
            phaseIndex: 1,
            dragonSlots: [new(0, 1), new(1, 0), new(2, 0), new(3, 0)],
            operationCards: [new(0, 0, 0, 0, 0), new(1, 1, 0, 0, 0), new(2, 2, 0, 0, 0)]);
        Check.Equal(79, n2263.Length);
        Check.Equal(3, Client110LegionPreBakalPackets.Notice2264(2, 1).Length);

        byte[] n2322 = Client110LegionPreBakalPackets.Notice2322(
            usedRetryOrRerollCount: 0,
            activeOperSlot: 3,
            contentState: 2,
            bossSlots: [new(0, 1), new(1, 0), new(2, 0), new(-1, -1), new(-1, -1)],
            operationDifficultySlots: [new(0, 0), new(1, 1), new(2, 2), new(3, 3, TranscendenceOrState: 1)]);
        Check.Equal(107, n2322.Length);
        Check.Equal(3, Client110LegionPreBakalPackets.Notice2323(3, 1).Length);
        Check.Equal(805, Client110LegionPreBakalPackets.Notice2324(true, [[rewardItem]]).Length);

        byte[] n2290 = Client110LegionPreBakalPackets.Notice2290(
            state: 2,
            subStateOrFlag: 0,
            remainTimeSec: 2100,
            moraleOrBuffGauge: 1,
            reenterCooldownEndTime: 0);
        Check.Equal(256, n2290.Length);
        Check.Equal(2100u, BinaryPrimitives.ReadUInt32LittleEndian(n2290.AsSpan(8, 4)));

        byte[] n2291 = Client110LegionPreBakalPackets.Notice2291(100, 50, 25);
        Check.Equal(12, n2291.Length);

        var preBakalReward = new Client110PreBakalMemberReward(
            MemberSlotIndex: 0,
            NoRewardFlag: 0,
            Categories: [[new Client110PreBakalRewardItem(10337792u, 2u)], [], [], [], [], []]);
        byte[] n2292 = Client110LegionPreBakalPackets.Notice2292(900u, [preBakalReward]);
        Check.Equal(42, n2292.Length);

        byte[] n537 = LocalEvildomWarPackets.Counters(100003219u, 3, 3);
        Check.Equal(6, n537.Length);
        Check.Equal(100003219u, BinaryPrimitives.ReadUInt32LittleEndian(n537.AsSpan(0, 4)));
        Check.Equal((byte)3, n537[4]);
        Check.Equal((byte)3, n537[5]);

        byte[] n1434 = Client110LegionPreBakalPackets.Notice1434SingleRaid(
            raidType: Client110BakalRaidPackets.RaidType,
            dailyClearCount: 0,
            weeklyClearCount: 1,
            unknown2: 0,
            subType: 0,
            subKind0Used: 0,
            subKind1Used: 1,
            subUnknown: 0);
        Check.Equal(28, n1434.Length);
        Check.Equal((byte)1, n1434[0]); // raidCount
        Check.Equal((byte)8, n1434[1]); // raidType = 8 (Bakal / Machine Revolution)
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n1434.AsSpan(6, 4)));  // weeklyClearCount
        Check.Equal((byte)1, n1434[14]); // subCount
        Check.Equal((byte)0, n1434[15]); // subType
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n1434.AsSpan(20, 4))); // subKind1Used (PreBakal reward used)

        return Task.CompletedTask;
    }

    // -------------------------------------------------------------------------
    // Case 3: Ispins (ch81) end-to-end 4-dragon solo lifecycle
    // -------------------------------------------------------------------------
    private static async Task IspinsRecoveryLimitFollowsSelectedCard()
    {
        foreach (var (card, expected) in new (short, ushort)[] { (9, 2), (7, 5), (8, 12), (11, 12), (3, 12) })
        {
            await using var harness = await CreateHarnessAsync(81, 146, Client110LegionBakalCatalog.Default, strictGates: false);
            await harness.SendAsync(2042, BuildC2042(101u), seq: 1);
            var selected = await harness.SendAsync(2046, BuildC2046OrC2079(action: 2u, operIndex: card), seq: 2);
            Check.Equal(card, BinaryPrimitives.ReadInt16LittleEndian(selected.Single(f => f.Class == 0 && f.Opcode == 2264).Body));
            var frames = await harness.SendAsync(2044, BuildC2044(101u, 1), seq: 3);
            var state = frames.Single(f => f.Class == 0 && f.Opcode == 28).Body;
            Check.Equal(100002986u, BinaryPrimitives.ReadUInt32LittleEndian(state));
            var notice = frames.Single(f => f.Class == 0 && f.Opcode == 1584).Body;
            Check.Equal((uint)expected, BinaryPrimitives.ReadUInt32LittleEndian(notice));
            foreach (int offset in new[] { 14, 16, 31 })
                Check.Equal(expected, BinaryPrimitives.ReadUInt16LittleEndian(state.AsSpan(offset)));
        }
    }

    private static async Task IspinsSoloFullLifecycleCompletes()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        var grants = new List<Client110LegionRewardGrant>();
        uint currentDungeonId = 0;
        await using var harness = await CreateHarnessAsync(
            channelId: 81,
            townId: 146,
            catalog: catalog,
            strictGates: false,
            rewardGranter: (_, grant, _) =>
            {
                grants.Add(grant);
                return ValueTask.FromResult(true);
            },
            innerFallback: async (pkt, ctx) =>
            {
                if (pkt.Opcode == 117 && currentDungeonId != 0)
                {
                    var room = new LocalDungeonRoom(0, 0, currentDungeonId, []);
                    var def = new LocalDungeonDefinition(currentDungeonId, 110, 0, 0, 0, room);
                    var clearedRun = new LocalDungeonState(ctx.Session.Id, 1, 1001, LocalDungeonPhase.Ready, -81, [currentDungeonId], def, 1)
                    {
                        RunId = Guid.NewGuid(),
                        Room = room,
                        DungeonCleared = true,
                        ClearElapsedMilliseconds = 45_000,
                        Client110SpecialLobbyEntry = true
                    };
                    await ctx.Session.SubmitAsync(new SeedStateCommand(clearedRun));
                }
                if (pkt.Opcode == 72)
                    await ctx.Session.SubmitAsync(new SeedStateCommand(LocalDungeonState.Empty));
                return new RouteResult("SimulatedClear");
            });

        var frames = await harness.SendAsync(2042, BuildC2042(101u), seq: 1);
        Check.True(frames.Any(f => f.Class == 1 && f.Opcode == 2042 && f.Body.Length == 5 && f.Body[0] == 1));
        Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 2262 && f.Body.Length == 84));
        var startN2263 = frames.Single(f => f.Class == 0 && f.Opcode == 2263 && f.Body.Length == 79);
        short card0Before = BinaryPrimitives.ReadInt16LittleEndian(startN2263.Body.AsSpan(0x33, 2));
        short card1Before = BinaryPrimitives.ReadInt16LittleEndian(startN2263.Body.AsSpan(0x33 + 8, 2));
        short card2Before = BinaryPrimitives.ReadInt16LittleEndian(startN2263.Body.AsSpan(0x33 + 16, 2));
        Check.True(card0Before is >= 1 and <= 3, "Ispins tier1 card must come from stolenlandispins.etc pool 0 (1..3)");
        Check.True(card1Before is >= 4 and <= 7, "Ispins tier2 card must come from stolenlandispins.etc pool 1 (4..7)");
        Check.True(card2Before is >= 8 and <= 11, "Ispins tier3 card must come from stolenlandispins.etc pool 2 (8..11)");

        // C2046 action=4 reroll must rotate cards from each pool
        frames = await harness.SendAsync(2046, BuildC2046OrC2079(action: 4u, operIndex: 0), seq: 100);
        var rerollN2263 = frames.Single(f => f.Class == 0 && f.Opcode == 2263 && f.Body.Length == 79);
        short card0After = BinaryPrimitives.ReadInt16LittleEndian(rerollN2263.Body.AsSpan(0x33, 2));
        Check.True(card0After != card0Before && card0After is >= 1 and <= 3, "C2046 action=4 must reroll Ispins cards");

        short card2After = BinaryPrimitives.ReadInt16LittleEndian(rerollN2263.Body.AsSpan(0x33 + 16, 2));
        Check.True(card2After is >= 8 and <= 11, "C2046 action=4 must keep tier3 card in pool 2 (8..11)");

        frames = await harness.SendAsync(2046, BuildC2046OrC2079(action: 1u, operIndex: -1), seq: 2);
        Check.True(frames.Any(f => f.Class == 1 && f.Opcode == 2046 && f.Body.Length == 20 && f.Body[0] == 1));
        Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 2263 && f.Body.Length == 79));

        // Selecting tier 3 real card ID (8..11) must echo back exact card ID in ACK2046 and N2264 (never clamped to 2)
        frames = await harness.SendAsync(2046, BuildC2046OrC2079(action: 2u, operIndex: card2After), seq: 3);
        var ack2046Confirm = frames.Single(f => f.Class == 1 && f.Opcode == 2046 && f.Body.Length == 20 && f.Body[0] == 1);
        Check.Equal(card2After, BinaryPrimitives.ReadInt16LittleEndian(ack2046Confirm.Body.AsSpan(5, 2)));
        var n2264Confirm = frames.Single(f => f.Class == 0 && f.Opcode == 2264 && f.Body.Length == 3);
        Check.Equal(card2After, BinaryPrimitives.ReadInt16LittleEndian(n2264Confirm.Body.AsSpan(0, 2)));
        var confirmN2263 = frames.Single(f => f.Class == 0 && f.Opcode == 2263 && f.Body.Length == 79);
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(confirmN2263.Body.AsSpan(3, 4)));

        // Even if player confirms C2046 directly from IDLE (before C2042), N2263 must advance contentState to 2 (IN_PROGRESS) so client sends C2044
        await using var directSelectHarness = await CreateHarnessAsync(channelId: 81, townId: 146, catalog: catalog, strictGates: false);
        var directFrames = await directSelectHarness.SendAsync(2046, BuildC2046OrC2079(action: 2u, operIndex: 8), seq: 1);
        var directN2264 = directFrames.Single(f => f.Class == 0 && f.Opcode == 2264 && f.Body.Length == 3);
        Check.Equal((short)8, BinaryPrimitives.ReadInt16LittleEndian(directN2264.Body.AsSpan(0, 2)));
        var directN2263 = directFrames.Single(f => f.Class == 0 && f.Opcode == 2263 && f.Body.Length == 79);
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(directN2263.Body.AsSpan(3, 4)));

        // C2058 phase-change revive must NOT emit N32 for an already-alive player (avoids wiping self-buffs); C1645 movie skip is one-way
        frames = await harness.SendAsync(2058, [], seq: 4);
        Check.True(!frames.Any(f => f.Class == 0 && f.Opcode == 32));
        _ = await harness.SendAsync(1645, [1], seq: 5);

        uint[] dragonDungeons = [100002985u, 100002986u, 100002987u, 100002988u];
        int n2260Count = 0;
        bool sawN2261 = false;
        for (int phase = 0; phase < 4; phase++)
        {
            currentDungeonId = dragonDungeons[phase];
            frames = await harness.SendAsync(2044, BuildC2044(101u, phase), seq: (ushort)(10 + phase * 3));
            Check.True(frames.Any(f => f.Class == 1 && f.Opcode == 2044 && f.Body.Length == 13 && f.Body[0] == 1));

            // Simulate boss clear via C117 -> triggers N2260(1772B) + N2261(1605B) + reward grant
            frames = await harness.SendAsync(117, [0, 0], seq: (ushort)(11 + phase * 3));
            if (frames.Any(f => f.Class == 0 && f.Opcode == 2260 && f.Body.Length == 1772))
                n2260Count++;
            if (frames.Any(f => f.Class == 0 && f.Opcode == 2261 && f.Body.Length == 1605))
                sawN2261 = true;

            frames = await harness.SendAsync(2045, BuildC2045(101u, phase, (byte)phase), seq: (ushort)(12 + phase * 3));
            Check.True(frames.Any(f => f.Class == 1 && f.Opcode == 2045 && f.Body.Length == 14 && f.Body[0] == 1));
            await harness.SendAsync(72, [1, 2, 1], seq: (ushort)(90 + phase));
        }

        Check.Equal(4, n2260Count);
        Check.True(sawN2261);
        Check.True(grants.Count >= 4);
    }

    // -------------------------------------------------------------------------
    // Case 4: Dimension Cloister (ch84) solo lifecycle with Transcendence tier
    // -------------------------------------------------------------------------
    private static async Task DimensionCloisterSoloLifecycleCompletes()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        var grants = new List<Client110LegionRewardGrant>();
        uint currentDungeonId = 0;
        await using var harness = await CreateHarnessAsync(
            channelId: 84,
            townId: 160,
            catalog: catalog,
            strictGates: false,
            rewardGranter: (_, grant, _) =>
            {
                grants.Add(grant);
                return ValueTask.FromResult(true);
            },
            innerFallback: async (pkt, ctx) =>
            {
                if (pkt.Opcode == 117 && currentDungeonId != 0)
                {
                    var room = new LocalDungeonRoom(0, 0, currentDungeonId, []);
                    var def = new LocalDungeonDefinition(currentDungeonId, 110, 0, 0, 0, room);
                    var clearedRun = new LocalDungeonState(ctx.Session.Id, 1, 1001, LocalDungeonPhase.Ready, -84, [currentDungeonId], def, 1)
                    {
                        RunId = Guid.NewGuid(),
                        Room = room,
                        DungeonCleared = true,
                        ClearElapsedMilliseconds = 55_000,
                        Client110SpecialLobbyEntry = true
                    };
                    await ctx.Session.SubmitAsync(new SeedStateCommand(clearedRun));
                }
                if (pkt.Opcode == 72)
                    await ctx.Session.SubmitAsync(new SeedStateCommand(LocalDungeonState.Empty));
                return new RouteResult("SimulatedClear");
            });

        var frames = await harness.SendAsync(2042, BuildC2042(102u), seq: 1);
        Check.True(frames.Any(f => f.Class == 1 && f.Opcode == 2042 && f.Body.Length == 5 && f.Body[0] == 1));
        Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 2262 && f.Body.Length == 84));
        Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 2322 && f.Body.Length == 107));
        Check.True(!frames.Any(f => f.Class == 0 && f.Opcode == 2263));

        frames = await harness.SendAsync(2079, BuildC2046OrC2079(action: 1u, operIndex: 3), seq: 2);
        Check.True(frames.Any(f => f.Class == 1 && f.Opcode == 2079 && f.Body.Length == 20 && f.Body[0] == 1));
        Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 2322 && f.Body.Length == 107));

        frames = await harness.SendAsync(2079, BuildC2046OrC2079(action: 2u, operIndex: 3), seq: 3);
        Check.True(frames.Any(f => f.Class == 1 && f.Opcode == 2079 && f.Body.Length == 20 && f.Body[0] == 1));
        Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 2323 && f.Body.Length == 3));

        uint[] cloisterDungeons = [100003180u, 100003185u, 100003190u];
        bool sawN2324 = false;
        for (int phase = 0; phase < 3; phase++)
        {
            currentDungeonId = cloisterDungeons[phase];
            await harness.SendAsync(2044, BuildC2044(102u, phase), seq: (ushort)(10 + phase * 3));

            frames = await harness.SendAsync(117, [0, 0], seq: (ushort)(11 + phase * 3));
            if (frames.Any(f => f.Class == 0 && f.Opcode == 2324 && f.Body.Length == 805))
                sawN2324 = true;

            frames = await harness.SendAsync(2045, BuildC2045(102u, phase, (byte)phase), seq: (ushort)(12 + phase * 3));
            Check.True(frames.Any(f => f.Class == 1 && f.Opcode == 2045 && f.Body.Length == 14 && f.Body[0] == 1));
            await harness.SendAsync(72, [1, 2, 1], seq: (ushort)(90 + phase));
        }

        Check.True(sawN2324);
        Check.True(grants.Count >= 3);
    }

    // -------------------------------------------------------------------------
    // Case 5: Pre-Bakal (ch82) C2064 inverted ACK + strict gate + pass-through
    // -------------------------------------------------------------------------
    private static async Task PreBakalSoloLifecycleAndNonSpecialPassThrough()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        await using var harness = await CreateHarnessAsync(channelId: 83, townId: 161, catalog: catalog, strictGates: false);

        var frames = await harness.SendAsync(2064, [], seq: 1);
        Check.True(frames.Any(f => f.Class == 1 && f.Opcode == 2064 && f.Body.Length == 1 && f.Body[0] == 1));
        Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 2290 && f.Body.Length == 256));
        Check.True(frames.Any(f => f.Class == 0 && f.Opcode == 2291 && f.Body.Length == 12));

        await using var strictHarness = await CreateHarnessAsync(channelId: 83, townId: 161, catalog: catalog, strictGates: true);
        var strictFrames = await strictHarness.SendAsync(2064, [], seq: 1);
        var ackFail = strictFrames.Single(f => f.Class == 1 && f.Opcode == 2064);
        Check.Equal(23, ackFail.Body.Length);
        Check.Equal((byte)0, ackFail.Body[0]);

        bool innerCalled = false;
        await using var ordinaryHarness = await CreateHarnessAsync(
            channelId: 1,
            townId: 2,
            catalog: catalog,
            strictGates: false,
            innerFallback: (_, _) =>
            {
                innerCalled = true;
                return ValueTask.FromResult(new RouteResult("InnerPassThrough"));
            });
        var passthroughFrames = await ordinaryHarness.SendAsync(15, new PacketWriter(4).U32(0).Bytes(), seq: 5);
        Check.True(innerCalled);
        Check.Equal(0, passthroughFrames.Count);
    }

    private static async Task PreBakalChannelSyncPushesN537AndN1434EntryAndRewardCounts()
    {
        var catalog = Client110LegionBakalCatalog.Default;

        // 1) 非严格模式：进频道 83（C4）立刻下发 N537(100003219, 3, 3) 与 N1434(raidType=8, subType=0, kind1Used=0)
        await using (var harness = await CreateHarnessAsync(
            channelId: 83,
            townId: 161,
            catalog: catalog,
            strictGates: false,
            innerFallback: (_, _) => ValueTask.FromResult(new RouteResult("PassThrough"))))
        {
            var syncFrames = await harness.SendAsync(4, new byte[4], seq: 1);
            var n537 = syncFrames.Single(f => f.Class == 0 && f.Opcode == Client110LegionPreBakalPackets.DungeonEntryCountNoticeOpcode);
            Check.Equal(6, n537.Body.Length);
            Check.Equal(catalog.PreBakal.DungeonId, BinaryPrimitives.ReadUInt32LittleEndian(n537.Body.AsSpan(0, 4)));
            Check.Equal((byte)catalog.PreBakal.WeeklyEntryLimit, n537.Body[4]);
            Check.Equal((byte)catalog.PreBakal.WeeklyEntryLimit, n537.Body[5]);

            var n1434 = syncFrames.Single(f => f.Class == 0 && f.Opcode == Client110LegionPreBakalPackets.RaidClearCountNoticeOpcode);
            Check.Equal(28, n1434.Body.Length);
            Check.Equal((byte)1, n1434.Body[0]);
            Check.Equal(Client110BakalRaidPackets.RaidType, n1434.Body[1]);
            Check.Equal((byte)1, n1434.Body[14]);
            Check.Equal((byte)0, n1434.Body[15]);
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n1434.Body.AsSpan(20, 4)));

            var startFrames = await harness.SendAsync(2064, [], seq: 2);
            var startN537 = startFrames.Single(f => f.Class == 0 && f.Opcode == Client110LegionPreBakalPackets.DungeonEntryCountNoticeOpcode);
            Check.Equal((byte)3, startN537.Body[5]);

            // 频道 83 进城 C120 亦需补发 N537+N1434，防止客户端切城初始化清空 g_DungeonMgr+0xfee8
            var townLoadFrames = await harness.SendAsync(120, [], seq: 3);
            var townLoadN537 = townLoadFrames.Single(f => f.Class == 0 && f.Opcode == Client110LegionPreBakalPackets.DungeonEntryCountNoticeOpcode);
            Check.Equal(catalog.PreBakal.DungeonId, BinaryPrimitives.ReadUInt32LittleEndian(townLoadN537.Body.AsSpan(0, 4)));
            Check.Equal((byte)3, townLoadN537.Body[5]);
            var townLoadN1434 = townLoadFrames.Single(f => f.Class == 0 && f.Opcode == Client110LegionPreBakalPackets.RaidClearCountNoticeOpcode);
            Check.Equal(Client110BakalRaidPackets.RaidType, townLoadN1434.Body[1]);
        }

        // 1.5) 普通城镇频道在 C4 与 C120 均同步开战 N537(100003219, 3/3) + N1434(raidType=8)，保证“切换频道 -> 机械崛起”不显示 0/3
        await using (var ordinaryTownHarness = await CreateHarnessAsync(
            channelId: 1,
            townId: 38,
            catalog: catalog,
            strictGates: false,
            innerFallback: (_, _) => ValueTask.FromResult(new RouteResult("PassThrough"))))
        {
            foreach (ushort opcode in new ushort[] { 4, 120, 143 })
            {
                var frames = await ordinaryTownHarness.SendAsync(opcode, opcode == 4 ? new byte[4] : [], seq: opcode);
                var counts = frames.Single(f => f.Class == 0 && f.Opcode == Client110LegionPreBakalPackets.LegionEntryCharacInfoNoticeOpcode);
                Check.Equal(84, counts.Body.Length);
                Check.True(!frames.Any(f => f.Class == 0 && f.Opcode is 2260 or 2261));
                var n537 = frames.Single(f => f.Class == 0 && f.Opcode == Client110LegionPreBakalPackets.DungeonEntryCountNoticeOpcode);
                Check.Equal(catalog.PreBakal.DungeonId, BinaryPrimitives.ReadUInt32LittleEndian(n537.Body.AsSpan(0, 4)));
                Check.Equal((byte)3, n537.Body[5]);
                var n1434 = frames.Single(f => f.Class == 0 && f.Opcode == Client110LegionPreBakalPackets.RaidClearCountNoticeOpcode);
                Check.Equal(Client110BakalRaidPackets.RaidType, n1434.Body[1]);
                Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n1434.Body.AsSpan(20, 4)));
            }
        }

        // 2) 严格模式：开战前 3/3 + used=0；通关结算后 N1434 同步 subKind1Used=1（显示 0/1）
        await using (var strictHarness = await CreateHarnessAsync(
            channelId: 83,
            townId: 161,
            catalog: catalog,
            strictGates: true,
            innerFallback: async (pkt, ctx) =>
            {
                if (pkt.Opcode == 39)
                {
                    var room = new LocalDungeonRoom(0, 0, catalog.PreBakal.DungeonId, []);
                    var def = new LocalDungeonDefinition(catalog.PreBakal.DungeonId, 110, 0, 0, 0, room);
                    var clearedRun = new LocalDungeonState(ctx.Session.Id, 1, 1001, LocalDungeonPhase.Ready, -83, [catalog.PreBakal.DungeonId], def, 1)
                    {
                        RunId = Guid.NewGuid(),
                        Room = room,
                        DungeonCleared = true,
                        ClearElapsedMilliseconds = 180_000,
                        Client110SpecialLobbyEntry = true
                    };
                    await ctx.Session.SubmitAsync(new SeedStateCommand(clearedRun));
                }
                return new RouteResult("PassThrough");
            }))
        {
            var syncFrames = await strictHarness.SendAsync(4, new byte[4], seq: 1);
            var n537Before = syncFrames.Single(f => f.Class == 0 && f.Opcode == Client110LegionPreBakalPackets.DungeonEntryCountNoticeOpcode);
            Check.Equal((byte)3, n537Before.Body[5]);
            var n1434Before = syncFrames.Single(f => f.Class == 0 && f.Opcode == Client110LegionPreBakalPackets.RaidClearCountNoticeOpcode);
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n1434Before.Body.AsSpan(20, 4)));

            var clearFrames = await strictHarness.SendAsync(39, new byte[4], seq: 2);
            var n1434After = clearFrames.Single(f => f.Class == 0 && f.Opcode == Client110LegionPreBakalPackets.RaidClearCountNoticeOpcode);
            Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n1434After.Body.AsSpan(20, 4)));
        }
    }

    // -------------------------------------------------------------------------
    // Case 6: 81~84 special channel rules, 100-cap isolation & C39 quest tolerance
    // -------------------------------------------------------------------------
    private static Task SpecialChannelsAndCrossVersionQuestTolerance()
    {
        var lobbies100 = LocalChannelCatalog.PublishedLobbies(includeSpecialLobbies: true, includeRaids: true, includeClient110: false);
        Check.True(!lobbies100.Any(c => c.Id is 81 or 82 or 83 or 84 or 91));

        var lobbies110 = LocalChannelCatalog.PublishedLobbies(includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        foreach (int id in new[] { 81, 82, 83, 84, 91 })
        {
            Check.True(lobbies110.Any(c => c.Id == id));
            byte[] login = LocalEntryPackets.Login(28019, checked((byte)id));
            Check.Equal(54, login.Length);
            Check.Equal(checked((byte)id), login[3]);
        }

        var ispinsCh = LocalSpecialChannelRules.Find(81);
        Check.True(ispinsCh is not null && ispinsCh!.AllowsArea(3), "Ispins Town 146 must allow Area 3");
        var duskyCh = LocalSpecialChannelRules.Find(91);
        Check.True(duskyCh is not null && duskyCh!.Town == 178 && duskyCh.AllowsArea(2), "Dusky Island ch91 Town 178 must be registered");
        Check.Equal((ushort)641, Client110LegionBakalCatalog.OpenEventPreBakal);
        Check.Equal((ushort)640, Client110LegionBakalCatalog.OpenEventBakalRaid);
        Check.Equal((ushort)642, Client110LegionBakalCatalog.OpenEventDuskyIsland);

        var bakalCh = LocalSpecialChannelRules.Find(82);
        Check.True(bakalCh is not null);
        Check.Equal((ushort)152, bakalCh!.Town);
        foreach (byte area in new byte[] { 0, 1, 2, 3, 4 })
            Check.True(bakalCh.AllowsArea(area));
        Check.True(!bakalCh.AllowsArea(5));
        var preBakalCh = LocalSpecialChannelRules.Find(83);
        Check.True(preBakalCh is not null && preBakalCh!.Town == 161 && preBakalCh.AllowsArea(2));

        var mismatchedDef = new LocalQuestDefinition(
            Id: 5001,
            Kind: LocalQuestKind.HuntMonster,
            Subtype: 0,
            Data: [100002985, -1, 1001, 2, 100002985, -1, 1002, 2],
            Hash: "hash-110-v2",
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
            AwakeningAward: null)
        {
            DestinationDungeons = [100002985]
        };

        var staleActive = new LocalActiveQuest("hash-100-v1", [1u], ImmutableHashSet<string>.Empty);
        var deletedActive = new LocalActiveQuest("hash-deleted", [1u], ImmutableHashSet<string>.Empty);

        var baseChar = MakeTestCharacter(level: 110, town: 146);
        var character = baseChar with
        {
            Gameplay = baseChar.Gameplay with
            {
                Quests = new LocalQuestState(
                    ImmutableDictionary<ushort, LocalActiveQuest>.Empty
                        .Add(5001, staleActive)
                        .Add(9999, deletedActive),
                    ImmutableDictionary<ushort, byte>.Empty)
            }
        };
        var assets = new LocalAssetsSnapshot(Guid.NewGuid(), 1, character.Id, 1, []);
        var evidence = new LocalQuestDungeonEvent("kill:100002985:1", 100002985, LocalQuestDungeonEventKind.MonsterKilled, MonsterCode: 1001, MonsterKind: 1);

        var tolerantCatalog = new StubQuestCatalog(mismatchedDef, tolerateCrossVersion: true);
        var advanced = LocalQuestsRules.AdvanceDungeon(character, assets, evidence, tolerantCatalog);
        Check.Equal(2, advanced.Gameplay.Quests.Active.Count);

        var strictCatalog = new StubQuestCatalog(mismatchedDef, tolerateCrossVersion: false);
        bool threw = false;
        try { _ = LocalQuestsRules.AdvanceDungeon(character, assets, evidence, strictCatalog); }
        catch (InvalidDataException) { threw = true; }
        Check.True(threw);

        return Task.CompletedTask;
    }

    // -------------------------------------------------------------------------
    // Case 7: Legion reward persistence via LocalSystemMailCommand + 188B N97/N99 + C95 claim
    // -------------------------------------------------------------------------
    private static async Task LegionSystemMailPersistencePushAndClaimFlow()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        uint rewardBoxId = catalog.Ispins.OperationTiers[0].RewardBoxItemId;
        uint rewardBoxCount = catalog.Ispins.OperationTiers[0].RewardBoxCount;
        uint dragonDungeonId = catalog.Ispins.Dragons[0].DungeonId;

        var store = new InMemoryRewardMailStore();
        var templates = new MutableRewardTemplates();
        var preparedIds = new List<uint>();
        var results = new List<(string Name, string Detail)>();

        ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates());
        chain = new LocalAssetsExecutor(store, chain, templates);
        chain = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, chain);
        chain = new LocalMailboxPresentationExecutor(chain);
        chain = new SeedChainExecutor(chain);

        await using var session = new GameSession(64, chain);
        var character = MakeTestCharacter(level: 110, town: (ushort)catalog.Ispins.TownId);
        var initAssets = new LocalAssetsSnapshot(session.Id, 1, character.Id, character.Revision, [])
        {
            Gold = 10000,
            Coin = 5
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
            Position: new LocalTownPoint((ushort)catalog.Ispins.TownId, 0, 562, 234, 0))
        {
            SpecialChannelId = (ushort)catalog.Ispins.ChannelType,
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
            (name, detail) =>
            {
                results.Add((name, detail ?? ""));
                return ValueTask.CompletedTask;
            })
        {
            ChannelId = catalog.Ispins.ChannelType,
            Client110Bridge = true
        };

        var fallback = new DelegateHandler(async (pkt, ctx) =>
        {
            if (pkt.Opcode == 39)
            {
                var room = new LocalDungeonRoom(0, 0, dragonDungeonId, []);
                var def = new LocalDungeonDefinition(dragonDungeonId, 110, 0, 0, 0, room);
                var clearedRun = new LocalDungeonState(ctx.Session.Id, 1, character.Id, LocalDungeonPhase.Ready, -81, [dragonDungeonId], def, 1)
                {
                    RunId = Guid.NewGuid(),
                    Room = room,
                    DungeonCleared = true,
                    ClearElapsedMilliseconds = 42_000,
                    Client110SpecialLobbyEntry = true
                };
                await ctx.Session.SubmitAsync(new SeedStateCommand(clearedRun));
            }
            else if (pkt.Opcode == 72)
            {
                var idleRun = new LocalDungeonState(ctx.Session.Id, 1, character.Id, LocalDungeonPhase.Idle, 0, [], null, 0);
                await ctx.Session.SubmitAsync(new SeedStateCommand(idleRun));
            }
            return new("Fallback", $"op={pkt.Opcode}");
        });

        var inner = new List<KeyValuePair<RouteKey, IFrameHandler>>();
        foreach (ushort op in new ushort[] { 4, 15, 16, 35, 36, 37, 39, 45, 72, 117 })
            inner.Add(new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, op), fallback));

        var withMail = Client110AssetsSkillsModule.Routes(inner);
        var routes = Client110LegionPreBakalModule.Routes(
                withMail,
                catalog,
                strictGates: false,
                rewardGranter: null,
                itemTemplates: templates,
                prepareItems: ids => preparedIds.AddRange(ids))
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        async Task<List<WirePacket>> SendAsync(ushort op, byte[] body, ushort seq)
        {
            outbound.Clear();
            var pkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, body);
            await routes[op].HandleAsync(pkt, context, CancellationToken.None);
            return outbound.ToList();
        }

        // 1) Start Ispins and clear first dragon dungeon -> enqueues reward grant
        await SendAsync(2042, BuildC2042((uint)Client110LegionType.Ispins), 1);
        await SendAsync(2044, BuildC2044((uint)Client110LegionType.Ispins, 0), 2);
        await SendAsync(39, new byte[4], 3);

        // 2) Exit settlement (C72) while reward template is still missing -> must NOT silently swallow reward
        var framesMissing = await SendAsync(72, new byte[1], 4);
        Check.True(preparedIds.Contains(rewardBoxId), "prepareItems must be invoked before template lookup");
        Check.True(results.Any(r => r.Name == "Client110LegionRewardTemplateMissing"), "Missing template must be explicitly recorded");
        Check.Equal(0, store.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        Check.True(framesMissing.All(p => p.Opcode != Client110SkillsMailPackets.MailListNoticeOpcode), "No N97 when mail failed to deliver");

        // 3) Register reward template and trigger town sync (C36) -> delivers directly to bag + pushes 188B N14 (no mail when bag has space)
        templates.Add(new LocalItemTemplate(rewardBoxId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        var framesDelivered = await SendAsync(36, new byte[25], 5);

        Check.Equal(0, store.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        var bagRow = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Template.TemplateId == rewardBoxId);
        Check.Equal(rewardBoxCount, bagRow.Count);

        var bag14 = framesDelivered.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(bag14.Body.AsSpan(1)));
        Check.Equal(rewardBoxId, BinaryPrimitives.ReadUInt32LittleEndian(bag14.Body.AsSpan(3 + 2)));
        Check.Equal(rewardBoxCount, BinaryPrimitives.ReadUInt32LittleEndian(bag14.Body.AsSpan(3 + 6)));
        Check.True(framesDelivered.All(p => p.Opcode != Client110SkillsMailPackets.MailListNoticeOpcode), "Direct bag delivery should not push N97 mail");

        // 4) Idempotency: another C36 must not duplicate delivered bag items
        var framesRepeat = await SendAsync(36, new byte[25], 6);
        Check.Equal(rewardBoxCount, LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Template.TemplateId == rewardBoxId).Count);
        Check.True(framesRepeat.All(p => p.Opcode != 14), "Already flushed reward must not redeliver");
    }

    // -------------------------------------------------------------------------
    // Case 8: Dusky Island (ch91) C2142 codec, N2468/N2469 layout, merged N108 & 3-phase lifecycle
    // -------------------------------------------------------------------------
    private static async Task DuskyIslandEndToEndLifecycleAndCodec()
    {
        byte[] material = Enumerable.Range(0, LocalChannelInformationPackets.CodecMaterialLength)
            .Select(i => (byte)((i * 23 + 7) & 0xFF))
            .ToArray();
        using var crypto = new Client110PacketCrypto(material);
        byte[] c2142 = BuildC2046OrC2079(action: 2u, operIndex: 3, garbageSeed: 0xF1);
        byte[] wire2142 = Client110PacketCodec.EncodeGameC2S(1, Client110LegionPreBakalPackets.DuskyIslandOperationSelectOpcode, 1, c2142, crypto);
        var decoded2142 = Client110PacketCodec.DecodeGameC2S(wire2142, crypto);
        Check.Bytes(c2142, decoded2142.Body);
        var parsed2142 = Client110LegionPreBakalPackets.ReadC2142(decoded2142.Body);
        Check.Equal(2u, parsed2142.Action);
        Check.Equal((short)3, parsed2142.OperIndex);

        Check.Equal(19, Client110LegionPreBakalPackets.Ack2142(2, 3, 1).Length);
        Check.Equal(121, Client110LegionPreBakalPackets.Notice2468().Length);
        Check.Equal(3, Client110LegionPreBakalPackets.Notice2469(3, 1).Length);

        var catalog = Client110LegionBakalCatalog.Default;
        var grants = new List<Client110LegionRewardGrant>();
        uint currentDungeonId = 0;

        var session = new GameSession(64, new SeedExecutor());
        var character = MakeTestCharacter(level: 110, town: (ushort)catalog.DuskyIsland.TownId, area: 1);
        var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, session.Id, 1, LocalEntryPhase.Selected, [character], character);
        var channel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(178, 1, 562, 234, 0))
        {
            SpecialChannelId = 91,
            PendingPlacement = false
        };
        await session.SubmitAsync(new SeedStateCommand(account, channel));
        await using (session)
        {
            var outbound = new List<WirePacket>();
            var ctx = new RouteContext(session, (raw, _) =>
            {
                outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask)
            {
                ChannelId = 91,
                Client110Bridge = true
            };

            var fallback = new DelegateHandler(async (pkt, c) =>
            {
                if (pkt.Opcode == 39 && currentDungeonId != 0)
                {
                    var room = new LocalDungeonRoom(0, 0, currentDungeonId, []);
                    var def = new LocalDungeonDefinition(currentDungeonId, 110, 0, 0, 0, room);
                    var clearedRun = new LocalDungeonState(c.Session.Id, 1, character.Id, LocalDungeonPhase.Ready, 359, [currentDungeonId], def, 1)
                    {
                        RunId = Guid.NewGuid(),
                        Room = room,
                        DungeonCleared = true,
                        ClearElapsedMilliseconds = 35_000,
                        Client110SpecialLobbyEntry = true
                    };
                    await c.Session.SubmitAsync(new SeedStateCommand(clearedRun));
                }
                if (pkt.Opcode == 72)
                    await c.Session.SubmitAsync(new SeedStateCommand(LocalDungeonState.Empty));
                return new("Inner", $"op={pkt.Opcode}");
            });
            var inner = new ushort[] { 4, 15, 16, 35, 36, 37, 39, 45, 72, 117, 120, 143 }
                .Select(op => new KeyValuePair<RouteKey, IFrameHandler>(new(TransportKind.Game, PacketDirection.ClientToServer, 1, op), fallback))
                .ToList();

            var map = Client110LegionPreBakalModule.Routes(
                    inner,
                    catalog,
                    strictGates: false,
                    rewardGranter: (_, g, _) => { grants.Add(g); return ValueTask.FromResult(true); },
                    extraOpenEventIds: [2599])
                .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
                .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

            async Task<List<WirePacket>> SendAsync(ushort op, byte[] body, ushort seq)
            {
                outbound.Clear();
                var pkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, body);
                await map[op].HandleAsync(pkt, ctx, CancellationToken.None);
                return outbound.ToList();
            }

            // 1) C120 sync pushes merged N108 (preserving festival event 2599 + endgame 642), N2262, and 121B N2468
            var syncFrames = await SendAsync(120, [], 1);
            var n108 = syncFrames.Single(f => f.Class == 0 && f.Opcode == 108);
            ushort evCount = BinaryPrimitives.ReadUInt16LittleEndian(n108.Body.AsSpan(0, 2));
            var evIds = Enumerable.Range(0, evCount).Select(i => BinaryPrimitives.ReadUInt16LittleEndian(n108.Body.AsSpan(2 + i * 15, 2))).ToHashSet();
            Check.True(evIds.Contains(2599), "Merged N108 must preserve regular festival event 2599");
            Check.True(evIds.Contains(642), "Merged N108 must include Dusky Island open_event 642");
            Check.True(syncFrames.Any(f => f.Class == 0 && f.Opcode == 2262 && f.Body.Length == 84));
            Check.True(syncFrames.Any(f => f.Class == 0 && f.Opcode == 2468 && f.Body.Length == 121));

            // 2) C2042 start -> C2142 select liberation (oper=3) -> 3 phases enter/clear/reward-end
            var startFrames = await SendAsync(2042, BuildC2042((uint)Client110LegionType.DuskyIsland), 2);
            Check.True(startFrames.Any(f => f.Class == 1 && f.Opcode == 2042 && f.Body[0] == 1));
            Check.True(startFrames.Any(f => f.Class == 0 && f.Opcode == 2468 && f.Body.Length == 121));

            var operFrames = await SendAsync(2142, c2142, 3);
            Check.True(operFrames.Any(f => f.Class == 1 && f.Opcode == 2142 && f.Body.Length == 20));
            Check.True(operFrames.Any(f => f.Class == 0 && f.Opcode == 2469 && f.Body.Length == 3));

            for (int phase = 0; phase < 3; phase++)
            {
                currentDungeonId = catalog.DuskyIsland.Bosses[phase].DungeonId;
                var enterFrames = await SendAsync(2044, BuildC2044((uint)Client110LegionType.DuskyIsland, phase), (ushort)(10 + phase * 3));
                Check.True(enterFrames.Any(f => f.Class == 1 && f.Opcode == 2044 && f.Body[0] == 1));
                var clearFrames = await SendAsync(39, new byte[4], (ushort)(11 + phase * 3));
                Check.True(clearFrames.Any(f => f.Class == 0 && f.Opcode == 2260 && f.Body.Length == 1772));
                Check.True(clearFrames.Any(f => f.Class == 0 && f.Opcode == 2261 && f.Body.Length == 1605));
                await SendAsync(2045, BuildC2045((uint)Client110LegionType.DuskyIsland, phase, (byte)phase), (ushort)(12 + phase * 3));
                await SendAsync(72, [1, 2, 1], (ushort)(90 + phase));
            }

            Check.Equal(3, grants.Count);
            Check.True(grants[^1].Items.Any(item => item.ItemId == catalog.DuskyIsland.TotalRewardItemId), "Final Dusky Island clear must include total reward material");
        }
    }

    // -------------------------------------------------------------------------
    // Case 9: Full ch81 Ispins Area3 -> Party C12(SemiRaidType=16) -> C2044 drives real LocalDungeon -> Clear -> SpecialLobby Mail
    // -------------------------------------------------------------------------
    private static async Task LegionSpecialLobbyPartyC12AndC2044DrivenRealDungeonEntryClearAndMail()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        uint ashcoreId = catalog.Ispins.Dragons[0].DungeonId; // 100002985
        uint tierRewardId = catalog.Ispins.OperationTiers[2].RewardBoxItemId;
        uint tierRewardCount = catalog.Ispins.OperationTiers[2].RewardBoxCount;

        var store = new InMemoryRewardMailStore();
        var templates = new MutableRewardTemplates();
        templates.Add(new LocalItemTemplate(tierRewardId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        templates.Add(new LocalItemTemplate(catalog.Ispins.TotalRewardItemId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));

        // Real-PVF-aligned Ispins dungeon: Start=(1,0) holds blocking Boss (t=3), aligned Boss=(1,0)
        var boss = new LocalDungeonMonster(109014132u, 140, Type: 3, BlocksRoom: true);
        var startRoom = new LocalDungeonRoom(1, 0, 100006468u, [boss], 0);
        var ashcoreDef = new LocalDungeonDefinition(ashcoreId, 1, 0, 1, 0, startRoom)
        {
            Rooms = [startRoom],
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

        var towns = new GateFreeSpecialTownRoutes();
        var dungeons = new MapDungeonCatalog(new Dictionary<(int Gate, uint Id), LocalDungeonDefinition> { [(330, ashcoreId)] = ashcoreDef });
        var quests = new EmptyQuestCatalog();

        ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
        chain = new LocalAssetsExecutor(store, chain, templates);
        chain = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, chain);
        chain = new LocalMailboxPresentationExecutor(chain);
        chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
        chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
        chain = new LocalRevivalExecutor(store, chain);
        chain = new LocalDungeonSettlementExecutor(store, store, chain);
        chain = new PartyAuthorityChainExecutor(store, chain);
        chain = new SeedChainExecutor(chain);

        await using var partyWorld = new LocalPartyWorld();
        await using var session = new GameSession(64, chain);
        var character = MakeTestCharacter(level: 110, town: 38, area: 1);
        var initAssets = new LocalAssetsSnapshot(session.Id, 1, character.Id, character.Revision, []) { Gold = 50_000, Coin = 5 };
        var initAccount = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, session.Id, 1, LocalEntryPhase.Selected, [character], character);
        // Place player in ch81 Town 146 Area 3 (verifies Area 3 admission + no [dungeon gate] fallback -> gate 330)
        var initChannel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(146, 3, 562, 234, 0))
        {
            SpecialChannelId = 81,
            PendingPlacement = false
        };
        store.Seed(initAccount, initAssets);
        await session.SubmitAsync(new SeedStateCommand(initAccount, initAssets, initChannel));

        var outbound = new List<WirePacket>();
        var context = new RouteContext(session, (raw, _) =>
        {
            outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = 81,
            Client110Bridge = true,
            NativePartyNotices = true,
            NativeChannelInformation = true,
            TrySendBatch = (frames, guard) =>
            {
                if (!guard()) return false;
                foreach (var raw in frames)
                    outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return true;
            }
        };

        var entryModule = new LocalEntryModule(store, [], () => 28019, null);
        var dungeonRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        var legionRoutes = Client110LegionPreBakalModule.Routes(dungeonRoutes, catalog, strictGates: false, rewardGranter: null, itemTemplates: templates);
        var routeMap = legionRoutes
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);
        var partyModule = new LocalPartyModule(partyWorld);

        async Task<List<WirePacket>> SendAsync(ushort opcode, byte[] body, ushort seq)
        {
            outbound.Clear();
            var pkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, body);
            routeMap.TryGetValue(opcode, out var inner);
            await partyModule.HandleAsync(pkt, inner, context, CancellationToken.None);
            return outbound.ToList();
        }

        // 1) Create 1-player legion party via 110CN C12 with SemiRaidType=16 (Variant 2: 8B slot roles + 0xFFFFFFFF)
        byte[] c12 = new PacketWriter(30)
            .U8(0).U8(1)             // kind=0, style=1 (preset title)
            .U8(4).U32(0).U8(5)      // capacity=4, dungeon=0, difficulty=5
            .U16(0).U8(0)            // detailRaw6, detailRaw8
            .U8(16).U16(0)           // SemiRaidType=16 (110CN legion), SemiRaidMode=0
            .Raw(new byte[8])        // 8B slot role config
            .U32(0xFFFFFFFFu)        // 110CN sentinel
            .Bytes();
        var partyFrames = await SendAsync(12, c12, 1);
        Check.True(partyFrames.Any(f => f.Class == 1 && f.Opcode == 12 && f.Body[0] == 1), "C12 party create must succeed in ch81 SpecialLobby");
        Check.True(partyFrames.Any(f => f.Class == 0 && f.Opcode == 9), "C12 must broadcast 110CN N9 without throwing on SemiRaidType=16");
        Check.True(!partyWorld.RequiresSharedAdmission(session.Id), "1-player legion party must not trigger multi-player admission lock");

        // 2) C2042 start + C2046 tier 2 (real card ID from pool 2: 8..11) + C2044 enter phase 0 -> server automatically enters Ashcore 100002985 and sends N28/N29!
        var startFrames = await SendAsync(2042, BuildC2042((uint)Client110LegionType.Ispins), 2);
        var startN2263 = startFrames.Single(f => f.Class == 0 && f.Opcode == 2263 && f.Body.Length == 79);
        short tier2CardId = BinaryPrimitives.ReadInt16LittleEndian(startN2263.Body.AsSpan(0x33 + 16, 2));
        await SendAsync(2046, BuildC2046OrC2079(2u, tier2CardId), 3);
        var enterFrames = await SendAsync(2044, BuildC2044((uint)Client110LegionType.Ispins, 0), 4);
        Check.True(enterFrames.Any(f => f.Class == 1 && f.Opcode == 2044 && f.Body[0] == 1), "ACK 2044 must succeed");
        Check.True(enterFrames.Any(f => f.Class == 0 && f.Opcode == 27), "C2044 must send N27");
        Check.True(enterFrames.Any(f => f.Class == 0 && f.Opcode == 28), "C2044 must drive N28 dungeon entry");
        Check.True(enterFrames.Any(f => f.Class == 0 && f.Opcode == 29), "C2044 must drive N29 room entry");
        var loadingRun = session.Snapshot.Get<LocalDungeonState>()!;
        Check.Equal(LocalDungeonPhase.Loading, loadingRun.Phase);
        Check.Equal(ashcoreId, loadingRun.Definition!.Id);

        // 3) C37(8B) loaded -> 110CN 70B C39 kill Boss actor -> triggers real DungeonCleared + N2260/N2261!
        await SendAsync(37, new byte[8], 5);
        ushort bossActor = LocalDungeonNavigation.SceneActorBase(session.Snapshot.Get<LocalDungeonState>()!);
        byte[] killBoss = new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes)
            .U32(bossActor).U16(character.Id)
            .U64(0).U32(0).U64(0).U32(0).U8(0).Raw(new byte[39])
            .Bytes();
        var killFrames = await SendAsync(39, killBoss, 6);
        Check.True(session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared, "Killing Ashcore in Start=(1,0) must clear dungeon");
        Check.True(killFrames.Any(f => f.Class == 0 && f.Opcode == 2260), "Clear must send N2260");

        // 4) Settlement C117(39B) + C46(49B) + C72(3B) exit -> C35(7B) lobby recovery -> delivers system mail directly in SpecialLobby (Phase==Selected)!
        byte[] c117 = new byte[Client110DungeonPackets.BossConfirmationRequestBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(c117.AsSpan(0, 2), character.Id);
        BinaryPrimitives.WriteUInt16LittleEndian(c117.AsSpan(2, 2), bossActor);
        await SendAsync(117, c117, 7);
        byte[] c46 = new byte[49];
        c46[3] = 1;
        c46[10] = 88;
        await SendAsync(46, c46, 8);
        await SendAsync(72, [1, 2, 1], 9);
        var recoveryFrames = await SendAsync(35, new PacketWriter(7).U16(562).U16(234).U8(5).U16(100).Bytes(), 10);

        Check.Equal(LocalEntryPhase.Selected, session.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
        Check.Equal(0, store.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        var deliveredBagRow = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Template.TemplateId == tierRewardId);
        Check.Equal(tierRewardCount, deliveredBagRow.Count);
        Check.True(recoveryFrames.Any(f => f.Class == 0 && f.Opcode == 14),
            "SpecialLobby C35 recovery must deliver legion reward directly to bag and push N14");
    }

    // -------------------------------------------------------------------------
    // Case 11: Ispins (ch81) Death Countdown Expiry & Unsettled C72 [1,2,0] Retreat
    // -------------------------------------------------------------------------
    private static async Task IspinsDeathExpiryAndUnsettledC72Retreat()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        uint ashcoreId = catalog.Ispins.Dragons[0].DungeonId; // 100002985
        var store = new InMemoryRewardMailStore();
        var templates = new MutableRewardTemplates();

        var startRoom = new LocalDungeonRoom(1, 0, 100007372u, [new LocalDungeonMonster(109014830u, 140, Type: 3, BlocksRoom: true)], 0);
        var ashcoreDef = new LocalDungeonDefinition(ashcoreId, 1, 0, 1, 0, startRoom)
        {
            Rooms = [startRoom],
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

        var towns = new GateFreeSpecialTownRoutes();
        var dungeons = new MapDungeonCatalog(new Dictionary<(int Gate, uint Id), LocalDungeonDefinition> { [(330, ashcoreId)] = ashcoreDef });
        var quests = new EmptyQuestCatalog();

        long nowTicks = 100L * System.Diagnostics.Stopwatch.Frequency;
        ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
        chain = new LocalAssetsExecutor(store, chain, templates);
        chain = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, chain);
        chain = new LocalMailboxPresentationExecutor(chain);
        chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
        chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
        chain = new LocalRevivalExecutor(store, chain, () => nowTicks);
        chain = new LocalDungeonSettlementExecutor(store, store, chain);
        chain = new SeedChainExecutor(chain);

        await using var session = new GameSession(64, chain);
        var character = MakeTestCharacter(level: 110, town: 38, area: 1);
        var initAssets = new LocalAssetsSnapshot(session.Id, 1, character.Id, character.Revision, []) { Gold = 50_000, Coin = 5 };
        var initAccount = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, session.Id, 1, LocalEntryPhase.Selected, [character], character);
        var initChannel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(146, 3, 562, 234, 0))
        {
            SpecialChannelId = 81,
            PendingPlacement = false
        };
        store.Seed(initAccount, initAssets);
        await session.SubmitAsync(new SeedStateCommand(initAccount, initAssets, initChannel));

        var outbound = new List<WirePacket>();
        var context = new RouteContext(session, (raw, _) =>
        {
            outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = 81,
            Client110Bridge = true,
            NativePartyNotices = true,
            NativeChannelInformation = true
        };

        var entryModule = new LocalEntryModule(store, [], () => 28019, null);
        var dungeonRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        var legionRoutes = Client110LegionPreBakalModule.Routes(dungeonRoutes, catalog, strictGates: false, rewardGranter: null, itemTemplates: templates);
        var routeMap = legionRoutes
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        async Task<(RouteResult Result, List<WirePacket> Sent)> SendAsync(ushort opcode, byte[] body, ushort seq)
        {
            outbound.Clear();
            var pkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, body);
            var res = await routeMap[opcode].HandleAsync(pkt, context, CancellationToken.None);
            return (res, outbound.ToList());
        }

        // 1) Start Ispins, select card, enter Ashcore 100002985 and load
        var (_, startFrames) = await SendAsync(2042, BuildC2042((uint)Client110LegionType.Ispins), 1);
        var startN2263 = startFrames.Single(f => f.Class == 0 && f.Opcode == 2263 && f.Body.Length == 79);
        short tier2CardId = BinaryPrimitives.ReadInt16LittleEndian(startN2263.Body.AsSpan(0x33 + 16, 2));
        await SendAsync(2046, BuildC2046OrC2079(2u, tier2CardId), 2);
        await SendAsync(2044, BuildC2044((uint)Client110LegionType.Ispins, 0), 3);
        await SendAsync(37, new byte[8], 4);

        // 2) Die in Ashcore, then click retreat -> client sends C72 [1, 2, 0] (0x1411c1cf0)
        byte[] c40 = new PacketWriter(6).U16(320).U16(210).U16(character.Id).Bytes();
        var (deadRes, deadFrames) = await SendAsync(40, c40, 5);
        Check.Equal("LocalRevivalDead", deadRes.Outcome);
        Check.True(deadFrames.Any(f => f.Class == 0 && f.Opcode == 32), "C40 must emit N32");

        var (retreatRes, retreatFrames) = await SendAsync(72, [1, 2, 0], 6);
        Check.Equal("LocalRevivalReturned", retreatRes.Outcome);
        Check.True(retreatFrames.Any(f => f.Class == 1 && f.Opcode == 72 && f.Body.SequenceEqual(new byte[] { 1, 1, 2 })),
            "Unsettled Ispins C72 [1,2,0] retreat must reply ACK72 [1,1,2]");
        Check.True(retreatFrames.Any(f => f.Class == 0 && f.Opcode == 23 && f.Body.Length == 16), "C72 retreat must send 16B N23");
        Check.True(retreatFrames.Any(f => f.Class == 0 && f.Opcode == 24 && f.Body.Length == 19), "C72 retreat must send 19B N24");
        Check.True(retreatFrames.Any(f => f.Class == 0 && f.Opcode == 2263), "C72 retreat must refresh N2263 panel");
        Check.Equal(LocalDungeonPhase.Idle, session.Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.Equal(0, store.Account.Selected!.Gameplay.Mailbox.Mails.Length);

        // 3) Return to SpecialLobby via C35, re-enter Ashcore, die again, and let death countdown expire via LocalDeathLifecycle
        await SendAsync(35, new PacketWriter(7).U16(562).U16(234).U8(5).U16(100).Bytes(), 7);
        var (_, reenterFrames) = await SendAsync(2044, BuildC2044((uint)Client110LegionType.Ispins, 0), 8);
        Check.True(reenterFrames.Any(f => f.Class == 0 && f.Opcode == 28), "Re-entering Ashcore after C72 retreat must succeed");
        await SendAsync(37, new byte[8], 9);
        await SendAsync(40, c40, 10);

        var expirySent = new System.Collections.Concurrent.ConcurrentQueue<WirePacket>();
        var expiryDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lifecycleCtx = new RouteContext(
            session,
            (raw, _) =>
            {
                var pkt = PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient);
                expirySent.Enqueue(pkt);
                // Returning with unchanged assets has no bag delta. Town placement
                // is the completion event; an unconditional N13 is no longer sent.
                if (pkt.Class == 0 && pkt.Opcode == 24)
                    expiryDone.TrySetResult();
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = 81,
            Client110Bridge = true
        };

        var lifecycle = new LocalDeathLifecycle(new NoopLifecycle());
        await lifecycle.OpenedAsync(TransportKind.Game, lifecycleCtx, default);
        try
        {
            Interlocked.Add(ref nowTicks, 11L * System.Diagnostics.Stopwatch.Frequency);
            var hit = await Task.WhenAny(expiryDone.Task, Task.Delay(5000));
            Check.True(hit == expiryDone.Task, "Ispins death countdown expiry must push 110CN N23/N24");
        }
        finally
        {
            await lifecycle.ClosedAsync(TransportKind.Game, session);
        }

        var expiryFrames = expirySent.ToArray();
        Check.True(expiryFrames.Any(f => f.Class == 0 && f.Opcode == 23 && f.Body.Length == 16), "Expiry must push 16B N23");
        Check.True(expiryFrames.Any(f => f.Class == 0 && f.Opcode == 24 && f.Body.Length == 19), "Expiry must push 19B N24");
        Check.Equal(LocalDungeonPhase.Idle, session.Snapshot.Get<LocalDungeonState>()!.Phase);

        // 4) C35 lobby arrival after async death-expiry return must clear stale IspinsActiveDungeonId and push N2262+N2263
        var (_, postExpiryC35) = await SendAsync(35, new PacketWriter(7).U16(562).U16(234).U8(5).U16(100).Bytes(), 11);
        Check.True(postExpiryC35.Any(f => f.Class == 0 && f.Opcode == 2262), "C35 after async death expiry must refresh N2262");
        Check.True(postExpiryC35.Any(f => f.Class == 0 && f.Opcode == 2263), "C35 after async death expiry must refresh N2263");
    }

    private sealed class NoopLifecycle : IConnectionLifecycle
    {
        public ValueTask OpenedAsync(TransportKind transport, RouteContext context, CancellationToken token) => ValueTask.CompletedTask;
        public ValueTask ClosedAsync(TransportKind transport, GameSession session) => ValueTask.CompletedTask;
    }

    // -------------------------------------------------------------------------
    // Case 10: Pre-Bakal (ch82) Party C12(SemiRaidType=17) -> gate339 fallback -> 3 dragons clear triggers DungeonCleared + N2292
    // -------------------------------------------------------------------------
    private static async Task PreBakalThreeDragonClearAndRealPvfAlignment()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        uint preBakalId = catalog.PreBakal.DungeonId; // 100003219
        var store = new InMemoryRewardMailStore();
        var templates = new MutableRewardTemplates();
        templates.Add(new LocalItemTemplate(catalog.PreBakal.ClearRewardBoxItemId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        templates.Add(new LocalItemTemplate(catalog.PreBakal.ClearRewardMaterialItemId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));

        // 4-room connected Pre-Bakal subset with true PVF dragon coordinates:
        // Start(0,3) -> (2,1) Sparazzi -> (5,3) Skasa -> (2,5) Hismar, plus empty declared Boss(6,6)
        // Use simple adjacent path via direct gates for deterministic C45 traversal:
        // Actually LocalDungeonNavigation checks Manhattan adjacency with directional gates,
        // so connect Start(0,3)->(1,3)->(2,3)->(2,2)->(2,1)[Evil], (2,3)->(3,3)->(4,3)->(5,3)[Ice], (2,3)->(2,4)->(2,5)[Berserk].
        var rooms = new List<LocalDungeonRoom>
        {
            new(0, 3, 100007870u, [], 15),
            new(1, 3, 100007871u, [], 15),
            new(2, 3, 100007872u, [], 15),
            new(2, 2, 100007873u, [], 15),
            new(2, 1, 100007900u, [new LocalDungeonMonster(109014950u, 140, Type: 3, BlocksRoom: true)], 15),
            new(3, 3, 100007874u, [], 15),
            new(4, 3, 100007875u, [], 15),
            new(5, 3, 100007882u, [new LocalDungeonMonster(109015353u, 140, Type: 3, BlocksRoom: true)], 15),
            new(2, 4, 100007876u, [], 15),
            new(2, 5, 100007891u, [new LocalDungeonMonster(109015103u, 140, Type: 3, BlocksRoom: true)], 15),
            new(6, 3, 100007877u, [], 15),
            new(6, 4, 100007878u, [], 15),
            new(6, 5, 100007879u, [], 15),
            new(6, 6, 100007904u, [], 15)
        };
        var preBakalDef = new LocalDungeonDefinition(preBakalId, 1, 0, 6, 6, rooms[0])
        {
            Rooms = [.. rooms],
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

        var towns = new GateFreeSpecialTownRoutes();
        var dungeons = new MapDungeonCatalog(new Dictionary<(int Gate, uint Id), LocalDungeonDefinition> { [(339, preBakalId)] = preBakalDef });
        var quests = new EmptyQuestCatalog();

        ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
        chain = new LocalAssetsExecutor(store, chain, templates);
        chain = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, chain);
        chain = new LocalMailboxPresentationExecutor(chain);
        chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
        chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
        chain = new LocalRevivalExecutor(store, chain);
        chain = new LocalDungeonSettlementExecutor(store, store, chain);
        chain = new PartyAuthorityChainExecutor(store, chain);
        chain = new SeedChainExecutor(chain);

        await using var partyWorld = new LocalPartyWorld();
        await using var session = new GameSession(64, chain);
        var character = MakeTestCharacter(level: 110, town: 38, area: 1);
        var initAssets = new LocalAssetsSnapshot(session.Id, 1, character.Id, character.Revision, []) { Gold = 50_000, Coin = 5 };
        var initAccount = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, session.Id, 1, LocalEntryPhase.Selected, [character], character);
        var initChannel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(161, 2, 800, 220, 0))
        {
            SpecialChannelId = 83,
            PendingPlacement = false
        };
        store.Seed(initAccount, initAssets);
        await session.SubmitAsync(new SeedStateCommand(initAccount, initAssets, initChannel));

        var outbound = new List<WirePacket>();
        var context = new RouteContext(session, (raw, _) =>
        {
            outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = 83,
            Client110Bridge = true,
            NativePartyNotices = true,
            NativeChannelInformation = true,
            TrySendBatch = (frames, guard) =>
            {
                if (!guard()) return false;
                foreach (var raw in frames)
                    outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return true;
            }
        };

        var entryModule = new LocalEntryModule(store, [], () => 28019, null);
        var dungeonRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        var legionRoutes = Client110LegionPreBakalModule.Routes(dungeonRoutes, catalog, strictGates: false, rewardGranter: null, itemTemplates: templates);
        var routeMap = legionRoutes
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);
        var partyModule = new LocalPartyModule(partyWorld);

        async Task<List<WirePacket>> SendAsync(ushort opcode, byte[] body, ushort seq)
        {
            outbound.Clear();
            var pkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, body);
            routeMap.TryGetValue(opcode, out var inner);
            await partyModule.HandleAsync(pkt, inner, context, CancellationToken.None);
            return outbound.ToList();
        }

        // 1) Party create C12 with SemiRaidType=17 + C2064 start
        byte[] c12 = new PacketWriter(22)
            .U8(0).U8(1).U8(4).U32(0).U8(5).U16(0).U8(0).U8(17).U16(0)
            .U32(0xFFFFFFFFu)
            .Bytes();
        var p12 = await SendAsync(12, c12, 1);
        Check.True(p12.Any(f => f.Class == 1 && f.Opcode == 12 && f.Body[0] == 1), "Pre-Bakal C12 party create must succeed");

        await SendAsync(2064, [], 2);

        // 2) Select C15 + Enter C16 (100003219) via logical gate 339 fallback -> C37 loaded
        var selFrames = await SendAsync(15, new PacketWriter(4).U32(preBakalId).Bytes(), 3);
        Check.True(selFrames.Any(f => f.Class == 1 && f.Opcode == 15 && f.Body[0] == 1), "Pre-Bakal C15 must succeed via gate 339 fallback");
        byte[] enter16 = new PacketWriter(25).U32(preBakalId).U8(0).U16(0).U8(0).U8(0).U16(0).U32(0).U8(0).U32(0).U8(0).U32(0).Bytes();
        var entFrames = await SendAsync(16, enter16, 4);
        Check.True(entFrames.Any(f => f.Class == 0 && f.Opcode == 28), "Pre-Bakal C16 must send N28");
        await SendAsync(37, new byte[8], 5);

        ushort seqCounter = 10;
        async Task MoveToAsync(byte x, byte y)
        {
            byte[] move118 = new byte[118];
            move118[0] = x;
            move118[1] = y;
            var mv = await SendAsync(45, move118, seqCounter++);
            Check.True(mv.Any(f => f.Class == 1 && f.Opcode == 45 && f.Body[0] == 1), $"Move to ({x},{y}) must succeed");
            await SendAsync(37, new byte[8], seqCounter++);
        }

        async Task<List<WirePacket>> KillCurrentRoomBossAsync()
        {
            ushort actor = LocalDungeonNavigation.SceneActorBase(session.Snapshot.Get<LocalDungeonState>()!);
            byte[] kill = new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes)
                .U32(actor).U16(character.Id)
                .U64(0).U32(0).U64(0).U32(0).U8(0).Raw(new byte[39])
                .Bytes();
            return await SendAsync(39, kill, seqCounter++);
        }

        // 3) Kill Dragon 1 at (2,1) -> updates N2290, NOT yet cleared
        await MoveToAsync(1, 3);
        await MoveToAsync(2, 3);
        await MoveToAsync(2, 2);
        await MoveToAsync(2, 1);
        var d1Frames = await KillCurrentRoomBossAsync();
        Check.True(!session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared, "1/3 dragons must not trigger DungeonCleared");
        Check.True(d1Frames.Any(f => f.Class == 0 && f.Opcode == 2290), "Dragon 1 kill must push live N2290 HUD update");

        // 4) Kill Dragon 2 at (5,3) -> updates N2290, NOT yet cleared
        await MoveToAsync(2, 2);
        await MoveToAsync(2, 3);
        await MoveToAsync(3, 3);
        await MoveToAsync(4, 3);
        await MoveToAsync(5, 3);
        var d2Frames = await KillCurrentRoomBossAsync();
        Check.True(!session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared, "2/3 dragons must not trigger DungeonCleared");
        Check.True(d2Frames.Any(f => f.Class == 0 && f.Opcode == 2290), "Dragon 2 kill must push live N2290 HUD update");

        // 5) Kill Dragon 3 at (2,5) -> immediately triggers DungeonCleared + N2292 clear reward!
        await MoveToAsync(4, 3);
        await MoveToAsync(3, 3);
        await MoveToAsync(2, 3);
        await MoveToAsync(2, 4);
        await MoveToAsync(2, 5);
        var d3Frames = await KillCurrentRoomBossAsync();
        Check.True(session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared, "Killing all 3 dragons must trigger DungeonCleared");
        Check.True(d3Frames.Any(f => f.Class == 0 && f.Opcode == 2292), "Pre-Bakal 3-dragon clear must send N2292");
    }

    // -------------------------------------------------------------------------
    // Case 19: 机械崛起：开战 N2290 防闪退字节布局 + 原生 DragonId(1..3)/复活币/能量上限
    //          + 任意顺序击杀三龙 C117/C46/C69/C70/C1645/C72 全链路结算与第二轮重开
    // -------------------------------------------------------------------------
    private static async Task PreBakalCrashFixWireLayoutAndFullSettlementLifecycle()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        uint preBakalId = catalog.PreBakal.DungeonId; // 100003219
        var store = new InMemoryRewardMailStore();
        var templates = new MutableRewardTemplates();
        foreach (uint itemId in new[]
        {
            catalog.PreBakal.ClearRewardBoxItemId,      // 10336284 爆龙王印章
            10336285u,                                   // 燃烧的爆龙王印章
            catalog.PreBakal.ClearRewardMaterialItemId, // 10337789 龙之业火
            10327283u                                    // 金绿柱石
        })
        {
            templates.Add(new LocalItemTemplate(itemId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        }
        foreach (uint eqId in catalog.EquipmentRewards.FixedEpics.Concat(catalog.EquipmentRewards.CustomEpics).Concat(catalog.EquipmentRewards.BakalFusions).Distinct())
        {
            templates.Add(new LocalItemTemplate(eqId, LocalItemKind.Equipment, 9, 64, 13, 1, 35, 105, 0xFFFF, SampleHash));
        }

        // 包含小怪通路房 (1,3)、三龙房 (2,1)/(5,3)/(2,5) 及空占位声明 Boss 房 (6,6)
        var rooms = new List<LocalDungeonRoom>
        {
            new(0, 3, 100007870u, [], 15),
            new(1, 3, 100007871u, [new LocalDungeonMonster(109015120u, 140, Type: 0, BlocksRoom: true)], 15),
            new(2, 3, 100007872u, [], 15),
            new(2, 2, 100007896u, [], 15),
            new(2, 1, 100007900u, [new LocalDungeonMonster(109014950u, 140, Type: 3, BlocksRoom: true)], 15),
            new(3, 3, 100007873u, [], 15),
            new(4, 3, 100007875u, [], 15),
            new(5, 3, 100007882u, [new LocalDungeonMonster(109015353u, 140, Type: 3, BlocksRoom: true)], 15),
            new(2, 4, 100007886u, [], 15),
            new(2, 5, 100007891u, [new LocalDungeonMonster(109015103u, 140, Type: 3, BlocksRoom: true)], 15),
            new(6, 6, 100007904u, [], 1)
        };
        var preBakalDef = new LocalDungeonDefinition(preBakalId, 1, 0, 6, 6, rooms[0])
        {
            Rooms = [.. rooms],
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

        var towns = new GateFreeSpecialTownRoutes();
        var dungeons = new MapDungeonCatalog(new Dictionary<(int Gate, uint Id), LocalDungeonDefinition> { [(339, preBakalId)] = preBakalDef });
        var quests = new EmptyQuestCatalog();

        ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
        chain = new LocalAssetsExecutor(store, chain, templates);
        chain = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, chain);
        chain = new LocalMailboxPresentationExecutor(chain);
        chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
        chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
        chain = new LocalRevivalExecutor(store, chain);
        chain = new LocalDungeonSettlementExecutor(store, store, chain);
        chain = new PartyAuthorityChainExecutor(store, chain);
        chain = new SeedChainExecutor(chain);

        await using var partyWorld = new LocalPartyWorld();
        await using var session = new GameSession(64, chain);
        var character = MakeTestCharacter(level: 110, town: 161, area: 2);
        var initAssets = new LocalAssetsSnapshot(session.Id, 1, character.Id, character.Revision, []) { Gold = 50_000, Coin = 10 };
        var initAccount = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, session.Id, 1, LocalEntryPhase.Selected, [character], character);
        var initChannel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(161, 2, 800, 220, 0))
        {
            SpecialChannelId = 83,
            PendingPlacement = false
        };
        store.Seed(initAccount, initAssets);
        await session.SubmitAsync(new SeedStateCommand(initAccount, initAssets, initChannel));

        var outbound = new List<WirePacket>();
        var context = new RouteContext(session, (raw, _) =>
        {
            outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = 83,
            Client110Bridge = true,
            NativePartyNotices = true,
            NativeChannelInformation = true,
            TrySendBatch = (frames, guard) =>
            {
                if (!guard()) return false;
                foreach (var raw in frames)
                    outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return true;
            }
        };

        var entryModule = new LocalEntryModule(store, [], () => 28019, null);
        var dungeonRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        var legionRoutes = Client110LegionPreBakalModule.Routes(dungeonRoutes, catalog, strictGates: false, rewardGranter: null, itemTemplates: templates);
        var routeMap = legionRoutes
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);
        var partyModule = new LocalPartyModule(partyWorld);

        async Task<List<WirePacket>> SendAsync(ushort opcode, byte[] body, ushort seq)
        {
            outbound.Clear();
            var pkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, body);
            routeMap.TryGetValue(opcode, out var inner);
            await partyModule.HandleAsync(pkt, inner, context, CancellationToken.None);
            return outbound.ToList();
        }

        static void AssertSafeN2290CellsAndNativeIds(byte[] n2290)
        {
            Check.Equal(256, n2290.Length);
            // 严格验证 DNF.exe 0xe1cb18 / 0xe296ea 防闪退安全边界：
            // 1) 非龙域格（含大本营 (0,3) 与走廊 (1,3)/(2,3)/(3,3)）、三龙中心格 (2,1)/(5,3)/(2,5) 及已清格的 byte[1..3] 必须为 0；
            // 2) 仅三个 3x3 龙域外围 8 格允许携带对应 regionId (1=邪龙z / 2=冰龙k / 3=狂龙h) 的 Named/Brute/Hidden。
            for (int cell = 0; cell < 49; cell++)
            {
                int x = cell % 7;
                int y = cell / 7;
                int off = 0x10 + cell * 4;
                byte cleared = n2290[off];
                byte expectedRegion = 0;
                if (x is >= 1 and <= 3 && y is >= 0 and <= 2 && !(x == 2 && y == 1))
                    expectedRegion = 1;
                else if (x is >= 4 and <= 6 && y is >= 2 and <= 4 && !(x == 5 && y == 3))
                    expectedRegion = 2;
                else if (x is >= 1 and <= 3 && y is >= 4 and <= 6 && !(x == 2 && y == 5))
                    expectedRegion = 3;

                if (cleared != 0 || expectedRegion == 0)
                {
                    Check.Equal((byte)0, n2290[off + 1]);
                    Check.Equal((byte)0, n2290[off + 2]);
                    Check.Equal((byte)0, n2290[off + 3]);
                }
                else
                {
                    Check.True(n2290[off + 1] == 0 || n2290[off + 1] == expectedRegion, $"Cell ({x},{y}) NamedId must be 0 or {expectedRegion}");
                    Check.True(n2290[off + 2] == 0 || n2290[off + 2] == expectedRegion, $"Cell ({x},{y}) BruteId must be 0 or {expectedRegion}");
                    Check.True(n2290[off + 3] == 0 || n2290[off + 3] == expectedRegion, $"Cell ({x},{y}) HiddenId must be 0 or {expectedRegion}");
                }
            }
            // 大本营 (0,3) -> index = 3*7+0 = 21，已清标记为 1
            Check.Equal((byte)1, n2290[0x10 + 21 * 4]);
            // 三龙槽 DragonId 必须严格对齐原生 MachineRevolution.cos 的 1, 2, 3
            Check.Equal((byte)1, n2290[0xd4]);
            Check.Equal((byte)2, n2290[0xde]);
            Check.Equal((byte)3, n2290[0xe8]);
            // 复活币：fieldF2(已用)=0, fieldF3(上限)=4 -> 剩余 = fieldF3 - fieldF2 = 4 > 0
            Check.Equal((byte)0, n2290[0xf2]);
            Check.Equal((byte)4, n2290[0xf3]);
        }

        static void AssertN2291Bounds(byte[] n2291)
        {
            Check.Equal(12, n2291.Length);
            for (int i = 0; i < 3; i++)
                Check.True(BinaryPrimitives.ReadUInt32LittleEndian(n2291.AsSpan(i * 4, 4)) <= 3u, "N2291 gauge must stay within native max_gauge=3");
        }

        ushort seq = 1;

        // 1) 建队 + C2064 开战 + C15/C16/C37 进图：校验防闪退 N2290 字节布局与 N2291 范围
        byte[] c12 = new PacketWriter(22).U8(0).U8(1).U8(4).U32(0).U8(5).U16(0).U8(0).U8(17).U16(0).U32(0xFFFFFFFFu).Bytes();
        await SendAsync(12, c12, seq++);
        var startFrames = await SendAsync(2064, [], seq++);
        var startN2290 = startFrames.Single(f => f.Class == 0 && f.Opcode == 2290);
        AssertSafeN2290CellsAndNativeIds(startN2290.Body);
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(startN2290.Body.AsSpan(0, 4)));
        AssertN2291Bounds(startFrames.Single(f => f.Class == 0 && f.Opcode == 2291).Body);

        await SendAsync(15, new PacketWriter(4).U32(preBakalId).Bytes(), seq++);
        byte[] enter16 = new PacketWriter(25).U32(preBakalId).U8(0).U16(0).U8(0).U8(0).U16(0).U32(0).U8(0).U32(0).U8(0).U32(0).Bytes();
        await SendAsync(16, enter16, seq++);
        var loadedFrames = await SendAsync(37, new byte[8], seq++);
        AssertSafeN2290CellsAndNativeIds(loadedFrames.Single(f => f.Class == 0 && f.Opcode == 2290).Body);
        AssertN2291Bounds(loadedFrames.Single(f => f.Class == 0 && f.Opcode == 2291).Body);

        async Task<List<WirePacket>> MoveToAsync(byte x, byte y)
        {
            byte[] move118 = new byte[118];
            move118[0] = x;
            move118[1] = y;
            var mv = await SendAsync(45, move118, seq++);
            Check.True(mv.Any(f => f.Class == 1 && f.Opcode == 45 && f.Body[0] == 1), $"Move to ({x},{y}) must succeed");
            var mv2290 = mv.Single(f => f.Class == 0 && f.Opcode == 2290);
            AssertSafeN2290CellsAndNativeIds(mv2290.Body);
            AssertN2291Bounds(mv.Single(f => f.Class == 0 && f.Opcode == 2291).Body);
            await SendAsync(37, new byte[8], seq++);
            var arrived = session.Snapshot.Get<LocalDungeonState>()!;
            ushort arrivedBase = LocalDungeonNavigation.SceneActorBase(arrived);
            if (arrived.Room!.Monsters.Select((m, i) => (Monster: m, Actor: checked((ushort)(arrivedBase + i))))
                .Any(m => m.Monster.NativeSpawnIndex == 10000u && !arrived.DeadActors.Contains(m.Actor)))
            {
                Check.True(mv2290.Body[0x10 + (y * 7 + x) * 4 + 2] != 0,
                    "A spawned brute must stay at the encountered board cell");
                Check.True(!arrived.ClearedRooms.Contains((x, y)), "An encountered brute blocks the room until death");
                var (_, bruteKill) = await KillCurrentRoomFirstMonsterAsync();
                var killed2290 = bruteKill.Single(f => f.Class == 0 && f.Opcode == 2290).Body;
                Check.Equal((byte)0, killed2290[0x10 + (y * 7 + x) * 4 + 2]);
            }
            return mv;
        }

        async Task<(ushort Actor, List<WirePacket> Frames)> KillCurrentRoomFirstMonsterAsync()
        {
            ushort actor = LocalDungeonNavigation.SceneActorBase(session.Snapshot.Get<LocalDungeonState>()!);
            byte[] kill = new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes)
                .U32(actor).U16(character.Id)
                .U64(0).U32(0).U64(0).U32(0).U8(0).Raw(new byte[39])
                .Bytes();
            return (actor, await SendAsync(39, kill, seq++));
        }

        async Task<List<WirePacket>> SendBossConfirmC117Async(ushort actor)
        {
            byte[] c117 = new byte[Client110DungeonPackets.BossConfirmationRequestBytes];
            BinaryPrimitives.WriteUInt16LittleEndian(c117.AsSpan(0, 2), character.Id);
            BinaryPrimitives.WriteUInt16LittleEndian(c117.AsSpan(2, 2), actor);
            return await SendAsync(117, c117, seq++);
        }

        // 2) 进入小怪房 (1,3) 清怪 -> 校验 (1,3) byte[0] 变 1，并能自由返回大本营 (0,3)
        await MoveToAsync(1, 3);
        var (_, mobFrames) = await KillCurrentRoomFirstMonsterAsync();
        var mobN2290 = mobFrames.Single(f => f.Class == 0 && f.Opcode == 2290);
        AssertSafeN2290CellsAndNativeIds(mobN2290.Body);
        Check.Equal((byte)1, mobN2290.Body[0x10 + (3 * 7 + 1) * 4]);
        await MoveToAsync(0, 3);
        await MoveToAsync(1, 3);

        // 3) 打乱顺序击杀第 1 条龙：邪龙 (2,1) -> 发 C117 必须返回 N115 ObjectConfirmed 不报错不断线！
        await MoveToAsync(2, 3);
        await MoveToAsync(2, 2);
        await MoveToAsync(2, 1);
        var (evilActor, evilKillFrames) = await KillCurrentRoomFirstMonsterAsync();
        Check.True(!session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared, "1/3 dragon must not clear dungeon");
        var evilN2290 = evilKillFrames.Single(f => f.Class == 0 && f.Opcode == 2290).Body;
        AssertSafeN2290CellsAndNativeIds(evilN2290);
        Check.Equal((byte)2, evilN2290[0xd5]); // 邪龙 DragonState = 2 (已击杀)
        Check.Equal((byte)1, evilN2290[0x10 + (1 * 7 + 2) * 4]); // 邪龙格 (2,1) 已清
        Check.Equal((byte)1, evilN2290[0x10 + (0 * 7 + 1) * 4]); // 邪龙域 z (1,0) 已清
        var evilC117 = await SendBossConfirmC117Async(evilActor);
        Check.True(evilC117.Any(f => f.Class == 0 && f.Opcode == 115), "Dragon 1 C117 must return N115 ObjectConfirmed instead of throwing");

        // 4) 击杀第 2 条龙：狂龙 (2,5) -> 发 C117 必须返回 N115 ObjectConfirmed 不报错不断线！
        await MoveToAsync(2, 2);
        await MoveToAsync(2, 3);
        await MoveToAsync(2, 4);
        await MoveToAsync(2, 5);
        var (berserkActor, berserkKillFrames) = await KillCurrentRoomFirstMonsterAsync();
        Check.True(!session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared, "2/3 dragons must not clear dungeon");
        var berserkN2290 = berserkKillFrames.Single(f => f.Class == 0 && f.Opcode == 2290).Body;
        Check.Equal((byte)2, berserkN2290[0xe9]); // 狂龙 DragonState = 2
        var berserkC117 = await SendBossConfirmC117Async(berserkActor);
        Check.True(berserkC117.Any(f => f.Class == 0 && f.Opcode == 115), "Dragon 2 C117 must return N115 ObjectConfirmed");

        // 5) 击杀第 3 条龙：冰龙 (5,3) -> 全通 state=3, subState=1 + N2292 + C117 + C46(无普通N34/N35) + C69 + C70 + C1645(state=5) + C72 + C35
        await MoveToAsync(2, 4);
        await MoveToAsync(2, 3);
        await MoveToAsync(3, 3);
        await MoveToAsync(4, 3);
        await MoveToAsync(5, 3);
        var (iceActor, iceKillFrames) = await KillCurrentRoomFirstMonsterAsync();
        Check.True(session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared, "3rd dragon kill must trigger DungeonCleared");
        var clearN2290 = iceKillFrames.Single(f => f.Class == 0 && f.Opcode == 2290).Body;
        AssertSafeN2290CellsAndNativeIds(clearN2290);
        Check.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(clearN2290.AsSpan(0, 4))); // state=3 (ClearCinematic)
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(clearN2290.AsSpan(4, 4))); // subState=1 (Victory)
        Check.True(iceKillFrames.Any(f => f.Class == 0 && f.Opcode == 2292), "3rd dragon clear must send N2292");
        var clearN2291 = iceKillFrames.Single(f => f.Class == 0 && f.Opcode == 2291).Body;
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(clearN2291.AsSpan(0, 4)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(clearN2291.AsSpan(4, 4)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(clearN2291.AsSpan(8, 4)));

        // C117 在冰龙房 (5,3) 正常确认并生成结算入口收据
        var finalC117 = await SendBossConfirmC117Async(iceActor);
        Check.True(finalC117.Any(f => f.Class == 0 && f.Opcode == 115), "Final dragon C117 at (5,3) must succeed");

        // C46 结算上报：抑制普通 N34/N35，仅推 N37+N36
        var c46Frames = await SendAsync(46, new byte[42], seq++);
        Check.True(c46Frames.Any(f => f.Class == 0 && f.Opcode == 37), "Pre-Bakal C46 must send N37");
        Check.True(c46Frames.Any(f => f.Class == 0 && f.Opcode == 36), "Pre-Bakal C46 must send N36");
        Check.True(c46Frames.All(f => !(f.Class == 0 && f.Opcode is 34 or 35)), "Pre-Bakal C46 must suppress ordinary N34/N35");

        // C69 + C70 补推缓存的 N2292
        await SendAsync(69, [], seq++);
        var c70Frames = await SendAsync(70, [], seq++);
        Check.True(c70Frames.Any(f => f.Class == 1 && f.Opcode == 70), "C70 must reply");
        Check.True(c70Frames.Any(f => f.Class == 0 && f.Opcode == 2292), "C70 must replay cached N2292");
        var c70N2290 = c70Frames.Single(f => f.Class == 0 && f.Opcode == 2290).Body;
        Check.Equal(5u, BinaryPrimitives.ReadUInt32LittleEndian(c70N2290.AsSpan(0, 4))); // state=5 (Reward window 0x229)

        // C1645 幂等无错
        await SendAsync(1645, [1], seq++);

        // C72 退回等待区 (161, 2) + C35：保留 state=5 以便打开 0x229 奖励窗，同时奖励安全入包
        var c72Frames = await SendAsync(72, [1, 2, 1], seq++);
        Check.True(c72Frames.Any(f => f.Class == 1 && f.Opcode == 72), "C72 exit must succeed");
        byte[] c35 = new PacketWriter(7).U16(800).U16(220).U8(5).U16(100).Bytes();
        await SendAsync(35, c35, seq++);
        Check.Equal(88u, LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Template.TemplateId == catalog.PreBakal.ClearRewardBoxItemId).Count);
        Check.Equal(14u, LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Template.TemplateId == 10336285u).Count);
        Check.Equal(33u, LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Template.TemplateId == catalog.PreBakal.ClearRewardMaterialItemId).Count);
        Check.Equal(100u, LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Template.TemplateId == 10327283u).Count);
        Check.True(LocalItemRules.All(store.CurrentAssets).Any(r => r.Location == 0 && r.Template.Kind == LocalItemKind.Equipment), "Pre-Bakal epic equipment reward must enter bag");

        // 6) 开启第二轮：C2064 立即重置棋盘回 state=2，且验证跳过 C117 直发 C46 也能自动补齐入口收据不掉线！
        var round2Start = await SendAsync(2064, [], seq++);
        var r2N2290 = round2Start.Single(f => f.Class == 0 && f.Opcode == 2290).Body;
        AssertSafeN2290CellsAndNativeIds(r2N2290);
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(r2N2290.AsSpan(0, 4)));

        await SendAsync(15, new PacketWriter(4).U32(preBakalId).Bytes(), seq++);
        await SendAsync(16, enter16, seq++);
        await SendAsync(37, new byte[8], seq++);
        await MoveToAsync(1, 3);
        await KillCurrentRoomFirstMonsterAsync();
        await MoveToAsync(2, 3);
        await MoveToAsync(2, 2);
        await MoveToAsync(2, 1);
        await KillCurrentRoomFirstMonsterAsync();
        await MoveToAsync(2, 2);
        await MoveToAsync(2, 3);
        await MoveToAsync(2, 4);
        await MoveToAsync(2, 5);
        await KillCurrentRoomFirstMonsterAsync();
        await MoveToAsync(2, 4);
        await MoveToAsync(2, 3);
        await MoveToAsync(3, 3);
        await MoveToAsync(4, 3);
        await MoveToAsync(5, 3);
        await KillCurrentRoomFirstMonsterAsync();

        // 跳过 C117 直接发 C46（位于冰龙房 (5,3)）
        var directC46Frames = await SendAsync(46, new byte[42], seq++);
        Check.True(directC46Frames.Any(f => f.Class == 0 && f.Opcode == 37), "Direct C46 without C117 at (5,3) must succeed");
        Check.True(directC46Frames.All(f => !(f.Class == 0 && f.Opcode is 34 or 35)), "Direct C46 must suppress ordinary N34/N35");
        var directC1645 = await SendAsync(1645, [1], seq++);
        var rewardN2290 = directC1645.Single(f => f.Class == 0 && f.Opcode == 2290).Body;
        Check.Equal(5u, BinaryPrimitives.ReadUInt32LittleEndian(rewardN2290.AsSpan(0, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(rewardN2290.AsSpan(4, 4)));
    }

    // -------------------------------------------------------------------------
    // Case 14: NPC 攻坚/作战开始依赖 contentState=0 + 全通退图/放弃重置回 0 + 回廊第 2 轮 & C70 N2324
    // -------------------------------------------------------------------------
    private static async Task LegionNpcStartIdleZeroAndFullClearResetAndAbandon()
    {
        var catalog = Client110LegionBakalCatalog.Default;

        // 1) 伊斯大陆(81)、次元回廊(84)、幽暗岛(91) 首次同步必须下发 contentState=0 (IDLE) 与 activeOperSlot=-1
        //    （反汇编 0x55EE771 证实 contentState=6 会隐藏 NPC“攻坚开始/作战开始”按钮，0x11C3320 严格要求 == 0 才发 C2042）
        await using (var ispinsH = await CreateHarnessAsync(81, 146, catalog, strictGates: false,
            innerFallback: (_, _) => ValueTask.FromResult(new RouteResult("Sync"))))
        {
            var sync = await ispinsH.SendAsync(4, new byte[4], seq: 1);
            var n2263 = sync.Single(f => f.Class == 0 && f.Opcode == 2263 && f.Body.Length == 79);
            Check.Equal((sbyte)-1, unchecked((sbyte)n2263.Body[2]));
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n2263.Body.AsSpan(3, 4)));

            // C2042 开启作战 -> contentState=6 (WAIT_OPER_SELECT)；C2043 放弃作战 -> 立即重置回 contentState=0 且龙状态清零
            var started = await ispinsH.SendAsync(2042, BuildC2042((uint)Client110LegionType.Ispins), seq: 2);
            var n2263Start = started.Single(f => f.Class == 0 && f.Opcode == 2263 && f.Body.Length == 79);
            Check.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(n2263Start.Body.AsSpan(3, 4)));

            var abandoned = await ispinsH.SendAsync(2043, BuildC2043(1u), seq: 3);
            var n2263Abandon = abandoned.Single(f => f.Class == 0 && f.Opcode == 2263 && f.Body.Length == 79);
            Check.Equal((sbyte)-1, unchecked((sbyte)n2263Abandon.Body[2]));
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n2263Abandon.Body.AsSpan(3, 4)));
            for (int d = 0; d < 4; d++)
                Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(n2263Abandon.Body.AsSpan(0x13 + d * 8 + 4, 4)));
        }

        await using (var duskyH = await CreateHarnessAsync(91, 178, catalog, strictGates: false,
            innerFallback: (_, _) => ValueTask.FromResult(new RouteResult("Sync"))))
        {
            var sync = await duskyH.SendAsync(120, [], seq: 1);
            var n2468 = sync.Single(f => f.Class == 0 && f.Opcode == 2468 && f.Body.Length == 121);
            Check.Equal((sbyte)-1, unchecked((sbyte)n2468.Body[2]));
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n2468.Body.AsSpan(3, 4)));
        }

        // 2) 伊斯大陆 4 龙全通：前 3 龙打完进入 contentState=6 (WAIT_OPER_SELECT)，全通副本内保持 contentState=5 不干扰翻牌；C72 退回大厅自动重置为 0，并可立即开第 2 轮
        uint currentIspinsDungeon = 0;
        await using (var ispinsLoop = await CreateHarnessAsync(
            81, 146, catalog, strictGates: false,
            innerFallback: async (pkt, ctx) =>
            {
                if (pkt.Opcode == 117 && currentIspinsDungeon != 0)
                {
                    var room = new LocalDungeonRoom(0, 0, currentIspinsDungeon, []);
                    var def = new LocalDungeonDefinition(currentIspinsDungeon, 110, 0, 0, 0, room);
                    var clearedRun = new LocalDungeonState(ctx.Session.Id, 1, 1001, LocalDungeonPhase.Ready, -81, [currentIspinsDungeon], def, 1)
                    {
                        RunId = Guid.NewGuid(),
                        Room = room,
                        DungeonCleared = true,
                        ClearElapsedMilliseconds = 30_000,
                        Client110SpecialLobbyEntry = true
                    };
                    await ctx.Session.SubmitAsync(new SeedStateCommand(clearedRun));
                }
                else if (pkt.Opcode == 72)
                {
                    var idleRun = new LocalDungeonState(ctx.Session.Id, 1, 1001, LocalDungeonPhase.Idle, 0, [], null, 0);
                    await ctx.Session.SubmitAsync(new SeedStateCommand(idleRun));
                }
                return new RouteResult("Simulated");
            }))
        {
            await ispinsLoop.SendAsync(2042, BuildC2042((uint)Client110LegionType.Ispins), seq: 1);
            uint[] dragons = [100002985u, 100002986u, 100002987u, 100002988u];
            for (int p = 0; p < 4; p++)
            {
                currentIspinsDungeon = dragons[p];
                await ispinsLoop.SendAsync(2044, BuildC2044((uint)Client110LegionType.Ispins, p), seq: (ushort)(10 + p * 3));
                var clearFrames = await ispinsLoop.SendAsync(117, [0, 0], seq: (ushort)(11 + p * 3));
                var clearN2263 = clearFrames.Single(f => f.Class == 0 && f.Opcode == 2263 && f.Body.Length == 79);
                uint expectedState = p == 3 ? 5u : 6u;
                Check.Equal(expectedState, BinaryPrimitives.ReadUInt32LittleEndian(clearN2263.Body.AsSpan(3, 4)));
                var exitFrames = await ispinsLoop.SendAsync(72, [1, 2, 1], seq: (ushort)(12 + p * 3));
                if (p == 3)
                {
                    var resetN2263 = exitFrames.Single(f => f.Class == 0 && f.Opcode == 2263 && f.Body.Length == 79);
                    Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(resetN2263.Body.AsSpan(3, 4)));
                    Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(resetN2263.Body.AsSpan(11, 4)));
                    for (int d = 0; d < 4; d++)
                        Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(resetN2263.Body.AsSpan(0x13 + d * 8 + 4, 4)));
                }
            }

            // 立刻开启第 2 轮作战：进入 WAIT_OPER_SELECT(6) 并主动下发 ACK2046(action=1, isLocked=0)
            var round2Start = await ispinsLoop.SendAsync(2042, BuildC2042((uint)Client110LegionType.Ispins), seq: 50);
            var round2N2263 = round2Start.Single(f => f.Class == 0 && f.Opcode == 2263 && f.Body.Length == 79);
            Check.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(round2N2263.Body.AsSpan(3, 4)));
            Check.True(round2Start.Any(f => f.Class == 1 && f.Opcode == 2046 && f.Body.Length == 20 && f.Body[0] == 1 && f.Body[1 + 6] == 0));
        }

        // 3) 次元回廊(84)：首次同步 contentState=0 -> 3 Boss 全通 C72 重置回 0 -> 第 2 轮打第 1 Boss 绝不误判全通且 C70 补推 N2260+N2324
        uint currentCloisterDungeon = 0;
        await using (var cloisterLoop = await CreateHarnessAsync(
            84, 160, catalog, strictGates: false,
            innerFallback: async (pkt, ctx) =>
            {
                if (pkt.Opcode == 117 && currentCloisterDungeon != 0)
                {
                    var room = new LocalDungeonRoom(0, 0, currentCloisterDungeon, []);
                    var def = new LocalDungeonDefinition(currentCloisterDungeon, 110, 0, 0, 0, room);
                    var clearedRun = new LocalDungeonState(ctx.Session.Id, 1, 1001, LocalDungeonPhase.Ready, -84, [currentCloisterDungeon], def, 1)
                    {
                        RunId = Guid.NewGuid(),
                        Room = room,
                        DungeonCleared = true,
                        ClearElapsedMilliseconds = 40_000,
                        Client110SpecialLobbyEntry = true
                    };
                    await ctx.Session.SubmitAsync(new SeedStateCommand(clearedRun));
                }
                else if (pkt.Opcode == 72)
                {
                    var idleRun = new LocalDungeonState(ctx.Session.Id, 1, 1001, LocalDungeonPhase.Idle, 0, [], null, 0);
                    await ctx.Session.SubmitAsync(new SeedStateCommand(idleRun));
                }
                return new RouteResult("Simulated");
            }))
        {
            var sync = await cloisterLoop.SendAsync(4, new byte[4], seq: 1);
            var initN2322 = sync.Single(f => f.Class == 0 && f.Opcode == 2322 && f.Body.Length == 107);
            Check.Equal((sbyte)-1, unchecked((sbyte)initN2322.Body[2]));
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(initN2322.Body.AsSpan(3, 4)));

            await cloisterLoop.SendAsync(2042, BuildC2042((uint)Client110LegionType.DimensionCloister), seq: 2);
            uint[] bosses = [100003180u, 100003185u, 100003190u];
            for (int p = 0; p < 3; p++)
            {
                currentCloisterDungeon = bosses[p];
                await cloisterLoop.SendAsync(2044, BuildC2044((uint)Client110LegionType.DimensionCloister, p), seq: (ushort)(10 + p * 3));
                await cloisterLoop.SendAsync(117, [0, 0], seq: (ushort)(11 + p * 3));
                var exitFrames = await cloisterLoop.SendAsync(72, [1, 2, 1], seq: (ushort)(12 + p * 3));
                if (p == 2)
                {
                    var resetN2322 = exitFrames.Single(f => f.Class == 0 && f.Opcode == 2322 && f.Body.Length == 107);
                    Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(resetN2322.Body.AsSpan(3, 4)));
                }
            }

            // 第 2 轮打第 1 个 Boss：状态推进为 6 (WAIT_OPER_SELECT 准备第 2 关选牌)，且 C70 补推必须含 N2260 + N2324
            await cloisterLoop.SendAsync(2042, BuildC2042((uint)Client110LegionType.DimensionCloister), seq: 30);
            currentCloisterDungeon = bosses[0];
            await cloisterLoop.SendAsync(2044, BuildC2044((uint)Client110LegionType.DimensionCloister, 0), seq: 31);
            var r2Clear = await cloisterLoop.SendAsync(117, [0, 0], seq: 32);
            var r2N2322 = r2Clear.Single(f => f.Class == 0 && f.Opcode == 2322 && f.Body.Length == 107);
            Check.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(r2N2322.Body.AsSpan(3, 4)));

            var c70Frames = await cloisterLoop.SendAsync(70, [], seq: 33);
            Check.True(c70Frames.Any(f => f.Class == 0 && f.Opcode == 2260 && f.Body.Length == 1772), "C70 must replay cached N2260");
            Check.True(c70Frames.Any(f => f.Class == 0 && f.Opcode == 2324 && f.Body.Length == 805), "C70 must replay cached N2324 for Cloister");
        }
    }

    // -------------------------------------------------------------------------
    // Case 15: 军团本 ch81 4 人组队搜队/队长门禁/C2044整队共进/4槽位结算/队友C46+C70+C72护航/各自入包
    // -------------------------------------------------------------------------
    private static async Task LegionFourPlayerPartySearchEnterAndPerMemberReward()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        uint ashcoreId = catalog.Ispins.Dragons[0].DungeonId; // 100002985
        uint splitBreathId = catalog.Ispins.OperationTiers[0].RewardBoxItemId; // 10334652
        uint fusedBreathId = catalog.Ispins.OperationTiers[2].RewardBoxItemId; // 10334653

        var boss = new LocalDungeonMonster(109014132u, 140, Type: 3, BlocksRoom: true);
        var startRoom = new LocalDungeonRoom(1, 0, 100006468u, [boss], 0);
        var ashcoreDef = new LocalDungeonDefinition(ashcoreId, 1, 0, 1, 0, startRoom)
        {
            Rooms = [startRoom],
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

        await using var f = await MultiPlayerLegionFixture.CreateAsync(
            memberCount: 4,
            channelId: 81,
            townId: 146,
            initialArea: 1,
            dungeons: new Dictionary<(int Gate, uint Id), LocalDungeonDefinition> { [(330, ashcoreId)] = ashcoreDef },
            rewardTemplateIds: [splitBreathId, fusedBreathId, catalog.Ispins.TotalRewardItemId]);

        // 1) 全员注册 P2P UDP (C2)，队长 P0 用 SemiRaidType=16 建队
        for (int i = 0; i < 4; i++)
            Check.Equal("LocalPartyPeerRegistered", (await f.SendAsync(i, 2, BuildUdpRegister((ushort)(7101 + i)), (ushort)(1 + i))).Outcome);
        f.ClearAll();

        var createRes = await f.SendAsync(0, 12, BuildC12LegionParty(semiRaidType: 16), seq: 10);
        Check.Equal("LocalPartyCreated", createRes.Outcome);

        // 2) P1 发 110CN 36B C1396（Roles=0, Channel=0）在特殊频道 81 搜队 -> 必须搜到 P0 的队伍
        f.ClearAll();
        byte[] search36 = BuildC1396Short36(requester: f.Characters[1].Id, channel: 0, character: 0);
        var searchRes = await f.SendAsync(1, LocalPartySearchPackets.Opcode, search36, seq: 11);
        Check.Equal("LocalPartySearchQueued", searchRes.Outcome);
        Check.Bytes([1], f.Sent[1].Single(p => p.Class == 1 && p.Opcode == 1396).Body);
        var n9List = f.Sent[1].Single(p => p.Class == 0 && p.Opcode == 9).Body;
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(n9List.AsSpan(0, 2)));

        // 3) P0 依次邀请 P1/P2/P3 组成 4 人队，并全部切入准备房间 Area=2
        for (int i = 1; i < 4; i++)
        {
            byte[] c10 = new PacketWriter(13).U16(f.Characters[i].Id).U8(0).U32(0x11223344u).U16(0).U32(0).Bytes();
            Check.Equal("LocalPartyInvited", (await f.SendAsync(0, 10, c10, (ushort)(20 + i * 2))).Outcome);
            byte[] c11 = new PacketWriter(7).U16(f.Characters[0].Id).U8(0).U32(0).Bytes();
            Check.Equal("LocalPartyJoined", (await f.SendAsync(i, 11, c11, (ushort)(21 + i * 2))).Outcome);
        }
        Check.Equal(4, f.PartyWorld.For(LocalPartyModule.CaptureScope(f.Sessions[0], 81, ready: false)!)!.Members.Length);

        for (int i = 0; i < 4; i++)
        {
            await f.Sessions[i].SubmitAsync(new LocalSpecialLobbyTeleportCommand(146, 2, 562, 234, 0));
            f.ClearAll();
            byte[] c36 = new PacketWriter(Client110EntryPackets.TownChangeRequestBytes)
                .U32(146).U32(2).U16(562).U16(234).U8(0).U32(146).U16(1).U32(0).U8(0).U8(0).Bytes();
            await f.SendAsync(i, 36, c36, (ushort)(30 + i));
            Check.True(f.Sent[i].Any(p => p.Class == 0 && p.Opcode == 2263), $"Member {i} entering Area=2 must refresh N2263");
        }

        // 4) 队长门禁：队员 P1 发 C2042 / C2046 / C2044 全部被拒
        f.ClearAll();
        var nonLeaderStart = await f.SendAsync(1, 2042, BuildC2042((uint)Client110LegionType.Ispins), seq: 40);
        Check.Equal("Client110LegionStartRejected", nonLeaderStart.Outcome);
        var ack2042Rejected = f.Sent[1].Single(p => p.Class == 1 && p.Opcode == 2042);
        Check.Equal(5, ack2042Rejected.Body.Length);
        Check.True(BinaryPrimitives.ReadUInt32LittleEndian(ack2042Rejected.Body.AsSpan(1, 4)) != 0u, "Non-leader C2042 must return non-zero errorCode");

        f.ClearAll();
        var nonLeaderOper = await f.SendAsync(1, 2046, BuildC2046OrC2079(2u, 8), seq: 41);
        Check.Equal("Client110IspinsOperRejected", nonLeaderOper.Outcome);

        f.ClearAll();
        var nonLeaderEnter = await f.SendAsync(1, 2044, BuildC2044((uint)Client110LegionType.Ispins, 0), seq: 42);
        Check.Equal("Client110LegionEnterRejected", nonLeaderEnter.Outcome);

        // 5) 队长 P0 发 C2042 -> 全队 4 人全部收到 N2262 + N2263 (contentState=6) + 主动推送 ACK2046(action=1, isLocked=0) 自动弹出翻牌
        f.ClearAll();
        await f.SendAsync(0, 2042, BuildC2042((uint)Client110LegionType.Ispins), seq: 50);
        short tier3CardId = 0;
        for (int i = 0; i < 4; i++)
        {
            Check.True(f.Sent[i].Any(p => p.Class == 0 && p.Opcode == 2262 && p.Body.Length == 84), $"Member {i} must receive N2262 on C2042");
            var n2263 = f.Sent[i].Single(p => p.Class == 0 && p.Opcode == 2263 && p.Body.Length == 79);
            Check.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(n2263.Body.AsSpan(3, 4)));
            var autoAck2046 = f.Sent[i].Single(p => p.Class == 1 && p.Opcode == 2046 && p.Body.Length == 20);
            Check.Equal((byte)1, autoAck2046.Body[0]);
            Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(autoAck2046.Body.AsSpan(1, 4)));
            Check.Equal((byte)0, autoAck2046.Body[1 + 6]);
            if (i == 0)
                tier3CardId = BinaryPrimitives.ReadInt16LittleEndian(n2263.Body.AsSpan(0x33 + 16, 2));
        }

        // 6) 队长 P0 发 C2046 选 3 阶卡 -> 全队 4 人收到 ACK2046(action=2, isLocked=1) + N2264 + N2263(contentState=2)
        f.ClearAll();
        await f.SendAsync(0, 2046, BuildC2046OrC2079(2u, tier3CardId), seq: 51);
        for (int i = 0; i < 4; i++)
        {
            var ack2046 = f.Sent[i].Single(p => p.Class == 1 && p.Opcode == 2046 && p.Body.Length == 20);
            Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(ack2046.Body.AsSpan(1, 4)));
            Check.Equal(tier3CardId, BinaryPrimitives.ReadInt16LittleEndian(ack2046.Body.AsSpan(1 + 4, 2)));
            Check.Equal((byte)1, ack2046.Body[1 + 6]);
            var n2264 = f.Sent[i].Single(p => p.Class == 0 && p.Opcode == 2264 && p.Body.Length == 3);
            Check.Equal(tier3CardId, BinaryPrimitives.ReadInt16LittleEndian(n2264.Body.AsSpan(0, 2)));
            var n2263 = f.Sent[i].Single(p => p.Class == 0 && p.Opcode == 2263 && p.Body.Length == 79);
            Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(n2263.Body.AsSpan(3, 4)));
        }

        // 7) 队长 P0 发 C2044 进阿什库尔 -> 全队 4 人均收到 N26(Host=0)+N27+N28+N29 且全部进入 Loading
        f.ClearAll();
        await f.SendAsync(0, 2044, BuildC2044((uint)Client110LegionType.Ispins, 0), seq: 52);
        for (int i = 0; i < 4; i++)
        {
            var n26 = f.Sent[i].Single(p => p.Class == 0 && p.Opcode == 26);
            Check.Equal((byte)0, n26.Body[0]); // Host = leader slot 0
            Check.True(f.Sent[i].Any(p => p.Class == 0 && p.Opcode == 27), $"Member {i} must receive N27");
            Check.True(f.Sent[i].Any(p => p.Class == 0 && p.Opcode == 28), $"Member {i} must receive N28");
            Check.True(f.Sent[i].Any(p => p.Class == 0 && p.Opcode == 29), $"Member {i} must receive N29");
            var run = f.Sessions[i].Snapshot.Get<LocalDungeonState>()!;
            Check.Equal(LocalDungeonPhase.Loading, run.Phase);
            Check.Equal(ashcoreId, run.Definition!.Id);
        }

        // 8) 4 人 C37 加载 -> 队长 P0 击杀 Boss (C39) -> 全队 4 人收到 4 槽位 N2260(noReward=[0,0,0,0]) + N2261
        for (int i = 0; i < 4; i++)
        {
            await f.SendAsync(i, 37, new byte[8], (ushort)(60 + i));
            Check.Equal(LocalDungeonPhase.Ready, f.Sessions[i].Snapshot.Get<LocalDungeonState>()!.Phase);
        }

        f.ClearAll();
        ushort bossActor = LocalDungeonNavigation.SceneActorBase(f.Sessions[0].Snapshot.Get<LocalDungeonState>()!);
        byte[] killBoss = new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes)
            .U32(bossActor).U16(f.Characters[0].Id)
            .U64(0).U32(0).U64(0).U32(0).U8(0).Raw(new byte[39])
            .Bytes();
        await f.SendAsync(0, 39, killBoss, seq: 70);
        for (int i = 0; i < 4; i++)
        {
            var n2260 = f.Sent[i].Single(p => p.Class == 0 && p.Opcode == 2260 && p.Body.Length == 1772);
            Check.Bytes([0, 0, 0, 0], n2260.Body.AsSpan(1768, 4).ToArray()); // all 4 party slots rewarded!
            Check.True(f.Sent[i].Any(p => p.Class == 0 && p.Opcode == 2261 && p.Body.Length == 1605), $"Member {i} must receive N2261");
        }

        // 9) 未单独上报 C39 的队友 P1 因已镜像 Boss 死亡并获得 DungeonCleared=true，依次发 C46 / C69 / C70 / C72(option=0) 均走真实结算不断线，且 C70 幂等补推缓存 4 槽位 N2260
        f.ClearAll();
        byte[] c46 = new byte[49];
        c46[3] = 1;
        c46[10] = 88;
        var p1C46 = await f.SendAsync(1, 46, c46, seq: 80);
        Check.True(p1C46.Outcome is "LocalDungeonSettlementCompleted" or "Client110LegionPartyFollowerPlayResultSynced",
            $"Unexpected follower C46 outcome: {p1C46.Outcome}");
        var p1C69 = await f.SendAsync(1, 69, [], seq: 81);
        Check.True(p1C69.Outcome is "LocalDungeonSettlementScroll" or "LocalDungeonSettlementScrollCompleted" or "Client110LegionPartyFollowerScrollSynced",
            $"Unexpected follower C69 outcome: {p1C69.Outcome}");
        f.ClearAll();
        var p1C70 = await f.SendAsync(1, 70, [], seq: 82);
        Check.True(p1C70.Outcome is "LocalDungeonSettlementLayout" or "LocalDungeonSettlementCardLayout" or "LocalDungeonSettlementLayoutCompleted" or "Client110LegionPartyFollowerLayoutSynced",
            $"Unexpected follower C70 outcome: {p1C70.Outcome}");
        Check.True(f.Sent[1].Any(p => p.Class == 0 && p.Opcode == 2260 && p.Body.Length == 1772), "Follower C70 must replay cached 4-slot N2260");

        // 10) 队长走标准 C117+C46+C72 退图，队友 P1 走 C72 [1,0,1]，P2/P3 走 C72 [1,2,1]；全员 C35 后各自独立背包均收到 48 分裂龙息 + 12 融合龙息！
        byte[] c117 = new byte[Client110DungeonPackets.BossConfirmationRequestBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(c117.AsSpan(0, 2), f.Characters[0].Id);
        BinaryPrimitives.WriteUInt16LittleEndian(c117.AsSpan(2, 2), bossActor);
        await f.SendAsync(0, 117, c117, seq: 90);
        await f.SendAsync(0, 46, c46, seq: 91);
        await f.SendAsync(0, 72, [1, 2, 1], seq: 92);
        await f.SendAsync(1, 72, [1, 0, 1], seq: 93);
        await f.SendAsync(2, 72, [1, 2, 1], seq: 94);
        await f.SendAsync(3, 72, [1, 2, 1], seq: 95);

        byte[] c35 = new PacketWriter(7).U16(562).U16(234).U8(5).U16(100).Bytes();
        for (int i = 0; i < 4; i++)
        {
            f.ClearAll();
            await f.SendAsync(i, 35, c35, (ushort)(100 + i));
            var assets = f.Store.AssetsFor(f.Characters[i].Id);
            var splitRow = LocalItemRules.All(assets).Single(r => r.Location == 0 && r.Template.TemplateId == splitBreathId);
            var fusedRow = LocalItemRules.All(assets).Single(r => r.Location == 0 && r.Template.TemplateId == fusedBreathId);
            Check.Equal(48u, splitRow.Count);
            Check.Equal(12u, fusedRow.Count);
        }
    }

    // -------------------------------------------------------------------------
    // Case 16: 机械崛起：开战 (ch83) 多人组队 C1396 搜队 + C2064 广播 + 队长 C16(100003219) 共进 + C45 广播 + 全员 N2292 入包
    // -------------------------------------------------------------------------
    private static async Task PreBakalMultiPlayerPartyEntryMazeAndReward()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        uint preBakalId = catalog.PreBakal.DungeonId; // 100003219

        // 精简连通 3 龙开战迷宫图：Start(0,3)->(1,3)->(2,3)->(2,2)->(2,1)[Evil], (2,3)->(3,3)->(4,3)->(5,3)[Ice], (2,3)->(2,4)->(2,5)[Berserk]
        var rooms = new List<LocalDungeonRoom>
        {
            new(0, 3, 100007870u, [], 15),
            new(1, 3, 100007871u, [], 15),
            new(2, 3, 100007872u, [], 15),
            new(2, 2, 100007873u, [], 15),
            new(2, 1, 100007900u, [new LocalDungeonMonster(109014950u, 140, Type: 3, BlocksRoom: true)], 15),
            new(3, 3, 100007874u, [], 15),
            new(4, 3, 100007875u, [], 15),
            new(5, 3, 100007882u, [new LocalDungeonMonster(109015353u, 140, Type: 3, BlocksRoom: true)], 15),
            new(2, 4, 100007876u, [], 15),
            new(2, 5, 100007891u, [new LocalDungeonMonster(109015103u, 140, Type: 3, BlocksRoom: true)], 15),
            new(6, 6, 100007904u, [], 15)
        };
        var preBakalDef = new LocalDungeonDefinition(preBakalId, 1, 0, 6, 6, rooms[0])
        {
            Rooms = [.. rooms],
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

        await using var f = await MultiPlayerLegionFixture.CreateAsync(
            memberCount: 2,
            channelId: 83,
            townId: 161,
            initialArea: 2,
            dungeons: new Dictionary<(int Gate, uint Id), LocalDungeonDefinition> { [(339, preBakalId)] = preBakalDef },
            rewardTemplateIds: [catalog.PreBakal.ClearRewardBoxItemId, catalog.PreBakal.ClearRewardMaterialItemId]);

        for (int i = 0; i < 2; i++)
            Check.Equal("LocalPartyPeerRegistered", (await f.SendAsync(i, 2, BuildUdpRegister((ushort)(7201 + i)), (ushort)(1 + i))).Outcome);

        Check.Equal("LocalPartyCreated", (await f.SendAsync(0, 12, BuildC12LegionParty(semiRaidType: 17), seq: 10)).Outcome);

        // P1 通过 36B C1396 搜索开战队伍
        f.ClearAll();
        var searchRes = await f.SendAsync(1, LocalPartySearchPackets.Opcode, BuildC1396Short36(f.Characters[1].Id, 83, f.Characters[1].Id), seq: 11);
        Check.Equal("LocalPartySearchQueued", searchRes.Outcome);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(f.Sent[1].Single(p => p.Class == 0 && p.Opcode == 9).Body.AsSpan(0, 2)));

        // P1 入队组成 2 人开战队
        byte[] c10 = new PacketWriter(13).U16(f.Characters[1].Id).U8(0).U32(0x11223344u).U16(0).U32(0).Bytes();
        Check.Equal("LocalPartyInvited", (await f.SendAsync(0, 10, c10, seq: 12)).Outcome);
        byte[] c11 = new PacketWriter(7).U16(f.Characters[0].Id).U8(0).U32(0).Bytes();
        Check.Equal("LocalPartyJoined", (await f.SendAsync(1, 11, c11, seq: 13)).Outcome);

        // 队员 P1 发 C2064 / C15 / C16 均被拒
        f.ClearAll();
        Check.Equal("Client110PreBakalStartRejected", (await f.SendAsync(1, 2064, [], seq: 20)).Outcome);
        Check.Equal(23, f.Sent[1].Single(p => p.Class == 1 && p.Opcode == 2064).Body.Length);
        Check.Equal("Client110PreBakalPartyEntryLeaderOnly", (await f.SendAsync(1, 15, new PacketWriter(4).U32(preBakalId).Bytes(), seq: 21)).Outcome);

        // 队长 P0 发 C2064 -> 2 人均收到 N2290 + N2291 + N537 + N1434
        f.ClearAll();
        Check.Equal("Client110PreBakalStarted", (await f.SendAsync(0, 2064, [], seq: 22)).Outcome);
        for (int i = 0; i < 2; i++)
        {
            Check.True(f.Sent[i].Any(p => p.Class == 0 && p.Opcode == 2290 && p.Body.Length == 256), $"Member {i} must receive N2290");
            Check.True(f.Sent[i].Any(p => p.Class == 0 && p.Opcode == 2291 && p.Body.Length == 12), $"Member {i} must receive N2291");
            Check.True(f.Sent[i].Any(p => p.Class == 0 && p.Opcode == 537), $"Member {i} must receive N537");
            Check.True(f.Sent[i].Any(p => p.Class == 0 && p.Opcode == 1434), $"Member {i} must receive N1434");
        }

        // 队长 P0 走门 C15 + C16 (100003219) -> 绕过 100 级 LocalPartySharedAdmissionUnavailable，双方均收 N26(Host=0)+N28+N29 且进图
        f.ClearAll();
        var c15Res = await f.SendAsync(0, 15, new PacketWriter(4).U32(preBakalId).Bytes(), seq: 23);
        Check.True(f.Sent[0].Any(p => p.Class == 1 && p.Opcode == 15 && p.Body[0] == 1), $"Pre-Bakal C15 must succeed, got {c15Res.Outcome}");
        f.ClearAll();
        byte[] enter16 = new PacketWriter(25).U32(preBakalId).U8(0).U16(0).U8(0).U8(0).U16(0).U32(0).U8(0).U32(0).U8(0).U32(0).Bytes();
        await f.SendAsync(0, 16, enter16, seq: 24);
        for (int i = 0; i < 2; i++)
        {
            var n26 = f.Sent[i].Single(p => p.Class == 0 && p.Opcode == 26);
            Check.Equal((byte)0, n26.Body[0]);
            Check.True(f.Sent[i].Any(p => p.Class == 0 && p.Opcode == 28), $"Member {i} must receive N28 for Pre-Bakal");
            Check.True(f.Sent[i].Any(p => p.Class == 0 && p.Opcode == 29), $"Member {i} must receive N29 for Pre-Bakal");
            Check.Equal(preBakalId, f.Sessions[i].Snapshot.Get<LocalDungeonState>()!.Definition!.Id);
        }

        for (int i = 0; i < 2; i++)
            await f.SendAsync(i, 37, new byte[8], (ushort)(30 + i));

        ushort seq = 40;
        async Task MoveLeaderToAsync(byte x, byte y, bool verifyBroadcast = false)
        {
            f.ClearAll();
            byte[] move118 = new byte[118];
            move118[0] = x;
            move118[1] = y;
            await f.SendAsync(0, 45, move118, seq++);
            if (verifyBroadcast)
            {
                Check.True(f.Sent[0].Any(p => p.Class == 0 && p.Opcode == 2290), "Leader C45 must send N2290");
                Check.True(f.Sent[1].Any(p => p.Class == 0 && p.Opcode == 2290), "Leader C45 must broadcast N2290 to teammate");
            }
            await f.SendAsync(0, 37, new byte[8], seq++);
            var leaderRun = f.Sessions[0].Snapshot.Get<LocalDungeonState>()!;
            ushort actorBase = LocalDungeonNavigation.SceneActorBase(leaderRun);
            var brute = leaderRun.Room!.Monsters.Select((m, i) => (Monster: m, Actor: checked((ushort)(actorBase + i))))
                .FirstOrDefault(m => m.Monster.NativeSpawnIndex == 10000u && !leaderRun.DeadActors.Contains(m.Actor));
            if (brute.Monster is not null)
            {
                var peerRun = f.Sessions[1].Snapshot.Get<LocalDungeonState>()!;
                Check.Equal(brute.Monster.Code, peerRun.Room!.Monsters.Single(m => m.NativeSpawnIndex == 10000u).Code);
                Check.Equal(actorBase, LocalDungeonNavigation.SceneActorBase(peerRun));
                Check.True(f.Sent[1].Any(p => p.Class == 0 && p.Opcode == 29), "The follower receives the generated brute room");
                await KillLeaderRoomBossAsync();
                Check.True(f.Sessions[0].Snapshot.Get<LocalDungeonState>()!.DeadActors.Contains(brute.Actor));
                Check.True(f.Sessions[1].Snapshot.Get<LocalDungeonState>()!.DeadActors.Contains(brute.Actor));
            }
        }

        async Task KillLeaderRoomBossAsync()
        {
            ushort actor = LocalDungeonNavigation.SceneActorBase(f.Sessions[0].Snapshot.Get<LocalDungeonState>()!);
            byte[] kill = new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes)
                .U32(actor).U16(f.Characters[0].Id)
                .U64(0).U32(0).U64(0).U32(0).U8(0).Raw(new byte[39])
                .Bytes();
            await f.SendAsync(0, 39, kill, seq++);
        }

        // 游荡6步，使冰龙域兵团在后续(4,3)与队伍相遇，验证双端实体及死亡同步。
        for (int i = 0; i < 3; i++)
        {
            await MoveLeaderToAsync(1, 3);
            await MoveLeaderToAsync(0, 3);
        }
        // C45 移动验证广播并依次击杀三龙
        await MoveLeaderToAsync(1, 3, verifyBroadcast: true);
        await MoveLeaderToAsync(2, 3);
        await MoveLeaderToAsync(2, 2);
        await MoveLeaderToAsync(2, 1);
        await KillLeaderRoomBossAsync();
        await MoveLeaderToAsync(2, 2);
        await MoveLeaderToAsync(2, 3);
        await MoveLeaderToAsync(3, 3);
        await MoveLeaderToAsync(4, 3);
        await MoveLeaderToAsync(5, 3);
        await KillLeaderRoomBossAsync();
        await MoveLeaderToAsync(4, 3);
        await MoveLeaderToAsync(3, 3);
        await MoveLeaderToAsync(2, 3);
        await MoveLeaderToAsync(2, 4);
        await MoveLeaderToAsync(2, 5);

        f.ClearAll();
        await KillLeaderRoomBossAsync();
        Check.True(f.Sessions[0].Snapshot.Get<LocalDungeonState>()!.DungeonCleared, "3rd dragon kill must clear Pre-Bakal");
        for (int i = 0; i < 2; i++)
        {
            var n2292 = f.Sent[i].Single(p => p.Class == 0 && p.Opcode == 2292);
            Check.Equal((byte)2, n2292.Body[4]); // 2 party members rewarded in N2292!
        }

        // 双方 C72 退图 + C35 -> 各自独立收到 88 爆龙王印章 + 33 龙之业火
        byte[] c35 = new PacketWriter(7).U16(800).U16(220).U8(5).U16(100).Bytes();
        for (int i = 0; i < 2; i++)
        {
            await f.SendAsync(i, 72, [1, 2, 1], seq++);
            await f.SendAsync(i, 35, c35, seq++);
            var assets = f.Store.AssetsFor(f.Characters[i].Id);
            Check.Equal(88u, LocalItemRules.All(assets).Single(r => r.Location == 0 && r.Template.TemplateId == catalog.PreBakal.ClearRewardBoxItemId).Count);
            Check.Equal(33u, LocalItemRules.All(assets).Single(r => r.Location == 0 && r.Template.TemplateId == catalog.PreBakal.ClearRewardMaterialItemId).Count);
        }
    }

    // -------------------------------------------------------------------------
    // Case 17: 军团本准备房间 (Area>=2) 踢人 C14 与退队 C13 自动回传大厅 Area=1 并互发 N6 清残影
    // -------------------------------------------------------------------------
    private static async Task LegionWaitingAreaKickAndLeaveEvictsToLobbyAndClearsGhosts()
    {
        await using var f = await MultiPlayerLegionFixture.CreateAsync(
            memberCount: 3,
            channelId: 81,
            townId: 146,
            initialArea: 2,
            dungeons: new Dictionary<(int Gate, uint Id), LocalDungeonDefinition>(),
            rewardTemplateIds: []);

        for (int i = 0; i < 3; i++)
            Check.Equal("LocalPartyPeerRegistered", (await f.SendAsync(i, 2, BuildUdpRegister((ushort)(7301 + i)), (ushort)(1 + i))).Outcome);

        Check.Equal("LocalPartyCreated", (await f.SendAsync(0, 12, BuildC12LegionParty(semiRaidType: 16), seq: 10)).Outcome);
        for (int i = 1; i < 3; i++)
        {
            byte[] c10 = new PacketWriter(13).U16(f.Characters[i].Id).U8(0).U32(0x11223344u).U16(0).U32(0).Bytes();
            Check.Equal("LocalPartyInvited", (await f.SendAsync(0, 10, c10, (ushort)(20 + i * 2))).Outcome);
            byte[] c11 = new PacketWriter(7).U16(f.Characters[0].Id).U8(0).U32(0).Bytes();
            Check.Equal("LocalPartyJoined", (await f.SendAsync(i, 11, c11, (ushort)(21 + i * 2))).Outcome);
        }

        // 1) 队长 P0 通过 C14 踢出 slot=1 (P1) -> P1 自动回传 Area=1 并收 N23+N12+N6(P0/P2)，P0/P2 收 N6(P1)
        f.ClearAll();
        Check.Equal("LocalPartyKicked", (await f.SendAsync(0, 14, [1], seq: 30)).Outcome);
        Check.Equal((ushort)1, f.Sessions[1].Snapshot.Get<LocalChannelState>()!.Position!.Area);
        Check.Equal((ushort)2, f.Sessions[0].Snapshot.Get<LocalChannelState>()!.Position!.Area);
        Check.Equal((ushort)2, f.Sessions[2].Snapshot.Get<LocalChannelState>()!.Position!.Area);

        var p1N23 = f.Sent[1].Single(p => p.Class == 0 && p.Opcode == LocalEntryPackets.AreaOpcode);
        Check.Equal(16, p1N23.Body.Length);
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(p1N23.Body.AsSpan(6, 4))); // Area = 1 (Lobby)
        Check.True(f.Sent[1].Any(p => p.Class == 0 && p.Opcode == LocalEntryPackets.TownOpcode), "Evicted P1 must receive N12");
        Check.True(f.Sent[1].Any(p => p.Class == 0 && p.Opcode == 6 && BinaryPrimitives.ReadUInt16LittleEndian(p.Body) == f.Characters[0].Id),
            "Evicted P1 must remove P0 ghost via N6");
        Check.True(f.Sent[1].Any(p => p.Class == 0 && p.Opcode == 6 && BinaryPrimitives.ReadUInt16LittleEndian(p.Body) == f.Characters[2].Id),
            "Evicted P1 must remove P2 ghost via N6");
        Check.True(f.Sent[0].Any(p => p.Class == 0 && p.Opcode == 6 && BinaryPrimitives.ReadUInt16LittleEndian(p.Body) == f.Characters[1].Id),
            "Remaining P0 must remove kicked P1 ghost via N6");
        Check.True(f.Sent[2].Any(p => p.Class == 0 && p.Opcode == 6 && BinaryPrimitives.ReadUInt16LittleEndian(p.Body) == f.Characters[1].Id),
            "Remaining P2 must remove kicked P1 ghost via N6");

        // 2) P2 主动退队 C13 -> P2 自动回传 Area=1，P0 收到 N6(P2) 且仍留在 Area=2
        f.ClearAll();
        Check.Equal("LocalPartyLeft", (await f.SendAsync(2, 13, new byte[4], seq: 31)).Outcome);
        Check.Equal((ushort)1, f.Sessions[2].Snapshot.Get<LocalChannelState>()!.Position!.Area);
        Check.Equal((ushort)2, f.Sessions[0].Snapshot.Get<LocalChannelState>()!.Position!.Area);
        Check.True(f.Sent[2].Any(p => p.Class == 0 && p.Opcode == LocalEntryPackets.AreaOpcode && p.Body.Length == 16 && BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(6, 4)) == 1u),
            "Leaving P2 must be teleported back to lobby Area=1");
        Check.True(f.Sent[0].Any(p => p.Class == 0 && p.Opcode == 6 && BinaryPrimitives.ReadUInt16LittleEndian(p.Body) == f.Characters[2].Id),
            "Remaining P0 must remove left P2 ghost via N6");

        // 3) 最后 P0 自己退队解散 -> P0 也自动回传 Area=1
        f.ClearAll();
        Check.Equal("LocalPartyLeft", (await f.SendAsync(0, 13, new byte[4], seq: 32)).Outcome);
        Check.Equal((ushort)1, f.Sessions[0].Snapshot.Get<LocalChannelState>()!.Position!.Area);
        Check.True(f.Sent[0].Any(p => p.Class == 0 && p.Opcode == LocalEntryPackets.AreaOpcode && p.Body.Length == 16 && BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(6, 4)) == 1u),
            "Disbanded P0 must be teleported back to lobby Area=1");
    }

    private static byte[] BuildUdpRegister(ushort port)
        => new PacketWriter()
            .U8(0).Raw([127, 0, 0, 1]).Raw([127, 0, 0, 1])
            .U8((byte)(port >> 8)).U8((byte)port)
            .U32(1500)
            .Block("mac-110cn"u8)
            .Bytes();

    private static byte[] BuildC12LegionParty(byte semiRaidType)
        => new PacketWriter(30)
            .U8(0).U8(1)
            .U8(4).U32(0).U8(5)
            .U16(0).U8(0)
            .U8(semiRaidType).U16(0)
            .Raw(new byte[8])
            .U32(0xFFFFFFFFu)
            .Bytes();

    private static byte[] BuildC1396Short36(ushort requester, ushort channel, ushort character)
        => new PacketWriter(Client110PartyPackets.SearchRequestShortBytes)
            .U16(requester)
            .U8(1)       // kind=1
            .U32(0).U32(0).I32(-1)
            .I32(-1).I32(-1).I32(-1).U32(0)
            .U16(channel)
            .U16(character)
            .U8(0)
            .Bytes();

    private sealed class MultiPlayerLegionFixture : IAsyncDisposable
    {
        public InMemoryRewardMailStore Store { get; }
        public MutableRewardTemplates Templates { get; }
        public LocalPartyWorld PartyWorld { get; }
        public LocalPartyModule PartyModule { get; }
        public Dictionary<ushort, IFrameHandler> RouteMap { get; }
        public List<GameSession> Sessions { get; } = [];
        public List<LocalCharacter> Characters { get; } = [];
        public List<RouteContext> Contexts { get; } = [];
        public List<WirePacket>[] Sent { get; }

        public static async Task<MultiPlayerLegionFixture> CreateAsync(
            int memberCount,
            int channelId,
            ushort townId,
            ushort initialArea,
            Dictionary<(int Gate, uint Id), LocalDungeonDefinition> dungeons,
            IEnumerable<uint> rewardTemplateIds,
            Func<int, bool>? rejectEntry = null,
            int preBakalStartCountdownMs = 0,
            Func<int, IReadOnlyList<byte[]>, bool>? permitBatch = null,
            Action<int>? onEntryCommit = null,
            Action<int, string>? onRouteResult = null)
        {
            var catalog = Client110LegionBakalCatalog.Default;
            var towns = new GateFreeSpecialTownRoutes();
            var dungeonCatalog = new MapDungeonCatalog(dungeons);
            var quests = new EmptyQuestCatalog();

            var sharedStore = new InMemoryRewardMailStore();
            var templates = new MutableRewardTemplates();
            foreach (uint id in rewardTemplateIds.Distinct())
                templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));

            var partyWorld = new LocalPartyWorld();
            var entryModule = new LocalEntryModule(sharedStore, [], () => 28019, null);
            var dungeonRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
            var legionRoutes = Client110LegionPreBakalModule.Routes(
                dungeonRoutes, catalog, strictGates: false, rewardGranter: null,
                itemTemplates: templates, parties: partyWorld, preBakalStartCountdownMs: preBakalStartCountdownMs,
                partyDungeons: new LocalPartyDungeonCoordinator(partyWorld, sharedStore, sharedStore, sharedStore, towns, dungeonCatalog));
            var routeMap = legionRoutes
                .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
                .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);
            var partyModule = new LocalPartyModule(partyWorld);

            var f2 = new MultiPlayerLegionFixture(memberCount, partyModule, routeMap, sharedStore, templates, partyWorld);
            try
            {
                for (int i = 0; i < memberCount; i++)
                {
                    ICommandExecutor chain = new LocalEntryExecutor(sharedStore, new LocalEntryTests.SyntheticTemplates(), towns, quests);
                    chain = new LocalAssetsExecutor(sharedStore, chain, templates);
                    chain = new LocalCommerceExecutor(sharedStore, new DummyCommerceCatalog(), templates, chain);
                    chain = new LocalMailboxPresentationExecutor(chain);
                    chain = new LocalDungeonExecutor(sharedStore, towns, dungeonCatalog, chain, sharedStore, quests, clientDelegatedCombat: true);
                    chain = new LocalDungeonCombatExecutor(sharedStore, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
                    chain = new LocalRevivalExecutor(sharedStore, chain);
                    chain = new LocalDungeonSettlementExecutor(sharedStore, sharedStore, chain);
                    chain = new LocalPartyAdmissionExecutor(sharedStore, partyWorld, chain);
                    chain = new PartyAuthorityChainExecutor(sharedStore, chain);
                    chain = new SeedChainExecutor(chain);

                    if (rejectEntry is not null || onEntryCommit is not null)
                    {
                        int memberIndex = i;
                        chain = new LegionEntryGateExecutor(chain, () => rejectEntry?.Invoke(memberIndex) == true,
                            onEntryCommit is null ? null : () => onEntryCommit(memberIndex));
                    }

                    var session = new GameSession(64, chain);
                    ushort charId = checked((ushort)(2001 + i));
                    string accountName = $"cloud:{1001 + i}";
                    var character = MakeTestCharacter(level: 110, town: 38, area: 1, id: charId, name: $"Mate{i}");
                    var initAssets = new LocalAssetsSnapshot(session.Id, 1, character.Id, character.Revision, []) { Gold = 50_000, Coin = 5 };
                    var initAccount = new LocalAccountSnapshot(accountName, session.Id, 1, LocalEntryPhase.Selected, [character], character);
                    var initChannel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(townId, initialArea, 562, 234, 0))
                    {
                        SpecialChannelId = checked((ushort)channelId),
                        PendingPlacement = false
                    };
                    sharedStore.Seed(initAccount, initAssets);
                    await session.SubmitAsync(new SeedStateCommand(initAccount, initAssets, initChannel));
                    f2.Sessions.Add(session);
                    f2.Characters.Add(character);
                }

                for (int i = 0; i < memberCount; i++)
                {
                    int idx = i;
                    f2.Contexts.Add(new RouteContext(
                        f2.Sessions[idx],
                        (raw, _) =>
                        {
                            f2.Sent[idx].Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                            return ValueTask.CompletedTask;
                        },
                        (outcome, _) => { onRouteResult?.Invoke(idx, outcome); return ValueTask.CompletedTask; })
                    {
                        ChannelId = channelId,
                        Client110Bridge = true,
                        NativePartyNotices = true,
                        NativeChannelInformation = true,
                        NativePeerKey = checked((uint)(5001 + idx)),
                        OnlinePeers = () => f2.Contexts,
                        FindOnlinePeer = id => f2.Contexts.FirstOrDefault(c => c.Session.Id == id),
                        TrySendBatch = (frames, guard) =>
                        {
                            if (frames.Count > 32) throw new ArgumentOutOfRangeException(nameof(frames));
                            if (!guard() || permitBatch?.Invoke(idx, frames) == false) return false;
                            foreach (var raw in frames)
                                f2.Sent[idx].Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                            return true;
                        }
                    });
                }

                return f2;
            }
            catch
            {
                await f2.DisposeAsync();
                throw;
            }
        }

        private MultiPlayerLegionFixture(
            int memberCount,
            LocalPartyModule partyModule,
            Dictionary<ushort, IFrameHandler> routeMap,
            InMemoryRewardMailStore store,
            MutableRewardTemplates templates,
            LocalPartyWorld partyWorld)
        {
            Store = store;
            Templates = templates;
            PartyWorld = partyWorld;
            PartyModule = partyModule;
            RouteMap = routeMap;
            Sent = Enumerable.Range(0, memberCount).Select(_ => new List<WirePacket>()).ToArray();
        }

        public async Task<RouteResult> SendAsync(int playerIndex, ushort opcode, byte[] body, ushort seq, CancellationToken token = default)
        {
            var pkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, body);
            RouteMap.TryGetValue(opcode, out var inner);
            return await PartyModule.HandleAsync(pkt, inner, Contexts[playerIndex], token);
        }

        public void ClearAll()
        {
            foreach (var list in Sent)
                list.Clear();
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var s in Sessions)
                await s.DisposeAsync();
            await PartyWorld.DisposeAsync();
        }
    }

    private sealed class PartyAuthorityChainExecutor(ILocalEntryStore store, ICommandExecutor inner) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command switch
            {
                LocalPartyAuthorityCommand party => LocalPartyAuthority.ExecuteAsync(store, party, context, token),
                LocalPartyPeerRegisterCommand peer => LocalPartyPeerRegistration.ExecuteAsync(store, peer, context, token),
                _ => inner.ExecuteAsync(command, context, token)
            };
    }

    private sealed class GateFreeSpecialTownRoutes : ILocalTownRoutes
    {
        public bool IsRoom(ushort town, ushort area) => town == 38 && area == 1;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => true;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => true;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => new(38, 0, 562, 234, 0);
        public LocalTownPoint? ChannelEntry(ushort town, LocalCharacter character) => new(town, 0, 562, 234, 0);
        public int? DungeonGate(ushort town, ushort area) => null; // Simulates native 110CN legion towns omitting [dungeon gate]
    }

    private sealed class MapDungeonCatalog(Dictionary<(int Gate, uint Id), LocalDungeonDefinition> map) : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate, byte level)
            => map.Where(kv => kv.Key.Gate == gate).Select(kv => kv.Key.Id).Order().ToImmutableArray();
        public LocalDungeonDefinition? Get(int gate, uint id, byte level)
            => map.GetValueOrDefault((gate, id));
    }

    private sealed class EmptyQuestCatalog : ILocalQuestCatalog
    {
        public ImmutableArray<LocalQuestDefinition> All => [];
        public LocalQuestDefinition? Get(ushort id) => null;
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

    private sealed class SeedChainExecutor(ICommandExecutor inner) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is SeedStateCommand seed
                ? ValueTask.FromResult(new CommandEffect("Seed", new SeedStateOutcome(seed.States.ToImmutableArray())))
                : inner.ExecuteAsync(command, context, token);
    }

    private sealed class MutableRewardTemplates : ILocalItemTemplates
    {
        private readonly Dictionary<uint, LocalItemTemplate> _items = [];
        public void Add(LocalItemTemplate template) => _items[template.TemplateId] = template;
        public LocalItemTemplate? Get(uint template) => _items.GetValueOrDefault(template);
    }

    private sealed class DummyCommerceCatalog : ILocalCommerceCatalog
    {
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template) => throw new InvalidDataException("Unused");
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity) => throw new InvalidDataException("Unused");
        public uint SalePrice(uint template) => 0;
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null) => ImmutableDictionary<uint, uint>.Empty;
        public void RequireNpc(LocalCharacter character, uint npc) => throw new InvalidDataException("Unused");
    }

    private sealed class InMemoryRewardMailStore : ILocalEntryStore, ILocalAssetsStore, ILocalPartyDungeonStore
    {
        private readonly Dictionary<Guid, LocalAccountSnapshot> _accountsByOwner = [];
        private readonly Dictionary<ushort, LocalAssetsSnapshot> _assetsByChar = [];
        public LocalAccountSnapshot Account { get; private set; } = null!;
        public LocalAssetsSnapshot CurrentAssets => _assetsByChar[Account.Selected!.Id];
        public LocalAssetsSnapshot AssetsFor(ushort characterId) => _assetsByChar[characterId];

        public ValueTask<IPreparedLocalPartyDungeonWrite> PreparePartyEndgameEntryAsync(Client110PartyEndgameAdmission admission,
            ImmutableArray<LocalPartyDungeonMemberCommit> members, CancellationToken token)
        {
            admission.Validate(members);
            return PreparePartyDungeonAsync(members, token);
        }

        public ValueTask<IPreparedLocalPartyDungeonWrite> PreparePartyDungeonAsync(
            ImmutableArray<LocalPartyDungeonMemberCommit> members, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var proposed = members.Select(m =>
            {
                var assets = MaterializeAssets(m.Before, m.Assets);
                var account = LocalAssetsRules.ProposedGameplayAccount(m.Expected, m.Before, m.Character, assets);
                return new LocalPartyDungeonMemberResult(account, assets);
            }).ToImmutableArray();
            return ValueTask.FromResult<IPreparedLocalPartyDungeonWrite>(new PartyWrite(this, proposed));
        }

        private sealed class PartyWrite(InMemoryRewardMailStore store, ImmutableArray<LocalPartyDungeonMemberResult> members)
            : IPreparedLocalPartyDungeonWrite
        {
            public ImmutableArray<LocalPartyDungeonMemberResult> ProposedMembers => members;
            public void Commit() { foreach (var member in members) store.Seed(member.Account, member.Assets); }
            public void Dispose() { }
        }

        public void Seed(LocalAccountSnapshot account, LocalAssetsSnapshot assets)
        {
            _accountsByOwner[account.OwnerGuid] = account;
            Account = account;
            _assetsByChar[assets.CharacterId] = assets;
        }

        public Task InitializeLocalEntryAsync(CancellationToken token) => Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner, long epoch, CancellationToken token)
            => Task.FromResult(_accountsByOwner.TryGetValue(owner, out var found) ? found : Account);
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

        public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassCombatAsync(
            LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter character, LocalAssetsSnapshot next,
            LocalBattlePassCombatProof proof, LocalPetGrowthPlan? petGrowth, CancellationToken token)
            => PrepareGameplayChangeAsync(expected, before, character, next, token);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareTownSceneGameplayChangeAsync(
            LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter character, LocalAssetsSnapshot next,
            LocalChannelTownScene scene, CancellationToken token)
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

        private sealed class EntryWrite(InMemoryRewardMailStore store, LocalAccountSnapshot proposed) : IPreparedLocalEntryWrite
        {
            public LocalAccountSnapshot Proposed => proposed;
            public void Commit()
            {
                store._accountsByOwner[proposed.OwnerGuid] = proposed;
                store.Account = proposed;
            }
            public void Dispose() { }
        }

        private sealed class AssetsWrite(InMemoryRewardMailStore store, LocalAccountSnapshot account, LocalAssetsSnapshot assets) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount => account;
            public LocalAssetsSnapshot ProposedAssets => assets;
            public void Commit()
            {
                store._accountsByOwner[account.OwnerGuid] = account;
                store.Account = account;
                store._assetsByChar[assets.CharacterId] = assets;
            }
            public void Dispose() { }
        }
    }

    // -------------------------------------------------------------------------
    // Minimal test harness
    // -------------------------------------------------------------------------
    private sealed class StubQuestCatalog(LocalQuestDefinition def, bool tolerateCrossVersion) : ILocalQuestCatalog
    {
        public ImmutableArray<LocalQuestDefinition> All => [def];
        public LocalQuestDefinition? Get(ushort id) => id == def.Id ? def : null;
        public uint ExperienceReward(LocalQuestDefinition quest, byte level) => 0;
        public bool TolerateCrossVersionActive => tolerateCrossVersion;
    }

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

            var account = context.Snapshot.Get<LocalAccountSnapshot>();
            var run = context.Snapshot.Get<LocalDungeonState>();
            if (account?.Selected is { } character && command is LocalDungeonSelectCommand select)
            {
                var selecting = new LocalDungeonState(context.SessionId, account.Epoch, character.Id,
                    LocalDungeonPhase.Selecting, 1, [select.Target]);
                return ValueTask.FromResult(new CommandEffect("LocalDungeon",
                    new LocalDungeonOutcome(LocalDungeonStatus.SelectorOpened, account, selecting, Apply: true)));
            }

            if (account is not null && command is LocalDungeonEnterCommand enter
                && run is { Phase: LocalDungeonPhase.Selecting } && run.Permissions.Contains(enter.Dungeon))
            {
                var room = new LocalDungeonRoom(0, 0, enter.Dungeon, []);
                var definition = new LocalDungeonDefinition(enter.Dungeon, 110, 0, 0, 0, room) { Rooms = [room] };
                var loading = run with
                {
                    Phase = LocalDungeonPhase.Loading,
                    Definition = definition,
                    Room = room,
                    RunId = Guid.NewGuid(),
                    Client110SpecialLobbyEntry = true
                };
                return ValueTask.FromResult(new CommandEffect("LocalDungeon",
                    new LocalDungeonOutcome(LocalDungeonStatus.EntryStarted, account, loading, Apply: true)));
            }

            return ValueTask.FromResult(new CommandEffect("NoOp", new SeedStateOutcome([])));
        }
    }

    private sealed class ModuleHarness(
        GameSession session,
        Dictionary<ushort, IFrameHandler> routes,
        RouteContext context,
        List<WirePacket> outbound) : IAsyncDisposable
    {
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

    private static LocalCharacter MakeTestCharacter(byte level, ushort town, ushort area = 0, ushort id = 1001, string name = "TestAdventurer")
    {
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

        return new LocalCharacter(
            Id: id, StorageSlot: 0, Name: name, Job: 0, Level: level,
            Created: 1700000000, Revision: 1, Stats: stats,
            Town: town, Area: area, X: 562, Y: 234, Direction: 0, State: 0,
            StoredResourceHash: SampleHash)
        {
            Gameplay = profile
        };
    }

    private static async Task<ModuleHarness> CreateHarnessAsync(
        int channelId,
        ushort townId,
        Client110LegionBakalCatalog catalog,
        bool strictGates,
        Func<RouteContext, Client110LegionRewardGrant, CancellationToken, ValueTask<bool>>? rewardGranter = null,
        Func<WirePacket, RouteContext, ValueTask<RouteResult>>? innerFallback = null,
        Func<DateTimeOffset>? clock = null)
    {
        var session = new GameSession(64, new SeedExecutor());
        var character = MakeTestCharacter(level: 110, town: townId);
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
            Position: new LocalTownPoint(townId, 0, 562, 234, 0))
        {
            SpecialChannelId = channelId == 1 ? (ushort)0 : checked((ushort)channelId),
            PendingPlacement = false
        };
        await session.SubmitAsync(new SeedStateCommand(account, channel));

        var outbound = new List<WirePacket>();
        ValueTask SendAsync(byte[] raw, CancellationToken _)
        {
            outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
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
            var fallbackHandler = new DelegateHandler(innerFallback);
            foreach (ushort op in new ushort[] { 4, 15, 16, 35, 36, 37, 39, 45, 70, 72, 117, 120, 143 })
                inner.Add(new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, op), fallbackHandler));
        }

        var map = Client110LegionPreBakalModule.Routes(inner, catalog, strictGates, rewardGranter, clock: clock)
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        return new ModuleHarness(session, map, context, outbound);
    }

    private static async Task LegionCardSelectionDeadlinesRealPvfIdsAndCloisterPhase1Reset()
    {
        var fixedClock = new DateTimeOffset(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);
        long expectedNow = fixedClock.ToUnixTimeSeconds();
        var catalog = Client110LegionBakalCatalog.Default;

        static WirePacket MakeC2S(ushort opcode, byte[] body)
            => PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, opcode, 1, body), TransportKind.Game, PacketDirection.ClientToServer);
        static byte[] BuildEmbeddedPayload(Action<PacketWriter> write)
        {
            var writer = new PacketWriter(64).Raw(new byte[EmbeddedHeaderBytes]);
            write(writer);
            return writer.Bytes();
        }

        // 1) Dimension Cloister (ch84): C2042 -> C2079(action=1 open) -> C2079(action=4 reroll) -> C2079(action=2 oper=9) -> C2044 -> C39 phase-1 clear -> verify N2322 reset
        {
            await using var session = new GameSession(64, new SeedExecutor());
            var character = MakeTestCharacter(level: 110, town: catalog.DimensionCloister.TownId);
            var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, session.Id, 1, LocalEntryPhase.Selected, [character], character);
            var channel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(catalog.DimensionCloister.TownId, 1, 562, 234, 0))
            {
                SpecialChannelId = catalog.DimensionCloister.ChannelType,
                PendingPlacement = false
            };
            await session.SubmitAsync(new SeedStateCommand(account, channel));
            var outbound = new List<WirePacket>();
            var context = new RouteContext(session, (raw, _) =>
            {
                outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask)
            {
                ChannelId = catalog.DimensionCloister.ChannelType,
                Client110Bridge = true
            };

            var dummyRoom = new LocalDungeonRoom(0, 0, 100001u, [], Gates: 0);
            var boss1Def = new LocalDungeonDefinition(100003180u, 110, 0, 0, 0, dummyRoom) { Rooms = [dummyRoom], ResourceHash = SampleHash };
            var clearedRun = new LocalDungeonState(session.Id, 1, character.Id, LocalDungeonPhase.Ready, -84, [100003180u], boss1Def, 1)
            {
                RunId = Guid.NewGuid(),
                Room = dummyRoom,
                DungeonCleared = true,
                ClearElapsedMilliseconds = 45_000,
                Client110SpecialLobbyEntry = true
            };
            var inner = new List<KeyValuePair<RouteKey, IFrameHandler>>
            {
                new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 39), new DelegateHandler(async (_, ctx) =>
                {
                    await ctx.Session.SubmitAsync(new SeedStateCommand(clearedRun), CancellationToken.None);
                    return new RouteResult("LocalDungeonCleared", "Cloister phase 1 cleared");
                }))
            };
            var map = Client110LegionPreBakalModule.Routes(inner, catalog, strictGates: false, rewardGranter: null, clock: () => fixedClock)
                .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
                .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

            static short AssertCloisterN2322Slots(ReadOnlySpan<byte> body)
            {
                // slot 0: pool 0 仅允许 card 1（明晰知觉/卡隆不灭之忆, type=1 -> Field04=37, OperParam=0）；严禁下发 [probability]=0 禁用卡片 2
                short card0 = BinaryPrimitives.ReadInt16LittleEndian(body.Slice(0x3f + 0 * 10, 2));
                short param0 = BinaryPrimitives.ReadInt16LittleEndian(body.Slice(0x3f + 0 * 10 + 2, 2));
                ushort field04_0 = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(0x3f + 0 * 10 + 4, 2));
                Check.Equal((short)1, card0);
                // N2322 每槽 +6 是完整的小端开关值，不能将复活币数量 2 写在这里。
                for (int slot = 0; slot < 4; slot++)
                    Check.Equal((ushort)(slot == 0 ? 1 : 0), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(0x45 + slot * 10, 2)));
                Check.Equal((short)0, param0);
                Check.Equal((ushort)37, field04_0);

                // slot 1: pool 1 卡片 3/4 (type=1/2 -> Field04=35, OperParam=0)
                short card1 = BinaryPrimitives.ReadInt16LittleEndian(body.Slice(0x3f + 1 * 10, 2));
                short param1 = BinaryPrimitives.ReadInt16LittleEndian(body.Slice(0x3f + 1 * 10 + 2, 2));
                ushort field04_1 = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(0x3f + 1 * 10 + 4, 2));
                Check.True(card1 is 3 or 4, $"Cloister N2322 slot 1 must be card 3 or 4 (got {card1})");
                Check.Equal((short)0, param1);
                Check.Equal((ushort)35, field04_1);

                // slot 2: pool 2 卡片 5(20)/6(4,type=6)/7(150) 写 Field04；卡片 8(5,type=3) 写 OperParam
                short card2 = BinaryPrimitives.ReadInt16LittleEndian(body.Slice(0x3f + 2 * 10, 2));
                short param2 = BinaryPrimitives.ReadInt16LittleEndian(body.Slice(0x3f + 2 * 10 + 2, 2));
                ushort field04_2 = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(0x3f + 2 * 10 + 4, 2));
                Check.True(card2 is >= 5 and <= 8, $"Cloister N2322 slot 2 must be card 5..8 (got {card2})");
                if (card2 == 8)
                {
                    Check.Equal((short)5, param2);
                    Check.Equal((ushort)0, field04_2);
                }
                else
                {
                    ushort expectedField04 = card2 switch { 5 => (ushort)20, 6 => (ushort)4, 7 => (ushort)150, _ => (ushort)0 };
                    Check.Equal((short)0, param2);
                    Check.Equal(expectedField04, field04_2);
                }

                // slot 3: pool 3 卡片 9（超越之战, type=8 -> OperParam=400, Field04=0）
                short card3 = BinaryPrimitives.ReadInt16LittleEndian(body.Slice(0x3f + 3 * 10, 2));
                short param3 = BinaryPrimitives.ReadInt16LittleEndian(body.Slice(0x3f + 3 * 10 + 2, 2));
                ushort field04_3 = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(0x3f + 3 * 10 + 4, 2));
                Check.Equal((short)9, card3);
                Check.Equal((short)400, param3);
                Check.Equal((ushort)0, field04_3);

                return card2;
            }

            // C2042 Start: must enter WAIT_OPER_SELECT(6) and proactively push ACK2079(action=1, isLocked=0, now+30)
            await map[2042].HandleAsync(MakeC2S(2042, BuildEmbeddedPayload(w => w.U32((uint)Client110LegionType.DimensionCloister))), context, CancellationToken.None);
            var startN2322 = outbound.Last(p => p.Class == 0 && p.Opcode == 2322);
            Check.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(startN2322.Body.AsSpan(3, 4)));
            var autoStartAck = outbound.Single(p => p.Class == 1 && p.Opcode == 2079);
            Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(autoStartAck.Body.AsSpan(1, 4)));
            Check.Equal((byte)0, autoStartAck.Body[1 + 6]);
            Check.Equal(checked((uint)(expectedNow + 30)), BinaryPrimitives.ReadUInt32LittleEndian(autoStartAck.Body.AsSpan(1 + 0x0b, 4)));
            var seenSlot2Cards = new HashSet<short> { AssertCloisterN2322Slots(startN2322.Body) };

            // C2079 action=1 (open): must return future unix deadline (now + 30s) & isLocked=0 so client does NOT show reroll button prematurely
            outbound.Clear();
            await map[2079].HandleAsync(MakeC2S(2079, BuildEmbeddedPayload(w => w.U32(1).U16(unchecked((ushort)(short)-1)))), context, CancellationToken.None);
            var ackOpen = outbound.Single(p => p.Class == 1 && p.Opcode == 2079);
            Check.Equal((byte)1, ackOpen.Body[0]);
            Check.Equal((byte)0, ackOpen.Body[1 + 6]); // isLocked == 0
            uint openDeadline = BinaryPrimitives.ReadUInt32LittleEndian(ackOpen.Body.AsSpan(1 + 0x0b, 4));
            Check.Equal(checked((uint)(expectedNow + 30)), openDeadline);

            // C2079 action=4 (reroll): must return future deadline, unlocked state, and increment N2322+0x69 & ACK2079+0x11 without polluting N2322+0x00
            outbound.Clear();
            await map[2079].HandleAsync(MakeC2S(2079, BuildEmbeddedPayload(w => w.U32(4).U16(unchecked((ushort)(short)-1)))), context, CancellationToken.None);
            var rerollN2322 = outbound.Last(p => p.Class == 0 && p.Opcode == 2322);
            Check.Equal((short)0, BinaryPrimitives.ReadInt16LittleEndian(rerollN2322.Body.AsSpan(0, 2)));
            Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(rerollN2322.Body.AsSpan(0x69, 2)));
            seenSlot2Cards.Add(AssertCloisterN2322Slots(rerollN2322.Body));
            var ackReroll = outbound.Single(p => p.Class == 1 && p.Opcode == 2079);
            Check.Equal((byte)0, ackReroll.Body[1 + 6]);
            Check.Equal(checked((uint)(expectedNow + 30)), BinaryPrimitives.ReadUInt32LittleEndian(ackReroll.Body.AsSpan(1 + 0x0b, 4)));
            Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(ackReroll.Body.AsSpan(1 + 0x11, 2)));

            // C2079 action=2 (confirm transcendence card 9)
            outbound.Clear();
            await map[2079].HandleAsync(MakeC2S(2079, BuildEmbeddedPayload(w => w.U32(2).U16(9))), context, CancellationToken.None);
            var ackConfirm = outbound.Single(p => p.Class == 1 && p.Opcode == 2079);
            Check.Equal((short)9, BinaryPrimitives.ReadInt16LittleEndian(ackConfirm.Body.AsSpan(1 + 4, 2)));
            Check.Equal((byte)1, ackConfirm.Body[1 + 6]); // isLocked == 1
            var n2323 = outbound.Single(p => p.Class == 0 && p.Opcode == 2323);
            Check.Equal((short)9, BinaryPrimitives.ReadInt16LittleEndian(n2323.Body.AsSpan(0, 2)));

            // C2044 enter phase 0 -> C39 clear boss 0 -> N2322 must reset activeOperSlot to -1, set WAIT_OPER_SELECT(6), advance phaseIndex to 1, and NOT pop ACK2079 inside dungeon
            await map[2044].HandleAsync(MakeC2S(2044, BuildEmbeddedPayload(w => w.U32((uint)Client110LegionType.DimensionCloister).I32(0))), context, CancellationToken.None);
            outbound.Clear();
            await map[39].HandleAsync(MakeC2S(39, []), context, CancellationToken.None);
            var postClearN2322 = outbound.Last(p => p.Class == 0 && p.Opcode == 2322);
            Check.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(postClearN2322.Body.AsSpan(3, 4)));
            Check.Equal((sbyte)-1, unchecked((sbyte)postClearN2322.Body[2])); // activeOperSlot reset to -1
            Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(postClearN2322.Body.AsSpan(0x0b, 4))); // phaseIndex == 1
            Check.True(!outbound.Any(p => p.Class == 1 && p.Opcode == 2079), "Must not proactively push ACK2079 inside dungeon reward window");
            seenSlot2Cards.Add(AssertCloisterN2322Slots(postClearN2322.Body));

            // Phase 2 C2079 action=1 (open) must again give fresh 30s deadline & unlocked state
            outbound.Clear();
            await map[2079].HandleAsync(MakeC2S(2079, BuildEmbeddedPayload(w => w.U32(1).U16(unchecked((ushort)(short)-1)))), context, CancellationToken.None);
            var phase2Open = outbound.Single(p => p.Class == 1 && p.Opcode == 2079);
            Check.Equal((byte)0, phase2Open.Body[1 + 6]);
            Check.Equal(checked((uint)(expectedNow + 30)), BinaryPrimitives.ReadUInt32LittleEndian(phase2Open.Body.AsSpan(1 + 0x0b, 4)));

            // Phase 2（二图卡隆）连续变更记忆 4 次：slot 0 始终保持 card 1（绝不下发已禁用 card 2），同时覆盖 pool 2 全部 5/6/7/8 槽位偏移验证
            for (int r = 0; r < 4; r++)
            {
                outbound.Clear();
                await map[2079].HandleAsync(MakeC2S(2079, BuildEmbeddedPayload(w => w.U32(4).U16(unchecked((ushort)(short)-1)))), context, CancellationToken.None);
                var phase2RerollN2322 = outbound.Last(p => p.Class == 0 && p.Opcode == 2322);
                seenSlot2Cards.Add(AssertCloisterN2322Slots(phase2RerollN2322.Body));
            }
            Check.True(seenSlot2Cards.SetEquals([5, 6, 7, 8]), $"Expected to cover all pool 2 cards 5..8 across rerolls (got {string.Join(',', seenSlot2Cards)})");
        }

        // 2) Dusky Island (ch91): C2142(action=1) returns 60s deadline and N2468 uses real PVF card IDs 1..17 (liberation=15)
        {
            await using var session = new GameSession(64, new SeedExecutor());
            var character = MakeTestCharacter(level: 110, town: catalog.DuskyIsland.TownId);
            var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, session.Id, 1, LocalEntryPhase.Selected, [character], character);
            var channel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(catalog.DuskyIsland.TownId, 1, 562, 234, 0))
            {
                SpecialChannelId = catalog.DuskyIsland.ChannelType,
                PendingPlacement = false
            };
            await session.SubmitAsync(new SeedStateCommand(account, channel));
            var outbound = new List<WirePacket>();
            var context = new RouteContext(session, (raw, _) =>
            {
                outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask)
            {
                ChannelId = catalog.DuskyIsland.ChannelType,
                Client110Bridge = true
            };
            var map = Client110LegionPreBakalModule.Routes([], catalog, strictGates: false, rewardGranter: null, clock: () => fixedClock)
                .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
                .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

            await map[2042].HandleAsync(MakeC2S(2042, BuildEmbeddedPayload(w => w.U32((uint)Client110LegionType.DuskyIsland))), context, CancellationToken.None);
            var n2468 = outbound.Last(p => p.Class == 0 && p.Opcode == 2468);
            for (int slot = 0; slot < 4; slot++)
            {
                short cardId = BinaryPrimitives.ReadInt16LittleEndian(n2468.Body.AsSpan(0x4d + slot * 10, 2));
                Check.True(cardId is >= 1 and <= 17, $"Dusky N2468 slot {slot} must have real PVF card ID 1..17 (got {cardId})");
            }
            Check.Equal((short)15, BinaryPrimitives.ReadInt16LittleEndian(n2468.Body.AsSpan(0x4d + 3 * 10, 2)));

            outbound.Clear();
            await map[2142].HandleAsync(MakeC2S(2142, BuildEmbeddedPayload(w => w.U32(1).U16(unchecked((ushort)(short)-1)))), context, CancellationToken.None);
            var ackOpen = outbound.Single(p => p.Class == 1 && p.Opcode == 2142);
            Check.Equal((byte)0, ackOpen.Body[1 + 6]);
            Check.Equal(checked((uint)(expectedNow + 60)), BinaryPrimitives.ReadUInt32LittleEndian(ackOpen.Body.AsSpan(1 + 0x0b, 4)));
        }
    }

    // -------------------------------------------------------------------------
    // Case 21: 次元回廊 1 人队进门将卡隆 (100003185) 槽位对齐 (N26 Host(0) + N29 slot=0)
    //          + 首次 C46 立即补推 N2260/N2324（重放 C46 不刷推）+ 未建队纯单人保持 N29=0xFF
    // -------------------------------------------------------------------------
    private static async Task CloisterSoloPartyEntryAlignsN26N29SlotAndC46PushesClearRewardWithoutReplaySpam()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        uint cloisterPhase0Id = catalog.DimensionCloister.Bosses[0].DungeonId; // 100003180
        uint charonId = catalog.DimensionCloister.Bosses[1].DungeonId;         // 100003185 门将卡隆
        uint[] rewardIds = catalog.DimensionCloister.OperationTiers.Select(t => t.RewardBoxItemId).Distinct().ToArray();

        static LocalDungeonDefinition MakeCloisterDef(uint dungeonId, uint mapId, uint bossCode)
        {
            var boss = new LocalDungeonMonster(bossCode, 140, Type: 3, BlocksRoom: true);
            var startRoom = new LocalDungeonRoom(0, 0, mapId, [boss], 0);
            return new LocalDungeonDefinition(dungeonId, 1, 0, 0, 0, startRoom)
            {
                Rooms = [startRoom],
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

        var dungeons = new Dictionary<(int Gate, uint Id), LocalDungeonDefinition>
        {
            [(347, cloisterPhase0Id)] = MakeCloisterDef(cloisterPhase0Id, 100008301u, 109109001u),
            [(347, charonId)] = MakeCloisterDef(charonId, 100008305u, 109109601u)
        };

        // 1) 1-player legion party (C12 SemiRaidType=16): C2044 must send N26(Host 0) + N29(recipientSlot=0),
        //    and first C46 must immediately push cached N2260 + N2324 while replay C46 must not re-push.
        await using (var fx = await MultiPlayerLegionFixture.CreateAsync(
            memberCount: 1, channelId: 84, townId: 160, initialArea: 2, dungeons: dungeons, rewardTemplateIds: rewardIds))
        {
            ushort seq = 1;
            byte[] c12 = new PacketWriter(30)
                .U8(0).U8(1)
                .U8(4).U32(0).U8(5)
                .U16(0).U8(0)
                .U8(16).U16(0)
                .Raw(new byte[8])
                .U32(0xFFFFFFFFu)
                .Bytes();
            await fx.SendAsync(0, 12, c12, seq++);
            await fx.SendAsync(0, 2042, BuildC2042((uint)Client110LegionType.DimensionCloister), seq++);
            var startN2322 = fx.Sent[0].Last(f => f.Class == 0 && f.Opcode == 2322 && f.Body.Length == 107);
            short cardId = BinaryPrimitives.ReadInt16LittleEndian(startN2322.Body.AsSpan(0x3f, 2));
            await fx.SendAsync(0, 2079, BuildC2046OrC2079(2u, cardId), seq++);

            // Enter Charon (100003185, phase 1)
            fx.ClearAll();
            await fx.SendAsync(0, 2044, BuildC2044((uint)Client110LegionType.DimensionCloister, 1), seq++);
            var n26 = fx.Sent[0].Single(f => f.Class == 0 && f.Opcode == 26);
            Check.Equal((byte)0, n26.Body[0]);
            var n29 = fx.Sent[0].Single(f => f.Class == 0 && f.Opcode == 29);
            Check.Equal((byte)0xFF, n29.Body[^1]);
            var n1474 = fx.Sent[0].Single(f => f.Class == 0 && f.Opcode == Client110LegionPreBakalPackets.LegionTimerNoticeOpcode);
            Check.Equal(Client110LegionPreBakalPackets.Notice1474Bytes, n1474.Body.Length);
            Check.Equal(Client110LegionPreBakalPackets.DefaultLegionTimerDurationSeconds, BinaryPrimitives.ReadUInt32LittleEndian(n1474.Body.AsSpan(0, 4)));
            Check.Equal(LocalDungeonPhase.Loading, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.Equal(charonId, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Definition!.Id);

            // Real C37 transitions Loading -> Ready and emits N30 loading barrier release
            fx.ClearAll();
            var loadRes = await fx.SendAsync(0, 37, new byte[8], seq++);
            Check.Equal("LocalDungeonLoaded", loadRes.Outcome);
            Check.True(fx.Sent[0].Any(f => f.Class == 0 && f.Opcode == 30 && f.Body.Length == 5), "Real C37 must send N30 loading barrier release");
            ushort bossActor = LocalDungeonNavigation.SceneActorBase(fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!);
            byte[] killBoss = new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes)
                .U32(bossActor).U16(fx.Characters[0].Id)
                .U64(0).U32(0).U64(0).U32(0).U8(0).Raw(new byte[39])
                .Bytes();
            await fx.SendAsync(0, 39, killBoss, seq++);
            Check.True(fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.DungeonCleared, "Killing Charon must clear dungeon");

            byte[] c117 = new byte[Client110DungeonPackets.BossConfirmationRequestBytes];
            BinaryPrimitives.WriteUInt16LittleEndian(c117.AsSpan(0, 2), fx.Characters[0].Id);
            BinaryPrimitives.WriteUInt16LittleEndian(c117.AsSpan(2, 2), bossActor);
            await fx.SendAsync(0, 117, c117, seq++);

            // First C46: suppresses ordinary N34/N35 and immediately pushes N2260 + N2324
            byte[] c46 = new byte[49];
            c46[3] = 1;
            c46[10] = 88;
            fx.ClearAll();
            var c46First = await fx.SendAsync(0, 46, c46, seq++);
            Check.True(!string.Equals(c46First.Outcome, "LocalDungeonSettlementResultReplay", StringComparison.Ordinal),
                $"First C46 must settle instead of replay (got {c46First.Outcome})");
            Check.True(fx.Sent[0].All(f => !(f.Class == 0 && f.Opcode is 34 or 35)), "Cloister C46 must suppress ordinary N34/N35");
            Check.True(fx.Sent[0].Any(f => f.Class == 0 && f.Opcode == 2260 && f.Body.Length == 1772), "First Cloister C46 must immediately push N2260");
            Check.True(fx.Sent[0].Any(f => f.Class == 0 && f.Opcode == 2324 && f.Body.Length == 805), "First Cloister C46 must immediately push N2324");

            // Duplicate C46 replay: must NOT re-push N2260 / N2324
            fx.ClearAll();
            var c46Replay = await fx.SendAsync(0, 46, c46, seq++);
            Check.Equal("LocalDungeonSettlementResultReplay", c46Replay.Outcome);
            Check.True(fx.Sent[0].All(f => !(f.Class == 0 && f.Opcode is 2260 or 2324)), "Replay C46 must not re-push N2260/N2324");
        }

        // 2) Pure solo without creating a party (scope.Roster == null): C2044 omits N26 and keeps N29 recipientSlot=0xFF
        await using (var fx = await MultiPlayerLegionFixture.CreateAsync(
            memberCount: 1, channelId: 84, townId: 160, initialArea: 2, dungeons: dungeons, rewardTemplateIds: rewardIds))
        {
            ushort seq = 1;
            await fx.SendAsync(0, 2042, BuildC2042((uint)Client110LegionType.DimensionCloister), seq++);
            var startN2322 = fx.Sent[0].Last(f => f.Class == 0 && f.Opcode == 2322 && f.Body.Length == 107);
            short cardId = BinaryPrimitives.ReadInt16LittleEndian(startN2322.Body.AsSpan(0x3f, 2));
            await fx.SendAsync(0, 2079, BuildC2046OrC2079(2u, cardId), seq++);

            fx.ClearAll();
            await fx.SendAsync(0, 2044, BuildC2044((uint)Client110LegionType.DimensionCloister, 0), seq++);
            Check.True(fx.Sent[0].All(f => !(f.Class == 0 && f.Opcode == 26)), "Unpartied solo C2044 must not send N26");
            var n29 = fx.Sent[0].Single(f => f.Class == 0 && f.Opcode == 29);
            Check.Equal((byte)0xFF, n29.Body[^1]);

            // 摩罗斯单人实服路径：选中明晰知觉后进场，卡槽必须同时保留 37% 和启用复活币的标志。
            var info = fx.Sent[0].Last(f => f.Class == 0 && f.Opcode == 2322).Body;
            Check.Equal((byte)0, info[2]);
            Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(info.AsSpan(0x17)));
            Check.True(info.AsSpan(0x3f, 10).SequenceEqual(new byte[] { 1, 0, 0, 0, 37, 0, 1, 0, 0, 0 }),
                "Moros N2322 must enable the selected card's PVF coin allowance");
            Check.Equal("LocalDungeonLoaded", (await fx.SendAsync(0, 37, new byte[8], seq++)).Outcome);
            byte[] death = new PacketWriter(6).U16(300).U16(200).U16(0).Bytes();
            byte[] revive = new PacketWriter(2).U16(fx.Characters[0].Id).Bytes();
            var coins = fx.Sessions[0].Snapshot.Get<LocalAssetsSnapshot>()!.Coin;
            for (int i = 1; i <= 2; i++)
            {
                Check.Equal("LocalRevivalDead", (await fx.SendAsync(0, 40, death, seq++)).Outcome);
                fx.ClearAll();
                Check.Equal("LocalRevivalRevived", (await fx.SendAsync(0, 41, revive, seq++)).Outcome);
                Check.True(fx.Sent[0].Any(f => f.Class == 1 && f.Opcode == 41 && f.Body[0] == 1));
                Check.True(fx.Sent[0].Any(f => f.Class == 0 && f.Opcode == 32 && f.Body[2] == 1));
                Check.True(fx.Sent[0].Any(f => f.Class == 0 && f.Opcode == 14 && f.Body.Length == 191));
                Check.Equal(coins - i, fx.Sessions[0].Snapshot.Get<LocalAssetsSnapshot>()!.Coin);
                await fx.SendAsync(0, 41, revive, seq++);
                Check.Equal(coins - i, fx.Sessions[0].Snapshot.Get<LocalAssetsSnapshot>()!.Coin);
            }
        }
    }

    // -------------------------------------------------------------------------
    // Case 22: 3-player Dimension Cloister (ch84) under real LocalPartyAdmissionExecutor:
    //          C2044 enters all 3 players with identical RunId/Seed/ActorFirst + C39 boss kill mirrors to followers.
    // -------------------------------------------------------------------------
    private static async Task CloisterThreePlayerPartyEntrySharedIdentityAndKillMirrorUnderAdmissionGate(bool includeDamage)
    {
        var catalog = Client110LegionBakalCatalog.Default;
        uint boss0Id = catalog.DimensionCloister.Bosses[0].DungeonId; // 100003180
        var boss = new LocalDungeonMonster(109015901u, 140, Type: 3, BlocksRoom: true);
        var room = new LocalDungeonRoom(0, 0, 100008001u, [boss], 0);
        var def = new LocalDungeonDefinition(boss0Id, 1, 0, 0, 0, room)
        {
            Rooms = [room],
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
        var dungeons = new Dictionary<(int Gate, uint Id), LocalDungeonDefinition> { [(347, boss0Id)] = def };
        uint[] rewardIds = catalog.DimensionCloister.OperationTiers.Select(t => t.RewardBoxItemId).Distinct().ToArray();

        await using var fx = await MultiPlayerLegionFixture.CreateAsync(
            memberCount: 3, channelId: 84, townId: 160, initialArea: 1, dungeons: dungeons, rewardTemplateIds: rewardIds);

        ushort seq = 1;
        for (int i = 0; i < 3; i++)
            Check.Equal("LocalPartyPeerRegistered", (await fx.SendAsync(i, 2, BuildUdpRegister((ushort)(7201 + i)), seq++)).Outcome);

        Check.Equal("LocalPartyCreated", (await fx.SendAsync(0, 12, BuildC12LegionParty(semiRaidType: 18), seq++)).Outcome);
        for (int i = 1; i < 3; i++)
        {
            byte[] c10 = new PacketWriter(13).U16(fx.Characters[i].Id).U8(0).U32(0x22334455u).U16(0).U32(0).Bytes();
            Check.Equal("LocalPartyInvited", (await fx.SendAsync(0, 10, c10, seq++)).Outcome);
            byte[] c11 = new PacketWriter(7).U16(fx.Characters[0].Id).U8(0).U32(0).Bytes();
            Check.Equal("LocalPartyJoined", (await fx.SendAsync(i, 11, c11, seq++)).Outcome);
        }
        Check.True(fx.PartyWorld.RequiresSharedAdmission(fx.Sessions[0].Id), "3-player party must engage LocalPartyAdmissionExecutor");

        // C2042 start Cloister -> C2079 select tier -> C2044 enter boss 0 (100003180)
        fx.ClearAll();
        await fx.SendAsync(0, 2042, BuildC2042((uint)Client110LegionType.DimensionCloister), seq++);
        var n2322 = fx.Sent[0].Last(f => f.Class == 0 && f.Opcode == 2322 && f.Body.Length == 107);
        short cardId = BinaryPrimitives.ReadInt16LittleEndian(n2322.Body.AsSpan(0x3f, 2));
        await fx.SendAsync(0, 2079, BuildC2046OrC2079(2u, cardId), seq++);

        fx.ClearAll();
        var enterRes = await fx.SendAsync(0, 2044, BuildC2044((uint)Client110LegionType.DimensionCloister, 0), seq++);
        Check.Equal("Client110LegionEnterAccepted", enterRes.Outcome);
        Check.True(enterRes.Detail?.Contains("entered=True", StringComparison.Ordinal) == true,
            $"3-player Cloister C2044 must enter dungeon instead of LocalPartyAdmission rejection (got {enterRes.Detail})");

        var leaderRun = fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!;
        Check.Equal(LocalDungeonPhase.Loading, leaderRun.Phase);
        Check.Equal(boss0Id, leaderRun.Definition!.Id);

        uint expectedStartUnix = BinaryPrimitives.ReadUInt32LittleEndian(
            fx.Sent[0].Single(f => f.Class == 0 && f.Opcode == Client110LegionPreBakalPackets.LegionTimerNoticeOpcode).Body.AsSpan(4, 4));
        Check.True(expectedStartUnix > 0, "N1474 startUnix must be non-zero");

        for (int i = 0; i < 3; i++)
        {
            var memberRun = fx.Sessions[i].Snapshot.Get<LocalDungeonState>()!;
            Check.Equal(LocalDungeonPhase.Loading, memberRun.Phase);
            Check.Equal(boss0Id, memberRun.Definition!.Id);
            Check.Equal(leaderRun.RunId, memberRun.RunId);
            Check.Equal(leaderRun.Seed, memberRun.Seed);
            Check.Equal(leaderRun.ActorFirst, memberRun.ActorFirst);
            var n26 = fx.Sent[i].Single(f => f.Class == 0 && f.Opcode == 26);
            Check.Equal((byte)0, n26.Body[0]);
            var n29 = fx.Sent[i].Single(f => f.Class == 0 && f.Opcode == 29);
            Check.Equal((byte)0xFF, n29.Body[^1]);
            var n1474 = fx.Sent[i].Single(f => f.Class == 0 && f.Opcode == Client110LegionPreBakalPackets.LegionTimerNoticeOpcode);
            Check.Equal(Client110LegionPreBakalPackets.Notice1474Bytes, n1474.Body.Length);
            Check.Equal(Client110LegionPreBakalPackets.DefaultLegionTimerDurationSeconds, BinaryPrimitives.ReadUInt32LittleEndian(n1474.Body.AsSpan(0, 4)));
            Check.Equal(expectedStartUnix, BinaryPrimitives.ReadUInt32LittleEndian(n1474.Body.AsSpan(4, 4)));

            int n26Index = fx.Sent[i].FindIndex(f => f.Class == 0 && f.Opcode == 26);
            var preN26 = fx.Sent[i].Take(n26Index).ToArray();
            var preN3 = preN26.Where(f => f.Class == 0 && f.Opcode == 3).ToArray();
            Check.Equal(3, preN3.Length);
            var preN2 = preN26.Where(f => f.Class == 0 && f.Opcode == 2).ToArray();
            Check.Equal(4, preN2.Length);
            Check.Equal(2, preN2.Count(f => f.Body[0] == 0));
            Check.Equal(2, preN2.Count(f => f.Body[0] == 1));
        }

        // Real C37 transitions all 3 members to Ready and emits N30, then leader kills boss via C39 -> followers mirror death + receive N31.
        fx.ClearAll();
        for (int i = 0; i < 3; i++)
        {
            var c37Res = await fx.SendAsync(i, 37, new byte[8], seq++);
            Check.Equal("LocalDungeonLoaded", c37Res.Outcome);
            Check.Equal(LocalDungeonPhase.Ready, fx.Sessions[i].Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.True(fx.Sent[i].Any(f => f.Class == 0 && f.Opcode == 30 && f.Body.Length == 5), $"Member {i} must receive N30 on real C37");
        }

        fx.ClearAll();
        ushort bossActor = LocalDungeonNavigation.SceneActorBase(fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!);
        byte[] killBoss = new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes)
            .U32(bossActor).U16(fx.Characters[0].Id)
            .U64(0).U32(0).U64(0).U32(0).U8(0).Raw(new byte[39])
            .Bytes();
        if (includeDamage)
        {
            killBoss = new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes + 42)
                .U32(bossActor).U16(fx.Characters[0].Id)
                .U64(0).U32(0).U64(0).U32(0).U8(3)
                .U16(0x111).U16(fx.Characters[0].Id).U64(600).U16(6)
                .U16(0x111).U16(fx.Characters[1].Id).U64(300).U16(3)
                .U16(0x111).U16(fx.Characters[2].Id).U64(100).U16(1)
                .Raw(new byte[39]).Bytes();
        }
        await fx.SendAsync(0, 39, killBoss, seq++);

        if (includeDamage)
        {
            var runs = Enumerable.Range(0,3).Select(i => fx.Sessions[i].Snapshot.Get<LocalDungeonState>()!).ToArray();
            var stats = LocalDungeonDamage.ForRun(leaderRun.RunId, runs.Select(run => run.Damage));
            Check.True(stats is not null, "Missing committed damage");
            Check.Equal(3, stats!.Totals.Count);
            Check.Equal(1000m, stats.Totals.Values.Sum());
            Check.Equal(300m, stats.Totals[fx.Characters[1].Id]);
        }

        for (int i = 0; i < 3; i++)
        {
            var runAfter = fx.Sessions[i].Snapshot.Get<LocalDungeonState>()!;
            Check.True(runAfter.DungeonCleared, $"Member {i} must mirror DungeonCleared=true after leader kills Cloister boss");
            if (i > 0)
                Check.True(fx.Sent[i].Any(f => f.Class == 0 && f.Opcode == 31), $"Follower {i} must receive N31 on mirrored boss clear");
        }
    }

    // -------------------------------------------------------------------------
    // Case 23: 2-player Cloister full lifecycle under real LocalPartyAdmissionExecutor:
    //          C2044 (N1474 + N30 + Ready) -> C45 room move broadcasts N29 to follower
    //          -> leader incomplete C72 retreat returns follower to SpecialLobby cleanly.
    // -------------------------------------------------------------------------
    private static async Task CloisterTwoPlayerFullLifecycleTimerRoomMoveAndRetreatSync()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        uint boss0Id = catalog.DimensionCloister.Bosses[0].DungeonId; // 100003180
        var room0 = new LocalDungeonRoom(0, 0, 100008001u, [], 0x0F);
        var boss = new LocalDungeonMonster(109015901u, 140, Type: 3, BlocksRoom: true);
        var room1 = new LocalDungeonRoom(1, 0, 100008002u, [boss], 0x0F);
        var def = new LocalDungeonDefinition(boss0Id, 1, 0, 1, 0, room0)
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
        var dungeons = new Dictionary<(int Gate, uint Id), LocalDungeonDefinition> { [(347, boss0Id)] = def };
        uint[] rewardIds = catalog.DimensionCloister.OperationTiers.Select(t => t.RewardBoxItemId).Distinct().ToArray();

        await using var fx = await MultiPlayerLegionFixture.CreateAsync(
            memberCount: 2, channelId: 84, townId: 160, initialArea: 2, dungeons: dungeons, rewardTemplateIds: rewardIds);

        ushort seq = 1;
        for (int i = 0; i < 2; i++)
            Check.Equal("LocalPartyPeerRegistered", (await fx.SendAsync(i, 2, BuildUdpRegister((ushort)(7301 + i)), seq++)).Outcome);
        Check.Equal("LocalPartyCreated", (await fx.SendAsync(0, 12, BuildC12LegionParty(semiRaidType: 18), seq++)).Outcome);
        byte[] c10 = new PacketWriter(13).U16(fx.Characters[1].Id).U8(0).U32(0x33445566u).U16(0).U32(0).Bytes();
        Check.Equal("LocalPartyInvited", (await fx.SendAsync(0, 10, c10, seq++)).Outcome);
        byte[] c11 = new PacketWriter(7).U16(fx.Characters[0].Id).U8(0).U32(0).Bytes();
        Check.Equal("LocalPartyJoined", (await fx.SendAsync(1, 11, c11, seq++)).Outcome);

        await fx.SendAsync(0, 2042, BuildC2042((uint)Client110LegionType.DimensionCloister), seq++);
        var n2322 = fx.Sent[0].Last(f => f.Class == 0 && f.Opcode == 2322 && f.Body.Length == 107);
        short cardId = BinaryPrimitives.ReadInt16LittleEndian(n2322.Body.AsSpan(0x3f, 2));
        await fx.SendAsync(0, 2079, BuildC2046OrC2079(2u, cardId), seq++);

        fx.ClearAll();
        await fx.SendAsync(0, 2044, BuildC2044((uint)Client110LegionType.DimensionCloister, 0), seq++);
        for (int i = 0; i < 2; i++)
        {
            Check.Equal(LocalDungeonPhase.Loading, fx.Sessions[i].Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.True(fx.Sent[i].Any(f => f.Class == 0 && f.Opcode == Client110LegionPreBakalPackets.LegionTimerNoticeOpcode && f.Body.Length == 8));
        }

        // Leader moves room (0,0) -> (1,0): follower must also advance room and receive N29 (no ACK 45).
        fx.ClearAll();
        byte[] c45 = new byte[Client110DungeonPackets.MoveRoomRequestBytes];
        c45[0] = 1;
        c45[1] = 0;
        await fx.SendAsync(0, 45, c45, seq++);
        Check.Equal((byte)1, fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!.Room!.X);
        Check.True(fx.Sent[1].Any(f => f.Class == 0 && f.Opcode == 29), "Follower must receive N29 on mirrored C45 room move");
        Check.True(fx.Sent[1].All(f => !(f.Class == 1 && f.Opcode == 45)), "Follower must not receive leader's ACK 45");

        // Leader retreats via incomplete C72 [1, 2, 0]: follower must also return to idle SpecialLobby and receive N23+N24+N2322.
        fx.ClearAll();
        await fx.SendAsync(0, 72, [1, 2, 0], seq++);
        Check.Equal(LocalDungeonPhase.Idle, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.Equal(LocalDungeonPhase.Idle, fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.True(fx.Sent[1].Any(f => f.Class == 0 && f.Opcode == LocalEntryPackets.AreaOpcode), "Follower must receive N23 Area on leader retreat");
        Check.True(fx.Sent[1].Any(f => f.Class == 0 && f.Opcode == LocalEntryPackets.TownOpcode), "Follower must receive N24 Town on leader retreat");
        Check.True(fx.Sent[1].Any(f => f.Class == 0 && f.Opcode == Client110LegionPreBakalPackets.DimensionCloisterInfoNoticeOpcode), "Follower must receive N2322 panel on leader retreat");
    }

    // -------------------------------------------------------------------------
    // Case 24: 三大军团本统一按国服原版「每关必选一次牌」全链路验证：
    //   1) 次元回廊 2 人组队：C2042 全队自动弹 ACK2079(state=6) -> action=4 写 N2322+0x69 & ACK+0x11 -> action=2 全队锁卡(state=2)
    //      -> C2044 进第 1 关 -> C39 通关副本内推 state=6 且不提前弹窗
    //      -> 队长先 C72+C35 回准备区立刻弹第 2 关 ACK2079（不打扰副本内队友、二次 C35 幂等防重）
    //      -> 慢队友 C72+C35 落地后也收到同一倒计时 ACK2079 -> 锁卡后再点变更记忆(action=4) 正确退回 state=6
    //   2) 伊斯大陆（ch81）：C2042 自动弹 ACK2046 -> action=4 写 N2263+0x4d & ACK+0x11 -> 通关回城 C35 自动弹第 2 龙选牌
    //   3) 幽暗岛（ch91）：C2042 自动弹 ACK2142(60s) -> action=4 写 N2468+0x77 & ACK+0x11 -> 通关回城 C35 自动弹第 2 关选牌且因果毁灭卡推进至 16
    // -------------------------------------------------------------------------
    private static async Task LegionAllThreeStrictPerPhaseOperSelectAutoPromptAndMultiplayerSync()
    {
        var catalog = Client110LegionBakalCatalog.Default;

        // 1) 次元回廊 (ch84) 2 人组队：开战自动弹 + 变更记忆槽位 + 过关回准备区分时幂等弹窗 + 锁卡后反悔重选
        {
            uint boss0Id = catalog.DimensionCloister.Bosses[0].DungeonId; // 100003180
            var boss0 = new LocalDungeonMonster(109109001u, 140, Type: 3, BlocksRoom: true);
            var startRoom = new LocalDungeonRoom(0, 0, 100008301u, [boss0], 0);
            var def0 = new LocalDungeonDefinition(boss0Id, 1, 0, 0, 0, startRoom)
            {
                Rooms = [startRoom],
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
            var dungeons = new Dictionary<(int Gate, uint Id), LocalDungeonDefinition> { [(347, boss0Id)] = def0 };
            uint[] rewardIds = catalog.DimensionCloister.OperationTiers.Select(t => t.RewardBoxItemId).Distinct().ToArray();

            await using var fx = await MultiPlayerLegionFixture.CreateAsync(
                memberCount: 2, channelId: 84, townId: 160, initialArea: 2, dungeons: dungeons, rewardTemplateIds: rewardIds);

            ushort seq = 1;
            for (int i = 0; i < 2; i++)
                Check.Equal("LocalPartyPeerRegistered", (await fx.SendAsync(i, 2, BuildUdpRegister((ushort)(7401 + i)), seq++)).Outcome);
            Check.Equal("LocalPartyCreated", (await fx.SendAsync(0, 12, BuildC12LegionParty(semiRaidType: 18), seq++)).Outcome);
            byte[] c10 = new PacketWriter(13).U16(fx.Characters[1].Id).U8(0).U32(0x44556677u).U16(0).U32(0).Bytes();
            Check.Equal("LocalPartyInvited", (await fx.SendAsync(0, 10, c10, seq++)).Outcome);
            byte[] c11 = new PacketWriter(7).U16(fx.Characters[0].Id).U8(0).U32(0).Bytes();
            Check.Equal("LocalPartyJoined", (await fx.SendAsync(1, 11, c11, seq++)).Outcome);

            // 1a) C2042 开战 -> 全队 2 人立即收到 N2322(state=6) + 主动推送 ACK2079(action=1, isLocked=0)
            fx.ClearAll();
            await fx.SendAsync(0, 2042, BuildC2042((uint)Client110LegionType.DimensionCloister), seq++);
            short phase1CardId = 0;
            for (int i = 0; i < 2; i++)
            {
                var n2322 = fx.Sent[i].Single(f => f.Class == 0 && f.Opcode == 2322 && f.Body.Length == 107);
                Check.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(n2322.Body.AsSpan(3, 4)));
                var autoAck = fx.Sent[i].Single(f => f.Class == 1 && f.Opcode == 2079 && f.Body.Length == 20);
                Check.Equal((byte)1, autoAck.Body[0]);
                Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(autoAck.Body.AsSpan(1, 4)));
                Check.Equal((byte)0, autoAck.Body[1 + 6]);
                if (i == 0)
                    phase1CardId = BinaryPrimitives.ReadInt16LittleEndian(n2322.Body.AsSpan(0x3f, 2));
            }

            // 1b) C2079(action=4) 变更记忆 -> 全队 2 人收到 N2322(state=6, +0x00=0, +0x69=1) + ACK2079(action=4, isLocked=0, +0x11=1)
            fx.ClearAll();
            await fx.SendAsync(0, 2079, BuildC2046OrC2079(4u, -1), seq++);
            for (int i = 0; i < 2; i++)
            {
                var n2322 = fx.Sent[i].Single(f => f.Class == 0 && f.Opcode == 2322 && f.Body.Length == 107);
                Check.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(n2322.Body.AsSpan(3, 4)));
                Check.Equal((short)0, BinaryPrimitives.ReadInt16LittleEndian(n2322.Body.AsSpan(0, 2)));
                Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(n2322.Body.AsSpan(0x69, 2)));
                var ack = fx.Sent[i].Single(f => f.Class == 1 && f.Opcode == 2079 && f.Body.Length == 20);
                Check.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(ack.Body.AsSpan(1, 4)));
                Check.Equal((byte)0, ack.Body[1 + 6]);
                Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(ack.Body.AsSpan(1 + 0x11, 2)));
                if (i == 0)
                    phase1CardId = BinaryPrimitives.ReadInt16LittleEndian(n2322.Body.AsSpan(0x3f, 2));
            }

            // 1c) C2079(action=2) 选卡确认 -> 全队 2 人收到 ACK2079(action=2, isLocked=1) + N2323 + N2322(state=2)
            fx.ClearAll();
            await fx.SendAsync(0, 2079, BuildC2046OrC2079(2u, phase1CardId), seq++);
            for (int i = 0; i < 2; i++)
            {
                var ack = fx.Sent[i].Single(f => f.Class == 1 && f.Opcode == 2079 && f.Body.Length == 20);
                Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(ack.Body.AsSpan(1, 4)));
                Check.Equal(phase1CardId, BinaryPrimitives.ReadInt16LittleEndian(ack.Body.AsSpan(1 + 4, 2)));
                Check.Equal((byte)1, ack.Body[1 + 6]);
                var n2322 = fx.Sent[i].Single(f => f.Class == 0 && f.Opcode == 2322 && f.Body.Length == 107);
                Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(n2322.Body.AsSpan(3, 4)));
            }

            // 1d) 进图 -> 击杀第 1 关 Boss -> 副本内全队推进到 phase=1, state=6，但绝不提前弹 ACK2079
            await fx.SendAsync(0, 2044, BuildC2044((uint)Client110LegionType.DimensionCloister, 0), seq++);
            ushort bossActor = LocalDungeonNavigation.SceneActorBase(fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!);
            byte[] killBoss = new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes)
                .U32(bossActor).U16(fx.Characters[0].Id)
                .U64(0).U32(0).U64(0).U32(0).U8(0).Raw(new byte[39])
                .Bytes();
            fx.ClearAll();
            await fx.SendAsync(0, 39, killBoss, seq++);
            for (int i = 0; i < 2; i++)
            {
                var n2322 = fx.Sent[i].Single(f => f.Class == 0 && f.Opcode == 2322 && f.Body.Length == 107);
                Check.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(n2322.Body.AsSpan(3, 4)));
                Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(n2322.Body.AsSpan(0x0b, 4)));
                Check.Equal((sbyte)-1, unchecked((sbyte)n2322.Body[2]));
                Check.True(!fx.Sent[i].Any(f => f.Class == 1 && f.Opcode == 2079), $"Member {i} must not receive ACK2079 inside dungeon");
            }

            // 1e) 队长先 C72+C35 回准备区（队员 P1 仍在副本内）-> 仅队长自动弹出第 2 关 ACK2079，绝不打扰副本内队友；队长再发一次 C35 不重复弹
            byte[] c35Body = new PacketWriter(7).U16(562).U16(234).U8(5).U16(100).Bytes();
            await fx.SendAsync(0, 72, [1, 2, 1], seq++);
            fx.ClearAll();
            await fx.SendAsync(0, 35, c35Body, seq++);
            var leaderAutoPhase2 = fx.Sent[0].Single(f => f.Class == 1 && f.Opcode == 2079 && f.Body.Length == 20);
            Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(leaderAutoPhase2.Body.AsSpan(1, 4)));
            Check.Equal((byte)0, leaderAutoPhase2.Body[1 + 6]);
            uint sharedDeadline = BinaryPrimitives.ReadUInt32LittleEndian(leaderAutoPhase2.Body.AsSpan(1 + 0x0b, 4));
            Check.True(sharedDeadline > 0u, "Phase-2 auto prompt must include shared unix deadline");
            Check.True(!fx.Sent[1].Any(f => f.Class == 1 && f.Opcode == 2079), "Follower still in dungeon must not be interrupted by ACK2079");

            fx.ClearAll();
            await fx.SendAsync(0, 35, c35Body, seq++);
            Check.True(!fx.Sent[0].Any(f => f.Class == 1 && f.Opcode == 2079), "Repeated C35 in same phase must not re-prompt ACK2079");

            // 1f) 慢队友 C72+C35 退回准备区 -> 同样自动弹出第 2 关 ACK2079 且共享同一倒计时
            await fx.SendAsync(1, 72, [1, 2, 1], seq++);
            fx.ClearAll();
            await fx.SendAsync(1, 35, c35Body, seq++);
            var followerAutoPhase2 = fx.Sent[1].Single(f => f.Class == 1 && f.Opcode == 2079 && f.Body.Length == 20);
            Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(followerAutoPhase2.Body.AsSpan(1, 4)));
            Check.Equal((byte)0, followerAutoPhase2.Body[1 + 6]);
            Check.Equal(sharedDeadline, BinaryPrimitives.ReadUInt32LittleEndian(followerAutoPhase2.Body.AsSpan(1 + 0x0b, 4)));

            // 1g) 第 2 关先选卡(state=2)，再点变更记忆(action=4) -> 必须退回 WAIT_OPER_SELECT(6) 并递增 field69=2
            await fx.SendAsync(0, 2079, BuildC2046OrC2079(2u, 1), seq++);
            fx.ClearAll();
            await fx.SendAsync(0, 2079, BuildC2046OrC2079(4u, -1), seq++);
            for (int i = 0; i < 2; i++)
            {
                var n2322 = fx.Sent[i].Single(f => f.Class == 0 && f.Opcode == 2322 && f.Body.Length == 107);
                Check.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(n2322.Body.AsSpan(3, 4)));
                Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(n2322.Body.AsSpan(0x69, 2)));
                var ack = fx.Sent[i].Single(f => f.Class == 1 && f.Opcode == 2079 && f.Body.Length == 20);
                Check.Equal((byte)0, ack.Body[1 + 6]);
                Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(ack.Body.AsSpan(1 + 0x11, 2)));
            }
        }

        // 2) 伊斯大陆 (ch81) & 3) 幽暗岛 (ch91)：统一开战弹窗 + 正确重选计数槽位 + 过关 C35 自动弹下一关选牌
        foreach (var (channelId, townId, legionType, infoOpcode, operOpcode, rerollNoticeOffset, firstDungeonId, expectedLimitSec) in new[]
        {
            (81, (ushort)146, (uint)Client110LegionType.Ispins, (ushort)2263, (ushort)2046, 0x4d, catalog.Ispins.Dragons[0].DungeonId, 30u),
            (91, (ushort)178, (uint)Client110LegionType.DuskyIsland, (ushort)2468, (ushort)2142, 0x77, catalog.DuskyIsland.Bosses[0].DungeonId, 60u)
        })
        {
            var fixedClock = new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
            uint expectedNow = checked((uint)fixedClock.ToUnixTimeSeconds());
            await using var h = await CreateHarnessAsync(
                channelId, townId, catalog, strictGates: false,
                innerFallback: async (pkt, ctx) =>
                {
                    if (pkt.Opcode == 39)
                    {
                        var room = new LocalDungeonRoom(0, 0, firstDungeonId, []);
                        var def = new LocalDungeonDefinition(firstDungeonId, 110, 0, 0, 0, room);
                        var cleared = new LocalDungeonState(ctx.Session.Id, 1, 1001, LocalDungeonPhase.Ready, -channelId, [firstDungeonId], def, 1)
                        {
                            RunId = Guid.NewGuid(),
                            Room = room,
                            DungeonCleared = true,
                            ClearElapsedMilliseconds = 25_000,
                            Client110SpecialLobbyEntry = true
                        };
                        await ctx.Session.SubmitAsync(new SeedStateCommand(cleared));
                    }
                    else if (pkt.Opcode == 72)
                    {
                        await ctx.Session.SubmitAsync(new SeedStateCommand(LocalDungeonState.Empty));
                    }
                    return new RouteResult("Simulated");
                },
                clock: () => fixedClock);

            // C2042 开战 -> contentState=6 + 主动推送 ACK2046/2142(action=1, isLocked=0, now+limit)
            var startFrames = await h.SendAsync(2042, BuildC2042(legionType), seq: 1);
            var startInfo = startFrames.Single(f => f.Class == 0 && f.Opcode == infoOpcode);
            Check.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(startInfo.Body.AsSpan(3, 4)));
            var startAck = startFrames.Single(f => f.Class == 1 && f.Opcode == operOpcode && f.Body.Length == 20);
            Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(startAck.Body.AsSpan(1, 4)));
            Check.Equal((byte)0, startAck.Body[1 + 6]);
            Check.Equal(expectedNow + expectedLimitSec, BinaryPrimitives.ReadUInt32LittleEndian(startAck.Body.AsSpan(1 + 0x0b, 4)));

            // action=4 重选 -> +0x00=0，包尾 reroll 槽位与 ACK+0x11 均为 1
            var rerollFrames = await h.SendAsync(operOpcode, BuildC2046OrC2079(4u, -1), seq: 2);
            var rerollInfo = rerollFrames.Single(f => f.Class == 0 && f.Opcode == infoOpcode);
            Check.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(rerollInfo.Body.AsSpan(3, 4)));
            Check.Equal((short)0, BinaryPrimitives.ReadInt16LittleEndian(rerollInfo.Body.AsSpan(0, 2)));
            Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(rerollInfo.Body.AsSpan(rerollNoticeOffset, 2)));
            var rerollAck = rerollFrames.Single(f => f.Class == 1 && f.Opcode == operOpcode && f.Body.Length == 20);
            Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(rerollAck.Body.AsSpan(1 + 0x11, 2)));

            // action=2 确认选牌 -> contentState=2 -> C2044 进第 1 关 -> C39 通关副本内推 state=6 且不弹 ACK
            var confirmFrames = await h.SendAsync(operOpcode, BuildC2046OrC2079(2u, 0), seq: 3);
            var confirmInfo = confirmFrames.Single(f => f.Class == 0 && f.Opcode == infoOpcode);
            Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(confirmInfo.Body.AsSpan(3, 4)));
            await h.SendAsync(2044, BuildC2044(legionType, 0), seq: 4);
            var clearFrames = await h.SendAsync(39, [0, 0], seq: 5);
            var clearInfo = clearFrames.Single(f => f.Class == 0 && f.Opcode == infoOpcode);
            Check.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(clearInfo.Body.AsSpan(3, 4)));
            Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(clearInfo.Body.AsSpan(0x0b, 4)));
            Check.True(!clearFrames.Any(f => f.Class == 1 && f.Opcode == operOpcode), "Clear inside dungeon must not pop oper ACK early");
            if (infoOpcode == 2468)
                Check.Equal((short)16, BinaryPrimitives.ReadInt16LittleEndian(clearInfo.Body.AsSpan(0x4d + 3 * 10, 2)));

            // C72 退回准备区 + C35 落地 -> 立即自动推送第 2 关 ACK2046/2142(action=1, isLocked=0)，重复 C35 不再重弹
            await h.SendAsync(72, [1, 2, 1], seq: 6);
            byte[] c35 = new PacketWriter(7).U16(562).U16(234).U8(5).U16(100).Bytes();
            var c35Frames = await h.SendAsync(35, c35, seq: 7);
            var phase2Ack = c35Frames.Single(f => f.Class == 1 && f.Opcode == operOpcode && f.Body.Length == 20);
            Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(phase2Ack.Body.AsSpan(1, 4)));
            Check.Equal((byte)0, phase2Ack.Body[1 + 6]);
            Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(phase2Ack.Body.AsSpan(1 + 0x11, 2)));

            var repeatC35Frames = await h.SendAsync(35, c35, seq: 8);
            Check.True(!repeatC35Frames.Any(f => f.Class == 1 && f.Opcode == operOpcode), "Repeated C35 must not duplicate phase-2 oper prompt");
        }
    }

    // -------------------------------------------------------------------------
    // Case 25: 云服实测全链路回归（Peer Mode1 同屏 + 真实 C37 + 双端异构 C39 零复活 + 合击归属队友 C117 + 超越难度弹窗 <= 7 防闪退）
    // -------------------------------------------------------------------------
    private static async Task CloisterTwoPlayerLiveRegressionPeerMode1DualC39AndPopupSlotBound()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        uint morosId = catalog.DimensionCloister.Bosses[0].DungeonId; // 100003180
        var moros = new LocalDungeonMonster(109015901u, 140, Type: 3, BlocksRoom: true);
        var room = new LocalDungeonRoom(0, 0, 100008001u, [moros], 0);
        var def = new LocalDungeonDefinition(morosId, 1, 0, 0, 0, room)
        {
            Rooms = [room],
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
        var dungeons = new Dictionary<(int Gate, uint Id), LocalDungeonDefinition> { [(347, morosId)] = def };
        uint[] rewardIds = catalog.DimensionCloister.OperationTiers
            .Select(t => t.RewardBoxItemId)
            .Concat([10338507u, 10338508u, 10338517u, 10327283u, 10327281u, 10336286u])
            .Concat(catalog.EquipmentRewards.FixedEpics)
            .Concat(catalog.EquipmentRewards.CustomEpics)
            .Concat(catalog.EquipmentRewards.CloisterFusions)
            .Distinct()
            .ToArray();

        await using var fx = await MultiPlayerLegionFixture.CreateAsync(
            memberCount: 2, channelId: 84, townId: 160, initialArea: 2, dungeons: dungeons, rewardTemplateIds: rewardIds);

        ushort seq = 1;
        for (int i = 0; i < 2; i++)
            Check.Equal("LocalPartyPeerRegistered", (await fx.SendAsync(i, 2, BuildUdpRegister((ushort)(7501 + i)), seq++)).Outcome);
        Check.Equal("LocalPartyCreated", (await fx.SendAsync(0, 12, BuildC12LegionParty(semiRaidType: 18), seq++)).Outcome);
        byte[] c10 = new PacketWriter(13).U16(fx.Characters[1].Id).U8(0).U32(0x55667788u).U16(0).U32(0).Bytes();
        Check.Equal("LocalPartyInvited", (await fx.SendAsync(0, 10, c10, seq++)).Outcome);
        byte[] c11 = new PacketWriter(7).U16(fx.Characters[0].Id).U8(0).U32(0).Bytes();
        Check.Equal("LocalPartyJoined", (await fx.SendAsync(1, 11, c11, seq++)).Outcome);

        // 选择第 4 档超越难度（奖励种类最多，最容易触发旧版 > 7 越界闪退）
        await fx.SendAsync(0, 2042, BuildC2042((uint)Client110LegionType.DimensionCloister), seq++);
        var startN2322 = fx.Sent[0].Last(f => f.Class == 0 && f.Opcode == 2322 && f.Body.Length == 107);
        short transcendenceCardId = BinaryPrimitives.ReadInt16LittleEndian(startN2322.Body.AsSpan(0x3f + 3 * 10, 2));
        await fx.SendAsync(0, 2079, BuildC2046OrC2079(2u, transcendenceCardId), seq++);

        // 1) C2044 多人进图：双端必须在 N26 前收到队友的 Mode0 + Mode1（绑定 CDungeonCharacter + P2PSyncMgr），且保持 Loading 态等待真实 C37
        fx.ClearAll();
        await fx.SendAsync(0, 2044, BuildC2044((uint)Client110LegionType.DimensionCloister, 0), seq++);
        for (int i = 0; i < 2; i++)
        {
            Check.Equal(LocalDungeonPhase.Loading, fx.Sessions[i].Snapshot.Get<LocalDungeonState>()!.Phase);
            int n26Idx = fx.Sent[i].FindIndex(f => f.Class == 0 && f.Opcode == 26);
            Check.True(n26Idx > 0, $"Member {i} must receive N26 after peer actor projections");
            var peerN2 = fx.Sent[i].Take(n26Idx).Where(f => f.Class == 0 && f.Opcode == 2).ToArray();
            Check.Equal(2, peerN2.Length);
            Check.Equal((byte)0, peerN2[0].Body[0]); // Peer Mode 0
            Check.Equal((byte)1, peerN2[1].Body[0]); // Peer Mode 1 (creates CDungeonCharacter + registers P2PSyncMgr)
            Check.Equal((byte)Client110ChannelDirectoryPackets.DefaultServerGroup, peerN2[0].Body[3]);
            Check.Equal((byte)84, peerN2[0].Body[4]);
            Check.Equal((byte)Client110ChannelDirectoryPackets.DefaultServerGroup, peerN2[1].Body[3]);
            Check.Equal((byte)84, peerN2[1].Body[4]);

            var n29 = fx.Sent[i].Single(f => f.Class == 0 && f.Opcode == 29);
            Check.Equal((byte)0xFF, n29.Body[^1]);
        }

        // 2) 双端发送真实 C37：均正常走 LocalDungeonLoaded（非 LoadReplay）并收到 N30 + N1474
        fx.ClearAll();
        for (int i = 0; i < 2; i++)
        {
            var c37 = await fx.SendAsync(i, 37, new byte[8], seq++);
            Check.Equal("LocalDungeonLoaded", c37.Outcome);
            Check.True(fx.Sent[i].Any(f => f.Class == 0 && f.Opcode == 30 && f.Body.Length == 5));
            Check.True(fx.Sent[i].Any(f => f.Class == 0 && f.Opcode == Client110LegionPreBakalPackets.LegionTimerNoticeOpcode && f.Body.Length == 8));
        }

        // 3) 队员先发 C39（模拟 P2P 合击最后一击归属队长 Characters[0].Id），随后队长发不同字节签名的真实 C39：
        //    绝不触发永久收据冲突，绝不下发 ACK 39 (MonsterDeathRejected) 复活 Boss！
        ushort bossActor = LocalDungeonNavigation.SceneActorBase(fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!);
        byte[] followerKill = new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes + 4)
            .U32(bossActor).U16(fx.Characters[0].Id) // 合击归属队长
            .U64(100).U32(10).U64(200).U32(20).U8(0).Raw(new byte[39]).U32(0x11223344u)
            .Bytes();
        fx.ClearAll();
        var followerKillRes = await fx.SendAsync(1, 39, followerKill, seq++);
        Check.Equal("LocalDungeonCombatAccepted", followerKillRes.Outcome);
        Check.True(fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.DungeonCleared, "Leader must be mirrored DungeonCleared=true");
        Check.True(fx.Sent[0].Any(f => f.Class == 0 && f.Opcode == 31), "Leader must receive N31 on follower boss kill");

        // 校验下发的 N2260 + N2324：
        // 1) N2260 严格只使用独立槽位 {0,1,6,10}（合并槽 {2..5,7..9} 全为 0，杜绝客户端 0x1411c2f08 覆盖合并物品）；
        // 2) 客户端 0x21d 真实 itemVector.size() = B + (hasOper ? E : 0) 严格 <= 7 且无重复 ItemId（防止 0x1411bdc60 越界 __fastfail）；
        // 3) N2324 必含本关勇者光迹 10338517。
        var n2260 = fx.Sent[0].Single(f => f.Class == 0 && f.Opcode == 2260 && f.Body.Length == 1772);
        var n2324 = fx.Sent[0].Single(f => f.Class == 0 && f.Opcode == 2324 && f.Body.Length == 805);
        byte hasOper = n2324.Body[0];
        var independentSet = Client110LegionPreBakalPackets.BasicIndependentSlotIndices.ToHashSet();
        for (int slot = 0; slot < 2; slot++)
        {
            var basicItems = new List<uint>();
            for (int k = 0; k < 11; k++)
            {
                uint itemId = BinaryPrimitives.ReadUInt32LittleEndian(n2260.Body.AsSpan((slot * 11 + k) * 40, 4));
                if (itemId != 0)
                {
                    Check.True(independentSet.Contains(k),
                        $"Slot {slot} N2260 index {k} is a merge slot (not in {{0,1,6,10}}) and would be swallowed by DNF.exe 0x1411c2f08");
                    basicItems.Add(itemId);
                }
            }
            var operItems = new List<uint>();
            for (int k = 0; k < 5; k++)
            {
                uint itemId = BinaryPrimitives.ReadUInt32LittleEndian(n2324.Body.AsSpan(1 + (slot * 5 + k) * 40, 4));
                if (itemId != 0)
                    operItems.Add(itemId);
            }
            Check.True(basicItems.Count > 0, $"Slot {slot} must display basic rewards");
            Check.True(operItems.Contains(10338517u), $"Slot {slot} N2324 must include per-phase Cloister valor trace 10338517");
            Check.Equal(0, basicItems.Intersect(operItems).Count());
            int simulatedItemVectorSize = basicItems.Count + (hasOper != 0 ? operItems.Count : 0);
            Check.True(simulatedItemVectorSize <= 7,
                $"Slot {slot} simulated 0x21d itemVector.size() must be <= 7 to prevent __fastfail crash (got {simulatedItemVectorSize}: basic={basicItems.Count}, oper={operItems.Count}, hasOper={hasOper})");
        }

        // 队长紧接着上报不同字节流的真实 C39：必须幂等返回 Replay + N38，绝不下发 Class=1 Opcode=39 错误包
        byte[] leaderLateKill = new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes + 14 + 4)
            .U32(bossActor).U16(fx.Characters[0].Id)
            .U64(999).U32(88).U64(777).U32(66).U8(1)
            .Raw(new byte[14]) // 额外 1 行伤害统计导致字节签名完全不同
            .Raw(new byte[39]).U32(0xAABBCCDDu)
            .Bytes();
        fx.ClearAll();
        var leaderKillRes = await fx.SendAsync(0, 39, leaderLateKill, seq++);
        Check.Equal("LocalDungeonCombatReplay", leaderKillRes.Outcome);
        Check.True(fx.Sent[0].All(f => !(f.Class == 1 && f.Opcode == 39)), "Leader must NEVER receive ACK 39 rejection that revives Boss");
        Check.True(fx.Sent[0].Any(f => f.Class == 0 && f.Opcode == 38), "Leader must receive idempotent empty N38");

        // 4) 双端发送 C117（队员 C117 故意携带队长的 CharacterId 验证合击归属归一化）-> C2045 -> C72 -> C35 回准备房间
        for (int i = 0; i < 2; i++)
        {
            byte[] c117 = new byte[Client110DungeonPackets.BossConfirmationRequestBytes];
            BinaryPrimitives.WriteUInt16LittleEndian(c117.AsSpan(0, 2), fx.Characters[0].Id); // 归属队长
            BinaryPrimitives.WriteUInt16LittleEndian(c117.AsSpan(2, 2), bossActor);
            await fx.SendAsync(i, 117, c117, seq++);
            await fx.SendAsync(i, 2045, BuildC2045((uint)Client110LegionType.DimensionCloister, 1, 0), seq++);
            await fx.SendAsync(i, 72, [1, 2, 1], seq++);
            byte[] c35 = new PacketWriter(7).U16(562).U16(234).U8(5).U16(100).Bytes();
            await fx.SendAsync(i, 35, c35, seq++);
            Check.Equal(LocalDungeonPhase.Idle, fx.Sessions[i].Snapshot.Get<LocalDungeonState>()!.Phase);
        }

        // 验证双端背包在 SpecialLobby C35 回城后全额收到超越难度全部奖励（未因弹窗 <= 7 限长丢失任何一件材料）
        for (int i = 0; i < 2; i++)
        {
            var bagRows = LocalItemRules.All(fx.Store.AssetsFor(fx.Characters[i].Id)).Where(r => r.Location == 0).ToArray();
            Check.Equal(48u, bagRows.Single(r => r.Template.TemplateId == 10338507u).Count);  // 朦胧的记忆碎片
            Check.Equal(12u, bagRows.Single(r => r.Template.TemplateId == 10338508u).Count);  // 耀眼的记忆碎片
            Check.Equal(1u, bagRows.Single(r => r.Template.TemplateId == 10338517u).Count);   // 勇者光迹
            Check.Equal(116u, bagRows.Single(r => r.Template.TemplateId == 10327283u).Count); // 金绿柱石
            Check.Equal(200u, bagRows.Single(r => r.Template.TemplateId == 10327281u).Count); // 炉岩核
        }
    }

    // -------------------------------------------------------------------------
    // Case 26: 多人组队死亡观战与团灭全闭环：
    //   1) 队长阵亡(C40)向队友广播 N32(alive=false)；超过 10 秒不踢出副本，迟到 C41 只拒不踢；
    //   2) 阵亡观战期间，活着的队友 C45 切房可同步带死人切房，击杀 Boss 可同步带死人通关领奖并 C117/C72 正常退图；
    //   3) 第二局两人先后阵亡：仅 1 人满 10 秒或第 2 人未满 10 秒均不踢；全员阵亡且全部满 10 秒时双端同步团灭回城！
    // -------------------------------------------------------------------------
    private static async Task CloisterTwoPlayerDeathSpectateFollowMoveClearAndFullWipe()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        uint boss0Id = catalog.DimensionCloister.Bosses[0].DungeonId; // 100003180
        var room0 = new LocalDungeonRoom(0, 0, 100008001u, [], 0x0F);
        var boss = new LocalDungeonMonster(109015901u, 140, Type: 3, BlocksRoom: true);
        var room1 = new LocalDungeonRoom(1, 0, 100008002u, [boss], 0x0F);
        var def = new LocalDungeonDefinition(boss0Id, 1, 0, 1, 0, room0)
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
        var dungeons = new Dictionary<(int Gate, uint Id), LocalDungeonDefinition> { [(347, boss0Id)] = def };
        uint[] rewardIds = [10338507u, 10338508u, 10338517u, 10327283u, 10327281u, 10336286u];

        await using var fx = await MultiPlayerLegionFixture.CreateAsync(
            memberCount: 2, channelId: 84, townId: 160, initialArea: 2, dungeons: dungeons, rewardTemplateIds: rewardIds);

        ushort seq = 1;
        for (int i = 0; i < 2; i++)
            Check.Equal("LocalPartyPeerRegistered", (await fx.SendAsync(i, 2, BuildUdpRegister((ushort)(7601 + i)), seq++)).Outcome);
        Check.Equal("LocalPartyCreated", (await fx.SendAsync(0, 12, BuildC12LegionParty(semiRaidType: 18), seq++)).Outcome);
        byte[] c10 = new PacketWriter(13).U16(fx.Characters[1].Id).U8(0).U32(0x66778899u).U16(0).U32(0).Bytes();
        Check.Equal("LocalPartyInvited", (await fx.SendAsync(0, 10, c10, seq++)).Outcome);
        byte[] c11 = new PacketWriter(7).U16(fx.Characters[0].Id).U8(0).U32(0).Bytes();
        Check.Equal("LocalPartyJoined", (await fx.SendAsync(1, 11, c11, seq++)).Outcome);

        await fx.SendAsync(0, 2042, BuildC2042((uint)Client110LegionType.DimensionCloister), seq++);
        var startN2322 = fx.Sent[0].Last(f => f.Class == 0 && f.Opcode == 2322 && f.Body.Length == 107);
        short cardId = BinaryPrimitives.ReadInt16LittleEndian(startN2322.Body.AsSpan(0x3f, 2));
        await fx.SendAsync(0, 2079, BuildC2046OrC2079(2u, cardId), seq++);
        await fx.SendAsync(0, 2044, BuildC2044((uint)Client110LegionType.DimensionCloister, 0), seq++);
        for (int i = 0; i < 2; i++)
            Check.Equal("LocalDungeonLoaded", (await fx.SendAsync(i, 37, new byte[8], seq++)).Outcome);

        // 1) 队长阵亡(C40) -> 队长与队友均收到队长的 N32(alive=false)
        byte[] c40Body = new PacketWriter(6).U16(300).U16(200).U16(0).Bytes();
        fx.ClearAll();
        var deathRes = await fx.SendAsync(0, 40, c40Body, seq++);
        Check.Equal("LocalRevivalDead", deathRes.Outcome);
        Check.True(fx.Sent[0].Any(f => f.Class == 0 && f.Opcode == 32), "Leader must receive N32 on death");
        Check.True(fx.Sent[1].Any(f => f.Class == 0 && f.Opcode == 32), "Alive teammate must receive dead leader's N32");

        // 模拟队长死亡已超过 15 秒（真实时间戳回拨 15s）
        var leaderDeadRun = fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!;
        long freq = System.Diagnostics.Stopwatch.Frequency;
        long nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        await fx.Sessions[0].SubmitAsync(new SeedStateCommand(
            leaderDeadRun with { Death = leaderDeadRun.Death! with { Started = nowTicks - 15 * freq } }));

        // 1a) 超过 10 秒触发 LocalDeathLifecycle 多人团灭判定：必须识别到多人共享副本且因队友存活绝不踢队长回城！
        Check.True(LocalDeathLifecycle.HasSharedPartyRunPeers(fx.PartyWorld, fx.Contexts[0], leaderDeadRun.RunId),
            "LocalDeathLifecycle must recognize active multi-member legion party run via CaptureScope");
        fx.ClearAll();
        bool wipedWhilePeerAlive = await LocalDeathLifecycle.TryExpireSharedPartyDeathAsync(
            fx.PartyWorld, fx.Contexts[0], leaderDeadRun.RunId, nowTicks, freq, CancellationToken.None);
        Check.True(!wipedWhilePeerAlive, "Dead leader must NOT be kicked after 10s while teammate is still alive");
        Check.Equal(LocalDungeonPhase.Ready, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.True(fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Death is not null, "Leader stays dead/spectating inside dungeon");
        Check.True(fx.Sent[0].All(f => !(f.Class == 0 && f.Opcode is 23 or 24)), "Dead leader must not receive N23/N24 town return");

        // 1b) 超过 10 秒后迟到的 C41 复活币请求：仅回 ACK 41 拒绝，绝不能触发单人 goto default 把队长踢回城！
        fx.ClearAll();
        byte[] c41Body = new PacketWriter(2).U16(fx.Characters[0].Id).Bytes();
        var lateC41 = await fx.SendAsync(0, 41, c41Body, seq++);
        Check.Equal("LocalRevivalRejected", lateC41.Outcome);
        Check.Equal(LocalDungeonPhase.Ready, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.True(fx.Sent[0].Any(f => f.Class == 1 && f.Opcode == 41 && f.Body[0] == 0), "Late C41 must return ACK 41 rejected");
        Check.True(fx.Sent[0].All(f => !(f.Class == 0 && f.Opcode is 23 or 24)), "Late C41 must not kick dead leader to town");

        // 2) 队长继续观战，活着的队员 C45 切入 Boss 房 (1,0) -> 队长也同步切入 (1,0) 并收到 N29！
        fx.ClearAll();
        byte[] c45 = new byte[Client110DungeonPackets.MoveRoomRequestBytes];
        c45[0] = 1;
        c45[1] = 0;
        await fx.SendAsync(1, 45, c45, seq++);
        Check.Equal((byte)1, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Room!.X);
        Check.True(fx.Sent[0].Any(f => f.Class == 0 && f.Opcode == 29), "Dead spectating leader must follow alive teammate's C45 room move");

        // 3) 活着的队员独自击杀 Boss (C39) -> 阵亡观战中的队长同步通关、收到 N31 + N2260 + N2324，并顺利走完 C117/C2045/C72/C35 领奖！
        ushort bossActor = LocalDungeonNavigation.SceneActorBase(fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!);
        byte[] killBoss = new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes)
            .U32(bossActor).U16(fx.Characters[1].Id)
            .U64(0).U32(0).U64(0).U32(0).U8(0).Raw(new byte[39])
            .Bytes();
        fx.ClearAll();
        await fx.SendAsync(1, 39, killBoss, seq++);
        Check.True(fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.DungeonCleared, "Spectating dead leader must mirror DungeonCleared=true");
        Check.True(fx.Sent[0].Any(f => f.Class == 0 && f.Opcode == 31), "Spectating dead leader must receive N31");
        Check.True(fx.Sent[0].Any(f => f.Class == 0 && f.Opcode == 2260), "Spectating dead leader must receive N2260");

        byte[] c35 = new PacketWriter(7).U16(562).U16(234).U8(5).U16(100).Bytes();
        for (int i = 0; i < 2; i++)
        {
            byte[] c117 = new byte[Client110DungeonPackets.BossConfirmationRequestBytes];
            BinaryPrimitives.WriteUInt16LittleEndian(c117.AsSpan(0, 2), fx.Characters[1].Id);
            BinaryPrimitives.WriteUInt16LittleEndian(c117.AsSpan(2, 2), bossActor);
            await fx.SendAsync(i, 117, c117, seq++);
            await fx.SendAsync(i, 2045, BuildC2045((uint)Client110LegionType.DimensionCloister, 1, 0), seq++);
            await fx.SendAsync(i, 72, [1, 2, 1], seq++);
            await fx.SendAsync(i, 35, c35, seq++);
            Check.Equal(LocalDungeonPhase.Idle, fx.Sessions[i].Snapshot.Get<LocalDungeonState>()!.Phase);
        }

        // 4) 第二局：全队团灭测试（仅队长满 10s + 队员未满 10s 时不退；全员均满 10s 时双端同步退回准备区！）
        await fx.SendAsync(0, 2079, BuildC2046OrC2079(2u, cardId), seq++);
        await fx.SendAsync(0, 2044, BuildC2044((uint)Client110LegionType.DimensionCloister, 0), seq++);
        for (int i = 0; i < 2; i++)
            await fx.SendAsync(i, 37, new byte[8], seq++);

        await fx.SendAsync(0, 40, c40Body, seq++);
        await fx.SendAsync(1, 40, c40Body, seq++);
        var run2Leader = fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!;
        var run2Follower = fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!;
        Check.Equal(run2Leader.RunId, run2Follower.RunId);
        nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();

        // 队长已死 15s，队员刚死 3s -> 必须继续等待队员倒计时，绝不提前团灭！
        await fx.Sessions[0].SubmitAsync(new SeedStateCommand(run2Leader with { Death = run2Leader.Death! with { Started = nowTicks - 15 * freq } }));
        await fx.Sessions[1].SubmitAsync(new SeedStateCommand(run2Follower with { Death = run2Follower.Death! with { Started = nowTicks - 3 * freq } }));
        Check.True(!await LocalDeathLifecycle.TryExpireSharedPartyDeathAsync(fx.PartyWorld, fx.Contexts[0], run2Leader.RunId, nowTicks, freq, CancellationToken.None),
            "Must wait until the last dead teammate's 10s revival window also expires");
        Check.Equal(LocalDungeonPhase.Ready, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.Equal(LocalDungeonPhase.Ready, fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!.Phase);

        // 队员也满 12s -> 全员阵亡且全部到期 -> 双端同步团灭回城！
        await fx.Sessions[1].SubmitAsync(new SeedStateCommand(run2Follower with { Death = run2Follower.Death! with { Started = nowTicks - 12 * freq } }));
        fx.ClearAll();
        bool hasPeers2 = LocalDeathLifecycle.HasSharedPartyRunPeers(fx.PartyWorld, fx.Contexts[0], run2Leader.RunId);
        bool wipedAll = await LocalDeathLifecycle.TryExpireSharedPartyDeathAsync(fx.PartyWorld, fx.Contexts[0], run2Leader.RunId, nowTicks, freq, CancellationToken.None);
        var s0 = fx.Sessions[0].Snapshot.Get<LocalDungeonState>();
        var s1 = fx.Sessions[1].Snapshot.Get<LocalDungeonState>();
        Check.True(wipedAll,
            $"Full party wipe must return entire party (hasPeers2={hasPeers2}, r0={run2Leader.RunId}, r1={run2Follower.RunId}, " +
            $"p0={s0?.Phase}, p1={s1?.Phase}, d0={s0?.Death?.Started}, d1={s1?.Death?.Started}, now={nowTicks}, due0={(s0 is not null && LocalRevivalRules.Due(s0, nowTicks, freq))}, due1={(s1 is not null && LocalRevivalRules.Due(s1, nowTicks, freq))})");
        for (int i = 0; i < 2; i++)
        {
            Check.Equal(LocalDungeonPhase.Idle, fx.Sessions[i].Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.True(fx.Sent[i].Any(f => f.Class == 0 && f.Opcode == 23), $"Member {i} must receive N23 Area on full wipe");
            Check.True(fx.Sent[i].Any(f => f.Class == 0 && f.Opcode == 24), $"Member {i} must receive N24 Town on full wipe");
        }
    }

    // -------------------------------------------------------------------------
    // Case 27: 幽暗岛二图(100003432 紫海) [arcade scroll move map] 卷轴切房重放回归：
    //   1) (0,0) 100010102 -> (1,0) 100010103 过门后处于 Loading 态，期间连续重发 6 次同坐标 C45(1,0)
    //      必须保持 Loading 并全部返回 RoomReplay (ACK45=[1])，绝不可抢跑提交 Loaded 导致 ACK45 拒绝；
    //   2) 随后客户端发来真正的 C37 时，必须走完整 Loaded（非 LoadReplay）并下发 N37/N30/N120/N36/N3；
    //   3) 正常击杀 (1,0) Boss 109016118 结算通关并推进到三图；
    //   4) 兼容验证：Loading 态收到跨坐标 C45(1,0) 仍可自动推进 Loaded 并完成切房。
    // -------------------------------------------------------------------------
    private static async Task DuskyIslandArcadeScrollMoveReplayPreservesLoadingUntilRealC37()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        uint purpleSeaId = catalog.DuskyIsland.Bosses[1].DungeonId; // 100003432
        var startRoom = new LocalDungeonRoom(0, 0, 100010102u, [], 0x0F);
        var boss = new LocalDungeonMonster(109016118u, 140, Type: 3, BlocksRoom: true);
        var bossRoom = new LocalDungeonRoom(1, 0, 100010103u, [boss], 0x0F);
        var def = new LocalDungeonDefinition(purpleSeaId, 1, 0, 1, 0, startRoom)
        {
            Rooms = [startRoom, bossRoom],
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
        var dungeons = new Dictionary<(int Gate, uint Id), LocalDungeonDefinition>
        {
            [(359, purpleSeaId)] = def
        };
        uint[] rewardIds = [10350666u, 10350667u, 10350728u, 10327283u, 10327281u];

        await using var fx = await MultiPlayerLegionFixture.CreateAsync(
            memberCount: 1,
            channelId: catalog.DuskyIsland.ChannelType,
            townId: catalog.DuskyIsland.TownId,
            initialArea: 1,
            dungeons: dungeons,
            rewardTemplateIds: rewardIds);

        ushort seq = 1;
        // 1) 开战 -> 选二图卡片 -> C2044 直接进二图 100003432 (0,0) -> C37 就绪
        byte[] c2042 = new PacketWriter(17).Raw(new byte[EmbeddedHeaderBytes]).U32((uint)Client110LegionType.DuskyIsland).Bytes();
        Check.Equal("Client110LegionStarted", (await fx.SendAsync(0, 2042, c2042, seq++)).Outcome);
        byte[] c2142 = new PacketWriter(19).Raw(new byte[EmbeddedHeaderBytes]).U32(2u).U16(7).Bytes();
        Check.Equal("Client110DuskyOperSelected", (await fx.SendAsync(0, 2142, c2142, seq++)).Outcome);
        Check.Equal("Client110LegionEnterAccepted", (await fx.SendAsync(0, 2044, BuildC2044((uint)Client110LegionType.DuskyIsland, 1), seq++)).Outcome);
        Check.Equal(LocalDungeonPhase.Loading, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.Equal("LocalDungeonLoaded", (await fx.SendAsync(0, 37, new byte[8], seq++)).Outcome);
        Check.Equal(LocalDungeonPhase.Ready, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Phase);

        // 2) 发第 1 个 C45(1,0)：进入 (1,0) Boss 房 100010103，状态切为 Loading
        byte[] c45ToBoss = new byte[Client110DungeonPackets.MoveRoomRequestBytes];
        c45ToBoss[0] = 1; // X=1
        c45ToBoss[1] = 0; // Y=0
        c45ToBoss[10] = 0; // Layer=false
        fx.ClearAll();
        var firstMove = await fx.SendAsync(0, 45, c45ToBoss, seq++);
        Check.Equal("LocalDungeonRoomStarted", firstMove.Outcome);
        var stateAfterFirst = fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!;
        Check.Equal(LocalDungeonPhase.Loading, stateAfterFirst.Phase);
        Check.Equal((byte)1, stateAfterFirst.Room!.X);
        Check.Equal((byte)0, stateAfterFirst.Room!.Y);
        Check.True(fx.Sent[0].Any(f => f.Class == 0 && f.Opcode == 29), "First C45(1,0) must emit N29");

        // 3) 模拟 [arcade scroll move map] 400ms 卷轴动画期间每 50ms 连续重发 6 次同坐标 C45(1,0)
        for (int replay = 0; replay < 6; replay++)
        {
            fx.ClearAll();
            var replayResult = await fx.SendAsync(0, 45, c45ToBoss, seq++);
            Check.Equal("LocalDungeonRoomReplay", replayResult.Outcome);
            Check.Equal(LocalDungeonPhase.Loading, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Phase);
            var ack45 = fx.Sent[0].Single(f => f.Class == 1 && f.Opcode == 45);
            Check.True(ack45.Body.Length == 1 && ack45.Body[0] == 1,
                $"Replay #{replay + 1} must return ACK45 [1], got [{string.Join(",", ack45.Body)}]");
        }

        // 4) 卷轴动画结束后客户端发来真正的 C37：必须走完整 Loaded 并下发 N30 开战解冻！
        fx.ClearAll();
        var loadedResult = await fx.SendAsync(0, 37, new byte[8], seq++);
        Check.Equal("LocalDungeonLoaded", loadedResult.Outcome);
        Check.Equal(LocalDungeonPhase.Ready, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.True(fx.Sent[0].Any(f => f.Class == 1 && f.Opcode == 37), "Real C37 must return ACK37");
        Check.True(fx.Sent[0].Any(f => f.Class == 0 && f.Opcode == 37), "Real C37 must emit N37");
        Check.True(fx.Sent[0].Any(f => f.Class == 0 && f.Opcode == 30), "Real C37 must emit N30 to unfreeze room");
        Check.True(fx.Sent[0].Any(f => f.Class == 0 && f.Opcode == 120), "Real C37 must emit N120");
        Check.True(fx.Sent[0].Any(f => f.Class == 0 && f.Opcode == 36), "Real C37 must emit N36");
        Check.True(fx.Sent[0].Any(f => f.Class == 0 && f.Opcode == 3), "Real C37 must emit N3");

        // 5) 正常击杀 (1,0) Boss 109016118 结算通关并推进到三图
        var readyRun = fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!;
        ushort bossActor = LocalDungeonNavigation.SceneActorBase(readyRun);
        byte[] c39 = new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes)
            .U32(bossActor).U16(fx.Characters[0].Id)
            .U64(0).U32(0).U64(0).U32(0).U8(0).Raw(new byte[39])
            .Bytes();
        fx.ClearAll();
        await fx.SendAsync(0, 39, c39, seq++);
        Check.True(fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.DungeonCleared, "Killing 109016118 must clear Dusky phase-2");
        var n2468 = fx.Sent[0].Last(f => f.Class == 0 && f.Opcode == 2468);
        Check.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(n2468.Body.AsSpan(0x0b, 4)));

        // 6) 跨坐标乱序 C45 兼容回归：重新进图后在 (0,0) Loading 态未先发 C37 直接发 C45(1,0)，仍可自动推进 Loaded 并进入 (1,0)
        await fx.SendAsync(0, 72, [1, 2, 1], seq++);
        await fx.SendAsync(0, 2142, c2142, seq++);
        Check.Equal("Client110LegionEnterAccepted", (await fx.SendAsync(0, 2044, BuildC2044((uint)Client110LegionType.DuskyIsland, 1), seq++)).Outcome);
        Check.Equal(LocalDungeonPhase.Loading, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Phase);
        var crossRoomMove = await fx.SendAsync(0, 45, c45ToBoss, seq++);
        Check.Equal("LocalDungeonRoomStarted", crossRoomMove.Outcome);
        Check.Equal((byte)1, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Room!.X);
    }

    // -------------------------------------------------------------------------
    // Case 28: 机械崛起：开战方案 B 全机制回归
    //   1) C1645 播完/跳过胜利影片自动传回等待区 (161, 2) + 先推 N2292 再推 N2290(state=5) 打开 0x229 翻牌窗；
    //   2) 通关后误点 ESC 返回城镇发 C42 同样保留 state=5 与 N2292 并修正落点至 (161, 2)；
    //   3) 迷宫三龙女(Named)/暴龙王兵团(Brute)/隐藏目标(Hidden)/地域能量(0..3)/士气槽/复活币(+1)联动；
    //   4) 复活币扣减与耗尽拒绝(C41) + 击杀三龙自动复活阵亡队友(N32)；
    //   5) 中途撤退进度继承(重进后已杀龙房保留，杀剩 2 龙即通关) + 递增冷却 30s/60s 拦截；
    //   6) 严格模式周奖励已领后第二轮 N2292 NoRewardFlag=1 防重发 + 2100s 超时失败(state=5, subState=2)。
    // -------------------------------------------------------------------------
    private static async Task PreBakalPlanBFlipRewardRetreatInheritCooldownReviveTimeoutAndMazeMechanics()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        uint preBakalId = catalog.PreBakal.DungeonId; // 100003219
        var store = new InMemoryRewardMailStore();
        var templates = new MutableRewardTemplates();
        foreach (uint itemId in new[]
        {
            catalog.PreBakal.ClearRewardBoxItemId,
            10336285u,
            catalog.PreBakal.ClearRewardMaterialItemId,
            10327283u
        })
        {
            templates.Add(new LocalItemTemplate(itemId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        }
        foreach (uint eqId in catalog.EquipmentRewards.FixedEpics.Concat(catalog.EquipmentRewards.CustomEpics).Concat(catalog.EquipmentRewards.BakalFusions).Distinct())
        {
            templates.Add(new LocalItemTemplate(eqId, LocalItemKind.Equipment, 9, 64, 13, 1, 35, 105, 0xFFFF, SampleHash));
        }

        // 构造含大本营(0,3)、走廊(1..3,3)、邪龙女(1,2)、邪龙隐藏格(2,2)、邪龙(2,1)、冰龙(5,3)、狂龙(2,5) 的完整迷宫
        var rooms = new List<LocalDungeonRoom>
        {
            new(0, 3, 100007870u, [], 15),
            new(1, 3, 100007871u, [], 15),
            new(2, 3, 100007872u, [], 15),
            new(1, 2, 100007903u, [new LocalDungeonMonster(109015115u, 140, Type: 2, BlocksRoom: true)], 15), // 邪龙域 Swan (1,2)
            new(2, 2, 100007896u, [new LocalDungeonMonster(109015120u, 140, Type: 0, BlocksRoom: true)], 15), // 普通小怪，装置须动态出生
            new(2, 1, 100007900u, [new LocalDungeonMonster(109014950u, 140, Type: 3, BlocksRoom: true)], 15), // 邪龙
            new(3, 3, 100007873u, [], 15),
            new(4, 3, 100007875u, [], 15),
            new(5, 3, 100007882u, [new LocalDungeonMonster(109015353u, 140, Type: 3, BlocksRoom: true)], 15), // 冰龙
            new(2, 4, 100007886u, [], 15),
            new(2, 5, 100007891u, [new LocalDungeonMonster(109015103u, 140, Type: 3, BlocksRoom: true)], 15), // 狂龙
            new(6, 6, 100007904u, [], 1)
        };
        var preBakalDef = new LocalDungeonDefinition(preBakalId, 1, 0, 6, 6, rooms[0])
        {
            Rooms = [.. rooms],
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

        var towns = new GateFreeSpecialTownRoutes();
        var dungeons = new MapDungeonCatalog(new Dictionary<(int Gate, uint Id), LocalDungeonDefinition> { [(339, preBakalId)] = preBakalDef });
        var quests = new EmptyQuestCatalog();

        ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
        chain = new LocalAssetsExecutor(store, chain, templates);
        chain = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, chain);
        chain = new LocalMailboxPresentationExecutor(chain);
        chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
        chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
        chain = new LocalRevivalExecutor(store, chain);
        chain = new LocalDungeonSettlementExecutor(store, store, chain);
        chain = new PartyAuthorityChainExecutor(store, chain);
        chain = new SeedChainExecutor(chain);

        DateTimeOffset nowUtc = new(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
        await using var partyWorld = new LocalPartyWorld();
        await using var session = new GameSession(88, chain);
        // 故意从招募区 (161, 1) 启动，验证通关回城仍强制落回等待区 (161, 2) 以满足 DNF.exe 0xe1a320！
        var baseChar = MakeTestCharacter(level: 110, town: 161, area: 1);
        var character = baseChar with { Stats = new LocalCharacterStats(baseChar.Stats.Values.SetItem("fame", 40_000L)) };
        var initAssets = new LocalAssetsSnapshot(session.Id, 1, character.Id, character.Revision, []) { Gold = 50_000, Coin = 10 };
        var initAccount = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, session.Id, 1, LocalEntryPhase.Selected, [character], character);
        var initChannel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(161, 1, 1097, 220, 0))
        {
            SpecialChannelId = catalog.PreBakal.ChannelType,
            PendingPlacement = false
        };
        store.Seed(initAccount, initAssets);
        await session.SubmitAsync(new SeedStateCommand(initAccount, initAssets, initChannel));

        var outbound = new List<WirePacket>();
        var context = new RouteContext(session, (raw, _) =>
        {
            outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = catalog.PreBakal.ChannelType,
            Client110Bridge = true,
            NativePartyNotices = true,
            NativeChannelInformation = true,
            TrySendBatch = (frames, guard) =>
            {
                if (!guard()) return false;
                foreach (var raw in frames)
                    outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return true;
            }
        };

        var entryModule = new LocalEntryModule(store, [], () => 28019, null);
        var dungeonRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        var legionRoutes = Client110LegionPreBakalModule.Routes(
            dungeonRoutes,
            catalog,
            strictGates: true,
            rewardGranter: null,
            clock: () => nowUtc,
            itemTemplates: templates);
        var routeMap = legionRoutes
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);
        var partyModule = new LocalPartyModule(partyWorld);

        async Task<List<WirePacket>> SendAsync(ushort opcode, byte[] body, ushort seq)
        {
            outbound.Clear();
            var pkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, body);
            routeMap.TryGetValue(opcode, out var inner);
            await partyModule.HandleAsync(pkt, inner, context, CancellationToken.None);
            return outbound.ToList();
        }

        ushort seq = 1;
        byte[] enter16 = new PacketWriter(25).U32(preBakalId).U8(0).U16(0).U8(0).U8(0).U16(0).U32(0).U8(0).U32(0).U8(0).U32(0).Bytes();
        byte[] c12 = new PacketWriter(22).U8(0).U8(1).U8(4).U32(0).U8(5).U16(0).U8(0).U8(17).U16(0).U32(0xFFFFFFFFu).Bytes();
        await SendAsync(12, c12, seq++);

        // 1) 严格模式 C2064 开战：验证初始复活币=1、地域能量=[0,1,1]、3 龙域外围安全格刷出 Named(1..3) 与 Brute(1..3)
        var startFrames = await SendAsync(2064, [], seq++);
        var n2290Start = startFrames.Single(f => f.Class == 0 && f.Opcode == 2290).Body;
        var n2291Start = startFrames.Single(f => f.Class == 0 && f.Opcode == 2291).Body;
        Check.Equal((byte)0, n2290Start[0xf2]); // usedCoins=0
        Check.Equal((byte)1, n2290Start[0xf3]); // maxCoins=1 (PVF [coin limit] 1)
        Check.Equal((byte)1, n2290Start[0x10 + (2 * 7 + 1) * 4 + 1]); // (1,2) NamedId=1
        Check.Equal((byte)1, n2290Start[0x10 + (1 * 7 + 3) * 4 + 2]); // (3,1) BruteId=1
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n2291Start.AsSpan(0, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n2291Start.AsSpan(4, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n2291Start.AsSpan(8, 4)));

        // 进图
        await SendAsync(15, new PacketWriter(4).U32(preBakalId).Bytes(), seq++);
        await SendAsync(16, enter16, seq++);
        await SendAsync(37, new byte[8], seq++);

        async Task<List<WirePacket>> MoveToAsync(byte x, byte y)
        {
            byte[] move118 = new byte[118];
            move118[0] = x;
            move118[1] = y;
            var mv = await SendAsync(45, move118, seq++);
            Check.True(mv.Any(f => f.Class == 1 && f.Opcode == 45 && f.Body[0] == 1), $"Move to ({x},{y}) must succeed");
            await SendAsync(37, new byte[8], seq++);
            return mv;
        }

        async Task<List<WirePacket>> KillFirstAsync(uint code = 0)
        {
            var activeRun = session.Snapshot.Get<LocalDungeonState>()!;
            ushort actor = LocalDungeonNavigation.SceneActorBase(activeRun);
            if (code != 0)
                actor = checked((ushort)(actor + activeRun.Room!.Monsters.IndexOf(activeRun.Room.Monsters.Single(m => m.Code == code))));
            byte[] kill = new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes)
                .U32(actor).U16(character.Id)
                .U64(0).U32(0).U64(0).U32(0).U8(0).Raw(new byte[39])
                .Bytes();
            return await SendAsync(39, kill, seq++);
        }

        // 2) 切房 -> 暴龙王兵团游荡；击杀邪龙女 (1,2) -> 清零邪龙地域能量并刷出隐藏目标 HiddenId=1；
        //    击杀隐藏目标 (2,2) -> 士气槽+1、复活币上限 1->2！
        await MoveToAsync(1, 3);
        await MoveToAsync(1, 2);
        var namedKill = await KillFirstAsync();
        var n2290AfterNamed = namedKill.Single(f => f.Class == 0 && f.Opcode == 2290).Body;
        Check.Equal((byte)1, n2290AfterNamed[0x10 + (2 * 7 + 2) * 4 + 3]); // (2,2) 刷出 HiddenId=1

        var deviceMove = await MoveToAsync(2, 2);
        var hiddenRun = session.Snapshot.Get<LocalDungeonState>()!;
        var device = hiddenRun.Room!.Monsters.Single(m => m.Code == 109015128u);
        Check.Equal((uint?)10001u, device.NativeSpawnIndex);
        Check.Equal((byte)140, device.Level);
        Check.True(device.BlocksRoom && !device.Dummy, "Hidden device must be an actual blocking generated actor");
        var hiddenN29 = deviceMove.Single(f => f.Class == 0 && f.Opcode == 29).Body;
        int deviceRow = 37 + 22 * hiddenRun.Room.Monsters.IndexOf(device);
        Check.Equal(10001u, BinaryPrimitives.ReadUInt32LittleEndian(hiddenN29.AsSpan(deviceRow + 2, 4)));
        Check.Equal(device.Code, BinaryPrimitives.ReadUInt32LittleEndian(hiddenN29.AsSpan(deviceRow + 8, 4)));
        Check.Equal(100u, BinaryPrimitives.ReadUInt32LittleEndian(hiddenN29.AsSpan(deviceRow + 17, 4)));
        var trashKill = await KillFirstAsync();
        Check.True(!session.Snapshot.Get<LocalDungeonState>()!.ClearedRooms.Contains((2, 2)), "Trash alone cannot clear the device room");
        Check.True(!trashKill.Any(f => f.Class == 0 && f.Opcode == 2290), "Trash cannot change the hidden objective");
        var deviceSync = await SendAsync(37, new byte[8], seq++);
        var beforeDevice2290 = deviceSync.Single(f => f.Class == 0 && f.Opcode == 2290).Body;
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(beforeDevice2290.AsSpan(12, 4)));
        Check.Equal((byte)1, beforeDevice2290[0xf3]);
        var hiddenKill = await KillFirstAsync(109015128u);
        var n2290AfterHidden = hiddenKill.Single(f => f.Class == 0 && f.Opcode == 2290).Body;
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n2290AfterHidden.AsSpan(12, 4))); // MoraleGauge = 1
        Check.Equal((byte)2, n2290AfterHidden[0xf3]); // maxCoins 1 -> 2!

        // 3) 阵亡 + C41 复活扣减 2 枚复活币 -> 用尽后第 3 次 C41 被拒，且阵亡态发无效 C39 绝不能空手击杀邪龙！
        await MoveToAsync(2, 1);
        byte[] c40Dead = new PacketWriter(6).U16(100).U16(200).U16(0).Bytes();
        byte[] c41Revive = new PacketWriter(2).U16(character.Id).Bytes();
        for (int r = 1; r <= 2; r++)
        {
            await SendAsync(40, c40Dead, seq++);
            var revFrames = await SendAsync(41, c41Revive, seq++);
            var revN2290 = revFrames.Single(f => f.Class == 0 && f.Opcode == 2290).Body;
            Check.Equal((byte)r, revN2290[0xf2]); // usedCoins 递增
        }
        await SendAsync(40, c40Dead, seq++);
        var exhaustedFrames = await SendAsync(41, c41Revive, seq++);
        Check.True(exhaustedFrames.Any(f => f.Class == 1 && f.Opcode == 41 && f.Body.Length > 0 && f.Body[0] == 0),
            "Exhausted Pre-Bakal revive coins must reject C41");
        await KillFirstAsync();
        Check.True(!session.Snapshot.Get<LocalDungeonState>()!.ClearedRooms.Contains((2, 1)),
            "Dead player C39 no-op must NOT falsely mark dragon killed");

        // 4) 用阶段复活(C2058)起身后击杀第 1 条龙邪龙 (2,1) -> 同步清空 3x3 邪龙域；
        //    然后未通关中途 C42 撤退 + C35 城镇确认：保留邪龙已击杀进度，施加 30s 冷却；冷却期内 C16 进图被拒；31s 后重进自动继承 (2,1)！
        await session.SubmitAsync(new LocalPhaseRevivalCommand(character.Id));
        var dragon1Frames = await KillFirstAsync();
        Check.True(session.Snapshot.Get<LocalDungeonState>()!.ClearedRooms.Contains((2, 1)), "Dragon 1 (2,1) must be cleared");
        Check.True(session.Snapshot.Get<LocalDungeonState>()!.ClearedRooms.Contains((1, 0)), "Killing dragon 1 must sync entire 3x3 z-zone into ClearedRooms");

        byte[] c35 = new PacketWriter(7).U16(800).U16(220).U8(5).U16(100).Bytes();
        var retreatFrames = await SendAsync(42, [], seq++);
        var n2290Retreat = retreatFrames.Single(f => f.Class == 0 && f.Opcode == 2290).Body;
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(n2290Retreat.AsSpan(0, 4))); // 保持 state=2 进行中
        uint cdEnd = BinaryPrimitives.ReadUInt32LittleEndian(n2290Retreat.AsSpan(0xf8, 4));
        Check.Equal((uint)(nowUtc.ToUnixTimeSeconds() + 30), cdEnd);
        await SendAsync(35, c35, seq++);

        await SendAsync(15, new PacketWriter(4).U32(preBakalId).Bytes(), seq++);
        var cdRejected = await SendAsync(16, enter16, seq++);
        Check.True(cdRejected.Any(f => f.Class == 1 && f.Opcode == 16 && f.Body[0] == 0), "Re-entering during 30s cooldown must be rejected");

        nowUtc = nowUtc.AddSeconds(31);
        await SendAsync(15, new PacketWriter(4).U32(preBakalId).Bytes(), seq++);
        await SendAsync(16, enter16, seq++);
        await SendAsync(37, new byte[8], seq++);
        Check.True(session.Snapshot.Get<LocalDungeonState>()!.ClearedRooms.Contains((2, 1)),
            "Re-entered Pre-Bakal run must inherit previously killed dragon room (2,1)");

        // 6) 只杀剩下 2 条龙（冰龙 5,3 与狂龙 2,5），因继承了 (2,1) 立刻通关触发 state=3 + N2292！
        await MoveToAsync(1, 3);
        await MoveToAsync(2, 3);
        await MoveToAsync(3, 3);
        await MoveToAsync(4, 3);
        await MoveToAsync(5, 3);
        await KillFirstAsync();
        Check.True(!session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared, "2/3 dragons total must not clear yet");

        await MoveToAsync(4, 3);
        await MoveToAsync(3, 3);
        await MoveToAsync(2, 3);
        await MoveToAsync(2, 4);
        await MoveToAsync(2, 5);
        var finalKillFrames = await KillFirstAsync();
        Check.True(session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared, "3rd dragon after retreat-reenter must trigger DungeonCleared!");
        Check.True(finalKillFrames.Any(f => f.Class == 0 && f.Opcode == 2292), "Clear must emit N2292");

        // 7) 关键核心验证：播完/跳过胜利影片仅发 C1645(1)（不发 C72！）：
        //    服务端必须自动先推 N2292、再推 N2290(state=5, subState=1)，并自动把角色从副本传回等待区 Area/Town(161, 2)！
        var c1645Frames = await SendAsync(1645, [1], seq++);
        int idx2292 = c1645Frames.FindIndex(f => f.Class == 0 && f.Opcode == 2292);
        int idx2290 = c1645Frames.FindIndex(f => f.Class == 0 && f.Opcode == 2290);
        int idxArea = c1645Frames.FindIndex(f => f.Class == 0 && f.Opcode == LocalEntryPackets.AreaOpcode);
        int idxTown = c1645Frames.FindIndex(f => f.Class == 0 && f.Opcode == LocalEntryPackets.TownOpcode);
        Check.True(idx2292 >= 0 && idx2290 > idx2292 && idxArea > idx2290 && idxTown > idxArea,
            $"C1645 must emit N2292 -> N2290(5) -> Area(161,2) -> Town(161,2), indices=({idx2292},{idx2290},{idxArea},{idxTown})");
        var reward2290 = c1645Frames[idx2290].Body;
        Check.Equal(5u, BinaryPrimitives.ReadUInt32LittleEndian(reward2290.AsSpan(0, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(reward2290.AsSpan(4, 4)));
        Check.Equal(LocalDungeonPhase.Idle, session.Snapshot.Get<LocalDungeonState>()!.Phase);
        // 核验 Area 包（U16 id + U32 town + U32 area）落点强制为等待区 (Town=161, Area=2) 以满足 DNF.exe 0xe1a320
        Check.Equal(161u, BinaryPrimitives.ReadUInt32LittleEndian(c1645Frames[idxArea].Body.AsSpan(2, 4)));
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(c1645Frames[idxArea].Body.AsSpan(6, 4)));

        // 回城 C35 必须保留 state=5（绝不清零）并把奖励邮件安全投递入包
        await SendAsync(35, c35, seq++);
        Check.Equal(88u, LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Template.TemplateId == catalog.PreBakal.ClearRewardBoxItemId).Count);

        // 8) 第二轮（本周第 2 次入场）：验证通关后玩家直接点 ESC 发 C42 返回城镇依然保留 state=5 + 等待区 (161,2)，
        //    且因本周奖励已领，N2292 NoRewardFlag == 1 不重复发奖！
        await SendAsync(2064, [], seq++);
        await SendAsync(15, new PacketWriter(4).U32(preBakalId).Bytes(), seq++);
        await SendAsync(16, enter16, seq++);
        await SendAsync(37, new byte[8], seq++);
        await MoveToAsync(1, 3);
        await MoveToAsync(2, 3);
        await MoveToAsync(2, 2);
        await KillFirstAsync();
        await MoveToAsync(2, 1);
        await KillFirstAsync();
        await MoveToAsync(2, 2);
        await MoveToAsync(2, 3);
        await MoveToAsync(3, 3);
        await MoveToAsync(4, 3);
        await MoveToAsync(5, 3);
        await KillFirstAsync();
        await MoveToAsync(4, 3);
        await MoveToAsync(3, 3);
        await MoveToAsync(2, 3);
        await MoveToAsync(2, 4);
        await MoveToAsync(2, 5);
        var round2Clear = await KillFirstAsync();
        var round2N2292 = round2Clear.Single(f => f.Class == 0 && f.Opcode == 2292).Body;
        Check.Equal((byte)1, round2N2292[6]); // member[0].NoRewardFlag == 1 (周奖励次数耗尽)

        var c42AfterClear = await SendAsync(42, [], seq++);
        var n2290AfterC42 = c42AfterClear.Last(f => f.Class == 0 && f.Opcode == 2290).Body;
        Check.Equal(5u, BinaryPrimitives.ReadUInt32LittleEndian(n2290AfterC42.AsSpan(0, 4))); // C42 绝不可清回 0！
        Check.True(c42AfterClear.Any(f => f.Class == 0 && f.Opcode == LocalEntryPackets.AreaOpcode
            && f.Body.Length >= 10
            && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(2, 4)) == 161u
            && BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(6, 4)) == 2u),
            "Post-clear C42 must still place player at waiting area (161, 2)");
        await SendAsync(35, c35, seq++);
        // 背包印章仍为 88（未重复发奖）
        Check.Equal(88u, LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Template.TemplateId == catalog.PreBakal.ClearRewardBoxItemId).Count);

        // 9) 第三轮：35 分钟（2100s）超时失败态 -> N2290(state=5, subState=2) + 自动传回等待区 (161, 2)
        await SendAsync(2064, [], seq++);
        await SendAsync(15, new PacketWriter(4).U32(preBakalId).Bytes(), seq++);
        await SendAsync(16, enter16, seq++);
        await SendAsync(37, new byte[8], seq++);
        nowUtc = nowUtc.AddSeconds(2101);
        byte[] moveStep = new byte[118];
        moveStep[0] = 1;
        moveStep[1] = 3;
        var timeoutFrames = await SendAsync(45, moveStep, seq++);
        var timeout2290 = timeoutFrames.Single(f => f.Class == 0 && f.Opcode == 2290).Body;
        Check.Equal(5u, BinaryPrimitives.ReadUInt32LittleEndian(timeout2290.AsSpan(0, 4)));
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(timeout2290.AsSpan(4, 4))); // subState=2 (Failure)
        Check.Equal(LocalDungeonPhase.Idle, session.Snapshot.Get<LocalDungeonState>()!.Phase);
    }

    // -------------------------------------------------------------------------
    // Case 29: 机械崛起：开战 C2064 两阶段倒计时（state=1 播 m_start_text.ani）
    //          到期后自动推 state=2 + 服务端直接传送进 100003219，无需二次点 NPC
    // -------------------------------------------------------------------------
    private static async Task PreBakalCountdownState1AutoTeleportsIntoDungeon()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        uint preBakalId = catalog.PreBakal.DungeonId;
        var store = new InMemoryRewardMailStore();
        var templates = new MutableRewardTemplates();

        var rooms = new List<LocalDungeonRoom>
        {
            new(0, 3, 100007870u, [], 15),
            new(2, 1, 100007900u, [new LocalDungeonMonster(109014950u, 140, Type: 3, BlocksRoom: true)], 15),
            new(5, 3, 100007882u, [new LocalDungeonMonster(109015353u, 140, Type: 3, BlocksRoom: true)], 15),
            new(2, 5, 100007891u, [new LocalDungeonMonster(109015103u, 140, Type: 3, BlocksRoom: true)], 15),
            new(6, 6, 100007904u, [], 1)
        };
        var preBakalDef = new LocalDungeonDefinition(preBakalId, 1, 0, 6, 6, rooms[0])
        {
            Rooms = [.. rooms],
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

        var towns = new GateFreeSpecialTownRoutes();
        var dungeons = new MapDungeonCatalog(new Dictionary<(int Gate, uint Id), LocalDungeonDefinition> { [(339, preBakalId)] = preBakalDef });
        var quests = new EmptyQuestCatalog();

        ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
        chain = new LocalAssetsExecutor(store, chain, templates);
        chain = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, chain);
        chain = new LocalMailboxPresentationExecutor(chain);
        chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
        chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
        chain = new LocalRevivalExecutor(store, chain);
        chain = new LocalDungeonSettlementExecutor(store, store, chain);
        chain = new PartyAuthorityChainExecutor(store, chain);
        chain = new SeedChainExecutor(chain);

        await using var partyWorld = new LocalPartyWorld();
        await using var session = new GameSession(92, chain);
        // 模拟真实满配角色（穿戴宠物 + 宠物栏多只宠物），确保倒计时结束自动进图时捕获帧数 > 32，
        // 真实复现生产 TcpServer.TryQueueBatchCore 单批 32 帧硬上限并验证 TrySendBatchChunked 分块推送！
        var petTemplate = new LocalSpecialTemplate(
            TemplateId: 490001001u,
            Kind: LocalSpecialItemKind.Pet,
            WornSlot: 26,
            MaximumDurability: 0,
            MinimumLevel: 1,
            UsableJobs: 0xFFFF,
            ResourceHash: SampleHash);
        var petItems = ImmutableArray.CreateBuilder<LocalSpecialAsset>(27);
        var emptyCore153 = ImmutableArray.Create(new byte[153]);
        var emptyAttrs = new LocalItemAttributes(0, 0, 0, 0, 0, 0, 0, 0, 0);
        petItems.Add(new LocalSpecialAsset(
            Guid.NewGuid(),
            petTemplate,
            Location: 3,
            Slot: 26,
            emptyAttrs,
            emptyCore153,
            Pet: new LocalPetDetail(Guid.NewGuid(), 1001u, "WornPet", 50, 0, 100, 0, 0, 0, 0, 0)));
        var petBag = LocalSpecialAssetsRules.Bag(LocalSpecialItemKind.Pet, 0);
        for (int pIdx = 0; pIdx < 26; pIdx++)
        {
            petItems.Add(new LocalSpecialAsset(
                Guid.NewGuid(),
                petTemplate,
                Location: petBag.List,
                Slot: checked((ushort)(petBag.First + pIdx)),
                emptyAttrs,
                emptyCore153,
                Pet: new LocalPetDetail(Guid.NewGuid(), checked((uint)(1002 + pIdx)), $"BagPet{pIdx}", 50, 0, 80, 0, 0, 0, 0, 0)));
        }
        var baseChar = MakeTestCharacter(level: 110, town: 161, area: 2);
        var character = baseChar with
        {
            Gameplay = baseChar.Gameplay with
            {
                SpecialAssets = new LocalSpecialAssetsState(petItems.ToImmutable())
            }
        };
        var initAssets = new LocalAssetsSnapshot(session.Id, 1, character.Id, character.Revision, []) { Gold = 50_000, Coin = 10 };
        var initAccount = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, session.Id, 1, LocalEntryPhase.Selected, [character], character);
        var initChannel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(161, 2, 800, 220, 0))
        {
            SpecialChannelId = catalog.PreBakal.ChannelType,
            PendingPlacement = false
        };
        store.Seed(initAccount, initAssets);
        await session.SubmitAsync(new SeedStateCommand(initAccount, initAssets, initChannel));

        var outboundLock = new object();
        var outbound = new List<WirePacket>();
        var batchSizes = new List<int>();
        var autoEnteredTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = new RouteContext(session, (raw, _) =>
        {
            var decoded = PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient);
            lock (outboundLock) outbound.Add(decoded);
            return ValueTask.CompletedTask;
        }, (outcome, _) =>
        {
            if (string.Equals(outcome, "Client110PreBakalCountdownAutoEntered", StringComparison.Ordinal))
                autoEnteredTcs.TrySetResult(true);
            return ValueTask.CompletedTask;
        })
        {
            ChannelId = catalog.PreBakal.ChannelType,
            Client110Bridge = true,
            NativePartyNotices = true,
            NativeChannelInformation = true,
            TrySendBatch = (frames, guard) =>
            {
                if (!guard()) return false;
                // 与生产 TcpServer.TryQueueBatchCore (L1114) 保持完全一致的单批 32 帧硬上限！
                if (frames.Count > 32)
                    throw new ArgumentOutOfRangeException(nameof(frames), $"Single TrySendBatch exceeded 32-frame TcpServer limit: {frames.Count}");
                lock (outboundLock)
                {
                    batchSizes.Add(frames.Count);
                    foreach (var raw in frames)
                        outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                }
                return true;
            }
        };

        var entryModule = new LocalEntryModule(store, [], () => 28019, null);
        var dungeonRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        // 生产环境传 6000ms (6秒)；此处传 80ms 快速实测完整两阶段倒计时与自动传送进图！
        var legionRoutes = Client110LegionPreBakalModule.Routes(
            dungeonRoutes,
            catalog,
            strictGates: false,
            rewardGranter: null,
            itemTemplates: templates,
            parties: partyWorld,
            preBakalStartCountdownMs: 80);
        var routeMap = legionRoutes
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);
        var partyModule = new LocalPartyModule(partyWorld);

        async Task<List<WirePacket>> SendAsync(ushort opcode, byte[] body, ushort seq)
        {
            lock (outboundLock) outbound.Clear();
            var pkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, body);
            routeMap.TryGetValue(opcode, out var inner);
            await partyModule.HandleAsync(pkt, inner, context, CancellationToken.None);
            lock (outboundLock) return outbound.ToList();
        }

        byte[] c12 = new PacketWriter(22).U8(0).U8(1).U8(4).U32(0).U8(5).U16(0).U8(0).U8(17).U16(0).U32(0xFFFFFFFFu).Bytes();
        await SendAsync(12, c12, seq: 1);

        // 1) 点「攻坚开始」发 C2064：必须立刻收到 ACK2064(成功) + N2290(state=1 Starting, remainTimeSec=1)，此时仍在等待区未进图
        var startFrames = await SendAsync(2064, [], seq: 2);
        Check.True(startFrames.Any(f => f.Class == 1 && f.Opcode == 2064 && f.Body.Length == 1 && f.Body[0] == 1),
            "C2064 must return success ACK2064");
        var n2290Starting = startFrames.Single(f => f.Class == 0 && f.Opcode == 2290).Body;
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n2290Starting.AsSpan(0, 4))); // state=1 (Starting 倒计时)
        Check.True(BinaryPrimitives.ReadUInt32LittleEndian(n2290Starting.AsSpan(8, 4)) >= 1u, "state=1 must carry countdown seconds");
        Check.Equal(LocalDungeonPhase.Idle, (session.Snapshot.Get<LocalDungeonState>() ?? LocalDungeonState.Empty).Phase);

        // 2) 倒计时期间重复点击 C2064 必须幂等返回成功，不抛错
        var replayFrames = await SendAsync(2064, [], seq: 3);
        Check.True(replayFrames.Any(f => f.Class == 1 && f.Opcode == 2064 && f.Body.Length == 1 && f.Body[0] == 1),
            "Duplicate C2064 during countdown must reply idempotent ACK2064");

        // 3) 倒计时结束后（无需再次点 NPC / 无需客户端发 C15/C16），服务端自动推送 N2290(state=2) + N27 + 进图核心帧并进入 100003219！
        var completed = await Task.WhenAny(autoEnteredTcs.Task, Task.Delay(5000));
        Check.True(completed == autoEnteredTcs.Task, "Countdown must auto-complete and teleport player into 100003219");

        List<WirePacket> autoFrames;
        List<int> recordedBatchSizes;
        lock (outboundLock)
        {
            autoFrames = outbound.ToList();
            recordedBatchSizes = batchSizes.ToList();
        }
        Check.True(autoFrames.Count > 32,
            $"Full-equipped auto-entry burst must exceed 32 frames to exercise chunking (actual={autoFrames.Count})");
        Check.True(recordedBatchSizes.Count >= 2 && recordedBatchSizes.All(s => s > 0 && s <= 24),
            $"TrySendBatchChunked must split burst into <=24-frame batches (batches={string.Join(',', recordedBatchSizes)})");
        var n2290InProgress = autoFrames.Last(f => f.Class == 0 && f.Opcode == 2290).Body;
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(n2290InProgress.AsSpan(0, 4))); // state=2 (InProgress)
        Check.True(autoFrames.Any(f => f.Class == 0 && f.Opcode == 27), "Auto-entry must emit N27 dungeon loader activation");
        Check.True(autoFrames.Any(f => f.Class == 0 && f.Opcode == 28), "Auto-entry must emit N28 dungeon state");
        Check.True(autoFrames.Any(f => f.Class == 0 && f.Opcode == 29), "Auto-entry must emit N29 room state");
        var runAfterAuto = session.Snapshot.Get<LocalDungeonState>();
        Check.True(runAfterAuto is { Phase: LocalDungeonPhase.Loading, Definition.Id: var enteredId } && enteredId == preBakalId,
            "Countdown expiry must place player directly into 100003219 Loading phase without second NPC click");
    }

    // -------------------------------------------------------------------------
    // Case 30: 幽暗岛因果毁灭 (15->16->17) N2468 stageSlots/OperParam 字节契约 + 首房 N29 前置同步 + 组队 Boss 控制权 % 8 对齐
    // -------------------------------------------------------------------------
    private static async Task DuskyIslandLiberationStageSlotsOperParamAndPartyBossControlAlign()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        uint[] dungeonIds =
        [
            catalog.DuskyIsland.Bosses[0].DungeonId, // 100003431 背叛者监视塔
            catalog.DuskyIsland.Bosses[1].DungeonId, // 100003432 祸乱之紫海
            catalog.DuskyIsland.Bosses[2].DungeonId  // 100003433 欺诈监视塔
        ];
        uint[] bossCodes = [109016117u, 109016118u, 109016119u];
        uint[] startMapIds = [100010100u, 100010102u, 100010104u];
        uint[] bossMapIds = [100010101u, 100010103u, 100010105u];

        var dungeons = new Dictionary<(int Gate, uint Id), LocalDungeonDefinition>();
        for (int p = 0; p < 3; p++)
        {
            var startRoom = new LocalDungeonRoom(0, 0, startMapIds[p], [], 0x0F);
            var boss = new LocalDungeonMonster(bossCodes[p], 140, Type: 3, BlocksRoom: true);
            var bossRoom = new LocalDungeonRoom(1, 0, bossMapIds[p], [boss], 0x0F);
            dungeons[(359, dungeonIds[p])] = new LocalDungeonDefinition(dungeonIds[p], 1, 0, 1, 0, startRoom)
            {
                Rooms = [startRoom, bossRoom],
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

        uint[] rewardIds =
        [
            10350666u, 10350667u, 10350728u, 10327283u, 10327281u, 10343400u,
            catalog.DuskyIsland.TotalRewardItemId
        ];

        await using var fx = await MultiPlayerLegionFixture.CreateAsync(
            memberCount: 2,
            channelId: catalog.DuskyIsland.ChannelType,
            townId: catalog.DuskyIsland.TownId,
            initialArea: 2,
            dungeons: dungeons,
            rewardTemplateIds: rewardIds);

        ushort seq = 1;
        for (int i = 0; i < 2; i++)
            Check.Equal("LocalPartyPeerRegistered", (await fx.SendAsync(i, 2, BuildUdpRegister((ushort)(7601 + i)), seq++)).Outcome);

        // 0 号建队 (semiRaidType=20 幽暗岛) 邀请 1 号加入，再将队长移交给槽位 1 (LeaderSlot == 1)，验证非 0 队长槽位 % 8 控制权对齐
        Check.Equal("LocalPartyCreated", (await fx.SendAsync(0, 12, BuildC12LegionParty(semiRaidType: 20), seq++)).Outcome);
        byte[] c10 = new PacketWriter(13).U16(fx.Characters[1].Id).U8(0).U32(0x33445566u).U16(0).U32(0).Bytes();
        Check.Equal("LocalPartyInvited", (await fx.SendAsync(0, 10, c10, seq++)).Outcome);
        byte[] c11 = new PacketWriter(7).U16(fx.Characters[0].Id).U8(0).U32(0).Bytes();
        Check.Equal("LocalPartyJoined", (await fx.SendAsync(1, 11, c11, seq++)).Outcome);
        Check.Equal("LocalPartyLeaderTransferred", (await fx.SendAsync(0, 121, [1], seq++)).Outcome);

        static (short OperIndex, byte IsLocked, short OperParam, byte IsLib) ReadSlot(ReadOnlySpan<byte> n2468, int offset)
            => (
                BinaryPrimitives.ReadInt16LittleEndian(n2468.Slice(offset, 2)),
                n2468[offset + 2],
                BinaryPrimitives.ReadInt16LittleEndian(n2468.Slice(offset + 4, 2)),
                n2468[offset + 8]);

        static short[] ReadStageIds(ReadOnlySpan<byte> n2468)
            => [ReadSlot(n2468, 0x2f).OperIndex, ReadSlot(n2468, 0x2f + 10).OperIndex, ReadSlot(n2468, 0x2f + 20).OperIndex];

        // 1) 新队长 (player 1) 发 C2042 开战：未选牌时 stageSlots 必须全为 [0, 0, 0]，候选卡片槽 +0x02(IsLocked)==0 且 +0x04 为真实参数
        fx.ClearAll();
        byte[] c2042 = BuildC2042((uint)Client110LegionType.DuskyIsland);
        Check.Equal("Client110LegionStarted", (await fx.SendAsync(1, 2042, c2042, seq++)).Outcome);
        byte[] start2468 = fx.Sent[1].Last(f => f.Class == 0 && f.Opcode == 2468).Body;
        Check.Equal(121, start2468.Length);
        Check.True(ReadStageIds(start2468).SequenceEqual(new short[] { 0, 0, 0 }), "Before selecting phase-0 card, stageSlots must be [0,0,0]");
        for (int s = 0; s < 4; s++)
        {
            var cand = ReadSlot(start2468, 0x4d + s * 10);
            Check.Equal((byte)0, cand.IsLocked);
            if (s == 1 || s == 2)
                Check.True(cand.OperParam > 0, $"Candidate tier {s} (card={cand.OperIndex}) must place non-zero OperParam at +0x04");
        }
        var libCand0 = ReadSlot(start2468, 0x4d + 3 * 10);
        Check.Equal((short)15, libCand0.OperIndex);
        Check.Equal((short)0, libCand0.OperParam);
        Check.Equal((byte)1, libCand0.IsLib);

        short[] expectedLiberationCards = [15, 16, 17];
        byte[] c45ToBoss = new byte[Client110DungeonPackets.MoveRoomRequestBytes];
        c45ToBoss[0] = 1; // X=1
        c45ToBoss[1] = 0; // Y=0

        for (int phase = 0; phase < 3; phase++)
        {
            if (phase == 1)
            {
                // 验证重选重置：先选第 1 档普通卡片，再发 action=4 重置，stageSlots 必须回退为 [15, 0, 0]
                short normalCard = ReadSlot(fx.Sent[1].Last(f => f.Class == 0 && f.Opcode == 2468).Body, 0x4d + 10).OperIndex;
                fx.ClearAll();
                Check.Equal("Client110DuskyOperSelected", (await fx.SendAsync(1, 2142, BuildC2046OrC2079(2u, normalCard), seq++)).Outcome);
                byte[] temp2468 = fx.Sent[1].Last(f => f.Class == 0 && f.Opcode == 2468).Body;
                Check.True(ReadStageIds(temp2468).SequenceEqual(new short[] { 15, normalCard, 0 }), "Selecting normal card on phase-1 must set stageSlots[1]");
                Check.True(ReadSlot(temp2468, 0x2f + 10).OperParam > 0, "Selected normal card in stageSlots[1] must carry OperParam at +0x04");

                fx.ClearAll();
                Check.Equal("Client110DuskyOperSelected", (await fx.SendAsync(1, 2142, BuildC2046OrC2079(4u, -1), seq++)).Outcome);
                byte[] reset2468 = fx.Sent[1].Last(f => f.Class == 0 && f.Opcode == 2468).Body;
                Check.True(ReadStageIds(reset2468).SequenceEqual(new short[] { 15, 0, 0 }), "Reroll action=4 on phase-1 must clear stageSlots[1] back to 0");
            }

            // 确认选择当前阶段因果毁灭卡片 (15 / 16 / 17)
            short libCard = expectedLiberationCards[phase];
            fx.ClearAll();
            Check.Equal("Client110DuskyOperSelected", (await fx.SendAsync(1, 2142, BuildC2046OrC2079(2u, libCard), seq++)).Outcome);
            short[] expectedStages =
            [
                phase >= 0 ? (short)15 : (short)0,
                phase >= 1 ? (short)16 : (short)0,
                phase >= 2 ? (short)17 : (short)0
            ];
            for (int m = 0; m < 2; m++)
            {
                byte[] sel2468 = fx.Sent[m].Last(f => f.Class == 0 && f.Opcode == 2468).Body;
                Check.True(ReadStageIds(sel2468).SequenceEqual(expectedStages),
                    $"Member {m} phase {phase} N2468 stageSlots must be [{string.Join(",", expectedStages)}], got [{string.Join(",", ReadStageIds(sel2468))}]");
                Check.Equal((byte)1, ReadSlot(sel2468, 0x2f + phase * 10).IsLib);
            }

            // C2044 入场：验证 N2468 严格排在首房 N29 之前，且仅发送 1 帧 N2468
            fx.ClearAll();
            Check.Equal("Client110LegionEnterAccepted",
                (await fx.SendAsync(1, 2044, BuildC2044((uint)Client110LegionType.DuskyIsland, phase), seq++)).Outcome);

            for (int m = 0; m < 2; m++)
            {
                int idx2468 = fx.Sent[m].FindIndex(f => f.Class == 0 && f.Opcode == 2468);
                int idx29 = fx.Sent[m].FindIndex(f => f.Class == 0 && f.Opcode == 29);
                Check.True(idx2468 >= 0 && idx29 > idx2468,
                    $"Member {m} phase {phase} must receive N2468 (idx={idx2468}) strictly before initial N29 (idx={idx29})");
                Check.Equal(1, fx.Sent[m].Count(f => f.Class == 0 && f.Opcode == 2468));
                Check.True(ReadStageIds(fx.Sent[m][idx2468].Body).SequenceEqual(expectedStages),
                    $"Member {m} pre-N29 N2468 must preserve stageSlots [{string.Join(",", expectedStages)}]");
                var entered = fx.Sessions[m].Snapshot.Get<LocalDungeonState>()!;
                Check.Equal(libCard, LocalQuestDungeonEvent.Cleared(entered, entered.Room!.MapId).DuskyOperation);
            }

            // 加载首房 -> 切入 (1,0) Boss 房 -> 验证主 Boss ActorId % 8 == LeaderSlot (1)
            for (int m = 0; m < 2; m++)
                Check.Equal("LocalDungeonLoaded", (await fx.SendAsync(m, 37, new byte[8], seq++)).Outcome);

            Check.Equal("LocalDungeonRoomStarted", (await fx.SendAsync(1, 45, c45ToBoss, seq++)).Outcome);
            for (int m = 0; m < 2; m++)
                Check.Equal("LocalDungeonLoaded", (await fx.SendAsync(m, 37, new byte[8], seq++)).Outcome);

            var bossRun = fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!;
            ushort bossActorId = LocalDungeonNavigation.SceneActorBase(bossRun);
            Check.Equal(1, bossActorId % 8);
            Check.Equal(bossActorId, LocalDungeonNavigation.SceneActorBase(fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!));

            // 击杀 Boss 通关
            byte[] c39 = new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes)
                .U32(bossActorId).U16(fx.Characters[1].Id)
                .U64(0).U32(0).U64(0).U32(0).U8(0).Raw(new byte[39])
                .Bytes();
            fx.ClearAll();
            await fx.SendAsync(1, 39, c39, seq++);
            Check.True(fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!.DungeonCleared);

            byte[] clear2468 = fx.Sent[1].Last(f => f.Class == 0 && f.Opcode == 2468).Body;
            if (phase < 2)
            {
                // 推进到下一阶段待选牌时：已通关阶段保留真实卡片，下一阶段待选槽位必须保持 0！
                Check.True(ReadStageIds(clear2468).SequenceEqual(expectedStages),
                    $"After clearing phase {phase}, next-phase wait-select N2468 must keep stageSlots [{string.Join(",", expectedStages)}]");
            }
            else
            {
                Check.Equal(5u, BinaryPrimitives.ReadUInt32LittleEndian(clear2468.AsSpan(3, 4))); // FINISHED
            }

            // 全队退回等待区
            for (int m = 0; m < 2; m++)
            {
                await fx.SendAsync(m, 2045, BuildC2045((uint)Client110LegionType.DuskyIsland, phase, (byte)phase), seq++);
                await fx.SendAsync(m, 72, [1, 2, 1], seq++);
                byte[] c35 = new PacketWriter(7).U16(562).U16(234).U8(5).U16(100).Bytes();
                await fx.SendAsync(m, 35, c35, seq++);
            }
        }

        // 全通回城后重置归零：[0, 0, 0] 且 contentState == 0
        byte[] final2468 = fx.Sent[1].Last(f => f.Class == 0 && f.Opcode == 2468).Body;
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(final2468.AsSpan(3, 4)));
        Check.True(ReadStageIds(final2468).SequenceEqual(new short[] { 0, 0, 0 }), "Full Dusky clear + return to lobby must reset stageSlots to [0,0,0]");
    }

    private static async Task DuskyTwoPlayerClearedLeaderC72ReturnsFollowerAndBlocksNonLeaderRetreat()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        uint phase0Id = catalog.DuskyIsland.Bosses[0].DungeonId; // 100003431
        uint phase1Id = catalog.DuskyIsland.Bosses[1].DungeonId; // 100003432

        static LocalDungeonDefinition MakeDuskyDef(uint id, uint startMap, uint bossMap, uint bossCode)
        {
            var start = new LocalDungeonRoom(0, 0, startMap, [], Gates: 0x0F);
            var bossRoom = new LocalDungeonRoom(1, 0, bossMap, [new(bossCode, 140, Type: 3, BlocksRoom: true)], Gates: 0x0F);
            return new LocalDungeonDefinition(id, 1, 0, 1, 0, start)
            {
                Rooms = [start, bossRoom],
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

        var dungeons = new Dictionary<(int Gate, uint Id), LocalDungeonDefinition>
        {
            [(359, phase0Id)] = MakeDuskyDef(phase0Id, 100009001u, 100009002u, 109120001u),
            [(359, phase1Id)] = MakeDuskyDef(phase1Id, 100009003u, 100009004u, 109120002u)
        };
        uint[] rewardIds = [10350666u, 10350667u, 10350728u, 10327283u, 10327281u, 10343400u, catalog.DuskyIsland.TotalRewardItemId];

        await using var fx = await MultiPlayerLegionFixture.CreateAsync(
            memberCount: 2, channelId: catalog.DuskyIsland.ChannelType, townId: catalog.DuskyIsland.TownId, initialArea: 2, dungeons: dungeons, rewardTemplateIds: rewardIds);

        ushort seq = 1;
        for (int i = 0; i < 2; i++)
            Check.Equal("LocalPartyPeerRegistered", (await fx.SendAsync(i, 2, BuildUdpRegister((ushort)(7701 + i)), seq++)).Outcome);
        Check.Equal("LocalPartyCreated", (await fx.SendAsync(0, 12, BuildC12LegionParty(semiRaidType: 20), seq++)).Outcome);
        byte[] c10 = new PacketWriter(13).U16(fx.Characters[1].Id).U8(0).U32(0x33445566u).U16(0).U32(0).Bytes();
        Check.Equal("LocalPartyInvited", (await fx.SendAsync(0, 10, c10, seq++)).Outcome);
        byte[] c11 = new PacketWriter(7).U16(fx.Characters[0].Id).U8(0).U32(0).Bytes();
        Check.Equal("LocalPartyJoined", (await fx.SendAsync(1, 11, c11, seq++)).Outcome);
        await fx.SendAsync(0, 2042, BuildC2042((uint)Client110LegionType.DuskyIsland), seq++);
        await fx.SendAsync(0, 2142, BuildC2046OrC2079(2u, 15), seq++);

        fx.ClearAll();
        var enter0 = await fx.SendAsync(0, 2044, BuildC2044((uint)Client110LegionType.DuskyIsland, 0), seq++);
        Check.Equal("Client110LegionEnterAccepted", enter0.Outcome);
        Check.Equal(phase0Id, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Definition!.Id);
        Check.Equal(phase0Id, fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!.Definition!.Id);

        // 1) C37 双向互推全队 N3 State，防止多人过门互等
        fx.ClearAll();
        await fx.SendAsync(0, 37, new byte[8], seq++);
        await fx.SendAsync(1, 37, new byte[8], seq++);
        Check.True(fx.Sent[0].Any(f => f.Class == 0 && f.Opcode == 3 && f.Body.Length >= 3 && BinaryPrimitives.ReadUInt16LittleEndian(f.Body.AsSpan(1, 2)) == fx.Characters[1].Id),
            "Leader must receive follower N3 State during C37 loading sync");
        Check.True(fx.Sent[1].Any(f => f.Class == 0 && f.Opcode == 3 && f.Body.Length >= 3 && BinaryPrimitives.ReadUInt16LittleEndian(f.Body.AsSpan(1, 2)) == fx.Characters[0].Id),
            "Follower must receive leader N3 State during C37 loading sync");

        // 2) 未通关战斗中拦截非队长私自 C42 与 C72 [1,2,0] 撤退
        fx.ClearAll();
        var followerC42 = await fx.SendAsync(1, 42, [], seq++);
        Check.Equal("Client110LegionNonLeaderRetreatBlocked", followerC42.Outcome);
        Check.Equal(LocalDungeonPhase.Ready, fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!.Phase);

        fx.ClearAll();
        var followerC72 = await fx.SendAsync(1, 72, [1, 2, 0], seq++);
        Check.Equal("Client110LegionNonLeaderRetreatBlocked", followerC72.Outcome);
        Check.True(fx.Sent[1].Any(f => f.Class == 1 && f.Opcode == 72 && f.Body[0] == 0),
            "Blocked non-leader C72 must emit ACK 72 rejection to prevent client hang");
        Check.Equal(LocalDungeonPhase.Ready, fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!.Phase);

        // 3) C45 切房给队员镜像的 N29 必须携带队员物理槽位 (slot=1)
        fx.ClearAll();
        byte[] c45ToBoss = new byte[118];
        c45ToBoss[0] = 1;
        c45ToBoss[1] = 0;
        Client110DungeonPackets.DefaultRoomExtension.CopyTo(c45ToBoss.AsSpan(100, 18));
        var moveRes = await fx.SendAsync(0, 45, c45ToBoss, seq++);
        Check.Equal("LocalDungeonRoomStarted", moveRes.Outcome);
        var peerRoomN29 = fx.Sent[1].Single(f => f.Class == 0 && f.Opcode == 29);
        Check.Equal((byte)1, peerRoomN29.Body[^1]);

        await fx.SendAsync(0, 37, new byte[8], seq++);
        await fx.SendAsync(1, 37, new byte[8], seq++);

        // 4) 击杀 1 图 Boss 后，仅队长发 C2045 + C72 回准备房 -> 队员也必须被同步送回准备房，且滞后 C72 幂等放行
        ushort bossActor = LocalDungeonNavigation.SceneActorBase(fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!);
        byte[] c39 = new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes)
            .U32(bossActor).U16(fx.Characters[0].Id)
            .U64(0).U32(0).U64(0).U32(0).U8(0).Raw(new byte[39])
            .Bytes();
        await fx.SendAsync(0, 39, c39, seq++);
        Check.True(fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.DungeonCleared);
        Check.True(fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!.DungeonCleared);

        await fx.SendAsync(0, 2045, BuildC2045((uint)Client110LegionType.DuskyIsland, 0, 0), seq++);
        fx.ClearAll();
        await fx.SendAsync(0, 72, [1, 2, 1], seq++);

        Check.Equal(LocalDungeonPhase.Idle, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.Equal(LocalDungeonPhase.Idle, fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.True(fx.Sent[1].Any(f => f.Class == 0 && f.Opcode == 23), "Follower must receive N23 Area return on leader cleared C72");
        Check.True(fx.Sent[1].Any(f => f.Class == 0 && f.Opcode == 24), "Follower must receive N24 Town return on leader cleared C72");
        Check.True(fx.Sent[1].Any(f => f.Class == 0 && f.Opcode == 2468), "Follower must receive N2468 panel update on leader cleared C72");

        // 队员客户端迟到补发的 C72 必须幂等回 ACK72 成功
        fx.ClearAll();
        var lateFollowerC72 = await fx.SendAsync(1, 72, [1, 2, 1], seq++);
        Check.Equal("Client110LegionPostReturnExitReplay", lateFollowerC72.Outcome);
        Check.True(fx.Sent[1].Any(f => f.Class == 1 && f.Opcode == 72 && f.Body[0] == 1));

        // 5) 双方落地 C35 后队长选 2 阶段卡片并发 C2044，全队顺利进入 2 图 100003432
        byte[] c35 = new PacketWriter(7).U16(562).U16(234).U8(5).U16(100).Bytes();
        await fx.SendAsync(0, 35, c35, seq++);
        await fx.SendAsync(1, 35, c35, seq++);
        await fx.SendAsync(0, 2142, BuildC2046OrC2079(2u, 16), seq++);
        var enter1 = await fx.SendAsync(0, 2044, BuildC2044((uint)Client110LegionType.DuskyIsland, 1), seq++);
        Check.Equal("Client110LegionEnterAccepted", enter1.Outcome);
        Check.Equal(phase1Id, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Definition!.Id);
        Check.Equal(phase1Id, fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!.Definition!.Id);
    }

    // -------------------------------------------------------------------------
    // Case 32: 三大军团翻牌独立槽位 {0,1,6,10}、金牌 Field0C=1 触发与勇者光迹“一关一个”
    // -------------------------------------------------------------------------
    private static async Task LegionClearCardsIndependentSlotsGoldFlagAndPerPhaseValorTrace()
    {
        var catalog = Client110LegionBakalCatalog.Default;

        static (List<uint> BasicIds, List<(uint Id, ushort Field0C)> ExtraItems) DecodePopup(
            byte[] n2260Body, byte[] extraBody, int extraSlotsPerMember)
        {
            var basics = new List<uint>();
            for (int k = 0; k < 11; k++)
            {
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(n2260Body.AsSpan(k * 40, 4));
                if (id != 0)
                {
                    Check.True(Client110LegionPreBakalPackets.BasicIndependentSlotIndices.Contains(k),
                        $"N2260 slot {k} must be one of {{0,1,6,10}}");
                    basics.Add(id);
                }
            }
            var extras = new List<(uint, ushort)>();
            for (int k = 0; k < extraSlotsPerMember; k++)
            {
                int off = 1 + k * 40;
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(extraBody.AsSpan(off, 4));
                ushort f0c = BinaryPrimitives.ReadUInt16LittleEndian(extraBody.AsSpan(off + 12, 2));
                if (id != 0)
                    extras.Add((id, f0c));
            }
            return (basics, extras);
        }

        // 1) 伊斯大陆（ch81，4 关）：每关都必给 1 个勇者光迹(10332475)，4 关全通共 4 个；N2260 仅写 {0,1,6,10} 且 B+1+E<=7
        var ispinsGrants = new List<Client110LegionRewardGrant>();
        uint curIspinsDgn = 0;
        await using (var h = await CreateHarnessAsync(
            channelId: catalog.Ispins.ChannelType,
            townId: catalog.Ispins.TownId,
            catalog: catalog,
            strictGates: false,
            rewardGranter: (_, g, _) => { ispinsGrants.Add(g); return ValueTask.FromResult(true); },
            innerFallback: async (pkt, ctx) =>
            {
                if (pkt.Opcode == 117 && curIspinsDgn != 0)
                {
                    var room = new LocalDungeonRoom(0, 0, curIspinsDgn, []);
                    var def = new LocalDungeonDefinition(curIspinsDgn, 110, 0, 0, 0, room);
                    await ctx.Session.SubmitAsync(new SeedStateCommand(new LocalDungeonState(ctx.Session.Id, 1, 1001, LocalDungeonPhase.Ready, -81, [curIspinsDgn], def, 1)
                    {
                        RunId = Guid.NewGuid(), Room = room, DungeonCleared = true, ClearElapsedMilliseconds = 30_000, Client110SpecialLobbyEntry = true
                    }));
                }
                if (pkt.Opcode == 72)
                    await ctx.Session.SubmitAsync(new SeedStateCommand(LocalDungeonState.Empty));
                return new RouteResult("SimulatedClear");
            }))
        {
            ushort seq = 1;
            await h.SendAsync(2042, BuildC2042((uint)Client110LegionType.Ispins), seq++);
            for (int phase = 0; phase < 4; phase++)
            {
                curIspinsDgn = catalog.Ispins.Dragons[phase].DungeonId;
                await h.SendAsync(2046, BuildC2046OrC2079(2u, 8), seq++); // 3 阶作战卡
                await h.SendAsync(2044, BuildC2044((uint)Client110LegionType.Ispins, phase), seq++);
                var clearFrames = await h.SendAsync(117, [0, 0], seq++);
                var n2260 = clearFrames.Single(f => f.Class == 0 && f.Opcode == 2260 && f.Body.Length == 1772);
                var n2261 = clearFrames.Single(f => f.Class == 0 && f.Opcode == 2261 && f.Body.Length == 1605);
                Check.Equal((byte)1, n2261.Body[0]);
                var (basics, extras) = DecodePopup(n2260.Body, n2261.Body, 10);
                Check.True(basics.Count <= 4 && basics.Count + 1 + extras.Count <= 7,
                    $"Ispins phase {phase} popup count out of bounds: B={basics.Count}, E={extras.Count}");
                Check.True(extras.Any(e => e.Id == catalog.Ispins.TotalRewardItemId),
                    $"Ispins phase {phase} N2261 must contain per-phase valor trace 10332475");

                await h.SendAsync(2045, BuildC2045((uint)Client110LegionType.Ispins, phase, (byte)phase), seq++);
                await h.SendAsync(72, [1, 2, 1], seq++);
            }
            Check.Equal(4, ispinsGrants.Count);
            foreach (var g in ispinsGrants)
                Check.Equal(1u, g.Items.Single(it => it.ItemId == catalog.Ispins.TotalRewardItemId).Count);
        }

        // 2) 次元回廊 1 阶（ch84，3 关）：即使非超越难度也每关必给 1 个勇者光迹(10338517)，3 关共 3 个；N2260 仅写 {0,1,6,10} 且 B+E<=7
        var cloisterGrants = new List<Client110LegionRewardGrant>();
        uint curCloisterDgn = 0;
        await using (var h = await CreateHarnessAsync(
            channelId: catalog.DimensionCloister.ChannelType,
            townId: catalog.DimensionCloister.TownId,
            catalog: catalog,
            strictGates: false,
            rewardGranter: (_, g, _) => { cloisterGrants.Add(g); return ValueTask.FromResult(true); },
            innerFallback: async (pkt, ctx) =>
            {
                if (pkt.Opcode == 117 && curCloisterDgn != 0)
                {
                    var room = new LocalDungeonRoom(0, 0, curCloisterDgn, []);
                    var def = new LocalDungeonDefinition(curCloisterDgn, 110, 0, 0, 0, room);
                    await ctx.Session.SubmitAsync(new SeedStateCommand(new LocalDungeonState(ctx.Session.Id, 1, 1001, LocalDungeonPhase.Ready, -84, [curCloisterDgn], def, 1)
                    {
                        RunId = Guid.NewGuid(), Room = room, DungeonCleared = true, ClearElapsedMilliseconds = 30_000, Client110SpecialLobbyEntry = true
                    }));
                }
                if (pkt.Opcode == 72)
                    await ctx.Session.SubmitAsync(new SeedStateCommand(LocalDungeonState.Empty));
                return new RouteResult("SimulatedClear");
            }))
        {
            ushort seq = 1;
            await h.SendAsync(2042, BuildC2042((uint)Client110LegionType.DimensionCloister), seq++);
            for (int phase = 0; phase < 3; phase++)
            {
                curCloisterDgn = catalog.DimensionCloister.Bosses[phase].DungeonId;
                await h.SendAsync(2079, BuildC2046OrC2079(2u, 1), seq++); // 1 阶普通卡
                await h.SendAsync(2044, BuildC2044((uint)Client110LegionType.DimensionCloister, phase), seq++);
                var clearFrames = await h.SendAsync(117, [0, 0], seq++);
                var n2260 = clearFrames.Single(f => f.Class == 0 && f.Opcode == 2260 && f.Body.Length == 1772);
                var n2324 = clearFrames.Single(f => f.Class == 0 && f.Opcode == 2324 && f.Body.Length == 805);
                Check.Equal((byte)1, n2324.Body[0]);
                var (basics, extras) = DecodePopup(n2260.Body, n2324.Body, 5);
                Check.True(basics.Count <= 4 && basics.Count + extras.Count <= 7,
                    $"Cloister phase {phase} popup count out of bounds: B={basics.Count}, E={extras.Count}");
                Check.True(extras.Any(e => e.Id == 10338517u),
                    $"Cloister phase {phase} N2324 must contain per-phase valor trace 10338517");

                await h.SendAsync(2045, BuildC2045((uint)Client110LegionType.DimensionCloister, phase, (byte)phase), seq++);
                await h.SendAsync(72, [1, 2, 1], seq++);
            }
            Check.Equal(3, cloisterGrants.Count);
            foreach (var g in cloisterGrants)
                Check.Equal(1u, g.Items.Single(it => it.ItemId == 10338517u).Count);
        }

        // 3) 幽暗岛因果毁灭（ch91，3 关）：每关必给 1 个勇者光迹(10350727) + 必出融合贴膜 -> 每关 N2261 末尾必须 Field0C==1（稳定触发金牌！）
        var duskyGrants = new List<Client110LegionRewardGrant>();
        uint curDuskyDgn = 0;
        await using (var h = await CreateHarnessAsync(
            channelId: catalog.DuskyIsland.ChannelType,
            townId: catalog.DuskyIsland.TownId,
            catalog: catalog,
            strictGates: false,
            rewardGranter: (_, g, _) => { duskyGrants.Add(g); return ValueTask.FromResult(true); },
            innerFallback: async (pkt, ctx) =>
            {
                if (pkt.Opcode == 117 && curDuskyDgn != 0)
                {
                    var room = new LocalDungeonRoom(0, 0, curDuskyDgn, []);
                    var def = new LocalDungeonDefinition(curDuskyDgn, 110, 0, 0, 0, room);
                    await ctx.Session.SubmitAsync(new SeedStateCommand(new LocalDungeonState(ctx.Session.Id, 1, 1001, LocalDungeonPhase.Ready, -91, [curDuskyDgn], def, 1)
                    {
                        RunId = Guid.NewGuid(), Room = room, DungeonCleared = true, ClearElapsedMilliseconds = 30_000, Client110SpecialLobbyEntry = true
                    }));
                }
                if (pkt.Opcode == 72)
                    await ctx.Session.SubmitAsync(new SeedStateCommand(LocalDungeonState.Empty));
                return new RouteResult("SimulatedClear");
            }))
        {
            ushort seq = 1;
            await h.SendAsync(2042, BuildC2042((uint)Client110LegionType.DuskyIsland), seq++);
            for (int phase = 0; phase < 3; phase++)
            {
                curDuskyDgn = catalog.DuskyIsland.Bosses[phase].DungeonId;
                short libCard = (short)(15 + phase); // 15/16/17 对应因果毁灭 1/2/3 关
                await h.SendAsync(2142, BuildC2046OrC2079(2u, libCard), seq++);
                await h.SendAsync(2044, BuildC2044((uint)Client110LegionType.DuskyIsland, phase), seq++);
                var clearFrames = await h.SendAsync(117, [0, 0], seq++);
                var n2260 = clearFrames.Single(f => f.Class == 0 && f.Opcode == 2260 && f.Body.Length == 1772);
                var n2261 = clearFrames.Single(f => f.Class == 0 && f.Opcode == 2261 && f.Body.Length == 1605);
                Check.Equal((byte)1, n2261.Body[0]);
                var (basics, extras) = DecodePopup(n2260.Body, n2261.Body, 10);
                Check.True(basics.Count >= 1 && basics.Count <= 4 && basics.Count + 1 + extras.Count <= 7,
                    $"Dusky phase {phase} popup count out of bounds: B={basics.Count}, E={extras.Count}");
                Check.True(extras.Any(e => e.Id == catalog.DuskyIsland.TotalRewardItemId),
                    $"Dusky phase {phase} N2261 must contain per-phase valor trace 10350727");
                if (phase == 2)
                    Check.Equal((ushort)1, extras[^1].Field0C); // 因果毁灭末关(17号卡)必出制胜者奖章/定制 -> 末尾 Field0C=1 触发 0x1411bdae0 金牌

                await h.SendAsync(2045, BuildC2045((uint)Client110LegionType.DuskyIsland, phase, (byte)phase), seq++);
                await h.SendAsync(72, [1, 2, 1], seq++);
            }
            Check.Equal(3, duskyGrants.Count);
            foreach (var g in duskyGrants)
                Check.Equal(1u, g.Items.Single(it => it.ItemId == catalog.DuskyIsland.TotalRewardItemId).Count);
            Check.Equal(1u, duskyGrants[^1].Items.Single(it => it.ItemId == 10350728u).Count); // 全通仍给制胜者奖章
        }
    }

    // -------------------------------------------------------------------------
    // Case 33: 四小龙金龙雷纳克 (100002987) 双人 [individual map movement] 独立过门不拽队友
    // -------------------------------------------------------------------------
    private static async Task IspinsNemaugTwoPlayerIndividualDoorMoveDoesNotDragTeammate()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        const uint nemaugId = 100002987u; // 金龙雷纳克（3×3 九宫格，[individual map movement] 1 + [move map even enemy] 1）

        var topRoom = new LocalDungeonRoom(1, 0, 100006473u, [new(109014139u, 110, 0, true)], Gates: 8);
        var centerRoom = new LocalDungeonRoom(1, 1, 100006476u, [new(109014133u, 110, 3, true)], Gates: 2);
        var nemaugDef = new LocalDungeonDefinition(nemaugId, 110, 0, 1, 1, centerRoom)
        {
            Rooms = [centerRoom, topRoom],
            ResourceHash = SampleHash,
            IndividualMapMovement = true,
            AllowMoveWithLivingMonsters = true,
            MinimumLevel = 1,
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };

        var dungeons = new Dictionary<(int Gate, uint Id), LocalDungeonDefinition>
        {
            [(330, nemaugId)] = nemaugDef
        };

        await using var fx = await MultiPlayerLegionFixture.CreateAsync(
            memberCount: 2,
            channelId: catalog.Ispins.ChannelType,
            townId: catalog.Ispins.TownId,
            initialArea: 2,
            dungeons: dungeons,
            rewardTemplateIds: []);

        ushort seq = 1;
        for (int i = 0; i < 2; i++)
            Check.Equal("LocalPartyPeerRegistered", (await fx.SendAsync(i, 2, BuildUdpRegister((ushort)(7801 + i)), seq++)).Outcome);
        Check.Equal("LocalPartyCreated", (await fx.SendAsync(0, 12, BuildC12LegionParty(semiRaidType: 16), seq++)).Outcome);
        byte[] c10 = new PacketWriter(13).U16(fx.Characters[1].Id).U8(0).U32(0x11223344u).U16(0).U32(0).Bytes();
        Check.Equal("LocalPartyInvited", (await fx.SendAsync(0, 10, c10, seq++)).Outcome);
        byte[] c11 = new PacketWriter(7).U16(fx.Characters[0].Id).U8(0).U32(0).Bytes();
        Check.Equal("LocalPartyJoined", (await fx.SendAsync(1, 11, c11, seq++)).Outcome);

        await fx.SendAsync(0, 2042, BuildC2042((uint)Client110LegionType.Ispins), seq++);
        await fx.SendAsync(0, 2046, BuildC2046OrC2079(2u, 1), seq++);

        int nemaugPhase = catalog.Ispins.Dragons.IndexOf(catalog.Ispins.Dragons.Single(d => d.DungeonId == nemaugId));
        var entered = await fx.SendAsync(0, 2044, BuildC2044((uint)Client110LegionType.Ispins, nemaugPhase), seq++);
        Check.Equal("Client110LegionEnterAccepted", entered.Outcome);
        await fx.SendAsync(0, 37, new byte[8], seq++);
        await fx.SendAsync(1, 37, new byte[8], seq++);

        Check.Equal((byte)1, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Room!.X);
        Check.Equal((byte)1, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Room!.Y);
        Check.Equal((byte)1, fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!.Room!.X);
        Check.Equal((byte)1, fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!.Room!.Y);

        // 1) 队员（slot=1）独自过门进入上方机制房 (1,0)：
        //    - 队员本人进入 (1,0)，收到 ACK45([1]) + N29(CreateRoom=1, slot=1, ext=18B) + N36
        //    - 队长（slot=0）服务端坐标严禁移动，仍留在 (1,1)，仅收到 N29(CreateRoom=1, slot=1, ext=18B) + 5B N30，绝无伪 ACK45
        byte[] customExt = [0x01, 0x02, 0x03, 0x04, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F];
        byte[] BuildC45(byte x, byte y)
        {
            byte[] body = new byte[118];
            body[0] = x;
            body[1] = y;
            customExt.CopyTo(body.AsSpan(100, 18));
            return body;
        }

        fx.ClearAll();
        var peerMoveTop = await fx.SendAsync(1, 45, BuildC45(1, 0), seq++);
        Check.Equal("LocalDungeonRoomStarted", peerMoveTop.Outcome);

        Check.Equal((byte)1, fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!.Room!.X);
        Check.Equal((byte)0, fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!.Room!.Y);
        Check.Equal((byte)1, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Room!.X);
        Check.Equal((byte)1, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Room!.Y);

        Check.True(fx.Sent[1].Any(f => f.Class == 1 && f.Opcode == 45 && f.Body.Length == 1 && f.Body[0] == 1),
            "Mover must receive ACK45([1])");
        var moverN29 = fx.Sent[1].Single(f => f.Class == 0 && f.Opcode == 29);
        Check.Equal((byte)1, moverN29.Body[31]); // CreateRoom = 1
        Check.Equal((byte)1, moverN29.Body[^1]); // recipientSlot = moverSlot (1)
        Check.True(moverN29.Body.AsSpan(13, 18).SequenceEqual(customExt), "Mover N29 must preserve 18B RoomExtension");

        Check.True(!fx.Sent[0].Any(f => f.Class == 1 && f.Opcode == 45), "Non-mover teammate must never receive ACK45");
        var leaderSyncN29 = fx.Sent[0].Single(f => f.Class == 0 && f.Opcode == 29);
        Check.Equal((byte)1, leaderSyncN29.Body[0]);
        Check.Equal((byte)0, leaderSyncN29.Body[1]);
        Check.Equal((byte)1, leaderSyncN29.Body[31]); // 队长首次为 (1,0) 预建房 CreateRoom = 1
        Check.Equal((byte)1, leaderSyncN29.Body[^1]); // 必须写过门者槽位 1，绝不写队长自己的槽位 0！
        Check.True(leaderSyncN29.Body.AsSpan(13, 18).SequenceEqual(customExt), "Teammate N29 must preserve 18B RoomExtension");
        Check.True(fx.Sent[0].Any(f => f.Class == 0 && f.Opcode == 30 && f.Body.Length == 5),
            "Teammate must receive trailing 5B N30 to clear global room-change lock 0x14b4d0ec1");

        // 2) 队员加载完 (1,0) 后返回中心初始房 (1,1)：双端 CreateRoom 均为 0 且尾字节仍为 moverSlot=1（绝不发 0xFF 拖拽全队）
        await fx.SendAsync(1, 37, new byte[8], seq++);
        fx.ClearAll();
        var peerReturnCenter = await fx.SendAsync(1, 45, BuildC45(1, 1), seq++);
        Check.Equal("LocalDungeonRoomStarted", peerReturnCenter.Outcome);

        var moverBackN29 = fx.Sent[1].Single(f => f.Class == 0 && f.Opcode == 29);
        Check.Equal((byte)0, moverBackN29.Body[31]); // (1,1) 进图已建 -> CreateRoom = 0
        Check.Equal((byte)1, moverBackN29.Body[^1]); // recipientSlot = 1 (非 0xFF)
        var leaderBackN29 = fx.Sent[0].Single(f => f.Class == 0 && f.Opcode == 29);
        Check.Equal((byte)0, leaderBackN29.Body[31]); // 队长 (1,1) 早已建 -> CreateRoom = 0，防止 0x46be050 覆写崩溃
        Check.Equal((byte)1, leaderBackN29.Body[^1]);
        Check.True(fx.Sent[0].Any(f => f.Class == 0 && f.Opcode == 30 && f.Body.Length == 5));

        // 3) 队长（slot=0）再走入刚才已由队友同步预建过的 (1,0)：队长 CreateRoom 必须为 0，且队友仍留在 (1,1)
        await fx.SendAsync(1, 37, new byte[8], seq++);
        fx.ClearAll();
        var leaderMoveTop = await fx.SendAsync(0, 45, BuildC45(1, 0), seq++);
        Check.Equal("LocalDungeonRoomStarted", leaderMoveTop.Outcome);

        Check.Equal((byte)1, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Room!.X);
        Check.Equal((byte)0, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Room!.Y);
        Check.Equal((byte)1, fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!.Room!.X);
        Check.Equal((byte)1, fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!.Room!.Y);

        var leaderSelfTopN29 = fx.Sent[0].Single(f => f.Class == 0 && f.Opcode == 29);
        Check.Equal((byte)0, leaderSelfTopN29.Body[31]); // 队长客户端已预建 (1,0) -> CreateRoom = 0
        Check.Equal((byte)0, leaderSelfTopN29.Body[^1]); // recipientSlot = 0
        var peerSyncTopN29 = fx.Sent[1].Single(f => f.Class == 0 && f.Opcode == 29);
        Check.Equal((byte)0, peerSyncTopN29.Body[31]); // 队友已建 (1,0) -> CreateRoom = 0
        Check.Equal((byte)0, peerSyncTopN29.Body[^1]); // moverSlot = 0
        Check.True(fx.Sent[1].Any(f => f.Class == 0 && f.Opcode == 30 && f.Body.Length == 5));
    }

    // -------------------------------------------------------------------------
    // Case 34: 机械崛起：开战 (100003219) 双人组队连续过房：N38 击杀同步、LoadReplay N30 解锁、18B RoomExtension 与 C15 预注入
    // -------------------------------------------------------------------------
    private static async Task PreBakalTwoPlayerRoomMoveN38N30AndRoomExtensionSync()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        uint preBakalId = catalog.PreBakal.DungeonId; // 100003219

        var startRoom = new LocalDungeonRoom(0, 3, 100007870u, [], Gates: 1);
        var room13 = new LocalDungeonRoom(1, 3, 100007871u,
            [new(109015120u, 110, 0, true), new(109015123u, 110, 0, true)], Gates: 5);
        var room23 = new LocalDungeonRoom(2, 3, 100007872u,
            [new(109015120u, 110, 0, true)], Gates: 4);
        var preBakalDef = new LocalDungeonDefinition(preBakalId, 110, 0, 2, 3, startRoom)
        {
            Rooms = [startRoom, room13, room23],
            ResourceHash = SampleHash,
            IndividualMapMovement = false,
            AllowMoveWithLivingMonsters = false,
            MinimumLevel = 1,
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };

        var dungeons = new Dictionary<(int Gate, uint Id), LocalDungeonDefinition>
        {
            [(339, preBakalId)] = preBakalDef
        };

        await using var fx = await MultiPlayerLegionFixture.CreateAsync(
            memberCount: 2,
            channelId: catalog.PreBakal.ChannelType,
            townId: catalog.PreBakal.TownId,
            initialArea: 2,
            dungeons: dungeons,
            rewardTemplateIds: []);

        ushort seq = 1;
        for (int i = 0; i < 2; i++)
            Check.Equal("LocalPartyPeerRegistered", (await fx.SendAsync(i, 2, BuildUdpRegister((ushort)(7901 + i)), seq++)).Outcome);
        Check.Equal("LocalPartyCreated", (await fx.SendAsync(0, 12, BuildC12LegionParty(semiRaidType: 17), seq++)).Outcome);
        byte[] c10 = new PacketWriter(13).U16(fx.Characters[1].Id).U8(0).U32(0x55667788u).U16(0).U32(0).Bytes();
        Check.Equal("LocalPartyInvited", (await fx.SendAsync(0, 10, c10, seq++)).Outcome);
        byte[] c11 = new PacketWriter(7).U16(fx.Characters[0].Id).U8(0).U32(0).Bytes();
        Check.Equal("LocalPartyJoined", (await fx.SendAsync(1, 11, c11, seq++)).Outcome);

        await fx.SendAsync(0, Client110LegionPreBakalPackets.PreBakalStartOpcode, [], seq++);

        // 1) 多人开战 C15 选图时，队长必须在 N27 之前收到队友 N2(Mode0+PeerMode1) 与 N26 Host
        fx.ClearAll();
        byte[] c15 = new PacketWriter(4).U32(preBakalId).Bytes();
        await fx.SendAsync(0, 15, c15, seq++);
        int idxN26 = fx.Sent[0].FindIndex(f => f.Class == 0 && f.Opcode == 26);
        int idxN27 = fx.Sent[0].FindIndex(f => f.Class == 0 && f.Opcode == 27);
        int idxPeerN2 = fx.Sent[0].FindIndex(f => f.Class == 0 && f.Opcode == 2);
        Check.True(idxPeerN2 >= 0 && idxN26 >= 0 && idxN27 > idxN26 && idxN27 > idxPeerN2,
            $"PreBakal party C15 must emit peer N2 ({idxPeerN2}) and N26 ({idxN26}) before N27 ({idxN27})");

        // 2) C16 进图并双人完成大本营 (0,3) C37 加载
        byte[] c16 = new byte[25];
        BinaryPrimitives.WriteUInt32LittleEndian(c16.AsSpan(0, 4), preBakalId);
        await fx.SendAsync(0, 16, c16, seq++);
        await fx.SendAsync(0, 37, new byte[8], seq++);
        await fx.SendAsync(1, 37, new byte[8], seq++);

        // 3) 队长带队从 (0,3) 过门进入 (1,3)：双方 N29 均使用各自物理槽位并完整透传 18B RoomExtension
        byte[] ext13 = [0x11, 0x22, 0x33, 0x44, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x01, 0x00, 0x02, 0x00, 0x03, 0x00];
        byte[] c45To13 = new byte[118];
        c45To13[0] = 1;
        c45To13[1] = 3;
        ext13.CopyTo(c45To13.AsSpan(100, 18));

        fx.ClearAll();
        var move13 = await fx.SendAsync(0, 45, c45To13, seq++);
        Check.Equal("LocalDungeonRoomStarted", move13.Outcome);
        Check.Equal((byte)1, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Room!.X);
        Check.Equal((byte)3, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Room!.Y);
        Check.Equal((byte)1, fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!.Room!.X);
        Check.Equal((byte)3, fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!.Room!.Y);

        var leaderN29 = fx.Sent[0].Single(f => f.Class == 0 && f.Opcode == 29);
        var followerN29 = fx.Sent[1].Single(f => f.Class == 0 && f.Opcode == 29);
        Check.Equal((byte)0, leaderN29.Body[^1]);
        Check.Equal((byte)1, followerN29.Body[^1]);
        Check.True(leaderN29.Body.AsSpan(13, 18).SequenceEqual(ext13), "Leader N29 must preserve 18B RoomExtension");
        Check.True(followerN29.Body.AsSpan(13, 18).SequenceEqual(ext13), "Follower N29 must preserve 18B RoomExtension");

        // 4) 模拟真实竞态：队长已发 C37，队员仍在 Loading 态，队长秒杀 (1,3) 第 1 只怪发 C39
        //    - 队员必须收到 9B N38 死亡回执
        //    - 随后队员真正 C37 抵达落入 LoadReplay 时仍必须收到 5B N30 清零切房锁
        await fx.SendAsync(0, 37, new byte[8], seq++);
        Check.Equal(LocalDungeonPhase.Loading, fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!.Phase);

        ushort actorBase13 = LocalDungeonNavigation.SceneActorBase(fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!);
        byte[] BuildC39(ushort actorKey, ushort ownerCharId) => new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes)
            .U32(actorKey).U16(ownerCharId)
            .U64(0).U32(0).U64(0).U32(0).U8(0).Raw(new byte[39])
            .Bytes();

        fx.ClearAll();
        await fx.SendAsync(0, 39, BuildC39(actorBase13, fx.Characters[0].Id), seq++);
        var followerN38 = fx.Sent[1].Single(f => f.Class == 0 && f.Opcode == 38);
        Check.Equal(actorBase13, BinaryPrimitives.ReadUInt16LittleEndian(followerN38.Body.AsSpan(0, 2)));

        fx.ClearAll();
        var lateFollowerC37 = await fx.SendAsync(1, 37, new byte[8], seq++);
        Check.Equal("LocalDungeonLoadReplay", lateFollowerC37.Outcome);
        Check.True(fx.Sent[1].Any(f => f.Class == 0 && f.Opcode == 30 && f.Body.Length == 5),
            "PreBakal LoadReplay C37 must emit 5B N30 to clear room-change lock 0x14b4d0ec1");

        // 5) 队员击杀 (1,3) 最后一只怪：队长（Host）必须收到 9B N38 回执才能开门，随后队长顺利带队过门到 (2,3)
        fx.ClearAll();
        ushort secondActor = checked((ushort)(actorBase13 + 1));
        await fx.SendAsync(1, 39, BuildC39(secondActor, fx.Characters[1].Id), seq++);
        var leaderN38 = fx.Sent[0].Single(f => f.Class == 0 && f.Opcode == 38);
        Check.Equal(secondActor, BinaryPrimitives.ReadUInt16LittleEndian(leaderN38.Body.AsSpan(0, 2)));
        Check.True(fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.ClearedRooms.Contains((1, 3)));
        Check.True(fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!.ClearedRooms.Contains((1, 3)));

        byte[] ext23 = [0xAA, 0xBB, 0xCC, 0xDD, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x09, 0x08, 0x07, 0x06, 0x05, 0x04];
        byte[] c45To23 = new byte[118];
        c45To23[0] = 2;
        c45To23[1] = 3;
        ext23.CopyTo(c45To23.AsSpan(100, 18));

        fx.ClearAll();
        var move23 = await fx.SendAsync(0, 45, c45To23, seq++);
        Check.Equal("LocalDungeonRoomStarted", move23.Outcome);
        Check.Equal((byte)2, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Room!.X);
        Check.Equal((byte)3, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Room!.Y);
        Check.Equal((byte)2, fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!.Room!.X);
        Check.Equal((byte)3, fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!.Room!.Y);
        Check.True(fx.Sent[1].Single(f => f.Class == 0 && f.Opcode == 29).Body.AsSpan(13, 18).SequenceEqual(ext23),
            "Follower N29 for (2,3) must preserve 18B RoomExtension");
    }

    private sealed class DelegateHandler(Func<WirePacket, RouteContext, ValueTask<RouteResult>> fn) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => fn(packet, context);
    }
}
