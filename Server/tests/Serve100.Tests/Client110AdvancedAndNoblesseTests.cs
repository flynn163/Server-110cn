using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>
/// 110CN M1 七组高级地下城 + 代号：盖波加 (ch88) 与 M2 原版贵族机要棋盘 (ch80) 全链路测试：
/// 1. Client110PacketCodec 全部 21 个非空 C2S 零填充裁剪与 13B 栈垃圾头跳过往返验证；
/// 2. 全部 M1 + M2 S2C Notice 与 ACK 精确字节数断言；
/// 3. M1 机械七战神 1/2 阶段、跳过 1 阶段 (C2062 无 ACK)、黑客 (C2036)、C1735 活跃拦截与非活跃透传；
/// 4. M1 毁坏的寂静城 / 贵族机要：暮色 / 白云溪谷 / 索利达里斯 / 代号：盖波加 (ch88) 完整状态机验证；
/// 5. M2 原版贵族机要 (ch80) 单人 1 角色完整闭环：进频道预填 Team0 -> 建房 -> 开局 48 格 -> 移动回血/拦截非邻接 -> 事件格 12B ACK -> 战斗格 -> 最终 Boss N2189 先于 N2185 -> 分配结算；
/// 6. 频道 80/88 发布 (<=32)、100 级零回归、以及真实 110CN Script.pvf 全部 9 门 54 张副本连通性实测。
/// </summary>
public static partial class Client110AdvancedAndNoblesseTests
{
    private const int EmbeddedHeaderBytes = 13;
    private static readonly string SampleHash = new('B', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Noblesse C2004 retries a full secondary mailbox after reconnect without duplicated loot", NoblesseRewardReconnect);
        yield return ("110CN Noblesse C2004 recognizes legacy timestamped partial deliveries and fences changed assignments", NoblesseLegacyPartial);
        yield return ("110CN Meister native vehicle skip closes phase 1 before phase 2 without waiting for a dungeon run", MeisterNativeVehicleSkipSequence);
        yield return ("110CN Noblesse battle admission rejection never acknowledges success and permits retry", NoblesseBoardBattleAdmissionAck);
        yield return ("110CN advanced ordinary-channel party start retreat and restart synchronize both members", AdvancedSemiRaidPartyStartAndRetreat);
        yield return ("110CN advanced ordinary-channel party delegates C16/C42 through host, aligns 0xFF N29/N3 and preserves party on retreat", AdvancedOrdinaryChannelSharedHostEntryClampingAndWholePartyRetreat);
        yield return ("110CN GaeBolg direct move preserves the current floor when admission is rejected", GaeBolgDirectMovePreservesFloorOnRejectedAdmission);
        yield return ("110CN GaeBolg shared elevator commits all party members together", GaeBolgSharedElevatorCommitsAllMembersTogether);
        yield return ("110CN GaeBolg shared final settlement and retreat return the whole party", GaeBolgSharedExitReturnsWholeParty);
        yield return ("110CN PacketCodec trims all 21 M1+M2 C2S zero padding and skips 13B stack headers",
            CodecTrimsAllM1AndM2C2SPadding);
        yield return ("110CN M1+M2 S2C notices and ACKs match exact DNF.exe disassembly byte layouts",
            WireLayoutsMatchDisassemblySpecs);
        yield return ("110CN M1 Meister Laboratory phase1/skip/hacking and C1735 pass-through verify cleanly",
            MeisterLifecycleAndSemiRaidFailPassThrough);
        yield return ("110CN M1 Meister Laboratory full regression: GB-2 non-blocking, 2P party sync/vote, phase1 fallback, clear grids/boss progress & rewards",
            MeisterLaboratoryFullRegression);
        yield return ("110CN M1 DCOD/NoblesseSemi/WCV/Solidaris/GaeBolg(ch88) state machines verify end-to-end",
            OtherM1AdvancedDungeonsAndGaeBolgLifecycle);
        yield return ("110CN M2 Noblesse Code(ch80) solo 1-char full 48-area board lifecycle and final reward flow",
            NoblesseCodeSoloFullBoardLifecycle);
        yield return ("110CN GaeBolg elevator/ACK2098/F4 dual-maze and Noblesse core-boss/C42 clear fixes",
            GaeBolgAndNoblesseClearAndExitFixes);
        yield return ("110CN GaeBolg F4 phase3/4 cross-room kill, Final_ClearDummy destroy and C1645 settlement",
            GaeBolgF4Phase4CrossRoomAndScriptedSettlementEndToEnd);
        yield return ("110CN GaeBolg N537+N1734 counts and Noblesse post-exit first C35 board overlay refresh",
            GaeBolgCountsAndNoblessePostExitC35Refresh);
        yield return ("110CN GaeBolg unlimited replay reset and per-stage security/meister advice buffs",
            GaeBolgUnlimitedReplayAndStageBuffsEndToEnd);
        yield return ("110CN channels 80/88 directory isolation (<=32) and real 110CN PVF 54-dungeon validation",
            Channels80And88IsolationAndRealPvfValidation);
        yield return ("110CN Noblesse Code & Twilight specialized optimization: 35-map clears/scripted kills, squad C1993/N2190/N2191/C2004, 2P Twilight & PVF rewards",
            NoblesseCodeAndTwilightSpecializedOptimizationRegression);
        yield return ("110CN Solidaris/DCOD/WCV 2P party broadcast, mid-run exit reset, Solidaris non-blocking dummy & warp reachability",
            SolidarisDcodWcvWarpConnectivityAndPartySyncRegression);
        yield return ("110CN 2026-12-05 advanced dungeon audit: WCV/DCOD/Solidaris state=3 & rewards, shared weekly quota, UnknownForest(ch87), Storm 10334795, Noblesse persistence & sub-char mail",
            AdvancedDungeonAudit20261205EndToEnd);
        yield return ("110CN advanced clear C1426 and AutoFreeCard emit N261([9]/[5]) while keeping ordinary dungeons unchanged",
            AdvancedClearCardSkipAndAutoFreeCardEmitN261);
    }

    private static byte[] Garbage13(byte seed)
    {
        byte[] b = new byte[EmbeddedHeaderBytes];
        for (int i = 0; i < b.Length; i++)
            b[i] = (byte)(seed + i * 13);
        return b;
    }

    private static byte[] PadToBlock(ushort opcode, byte[] logical)
    {
        int bs = Client110PacketCrypto.BlockSize(opcode);
        int rem = logical.Length % bs;
        if (rem == 0) return logical;
        byte[] padded = new byte[logical.Length + (bs - rem)];
        logical.CopyTo(padded, 0);
        return padded;
    }

    private static Task CodecTrimsAllM1AndM2C2SPadding()
    {
        (ushort Opcode, int ExpectedLength)[] fixedCases =
        [
            // M1 (9个13B WriteStruct + 2个1B WriteU8)
            (1987, 45), (1988, 17), (1989, 17), (1991, 18), (2008, 21), (2009, 1),
            (2036, 14), (2098, 21), (2099, 21), (2130, 93), (2132, 1),
            // M2 (10个13B WriteStruct)
            (1992, 65), (1993, 61), (1994, 17), (1995, 17), (1998, 17),
            (1999, 17), (2000, 17), (2001, 29), (2004, 61), (2005, 29)
        ];

        foreach (var (op, len) in fixedCases)
        {
            byte[] logical = new byte[len];
            logical[0] = 0x5A;
            logical[^1] = 0x3C;
            byte[] padded = PadToBlock(op, logical);
            byte[] trimmed = Client110PacketCodec.TrimKnownC2SPadding(1, op, padded);
            if (trimmed.Length != len)
                throw new InvalidOperationException($"Opcode {op} trimmed to {trimmed.Length}, expected {len}");
            if (!trimmed.SequenceEqual(logical))
                throw new InvalidOperationException($"Opcode {op} trimmed bytes differ from logical payload");
        }

        // 校验解码器正确跳过 13B 栈垃圾头
        var c2098Wire = new PacketWriter(21).Raw(Garbage13(0x11)).U32(2).I32(3).Bytes();
        var r2098 = Client110AdvancedDungeonPackets.ReadC2098(c2098Wire);
        if (r2098.Action != 2 || r2098.Value != 3)
            throw new InvalidOperationException("C2098 failed to skip 13B embedded header");

        var c1992Wire = new PacketWriter(65).Raw(Garbage13(0x22)).I32(1)
            .U8(1).U8(0).U8(0).U8(0).U32(0).I32(1001)
            .U8(0).U8(0).U8(0).U8(0).U32(0).I32(-1)
            .U8(0).U8(0).U8(0).U8(0).U32(0).I32(-1)
            .U8(0).U8(0).U8(0).U8(0).U32(0).I32(-1)
            .Bytes();
        var r1992 = Client110NoblesseCodePackets.ReadC1992(c1992Wire);
        if (r1992.TeamSlotIndex != 1 || r1992.Members[0].CharacNo != 1001 || r1992.Members[1].CharacNo != -1)
            throw new InvalidOperationException("C1992 failed to decode 13B-prefixed team members");

        return Task.CompletedTask;
    }

    private static Task WireLayoutsMatchDisassemblySpecs()
    {
        static void AssertLen(string name, byte[] data, int expected)
        {
            if (data.Length != expected)
                throw new InvalidOperationException($"{name} length={data.Length}, expected {expected}");
        }

        // M1 S2C Notice & ACK exact lengths
        AssertLen("N2181", Client110AdvancedDungeonPackets.N2181MeisterInfo(0, 2), 162);
        AssertLen("N2244", Client110AdvancedDungeonPackets.N2244MeisterClearedGrids([new(1, 2)]), 32);
        AssertLen("N2248", Client110AdvancedDungeonPackets.N2248MeisterComputerInfo(1, 2, 0, 1), 16);
        AssertLen("N2192", Client110AdvancedDungeonPackets.N2192DcodInfo(2), 26);
        AssertLen("N2325", Client110AdvancedDungeonPackets.N2325NoblesseSemiInfo(2), 212);
        AssertLen("N2422", Client110AdvancedDungeonPackets.N2422WhiteCloudValleyInfo(2), 90);
        AssertLen("N2423", Client110AdvancedDungeonPackets.N2423WhiteCloudValleyMission(1, 1, 5), 30);
        AssertLen("N2424", Client110AdvancedDungeonPackets.N2424SolidarisInfo(2), 483);
        AssertLen("N2361", Client110AdvancedDungeonPackets.N2361GaeBolgInfo(0, 2), 130);
        AssertLen("N2182", Client110AdvancedDungeonPackets.N2182SemiRaidVoteStart(0), 8);
        AssertLen("N2183", Client110AdvancedDungeonPackets.N2183SemiRaidVoteResult(1), 36);
        AssertLen("N2226", Client110AdvancedDungeonPackets.N2226TingCareInfo(9, 1, 19), 13);
        AssertLen("N2441", Client110AdvancedDungeonPackets.N2441ArbitratorGauge(120), 4);
        AssertLen("N2470", Client110AdvancedDungeonPackets.N2470ArbitratorHud(1700000000), 8);
        AssertLen("ACK2098_OK", Client110AdvancedDungeonPackets.Ack2098Success(2, 0, 1, 1), 18);
        AssertLen("ACK2099_OK", Client110AdvancedDungeonPackets.Ack2099Success(2, [1001, 1002, 1003], 0), 30);
        AssertLen("ACK2132_OK", Client110AdvancedDungeonPackets.Ack2132Success(2), 5);
        AssertLen("ACK_SEMIRAID_FAIL", Client110AdvancedDungeonPackets.AckSemiRaidStartFailure(0x155), 23);

        // M2 S2C Notice & ACK exact lengths
        var item188 = Client110BakalRaidPackets.BuildDefaultBiddingItemCore188(490020118u, 10u);
        AssertLen("N1382_solo", Client110NoblesseCodePackets.N1382SquadSoloInfo(1001), 4);
        var n1382Sample = Client110NoblesseCodePackets.N1382SquadSoloInfo(1001);
        if (n1382Sample[0] != 1 || BinaryPrimitives.ReadUInt16LittleEndian(n1382Sample.AsSpan(1, 2)) != 1001 || n1382Sample[3] != 0)
            throw new InvalidOperationException("N1382 solo wire layout must be {u8(1), u16(userIndex), u8(0)}");
        AssertLen("N2184_0loot", Client110NoblesseCodePackets.N2184UserData(0, null), 552);
        AssertLen("N2184_2loot", Client110NoblesseCodePackets.N2184UserData(0, null, default, [item188, item188]), 552 + 376);
        AssertLen("N2185", Client110NoblesseCodePackets.N2185RoomInfo(1, 2, 1700000000), 12);
        AssertLen("N2186_48areas", Client110NoblesseCodePackets.N2186RoomAreaInfo(0, Enumerable.Range(0, 48).Select(i => new Client110NoblesseAreaInfo(i, 0, -1, 0, -1, 0, 1000000)).ToArray()), 8 + 48 * 40);
        AssertLen("N2187_1buff", Client110NoblesseCodePackets.N2187RoomMembersInfo([], [new(0, 12, -1)]), 100 + 12);
        AssertLen("N2188", Client110NoblesseCodePackets.N2188DecreasedCoolTime(0, 500), 8);
        AssertLen("N2189", Client110NoblesseCodePackets.N2189ResultData(true), 1);
        AssertLen("N2190", Client110NoblesseCodePackets.N2190DisconnectData([], 1, 80), 53);
        AssertLen("ACK1999_OK", Client110NoblesseCodePackets.AckAction12Success(4, 20, 0), 13);
        AssertLen("ACK2000_OK", Client110NoblesseCodePackets.AckAction12Success(8, -1, 0), 13);

        return Task.CompletedTask;
    }

    private static async Task MeisterLifecycleAndSemiRaidFailPassThrough()
    {
        bool innerFailCalled = false;
        var h = await CreateHarnessAsync(channelId: 1, townId: 140, area: 2,
            mountM1: true, mountM2: false,
            innerFallback: (pkt, _) =>
            {
                if (pkt.Opcode == 1735) innerFailCalled = true;
                return ValueTask.FromResult(new RouteResult("InnerPassThrough", "ok"));
            });

        // 未开启 M1 半团本时，C1735 必须 100% 透传给 inner（保护 100 级洞察之眼）
        await h.SendAsync(1735, []);
        if (!innerFailCalled)
            throw new InvalidOperationException("C1735 did not pass through to inner when no M1 semi-raid is active");
        innerFailCalled = false;

        // 1. 开启机械七战神 (C1986) -> ACK 1986(1B) + N2181(state=1) + N2181(state=2)
        h.Outbound.Clear();
        await h.SendAsync(1986, []);
        if (!h.Outbound.Any(p => p.Class == 1 && p.Opcode == 1986 && p.Body.Length == 1 && p.Body[0] == 1))
            throw new InvalidOperationException("Missing ACK 1986 success");
        var n2181List = h.Outbound.Where(p => p.Class == 0 && p.Opcode == 2181).ToArray();
        if (n2181List.Length != 2 || BinaryPrimitives.ReadInt32LittleEndian(n2181List[1].Body.AsSpan(4, 4)) != 2)
            throw new InvalidOperationException("Expected N2181 state=1 then state=2");

        // 2. 无 ACK2062；先结束 P1 载具，再更新 P2 入口。
        h.Outbound.Clear();
        await h.SendAsync(2062, []);
        if (h.Outbound.Any(p => p.Class == 1 && p.Opcode == 2062))
            throw new InvalidOperationException("C2062 must not emit ACK 2062 (no client handler)");
        var skipNotices = h.Outbound.Where(p => p.Class == 0 && p.Opcode == 2181).ToArray();
        Check.Equal(2, skipNotices.Length);
        Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(skipNotices[0].Body));
        Check.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(skipNotices[0].Body.AsSpan(4)));
        var skipNotice = skipNotices[1];
        if (BinaryPrimitives.ReadInt32LittleEndian(skipNotice.Body.AsSpan(0, 4)) != 1)
            throw new InvalidOperationException("C2062 did not advance Meister to phase=1");

        // 3. 黑客失败 (C2036 isSuccess=0) -> 无 ACK 2036，推 N2248(alert=1) + N2181(SecurityLevel=1)
        h.Outbound.Clear();
        await h.SendAsync(2036, new PacketWriter(14).Raw(Garbage13(0x31)).U8(0).Bytes());
        if (h.Outbound.Any(p => p.Class == 1 && p.Opcode == 2036))
            throw new InvalidOperationException("C2036 must not emit ACK 2036");
        var n2248 = h.Outbound.Single(p => p.Class == 0 && p.Opcode == 2248);
        if (BinaryPrimitives.ReadUInt32LittleEndian(n2248.Body.AsSpan(12, 4)) != 1)
            throw new InvalidOperationException("N2248 alertState expected 1 on hacking failure");
        var secNotice = h.Outbound.Single(p => p.Class == 0 && p.Opcode == 2181);
        if (BinaryPrimitives.ReadUInt32LittleEndian(secNotice.Body.AsSpan(0x9e, 4)) != 1)
            throw new InvalidOperationException("N2181 SecurityLevel expected 1");

        // 4. 活跃态 C1735 拦截并终止机械战神（不透传给 inner）
        h.Outbound.Clear();
        await h.SendAsync(1735, []);
        if (innerFailCalled)
            throw new InvalidOperationException("Active M1 semi-raid should intercept C1735");
        var abortNotice = h.Outbound.Single(p => p.Class == 0 && p.Opcode == 2181);
        if (BinaryPrimitives.ReadInt32LittleEndian(abortNotice.Body.AsSpan(4, 4)) != 5
            || BinaryPrimitives.ReadUInt32LittleEndian(abortNotice.Body.AsSpan(8, 4)) != 2u)
            throw new InvalidOperationException("Aborted Meister should push N2181 state=5, subState=2");
    }

    private static async Task MeisterLaboratoryFullRegression()
    {
        // =====================================================================
        // 1. GB-2 伊甸泰特 (400001392 / map 400004387) 5 只地图外分身非阻塞验证
        // =====================================================================
        LocalDungeonDefinition? realMeisterP2Def = null;
        string? pvfPath = new[]
        {
            @"C:\Games\110CN\110CN\Script.pvf",
            @"C:\Games\110CN\analysis-20261123\startup-recovery\pvf-candidates\20261125-danjin-grades\Script.pvf"
        }.FirstOrDefault(File.Exists);
        const string profilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (pvfPath is not null && File.Exists(profilePath))
        {
            using var provider = new PvfResourceProvider(pvfPath, clientProfilePath: profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
            var catalog = new LocalDungeonCatalog(provider);
            realMeisterP2Def = catalog.GetForCharacter(323, Client110AdvancedDungeonModule.MeisterPhase2DungeonId, MakeTestCharacter(110, 140, 2), 0, [], 0)
                ?? throw new InvalidOperationException("Real 110CN PVF failed to load Meister Phase 2 (400001392)");
        }

        LocalDungeonRoom gb2Room;
        LocalDungeonDefinition gb2Def;
        if (realMeisterP2Def is not null)
        {
            gb2Def = realMeisterP2Def;
            gb2Room = realMeisterP2Def.Rooms.SingleOrDefault(r => r.MapId == 400004387u)
                ?? throw new InvalidOperationException("Real 110CN PVF 400001392 missing GB-2 room map 400004387");
        }
        else
        {
            gb2Room = new LocalDungeonRoom(1, 0, 400004387u,
            [
                new LocalDungeonMonster(407003280u, 110, 1, BlocksRoom: true),
                new LocalDungeonMonster(407003281u, 110, 0, BlocksRoom: false),
                new LocalDungeonMonster(407003282u, 110, 0, BlocksRoom: false),
                new LocalDungeonMonster(407003283u, 110, 0, BlocksRoom: false),
                new LocalDungeonMonster(407003284u, 110, 0, BlocksRoom: false),
                new LocalDungeonMonster(407003285u, 110, 0, BlocksRoom: false)
            ], Gates: 3);
            gb2Def = new LocalDungeonDefinition(Client110AdvancedDungeonModule.MeisterPhase2DungeonId, 1, 0, 1, 0, gb2Room)
            {
                Rooms = [gb2Room]
            };
        }

        var gb2MainMonsters = gb2Room.Monsters.Where(m => m.Code == 407003280u).ToArray();
        if (gb2MainMonsters.Length == 0 || gb2MainMonsters.Any(m => !m.BlocksRoom))
            throw new InvalidOperationException("GB-2 main body 407003280 must be present and have BlocksRoom == true");

        for (uint cloneCode = 407003281u; cloneCode <= 407003285u; cloneCode++)
        {
            var clones = gb2Room.Monsters.Where(m => m.Code == cloneCode).ToArray();
            if (clones.Length == 0 || clones.Any(m => m.BlocksRoom))
                throw new InvalidOperationException($"GB-2 off-map clone {cloneCode} must remain in Monsters with BlocksRoom == false");
        }

        var gb2Run = new LocalDungeonState(Guid.NewGuid(), 1, 1001, LocalDungeonPhase.Ready, 323, [gb2Def.Id])
        {
            Definition = gb2Def,
            Room = gb2Room,
            ActorFirst = 402
        };
        if (LocalDungeonCombatRules.RoomCleared(gb2Run, gb2Room))
            throw new InvalidOperationException("GB-2 room must NOT be cleared while 407003280 is alive");

        ushort gb2ActorBase = LocalDungeonNavigation.ActorBase(gb2Run);
        var gb2MainActors = gb2Room.Monsters
            .Select((m, idx) => (m, actor: checked((ushort)(gb2ActorBase + idx))))
            .Where(x => x.m.Code == 407003280u)
            .Select(x => x.actor)
            .ToImmutableHashSet();
        var gb2ClearedRun = gb2Run with { DeadActors = gb2MainActors };
        if (!LocalDungeonCombatRules.RoomCleared(gb2ClearedRun, gb2Room))
            throw new InvalidOperationException("Killing GB-2 main body 407003280 must clear map 400004387 without requiring off-map clones 407003281..407003285");

        // =====================================================================
        // 2. 2 人组队共享状态与全队广播 (C1986/C1987/C1988/C2036/C1991)
        // =====================================================================
        await using var partyWorld = new LocalPartyWorld();
        var now = new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
        bool previewMode = false;

        static async Task<(GameSession Session, List<WirePacket> Outbound)> CreatePartyMemberSessionAsync(
            string accountName, ushort charId, string name)
        {
            var session = new GameSession(64, new SeedExecutor());
            var character = MakeTestCharacter(110, 140, 2, charId, name);
            var account = new LocalAccountSnapshot(accountName, session.Id, 1, LocalEntryPhase.TownReady, [character], character);
            var channel = new LocalChannelState(LocalChannelKind.Town, Ready: true, Position: new LocalTownPoint(140, 2, 565, 234, 0))
            {
                SelectionGeneration = 1,
                PendingPlacement = false
            };
            await session.SubmitAsync(new SeedStateCommand(account, channel));
            return (session, new List<WirePacket>());
        }

        var (leadSession, leadOutbound) = await CreatePartyMemberSessionAsync("cloud:101", 1001, "MeisterLead");
        var (mateSession, mateOutbound) = await CreatePartyMemberSessionAsync("cloud:102", 1002, "MeisterMate");
        await using var _leadDisp = leadSession;
        await using var _mateDisp = mateSession;

        RouteContext[] allContexts = [];
        RouteContext BuildPeerContext(GameSession s, List<WirePacket> outList) =>
            new(s, (raw, _) =>
            {
                outList.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask)
            {
                ChannelId = 1,
                Client110Bridge = true,
                OnlinePeers = () => allContexts,
                FindOnlinePeer = id => allContexts.FirstOrDefault(c => c.Session.Id == id),
                TrySendBatch = (frames, guard) =>
                {
                    if (!guard()) return false;
                    foreach (var frame in frames)
                        outList.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient));
                    return true;
                }
            };

        var leadCtx = BuildPeerContext(leadSession, leadOutbound);
        var mateCtx = BuildPeerContext(mateSession, mateOutbound);
        allContexts = [leadCtx, mateCtx];

        var leadIdentity = LocalPartyModule.CaptureScope(leadSession, 1, ready: true)
            ?? throw new InvalidOperationException("Failed to capture leader party identity");
        var mateIdentity = LocalPartyModule.CaptureScope(mateSession, 1, ready: true)
            ?? throw new InvalidOperationException("Failed to capture member party identity");

        var createParty = await partyWorld.SetAsync(leadIdentity, LocalPartyPreferences.Default);
        if (!createParty.Accepted)
            throw new InvalidOperationException($"Failed to create 2P Meister party: {createParty.Reason}");
        var invite = await partyWorld.InviteAsync(leadIdentity, mateIdentity, 2u);
        if (!invite.Accepted)
            throw new InvalidOperationException($"Failed to invite 2P Meister member: {invite.Reason}");
        var answer = await partyWorld.AnswerAsync(mateIdentity, (ushort)leadIdentity.Character, accepted: true);
        if (!answer.Accepted || partyWorld.For(leadIdentity)?.Members.Length != 2)
            throw new InvalidOperationException($"Failed to join 2P Meister party: {answer.Reason}");

        var sharedFallback = new DelegateHandler(async (pkt, ctx) =>
        {
            if (pkt.Opcode == 72 && previewMode)
                return new RouteResult("LocalDungeonSettlementChoicePreview", "preview");
            if (pkt.Opcode is 42 or 72)
                await ctx.Session.SubmitAsync(new SeedStateCommand(LocalDungeonState.Empty));
            return new RouteResult("InnerOk", "ok");
        });
        var sharedRoutes = Client110AdvancedDungeonModule.Routes(
            new ushort[] { 4, 15, 16, 35, 36, 39, 42, 45, 72, 117, 120, 143, 1735 }
                .Select(op => new KeyValuePair<RouteKey, IFrameHandler>(new(TransportKind.Game, PacketDirection.ClientToServer, 1, op), sharedFallback)),
            clock: () => now,
            itemTemplates: new FakeMeisterItemTemplates(),
            parties: partyWorld)
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);

        var lead = new Harness(leadSession, leadCtx, sharedRoutes, leadOutbound);
        var mate = new Harness(mateSession, mateCtx, sharedRoutes, mateOutbound);

        void ClearBoth()
        {
            leadOutbound.Clear();
            mateOutbound.Clear();
        }

        static (int Phase, int State, uint RemainSec, uint ElapsedSec, int Role0, int Role1, uint[] PartProgress, uint SecLevel) ReadN2181(WirePacket p)
        {
            if (p.Body.Length != Client110AdvancedDungeonPackets.N2181Bytes)
                throw new InvalidOperationException($"N2181 expected 162B, got {p.Body.Length}");
            var s = p.Body.AsSpan();
            return (
                Phase: BinaryPrimitives.ReadInt32LittleEndian(s.Slice(0, 4)),
                State: BinaryPrimitives.ReadInt32LittleEndian(s.Slice(4, 4)),
                RemainSec: BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(12, 4)),
                ElapsedSec: BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(16, 4)),
                Role0: BinaryPrimitives.ReadInt32LittleEndian(s.Slice(30, 4)),
                Role1: BinaryPrimitives.ReadInt32LittleEndian(s.Slice(34, 4)),
                PartProgress:
                [
                    BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(46, 4)),
                    BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(50, 4)),
                    BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(54, 4)),
                    BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(58, 4))
                ],
                SecLevel: BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(0x9e, 4))
            );
        }

        static HashSet<(byte X, byte Y)> ReadN2244Coords(WirePacket p)
        {
            if (p.Body.Length != Client110AdvancedDungeonPackets.N2244Bytes)
                throw new InvalidOperationException($"N2244 expected 32B, got {p.Body.Length}");
            var set = new HashSet<(byte, byte)>();
            for (int i = 0; i < 16; i++)
            {
                byte x = p.Body[i * 2];
                byte y = p.Body[i * 2 + 1];
                if (x != 0xFF || y != 0xFF)
                    set.Add((x, y));
            }
            return set;
        }

        // 2a. 队长发 C1986 -> 队长和队员均收到 N2181(state=1) + N2181(state=2)
        ClearBoth();
        await lead.SendAsync(1986, []);
        if (!leadOutbound.Any(p => p.Class == 1 && p.Opcode == 1986 && p.Body.Length == 1 && p.Body[0] == 1))
            throw new InvalidOperationException("2P C1986 leader must receive ACK1986 success");
        foreach (var (who, list) in new[] { ("leader", leadOutbound), ("member", mateOutbound) })
        {
            var infos = list.Where(p => p.Class == 0 && p.Opcode == 2181).Select(ReadN2181).ToArray();
            if (infos.Length != 2 || infos[0].Phase != 0 || infos[0].State != 1 || infos[1].Phase != 0 || infos[1].State != 2)
                throw new InvalidOperationException($"2P C1986 {who} must receive N2181(phase=0,state=1) then N2181(phase=0,state=2)");
        }

        // 2b. 队员发 C1987 (无 ACK1987) -> 全队收到 N2181
        ClearBoth();
        var c1987 = new PacketWriter(45).Raw(Garbage13(0x12));
        for (int i = 0; i < 8; i++) c1987.I32(i < 2 ? i : -1);
        await mate.SendAsync(1987, c1987.Bytes());
        if (leadOutbound.Any(p => p.Class == 1 && p.Opcode == 1987) || mateOutbound.Any(p => p.Class == 1 && p.Opcode == 1987))
            throw new InvalidOperationException("C1987 must NOT emit ACK1987");
        if (leadOutbound.Count(p => p.Class == 0 && p.Opcode == 2181) != 1
            || mateOutbound.Count(p => p.Class == 0 && p.Opcode == 2181) != 1)
            throw new InvalidOperationException("2P C1987 must broadcast N2181 to both leader and member");

        // 2c. 队员发 C1988 (切座位) -> 写入 MeisterMemberRoles[1] 且不覆盖队长 [0]，全队收到 N2181
        ClearBoth();
        await mate.SendAsync(1988, new PacketWriter(17).Raw(Garbage13(0x13)).U32(2u).Bytes());
        if (!mateOutbound.Any(p => p.Class == 1 && p.Opcode == 1988 && p.Body.Length == 1 && p.Body[0] == 1))
            throw new InvalidOperationException("2P C1988 sender must receive ACK1988");
        foreach (var (who, list) in new[] { ("leader", leadOutbound), ("member", mateOutbound) })
        {
            var info = ReadN2181(list.Single(p => p.Class == 0 && p.Opcode == 2181));
            if (info.Role0 != 4 || info.Role1 != 2)
                throw new InvalidOperationException($"2P C1988 {who} N2181 expected Role0=4, Role1=2, got ({info.Role0}, {info.Role1})");
        }

        // 2d. 队员发 C2036 (黑客失败，无 ACK2036) -> 全队收到 N2248 + N2181(SecurityLevel=1)
        ClearBoth();
        await mate.SendAsync(2036, new PacketWriter(14).Raw(Garbage13(0x14)).U8(0).Bytes());
        if (leadOutbound.Any(p => p.Class == 1 && p.Opcode == 2036) || mateOutbound.Any(p => p.Class == 1 && p.Opcode == 2036))
            throw new InvalidOperationException("C2036 must NOT emit ACK2036");
        foreach (var (who, list) in new[] { ("leader", leadOutbound), ("member", mateOutbound) })
        {
            var n2248 = list.Single(p => p.Class == 0 && p.Opcode == 2248);
            if (BinaryPrimitives.ReadUInt32LittleEndian(n2248.Body.AsSpan(12, 4)) != 1)
                throw new InvalidOperationException($"2P C2036 {who} N2248 expected alertState=1");
            var info = ReadN2181(list.Single(p => p.Class == 0 && p.Opcode == 2181));
            if (info.SecLevel != 1)
                throw new InvalidOperationException($"2P C2036 {who} N2181 expected SecurityLevel=1, got {info.SecLevel}");
        }

        // 2e. 多人 C1991 投票：首名同意仅推 N2182+N2183(result=0) 不重置；一人拒绝推 N2183(result=2) 不重置；双人同意才推 N2183(result=1) 并全队重置 N2181(state=6)
        ClearBoth();
        await lead.SendAsync(1991, new PacketWriter(18).Raw(Garbage13(0x15)).U8(1).U32(1u).Bytes());
        foreach (var (who, list) in new[] { ("leader", leadOutbound), ("member", mateOutbound) })
        {
            if (list.Count(p => p.Class == 0 && p.Opcode == 2182) != 1)
                throw new InvalidOperationException($"2P C1991 first agree {who} must receive N2182 vote start");
            var n2183 = list.Single(p => p.Class == 0 && p.Opcode == 2183);
            if (BinaryPrimitives.ReadUInt32LittleEndian(n2183.Body.AsSpan(0, 4)) != 0u)
                throw new InvalidOperationException($"2P C1991 first agree {who} N2183 expected result=0");
            if (list.Any(p => p.Class == 0 && p.Opcode == 2181))
                throw new InvalidOperationException($"2P C1991 first agree {who} must NOT reset Meister before second vote");
        }

        ClearBoth();
        await mate.SendAsync(1991, new PacketWriter(18).Raw(Garbage13(0x16)).U8(0).U32(1u).Bytes());
        foreach (var (who, list) in new[] { ("leader", leadOutbound), ("member", mateOutbound) })
        {
            var n2183 = list.Single(p => p.Class == 0 && p.Opcode == 2183);
            if (BinaryPrimitives.ReadUInt32LittleEndian(n2183.Body.AsSpan(0, 4)) != 2u)
                throw new InvalidOperationException($"2P C1991 decline {who} N2183 expected result=2");
            if (list.Any(p => p.Class == 0 && p.Opcode == 2181))
                throw new InvalidOperationException($"2P C1991 decline {who} must NOT reset Meister");
        }

        // 重新发起投票并双方均同意 -> N2183(result=1) + 全队重置 N2181(phase=-1, state=6)
        ClearBoth();
        await lead.SendAsync(1991, new PacketWriter(18).Raw(Garbage13(0x17)).U8(1).U32(1u).Bytes());
        if (leadOutbound.Any(p => p.Class == 0 && p.Opcode == 2181))
            throw new InvalidOperationException("2P C1991 round 2 first agree must not reset early");
        ClearBoth();
        await mate.SendAsync(1991, new PacketWriter(18).Raw(Garbage13(0x18)).U8(1).U32(1u).Bytes());
        foreach (var (who, list) in new[] { ("leader", leadOutbound), ("member", mateOutbound) })
        {
            var n2183 = list.Single(p => p.Class == 0 && p.Opcode == 2183);
            if (BinaryPrimitives.ReadUInt32LittleEndian(n2183.Body.AsSpan(0, 4)) != 1u)
                throw new InvalidOperationException($"2P C1991 all agree {who} N2183 expected result=1");
            var resetInfo = ReadN2181(list.Single(p => p.Class == 0 && p.Opcode == 2181));
            if (resetInfo.Phase != -1 || resetInfo.State != 5)
                throw new InvalidOperationException($"2P C1991 all agree {who} must reset to N2181(phase=-1,state=5), got ({resetInfo.Phase},{resetInfo.State})");
        }

        // =====================================================================
        // 3. 1 阶段非击杀撤退/战车血量归 0 推进 2 阶段 + 真实倒计时递减
        // =====================================================================
        await lead.SendAsync(1986, []);
        now = now.AddSeconds(120);

        ClearBoth();
        await mate.SendAsync(1989, new PacketWriter(17).Raw(Garbage13(0x19)).I32(0).Bytes());
        if (leadOutbound.Any(p => p.Class == 1 && p.Opcode == 1989) || mateOutbound.Any(p => p.Class == 1 && p.Opcode == 1989))
            throw new InvalidOperationException("C1989 must NOT emit ACK1989");
        foreach (var (who, list) in new[] { ("leader", leadOutbound), ("member", mateOutbound) })
        {
            var info = ReadN2181(list.Single(p => p.Class == 0 && p.Opcode == 2181));
            if (info.RemainSec != 1680u || info.ElapsedSec != 120u)
                throw new InvalidOperationException($"C1989(hp=0) after 120s {who} expected remain=1680, elapsed=120, got ({info.RemainSec},{info.ElapsedSec})");
        }

        // 1 阶段 (400001561) 未击杀直接 C42 退图 (wasCleared == false) -> 全队收到 N2181(phase=1, state=2)
        var p1Room = new LocalDungeonRoom(0, 0, 400004251u, [new LocalDungeonMonster(407003400u, 110, 3, BlocksRoom: true)]);
        var p1Def = new LocalDungeonDefinition(Client110AdvancedDungeonModule.MeisterPhase1DungeonId, 1, 0, 0, 0, p1Room) { Rooms = [p1Room] };
        await leadSession.SubmitAsync(new SeedStateCommand(new LocalDungeonState(leadSession.Id, 1, 1001, LocalDungeonPhase.Ready, 323, [p1Def.Id])
        {
            Definition = p1Def,
            Room = p1Room,
            DungeonCleared = false
        }));
        ClearBoth();
        await lead.SendAsync(42, []);
        foreach (var (who, list) in new[] { ("leader", leadOutbound), ("member", mateOutbound) })
        {
            var info = ReadN2181(list.Single(p => p.Class == 0 && p.Opcode == 2181));
            if (info.Phase != 1 || info.State != 2 || info.RemainSec != 1680u || info.ElapsedSec != 120u)
                throw new InvalidOperationException($"Phase1 non-clear C42 exit {who} expected phase=1,state=2,remain=1680,elapsed=120");
        }

        // 另测不发 C1989 直接经 C72 (放过 ChoicePreview 后真退图) 同样推进至 2 阶段
        await lead.SendAsync(1986, []);
        await leadSession.SubmitAsync(new SeedStateCommand(new LocalDungeonState(leadSession.Id, 1, 1001, LocalDungeonPhase.Ready, 323, [p1Def.Id])
        {
            Definition = p1Def,
            Room = p1Room,
            DungeonCleared = false
        }));
        previewMode = true;
        ClearBoth();
        await lead.SendAsync(72, [0]);
        if (leadOutbound.Any(p => p.Class == 0 && p.Opcode == 2181) || mateOutbound.Any(p => p.Class == 0 && p.Opcode == 2181))
            throw new InvalidOperationException("Phase1 C72 ChoicePreview must NOT advance to phase 2 prematurely");
        previewMode = false;
        ClearBoth();
        await lead.SendAsync(72, [0]);
        foreach (var (who, list) in new[] { ("leader", leadOutbound), ("member", mateOutbound) })
        {
            var info = ReadN2181(list.Single(p => p.Class == 0 && p.Opcode == 2181));
            if (info.Phase != 1 || info.State != 2)
                throw new InvalidOperationException($"Phase1 non-clear true C72 exit {who} must advance to N2181(phase=1,state=2)");
        }

        // =====================================================================
        // 4. 2 阶段清房后才记 N2244 + 4 领主 partProgress[0..3] + 16 格保护 + 2 阶段专属通关奖励
        // =====================================================================
        var p2Rooms = new List<LocalDungeonRoom>(20);
        for (byte y = 0; y < 4; y++)
        {
            for (byte x = 0; x < 4; x++)
            {
                p2Rooms.Add(new LocalDungeonRoom(x, y, 400004300u + (uint)(y * 4 + x),
                    [new LocalDungeonMonster(407001000u, 110, 0, BlocksRoom: true)]));
            }
        }
        uint[] bossCodes = [407003280u, 407003556u, 407002200u, 407003879u];
        var bossRooms = new LocalDungeonRoom[4];
        for (byte i = 0; i < 4; i++)
        {
            bossRooms[i] = new LocalDungeonRoom(4, i, 400004387u + i,
                [new LocalDungeonMonster(bossCodes[i], 110, i == 3 ? (byte)3 : (byte)1, BlocksRoom: true)]);
            p2Rooms.Add(bossRooms[i]);
        }

        var p2Def = new LocalDungeonDefinition(Client110AdvancedDungeonModule.MeisterPhase2DungeonId, 1, 0, 4, 3, p2Rooms[0])
        {
            Rooms = [.. p2Rooms]
        };

        // 4a. 刚 C45 进入有存活阻塞怪的房间 (0,0) -> 绝不误推 N2244
        var p2Run0 = new LocalDungeonState(leadSession.Id, 1, 1001, LocalDungeonPhase.Ready, 323, [p2Def.Id])
        {
            Definition = p2Def,
            Room = p2Rooms[0],
            ActorFirst = 402
        };
        await leadSession.SubmitAsync(new SeedStateCommand(p2Run0));
        ClearBoth();
        await lead.SendAsync(45, []);
        if (leadOutbound.Any(p => p.Class == 0 && p.Opcode is 2244 or 2181)
            || mateOutbound.Any(p => p.Class == 0 && p.Opcode is 2244 or 2181))
            throw new InvalidOperationException("Entering uncleared Meister P2 room via C45 must NOT emit N2244 or N2181");

        // 4b. 击杀 (0,0) 阻塞怪后再发 C39 -> 全队收到 N2244 且包含 (0,0)
        ushort base0 = LocalDungeonNavigation.ActorBase(p2Run0);
        await leadSession.SubmitAsync(new SeedStateCommand(p2Run0 with { DeadActors = [base0] }));
        ClearBoth();
        await lead.SendAsync(39, []);
        foreach (var (who, list) in new[] { ("leader", leadOutbound), ("member", mateOutbound) })
        {
            var coords = ReadN2244Coords(list.Single(p => p.Class == 0 && p.Opcode == 2244));
            if (coords.Count != 1 || !coords.Contains((0, 0)))
                throw new InvalidOperationException($"Cleared P2 room (0,0) {who} N2244 must contain exactly (0,0)");
        }

        // 4c. 清空其余 15 个普通房，填满 16 格 N2244
        for (int i = 1; i < 16; i++)
        {
            var r = p2Rooms[i];
            var run = p2Run0 with { Room = r };
            ushort b = LocalDungeonNavigation.ActorBase(run);
            await leadSession.SubmitAsync(new SeedStateCommand(run with { DeadActors = [b] }));
            await lead.SendAsync(39, []);
        }

        // 4d. 依次清空 4 名领主房 -> 触发 16 格保护挤掉普通房保留全部 4 领主坐标，且 partProgress[0..3] 逐一置 1 并广播全队
        HashSet<(byte X, byte Y)> lastLeaderGrids = [];
        HashSet<(byte X, byte Y)> lastMemberGrids = [];
        for (int bIdx = 0; bIdx < 4; bIdx++)
        {
            var br = bossRooms[bIdx];
            var bRun = p2Run0 with { Room = br };
            ushort actorBase = LocalDungeonNavigation.ActorBase(bRun);
            await leadSession.SubmitAsync(new SeedStateCommand(bRun with
            {
                DeadActors = [actorBase],
                DungeonCleared = bIdx == 3
            }));
            ClearBoth();
            await lead.SendAsync(bIdx == 3 ? (ushort)117 : (ushort)39, []);

            foreach (var (who, list) in new[] { ("leader", leadOutbound), ("member", mateOutbound) })
            {
                var coords = ReadN2244Coords(list.Single(p => p.Class == 0 && p.Opcode == 2244));
                if (coords.Count != 16 || !coords.Contains((4, (byte)bIdx)))
                    throw new InvalidOperationException($"Boss room {bIdx} clear {who} must keep 16 grids with boss coord (4,{bIdx}) protected");
                if (who == "leader") lastLeaderGrids = coords; else lastMemberGrids = coords;

                var infoPacket = list.Single(p => p.Class == 0 && p.Opcode == 2181);
                var info = ReadN2181(infoPacket);
                uint subState = BinaryPrimitives.ReadUInt32LittleEndian(infoPacket.Body.AsSpan(8, 4));
                if (bIdx == 3 && (info.Phase != 1 || info.State != 5 || subState != 1u))
                    throw new InvalidOperationException($"Boss 3 final clear {who} must immediately push N2181(phase=1,state=5,subState=1) to unlock UI 0xa0 F12, got ({info.Phase},{info.State},{subState})");
                uint[] expectedBossIds = [407003280u, 407003556u, 407002200u, 407003879u];
                for (int k = 0; k < 4; k++)
                {
                    uint expected = k <= bIdx ? expectedBossIds[k] : 0u;
                    if (info.PartProgress[k] != expected)
                        throw new InvalidOperationException($"Boss {bIdx} clear {who} N2181 partProgress[{k}] expected {expected}, got {info.PartProgress[k]}");
                }
            }
        }
        for (byte i = 0; i < 4; i++)
        {
            if (!lastLeaderGrids.Contains((4, i)) || !lastMemberGrids.Contains((4, i)))
                throw new InvalidOperationException($"All 4 Meister boss coords must remain protected in N2244, missing (4,{i})");
        }

        // 4e. 验证 BuildMeisterClearRewards(clearedBossCount) 真实材料与数量
        var zeroBossRewards = Client110AdvancedDungeonModule.BuildMeisterClearRewards(0u);
        if (zeroBossRewards.Length != 3
            || zeroBossRewards[0] != (10327283u, 120u)
            || zeroBossRewards[1] != (10327281u, 80u)
            || zeroBossRewards[2] != (10345004u, 100u))
        {
            throw new InvalidOperationException("BuildMeisterClearRewards(0) mismatch");
        }
        var fourBossRewards = Client110AdvancedDungeonModule.BuildMeisterClearRewards(4u);
        if (fourBossRewards.Length != 3
            || fourBossRewards[0] != (10327283u, 200u)
            || fourBossRewards[1] != (10327281u, 140u)
            || fourBossRewards[2] != (10345004u, 100u))
        {
            throw new InvalidOperationException("BuildMeisterClearRewards(4) mismatch");
        }

        // 4f. 2 阶段 (400001392) 通关瞬间已广播 N2181(phase=1, state=5, subState=1)，队长随后点 F12 (C72) 退图回城幂等不重复发 N2181
        ClearBoth();
        await lead.SendAsync(72, [0]);
        if (leadOutbound.Any(p => p.Class == 0 && p.Opcode == 2181) || mateOutbound.Any(p => p.Class == 0 && p.Opcode == 2181))
            throw new InvalidOperationException("Meister P2 cleared C72 exit after already-emitted N2181(state=5) must be idempotent");

        // 模拟第二名队员也在 2 阶段通关态随后发 C72 退图：绝不重复触发发奖或重复推送 N2181(state=5)
        await mateSession.SubmitAsync(new SeedStateCommand(new LocalDungeonState(mateSession.Id, 1, 1002, LocalDungeonPhase.Ready, 323, [400001392u])
        {
            Definition = p2Def,
            Room = bossRooms[3],
            DungeonCleared = true
        }));
        ClearBoth();
        await mate.SendAsync(72, [0]);
        if (leadOutbound.Any(p => p.Class == 0 && p.Opcode == 2181) || mateOutbound.Any(p => p.Class == 0 && p.Opcode == 2181))
            throw new InvalidOperationException("Second member C72 exit after already-ended Meister P2 must NOT re-emit N2181(state=5)");

        // 队员回到城镇发 C35：机械七战神 2 阶段通关奖励已统一移入官方 4 选 1 真实翻牌 (N35 + C71)，
        // 绝不再通过后台系统邮件重复发放，且 BuildAdvancedClearCardSpec 包含专属材料 + 保底 105 史诗。
        await mate.SendAsync(35, []);

        static void AssertNoDuplicateMeisterMail(GameSession s, string who)
        {
            var mails = s.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.Mailbox.Mails
                .Where(m => m.Title == "机械七战神实验室通关奖励")
                .ToArray() ?? [];
            if (mails.Length != 0)
                throw new InvalidOperationException($"Meister P2 {who} rewards belong to clear cards and must not double-grant mail (got {mails.Length})");
        }

        AssertNoDuplicateMeisterMail(leadSession, "leader");
        AssertNoDuplicateMeisterMail(mateSession, "member");
        var meisterCardSpec = Client110AdvancedDungeonModule.BuildAdvancedClearCardSpec(
            Client110AdvancedDungeonModule.MeisterPhase2DungeonId,
            difficulty: 2,
            new Client110AdvancedClearCardContext(UsedEnhancedTicket: false, MeisterClearedBossCount: 4),
            "test-meister-card",
            equipmentPool: null);
        if (!meisterCardSpec.Any(x => x.ItemId == 10327283u && x.Count == 200u)
            || !meisterCardSpec.Any(x => x.ItemId == 10327281u && x.Count == 140u)
            || !meisterCardSpec.Any(x => x.ItemId == 10345004u && x.Count == 100u))
        {
            throw new InvalidOperationException("Meister P2 clear card spec missing expected materials");
        }

        await lead.SendAsync(35, []);
        await mate.SendAsync(35, []);
        AssertNoDuplicateMeisterMail(leadSession, "leader (idempotent)");
        AssertNoDuplicateMeisterMail(mateSession, "member (idempotent)");
    }

    private static async Task OtherM1AdvancedDungeonsAndGaeBolgLifecycle()
    {
        var h = await CreateHarnessAsync(channelId: 88, townId: 170, area: 2, mountM1: true, mountM2: false);

        // 毁坏的寂静城 C2007 -> ACK 2007 + N2192(26B)
        await h.SendAsync(2007, []);
        if (h.Outbound.Count(p => p.Class == 0 && p.Opcode == 2192 && p.Body.Length == 26) != 2)
            throw new InvalidOperationException("DCOD C2007 must push two 26B N2192 frames");

        // 贵族机要：暮色 C2083 -> ACK 2083 + N2325(212B)
        h.Outbound.Clear();
        await h.SendAsync(2083, []);
        if (h.Outbound.Count(p => p.Class == 0 && p.Opcode == 2325 && p.Body.Length == 212) != 2)
            throw new InvalidOperationException("NoblesseSemi C2083 must push two 212B N2325 frames");

        // 白云溪谷 C2129 + C2130 -> N2422(90B) + N2423(30B)
        h.Outbound.Clear();
        await h.SendAsync(2129, []);
        var c2130 = new PacketWriter(93).Raw(Garbage13(0x41)).U32(109001u).U32(5u).Raw(new byte[72]).Bytes();
        await h.SendAsync(2130, c2130);
        if (!h.Outbound.Any(p => p.Class == 0 && p.Opcode == 2423 && p.Body.Length == 30))
            throw new InvalidOperationException("WCV C2130 must push 30B N2423 mission progress");

        // 索利达里斯 C2131 + C2132 -> ACK 2132(5B) + N2424(483B)
        h.Outbound.Clear();
        await h.SendAsync(2131, []);
        await h.SendAsync(2132, [2]);
        var ack2132 = h.Outbound.Single(p => p.Class == 1 && p.Opcode == 2132);
        if (ack2132.Body.Length != 5 || BinaryPrimitives.ReadUInt32LittleEndian(ack2132.Body.AsSpan(1, 4)) != 2)
            throw new InvalidOperationException("ACK 2132 must carry u32 buffIndex=2");
        if (!h.Outbound.Any(p => p.Class == 0 && p.Opcode == 2424 && p.Body.Length == 483))
            throw new InvalidOperationException("Solidaris must push 483B N2424");

        // 代号：盖波加 (ch88) 完整国服协议序列：C2097(state=6,diff=4) -> C2098(1开窗30s / 2确认diff=2) -> C2099(1真卡池30s / 2预选 / 3确认落库)
        h.Outbound.Clear();
        await h.SendAsync(2097, []);
        var startN2361 = h.Outbound.Last(p => p.Class == 0 && p.Opcode == 2361);
        if (startN2361.Body.Length != 130
            || BinaryPrimitives.ReadInt32LittleEndian(startN2361.Body.AsSpan(0, 4)) != 0
            || BinaryPrimitives.ReadInt32LittleEndian(startN2361.Body.AsSpan(4, 4)) != 6
            || BinaryPrimitives.ReadUInt32LittleEndian(startN2361.Body.AsSpan(0x10, 4)) != 4)
        {
            throw new InvalidOperationException("C2097 must emit N2361(stage=0, state=6, currentDifficulty=4) to auto-open difficulty selector");
        }
        for (int s = 0; s < 4; s++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(startN2361.Body.AsSpan(0x36 + s * 4, 4)) != 5)
                throw new InvalidOperationException("C2097 initial stageDifficulties[4] must default to 5");
        }

        h.Outbound.Clear();
        await h.SendAsync(2098, new PacketWriter(21).Raw(Garbage13(0x50)).U32(1).I32(-1).Bytes());
        var ack2098OpenInit = h.Outbound.Single(p => p.Class == 1 && p.Opcode == 2098);
        if (ack2098OpenInit.Body.Length != 18 || ack2098OpenInit.Body[9] != 0
            || BinaryPrimitives.ReadUInt32LittleEndian(ack2098OpenInit.Body.AsSpan(14, 4)) != 30)
            throw new InvalidOperationException("ACK 2098 action=1 must return isConfirmed=0 and paramB=30s timer");

        h.Outbound.Clear();
        await h.SendAsync(2098, new PacketWriter(21).Raw(Garbage13(0x51)).U32(2).I32(2).Bytes());
        var ack2098ConfirmInit = h.Outbound.Single(p => p.Class == 1 && p.Opcode == 2098);
        if (ack2098ConfirmInit.Body.Length != 18 || ack2098ConfirmInit.Body[9] != 1)
            throw new InvalidOperationException("ACK 2098 action=2 must be 18B with isConfirmed=1");
        var diffN2361 = h.Outbound.Last(p => p.Class == 0 && p.Opcode == 2361);
        if (BinaryPrimitives.ReadInt32LittleEndian(diffN2361.Body.AsSpan(4, 4)) != 2
            || BinaryPrimitives.ReadUInt32LittleEndian(diffN2361.Body.AsSpan(0x10, 4)) != 2)
            throw new InvalidOperationException("N2361 must transition to state=2 and reflect selected difficulty=2 at offset 0x10");
        // diff=2 应激活 2 个真实安全装置 ID (∈ {0,1,3..11,13}) 与 1 个 -1，写入 N2361[+0x46..+0x51] ([mgr+0x70])；
        // 同时 N2361[+0x52..+0x81] (4×3 七战神支援卡槽位) 选卡前必须全为 -1，保证电梯间 0xa95980 自动触发 C2099(1)。
        int[] validDevices = [0, 1, 3, 4, 5, 6, 7, 8, 9, 10, 11, 13];
        int d0 = BinaryPrimitives.ReadInt32LittleEndian(diffN2361.Body.AsSpan(0x46, 4));
        int d1 = BinaryPrimitives.ReadInt32LittleEndian(diffN2361.Body.AsSpan(0x4A, 4));
        int d2 = BinaryPrimitives.ReadInt32LittleEndian(diffN2361.Body.AsSpan(0x4E, 4));
        if (!validDevices.Contains(d0) || !validDevices.Contains(d1) || d0 == d1 || d2 != -1)
            throw new InvalidOperationException($"N2361 activeSecurityDevices[0..2] (+0x46) for diff=2 must assign 2 distinct real PVF device IDs and -1, got [{d0},{d1},{d2}]");
        if (BinaryPrimitives.ReadUInt32LittleEndian(diffN2361.Body.AsSpan(0x20, 4)) != 0u)
            throw new InvalidOperationException("N2361[+0x20] myPartySlot for solo player must be 0");
        for (int a = 0; a < 12; a++)
        {
            if (BinaryPrimitives.ReadInt32LittleEndian(diffN2361.Body.AsSpan(0x52 + a * 4, 4)) != -1)
                throw new InvalidOperationException($"N2361 memberAdviceIds12[{a}] (+0x52) must remain -1 before elevator selection");
        }

        // C2099: action=1 抽 3 张互异真实 PVF 卡 (1..36) + 30s 倒计时 -> action=2 预选不落库 -> action=3 确认提交关窗
        h.Outbound.Clear();
        await h.SendAsync(2099, new PacketWriter(21).Raw(Garbage13(0x60)).U32(1).I32(-1).Bytes());
        var ack2099Open = h.Outbound.Single(p => p.Class == 1 && p.Opcode == 2099);
        if (ack2099Open.Body.Length != 30 || ack2099Open.Body[21] != 0
            || BinaryPrimitives.ReadUInt32LittleEndian(ack2099Open.Body.AsSpan(26, 4)) != 30)
            throw new InvalidOperationException("ACK 2099 action=1 must be 30B with flag=0 and 30s timer");
        uint c0 = BinaryPrimitives.ReadUInt32LittleEndian(ack2099Open.Body.AsSpan(5, 4));
        uint c1 = BinaryPrimitives.ReadUInt32LittleEndian(ack2099Open.Body.AsSpan(9, 4));
        uint c2 = BinaryPrimitives.ReadUInt32LittleEndian(ack2099Open.Body.AsSpan(13, 4));
        if (c0 is < 1 or > 36 || c1 is < 1 or > 36 || c2 is < 1 or > 36 || c0 == c1 || c1 == c2 || c0 == c2)
            throw new InvalidOperationException($"ACK 2099 must emit 3 distinct real PVF advice IDs in [1..36], got [{c0},{c1},{c2}]");

        h.Outbound.Clear();
        await h.SendAsync(2099, new PacketWriter(21).Raw(Garbage13(0x61)).U32(2).I32(1).Bytes());
        var ack2099Highlight = h.Outbound.Single(p => p.Class == 1 && p.Opcode == 2099);
        var n2361Highlight = h.Outbound.Last(p => p.Class == 0 && p.Opcode == 2361);
        if (ack2099Highlight.Body[21] != 0 || BinaryPrimitives.ReadInt32LittleEndian(n2361Highlight.Body.AsSpan(0x52, 4)) != -1)
            throw new InvalidOperationException("C2099 action=2 must highlight without committing or closing UI");

        h.Outbound.Clear();
        await h.SendAsync(2099, new PacketWriter(21).Raw(Garbage13(0x62)).U32(3).I32(1).Bytes());
        var ack2099Commit = h.Outbound.Single(p => p.Class == 1 && p.Opcode == 2099);
        var n2361Commit = h.Outbound.Last(p => p.Class == 0 && p.Opcode == 2361);
        if (ack2099Commit.Body[21] != 1 || BinaryPrimitives.ReadInt32LittleEndian(n2361Commit.Body.AsSpan(0x52, 4)) != (int)c1)
            throw new InvalidOperationException("C2099 action=3 must close UI (flag=1) and commit selected real advice card into N2361[+0x52]");

        // 频道 88 放行 C12 建队、C2098 Action=4 变更难度预览=3、真实盖波加材料奖励档位 (10341835/10341839)
        if (!LocalSpecialChannelRules.IsClient110PartyChannel(88))
            throw new InvalidOperationException("Channel 88 (CodeName GaeBolg) must allow C12 party creation");
        h.Outbound.Clear();
        await h.SendAsync(2098, new PacketWriter(21).Raw(Garbage13(0x52)).U32(4).I32(3).Bytes());
        var openChangeAck = h.Outbound.Single(p => p.Class == 1 && p.Opcode == 2098).Body;
        var confirmedDifficulty = h.Outbound.Last(p => p.Class == 0 && p.Opcode == 2361).Body;
        if (BinaryPrimitives.ReadInt16LittleEndian(openChangeAck.AsSpan(7)) != 3
            || BinaryPrimitives.ReadUInt32LittleEndian(confirmedDifficulty.AsSpan(16)) != 2)
            throw new InvalidOperationException("C2098 change-window preview must preserve the confirmed difficulty");
        var lowRewards = Client110AdvancedDungeonModule.BuildGaeBolgClearRewards(400u);
        if (lowRewards.Length != 1 || lowRewards[0] != (10341835u, 180u))
            throw new InvalidOperationException("Score 400 must grant 180x Energy Core (10341835)");
        var highRewards = Client110AdvancedDungeonModule.BuildGaeBolgClearRewards(800u);
        if (highRewards.Length != 2 || highRewards[0] != (10341835u, 260u) || highRewards[1] != (10341839u, 2u))
            throw new InvalidOperationException("Score 800 must grant 260x Energy Core (10341835) and 2x Super Core Box (10341839)");
        var maxRewards = Client110AdvancedDungeonModule.BuildGaeBolgClearRewards(1100u);
        if (maxRewards.Length != 2 || maxRewards[0] != (10341835u, 320u) || maxRewards[1] != (10341839u, 3u))
            throw new InvalidOperationException("Score 1100 must grant 320x Energy Core (10341835) and 3x Super Core Box (10341839)");
    }

    private static async Task NoblesseCodeSoloFullBoardLifecycle()
    {
        var h = await CreateHarnessAsync(channelId: 80, townId: 141, area: 1, mountM1: false, mountM2: true);

        // 1. 进入频道 80 (C4/C143) -> 推送 N2184 (自动预填当前角色 1001 至 Team 0) + N2185
        await h.SendAsync(143, new byte[6]);
        var initN2184 = h.Outbound.Single(p => p.Class == 0 && p.Opcode == 2184);
        if (BinaryPrimitives.ReadInt32LittleEndian(initN2184.Body.AsSpan(0, 4)) != 0
            || BinaryPrimitives.ReadInt32LittleEndian(initN2184.Body.AsSpan(12, 4)) != 1001)
            throw new InvalidOperationException("Initial N2184 must prefill current solo char 1001 in Team 0");

        // 2. 创建房间 C1994(diff=1) -> ACK 1994 + N1382(1001) + 切入等待区 Town 141 Area 2 (25, 218)
        h.Outbound.Clear();
        await h.SendAsync(1994, new PacketWriter(17).Raw(Garbage13(0x71)).I32(1).Bytes());
        if (!h.Outbound.Any(p => p.Class == 1 && p.Opcode == 1994 && p.Body[0] == 1))
            throw new InvalidOperationException("C1994 must succeed");
        var c1994Squad = h.Outbound.Single(p => p.Class == 0 && p.Opcode == Client110NoblesseCodePackets.SquadCharacterInfoNoticeOpcode);
        if (c1994Squad.Body.Length != 4 || BinaryPrimitives.ReadUInt16LittleEndian(c1994Squad.Body.AsSpan(1, 2)) != 1001)
            throw new InvalidOperationException("C1994 must emit 4B N1382 binding solo char 1001");
        var c1994Town = h.Outbound.Single(p => p.Class == 0 && p.Opcode == LocalEntryPackets.TownOpcode);
        if (BinaryPrimitives.ReadUInt32LittleEndian(c1994Town.Body.AsSpan(0, 4)) != 141
            || BinaryPrimitives.ReadUInt32LittleEndian(c1994Town.Body.AsSpan(4, 4)) != 2
            || BinaryPrimitives.ReadUInt16LittleEndian(c1994Town.Body.AsSpan(12, 2)) != 25
            || BinaryPrimitives.ReadUInt16LittleEndian(c1994Town.Body.AsSpan(14, 2)) != 218)
            throw new InvalidOperationException("C1994 must teleport into waiting area Town 141 Area 2 (25, 218)");

        // 3. 开始任务 C1996 -> 全程留在 Area 2 (绝不切去 Area 3!)，按 N1382 -> N2187 -> N2186 -> N2185(state=1) -> 补发 N2186 下发
        h.Outbound.Clear();
        await h.SendAsync(1996, []);
        if (h.Outbound.Any(p => p.Class == 0 && p.Opcode is LocalEntryPackets.AreaOpcode or LocalEntryPackets.TownOpcode))
            throw new InvalidOperationException("C1996 when already in Area 2 must NOT re-teleport away from Area 2");
        int idxStartN1382 = h.Outbound.FindIndex(p => p.Class == 0 && p.Opcode == Client110NoblesseCodePackets.SquadCharacterInfoNoticeOpcode);
        int idxStartN2187 = h.Outbound.FindIndex(p => p.Class == 0 && p.Opcode == 2187);
        int idxStartN2186First = h.Outbound.FindIndex(p => p.Class == 0 && p.Opcode == 2186);
        int idxStartN2185 = h.Outbound.FindIndex(p => p.Class == 0 && p.Opcode == 2185);
        int idxStartN2186Last = h.Outbound.FindLastIndex(p => p.Class == 0 && p.Opcode == 2186);
        if (idxStartN1382 < 0 || idxStartN2187 <= idxStartN1382 || idxStartN2186First <= idxStartN2187
            || idxStartN2185 <= idxStartN2186First || idxStartN2186Last <= idxStartN2185)
            throw new InvalidOperationException(
                $"C1996 notice order must be N1382({idxStartN1382}) < N2187({idxStartN2187}) < N2186#1({idxStartN2186First}) < N2185({idxStartN2185}) < N2186#2({idxStartN2186Last})");
        if (BinaryPrimitives.ReadInt32LittleEndian(h.Outbound[idxStartN2186First].Body.AsSpan(4, 4)) != 48)
            throw new InvalidOperationException("N2186 on start must send all 48 board areas");
        if (BinaryPrimitives.ReadInt32LittleEndian(h.Outbound[idxStartN2185].Body.AsSpan(0, 4)) != 1)
            throw new InvalidOperationException("N2185 on start must enter state=1 (PLAYING) directly");

        // 4. 跳过动画 C2003 幂等保持 state=1 (PLAYING)，且城镇移动 C35 不应重发 N2184/N2185
        h.Outbound.Clear();
        await h.SendAsync(2003, []);
        var n2185Play = h.Outbound.Single(p => p.Class == 0 && p.Opcode == 2185);
        if (BinaryPrimitives.ReadInt32LittleEndian(n2185Play.Body.AsSpan(0, 4)) != 1)
            throw new InvalidOperationException("C2003 must keep state=1 (PLAYING)");
        h.Outbound.Clear();
        await h.SendAsync(35, new byte[7]);
        if (h.Outbound.Any(p => p.Class == 0 && p.Opcode is 2184 or 2185))
            throw new InvalidOperationException("C35 town movement must not re-push N2184/N2185");

        // 4b. 起点格 (area=0, nodeType=0) 误发 C2000 必须拒绝 (err=7)，绝不误拉入最终女王 400001978
        h.Outbound.Clear();
        await h.SendAsync(2000, new PacketWriter(17).Raw(Garbage13(0x71)).I32(0).Bytes());
        var rejectStartBehavior = h.Outbound.Single(p => p.Class == 1 && p.Opcode == 2000);
        if (rejectStartBehavior.Body[0] != 0 || BinaryPrimitives.ReadUInt16LittleEndian(rejectStartBehavior.Body.AsSpan(1, 2)) != 7)
            throw new InvalidOperationException("C2000 on start area 0 must be rejected with error 7");

        // 5. 移动校验：非法跳格 0 -> 47 必须拒绝 (err=22)；合法移动 0 -> 1 必须成功且留在 Area 2（不发 N23/N24 错切 Area 4）
        h.Outbound.Clear();
        await h.SendAsync(1998, new PacketWriter(17).Raw(Garbage13(0x72)).I32(47).Bytes());
        var rejectMove = h.Outbound.Single(p => p.Class == 1 && p.Opcode == 1998);
        if (rejectMove.Body[0] != 0 || BinaryPrimitives.ReadUInt16LittleEndian(rejectMove.Body.AsSpan(1, 2)) != 22)
            throw new InvalidOperationException("Non-adjacent board move must be rejected with error 22");

        h.Outbound.Clear();
        await h.SendAsync(1998, new PacketWriter(17).Raw(Garbage13(0x73)).I32(1).Bytes());
        if (!h.Outbound.Any(p => p.Class == 1 && p.Opcode == 1998 && p.Body[0] == 1))
            throw new InvalidOperationException("Adjacent move 0 -> 1 must succeed");
        if (h.Outbound.Any(p => p.Class == 0 && p.Opcode is LocalEntryPackets.AreaOpcode or LocalEntryPackets.TownOpcode))
            throw new InvalidOperationException("C1998 board move must stay in Area 2 without sending N23/N24");
        if (h.Session.Snapshot.Get<LocalChannelState>()?.Position?.Area != 2)
            throw new InvalidOperationException("Channel position must remain at Town 141 Area 2 during board play");

        // 5b. 模拟从 Area 1 触发 C1997 重连 -> 必须拉回 Area 2 (25, 218) 并按 N1382 -> N2187 -> N2186 -> N2185 -> N2186 下发
        await h.Session.SubmitAsync(new LocalSpecialLobbyTeleportCommand(141, 1, 565, 234, 0));
        h.Outbound.Clear();
        await h.SendAsync(1997, []);
        var rejoinTown = h.Outbound.Single(p => p.Class == 0 && p.Opcode == LocalEntryPackets.TownOpcode);
        if (BinaryPrimitives.ReadUInt32LittleEndian(rejoinTown.Body.AsSpan(4, 4)) != 2)
            throw new InvalidOperationException("C1997 rejoin from Area 1 must teleport back to Area 2");
        if (!h.Outbound.Any(p => p.Class == 0 && p.Opcode == Client110NoblesseCodePackets.SquadCharacterInfoNoticeOpcode))
            throw new InvalidOperationException("C1997 rejoin must emit N1382 squad binding");
        if (h.Outbound.Count(p => p.Class == 0 && p.Opcode == 2186) != 2)
            throw new InvalidOperationException("C1997 rejoin in PLAYING state must emit pre- and post-N2185 N2186");

        // 6. 防 0 战斗直跳校验：Area 1 未清空时尝试向未探索前格 Area 2 移动必须被拒绝 (err=22)；
        //    先正常进入并通关 Area 1 (C2000 -> 战斗退图清空) 后，再移至事件格 1 -> 2 (nodeType=4, event=0) -> C1999 + C2000
        h.Outbound.Clear();
        await h.SendAsync(1998, new PacketWriter(17).Raw(Garbage13(0x74)).I32(2).Bytes());
        var rejectSkipMove = h.Outbound.Single(p => p.Class == 1 && p.Opcode == 1998);
        if (rejectSkipMove.Body[0] != 0 || BinaryPrimitives.ReadUInt16LittleEndian(rejectSkipMove.Body.AsSpan(1, 2)) != 22)
            throw new InvalidOperationException("Advancing past an uncleared battle area must be rejected with error 22");

        h.Outbound.Clear();
        await h.SendAsync(2000, new PacketWriter(17).Raw(Garbage13(0x74)).I32(0).Bytes());
        uint area1DungeonId = h.Session.Snapshot.Get<LocalDungeonState>()?.Definition?.Id ?? 400001974u;
        await h.Session.SubmitAsync(new SeedStateCommand(new LocalDungeonState(h.Session.Id, 1, 1001, LocalDungeonPhase.Ready, 325, [area1DungeonId])
        {
            Definition = new LocalDungeonDefinition(area1DungeonId, 1, 0, 0, 0, new LocalDungeonRoom(0, 0, 1, [])),
            DungeonCleared = true
        }));
        await h.SendAsync(42, []);

        h.Outbound.Clear();
        await h.SendAsync(1998, new PacketWriter(17).Raw(Garbage13(0x74)).I32(2).Bytes());
        if (!h.Outbound.Any(p => p.Class == 1 && p.Opcode == 1998 && p.Body[0] == 1))
            throw new InvalidOperationException("Advancing from cleared Area 1 to Area 2 must succeed");
        h.Outbound.Clear();
        await h.SendAsync(1999, new PacketWriter(17).Raw(Garbage13(0x75)).I32(0).Bytes());
        var ack1999 = h.Outbound.Single(p => p.Class == 1 && p.Opcode == 1999);
        if (ack1999.Body.Length != 13 || ack1999.Body[0] != 1)
            throw new InvalidOperationException("ACK 1999 must be 13B (u8(1) + 12B)");

        h.Outbound.Clear();
        await h.SendAsync(2000, new PacketWriter(17).Raw(Garbage13(0x76)).I32(0).Bytes());
        var ack2000Event = h.Outbound.Single(p => p.Class == 1 && p.Opcode == 2000);
        if (ack2000Event.Body.Length != 13 || BinaryPrimitives.ReadInt32LittleEndian(ack2000Event.Body.AsSpan(5, 4)) < 0)
            throw new InvalidOperationException("Event C2000 ACK must return non-negative eventId");

        // 6b. 已完成事件格重复发 C2000 必须防重入拒绝 (err=7)
        h.Outbound.Clear();
        await h.SendAsync(2000, new PacketWriter(17).Raw(Garbage13(0x76)).I32(0).Bytes());
        var rejectClearedEvent = h.Outbound.Single(p => p.Class == 1 && p.Opcode == 2000);
        if (rejectClearedEvent.Body[0] != 0 || BinaryPrimitives.ReadUInt16LittleEndian(rejectClearedEvent.Body.AsSpan(1, 2)) != 7)
            throw new InvalidOperationException("Cleared event area must reject duplicate C2000 with error 7");

        // 7. C2001 血蓝同步 + C2005 扩展部件同步 (无 ACK)
        h.Outbound.Clear();
        await h.SendAsync(2001, new PacketWriter(29).Raw(Garbage13(0x77)).I32(0).I32(0).I32(800000).I32(700000).Bytes());
        await h.SendAsync(2005, new PacketWriter(29).Raw(Garbage13(0x78)).I32(8).I32(500000).I32(500000).I32(500000).Bytes());
        if (!h.Outbound.Any(p => p.Class == 1 && p.Opcode == 2001 && p.Body[0] == 1))
            throw new InvalidOperationException("C2001 must ACK success");
        if (h.Outbound.Any(p => p.Class == 1 && p.Opcode == 2005))
            throw new InvalidOperationException("C2005 must not emit ACK (no client handler)");

        // 7b. 模拟在贵族机要普通格 400001991 中主动撤退 (C42) -> 恢复棋盘 N1382 + N2187 + N2186 + N2184
        var normalDef = new LocalDungeonDefinition(
            400001991u, 1, 0, 1, 0,
            new LocalDungeonRoom(0, 0, 400005322, [], Gates: 1))
        {
            Rooms =
            [
                new LocalDungeonRoom(0, 0, 400005322, [], Gates: 1),
                new LocalDungeonRoom(1, 0, 400005323,
                    Enumerable.Range(0, 18).Select(static i => new LocalDungeonMonster(60000u + (uint)i, 110, 0, BlocksRoom: true)).ToImmutableArray(),
                    Gates: 2)
            ]
        };
        var activeNormalRun = new LocalDungeonState(h.Session.Id, 1, 1001, LocalDungeonPhase.Ready, 325, [normalDef.Id])
        {
            Definition = normalDef,
            Room = normalDef.Rooms[1],
            ActorFirst = 402
        };
        // 7c. 验证无 Type3 Boss 的 110CN 全清场通关依据与结算合成 (400001991 / 100003325；普通 100 级与均衡仲裁者 100003305 负例保持 false)
        var partialDead = Enumerable.Range(402, 17).Select(static a => (ushort)a).ToImmutableHashSet();
        var partialRun = activeNormalRun with { DeadActors = partialDead };
        if (LocalDungeonCombatRules.DungeonClearEvidence(partialRun, normalDef.Rooms[1], cinematic: false))
            throw new InvalidOperationException("400001991 with 17/18 dead must NOT satisfy DungeonClearEvidence");

        var allDead = Enumerable.Range(402, 18).Select(static a => (ushort)a).ToImmutableHashSet();
        var clearedNormalRun = activeNormalRun with { DeadActors = allDead, DungeonCleared = true };
        if (!LocalDungeonCombatRules.DungeonClearEvidence(clearedNormalRun, normalDef.Rooms[1], cinematic: false))
            throw new InvalidOperationException("400001991 with all 18/18 blocking Type0 monsters dead must satisfy DungeonClearEvidence");
        if (LocalDungeonSettlementRules.ScriptedSettlementActor(clearedNormalRun) is not 419)
            throw new InvalidOperationException("400001991 cleared room must resolve ScriptedSettlementActor=419");

        foreach (uint extraAllClearId in new[] { 100003325u })
        {
            var extraDef = normalDef with { Id = extraAllClearId };
            var extraRun = clearedNormalRun with { Definition = extraDef };
            if (!LocalDungeonCombatRules.DungeonClearEvidence(extraRun, extraDef.Rooms[1], cinematic: false)
                || LocalDungeonSettlementRules.ScriptedSettlementActor(extraRun) is null)
                throw new InvalidOperationException($"110CN all-clear non-boss dungeon {extraAllClearId} must clear and synthesize settlement");
        }
        // 100003305 均衡仲裁者由 HellPhase=2 掉落天平假人 (109016039, Type=3) 决定通关，打完普通小怪绝不可提前通关
        var arbOrdinaryOnlyDef = normalDef with { Id = LocalDungeonCombatRules.ArbitratorDungeonId };
        if (LocalDungeonCombatRules.DungeonClearEvidence(clearedNormalRun with { Definition = arbOrdinaryOnlyDef }, arbOrdinaryOnlyDef.Rooms[1], cinematic: false))
            throw new InvalidOperationException("100003305 with only Type0 ordinary monsters dead must NOT clear before HellPhase=2 drop dummy 109016039");
        var legacy100Def = normalDef with { Id = 100u };
        if (LocalDungeonCombatRules.DungeonClearEvidence(clearedNormalRun with { Definition = legacy100Def }, legacy100Def.Rooms[1], cinematic: false))
            throw new InvalidOperationException("100-cap ordinary dungeon with only Type0 monsters must remain false");

        // 7d. 验证 110CN C744 统计报告 844/848B (42 项) 放行，100 级严格保留 744B
        var rep110 = LocalClientReportPackets.Read(744, new byte[848], client110: true);
        if (rep110.Count != 42)
            throw new InvalidOperationException($"110CN C744 848B must report count=42, got {rep110.Count}");
        bool rejected100 = false;
        try { _ = LocalClientReportPackets.Read(744, new byte[848], client110: false); }
        catch (ProtocolException) { rejected100 = true; }
        if (!rejected100)
            throw new InvalidOperationException("100-cap C744 must still reject 848B body");

        await h.Session.SubmitAsync(new SeedStateCommand(activeNormalRun));
        h.Outbound.Clear();
        await h.SendAsync(42, []);
        if (!h.Outbound.Any(p => p.Class == 0 && p.Opcode == Client110NoblesseCodePackets.SquadCharacterInfoNoticeOpcode)
            || !h.Outbound.Any(p => p.Class == 0 && p.Opcode == 2185 && BinaryPrimitives.ReadInt32LittleEndian(p.Body.AsSpan(0, 4)) == 1)
            || h.Outbound.Count(p => p.Class == 0 && p.Opcode == 2186) != 2
            || !h.Outbound.Any(p => p.Class == 0 && p.Opcode == 2187))
            throw new InvalidOperationException("C42 retreat from Noblesse board dungeon must re-emit N1382 + N2187 + N2186 + N2185(state=1) + N2186");

        // 7e. 模拟移动到普通战斗格 area=4 并验证：C72 ChoicePreview 绝不提前强切回城，仅真 C72 Exited 才下发同格解锁序列
        await h.SendAsync(1998, new PacketWriter(17).Raw(Garbage13(0x7a)).I32(4).Bytes());
        bool previewMode = true;
        var hPreview = await CreateHarnessAsync(
            channelId: 80, townId: 141, area: 2, mountM1: true, mountM2: true,
            innerFallback: async (pkt, ctx) =>
            {
                if (pkt.Opcode == 72)
                {
                    if (previewMode)
                        return new RouteResult("LocalDungeonSettlementChoicePreview", "preview");
                    await ctx.Session.SubmitAsync(new SeedStateCommand(LocalDungeonState.Empty));
                    return new RouteResult("LocalDungeonSettlementExited", "exited");
                }
                return new RouteResult("InnerOk", "ok");
            });
        await hPreview.SendAsync(1994, new PacketWriter(17).Raw(Garbage13(0x7b)).I32(0).Bytes());
        await hPreview.SendAsync(1996, []);
        await hPreview.SendAsync(1998, new PacketWriter(17).Raw(Garbage13(0x7c)).I32(1).Bytes());

        var clearedPreviewRun = new LocalDungeonState(hPreview.Session.Id, 1, 1001, LocalDungeonPhase.Ready, 325, [normalDef.Id])
        {
            Definition = normalDef,
            Room = normalDef.Rooms[1],
            ActorFirst = 402,
            DeadActors = allDead,
            DungeonCleared = true
        };
        await hPreview.Session.SubmitAsync(new SeedStateCommand(clearedPreviewRun));
        hPreview.Outbound.Clear();
        await hPreview.SendAsync(72, [0]); // 第一条 C72: ChoicePreview
        if (hPreview.Outbound.Any(p => p.Class == 0 && p.Opcode is 2184 or 2185 or 2186 or 2187 or LocalEntryPackets.TownOpcode))
            throw new InvalidOperationException("C72 ChoicePreview must NOT prematurely teleport to town or emit Noblesse board notices");

        // 验证 M1 高级副本在 C72 ChoicePreview 时同样不提前推进阶段
        var meisterP1Def = new LocalDungeonDefinition(400001561u, 1, 0, 0, 0, new LocalDungeonRoom(0, 0, 1, []));
        await hPreview.Session.SubmitAsync(new SeedStateCommand(clearedPreviewRun with { Definition = meisterP1Def }));
        hPreview.Outbound.Clear();
        await hPreview.SendAsync(72, [0]);
        if (hPreview.Outbound.Any(p => p.Class == 0 && p.Opcode == Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode))
            throw new InvalidOperationException("M1 C72 ChoicePreview must NOT advance Meister Lab phase before true exit");

        // 第二条 C72: 真正 Exited (回到普通格 area=1) -> 不重复双发 TownOpcode，且必发 N1382 + N2187 + N2186 + N2184 + N2185(state=1) + N2186
        await hPreview.Session.SubmitAsync(new SeedStateCommand(clearedPreviewRun));
        previewMode = false;
        hPreview.Outbound.Clear();
        await hPreview.SendAsync(72, [0]);
        if (hPreview.Outbound.Any(p => p.Class == 0 && p.Opcode == LocalEntryPackets.TownOpcode))
            throw new InvalidOperationException("True C72 Exited when already in WaitingArea must not double-emit N24 TownOpcode");
        int idxClearN1382 = hPreview.Outbound.FindIndex(p => p.Class == 0 && p.Opcode == Client110NoblesseCodePackets.SquadCharacterInfoNoticeOpcode);
        int idxClearN2186First = hPreview.Outbound.FindIndex(p => p.Class == 0 && p.Opcode == 2186);
        int idxClearN2185 = hPreview.Outbound.FindIndex(p => p.Class == 0 && p.Opcode == 2185);
        int idxClearN2186Last = hPreview.Outbound.FindLastIndex(p => p.Class == 0 && p.Opcode == 2186);
        if (idxClearN1382 < 0 || idxClearN2186First <= idxClearN1382 || idxClearN2185 <= idxClearN2186First || idxClearN2186Last <= idxClearN2185)
            throw new InvalidOperationException("True C72 Exited on board cell must emit N1382 -> N2186 -> N2185(state=1) -> N2186 to re-attach overlay & unlock movement");
        if (BinaryPrimitives.ReadInt32LittleEndian(hPreview.Outbound[idxClearN2185].Body.AsSpan(0, 4)) != 1)
            throw new InvalidOperationException("Ordinary cell clear must keep RoomState=1 (PLAYING) via N2185");
        // 已通关战斗格再次点击 C2000 必须被防重入拒绝
        hPreview.Outbound.Clear();
        await hPreview.SendAsync(2000, new PacketWriter(17).Raw(Garbage13(0x7d)).I32(0).Bytes());
        if (hPreview.Outbound.Single(p => p.Class == 1 && p.Opcode == 2000).Body[0] != 0)
            throw new InvalidOperationException("Cleared battle cell must reject duplicate C2000");

        // 8. 模拟最终 Boss 400001978 通关退图 (C72) -> 校验硬顺序 N2189(1) 早于 N2185(state=2)
        var finalDef = new LocalDungeonDefinition(
            Client110NoblesseCodeModule.FinalBossDungeonId, 1, 0, 0, 0,
            new LocalDungeonRoom(0, 0, 1, []));
        var clearedFinalRun = new LocalDungeonState(h.Session.Id, 1, 1001, LocalDungeonPhase.Ready, 325, [finalDef.Id])
        {
            Definition = finalDef,
            DungeonCleared = true
        };
        await h.Session.SubmitAsync(new SeedStateCommand(clearedFinalRun));
        h.Outbound.Clear();
        await h.SendAsync(72, [0]);

        int idxN2189 = h.Outbound.FindIndex(p => p.Class == 0 && p.Opcode == 2189);
        int idxN2185 = h.Outbound.FindIndex(p => p.Class == 0 && p.Opcode == 2185);
        if (idxN2189 < 0 || idxN2185 < 0 || idxN2189 >= idxN2185)
            throw new InvalidOperationException($"N2189 (idx={idxN2189}) must be sent BEFORE N2185 (idx={idxN2185})");
        if (h.Outbound[idxN2189].Body[0] != 1)
            throw new InvalidOperationException("N2189 must signal isSuccess=1");
        var exitTown = h.Outbound.Single(p => p.Class == 0 && p.Opcode == LocalEntryPackets.TownOpcode);
        if (BinaryPrimitives.ReadUInt32LittleEndian(exitTown.Body.AsSpan(4, 4)) != 2)
            throw new InvalidOperationException("C72 board dungeon exit must return to waiting area Town 141 Area 2");
        if (!h.Outbound.Any(p => p.Class == 0 && p.Opcode == Client110NoblesseCodePackets.SquadCharacterInfoNoticeOpcode))
            throw new InvalidOperationException("C72 board dungeon exit must re-emit N1382 squad binding");

        // 9. 跳过海滩结算动画 C2003 -> N2184(保留战利品) + N2185(state=4卸载海滩) + 重入等待区 Area=2(自动弹0x212)
        //    未领奖期间拒绝 C1994 新建房、允许 C1997 重连 -> 请求背包 C2006 -> N2191 -> 提交分配 C2004 -> state=4 发邮件
        h.Outbound.Clear();
        await h.SendAsync(2003, []);
        var skipN2184 = h.Outbound.SingleOrDefault(p => p.Class == 0 && p.Opcode == 2184)
            ?? throw new InvalidOperationException("C2003 after victory must re-push N2184 preserving loot & reward slots");
        if (BinaryPrimitives.ReadInt32LittleEndian(h.Outbound.Single(p => p.Class == 0 && p.Opcode == 2185).Body.AsSpan(0, 4)) != 4)
            throw new InvalidOperationException("C2003 after victory must emit state=4 so client 0x15dac61 unloads beach overlay");
        var skipTown = h.Outbound.SingleOrDefault(p => p.Class == 0 && p.Opcode == LocalEntryPackets.TownOpcode)
            ?? throw new InvalidOperationException("C2003 after victory must re-enter Town 141 Area 2 to trigger 0x58c11aa -> 0x15d5910 -> OpenUI(0x212)");
        if (BinaryPrimitives.ReadUInt32LittleEndian(skipTown.Body.AsSpan(4, 4)) != 2)
            throw new InvalidOperationException("C2003 re-entry town area must be waiting area 2");

        // 未领战利品期间误点建房 C1994 必须拒绝，防止覆盖待领战利品；断线重连 C1997 必须允许重入等待区
        h.Outbound.Clear();
        await h.SendAsync(1994, new PacketWriter(17).Raw(Garbage13(0x78)).I32(0).Bytes());
        if (h.Outbound.Single(p => p.Class == 1 && p.Opcode == 1994).Body[0] != 0)
            throw new InvalidOperationException("C1994 must be rejected while victory loot is still unclaimed");
        h.Outbound.Clear();
        await h.SendAsync(1997, []);
        if (h.Outbound.Single(p => p.Class == 1 && p.Opcode == 1997).Body[0] != 1)
            throw new InvalidOperationException("C1997 must allow rejoining waiting area while victory loot is unclaimed");

        h.Outbound.Clear();
        await h.SendAsync(2006, []);
        if (!h.Outbound.Any(p => p.Class == 0 && p.Opcode == 2191))
            throw new InvalidOperationException("C2006 must push N2191 member inventory");

        h.Outbound.Clear();
        var dividePayload = new PacketWriter(61).Raw(Garbage13(0x79));
        dividePayload.I32(0).I32(1).I32(-1);
        for (int i = 3; i < 12; i++) dividePayload.I32(-1);
        await h.SendAsync(2004, dividePayload.Bytes());
        if (!h.Outbound.Any(p => p.Class == 1 && p.Opcode == 2004 && p.Body[0] == 1))
            throw new InvalidOperationException("C2004 must ACK success");
        if (BinaryPrimitives.ReadInt32LittleEndian(h.Outbound.Single(p => p.Class == 0 && p.Opcode == 2185).Body.AsSpan(0, 4)) != 4)
            throw new InvalidOperationException("C2004 must close room with N2185 state=4");
        if (h.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.Mailbox.Mails.Any(m => m.Title == "贵族机要战利品奖励") != true)
            throw new InvalidOperationException("C2004 must deliver divided Noblesse loot via LocalSystemMailCommand");
        if (skipN2184.Body.Length == 0)
            throw new InvalidOperationException("N2184 body must be non-empty");
    }

    private static Task Channels80And88IsolationAndRealPvfValidation()
    {
        // 1. 验证 110CN 频道目录包含 80 和 88 且总数 <= 32；100 级脚本不含 80/88（零回归）
        var lobbies100 = LocalChannelCatalog.PublishedLobbies(includeSpecialLobbies: true, includeRaids: true, includeClient110: false).ToArray();
        if (lobbies100.Any(c => c.Id is 80 or 88))
            throw new InvalidOperationException("100-cap channel catalog must not expose 110CN channels 80/88");

        var lobbies110 = LocalChannelCatalog.PublishedLobbies(includeSpecialLobbies: true, includeRaids: true, includeClient110: true).ToArray();
        if (!lobbies110.Any(c => c.Id == 80 && c.Town == 141 && c.AllowsArea(50)))
            throw new InvalidOperationException("110CN catalog missing channel 80 (Town 141, areas 0..50)");
        if (!lobbies110.Any(c => c.Id == 88 && c.Town == 170 && c.AllowsArea(2)))
            throw new InvalidOperationException("110CN catalog missing channel 88 (Town 170, areas 0..2)");
        int totalPublished110 = 4 + lobbies110.Length; // 19,251,252,63 + lobbies
        if (totalPublished110 > 32)
            throw new InvalidOperationException($"110CN total channels {totalPublished110} exceeds 32 directory limit");

        // 1b. 验证全部已发布 110CN 频道类型（含 80 贵族机要、88 代号：盖波加）均能通过 LocalEntryPackets.Login 校验
        byte[] allChannelTypes110 = [1, 8, 13, 63, .. lobbies110.Select(c => c.Type)];
        foreach (byte chType in allChannelTypes110)
        {
            byte[] login = LocalEntryPackets.Login((uint)(10000 + chType), chType, advertisedAddress: "127.0.0.2");
            if (login.Length != 54 || login[3] != chType)
                throw new InvalidOperationException($"LocalEntryPackets.Login failed for channelType={chType}");
        }

        // Both supported directory profiles have an exact independent identity set:
        // 22 native channels, or the complete 32-channel legacy-content extension.
        const string sampleScript = """
            [server] 1
               19   `<4::channel_info_dname_0>`   1   `[elven_guard]`   0   0   0   0   0   0   0   0   0   0   0   ``
               501   `<chn_channel_info_039>`   13   `[pvp]`   0   0   0   0   0   0   0   0   0   0   0   ``
               252   `<chn_channel_info_045>`   8   `[pvp]`   0   0   0   0   0   50   90   0   0   0   0   ``
            [/server]
            """;
        var catalog110 = LocalChannelCatalog.Parse(sampleScript, includeOculus: true, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        ushort[] nativeIds = [11,12,13,14,15,16,17,19,36,52,69,72,80,81,82,83,84,87,88,91,251,252];
        ushort[] legacyIds = [23,32,45,50,63,67,68,73,76,78];
        bool extended = catalog110.Entries.Any(row => row.Id == 23);
        var expectedIds = nativeIds.Concat(extended ? legacyIds : []).Order().ToArray();
        Check.True(catalog110.Entries.Select(row => row.Id).Order().SequenceEqual(expectedIds),
            "110CN directory must contain the entire selected profile without missing, duplicate or unknown channels");
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var gb18030 = System.Text.Encoding.GetEncoding(54936);
        string script110 = gb18030.GetString(catalog110.ChannelScriptFor(client110Bridge: true));
        string script100 = gb18030.GetString(catalog110.ChannelScriptFor(client110Bridge: false));
        if (!script110.Contains("252 `排位决斗场`   8   `[pvp]`   0   0   0   0   0   50   110", StringComparison.Ordinal))
            throw new InvalidOperationException("110CN channel script must allow up to Lv110 for ranked duel (252)");
        foreach (string expected in new[]
        {
            "11 `贝尔玛尔公国`   22   `[bel_myre_duchy]`",
            "12 `凡内斯王国`   22   `[pennes_kingdom]`",
            "13 `第七帝国`   22   `[ziben_kingdom]`",
            "14 `魔界`   22   `[evildom_world]`",
            "15 `德洛斯帝国`   22   `[empire_de_los]`",
            "16 `瓦哈伊特`   22   `[wahrheit]`",
            "19 `神界`   22   `[seon]`",
            "17 `神界 (高级地下城)`   22   `[higher_seon]`",
            "36 `交易 - 拍卖行`   36   `[none]`",
            "52 `五陵`   52",
            "69 `云上长安`   69",
            "72 `流放者山脉`   72",
            "80 `贵族机要`   80",
            "87 `未知之森`   87",
            "88 `代号：盖波加`   88",
            "81 `伊斯大陆`   81",
            "84 `次元回廊`   84",
            "91 `幽暗岛`   91",
            "83 `机械崛起：开战`   83",
            "82 `巴卡尔攻坚战`   82"
        })
        {
            if (!script110.Contains(expected, StringComparison.Ordinal))
                throw new InvalidOperationException($"110CN channel script missing expected row fragment: {expected}");
        }
        Check.Equal(extended, script110.Contains("63 `洞察之眼`", StringComparison.Ordinal));
        Check.Equal(extended, script110.Contains("23 `安徒恩`", StringComparison.Ordinal));
        if (!script100.Contains("252 `排位决斗场`   8   `[pvp]`   0   0   0   0   0   50   100", StringComparison.Ordinal)
            || !script100.Contains("63 `洞察之眼` 63 `[the_oculus]`   0   0   0   0   0   100   100", StringComparison.Ordinal))
            throw new InvalidOperationException("100-cap channel script must preserve 50..100 and 100..100 level bounds");

        // Every advertised channel must have exactly one registered endpoint.
        var opts110 = new ServerOptions { Client110BridgeEnabled = true, GamePort = 27019 };
        opts110.ConfigureLocalGameChannels(includeSpecialLobbies: true, includeRaids: true);
        Check.True(opts110.AdditionalGameChannels.Keys.Order().SequenceEqual(expectedIds.Where(id => id != 19).Select(id => (int)id)),
            "110CN registered ports must match the independently specified directory profile");
        byte[] dir110 = catalog110.Directory(id => id == LocalChannelCatalog.TownId ? opts110.GamePort : opts110.AdditionalGameChannels[id], "127.0.0.2", client110Bridge: true);
        if (dir110.Length != 20 + 64 * expectedIds.Length)
            throw new InvalidOperationException($"110CN opcode18 directory length mismatch: {dir110.Length}");

        // 2. 验证真实 110CN Script.pvf（本机存在时实测加载全部 9 门 54 张副本 + 盖波加 F4 双迷宫切换）
        string? pvfPath = new[]
        {
            @"C:\Games\110CN\110CN\Script.pvf",
            @"C:\Games\110CN\analysis-20261123\startup-recovery\pvf-candidates\20261125-danjin-grades\Script.pvf"
        }.FirstOrDefault(File.Exists);
        const string profilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (pvfPath is not null && File.Exists(profilePath))
        {
            using var provider = new PvfResourceProvider(pvfPath, clientProfilePath: profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
            var questCatalog = new LocalQuestCatalog(provider);
            questCatalog.Prepare();
            var catalog = new LocalDungeonCatalog(provider, questCatalog);
            var ch = MakeTestCharacter(110, 140, 2);

            (int Gate, uint[] Expected)[] checks =
            [
                (323, [400001561u, 400001392u]),
                (325, LocalDungeonCatalog.NoblesseCodeBoardDungeonIds),
                (328, [100002627u]),
                (340, [100003221u, 100003220u, 100003294u, 100003295u, 100003296u, 100003297u, 400002192u, 400002193u]),
                (346, [100003315u]),
                (350, [100003305u, 100003395u]),
                (355, [100003322u, 100003323u, 100003324u, 100003325u]),
                (356, [100003312u]),
                (357, [100003318u])
            ];

            foreach (var (gate, expected) in checks)
            {
                var avail = catalog.AvailableForCharacter(gate, ch);
                foreach (uint id in expected)
                {
                    if (!avail.Contains(id))
                        throw new InvalidOperationException($"Real 110CN PVF missing advanced dungeon {id} on gate {gate}");
                    byte difficulty = id switch
                    {
                        100003220u or 100003296u or 400002193u => 1,
                        100003294u or 100003297u => 2,
                        _ => 0
                    };
                    var candidate = ch;
                    ImmutableArray<ushort> eligibleQuests = [];
                    if (id == 100003395)
                    {
                        // This is the quest-only Arbitrator maze, not the repeatable abyss.
                        var quest = questCatalog.Get(21117)!;
                        candidate = ch with { Gameplay = ch.Gameplay with { Quests = LocalQuestState.Empty with
                            { Cleared = quest.Required.First().ToImmutableDictionary(q => q, _ => (byte)1) } } };
                        candidate = LocalQuestsRules.Accept(candidate,
                            new LocalAssetsSnapshot(Guid.NewGuid(), 1, candidate.Id, candidate.Revision, []), quest, questCatalog);
                        eligibleQuests = [21117];
                    }
                    var def = catalog.GetForCharacter(gate, id, candidate, 0, eligibleQuests, difficulty);
                    if (def is null || def.Rooms.IsDefaultOrEmpty)
                        throw new InvalidOperationException($"Real 110CN PVF failed to load rooms for dungeon {id} on gate {gate}");
                }
            }

            // 盖波加 F4 (100003325) 双迷宫实测：难度 0~2 走 Maze 0 (2 房, boss=100008839)，难度 3 走 Maze 1 (5 房 4x2, boss=100008824 含 109015730 & 109015736)
            var gbF4Diff0 = catalog.GetForCharacter(355, 100003325u, ch, 0, [], 0)
                ?? throw new InvalidOperationException("Real PVF failed to load 100003325 diff 0");
            var gbF4Diff2 = catalog.GetForCharacter(355, 100003325u, ch, 0, [], 2)
                ?? throw new InvalidOperationException("Real PVF failed to load 100003325 diff 2");
            var gbF4Diff3 = catalog.GetForCharacter(355, 100003325u, ch, 0, [], 3)
                ?? throw new InvalidOperationException("Real PVF failed to load 100003325 diff 3");

            if (gbF4Diff0.MazeIndex != 0 || gbF4Diff2.MazeIndex != 0 || gbF4Diff0.Rooms.Length != 2)
                throw new InvalidOperationException($"100003325 diff 0/2 must use Maze 0 (2 rooms), got maze={gbF4Diff0.MazeIndex}/{gbF4Diff2.MazeIndex}, rooms={gbF4Diff0.Rooms.Length}");
            if (gbF4Diff3.MazeIndex != 1 || gbF4Diff3.Rooms.Length != 5)
                throw new InvalidOperationException($"100003325 diff 3 must use Maze 1 (5 rooms), got maze={gbF4Diff3.MazeIndex}, rooms={gbF4Diff3.Rooms.Length}");
            var phase4BossRoom = gbF4Diff3.Rooms.Single(r => r.X == gbF4Diff3.BossX && r.Y == gbF4Diff3.BossY);
            if (phase4BossRoom.MapId != 100008824u
                || !phase4BossRoom.Monsters.Any(m => m.Code == 109015730u)
                || !phase4BossRoom.Monsters.Any(m => m.Code == 109015736u))
            {
                throw new InvalidOperationException($"100003325 Maze 1 boss room mismatch: map={phase4BossRoom.MapId}");
            }
        }

        return Task.CompletedTask;
    }

    private static async Task GaeBolgAndNoblesseClearAndExitFixes()
    {
        // 1. 博尔特MX-3 (400001974 map400005315 & 暮色 100003315 map100008790)：仅击杀核心 RealBoss 即可清房，无视地图外 10 只备用分身
        var voltOrigRoom = new LocalDungeonRoom(0, 0, 400005315u,
        [
            new LocalDungeonMonster(407003975u, 110, 3, BlocksRoom: true),
            .. Enumerable.Range(0, 10).Select(static _ => new LocalDungeonMonster(407003792u, 110, 3, BlocksRoom: true))
        ]);
        var dummySession = Guid.NewGuid();
        var voltOrigDef = new LocalDungeonDefinition(400001974u, 1, 0, 0, 0, voltOrigRoom) { Rooms = [voltOrigRoom] };
        var voltOrigRun = new LocalDungeonState(dummySession, 1, 1001, LocalDungeonPhase.Ready, 325, [400001974u])
        {
            Definition = voltOrigDef,
            Room = voltOrigRoom,
            ActorFirst = 402
        };
        if (LocalDungeonCombatRules.Client110CoreBossCleared(voltOrigRun with { DeadActors = [403] }, voltOrigRoom))
            throw new InvalidOperationException("VoltMX-3 clone kill must NOT clear room");
        var voltOrigCleared = voltOrigRun with { DeadActors = [402] };
        if (!LocalDungeonCombatRules.Client110CoreBossCleared(voltOrigCleared, voltOrigRoom)
            || !LocalDungeonCombatRules.IsDungeonClearedAfterRoomClear(voltOrigRun, voltOrigCleared, voltOrigRoom, roomCleared: true, cinematic: false))
            throw new InvalidOperationException("VoltMX-3 RealBoss (407003975) kill must clear room and dungeon");

        var voltSemiRoom = new LocalDungeonRoom(1, 1, 100008790u,
        [
            new LocalDungeonMonster(109015863u, 110, 3, BlocksRoom: true),
            .. Enumerable.Range(0, 10).Select(static _ => new LocalDungeonMonster(109015864u, 110, 3, BlocksRoom: true))
        ]);
        var queenSemiRoom = new LocalDungeonRoom(5, 1, 100008800u,
        [
            new LocalDungeonMonster(109015855u, 110, 3, BlocksRoom: true),
            new LocalDungeonMonster(109015856u, 110, 0, BlocksRoom: true),
            new LocalDungeonMonster(109015857u, 110, 0, BlocksRoom: true),
            new LocalDungeonMonster(109015858u, 110, 0, BlocksRoom: true)
        ]);
        var semiDef = new LocalDungeonDefinition(100003315u, 1, 0, 5, 1, voltSemiRoom) { Rooms = [voltSemiRoom, queenSemiRoom] };
        var semiVoltRun = new LocalDungeonState(dummySession, 1, 1001, LocalDungeonPhase.Ready, 346, [100003315u])
        {
            Definition = semiDef,
            Room = voltSemiRoom,
            ActorFirst = 402
        };
        if (!LocalDungeonCombatRules.Client110CoreBossCleared(semiVoltRun with { DeadActors = [402] }, voltSemiRoom))
            throw new InvalidOperationException("Twilight VoltMX-3 RealBoss (109015863) kill must clear room");
        if (LocalDungeonCombatRules.IsDungeonClearedAfterRoomClear(semiVoltRun, semiVoltRun with { DeadActors = [402] }, voltSemiRoom, roomCleared: true, cinematic: false))
            throw new InvalidOperationException("Twilight non-boss room (1,1) clear must NOT clear dungeon yet");

        // 2. 破坏之王后 (400001978 map400005386 & 暮色 100003315 map100008800)：仅击杀主体即可通关，无视地图外 3 个部件
        var semiQueenRun = semiVoltRun with { Room = queenSemiRoom };
        ushort semiQueenActor = LocalDungeonNavigation.ActorBase(semiQueenRun);
        var semiQueenDead = semiQueenRun with { DeadActors = [semiQueenActor] };
        if (!LocalDungeonCombatRules.Client110CoreBossCleared(semiQueenDead, queenSemiRoom)
            || !LocalDungeonCombatRules.IsDungeonClearedAfterRoomClear(semiQueenRun, semiQueenDead, queenSemiRoom, roomCleared: true, cinematic: false))
            throw new InvalidOperationException("Twilight QueenDestroyer (109015855) kill must clear room and dungeon");

        var origQueenRoom = new LocalDungeonRoom(0, 0, 400005386u,
        [
            new LocalDungeonMonster(407003785u, 110, 3, BlocksRoom: true),
            new LocalDungeonMonster(407003786u, 110, 0, BlocksRoom: true),
            new LocalDungeonMonster(407003787u, 110, 0, BlocksRoom: true),
            new LocalDungeonMonster(407003788u, 110, 0, BlocksRoom: true)
        ]);
        var origQueenDef = new LocalDungeonDefinition(400001978u, 1, 0, 0, 0, origQueenRoom) { Rooms = [origQueenRoom] };
        var origQueenRun = new LocalDungeonState(dummySession, 1, 1001, LocalDungeonPhase.Ready, 325, [400001978u])
        {
            Definition = origQueenDef,
            Room = origQueenRoom,
            ActorFirst = 402
        };
        if (!LocalDungeonCombatRules.IsDungeonClearedAfterRoomClear(origQueenRun, origQueenRun with { DeadActors = [402] }, origQueenRoom, roomCleared: true, cinematic: false))
            throw new InvalidOperationException("Original QueenDestroyer (407003785) kill must clear dungeon");

        // 3. 原版贵族机要任务格 (400002003)：清完场内可见阻塞怪（忽略地图外 DummyBoss 407003980 / Sniper 407004030）即通关且能合成结算
        var missionRoom = new LocalDungeonRoom(0, 0, 400005400u,
        [
            new LocalDungeonMonster(407003980u, 110, 3, BlocksRoom: true),
            new LocalDungeonMonster(407004030u, 110, 0, BlocksRoom: true),
            new LocalDungeonMonster(407003801u, 110, 0, BlocksRoom: true),
            new LocalDungeonMonster(407003802u, 110, 0, BlocksRoom: true)
        ]);
        var missionDef = new LocalDungeonDefinition(400002003u, 1, 0, 0, 0, missionRoom) { Rooms = [missionRoom] };
        var missionRun = new LocalDungeonState(dummySession, 1, 1001, LocalDungeonPhase.Ready, 325, [400002003u])
        {
            Definition = missionDef,
            Room = missionRoom,
            ActorFirst = 402
        };
        if (LocalDungeonCombatRules.Client110CoreBossCleared(missionRun with { DeadActors = [404] }, missionRoom))
            throw new InvalidOperationException("Mission cell with 1/2 visible blocking monsters dead must NOT clear");
        var missionCleared = missionRun with { DeadActors = [404, 405], DungeonCleared = true };
        if (!LocalDungeonCombatRules.IsDungeonClearedAfterRoomClear(missionRun, missionCleared, missionRoom, roomCleared: true, cinematic: false)
            || LocalDungeonSettlementRules.ScriptedSettlementActor(missionCleared) is not 405)
            throw new InvalidOperationException("Mission cell with all visible monsters dead must clear and synthesize settlement actor 405");

        // 4. 盖波加 F4 4 阶段 (100003325 Maze 1 map100008824)：击杀 109015730 或 109015736 即通关并可合成结算
        var gbPhase4BossRoom = new LocalDungeonRoom(0, 0, 100008824u,
        [
            new LocalDungeonMonster(109015730u, 110, 3, BlocksRoom: true),
            new LocalDungeonMonster(109015883u, 110, 0, BlocksRoom: true),
            new LocalDungeonMonster(109015736u, 110, 3, BlocksRoom: true)
        ]);
        var gbPhase4Def = new LocalDungeonDefinition(100003325u, 1, 0, 0, 0, gbPhase4BossRoom)
        {
            MazeIndex = 1,
            Rooms = [gbPhase4BossRoom]
        };
        var gbPhase4Run = new LocalDungeonState(dummySession, 1, 1001, LocalDungeonPhase.Ready, 355, [100003325u])
        {
            Definition = gbPhase4Def,
            Room = gbPhase4BossRoom,
            ActorFirst = 402
        };
        var gbPhase4Cleared = gbPhase4Run with { DeadActors = [402], DungeonCleared = true };
        if (!LocalDungeonCombatRules.IsDungeonClearedAfterRoomClear(gbPhase4Run, gbPhase4Cleared, gbPhase4BossRoom, roomCleared: true, cinematic: false)
            || LocalDungeonSettlementRules.ScriptedSettlementActor(gbPhase4Cleared) is not 402)
            throw new InvalidOperationException("GaeBolg F4 phase4 core kill (109015730) must clear dungeon and resolve settlement actor 402");

        // 5. 盖波加 ACK2098 确认位 (action=4 -> isConfirmed=0; action=2 -> isConfirmed=1) + F1 电梯房自动推进 F2 + F4 C42 通关退图
        var submittedCommands = new List<SessionCommand>();
        var gbSession = new GameSession(64, new RecordingSeedExecutor(submittedCommands));
        var gbChar = WithFame(MakeTestCharacter(110, 170, 2), 31488);
        var gbAcc = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, gbSession.Id, 1, LocalEntryPhase.Selected, [gbChar], gbChar);
        var gbCh = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(170, 2, 565, 234, 0))
        {
            SpecialChannelId = 88,
            PendingPlacement = false
        };
        await gbSession.SubmitAsync(new SeedStateCommand(gbAcc, gbCh));
        var gbOutbound = new List<WirePacket>();
        var gbCtx = new RouteContext(gbSession, (raw, _) =>
        {
            gbOutbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = 88,
            Client110Bridge = true
        };
        var forwardedC15Targets = new List<uint>();
        var forwardedC16Entries = new List<(uint Dungeon, byte Difficulty)>();
        var gbFallback = new DelegateHandler(async (pkt, ctx) =>
        {
            if (pkt.Opcode == 15 && pkt.Body.Length >= 4)
                forwardedC15Targets.Add(BinaryPrimitives.ReadUInt32LittleEndian(pkt.Body));
            if (pkt.Opcode == 16 && pkt.Body.Length >= 5)
                forwardedC16Entries.Add((BinaryPrimitives.ReadUInt32LittleEndian(pkt.Body), pkt.Body[4]));
            if (pkt.Opcode is 42 or 72)
                await ctx.Session.SubmitAsync(new SeedStateCommand(LocalDungeonState.Empty));
            return new RouteResult("InnerOk", "ok");
        });
        var gbRoutes = Client110AdvancedDungeonModule.Routes(
            new ushort[] { 4, 15, 16, 35, 36, 39, 42, 45, 46, 72, 117, 120, 143, 1735 }
                .Select(op => new KeyValuePair<RouteKey, IFrameHandler>(new(TransportKind.Game, PacketDirection.ClientToServer, 1, op), gbFallback)),
            () => new DateTimeOffset(2026, 11, 27, 0, 0, 0, TimeSpan.Zero))
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
        var gbHarness = new Harness(gbSession, gbCtx, gbRoutes, gbOutbound);

        submittedCommands.Clear();
        await gbHarness.SendAsync(2097, []);
        var startRejection = gbOutbound.Single(p => p.Class == 1 && p.Opcode == 2097).Body;
        if (startRejection.Length != 23 || startRejection[0] != 0
            || gbOutbound.Any(p => p.Opcode == 2361) || submittedCommands.Count != 0)
            throw new InvalidOperationException("GaeBolg must reject 31488 fame before charging entry fatigue or starting the run");

        gbOutbound.Clear();
        await gbHarness.SendAsync(16, new PacketWriter(21).U32(100003322).Raw(new byte[17]).Bytes());
        var enterRejection = gbOutbound.Single(p => p.Class == 1 && p.Opcode == 16).Body;
        if (enterRejection.Length != 4 || enterRejection[0] != 0 || forwardedC16Entries.Count != 0)
            throw new InvalidOperationException("GaeBolg must reject direct C16 below the fame requirement before forwarding entry");

        gbChar = WithFame(gbChar, 31489);
        gbAcc = gbAcc with { Characters = [gbChar], Selected = gbChar };
        await gbSession.SubmitAsync(new SeedStateCommand(gbAcc));
        gbOutbound.Clear();
        await gbHarness.SendAsync(2097, []);
        await gbHarness.SendAsync(2098, new PacketWriter(21).Raw(Garbage13(0x80)).U32(2).I32(2).Bytes());
        gbOutbound.Clear();
        await gbHarness.SendAsync(2098, new PacketWriter(21).Raw(Garbage13(0x81)).U32(4).I32(-1).Bytes());
        var ack2098Open = gbOutbound.Single(p => p.Class == 1 && p.Opcode == 2098);
        if (ack2098Open.Body.Length != 18 || ack2098Open.Body[9] != 0
            || BinaryPrimitives.ReadUInt32LittleEndian(ack2098Open.Body.AsSpan(14, 4)) != 30)
            throw new InvalidOperationException($"ACK2098 action=4 must return isConfirmed=0 and 30s timer so UI stays open, got confirmed={ack2098Open.Body[9]}");

        // 模拟处于盖波加 F1 (100003322) 电梯房：C2098(action=2, value=3) 仅保存难度并关窗，不提前强行切图
        var gbF1Room = new LocalDungeonRoom(2, 0, 100008831u, [new LocalDungeonMonster(109015735u, 110, 3, BlocksRoom: true)]);
        var gbF1Def = new LocalDungeonDefinition(100003322u, 1, 0, 2, 0, gbF1Room) { Rooms = [gbF1Room] };
        var gbF1Run = new LocalDungeonState(gbSession.Id, 1, 1001, LocalDungeonPhase.Ready, 355, [100003322u])
        {
            Definition = gbF1Def,
            Room = gbF1Room,
            DungeonCleared = true
        };
        await gbSession.SubmitAsync(new SeedStateCommand(gbF1Run));
        submittedCommands.Clear();
        gbOutbound.Clear();
        await gbHarness.SendAsync(2098, new PacketWriter(21).Raw(Garbage13(0x82)).U32(3).I32(3).Bytes());
        var ack2098Preview = gbOutbound.Single(p => p.Class == 1 && p.Opcode == 2098);
        var previewProjection = gbOutbound.Single(p => p.Class == 0 && p.Opcode == 2361).Body;
        if (BinaryPrimitives.ReadInt16LittleEndian(ack2098Preview.Body.AsSpan(7)) != 3
            || BinaryPrimitives.ReadUInt32LittleEndian(previewProjection.AsSpan(16)) != 2)
            throw new InvalidOperationException("GaeBolg difficulty preview must echo the hovered difficulty and preserve the confirmed difficulty");

        gbOutbound.Clear();
        await gbHarness.SendAsync(2098, new PacketWriter(21).Raw(Garbage13(0x82)).U32(2).I32(3).Bytes());
        var ack2098Confirm = gbOutbound.Single(p => p.Class == 1 && p.Opcode == 2098);
        if (ack2098Confirm.Body[9] != 1)
            throw new InvalidOperationException("ACK2098 action=2 must return isConfirmed=1 at offset 9");
        if (submittedCommands.Any(c => c is LocalDungeonEnterCommand))
            throw new InvalidOperationException("GaeBolg elevator C2098(action=2) must NOT prematurely force dungeon enter before C2061 warp");
        // 踩上 F1 电梯传送光柱发 C2061(100003323, 0, 0..0) -> ACK2061([1]) + 计分 F1(160) + 推进 F2 (StartRoomOverride=null)
        submittedCommands.Clear();
        gbOutbound.Clear();
        byte[] c2061F2 = new PacketWriter(45).Raw(Garbage13(0x83)).I32(100003323).U32(0).I32(0).I32(0).I32(0).I32(0).I32(0).I32(0).Bytes();
        await gbHarness.SendAsync(Client110BakalRaidPackets.DungeonDirectMoveOpcode, c2061F2);
        var ack2061 = gbOutbound.Single(p => p.Class == 1 && p.Opcode == Client110BakalRaidPackets.DungeonDirectMoveOpcode);
        if (ack2061.Body.Length != 1 || ack2061.Body[0] != 1)
            throw new InvalidOperationException("GaeBolg elevator C2061 must reply with ACK [1]");
        var n2361Next = gbOutbound.Last(p => p.Class == 0 && p.Opcode == 2361);
        if (BinaryPrimitives.ReadInt32LittleEndian(n2361Next.Body.AsSpan(0, 4)) != 1
            || BinaryPrimitives.ReadUInt32LittleEndian(n2361Next.Body.AsSpan(0x10, 4)) != 3
            || BinaryPrimitives.ReadUInt32LittleEndian(n2361Next.Body.AsSpan(0x14, 4)) != 160)
            throw new InvalidOperationException("GaeBolg F1 elevator C2061 must advance stage to 1, diff=3 and award F1 diff=2 score=160");
        var f2Enter = submittedCommands.OfType<LocalDungeonEnterCommand>().SingleOrDefault();
        if (submittedCommands.Any(c => c is LocalDungeonSelectCommand)
            || f2Enter is not { Dungeon: 100003323u, Difficulty: 3, DirectMoveReplaceActive: true, StartRoomOverride: null,
                SharedIdentity: not null } || !ReferenceEquals(f2Enter.ExpectedPriorRun, gbF1Run))
            throw new InvalidOperationException("GaeBolg F1 elevator C2061 must direct-move into F2 (100003323) with difficulty=3 and StartRoomOverride=null");

        // 验证频道 88 等候区续战 C15(100003322) / C16(100003322) 自动重映射到当前阶段 F2 (100003323)，杜绝重回第 1 区打转
        forwardedC15Targets.Clear();
        forwardedC16Entries.Clear();
        await gbHarness.SendAsync(15, new PacketWriter(4).U32(100003322u).Bytes());
        byte[] c16Raw = new byte[21];
        BinaryPrimitives.WriteUInt32LittleEndian(c16Raw, 100003322u);
        c16Raw[4] = 0;
        await gbHarness.SendAsync(16, c16Raw);
        if (forwardedC15Targets.SingleOrDefault() != 100003323u
            || forwardedC16Entries.SingleOrDefault() != (100003323u, (byte)3))
            throw new InvalidOperationException("Channel 88 waiting-area C15/C16 for 100003322 must remap to current GaeBolg stage F2 (100003323, diff=3)");

        // 验证 F3 -> F4 3 阶段 (diff=2) 电梯 C2061(100003325)：有效副本难度自动映射为 3（双端一致加载 Maze 1 四面盖波加）
        var gbF3Elevator = new LocalDungeonRoom(1, 0, 100008837u, []);
        await gbSession.SubmitAsync(new SeedStateCommand(gbF1Run with
        {
            Definition = new LocalDungeonDefinition(100003324u, 1, 0, 1, 0, gbF3Elevator) { Rooms = [gbF3Elevator] },
            Room = gbF3Elevator
        }));
        await gbHarness.SendAsync(2098, new PacketWriter(21).Raw(Garbage13(0x84)).U32(2).I32(2).Bytes());
        submittedCommands.Clear();
        gbOutbound.Clear();
        byte[] c2061F4 = new PacketWriter(45).Raw(Garbage13(0x85)).I32(100003325).U32(2).I32(0).I32(0).I32(0).I32(0).I32(0).I32(0).Bytes();
        await gbHarness.SendAsync(Client110BakalRaidPackets.DungeonDirectMoveOpcode, c2061F4);
        var f4Enter = submittedCommands.OfType<LocalDungeonEnterCommand>().SingleOrDefault();
        if (f4Enter is not { Dungeon: 100003325u, Difficulty: 3, DirectMoveReplaceActive: true, StartRoomOverride: null })
            throw new InvalidOperationException("GaeBolg F4 stage3 (diff=2) C2061 must map effective dungeon difficulty to 3 so both ends load Maze 1");
        var f4EnterN2361 = gbOutbound.Last(p => p.Class == 0 && p.Opcode == 2361);
        if (f4EnterN2361.Body[0x35] != 0)
            throw new InvalidOperationException("GaeBolg F4 entry before killing Herz must keep N2361[+0x35] (isClearedHerz) = 0");

        // F4 3/4 阶段击杀赫兹 (109015883, actor 403, 盖波加本体 402 尚存活 -> DungeonCleared=false)：
        // 绝不提前下发 N2362，必须立即广播 N2361[+0x35]=1 驱动客户端 c:is_cleared_herz=1 唤出盖波加本体，且幂等防重；
        // 中途未通关撤退 (C42) 亦保留 N2361[+0x35]=1 以便重进直接跳过赫兹。
        var gbHerzKilled = gbPhase4Run with { Owner = gbSession.Id, DeadActors = [403], DungeonCleared = false };
        await gbSession.SubmitAsync(new SeedStateCommand(gbHerzKilled));
        gbOutbound.Clear();
        await gbHarness.SendAsync(39, []);
        if (gbOutbound.Any(p => p.Class == 0 && p.Opcode == 2362))
            throw new InvalidOperationException("Killing Herz (109015883) in F4 Maze 1 must NOT emit N2362 before GaeBolg body dies");
        var herzN2361 = gbOutbound.SingleOrDefault(p => p.Class == 0 && p.Opcode == 2361)
            ?? throw new InvalidOperationException("Killing Herz (109015883) in F4 Maze 1 must immediately broadcast N2361");
        if (herzN2361.Body[0x35] != 1
            || BinaryPrimitives.ReadInt32LittleEndian(herzN2361.Body.AsSpan(0, 4)) != 3
            || BinaryPrimitives.ReadInt32LittleEndian(herzN2361.Body.AsSpan(4, 4)) != 2)
            throw new InvalidOperationException("Killing Herz must broadcast N2361(stage=3, state=2, +0x35=1) to set c:is_cleared_herz=1 and wake GaeBolg");

        gbOutbound.Clear();
        await gbHarness.SendAsync(39, []);
        if (gbOutbound.Any(p => p.Class == 0 && p.Opcode == 2361))
            throw new InvalidOperationException("Repeated C39 after Herz already cleared must be idempotent without duplicate N2361");

        gbOutbound.Clear();
        await gbHarness.SendAsync(42, []);
        var retreatN2361 = gbOutbound.Last(p => p.Class == 0 && p.Opcode == 2361);
        if (retreatN2361.Body[0x35] != 1)
            throw new InvalidOperationException("Mid-fight F4 retreat after Herz kill must preserve N2361[+0x35]=1 for direct GaeBolg re-entry");

        // 盖波加 F4 (100003325) 本体通关 (C39) -> 广播 N2362 + N2361(stage=3, state=3, subState=1, +0x35=1) -> C1645(1) -> 切 state=5, subState=1 + 补发 N2362 + 传回等候区 (170, 2)
        await gbSession.SubmitAsync(new SeedStateCommand(gbPhase4Cleared with { Owner = gbSession.Id, DeadActors = [402, 403] }));
        gbOutbound.Clear();
        await gbHarness.SendAsync(39, []);
        var f4N2362 = gbOutbound.SingleOrDefault(p => p.Class == 0 && p.Opcode == 2362)
            ?? throw new InvalidOperationException("GaeBolg F4 clear must emit N2362 clear reward notice");
        var f4N2361 = gbOutbound.LastOrDefault(p => p.Class == 0 && p.Opcode == 2361)
            ?? throw new InvalidOperationException("GaeBolg F4 clear must emit N2361 victory state");
        if (BinaryPrimitives.ReadInt32LittleEndian(f4N2361.Body.AsSpan(0, 4)) != 3
            || BinaryPrimitives.ReadInt32LittleEndian(f4N2361.Body.AsSpan(4, 4)) != 3
            || BinaryPrimitives.ReadUInt32LittleEndian(f4N2361.Body.AsSpan(8, 4)) != 1
            || f4N2361.Body[0x35] != 1)
            throw new InvalidOperationException("GaeBolg F4 clear must emit N2361(stage=3, state=3, subState=1, +0x35=1) to trigger victory animation and C1645");

        gbOutbound.Clear();
        await gbHarness.SendAsync(Client110LegionPreBakalPackets.PartyMovieSkipOpcode, [1]);
        int idxSkipTown = gbOutbound.FindIndex(p => p.Class == 0 && p.Opcode == LocalEntryPackets.TownOpcode);
        int idxSkipN2361 = gbOutbound.FindIndex(p => p.Class == 0 && p.Opcode == 2361);
        int idxSkipN2362 = gbOutbound.FindIndex(p => p.Class == 0 && p.Opcode == 2362);
        if (idxSkipTown < 0 || idxSkipN2361 < 0 || idxSkipN2362 < 0 || idxSkipTown > idxSkipN2361 || idxSkipN2361 > idxSkipN2362)
            throw new InvalidOperationException("GaeBolg C1645 must emit Town(170,2) -> N2361(state=5) -> N2362 in order");
        var skipN2361 = gbOutbound[idxSkipN2361];
        if (BinaryPrimitives.ReadInt32LittleEndian(skipN2361.Body.AsSpan(4, 4)) != 5
            || BinaryPrimitives.ReadUInt32LittleEndian(skipN2361.Body.AsSpan(8, 4)) != 1)
            throw new InvalidOperationException("GaeBolg C1645 must advance N2361 to state=5, subState=1 so 0x22e reward panel stays open in waiting area");
        var skipTown = gbOutbound[idxSkipTown];
        if (BinaryPrimitives.ReadUInt32LittleEndian(skipTown.Body.AsSpan(0, 4)) != 170
            || BinaryPrimitives.ReadUInt32LittleEndian(skipTown.Body.AsSpan(4, 4)) != 2)
            throw new InvalidOperationException("GaeBolg C1645 return town must be Town 170 Area 2");

        // 切回等候区后首次 C35 城镇落地同步必须补发 N2361(state=5) -> N2362 以拉起城镇重建后的 0x22e mode=4 翻牌面板，二次 C35 幂等去重
        gbOutbound.Clear();
        await gbHarness.SendAsync(35, []);
        int idxLandN2361 = gbOutbound.FindIndex(p => p.Class == 0 && p.Opcode == 2361);
        int idxLandN2362 = gbOutbound.FindIndex(p => p.Class == 0 && p.Opcode == 2362);
        if (idxLandN2361 < 0 || idxLandN2362 < 0 || idxLandN2361 > idxLandN2362)
            throw new InvalidOperationException("GaeBolg waiting-area C35 landing must emit N2361(state=5) -> N2362 to open 0x22e reward panel");
        gbOutbound.Clear();
        await gbHarness.SendAsync(35, []);
        if (gbOutbound.Any(p => p.Class == 0 && p.Opcode == 2362))
            throw new InvalidOperationException("Subsequent waiting-area C35 must not repeatedly spam N2362");

        // 盖波加 F4 (100003325) 在 state=5 后再次手动 C42 退图 -> 必须重置 stage=-1, state=7, +0x35=0
        await gbSession.SubmitAsync(new SeedStateCommand(gbPhase4Cleared with { Owner = gbSession.Id }));
        gbOutbound.Clear();
        await gbHarness.SendAsync(42, []);
        var n2361Reset = gbOutbound.LastOrDefault(p => p.Class == 0 && p.Opcode == 2361)
            ?? throw new InvalidOperationException("GaeBolg F4 cleared C42 exit must emit reset N2361");
        if (BinaryPrimitives.ReadInt32LittleEndian(n2361Reset.Body.AsSpan(0, 4)) != -1
            || BinaryPrimitives.ReadInt32LittleEndian(n2361Reset.Body.AsSpan(4, 4)) != 7
            || n2361Reset.Body[0x35] != 0)
            throw new InvalidOperationException("GaeBolg F4 cleared C42 exit must reset stage=-1, state=7 and +0x35=0");

        // 盖波加 F4 未经 C1645 直接 C42 退图：必须切入 state=5, subState=1 并保留 N2362，绝不秒发 state=7 关翻牌窗
        await gbHarness.SendAsync(2097, []);
        await gbSession.SubmitAsync(new SeedStateCommand(gbPhase4Cleared with { Owner = gbSession.Id, DeadActors = [402, 403] }));
        gbOutbound.Clear();
        await gbHarness.SendAsync(42, []);
        var directExitN2361 = gbOutbound.LastOrDefault(p => p.Class == 0 && p.Opcode == 2361)
            ?? throw new InvalidOperationException("GaeBolg F4 direct C42 exit without C1645 must emit N2361(state=5)");
        if (BinaryPrimitives.ReadInt32LittleEndian(directExitN2361.Body.AsSpan(4, 4)) != 5
            || BinaryPrimitives.ReadUInt32LittleEndian(directExitN2361.Body.AsSpan(8, 4)) != 1
            || !gbOutbound.Any(p => p.Class == 0 && p.Opcode == 2362))
            throw new InvalidOperationException("GaeBolg F4 direct C42 exit without C1645 must keep state=5, subState=1 and emit N2362 instead of resetting to state=7");

        // 盖波加 F4 1/2 阶段 (Maze 0, map 100008839) 击杀赫兹 (109015883) 必须命中 Client110CoreBossCleared 通关判定
        var gbPhase1BossRoom = new LocalDungeonRoom(0, 0, LocalDungeonCombatRules.GaeBolgPhase1To2BossMapId,
            [new LocalDungeonMonster(LocalDungeonCombatRules.GaeBolgHerzMonsterCode, 140, 3, BlocksRoom: true)]);
        var gbPhase1Def = new LocalDungeonDefinition(100003325u, 0, 0, 0, 0, gbPhase1BossRoom) { Rooms = [gbPhase1BossRoom] };
        var gbPhase1Run = gbPhase4Run with
        {
            Owner = gbSession.Id,
            Definition = gbPhase1Def,
            Room = gbPhase1BossRoom,
            DeadActors = [402],
            ActorFirst = 402,
            DungeonCleared = false
        };
        if (!LocalDungeonCombatRules.Client110CoreBossCleared(gbPhase1Run, gbPhase1BossRoom))
            throw new InvalidOperationException("GaeBolg F4 Maze 0 killing Herz (109015883) must satisfy Client110CoreBossCleared");

        // 贵族机要：暮色 (100003315) 通关后走 C42 退图 -> 必须下发 N2325(state=5, subState=1)
        await gbHarness.SendAsync(2083, []);
        await gbSession.SubmitAsync(new SeedStateCommand(semiQueenDead with { Owner = gbSession.Id, DungeonCleared = true }));
        gbOutbound.Clear();
        await gbHarness.SendAsync(42, []);
        var n2325Cleared = gbOutbound.LastOrDefault(p => p.Class == 0 && p.Opcode == 2325)
            ?? throw new InvalidOperationException("Noblesse Twilight cleared C42 exit must emit N2325");
        if (BinaryPrimitives.ReadInt32LittleEndian(n2325Cleared.Body.AsSpan(0, 4)) != 5
            || BinaryPrimitives.ReadUInt32LittleEndian(n2325Cleared.Body.AsSpan(4, 4)) != 1u)
            throw new InvalidOperationException("Noblesse Twilight cleared C42 exit must set N2325 state=5, subState=1");

        // 6. 原版贵族机要 (ch80) 最终 Boss 400001978 通关后走 C42 退图 -> 必须同样触发胜利结算 N2189(1) 早于 N2185(state=2)
        var hNb = await CreateHarnessAsync(channelId: 80, townId: 141, area: 1, mountM1: false, mountM2: true);
        await hNb.SendAsync(1994, new PacketWriter(17).Raw(Garbage13(0x83)).I32(1).Bytes());
        await hNb.SendAsync(1996, []);
        await hNb.Session.SubmitAsync(new SeedStateCommand(origQueenRun with
        {
            Owner = hNb.Session.Id,
            DeadActors = [402],
            DungeonCleared = true
        }));
        hNb.Outbound.Clear();
        await hNb.SendAsync(42, []);
        int idxNbN2189 = hNb.Outbound.FindIndex(p => p.Class == 0 && p.Opcode == 2189);
        int idxNbN2185 = hNb.Outbound.FindIndex(p => p.Class == 0 && p.Opcode == 2185);
        if (idxNbN2189 < 0 || idxNbN2185 < 0 || idxNbN2189 >= idxNbN2185
            || hNb.Outbound[idxNbN2189].Body[0] != 1
            || BinaryPrimitives.ReadInt32LittleEndian(hNb.Outbound[idxNbN2185].Body.AsSpan(0, 4)) != 2)
        {
            throw new InvalidOperationException("Original Noblesse Code final boss cleared C42 exit must emit N2189(1) before N2185(state=2)");
        }

        await gbSession.SubmitAsync(new SeedStateCommand(LocalDungeonState.Empty));
        await gbHarness.SendAsync(2097, []);
        await gbHarness.SendAsync(2098, new PacketWriter(21).Raw(Garbage13(0x86)).U32(2).I32(2).Bytes());
        await gbSession.SubmitAsync(new SeedStateCommand(gbF1Run));
        foreach (int difficulty in new[] { 3, 2, 3 })
        {
            gbOutbound.Clear();
            await gbHarness.SendAsync(2098, new PacketWriter(21).Raw(Garbage13(0x86)).U32(2).I32(difficulty).Bytes());
        }
        var finalChangeProjection = gbOutbound.Single(p => p.Class == 0 && p.Opcode == 2361).Body;
        if (BinaryPrimitives.ReadUInt32LittleEndian(finalChangeProjection.AsSpan(28)) != 3)
            throw new InvalidOperationException("GaeBolg must consume one change per confirmed difficulty change");

        gbOutbound.Clear();
        await gbHarness.SendAsync(2098, new PacketWriter(21).Raw(Garbage13(0x86)).U32(2).I32(1).Bytes());
        var rejectedChange = gbOutbound.Single(p => p.Class == 1 && p.Opcode == 2098).Body;
        if (rejectedChange.Length != 3 || rejectedChange[0] != 0 || gbOutbound.Any(p => p.Opcode == 2361))
            throw new InvalidOperationException("GaeBolg must reject direct difficulty confirmation without changing state once the change budget is exhausted");
    }

    private sealed class ZeroExpCatalog : ILocalDungeonExperienceCatalog
    {
        public string Hash => SampleHash;
        public uint Reward(uint monsterLevel, uint characterLevel, uint type, decimal multiplier) => 0;
    }

    private static async Task GaeBolgF4Phase4CrossRoomAndScriptedSettlementEndToEnd()
    {
        // 构建真实的 F4 3/4 阶段 Maze 1 (100003325): 起始房 (0,1) + 四面本体 Boss 房 (0,0) map100008824 + 空侧面/背面房 (1,0)/(2,0)/(3,0)
        var startRoom = new LocalDungeonRoom(0, 1, 100008838u, []);
        var bossRoom = new LocalDungeonRoom(0, 0, 100008824u,
        [
            new LocalDungeonMonster(109015730u, 140, 0, BlocksRoom: true),  // 盖波加正面本体
            new LocalDungeonMonster(109015883u, 140, 0, BlocksRoom: true),  // 吉赛尔
            new LocalDungeonMonster(109015736u, 140, 0, BlocksRoom: false)  // Final_ClearDummy (ACT DESTROY)
        ]);
        var rightRoom = new LocalDungeonRoom(1, 0, 100008825u, []);
        var backRoom = new LocalDungeonRoom(2, 0, 100008826u, []);
        var leftRoom = new LocalDungeonRoom(3, 0, 100008827u, []);
        var f4Maze1Def = new LocalDungeonDefinition(100003325u, 110, 1, 0, 0, startRoom)
        {
            Rooms = [bossRoom, rightRoom, backRoom, leftRoom, startRoom],
            ResourceHash = SampleHash,
            Difficulty = 3,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            AllowMoveWithLivingMonsters = true,
            Warps =
            [
                new(0, 1, 0, 0), new(0, 1, 1, 0), new(0, 1, 2, 0), new(0, 1, 3, 0),
                new(0, 0, 1, 0), new(1, 0, 2, 0), new(2, 0, 3, 0), new(3, 0, 0, 0)
            ]
        };

        async Task<(SqliteStateStore Store, LocalAccountSnapshot Account, LocalAssetsSnapshot Assets)> CreatePersistedPlayerAsync()
        {
            string dbFile = Path.Combine(Program.Work, "GAEBOLG-F4-" + Guid.NewGuid().ToString("N") + ".db");
            var store = new SqliteStateStore(dbFile);
            await store.InitializeLocalEntryAsync(default);
            LocalAccountSnapshot acc;
            using (var w = await store.PrepareLoginAsync(Guid.NewGuid(), default)) { w.Commit(); acc = w.Proposed; }
            using (var w = await store.PrepareSaveAsync(acc, acc with { Phase = LocalEntryPhase.CharacterList }, false, default)) { w.Commit(); acc = w.Proposed; }
            var tpl = new LocalEntryTests.SyntheticTemplates().Get(0)! with
            {
                Gameplay = new([], new(0, 110, 0, 0x21, 156, 156, 0, 10000, 8000), LocalQuestState.Empty, true)
            };
            using (var w = await store.PrepareCreateAsync(acc, "GAEBOLG4", tpl, 1, default)) { w.Commit(); acc = w.Proposed; }
            using (var w = await store.PrepareSaveAsync(acc, acc with { Phase = LocalEntryPhase.Selected, Selected = acc.Characters.Single() }, false, default)) { w.Commit(); acc = w.Proposed; }
            using (var w = await store.PrepareSaveAsync(acc, acc with { Phase = LocalEntryPhase.TownReady }, false, default)) { w.Commit(); acc = w.Proposed; }
            var assets = await store.ReadAssetsAsync(acc, default);
            return (store, acc, assets);
        }

        static LocalDungeonDeathCommand BuildDeathReport(ushort actor, ushort owner, byte rows, byte tail)
        {
            byte[] body = new byte[74 + 14 * rows];
            BinaryPrimitives.WriteUInt32LittleEndian(body, actor);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), owner);
            body[30] = rows;
            body[68 + 14 * rows] = tail;
            return new LocalDungeonDeathCommand(actor, owner, body.ToImmutableArray());
        }

        // 场景 A：玩家站在右侧面空房 (1,0) 玩家归属击杀 (0,0) 的 109015730（吉赛尔 109015883 仍存活、且 (0,0) 未加载），
        // 必须解析回 (0,0) 提交通关、通过 Settlement ConfirmationTarget & Proof，且后续 109015736 自毁静默放行！
        {
            var (store, acc, assets) = await CreatePersistedPlayerAsync();
            var quests = new LocalGameplayRulesTests.QuestCatalog();
            var combat = new LocalDungeonCombatExecutor(store, quests, new LocalGameplayRulesTests.ProgressionCatalog(), new ZeroExpCatalog(), new FoundationExecutor(), enabled: true);

            var run = new LocalDungeonState(acc.OwnerGuid, acc.Epoch, acc.Selected!.Id, LocalDungeonPhase.Ready, 355, [100003325u], f4Maze1Def)
            {
                RunId = Guid.NewGuid(),
                RewardLevel = 110,
                Room = rightRoom,
                ActorFirst = 402,
                InitializedRooms = ImmutableHashSet.Create<(byte, byte)>(((byte)0, (byte)1), ((byte)1, (byte)0))
            };
            ushort bossFirst = LocalDungeonNavigation.ActorBase(run with { Room = bossRoom });
            ushort gaeBolgActor = bossFirst;               // 109015730
            ushort finalDummyActor = (ushort)(bossFirst + 2); // 109015736

            CommandContext Ctx() => new(acc.OwnerGuid, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), acc)
                .Add(typeof(LocalAssetsSnapshot), assets)
                .Add(typeof(LocalDungeonState), run)));

            var killEffect = await combat.ExecuteAsync(BuildDeathReport(gaeBolgActor, acc.Selected!.Id, rows: 1, tail: 0), Ctx(), default);
            if (killEffect.Prepared is null)
                throw new InvalidOperationException($"Cross-room kill of 109015730 from (1,0) was rejected: {((LocalDungeonCombatOutcome?)killEffect.Outcome)?.Reason}");
            using (killEffect.Prepared)
                killEffect.Prepared.Commit();
            var killOutcome = (LocalDungeonCombatOutcome)killEffect.Prepared.Success.Outcome!;
            acc = killOutcome.Account;
            assets = killOutcome.Assets!;
            run = killOutcome.Run;

            if (!run.DungeonCleared || !killOutcome.DungeonClearCommitted)
                throw new InvalidOperationException("Cross-room kill of 109015730 must commit DungeonCleared=true");
            if (LocalDungeonSettlementRules.ScriptedSettlementActor(run) != gaeBolgActor)
                throw new InvalidOperationException("ScriptedSettlementActor must resolve Boss room actor even when standing in (1,0)");

            byte[] confirmBody = new byte[39];
            BinaryPrimitives.WriteUInt16LittleEndian(confirmBody, acc.Selected!.Id);
            BinaryPrimitives.WriteUInt16LittleEndian(confirmBody.AsSpan(2), gaeBolgActor);
            var confirmTarget = LocalDungeonSettlementRules.ConfirmationTarget(acc, assets, run,
                new LocalDungeonBossConfirmationCommand(gaeBolgActor, acc.Selected!.Id, confirmBody.ToImmutableArray()));
            if (confirmTarget.Code != 109015730u)
                throw new InvalidOperationException("ConfirmationTarget must validate cross-room committed 109015730");
            var proof = LocalDungeonSettlementRules.Proof(acc, assets, run, gaeBolgActor, confirmBody.ToImmutableArray());
            if (proof.BossMap != 100008824u || proof.BossActor != gaeBolgActor)
                throw new InvalidOperationException("Settlement Proof must pass with Client110CoreBossCleared when 109015883 is still alive");

            // 100ms 后 Final_ClearDummy (109015736) 自毁上报 -> 必须静默 Accepted 不回拒绝包
            var lateEffect = await combat.ExecuteAsync(BuildDeathReport(finalDummyActor, ushort.MaxValue, rows: 0, tail: 7), Ctx(), default);
            if (((LocalDungeonCombatOutcome)lateEffect.Outcome!).Result != LocalDungeonCombatStatus.Accepted)
                throw new InvalidOperationException($"Late Final_ClearDummy cleanup after F4 clear must be accepted silently, got: {((LocalDungeonCombatOutcome)lateEffect.Outcome!).Reason}");

            // 端到端回归（实盘 run=b1afbcd3）：站在侧面/背面房 (1,0)/(2,0) 触发 C46 补结算入口时，
            // LocalDungeonSettlementExecutor 必须按 EffectiveSettlementRoom(run) 解析回 Boss 房 (0,0)，
            // 将 BossConfirmation 提交为 Entered（写入 EntryKey 收据），随后 C46 PlayResult 必须顺利 Completed！
            var settlement = new LocalDungeonSettlementExecutor(store, store, new FoundationExecutor());
            var entryEffect = await settlement.ExecuteAsync(
                new LocalDungeonBossConfirmationCommand(gaeBolgActor, acc.Selected!.Id, confirmBody.ToImmutableArray()),
                Ctx(), default);
            if (entryEffect.Prepared is null)
            {
                var entryOut = entryEffect.Outcome as LocalDungeonSettlementOutcome;
                throw new InvalidOperationException($"Cross-room F4 BossConfirmation must enter settlement, got {entryOut?.Result}: {entryOut?.Reason}");
            }
            using (entryEffect.Prepared)
                entryEffect.Prepared.Commit();
            var entered = (LocalDungeonSettlementOutcome)entryEffect.Prepared.Success.Outcome!;
            if (entered.Result != LocalDungeonSettlementStatus.Entered)
                throw new InvalidOperationException($"Expected Entered settlement outcome, got {entered.Result}");
            acc = entered.Account;
            assets = entered.Assets!;
            var settlementState = entered.Settlement!;
            if (!assets.Receipts.ContainsKey(LocalDungeonSettlementRules.EntryKey(run)))
                throw new InvalidOperationException("Cross-room F4 BossConfirmation must persist permanent settlement entry receipt");

            byte[] playBody = new byte[46];
            playBody[10] = 5;
            var playCtx = new CommandContext(acc.OwnerGuid, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), acc)
                .Add(typeof(LocalAssetsSnapshot), assets)
                .Add(typeof(LocalDungeonState), run)
                .Add(typeof(LocalDungeonSettlementState), settlementState)));
            var playEffect = await settlement.ExecuteAsync(
                new LocalDungeonPlayResultCommand(5, playBody.ToImmutableArray()),
                playCtx, default);
            if (playEffect.Prepared is null)
            {
                var playOut = playEffect.Outcome as LocalDungeonSettlementOutcome;
                throw new InvalidOperationException($"Cross-room F4 PlayResult must complete settlement, got {playOut?.Result}: {playOut?.Reason}");
            }
            using (playEffect.Prepared)
                playEffect.Prepared.Commit();
            var completed = (LocalDungeonSettlementOutcome)playEffect.Prepared.Success.Outcome!;
            if (completed.Result != LocalDungeonSettlementStatus.Completed)
                throw new InvalidOperationException($"Expected Completed settlement outcome, got {completed.Result}");
        }

        // 场景 B：玩家站在背面空房 (2,0)，由 ACT [DESTROY] 触发 Final_ClearDummy (109015736) 零行 owner=FFFF tail=7 自毁，
        // 必须以 unattributed 提交通关、通过 ReadCommittedDeath 回放校验、并通过 Proof 校验！
        {
            var (store, acc, assets) = await CreatePersistedPlayerAsync();
            var quests = new LocalGameplayRulesTests.QuestCatalog();
            var combat = new LocalDungeonCombatExecutor(store, quests, new LocalGameplayRulesTests.ProgressionCatalog(), new ZeroExpCatalog(), new FoundationExecutor(), enabled: true);

            var run = new LocalDungeonState(acc.OwnerGuid, acc.Epoch, acc.Selected!.Id, LocalDungeonPhase.Ready, 355, [100003325u], f4Maze1Def)
            {
                RunId = Guid.NewGuid(),
                RewardLevel = 110,
                Room = backRoom,
                ActorFirst = 402,
                InitializedRooms = ImmutableHashSet.Create<(byte, byte)>(((byte)0, (byte)1), ((byte)2, (byte)0))
            };
            ushort bossFirst = LocalDungeonNavigation.ActorBase(run with { Room = bossRoom });
            ushort finalDummyActor = (ushort)(bossFirst + 2); // 109015736

            CommandContext Ctx() => new(acc.OwnerGuid, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), acc)
                .Add(typeof(LocalAssetsSnapshot), assets)
                .Add(typeof(LocalDungeonState), run)));

            var destroyEffect = await combat.ExecuteAsync(BuildDeathReport(finalDummyActor, ushort.MaxValue, rows: 0, tail: 7), Ctx(), default);
            if (destroyEffect.Prepared is null)
                throw new InvalidOperationException($"Final_ClearDummy (109015736) ACT DESTROY from (2,0) was rejected: {((LocalDungeonCombatOutcome?)destroyEffect.Outcome)?.Reason}");
            using (destroyEffect.Prepared)
                destroyEffect.Prepared.Commit();
            var destroyOutcome = (LocalDungeonCombatOutcome)destroyEffect.Prepared.Success.Outcome!;
            acc = destroyOutcome.Account;
            assets = destroyOutcome.Assets!;
            run = destroyOutcome.Run;

            if (!run.DungeonCleared || !destroyOutcome.DungeonClearCommitted)
                throw new InvalidOperationException("Final_ClearDummy (109015736) ACT DESTROY must commit DungeonCleared=true");
            // 持久化收据回放校验必须 100% 通过
            var replay = LocalDungeonCombatRules.ReadCommittedDeath(acc, assets, run, bossRoom, finalDummyActor);
            if (!replay.DungeonCleared)
                throw new InvalidOperationException("ReadCommittedDeath replay for Final_ClearDummy must succeed with DungeonCleared=true");
            byte[] confirmBody = new byte[39];
            BinaryPrimitives.WriteUInt16LittleEndian(confirmBody, acc.Selected!.Id);
            BinaryPrimitives.WriteUInt16LittleEndian(confirmBody.AsSpan(2), finalDummyActor);
            var proof = LocalDungeonSettlementRules.Proof(acc, assets, run, finalDummyActor, confirmBody.ToImmutableArray());
            if (proof.BossActor != finalDummyActor)
                throw new InvalidOperationException("Settlement Proof must accept Final_ClearDummy clear");
        }

        // 场景 C：验证 F1~F4 (100003322..100003325) C46 结算投影全部抑制普通地下城 N34 与 N35 黑牌翻牌
        foreach (uint stageDungeonId in Client110AdvancedDungeonModule.GaeBolgStageDungeonIds)
        {
            var session = new GameSession(64, new SeedExecutor());
            var ch = MakeTestCharacter(110, 170, 2);
            var acc = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var elRoom = new LocalDungeonRoom(2, 0, 100008831u, []);
            var elDef = new LocalDungeonDefinition(stageDungeonId, 110, 0, 2, 0, elRoom)
            {
                Rooms = [elRoom],
                DisableClearReward = true
            };
            var elRun = new LocalDungeonState(session.Id, 1, ch.Id, LocalDungeonPhase.Ready, 355, [stageDungeonId], elDef)
            {
                RunId = Guid.NewGuid(),
                Room = elRoom,
                DungeonCleared = true
            };
            var outbound = new List<WirePacket>();
            var ctx = new RouteContext(session, (raw, _) =>
            {
                outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask)
            {
                ChannelId = 88,
                Client110Bridge = true
            };
            var receipt = new LocalDungeonSettlementReceiptResult(
                ElapsedMilliseconds: 1000,
                RankPoint: 0,
                MonsterExperienceTotals: [0, 0, 0, 0]);
            var settlementOutcome = new LocalDungeonSettlementOutcome(
                LocalDungeonSettlementStatus.Completed,
                acc,
                elRun,
                Settlement: null,
                Receipt: receipt);
            var fakeC46 = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 46, 1, false, [], []);
            await Client110DungeonModule.ProjectSettlementAsync(
                fakeC46,
                new LocalDungeonPlayResultCommand(0, ImmutableArray<byte>.Empty),
                settlementOutcome,
                ctx,
                pendingBeforeCard: null,
                CancellationToken.None);
            if (outbound.Any(p => p.Class == 0 && p.Opcode is 34 or 35))
                throw new InvalidOperationException($"GaeBolg dungeon {stageDungeonId} C46 must suppress ordinary N34/N35 reward cards");
            if (!outbound.Any(p => p.Class == 0 && p.Opcode == 37) || !outbound.Any(p => p.Class == 0 && p.Opcode == 36))
                throw new InvalidOperationException($"GaeBolg dungeon {stageDungeonId} C46 must still refresh N37 and N36");
        }

        // 场景 D1：3/4 阶段 Maze 1 (map100008824) 赫兹 109015883 通过 e15_die_phase_03 [DESTROY] 上报 owner=FFFF：
        // 必须被 CombatExecutor 接受写入 DeadActors 且通过回放校验，同时 DungeonCleared 保持 false（等待后续盖波加本体战）。
        {
            var (store, acc, assets) = await CreatePersistedPlayerAsync();
            var quests = new LocalGameplayRulesTests.QuestCatalog();
            var combat = new LocalDungeonCombatExecutor(store, quests, new LocalGameplayRulesTests.ProgressionCatalog(), new ZeroExpCatalog(), new FoundationExecutor(), enabled: true);

            var run = new LocalDungeonState(acc.OwnerGuid, acc.Epoch, acc.Selected!.Id, LocalDungeonPhase.Ready, 355, [100003325u], f4Maze1Def)
            {
                RunId = Guid.NewGuid(),
                RewardLevel = 110,
                Room = bossRoom,
                ActorFirst = 402,
                InitializedRooms = ImmutableHashSet.Create<(byte, byte)>(((byte)0, (byte)1), ((byte)0, (byte)0))
            };
            ushort bossFirst = LocalDungeonNavigation.ActorBase(run with { Room = bossRoom });
            ushort herzActor = (ushort)(bossFirst + 1); // 109015883

            CommandContext Ctx() => new(acc.OwnerGuid, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), acc)
                .Add(typeof(LocalAssetsSnapshot), assets)
                .Add(typeof(LocalDungeonState), run)));

            var herzEffect = await combat.ExecuteAsync(BuildDeathReport(herzActor, ushort.MaxValue, rows: 1, tail: 7), Ctx(), default);
            if (herzEffect.Prepared is null)
                throw new InvalidOperationException($"Herz (109015883) e15_die_phase_03 DESTROY in Maze 1 was rejected: {((LocalDungeonCombatOutcome?)herzEffect.Outcome)?.Reason}");
            using (herzEffect.Prepared)
                herzEffect.Prepared.Commit();
            var herzOutcome = (LocalDungeonCombatOutcome)herzEffect.Prepared.Success.Outcome!;
            acc = herzOutcome.Account;
            assets = herzOutcome.Assets!;
            run = herzOutcome.Run;

            if (run.DungeonCleared || !run.DeadActors.Contains(herzActor))
                throw new InvalidOperationException("Herz kill in Maze 1 must record DeadActors without prematurely clearing F4");
            var herzReplay = LocalDungeonCombatRules.ReadCommittedDeath(acc, assets, run, bossRoom, herzActor);
            if (herzReplay.DungeonCleared)
                throw new InvalidOperationException("ReadCommittedDeath replay for Maze 1 Herz must have DungeonCleared=false");
        }

        // 场景 D2：1/2 阶段 Maze 0 (map100008839) 赫兹 109015883 通过 e13/e14 [HP LIMIT OFF]+[DESTROY] 上报 owner=FFFF：
        // 必须接受并直接置 DungeonCleared=true，且通过持久化回放与 Settlement Proof 校验！
        {
            var maze0BossRoom = new LocalDungeonRoom(0, 0, 100008839u,
            [
                new LocalDungeonMonster(109015883u, 140, 0, BlocksRoom: true)
            ]);
            var f4Maze0Def = new LocalDungeonDefinition(100003325u, 110, 0, 0, 0, startRoom)
            {
                Rooms = [maze0BossRoom, startRoom],
                ResourceHash = SampleHash,
                Difficulty = 1,
                DisableDrops = true,
                DisableClearReward = true,
                DisableExperience = true
            };

            var (store, acc, assets) = await CreatePersistedPlayerAsync();
            var quests = new LocalGameplayRulesTests.QuestCatalog();
            var combat = new LocalDungeonCombatExecutor(store, quests, new LocalGameplayRulesTests.ProgressionCatalog(), new ZeroExpCatalog(), new FoundationExecutor(), enabled: true);

            var run = new LocalDungeonState(acc.OwnerGuid, acc.Epoch, acc.Selected!.Id, LocalDungeonPhase.Ready, 355, [100003325u], f4Maze0Def)
            {
                RunId = Guid.NewGuid(),
                RewardLevel = 110,
                Room = maze0BossRoom,
                ActorFirst = 402,
                InitializedRooms = ImmutableHashSet.Create<(byte, byte)>(((byte)0, (byte)1), ((byte)0, (byte)0))
            };
            ushort herzActor = LocalDungeonNavigation.ActorBase(run with { Room = maze0BossRoom });

            CommandContext Ctx() => new(acc.OwnerGuid, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), acc)
                .Add(typeof(LocalAssetsSnapshot), assets)
                .Add(typeof(LocalDungeonState), run)));

            var herzEffect = await combat.ExecuteAsync(BuildDeathReport(herzActor, ushort.MaxValue, rows: 1, tail: 7), Ctx(), default);
            if (herzEffect.Prepared is null)
                throw new InvalidOperationException($"Herz (109015883) e13/e14 DESTROY in Maze 0 (100008839) was rejected: {((LocalDungeonCombatOutcome?)herzEffect.Outcome)?.Reason}");
            using (herzEffect.Prepared)
                herzEffect.Prepared.Commit();
            var herzOutcome = (LocalDungeonCombatOutcome)herzEffect.Prepared.Success.Outcome!;
            acc = herzOutcome.Account;
            assets = herzOutcome.Assets!;
            run = herzOutcome.Run;

            if (!run.DungeonCleared || !herzOutcome.DungeonClearCommitted)
                throw new InvalidOperationException("Herz (109015883) kill in F4 Maze 0 (100008839) must commit DungeonCleared=true");
            var replay = LocalDungeonCombatRules.ReadCommittedDeath(acc, assets, run, maze0BossRoom, herzActor);
            if (!replay.DungeonCleared)
                throw new InvalidOperationException("ReadCommittedDeath replay for F4 Maze 0 Herz must succeed with DungeonCleared=true");
            byte[] confirmBody = new byte[39];
            BinaryPrimitives.WriteUInt16LittleEndian(confirmBody, acc.Selected!.Id);
            BinaryPrimitives.WriteUInt16LittleEndian(confirmBody.AsSpan(2), herzActor);
            var proof = LocalDungeonSettlementRules.Proof(acc, assets, run, herzActor, confirmBody.ToImmutableArray());
            if (proof.BossMap != 100008839u || proof.BossActor != herzActor)
                throw new InvalidOperationException("Settlement Proof must accept F4 Maze 0 (100008839) Herz clear");
        }
    }

    private static async Task GaeBolgCountsAndNoblessePostExitC35Refresh()
    {
        // 1. 盖波加频道 88 入场时同步 N537（入场次数）与合并全量 N1734（奖励次数，保留原有黑鸦条目）
        var countSession = new GameSession(64, new SpecialRewardStubExecutor());
        var gbChar = MakeTestCharacter(110, 170, 0);
        var gbAcc = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, countSession.Id, 1, LocalEntryPhase.Selected, [gbChar], gbChar);
        var gbCh = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(170, 0, 565, 234, 0))
        {
            SpecialChannelId = 88,
            PendingPlacement = false
        };
        await countSession.SubmitAsync(new SeedStateCommand(gbAcc, gbCh));

        var countOutbound = new List<WirePacket>();
        var countCtx = new RouteContext(countSession, (raw, _) =>
        {
            countOutbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = 1, // 故意设为 1 验证仅靠 LocalChannelState.SpecialChannelId=88 也能放行
            Client110Bridge = true
        };
        var dummyPkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 143, 1, false, [], []);
        await Client110DungeonModule.ProjectSpecialRewardEntryAsync(
            dummyPkt, countCtx, new RouteResult("LocalEntrySpecialLobbyReady", "ready"), CancellationToken.None);

        var n537Map = countOutbound
            .Where(p => p.Class == 0 && p.Opcode == LocalEvildomWarPackets.CountersOpcode)
            .ToDictionary(
                p => BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(0, 4)),
                p => (Daily: p.Body[4], Weekly: p.Body[5]));
        if (!n537Map.TryGetValue(100003322u, out var gbF1Count) || gbF1Count != (3, 3)
            || !n537Map.TryGetValue(100003325u, out var gbF4Count) || gbF4Count != (3, 3)
            || !n537Map.TryGetValue(400001978u, out var nbCount) || nbCount != (2, 2)
            || !n537Map.TryGetValue(100002627u, out var dcodCount) || dcodCount != (6, 6)
            || !n537Map.TryGetValue(400001561u, out var meisterCount) || meisterCount != (6, 6)
            || !n537Map.TryGetValue(100003315u, out var semiNbCount) || semiNbCount != (6, 6)
            || !n537Map.TryGetValue(100003312u, out var wcvCount) || wcvCount != (2, 2)
            || !n537Map.TryGetValue(100003318u, out var solCount) || solCount != (2, 2))
        {
            throw new InvalidOperationException("Channel 88 entry must push full N537 entry counts (3/3) for unlimited GaeBolg and all 110 advanced dungeons");
        }

        var n1734Pkt = countOutbound.Single(p => p.Class == 0 && p.Opcode == LocalDungeonSpecialRewardPackets.CountNotification);
        byte n1734Count = n1734Pkt.Body[0];
        var n1734Map = new Dictionary<uint, byte>();
        for (int i = 0; i < n1734Count; i++)
        {
            int off = 1 + i * 5;
            n1734Map[BinaryPrimitives.ReadUInt32LittleEndian(n1734Pkt.Body.AsSpan(off, 4))] = n1734Pkt.Body[off + 4];
        }
        if (!n1734Map.TryGetValue(400001470u, out byte bpRem) || bpRem != 2
            || !n1734Map.TryGetValue(100003322u, out byte gb1Rem) || gb1Rem != 1
            || !n1734Map.TryGetValue(100003325u, out byte gb4Rem) || gb4Rem != 1
            || !n1734Map.TryGetValue(400001978u, out byte nbRem) || nbRem != 2)
        {
            throw new InvalidOperationException("Merged N1734 must preserve existing rows while adding GaeBolg and 110 advanced dungeon reward counts");
        }

        // 2. 贵族机要普通格 Area 1 战斗通关后走 C72 退图 -> 首条 C35 必须补发 N2185(5) -> N2185(1) -> N2186(Area1 IsCleared=1)，次条 C35 零重复
        var h = await CreateHarnessAsync(channelId: 80, townId: 141, area: 2, mountM1: false, mountM2: true,
            innerFallback: async (pkt, ctx) =>
            {
                if (pkt.Opcode is 42 or 72)
                    await ctx.Session.SubmitAsync(new SeedStateCommand(LocalDungeonState.Empty));
                return new RouteResult("InnerOk", "ok");
            });
        await h.SendAsync(1994, new PacketWriter(17).Raw(Garbage13(0x91)).I32(0).Bytes());
        await h.SendAsync(1996, []);
        await h.SendAsync(1998, new PacketWriter(17).Raw(Garbage13(0x92)).I32(1).Bytes());

        var area1Room = new LocalDungeonRoom(0, 0, 400005401u, []);
        var area1Def = new LocalDungeonDefinition(400001991u, 1, 0, 0, 0, area1Room) { Rooms = [area1Room] };
        await h.Session.SubmitAsync(new SeedStateCommand(new LocalDungeonState(h.Session.Id, 1, 1001, LocalDungeonPhase.Ready, 325, [400001991u])
        {
            Definition = area1Def,
            Room = area1Room,
            DungeonCleared = true
        }));
        await h.SendAsync(72, []);

        // 首条 C35：客户端刚切回 Town 141 Area 2
        h.Outbound.Clear();
        await h.SendAsync(35, []);
        var n2185Indices = new List<(int Idx, int State)>();
        for (int i = 0; i < h.Outbound.Count; i++)
        {
            var p = h.Outbound[i];
            if (p.Class == 0 && p.Opcode == 2185)
                n2185Indices.Add((i, BinaryPrimitives.ReadInt32LittleEndian(p.Body.AsSpan(0, 4))));
        }
        int lastN2186Idx = h.Outbound.FindLastIndex(p => p.Class == 0 && p.Opcode == 2186);
        if (n2185Indices.Count != 2 || n2185Indices[0].State != 5 || n2185Indices[1].State != 1
            || lastN2186Idx <= n2185Indices[1].Idx)
        {
            throw new InvalidOperationException("Noblesse first C35 after C72 exit must emit N2185(state=5) -> N2185(state=1) -> N2186");
        }
        // 校验 N2186 中 Area 1 的 IsCleared == 1（Header=8B, 每格 40B, Area 1 在 8 + 40 = 48, IsCleared 偏移 +20 => 68）
        int area1Cleared = BinaryPrimitives.ReadInt32LittleEndian(h.Outbound[lastN2186Idx].Body.AsSpan(8 + 40 + 20, 4));
        if (area1Cleared != 1)
            throw new InvalidOperationException($"Noblesse first C35 N2186 must report Area 1 IsCleared=1, got {area1Cleared}");

        // 第二条 C35：玩家正常在棋盘走动 -> 绝不能重复发 N2185 / N2186
        h.Outbound.Clear();
        await h.SendAsync(35, []);
        if (h.Outbound.Any(p => p.Class == 0 && p.Opcode is 2185 or 2186))
            throw new InvalidOperationException("Subsequent Noblesse C35 movement must NOT re-emit N2185 or N2186");

        // 3. 贵族机要最终 Boss (400001978) 通关 C42 退图 -> 首条 C35 补发 N2189(1) 早于 N2185(5) -> N2185(2)，次条 C35 不重复
        var bossRoom = new LocalDungeonRoom(0, 0, 400005499u, []);
        var bossDef = new LocalDungeonDefinition(400001978u, 1, 0, 0, 0, bossRoom) { Rooms = [bossRoom] };
        await h.Session.SubmitAsync(new SeedStateCommand(new LocalDungeonState(h.Session.Id, 1, 1001, LocalDungeonPhase.Ready, 325, [400001978u])
        {
            Definition = bossDef,
            Room = bossRoom,
            DungeonCleared = true
        }));
        await h.SendAsync(42, []);

        h.Outbound.Clear();
        await h.SendAsync(35, []);
        int c35N2189 = h.Outbound.FindIndex(p => p.Class == 0 && p.Opcode == 2189);
        var bossN2185 = h.Outbound
            .Select((p, idx) => (p, idx))
            .Where(x => x.p.Class == 0 && x.p.Opcode == 2185)
            .Select(x => (x.idx, State: BinaryPrimitives.ReadInt32LittleEndian(x.p.Body.AsSpan(0, 4))))
            .ToList();
        if (c35N2189 < 0 || h.Outbound[c35N2189].Body[0] != 1
            || bossN2185.Count != 2 || bossN2185[0].State != 5 || bossN2185[1].State != 2
            || c35N2189 >= bossN2185[0].idx)
        {
            throw new InvalidOperationException("Noblesse final boss first C35 after C42 exit must emit N2189(1) before N2185(5) -> N2185(2)");
        }

        h.Outbound.Clear();
        await h.SendAsync(35, []);
        if (h.Outbound.Any(p => p.Class == 0 && p.Opcode is 2185 or 2189))
            throw new InvalidOperationException("Subsequent Noblesse C35 after final boss refresh must NOT re-emit N2185 or N2189");
    }

    private static async Task GaeBolgUnlimitedReplayAndStageBuffsEndToEnd()
    {
        int[] validDevices = [0, 1, 3, 4, 5, 6, 7, 8, 9, 10, 11, 13];
        var recordedCommands = new List<SessionCommand>();
        var gbSession = new GameSession(64, new RecordingSeedExecutor(recordedCommands));
        var gbChar = WithFame(MakeTestCharacter(110, 170, 2), 48000);
        var gbAcc = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, gbSession.Id, 1, LocalEntryPhase.Selected, [gbChar], gbChar);
        var gbCh = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(170, 2, 600, 200, 0))
        {
            SpecialChannelId = 88,
            PendingPlacement = false
        };
        await gbSession.SubmitAsync(new SeedStateCommand(gbAcc, gbCh));

        var outbound = new List<WirePacket>();
        var ctx = new RouteContext(gbSession, (raw, _) =>
        {
            outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = 88,
            Client110Bridge = true
        };
        var innerFallback = new DelegateHandler(async (pkt, c) =>
        {
            if (pkt.Opcode == 36 && pkt.Body.Length >= 1)
            {
                byte targetArea = pkt.Body[0];
                var curCh = c.Session.Snapshot.Get<LocalChannelState>()!;
                await c.Session.SubmitAsync(new SeedStateCommand(curCh with
                {
                    Position = new LocalTownPoint(170, targetArea, 600, 200, 0)
                }));
            }
            return new RouteResult("InnerOk", "ok");
        });
        var routes = Client110AdvancedDungeonModule.Routes(
            new ushort[] { 4, 12, 13, 15, 16, 35, 36, 39, 42, 45, 46, 72, 117, 120, 143, 1735 }
                .Select(op => new KeyValuePair<RouteKey, IFrameHandler>(new(TransportKind.Game, PacketDirection.ClientToServer, 1, op), innerFallback)),
            () => new DateTimeOffset(2026, 12, 1, 15, 0, 0, TimeSpan.Zero))
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
        var h = new Harness(gbSession, ctx, routes, outbound);

        // 1. 开战选 4 阶段难度 (diff=3)：验证 3 个安全装置写入 N2361[+0x46..+0x51]，而 N2361[+0x52..+0x81] 12 槽全为 -1
        await h.SendAsync(2097, []);
        outbound.Clear();
        await h.SendAsync(2098, new PacketWriter(21).Raw(Garbage13(0xA1)).U32(2).I32(3).Bytes());
        var f1N2361 = outbound.Last(p => p.Class == 0 && p.Opcode == 2361).Body;
        int[] f1Devices =
        [
            BinaryPrimitives.ReadInt32LittleEndian(f1N2361.AsSpan(0x46, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(f1N2361.AsSpan(0x4A, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(f1N2361.AsSpan(0x4E, 4))
        ];
        if (f1Devices.Any(d => !validDevices.Contains(d)) || f1Devices.Distinct().Count() != 3)
            throw new InvalidOperationException($"GaeBolg diff=3 must place 3 distinct real security devices at N2361[+0x46..+0x51], got [{string.Join(",", f1Devices)}]");
        for (int i = 0; i < 12; i++)
        {
            if (BinaryPrimitives.ReadInt32LittleEndian(f1N2361.AsSpan(0x52 + i * 4, 4)) != -1)
                throw new InvalidOperationException($"GaeBolg diff=3 must keep memberAdviceIds12[{i}] == -1 so F1/F2/F3 elevators trigger C2099(1)");
        }
        if (f1N2361[0x30] != 0)
            throw new InvalidOperationException("N2361[+0x30] isStageCleared must be 0 during active stage fight");

        // 2. 完整跑通 F1 -> F2 -> F3 -> F4：每层电梯通关置 isStageCleared=1、选七战神卡写入对应槽位、跨层清零 isStageCleared 并保留全部已选卡
        uint[] stageIds = [100003322u, 100003323u, 100003324u, 100003325u];
        int[] chosenCards = new int[3];
        for (int stage = 0; stage < 3; stage++)
        {
            var stageRoom = new LocalDungeonRoom(2, 0, (uint)(100008831 + stage * 3), []);
            var stageDef = new LocalDungeonDefinition(stageIds[stage], 3, 0, 2, 0, stageRoom) { Rooms = [stageRoom] };
            await gbSession.SubmitAsync(new SeedStateCommand(new LocalDungeonState(gbSession.Id, 1, gbChar.Id, LocalDungeonPhase.Ready, 355, [stageIds[stage]])
            {
                Definition = stageDef,
                Room = stageRoom,
                DungeonCleared = true
            }));

            outbound.Clear();
            await h.SendAsync(46, []);
            var clearN2361 = outbound.Last(p => p.Class == 0 && p.Opcode == 2361).Body;
            if (clearN2361[0x30] != 1)
                throw new InvalidOperationException($"GaeBolg stage {stage} elevator clear must set N2361[+0x30] isStageCleared=1");
            if (BinaryPrimitives.ReadInt32LittleEndian(clearN2361.AsSpan(0x52 + stage * 4, 4)) != -1)
                throw new InvalidOperationException($"GaeBolg stage {stage} advice slot must still be -1 upon entering elevator");

            outbound.Clear();
            await h.SendAsync(2099, new PacketWriter(21).Raw(Garbage13((byte)(0xB0 + stage))).U32(1).I32(-1).Bytes());
            var ackOpen = outbound.Single(p => p.Class == 1 && p.Opcode == 2099).Body;
            uint card0 = BinaryPrimitives.ReadUInt32LittleEndian(ackOpen.AsSpan(5, 4));
            outbound.Clear();
            await h.SendAsync(2099, new PacketWriter(21).Raw(Garbage13((byte)(0xC0 + stage))).U32(3).I32(0).Bytes());
            var commitN2361 = outbound.Last(p => p.Class == 0 && p.Opcode == 2361).Body;
            chosenCards[stage] = (int)card0;
            for (int prev = 0; prev <= stage; prev++)
            {
                int slotVal = BinaryPrimitives.ReadInt32LittleEndian(commitN2361.AsSpan(0x52 + prev * 4, 4));
                if (slotVal != chosenCards[prev])
                    throw new InvalidOperationException($"GaeBolg stage {stage} N2361 must preserve advice slot {prev}={chosenCards[prev]}, got {slotVal}");
            }

            outbound.Clear();
            byte[] c2061Next = new PacketWriter(45).Raw(Garbage13((byte)(0xD0 + stage)))
                .I32((int)stageIds[stage + 1]).U32(3).I32(0).I32(0).I32(0).I32(0).I32(0).I32(0).Bytes();
            await h.SendAsync(Client110BakalRaidPackets.DungeonDirectMoveOpcode, c2061Next);
            var nextN2361 = outbound.Last(p => p.Class == 0 && p.Opcode == 2361).Body;
            if (BinaryPrimitives.ReadInt32LittleEndian(nextN2361.AsSpan(0, 4)) != stage + 1
                || nextN2361[0x30] != 0)
                throw new InvalidOperationException($"GaeBolg C2061 into stage {stage + 1} must advance stage and reset isStageCleared=0");
            int nextDev0 = BinaryPrimitives.ReadInt32LittleEndian(nextN2361.AsSpan(0x46, 4));
            int nextDev1 = BinaryPrimitives.ReadInt32LittleEndian(nextN2361.AsSpan(0x4A, 4));
            int nextDev2 = BinaryPrimitives.ReadInt32LittleEndian(nextN2361.AsSpan(0x4E, 4));
            if (!validDevices.Contains(nextDev0) || !validDevices.Contains(nextDev1) || !validDevices.Contains(nextDev2))
                throw new InvalidOperationException($"GaeBolg stage {stage + 1} must populate 3 real security devices at +0x46..+0x51");
            for (int prev = 0; prev <= stage; prev++)
            {
                if (BinaryPrimitives.ReadInt32LittleEndian(nextN2361.AsSpan(0x52 + prev * 4, 4)) != chosenCards[prev])
                    throw new InvalidOperationException($"GaeBolg stage {stage + 1} must retain all previous advice cards in +0x52..+0x81");
            }
        }
        if (chosenCards.Distinct().Count() != 3)
            throw new InvalidOperationException("GaeBolg F1~F3 chosen advice cards must be 3 distinct cards");

        // 3. F4 通关 -> C1645 回等候区 (state=5 保活翻牌) -> 离开等候区 (C36 Area=1) / 建离队 (C12/C13) / 重登 (C4) 均必须复位 state=7 允许同角色无限重开
        var f4BossRoom = new LocalDungeonRoom(0, 0, 100008824u, [new LocalDungeonMonster(109015730u, 110, 3, BlocksRoom: true)]);
        var f4Def = new LocalDungeonDefinition(100003325u, 4, 0, 0, 0, f4BossRoom) { MazeIndex = 1, Rooms = [f4BossRoom] };
        var f4ClearedRun = new LocalDungeonState(gbSession.Id, 1, gbChar.Id, LocalDungeonPhase.Ready, 355, [100003325u])
        {
            Definition = f4Def,
            Room = f4BossRoom,
            ActorFirst = 402,
            DeadActors = [402],
            DungeonCleared = true
        };

        async Task ClearF4ToWaitingAsync()
        {
            await gbSession.SubmitAsync(new SeedStateCommand(f4ClearedRun));
            await h.SendAsync(39, []);
            await h.SendAsync(Client110LegionPreBakalPackets.PartyMovieSkipOpcode, [1]);
            await gbSession.SubmitAsync(new SeedStateCommand(LocalDungeonState.Empty, gbCh with { Position = new LocalTownPoint(170, 2, 600, 200, 0) }));
            outbound.Clear();
            await h.SendAsync(35, []);
            var waitingN2361 = outbound.Last(p => p.Class == 0 && p.Opcode == 2361).Body;
            if (BinaryPrimitives.ReadInt32LittleEndian(waitingN2361.AsSpan(4, 4)) != 5 || !outbound.Any(p => p.Opcode == 2362))
                throw new InvalidOperationException("F4 clear waiting-area C35 must stay in state=5 and push N2362");
        }

        // 3a. 离开等候区 (C36 -> Area 1) 自动复位 state=7 并可立即 C2097 开第二轮
        await ClearF4ToWaitingAsync();
        outbound.Clear();
        await h.SendAsync(36, [1]);
        var leaveResetN2361 = outbound.Last(p => p.Class == 0 && p.Opcode == 2361).Body;
        if (BinaryPrimitives.ReadInt32LittleEndian(leaveResetN2361.AsSpan(0, 4)) != -1
            || BinaryPrimitives.ReadInt32LittleEndian(leaveResetN2361.AsSpan(4, 4)) != 7
            || BinaryPrimitives.ReadInt32LittleEndian(leaveResetN2361.AsSpan(0x52, 4)) != -1)
            throw new InvalidOperationException("Leaving GaeBolg waiting area (C36 Area!=2) after F4 clear must reset state=7 and clear previous advice buffs");

        outbound.Clear();
        await h.SendAsync(2097, []);
        var run2Start = outbound.Last(p => p.Class == 0 && p.Opcode == 2361).Body;
        if (BinaryPrimitives.ReadInt32LittleEndian(run2Start.AsSpan(4, 4)) != 6)
            throw new InvalidOperationException("Same character must immediately start 2nd GaeBolg run after leaving waiting area");

        // 3b. 等候区直接离队/建队 (C13 / C12) 自动复位 state=7 并可立即 C2097 开第三轮
        await ClearF4ToWaitingAsync();
        outbound.Clear();
        await h.SendAsync(13, []);
        var partyLeaveReset = outbound.Last(p => p.Class == 0 && p.Opcode == 2361).Body;
        if (BinaryPrimitives.ReadInt32LittleEndian(partyLeaveReset.AsSpan(4, 4)) != 7)
            throw new InvalidOperationException("C13 leaving party in channel 88 after F4 clear must reset state=7");

        outbound.Clear();
        await h.SendAsync(2097, []);
        if (BinaryPrimitives.ReadInt32LittleEndian(outbound.Last(p => p.Class == 0 && p.Opcode == 2361).Body.AsSpan(4, 4)) != 6)
            throw new InvalidOperationException("Same character must immediately start 3rd GaeBolg run after C13 party reset");

        // 3c. 重登/重新选角进入频道 88 (C4) 自动复位 state=7 并可立即 C2097 开第四轮
        await ClearF4ToWaitingAsync();
        outbound.Clear();
        await h.SendAsync(4, []);
        var relogReset = outbound.Last(p => p.Class == 0 && p.Opcode == 2361).Body;
        if (BinaryPrimitives.ReadInt32LittleEndian(relogReset.AsSpan(4, 4)) != 7)
            throw new InvalidOperationException("C4 re-entering channel 88 after F4 clear must reset state=7 instead of deadlocking at state=5");
    }

    private sealed class SpecialRewardStubExecutor : ICommandExecutor
    {
        private readonly SeedExecutor _inner = new();

        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is LocalDungeonSpecialRewardCountCommand)
            {
                var outcome = new LocalDungeonSpecialRewardCountOutcome(
                    Day: 20261127,
                    Used: 0,
                    Limit: 2)
                {
                    Rows = [new LocalDungeonSpecialRewardCountRow(100003322u, Used: 1, Limit: 1)],
                    BlackPurgatoryRows = [new LocalBlackPurgatoryLobbyCount(400001470u, DailyRemaining: 2, WeeklyRemaining: 2, RewardRemaining: 2),
                        new LocalBlackPurgatoryLobbyCount(100003325u, DailyRemaining: 0, WeeklyRemaining: 0, RewardRemaining: 0)]
                };
                return ValueTask.FromResult(new CommandEffect("LocalDungeonSpecialReward", outcome));
            }
            if (command is LocalDungeonReturnCommand)
            {
                var acc = context.Snapshot.Get<LocalAccountSnapshot>()!;
                return ValueTask.FromResult(new CommandEffect("LocalRevival",
                    new LocalRevivalOutcome(LocalRevivalStatus.Returned, acc, Assets: null, Run: LocalDungeonState.Empty, Apply: true)));
            }
            return _inner.ExecuteAsync(command, context, token);
        }
    }

    private sealed class RecordingSeedExecutor(List<SessionCommand> recorded) : ICommandExecutor
    {
        private readonly SeedExecutor _inner = new();

        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            recorded.Add(command);
            if (command is LocalDungeonSelectCommand select)
            {
                var acc = context.Snapshot.Get<LocalAccountSnapshot>()!;
                var selRun = new LocalDungeonState(context.SessionId, acc.Epoch, acc.Selected!.Id, LocalDungeonPhase.Selecting, 355, [select.Target]);
                return ValueTask.FromResult(new CommandEffect("LocalDungeon",
                    new LocalDungeonOutcome(LocalDungeonStatus.SelectorOpened, acc, selRun, true)));
            }
            if (command is LocalDungeonEnterCommand enter)
            {
                var acc = context.Snapshot.Get<LocalAccountSnapshot>()!;
                var room = new LocalDungeonRoom(0, 0, enter.Dungeon switch
                {
                    100003323u => 100008832u,
                    100003324u => 100008835u,
                    100003325u when enter.Difficulty >= 3 => 100008823u,
                    _ => 100008838u
                }, []);
                var def = new LocalDungeonDefinition(enter.Dungeon, 1, 0, 0, 0, room) { Difficulty = enter.Difficulty, Rooms = [room] };
                var run = new LocalDungeonState(context.SessionId, acc.Epoch, acc.Selected!.Id, LocalDungeonPhase.Ready, 355, [enter.Dungeon])
                {
                    Definition = def,
                    Room = room,
                    RunId = enter.SharedIdentity?.RunId ?? Guid.NewGuid(),
                    Seed = enter.SharedIdentity?.Seed ?? 0,
                    ActorFirst = (ushort)(enter.SharedIdentity?.ActorFirst ?? 402),
                    StartedAtTimestamp = enter.SharedIdentity?.StartedAtTimestamp ?? 0
                };
                return ValueTask.FromResult(new CommandEffect("LocalDungeon",
                    new LocalDungeonOutcome(LocalDungeonStatus.EntryStarted, acc, run, true)));
            }
            if (command is LocalDungeonReturnCommand)
            {
                var acc = context.Snapshot.Get<LocalAccountSnapshot>()!;
                return ValueTask.FromResult(new CommandEffect("LocalRevival",
                    new LocalRevivalOutcome(LocalRevivalStatus.Returned, acc, Assets: null, Run: LocalDungeonState.Empty, Apply: true)));
            }
            return _inner.ExecuteAsync(command, context, token);
        }
    }

    // -------------------------------------------------------------------------
    // Minimal Self-Contained Test Harness
    // -------------------------------------------------------------------------

    private sealed record SeedStateCommand(params IModuleState[] States) : SessionCommand;

    private sealed record SeedStateOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Seeded";
    }

    private sealed class FakeNoblesseItemTemplates : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint template)
        {
            if (template is Client110NoblesseCodeModule.DarkEyeBatteryItemId
                or Client110NoblesseCodeModule.EfficientDarkEyeBatteryItemId
                or Client110NoblesseCodeModule.FlawlessGoldenBerylItemId
                or Client110NoblesseCodeModule.GoldenBerylItemId
                or Client110NoblesseCodeModule.StormWrathNormalTicketItemId
                or Client110NoblesseCodeModule.NoblesseLegendCardItemId
                || Client110NoblesseCodeModule.NoblesseRareCardItemIds.Contains(template))
            {
                return new LocalItemTemplate(template, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 10000, 0, 1, ushort.MaxValue, SampleHash);
            }
            if (template >= 100_000_000u)
                return new LocalItemTemplate(template, LocalItemKind.Equipment, 9, 64, 13, 1, 35, 105, ushort.MaxValue, SampleHash);
            return null;
        }
    }

    private sealed class FakeMeisterItemTemplates : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint template)
            => template is Client110AdvancedDungeonModule.MeisterGoldenBerylItemId
                or Client110AdvancedDungeonModule.MeisterHarmoniousCrystalItemId
                or Client110AdvancedDungeonModule.MeisterMistCoreItemId
                ? new LocalItemTemplate(template, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 10000, 0, 1, ushort.MaxValue, SampleHash)
                : null;
    }

    private sealed class SeedExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is SeedStateCommand seed)
                return ValueTask.FromResult(new CommandEffect("Seed", new SeedStateOutcome(seed.States.ToImmutableArray())));
            if (command is LocalSpecialLobbyTeleportCommand tp && context.Snapshot.Get<LocalChannelState>() is { } ch)
                return ValueTask.FromResult(new CommandEffect("Teleport", new SeedStateOutcome(
                    [ch with { Position = new LocalTownPoint(tp.Town, tp.Area, tp.X, tp.Y, tp.Direction) }])));
            if (command is LocalSystemMailCommand mailCmd
                && context.Snapshot.Get<LocalAccountSnapshot>() is { Selected: { } selected } acc)
            {
                var delivered = LocalMailboxRules.Deliver(selected.Id, selected.Gameplay.Mailbox, mailCmd.DeliveryKey, mailCmd.Draft, mailCmd.Created);
                var nextChar = selected with { Gameplay = selected.Gameplay with { Mailbox = delivered.Next } };
                var nextAcc = acc with { Characters = [nextChar], Selected = nextChar };
                var emptyAssets = new LocalAssetsSnapshot(acc.OwnerGuid, acc.Epoch, selected.Id, selected.Revision, []);
                return ValueTask.FromResult(new CommandEffect(
                    "LocalCommerce",
                    new LocalCommerceOutcome(LocalCommerceStatus.MailDelivered, nextAcc, emptyAssets, MailId: delivered.MailId, Apply: true)));
            }
            return ValueTask.FromResult(new CommandEffect("NoOp", new SeedStateOutcome([])));
        }
    }

    private sealed class DelegateHandler(Func<WirePacket, RouteContext, ValueTask<RouteResult>> fn) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token) => fn(packet, context);
    }

    private sealed class Harness(
        GameSession session,
        RouteContext context,
        Dictionary<RouteKey, IFrameHandler> routes,
        List<WirePacket> outbound)
    {
        public GameSession Session => session;
        public List<WirePacket> Outbound => outbound;
        private ushort _seq = 1;

        public ValueTask<RouteResult> SendAsync(ushort opcode, byte[] body)
        {
            var key = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode);
            if (!routes.TryGetValue(key, out var handler))
                throw new InvalidOperationException($"No route for C{opcode}");
            var pkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, _seq++, false, body, []);
            return handler.HandleAsync(pkt, context, CancellationToken.None);
        }
    }

    private static LocalCharacter MakeTestCharacter(byte level, ushort town, ushort area, ushort charId = 1001, string name = "TestAdv110")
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

        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261124, 10000, 8000);
        var profile = new LocalGameplayProfile(
            [new LocalLearnedSkill(1, 1, 0)],
            progression,
            new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true);

        return new LocalCharacter(charId, 0, name, 0, level, 1700000000, 1, stats,
            town, area, 565, 234, 0, 0, SampleHash)
        {
            Gameplay = profile
        };
    }

    private static async Task<Harness> CreateHarnessAsync(
        int channelId,
        ushort townId,
        ushort area,
        bool mountM1,
        bool mountM2,
        Func<WirePacket, RouteContext, ValueTask<RouteResult>>? innerFallback = null)
    {
        var session = new GameSession(64, new SeedExecutor());
        var character = MakeTestCharacter(110, townId, area);
        if (channelId == 88)
            character = WithFame(character, 31489);
        var account = new LocalAccountSnapshot(
            LocalAccountSnapshot.LocalAccount, session.Id, 1,
            channelId == 1 ? LocalEntryPhase.TownReady : LocalEntryPhase.Selected,
            [character], character);
        var channel = new LocalChannelState(
            channelId == 1 ? LocalChannelKind.Town : LocalChannelKind.SpecialLobby,
            Ready: true,
            Position: new LocalTownPoint(townId, area, 565, 234, 0))
        {
            SpecialChannelId = channelId == 1 ? (ushort)0 : checked((ushort)channelId),
            PendingPlacement = false
        };
        await session.SubmitAsync(new SeedStateCommand(account, channel));

        var outbound = new List<WirePacket>();
        var ctx = new RouteContext(session, (raw, _) =>
        {
            outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = channelId,
            Client110Bridge = true
        };

        var fallback = new DelegateHandler(innerFallback ?? ((_, _) => ValueTask.FromResult(new RouteResult("InnerOk", "ok"))));
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> routes = new ushort[] { 4, 15, 16, 35, 36, 39, 42, 45, 72, 117, 120, 143, 1735 }
            .Select(op => new KeyValuePair<RouteKey, IFrameHandler>(new(TransportKind.Game, PacketDirection.ClientToServer, 1, op), fallback));

        var fixedClock = () => new DateTimeOffset(2026, 11, 24, 15, 0, 0, TimeSpan.Zero);
        if (mountM1)
            routes = Client110AdvancedDungeonModule.Routes(routes, fixedClock);
        if (mountM2)
            routes = Client110NoblesseCodeModule.Routes(routes, fixedClock, itemTemplates: new FakeNoblesseItemTemplates());

        return new Harness(session, ctx, routes.ToDictionary(kvp => kvp.Key, kvp => kvp.Value), outbound);
    }

    private static async Task NoblesseCodeAndTwilightSpecializedOptimizationRegression()
    {
        var dummySession = Guid.NewGuid();
        static LocalDungeonDeathCommand MakeUnattributedDeath(ushort actor)
        {
            byte[] body = new byte[74];
            BinaryPrimitives.WriteUInt32LittleEndian(body, actor);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4, 2), ushort.MaxValue);
            return new LocalDungeonDeathCommand(actor, ushort.MaxValue, [.. body]);
        }

        // =====================================================================
        // 1. 原版贵族机要漏网任务格、召唤怪房与博尔特/毒气灯脚本自毁放行验证
        // =====================================================================
        // 1a. 400001985 (巴斯克维尔) & 400001986 (奥斯塔勒)：杀主体即清房，无视 2 只无敌召唤怪
        foreach (var (dgnId, mapId, mainCode, summonCode) in new (uint, uint, uint, uint)[]
        {
            (400001985u, 400005460u, 407003590u, 407003987u),
            (400001986u, 400005462u, 407003592u, 407003988u)
        })
        {
            var room = new LocalDungeonRoom(1, 0, mapId,
            [
                new LocalDungeonMonster(mainCode, 110, 3, BlocksRoom: true),
                new LocalDungeonMonster(summonCode, 110, 0, BlocksRoom: true),
                new LocalDungeonMonster(summonCode, 110, 0, BlocksRoom: true)
            ], Gates: 2);
            var def = new LocalDungeonDefinition(dgnId, 1, 0, 1, 0, room) { Rooms = [room] };
            var run = new LocalDungeonState(dummySession, 1, 1001, LocalDungeonPhase.Ready, 325, [dgnId])
            {
                Definition = def, Room = room, ActorFirst = 402, DeadActors = [402], DungeonCleared = true
            };
            if (!LocalDungeonCombatRules.Client110CoreBossCleared(run, room)
                || LocalDungeonSettlementRules.ScriptedSettlementActor(run) != 402)
                throw new InvalidOperationException($"Noblesse summon room {dgnId} must clear when main {mainCode} dies");
        }

        // 1b. 400002005 / 400002006 / 400002009 / 400002011 / 400002065 全部任务格清房 + 脚本自毁放行
        var room2006 = new LocalDungeonRoom(1, 0, 400005422u,
        [
            new LocalDungeonMonster(407003980u, 110, 3, BlocksRoom: true),
            new LocalDungeonMonster(407003781u, 110, 0, BlocksRoom: true)
        ], Gates: 2);
        var def2006 = new LocalDungeonDefinition(400002006u, 1, 0, 1, 0, room2006) { Rooms = [room2006] };
        var run2006 = new LocalDungeonState(dummySession, 1, 1001, LocalDungeonPhase.Ready, 325, [400002006u])
        {
            Definition = def2006, Room = room2006, ActorFirst = 402, DeadActors = [403], DungeonCleared = true
        };
        if (!LocalDungeonCombatRules.Client110CoreBossCleared(run2006, room2006)
            || LocalDungeonSettlementRules.ScriptedSettlementActor(run2006) != 403)
            throw new InvalidOperationException("400002006 must clear when visible blocking mobs die even if DummyBoss 407003980 stays alive");

        foreach (var (dgnId, mapId, code, type) in new (uint, uint, uint, byte)[]
        {
            (400001974u, 400005315u, 407003975u, 3),
            (100003315u, 100008790u, 109015863u, 3),
            (400002005u, 100006199u, 407004029u, 3),
            (400002011u, 400005499u, 407003984u, 0),
            (400002011u, 400005500u, 407003980u, 3),
            (400002065u, 400005486u, 407004185u, 0),
            (400002065u, 400005494u, 407004183u, 3)
        })
        {
            var mon = new LocalDungeonMonster(code, 110, type, BlocksRoom: true);
            if (!LocalDungeonCombatRules.IsNoblesseScriptedKill(MakeUnattributedDeath(402), mon, dgnId, mapId))
                throw new InvalidOperationException($"IsNoblesseScriptedKill must allow ({dgnId}, {mapId}, {code})");
        }

        // 1c. 最终 Boss 400001978 (破坏之王后 map 400005386) 脚本自毁 4 连 C117 (ReportedOwnerKey=0xFFFF) 实机回归：
        //     - 4 个 Type3 部件/本体全部以 owner=0xFFFF 零行脚本死亡提交后，第 1 条 C117 必须 Entered (下发 N115+N31)；
        //     - 后续第 2~4 条部件 C117 必须返回 ObjectConfirmed 不冲突；
        //     - 非贵族副本（如 100003141）发送 owner=0xFFFF 的 C117 仍必须被严格拒绝（零放宽回归）。
        {
            string queenDb = Path.Combine(Program.Work, "NOBLESSE-QUEEN-C117-" + Guid.NewGuid().ToString("N") + ".db");
            var store = new SqliteStateStore(queenDb);
            await store.InitializeLocalEntryAsync(default);
            LocalAccountSnapshot acc;
            using (var w = await store.PrepareLoginAsync(Guid.NewGuid(), default)) { w.Commit(); acc = w.Proposed; }
            using (var w = await store.PrepareSaveAsync(acc, acc with { Phase = LocalEntryPhase.CharacterList }, false, default)) { w.Commit(); acc = w.Proposed; }
            var tpl = new LocalEntryTests.SyntheticTemplates().Get(0)! with
            {
                Gameplay = new([], new(0, 110, 0, 0x21, 156, 156, 0, 10000, 8000), LocalQuestState.Empty, true)
            };
            using (var w = await store.PrepareCreateAsync(acc, "QUEEN117", tpl, 1, default)) { w.Commit(); acc = w.Proposed; }
            using (var w = await store.PrepareSaveAsync(acc, acc with { Phase = LocalEntryPhase.Selected, Selected = acc.Characters.Single() }, false, default)) { w.Commit(); acc = w.Proposed; }
            using (var w = await store.PrepareSaveAsync(acc, acc with { Phase = LocalEntryPhase.TownReady }, false, default)) { w.Commit(); acc = w.Proposed; }
            var assets = await store.ReadAssetsAsync(acc, default);

            var finalQueenRoom = new LocalDungeonRoom(1, 0, 400005386u,
            [
                new LocalDungeonMonster(407003785u, 110, 3, BlocksRoom: true),
                new LocalDungeonMonster(407003786u, 110, 3, BlocksRoom: true),
                new LocalDungeonMonster(407003787u, 110, 3, BlocksRoom: true),
                new LocalDungeonMonster(407003788u, 110, 3, BlocksRoom: true)
            ], Gates: 2);
            var queenDef = new LocalDungeonDefinition(400001978u, 1, 0, 1, 0, finalQueenRoom)
            {
                Rooms = [finalQueenRoom],
                ResourceHash = SampleHash,
                DisableDrops = true,
                DisableClearReward = true,
                DisableExperience = true
            };
            var run = new LocalDungeonState(acc.OwnerGuid, acc.Epoch, acc.Selected!.Id, LocalDungeonPhase.Ready, 325, [400001978u], queenDef)
            {
                RunId = Guid.NewGuid(),
                RewardLevel = 110,
                Room = finalQueenRoom,
                ActorFirst = 402,
                InitializedRooms = ImmutableHashSet.Create<(byte, byte)>(((byte)1, (byte)0))
            };

            var combat = new LocalDungeonCombatExecutor(store, new LocalGameplayRulesTests.QuestCatalog(), new LocalGameplayRulesTests.ProgressionCatalog(), new ZeroExpCatalog(), new FoundationExecutor(), enabled: true);
            LocalDungeonSettlementState? settlementState = null;
            CommandContext MakeCtx()
            {
                var states = ImmutableDictionary<Type, IModuleState>.Empty
                    .Add(typeof(LocalAccountSnapshot), acc)
                    .Add(typeof(LocalAssetsSnapshot), assets)
                    .Add(typeof(LocalDungeonState), run);
                if (settlementState is not null)
                    states = states.Add(typeof(LocalDungeonSettlementState), settlementState);
                return new CommandContext(acc.OwnerGuid, new(true, 0, null, states));
            }

            // 本体 402 (破坏之王后 407003785) 以 owner=0xFFFF 零行脚本自毁上报 C39 -> 立即置 DungeonCleared=true
            var bossDeathEff = await combat.ExecuteAsync(MakeUnattributedDeath(402), MakeCtx(), default);
            if (bossDeathEff.Prepared is null)
            {
                var failOut = bossDeathEff.Outcome as LocalDungeonCombatOutcome;
                throw new InvalidOperationException($"400001978 scripted death for boss actor 402 failed: {failOut?.Result} {failOut?.Reason}");
            }
            using (bossDeathEff.Prepared)
                bossDeathEff.Prepared.Commit();
            var committed = (LocalDungeonCombatOutcome)bossDeathEff.Prepared.Success.Outcome!;
            acc = committed.Account;
            assets = committed.Assets!;
            run = committed.Run;
            if (!run.DungeonCleared)
                throw new InvalidOperationException("400001978 must be DungeonCleared after Queen Destroyer scripted death");

            static LocalDungeonBossConfirmationCommand MakeConfirm(ushort actor, ushort owner)
            {
                byte[] body = new byte[39];
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(0, 2), owner);
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2, 2), actor);
                return new LocalDungeonBossConfirmationCommand(actor, owner, body.ToImmutableArray());
            }

            // 连续 4 条 C117 (ReportedOwnerKey=0xFFFF，即使先到的是部件 403 或本体 402)：第 1 条 Entered，后 3 条 ObjectConfirmed
            var settlement = new LocalDungeonSettlementExecutor(store, store, new FoundationExecutor());
            var firstEff = await settlement.ExecuteAsync(MakeConfirm(402, ushort.MaxValue), MakeCtx(), default);
            if (firstEff.Prepared is null)
            {
                var failOut = firstEff.Outcome as LocalDungeonSettlementOutcome;
                throw new InvalidOperationException($"400001978 first C117(owner=0xFFFF) must enter settlement, got {failOut?.Result}: {failOut?.Reason}");
            }
            using (firstEff.Prepared)
                firstEff.Prepared.Commit();
            var entered = (LocalDungeonSettlementOutcome)firstEff.Prepared.Success.Outcome!;
            if (entered.Result != LocalDungeonSettlementStatus.Entered)
                throw new InvalidOperationException($"400001978 first C117 expected Entered, got {entered.Result}");
            acc = entered.Account;
            assets = entered.Assets!;
            settlementState = entered.Settlement!;

            for (ushort partActor = 403; partActor <= 405; partActor++)
            {
                var partEff = await settlement.ExecuteAsync(MakeConfirm(partActor, ushort.MaxValue), MakeCtx(), default);
                var partOut = (LocalDungeonSettlementOutcome)partEff.Outcome!;
                if (partOut.Result != LocalDungeonSettlementStatus.ObjectConfirmed)
                    throw new InvalidOperationException($"400001978 secondary part C117(actor={partActor}) must return ObjectConfirmed, got {partOut.Result}: {partOut.Reason}");
            }

            // 负例：非贵族副本 (100003141) 发送 ReportedOwnerKey=0xFFFF 仍必须拒绝
            var nonNoblesseRun = run with { Definition = queenDef with { Id = 100003141u } };
            bool nonNoblesseRejected = false;
            try
            {
                LocalDungeonSettlementRules.ConfirmationTarget(acc, assets, nonNoblesseRun, MakeConfirm(402, ushort.MaxValue));
            }
            catch (InvalidDataException)
            {
                nonNoblesseRejected = true;
            }
            if (!nonNoblesseRejected)
                throw new InvalidOperationException("Non-Noblesse dungeon C117 with owner=0xFFFF must still be strictly rejected");
        }

        // =====================================================================
        // 2. 原版贵族机要状态机守卫、多角色 C1993/N2190/C2006/C2004 与 PVF 奖励校验
        // =====================================================================
        var hNb = await CreateHarnessAsync(channelId: 80, townId: 141, area: 1, mountM1: false, mountM2: true);

        // 2a. 空闲态 C1997 重连必须拒绝 (err=7)，严禁白嫖开局
        hNb.Outbound.Clear();
        await hNb.SendAsync(1997, []);
        var idleRejoinAck = hNb.Outbound.Single(p => p.Class == 1 && p.Opcode == 1997);
        if (idleRejoinAck.Body[0] != 0 || BinaryPrimitives.ReadUInt16LittleEndian(idleRejoinAck.Body.AsSpan(1, 2)) != 7)
            throw new InvalidOperationException("Idle C1997 rejoin must be rejected with error 7");

        // 2b. C1993 更新 2 角色小队 -> 同步 N2184 + N2187
        var c1993Wire = new PacketWriter(61).Raw(Garbage13(0x91))
            .U8(1).U8(0).U8(0).U8(0).U32(0).I32(1001)
            .U8(1).U8(0).U8(0).U8(0).U32(0).I32(1002)
            .U8(0).U8(0).U8(0).U8(0).U32(0).I32(-1)
            .U8(0).U8(0).U8(0).U8(0).U32(0).I32(-1)
            .Bytes();
        hNb.Outbound.Clear();
        await hNb.SendAsync(1993, c1993Wire);
        if (!hNb.Outbound.Any(p => p.Class == 1 && p.Opcode == 1993 && p.Body[0] == 1)
            || !hNb.Outbound.Any(p => p.Class == 0 && p.Opcode == 2184)
            || !hNb.Outbound.Any(p => p.Class == 0 && p.Opcode == 2187))
            throw new InvalidOperationException("C1993 must ACK success and emit updated N2184 + N2187");

        // 2c. 建房 -> 开局 -> 切回大厅 Area 1 发 C143 必须推送 N2190(53B) 且不推 N2185(1)
        await hNb.SendAsync(1994, new PacketWriter(17).Raw(Garbage13(0x92)).I32(2).Bytes());
        await hNb.SendAsync(1996, []);
        await hNb.Session.SubmitAsync(new LocalSpecialLobbyTeleportCommand(141, 1, 565, 234, 0));
        hNb.Outbound.Clear();
        await hNb.SendAsync(143, new byte[6]);
        var n2190 = hNb.Outbound.SingleOrDefault(p => p.Class == 0 && p.Opcode == 2190)
            ?? throw new InvalidOperationException("Channel 80 lobby entry with active board must emit 53B N2190 DISCONNECT_DATA");
        if (n2190.Body.Length != 53)
            throw new InvalidOperationException($"N2190 length expected 53B, got {n2190.Body.Length}");
        var lobbyN2185 = hNb.Outbound.Single(p => p.Class == 0 && p.Opcode == 2185);
        if (BinaryPrimitives.ReadInt32LittleEndian(lobbyN2185.Body.AsSpan(0, 4)) != 4)
            throw new InvalidOperationException("Channel 80 Area 1 lobby must emit N2185(state=4) while N2190 carries active disconnect data");

        // 2d. 活跃期重复 C1996 / C1995 / C1994 必须被守卫拒绝
        hNb.Outbound.Clear();
        await hNb.SendAsync(1996, []);
        if (hNb.Outbound.Single(p => p.Class == 1 && p.Opcode == 1996).Body[0] != 0)
            throw new InvalidOperationException("Duplicate C1996 during active board must be rejected");
        hNb.Outbound.Clear();
        await hNb.SendAsync(1995, new PacketWriter(17).Raw(Garbage13(0x93)).I32(0).Bytes());
        if (hNb.Outbound.Single(p => p.Class == 1 && p.Opcode == 1995).Body[0] != 0)
            throw new InvalidOperationException("C1995 change difficulty during active board must be rejected");

        // 2e. 全员阵亡 (C2001 hp=0) 自动触发失败结算 N2189(0) -> N2185(state=2)
        await hNb.SendAsync(1997, []);
        hNb.Outbound.Clear();
        await hNb.SendAsync(2001, new PacketWriter(29).Raw(Garbage13(0x94)).I32(0).I32(0).I32(0).I32(0).Bytes());
        var wipeN2189 = hNb.Outbound.SingleOrDefault(p => p.Class == 0 && p.Opcode == 2189)
            ?? throw new InvalidOperationException("Solo wipe via C2001(hp=0) must emit N2189(0) failure notice");
        if (wipeN2189.Body[0] != 0)
            throw new InvalidOperationException("Solo wipe N2189 must have isSuccess=0");
        var wipeN2185 = hNb.Outbound.Single(p => p.Class == 0 && p.Opcode == 2185);
        if (BinaryPrimitives.ReadInt32LittleEndian(wipeN2185.Body.AsSpan(0, 4)) != 2)
            throw new InvalidOperationException("Solo wipe must transition RoomState to 2");

        // 2f. 原版贵族机要 PVF 奖励对齐校验（三难度黑暗之眼储能器 ×10 / 金绿柱石 / 风暴逆鳞券 / 词条 gid=28，绝无 490020118/10317336）
        foreach (var (diff, expectedDarkEye) in new[] { (0, 60u), (1, 70u), (2, 90u) })
        {
            var mats = Client110NoblesseCodeModule.BuildNoblesseClearMaterials(diff, $"test-nb:{diff}");
            if (mats.Any(m => m.ItemId is 490020118u or 10317336u))
                throw new InvalidOperationException("Noblesse clear materials must NEVER contain wrong IDs 490020118 or 10317336");
            if (mats.Single(m => m.ItemId == Client110NoblesseCodeModule.DarkEyeBatteryItemId).Count != expectedDarkEye)
                throw new InvalidOperationException($"Noblesse diff={diff} DarkEyeBattery expected {expectedDarkEye}");
            if (!mats.Any(m => m.ItemId == Client110NoblesseCodeModule.EfficientDarkEyeBatteryItemId && m.Count >= 60u)
                || !mats.Any(m => m.ItemId == Client110NoblesseCodeModule.FlawlessGoldenBerylItemId && m.Count > 0)
                || !mats.Any(m => m.ItemId == Client110NoblesseCodeModule.GoldenBerylItemId && m.Count > 0)
                || !mats.Any(m => m.ItemId == Client110NoblesseCodeModule.StormWrathNormalTicketItemId && m.Count == 1u))
                throw new InvalidOperationException($"Noblesse diff={diff} missing required PVF clear materials");
            var rule = Client110NoblesseCodeModule.ResolveNoblesseOptionLevelRule(diff, usedEnhancedTicket: false);
            var enhRule = Client110NoblesseCodeModule.ResolveNoblesseOptionLevelRule(diff, usedEnhancedTicket: true);
            if (rule.GroupId != 28 || rule.ColumnIndex != diff || enhRule.ColumnIndex != 3 + diff)
                throw new InvalidOperationException($"Noblesse option level rule mismatch for diff={diff}");
        }

        // =====================================================================
        // 3. 贵族机要：暮色 (100003315) N2325 网格对齐、2P 组队同步与 PVF 奖励校验
        // =====================================================================
        await using var partyWorld = new LocalPartyWorld();
        var fixedNow = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);

        static async Task<(GameSession Session, List<WirePacket> Outbound)> CreateDuskPeerAsync(string accountName, ushort charId, string name)
        {
            var s = new GameSession(64, new SeedExecutor());
            var c = MakeTestCharacter(110, 137, 1, charId, name);
            var acc = new LocalAccountSnapshot(accountName, s.Id, 1, LocalEntryPhase.TownReady, [c], c);
            var ch = new LocalChannelState(LocalChannelKind.Town, Ready: true, Position: new LocalTownPoint(137, 1, 225, 300, 0))
            {
                SelectionGeneration = 1,
                PendingPlacement = false
            };
            await s.SubmitAsync(new SeedStateCommand(acc, ch));
            return (s, new List<WirePacket>());
        }

        var (dLeadSession, dLeadOut) = await CreateDuskPeerAsync("cloud:201", 2001, "DuskLead");
        var (dMateSession, dMateOut) = await CreateDuskPeerAsync("cloud:202", 2002, "DuskMate");
        await using var _d1 = dLeadSession;
        await using var _d2 = dMateSession;

        RouteContext[] duskPeers = [];
        RouteContext MakeDuskCtx(GameSession s, List<WirePacket> o) =>
            new(s, (raw, _) =>
            {
                o.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask)
            {
                ChannelId = 1,
                Client110Bridge = true,
                OnlinePeers = () => duskPeers,
                FindOnlinePeer = id => duskPeers.FirstOrDefault(c => c.Session.Id == id),
                TrySendBatch = (frames, guard) =>
                {
                    if (!guard()) return false;
                    foreach (var f in frames)
                        o.Add(PacketCodec.Decode(f, TransportKind.Game, PacketDirection.ServerToClient));
                    return true;
                }
            };
        var dLeadCtx = MakeDuskCtx(dLeadSession, dLeadOut);
        var dMateCtx = MakeDuskCtx(dMateSession, dMateOut);
        duskPeers = [dLeadCtx, dMateCtx];

        var dLeadId = LocalPartyModule.CaptureScope(dLeadSession, 1, ready: true)!;
        var dMateId = LocalPartyModule.CaptureScope(dMateSession, 1, ready: true)!;
        await partyWorld.SetAsync(dLeadId, LocalPartyPreferences.Default);
        await partyWorld.InviteAsync(dLeadId, dMateId, 2u);
        await partyWorld.AnswerAsync(dMateId, (ushort)dLeadId.Character, accepted: true);

        var duskFallback = new DelegateHandler(async (pkt, ctx) =>
        {
            if (pkt.Opcode is 42 or 72)
                await ctx.Session.SubmitAsync(new SeedStateCommand(LocalDungeonState.Empty));
            return new RouteResult("InnerOk", "ok");
        });
        var duskRoutes = Client110AdvancedDungeonModule.Routes(
            new ushort[] { 4, 15, 16, 35, 36, 39, 42, 45, 46, 72, 117, 120, 143, 1735 }
                .Select(op => new KeyValuePair<RouteKey, IFrameHandler>(new(TransportKind.Game, PacketDirection.ClientToServer, 1, op), duskFallback)),
            clock: () => fixedNow,
            parties: partyWorld)
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);

        var dLead = new Harness(dLeadSession, dLeadCtx, duskRoutes, dLeadOut);
        var dMate = new Harness(dMateSession, dMateCtx, duskRoutes, dMateOut);

        // 3a. 队长发 C2083 -> 全队 2 人都收到 N2325(1->2)，网格严格含 Start=30 / 4领主=20..23 / Boss=31 / 2 Buff / 2 Bonus
        await dLead.SendAsync(2083, []);
        if (dLeadOut.Count(p => p.Class == 0 && p.Opcode == 2325) != 2
            || dMateOut.Count(p => p.Class == 0 && p.Opcode == 2325) != 2)
            throw new InvalidOperationException("2P Noblesse Twilight C2083 must broadcast N2325(1->2) to ALL party members");

        var startN2325 = dMateOut.Last(p => p.Class == 0 && p.Opcode == 2325).Body;
        var attrs = new List<(uint Attr, byte X, byte Y, byte Cleared)>();
        for (int i = 0; i < 18; i++)
        {
            int off = 20 + i * 8;
            uint attr = BinaryPrimitives.ReadUInt32LittleEndian(startN2325.AsSpan(off, 4));
            if (attr != 0)
                attrs.Add((attr, startN2325[off + 4], startN2325[off + 5], startN2325[off + 6]));
        }
        if (!attrs.Any(n => n.Attr == 30 && n.X == 0 && n.Y == 1 && n.Cleared == 1)
            || !attrs.Any(n => n.Attr == 20 && n.X == 1 && n.Y == 1)
            || !attrs.Any(n => n.Attr == 21 && n.X == 2 && n.Y == 1)
            || !attrs.Any(n => n.Attr == 22 && n.X == 3 && n.Y == 1)
            || !attrs.Any(n => n.Attr == 23 && n.X == 4 && n.Y == 1)
            || !attrs.Any(n => n.Attr == 31 && n.X == 5 && n.Y == 1)
            || attrs.Count(n => n.Attr is 1 or 2) != 2
            || attrs.Count(n => n.Attr is >= 10 and <= 15) != 2)
        {
            throw new InvalidOperationException("N2325 grid must match noblessecodesemiraid.cos: Start(30), 4 Lords(20..23), Boss(31), 2 Buffs(1/2), 2 Bonus(10..15)");
        }

        // 3b. 图内击破 (1,1) 博尔特 -> 实时向全队 2 人广播 N2325(state=2, (1,1).Cleared=1)
        var voltRoom = new LocalDungeonRoom(1, 1, 100008790u, [new LocalDungeonMonster(109015863u, 110, 3, BlocksRoom: true)], Gates: 3);
        var queenRoom = new LocalDungeonRoom(5, 1, 100008800u, [new LocalDungeonMonster(109015855u, 110, 3, BlocksRoom: true)], Gates: 1);
        var duskDef = new LocalDungeonDefinition(100003315u, 1, 0, 5, 1, voltRoom) { Difficulty = 2, Rooms = [voltRoom, queenRoom] };
        var voltClearedRun = new LocalDungeonState(dLeadSession.Id, 1, 2001, LocalDungeonPhase.Ready, 346, [100003315u])
        {
            Definition = duskDef,
            Room = voltRoom,
            ActorFirst = 402,
            DeadActors = [402],
            ClearedRooms = [(1, 1)],
            DungeonCleared = false
        };
        await dLeadSession.SubmitAsync(new SeedStateCommand(voltClearedRun));
        dLeadOut.Clear();
        dMateOut.Clear();
        await dLead.SendAsync(39, new byte[12]);
        if (!dLeadOut.Any(p => p.Class == 0 && p.Opcode == 2325)
            || !dMateOut.Any(p => p.Class == 0 && p.Opcode == 2325))
            throw new InvalidOperationException("Clearing VoltMX3 room in 2P Twilight must broadcast live N2325 update to all party members");

        // 3c. 击破最终 Boss 破坏之王后 -> 全队实时收到 N2325(state=5, subState=1) 解锁 UI 0xa0 F12 返回城镇
        var queenClearedRun = voltClearedRun with
        {
            Room = queenRoom,
            DeadActors = [402],
            ClearedRooms = [(1, 1), (5, 1)],
            DungeonCleared = true
        };
        await dLeadSession.SubmitAsync(new SeedStateCommand(queenClearedRun));
        dLeadOut.Clear();
        dMateOut.Clear();
        await dLead.SendAsync(39, new byte[12]);
        var leadFinal = dLeadOut.LastOrDefault(p => p.Class == 0 && p.Opcode == 2325)
            ?? throw new InvalidOperationException("2P Twilight boss clear must emit N2325(5,1) to leader");
        var mateFinal = dMateOut.LastOrDefault(p => p.Class == 0 && p.Opcode == 2325)
            ?? throw new InvalidOperationException("2P Twilight boss clear must emit N2325(5,1) to teammate");
        if (BinaryPrimitives.ReadInt32LittleEndian(leadFinal.Body.AsSpan(0, 4)) != 5
            || BinaryPrimitives.ReadUInt32LittleEndian(leadFinal.Body.AsSpan(4, 4)) != 1u
            || BinaryPrimitives.ReadInt32LittleEndian(mateFinal.Body.AsSpan(0, 4)) != 5
            || BinaryPrimitives.ReadUInt32LittleEndian(mateFinal.Body.AsSpan(4, 4)) != 1u)
            throw new InvalidOperationException("2P Twilight boss clear N2325 must be (state=5, subState=1) for both members");

        // 3d. C1735 放弃在 2P 组队下广播全队 N2325(state=5, subState=2)
        await dLead.SendAsync(2083, []);
        dLeadOut.Clear();
        dMateOut.Clear();
        await dLead.SendAsync(1735, []);
        var leadAbort2325 = dLeadOut.Single(p => p.Class == 0 && p.Opcode == 2325);
        var mateAbort2325 = dMateOut.Single(p => p.Class == 0 && p.Opcode == 2325);
        if (BinaryPrimitives.ReadInt32LittleEndian(leadAbort2325.Body.AsSpan(0, 4)) != 5
            || BinaryPrimitives.ReadUInt32LittleEndian(leadAbort2325.Body.AsSpan(4, 4)) != 2u
            || BinaryPrimitives.ReadInt32LittleEndian(mateAbort2325.Body.AsSpan(0, 4)) != 5
            || BinaryPrimitives.ReadUInt32LittleEndian(mateAbort2325.Body.AsSpan(4, 4)) != 2u)
            throw new InvalidOperationException("2P Twilight C1735 abort must broadcast N2325(5,2) to ALL party members");

        // 3e. 暮色 PVF 奖励对齐校验（三难度黑暗之眼储能器 ×10 / 金绿柱石 / 风暴逆鳞券 / 强化券附加高词条 105 史诗 / gid=27）
        foreach (int diff in new[] { 0, 1, 2 })
        {
            var r = Client110AdvancedDungeonModule.BuildNoblesseSemiClearRewards(
                diff, $"test-dusk:{diff}", usedEnhancedTicket: true, compensateVoltEpic: false);
            uint de = r.Single(x => x.ItemId == Client110NoblesseCodeModule.DarkEyeBatteryItemId).Count;
            uint eff = r.Single(x => x.ItemId == Client110NoblesseCodeModule.EfficientDarkEyeBatteryItemId).Count;
            bool validDe = diff == 0 ? de is 10u or 20u : de is 20u or 30u;
            bool validEff = diff == 0 ? eff is 10u or 20u : eff is 20u or 30u;
            if (!validDe || !validEff)
                throw new InvalidOperationException($"Twilight diff={diff} DarkEye counts out of PVF×10 range: {de}/{eff}");
            if (!r.Any(x => x.ItemId == Client110NoblesseCodeModule.StormWrathNormalTicketItemId && x.Count == 1u)
                || !r.Any(x => x.ItemId == Client110NoblesseCodeModule.GoldenBerylItemId && x.Count >= 50u)
                || !r.Any(x => x.UseEnhancedOptionRule))
                throw new InvalidOperationException($"Twilight diff={diff} missing PVF clear rewards or enhanced epic bonus");
            var rule = Client110AdvancedDungeonModule.ResolveNoblesseSemiOptionLevelRule(diff, usedEnhancedTicket: false);
            var enhRule = Client110AdvancedDungeonModule.ResolveNoblesseSemiOptionLevelRule(diff, usedEnhancedTicket: true);
            if (rule.GroupId != 27 || rule.ColumnIndex != diff || enhRule.ColumnIndex != 3 + diff)
                throw new InvalidOperationException($"Twilight option level rule mismatch for diff={diff}");
        }
    }

    private static async Task SolidarisDcodWcvWarpConnectivityAndPartySyncRegression()
    {
        // 1. 2P 组队下验证 毁坏的寂静城 (C2007/N2192)、白云溪谷 (C2129/N2422/N2423)、索利达里斯 (C2131/N2424)
        //    全队状态广播、图内事件广播、未通关中途退图 state=4 复位与 C1735 放弃全队复位。
        await using var world = new LocalPartyWorld();
        var fixedNow = new DateTimeOffset(2026, 12, 2, 5, 0, 0, TimeSpan.Zero);

        async Task<(GameSession Session, List<WirePacket> Out)> CreatePeerAsync(string accountName, ushort charId, string name)
        {
            var s = new GameSession(64, new SeedExecutor());
            var c = MakeTestCharacter(110, 168, 5, charId, name);
            var acc = new LocalAccountSnapshot(accountName, s.Id, 1, LocalEntryPhase.TownReady, [c], c);
            var ch = new LocalChannelState(LocalChannelKind.Town, Ready: true, Position: new LocalTownPoint(168, 5, 500, 200, 0))
            {
                SelectionGeneration = 1,
                PendingPlacement = false
            };
            await s.SubmitAsync(new SeedStateCommand(acc, ch));
            return (s, new List<WirePacket>());
        }

        var (leadSession, leadOut) = await CreatePeerAsync("cloud:301", 301, "AdvLead");
        var (mateSession, mateOut) = await CreatePeerAsync("cloud:302", 302, "AdvMate");
        await using var _s1 = leadSession;
        await using var _s2 = mateSession;

        RouteContext[] peers = [];
        RouteContext MakeCtx(GameSession s, List<WirePacket> o) =>
            new(s, (raw, _) =>
            {
                o.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask)
            {
                ChannelId = 19,
                Client110Bridge = true,
                OnlinePeers = () => peers,
                FindOnlinePeer = id => peers.FirstOrDefault(c => c.Session.Id == id),
                TrySendBatch = (frames, guard) =>
                {
                    if (!guard()) return false;
                    foreach (var f in frames)
                        o.Add(PacketCodec.Decode(f, TransportKind.Game, PacketDirection.ServerToClient));
                    return true;
                }
            };
        var leadCtx = MakeCtx(leadSession, leadOut);
        var mateCtx = MakeCtx(mateSession, mateOut);
        peers = [leadCtx, mateCtx];

        var leadId = LocalPartyModule.CaptureScope(leadSession, 19, ready: true) ?? throw new InvalidOperationException("lead party id missing");
        var mateId = LocalPartyModule.CaptureScope(mateSession, 19, ready: true) ?? throw new InvalidOperationException("mate party id missing");
        if (!(await world.SetAsync(leadId, LocalPartyPreferences.Default with { SemiRaidType = 9, AllowClient110OrdinarySemiRaid = true })).Accepted)
            throw new InvalidOperationException("advanced party create failed");
        if (!(await world.InviteAsync(leadId, mateId, 0)).Accepted || !(await world.AnswerAsync(mateId, 301, true)).Accepted)
            throw new InvalidOperationException("2P join failed");

        var fallback = new DelegateHandler(async (pkt, ctx) =>
        {
            if (pkt.Opcode is 42 or 72)
                await ctx.Session.SubmitAsync(new SeedStateCommand(LocalDungeonState.Empty));
            return new RouteResult("InnerOk", "ok");
        });
        var routes = Client110AdvancedDungeonModule.Routes(
            new ushort[] { 4, 15, 16, 35, 36, 39, 42, 45, 46, 72, 117, 120, 143, 1735 }
                .Select(op => new KeyValuePair<RouteKey, IFrameHandler>(new(TransportKind.Game, PacketDirection.ClientToServer, 1, op), fallback)),
            clock: () => fixedNow,
            parties: world)
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);

        var leadHarness = new Harness(leadSession, leadCtx, routes, leadOut);
        byte[] wcvDieBody = new byte[13 + 80];
        Garbage13(2).CopyTo(wcvDieBody, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(wcvDieBody.AsSpan(13, 4), 109015745u);
        BinaryPrimitives.WriteUInt32LittleEndian(wcvDieBody.AsSpan(17, 4), 2u);
        (ushort StartOp, ushort EventOp, byte[] EventBody, ushort InfoNotice, uint DungeonId, int StateOffset, int RecoveryTsOffset)[] cases =
        [
            (2007, 2008, new PacketWriter(13 + 8).Raw(Garbage13(1)).U32(2).U32(1).Bytes(), 2192, 100002627u, 0, 17),
            (2129, 2130, wcvDieBody, 2422, 100003312u, 0, 21),
            (2131, 2132, new PacketWriter(13 + 4).Raw(Garbage13(3)).U32(1).Bytes(), 2424, 100003318u, 0, 20)
        ];

        foreach (var (startOp, eventOp, eventBody, infoNotice, dungeonId, stateOffset, recoveryTsOffset) in cases)
        {
            leadOut.Clear();
            mateOut.Clear();
            await leadHarness.SendAsync(startOp, []);
            var leadInfos = leadOut.Where(p => p.Class == 0 && p.Opcode == infoNotice).ToArray();
            var mateInfos = mateOut.Where(p => p.Class == 0 && p.Opcode == infoNotice).ToArray();
            if (leadInfos.Length < 2 || mateInfos.Length < 2)
                throw new InvalidOperationException($"2P {dungeonId} start C{startOp} must broadcast N{infoNotice}(1,2) to ALL members");
            if (leadInfos.Any(p => BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(recoveryTsOffset, 4)) != 0u))
                throw new InvalidOperationException($"2P {dungeonId} start N{infoNotice} recoveryDeadlineTs must be 0 (never trigger grey recovery screen)");

            leadOut.Clear();
            mateOut.Clear();
            await leadHarness.SendAsync(eventOp, eventBody);
            if (!leadOut.Any(p => p.Class == 0 && p.Opcode == infoNotice)
                || !mateOut.Any(p => p.Class == 0 && p.Opcode == infoNotice))
                throw new InvalidOperationException($"2P {dungeonId} event C{eventOp} must broadcast N{infoNotice} to ALL members");

            // 未通关中途退图 (C42) -> 双方均收到 state=5, subState=2 复位通知
            var dummyRoom = new LocalDungeonRoom(0, 0, 1u, [], Gates: 0);
            var dummyDef = new LocalDungeonDefinition(dungeonId, 1, 0, 0, 0, dummyRoom) { Rooms = [dummyRoom] };
            await leadSession.SubmitAsync(new SeedStateCommand(
                new LocalDungeonState(leadSession.Id, 1, 301, LocalDungeonPhase.Ready, 1, [dungeonId])
                { Definition = dummyDef, Room = dummyRoom, DungeonCleared = false }));
            leadOut.Clear();
            mateOut.Clear();
            await leadHarness.SendAsync(42, []);
            var leadAbort = leadOut.LastOrDefault(p => p.Class == 0 && p.Opcode == infoNotice)
                ?? throw new InvalidOperationException($"2P {dungeonId} mid-run exit must send N{infoNotice}(5,2) to leader");
            var mateAbort = mateOut.LastOrDefault(p => p.Class == 0 && p.Opcode == infoNotice)
                ?? throw new InvalidOperationException($"2P {dungeonId} mid-run exit must send N{infoNotice}(5,2) to teammate");
            if (BinaryPrimitives.ReadInt32LittleEndian(leadAbort.Body.AsSpan(stateOffset, 4)) != 5
                || BinaryPrimitives.ReadUInt32LittleEndian(leadAbort.Body.AsSpan(stateOffset + 4, 4)) != 2u
                || BinaryPrimitives.ReadInt32LittleEndian(mateAbort.Body.AsSpan(stateOffset, 4)) != 5
                || BinaryPrimitives.ReadUInt32LittleEndian(mateAbort.Body.AsSpan(stateOffset + 4, 4)) != 2u)
                throw new InvalidOperationException($"2P {dungeonId} mid-run exit must be (state=5, subState=2) for both members");
        }

        // 1b. 验证 机械七战神 (C1986->N2181 +0x14) 与 贵族机要：暮色 (C2083->N2325 +0x10) 开局 recoveryDeadlineTs 严格为 0
        leadOut.Clear();
        await leadHarness.SendAsync(1986, []);
        var meisterInfos = leadOut.Where(p => p.Class == 0 && p.Opcode == 2181).ToArray();
        if (meisterInfos.Length < 2 || meisterInfos.Any(p => BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(20, 4)) != 0u))
            throw new InvalidOperationException("Meister C1986 N2181[+0x14] recoveryDeadlineTs must be 0");
        await leadHarness.SendAsync(1735, []);

        leadOut.Clear();
        await leadHarness.SendAsync(2083, []);
        var twilightInfos = leadOut.Where(p => p.Class == 0 && p.Opcode == 2325).ToArray();
        if (twilightInfos.Length < 2 || twilightInfos.Any(p => BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(16, 4)) != 0u))
            throw new InvalidOperationException("Noblesse Twilight C2083 N2325[+0x10] recoveryDeadlineTs must be 0");
        await leadHarness.SendAsync(1735, []);

        // 2. 真实 110CN Script.pvf 实测：索利达里斯 (100003318) 起点假人非阻塞 + 27/27 全房连通，寂静城 (100002627) 20/20 全房连通
        string? pvfPath = new[]
        {
            @"C:\Games\110CN\110CN\Script.pvf",
            @"C:\Games\110CN\analysis-20261123\startup-recovery\pvf-candidates\20261125-danjin-grades\Script.pvf"
        }.FirstOrDefault(File.Exists);
        const string profilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (pvfPath is not null && File.Exists(profilePath))
        {
            using var provider = new PvfResourceProvider(pvfPath, clientProfilePath: profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
            var catalog = new LocalDungeonCatalog(provider);
            var ch = MakeTestCharacter(110, 168, 7);

            var sol = catalog.GetForCharacter(357, 100003318u, ch, 0, [], 0)
                ?? throw new InvalidOperationException("Real PVF failed to load Solidaris (100003318)");
            if (sol.Start.Monsters.Any(m => m.Code == 109015819u && m.BlocksRoom))
                throw new InvalidOperationException("Solidaris start room Dummy 109015819 must not block room clearing");
            var solRun = new LocalDungeonState(Guid.NewGuid(), 1, 1, LocalDungeonPhase.Ready, 1, [])
            { Definition = sol, Room = sol.Start };
            var jumped = LocalDungeonNavigation.Destination(solRun, 1, 1);
            if (jumped.X != 1 || jumped.Y != 1)
                throw new InvalidOperationException("Solidaris must allow warp from Start(0,0) to (1,1)");
            var bossJump = LocalDungeonNavigation.Destination(solRun with { Room = jumped, ClearedRooms = [(1, 1)] }, sol.BossX, sol.BossY);
            if (bossJump.X != sol.BossX || bossJump.Y != sol.BossY)
                throw new InvalidOperationException("Solidaris must allow warp to Boss room (0,3)");

            var dcod = catalog.GetForCharacter(328, 100002627u, ch, 0, [], 0)
                ?? throw new InvalidOperationException("Real PVF failed to load DCOD (100002627)");
            var dcodRun = new LocalDungeonState(Guid.NewGuid(), 1, 1, LocalDungeonPhase.Ready, 1, [])
            { Definition = dcod, Room = dcod.Start };
            var specialRoom = LocalDungeonNavigation.Destination(dcodRun, 0, 4);
            var backMain = LocalDungeonNavigation.Destination(dcodRun with { Room = specialRoom, ClearedRooms = [(0, 4)] }, 0, 3);
            if (specialRoom.Y != 4 || backMain.X != 0 || backMain.Y != 3)
                throw new InvalidOperationException("DCOD must allow warp to and from bottom special named rooms (0..3,4)");
        }
    }

    private static LocalCharacter WithFame(LocalCharacter character, long fame)
        => character with { Stats = new LocalCharacterStats(character.Stats.Values.SetItem("fame", fame)) };
}
