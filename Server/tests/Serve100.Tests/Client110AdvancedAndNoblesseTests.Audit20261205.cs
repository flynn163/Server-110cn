using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

public static partial class Client110AdvancedAndNoblesseTests
{
    /// <summary>
    /// 2026-12-05 高级地下城全景审计修复端到端回归：
    /// 1) 白云溪谷 / 毁坏的寂静城 / 索利达里斯：C16 激活守卫、名望预检、通关瞬间 state=3、即时发奖、白云悬赏任务与索利达里斯 11 岛节点/3 级 Buff 上限；
    /// 2) 严格仿官每周次数持久化（周四 06:00 切周重置；白云溪谷与索利达里斯共享每周 2 次配额）；
    /// 3) 未知之森 (Ch87 / Gate 358 / 100003392 &amp; 100003393)：C2127/ACK2127/N2418/N2419 精确线格式、双本名望校验、通关礼盒直发与真实 PVF 加载；
    /// 4) 风暴逆鳞普通不可交易金绿柱石 (10334795) 优先扣减与混扣兼容；
    /// 5) 贵族机要原版重启持久化恢复、副角色装备 C2006 真实读取、副角色邮箱 C2004 真实投递及 C2002 彻底清空。
    /// </summary>
    public static async Task AdvancedDungeonAudit20261205EndToEnd()
    {
        var store = new InMemoryClient110AdvancedDungeonStore();
        var now = new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.FromHours(8));

        static LocalItemTemplate MakeStackTpl(uint id)
            => new(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 10000, 0, 1, ushort.MaxValue, SampleHash);

        static LocalItemTemplate MakeEquipTpl(uint id)
            => new(id, LocalItemKind.Equipment, 9, 64, 12, 1, 35, 105, ushort.MaxValue, SampleHash) { WornSlotIsNative = true };

        static LocalItemAsset MakeItemAsset(LocalItemTemplate tpl, uint count, byte location, ushort slot)
            => new(Guid.NewGuid(), tpl, count, location, slot, new LocalItemAttributes(100, 35),
                new byte[119].ToImmutableArray(), ImmutableArray<byte>.Empty);

        // ---------------------------------------------------------------------
        // 1. 未知之森协议线格式与 C2127/ACK2127/N2418/N2419 完整闭环
        // ---------------------------------------------------------------------
        Check.Equal(1, Client110AdvancedDungeonPackets.AckUnknownForestStartSuccess().Length);
        Check.Equal((byte)1, Client110AdvancedDungeonPackets.AckUnknownForestStartSuccess()[0]);
        byte[] ack2127Fail = Client110AdvancedDungeonPackets.AckUnknownForestStartFailure(4, 0xD9u, [0xDD, -1, -1, -1, -1, -1, -1, -1]);
        Check.Equal(39, ack2127Fail.Length);
        Check.Equal((byte)0, ack2127Fail[0]);
        Check.Equal((ushort)4, BinaryPrimitives.ReadUInt16LittleEndian(ack2127Fail.AsSpan(1, 2)));
        Check.Equal(0xD9u, BinaryPrimitives.ReadUInt32LittleEndian(ack2127Fail.AsSpan(3, 4)));
        Check.Equal(0xDD, BinaryPrimitives.ReadInt32LittleEndian(ack2127Fail.AsSpan(7, 4)));

        byte[] n2418 = Client110AdvancedDungeonPackets.N2418UnknownForestInfo(1, 0, 2100);
        Check.Equal(13, n2418.Length);
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(n2418.AsSpan(0, 4)));
        Check.Equal(2100u, BinaryPrimitives.ReadUInt32LittleEndian(n2418.AsSpan(8, 4)));

        byte[] n2419 = Client110AdvancedDungeonPackets.N2419UnknownForestClearReward(1u, [
            new Client110UnknownForestMemberReward(0, [new Client110UnknownForestRewardSlot(1, 10348851, 1)])
        ]);
        Check.Equal(1208, n2419.Length);
        Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(n2419.AsSpan(10, 4)));  // slot0 lastValidIndex = 0 (1 item)
        Check.Equal(10348851, BinaryPrimitives.ReadInt32LittleEndian(n2419.AsSpan(15, 4)));
        Check.Equal(-1, BinaryPrimitives.ReadInt32LittleEndian(n2419.AsSpan(10 + 150, 4))); // slot1 empty = -1

        // ---------------------------------------------------------------------
        // 2. 风暴逆鳞普通：不可交易金绿柱石 (10334795) 优先扣减 & 混合扣减
        // ---------------------------------------------------------------------
        var stormCost = new LocalMaterialEntryCost(
            MaterialItemId: 10327283u,
            MaterialCount: 30u,
            MaterialName: "金绿柱石",
            DungeonName: "风暴逆鳞（普通）",
            FreePassItemIds: [10348513u],
            AlternateMaterialItemIds: [10334795u]);
        var nonTradeItem = MakeItemAsset(MakeStackTpl(10334795u), 12, location: 0, slot: 121);
        var tradableItem = MakeItemAsset(MakeStackTpl(10327283u), 25, location: 0, slot: 122);
        var stormAssets = new LocalAssetsSnapshot(Guid.NewGuid(), 1, 1001, 1, [])
        {
            Items = [nonTradeItem, tradableItem]
        };
        Check.True(stormCost.TryPlanDebits(stormAssets, now, out var stormDebits), "Storm normal entry must accept 10334795 + 10327283");
        Check.Equal(2, stormDebits.Length);
        Check.Equal(nonTradeItem.InstanceId, stormDebits[0].InstanceId);
        Check.Equal(12u, stormDebits[0].Count);
        Check.Equal(tradableItem.InstanceId, stormDebits[1].InstanceId);
        Check.Equal(18u, stormDebits[1].Count);

        // ---------------------------------------------------------------------
        // 3. 白云溪谷 / 索利达里斯 / 毁坏的寂静城 / 未知之森：守卫、名望、通关即 state=3、共享周次 2/2 与切周重置
        // ---------------------------------------------------------------------
        var deliveredMailKeys = new List<string>();
        await using var session = new GameSession(64, new Audit20261205Executor(deliveredMailKeys));
        var hero = WithFame(MakeTestCharacter(110, 168, 5, charId: 1001), 60000);
        var lowFameHero = WithFame(MakeTestCharacter(110, 168, 5, charId: 1001), 10000);
        var acc = new LocalAccountSnapshot("cloud:9001001", session.Id, 1, LocalEntryPhase.TownReady, [hero], hero);
        var assets = new LocalAssetsSnapshot(session.Id, 1, 1001, 1, []);
        await session.SubmitAsync(new SeedStateCommand(
            acc,
            assets,
            new LocalChannelState(LocalChannelKind.Town, Ready: true, Position: new LocalTownPoint(168, 5, 100, 100, 0))));

        var templateMap = new Dictionary<uint, LocalItemTemplate>
        {
            [10345834u] = MakeStackTpl(10345834u),
            [10344910u] = MakeStackTpl(10344910u),
            [10343406u] = MakeStackTpl(10343406u),
            [10343407u] = MakeStackTpl(10343407u),
            [10343409u] = MakeStackTpl(10343409u),
            [10348941u] = MakeStackTpl(10348941u),
            [10343411u] = MakeStackTpl(10343411u),
            [10343415u] = MakeStackTpl(10343415u),
            [10344901u] = MakeStackTpl(10344901u),
            [10348944u] = MakeStackTpl(10348944u),
            [10326939u] = MakeStackTpl(10326939u),
            [10337705u] = MakeStackTpl(10337705u),
            [10327283u] = MakeStackTpl(10327283u),
            [10348851u] = MakeStackTpl(10348851u),
            [10348852u] = MakeStackTpl(10348852u)
        };
        var itemTemplates = new DictItemTemplates(templateMap);

        var outbound = new List<WirePacket>();
        var ctx = new RouteContext(session, (raw, _) =>
        {
            outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        var innerHandler = new DelegateHandler(async (pkt, c) =>
        {
            if (pkt.Opcode is 42 or 72)
                await c.Session.SubmitAsync(new SeedStateCommand(LocalDungeonState.Empty));
            return new RouteResult("InnerOk", "ok");
        });
        var currentTime = now;
        var routes = Client110AdvancedDungeonModule.Routes(
            new ushort[] { 4, 12, 13, 15, 16, 35, 36, 39, 42, 45, 46, 72, 117, 120, 143, 1645, 1735 }
                .Select(op => new KeyValuePair<RouteKey, IFrameHandler>(new(TransportKind.Game, PacketDirection.ClientToServer, 1, op), innerHandler)),
            clock: () => currentTime,
            itemTemplates: itemTemplates,
            advancedStore: store)
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
        var h = new Harness(session, ctx, routes, outbound);

        // 3a. 白云溪谷未激活直接 C16 必须被激活守卫拦截
        outbound.Clear();
        await h.SendAsync(16, new PacketWriter(21).U32(100003312u).Raw(new byte[17]).Bytes());
        Check.True(outbound.Any(p => p.Class == 1 && p.Opcode == 16 && p.Body[0] == 0), "Direct WCV C16 without C2129 must be rejected");

        // 3b. 名望不足 (10000 < 36132) 发 C2129/C2131/C2007/C1986 必须预检拒绝且返回 23B 失败 ACK (err=0x155)，杜绝 3B 触发客户端 C217 吞提示
        await session.SubmitAsync(new SeedStateCommand(acc with { Characters = [lowFameHero], Selected = lowFameHero }));
        foreach (ushort startOp in (ushort[])[2129, 2131, 2007, 1986])
        {
            outbound.Clear();
            await h.SendAsync(startOp, []);
            var failAck = outbound.Single(p => p.Class == 1 && p.Opcode == startOp);
            Check.Equal((byte)0, failAck.Body[0]);
            Check.Equal(23, failAck.Body.Length);
            Check.Equal((ushort)0x155, BinaryPrimitives.ReadUInt16LittleEndian(failAck.Body.AsSpan(1, 2)));
        }

        // 3c. 恢复高名望 -> C2129 启动白云溪谷 -> C2130 达成悬赏任务 -> Boss 房通关瞬间立刻推 N2422(state=3) 且即时发奖落库！
        await session.SubmitAsync(new SeedStateCommand(acc));
        outbound.Clear();
        await h.SendAsync(2129, []);
        Check.True(outbound.Any(p => p.Class == 1 && p.Opcode == 2129 && p.Body[0] == 1), "WCV C2129 must succeed with 60000 fame");

        outbound.Clear();
        var wcvKill = new PacketWriter(93).Raw(Garbage13(1)).U32(109015775u).U32(50u).Raw(new byte[72]).Bytes();
        await h.SendAsync(2130, wcvKill);
        var n2423 = outbound.Single(p => p.Class == 0 && p.Opcode == 2423);
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(n2423.Body.AsSpan(4, 4))); // missionState == 2 (Completed)
        Check.Equal(10344910u, BinaryPrimitives.ReadUInt32LittleEndian(n2423.Body.AsSpan(13, 4))); // reward slot0 = 稀薄迷雾

        var wcvBossRoom = new LocalDungeonRoom(3, 1, 100008810u, [new LocalDungeonMonster(109015745u, 110, 3, BlocksRoom: true)]);
        var wcvDef = new LocalDungeonDefinition(100003312u, 1, 0, 3, 1, wcvBossRoom) { Difficulty = 0, Rooms = [wcvBossRoom] };
        await session.SubmitAsync(new SeedStateCommand(new LocalDungeonState(session.Id, 1, 1001, LocalDungeonPhase.Ready, 356, [100003312u])
        { Definition = wcvDef, Room = wcvBossRoom, DungeonCleared = true }));
        outbound.Clear();
        deliveredMailKeys.Clear();
        await h.SendAsync(46, []);
        // DNF.exe 0x5984471 + 0x18493d0 + 0xe021d0 铁证：通关瞬间推 N2422(state=5, subState=1)
        // 既完全绕过 state=3 的 0x4602f40 退图锁，又让 SemiRaidManager::0x18493d0() 返回 false 立即亮起 UI 0xa0 F12 返回城镇！
        var wcvClearNotice = outbound.LastOrDefault(p => p.Class == 0 && p.Opcode == 2422)
            ?? throw new InvalidOperationException("WCV clear must immediately push N2422(state=5, subState=1)");
        Check.Equal(5, BinaryPrimitives.ReadInt32LittleEndian(wcvClearNotice.Body.AsSpan(0, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(wcvClearNotice.Body.AsSpan(4, 4)));
        Check.True(!deliveredMailKeys.Any(k => k.StartsWith("client110:wcv:", StringComparison.Ordinal)),
            "WCV clear rewards now belong to clear cards and must not double-grant background mail");
        outbound.Clear();
        await h.SendAsync(42, []);
        Check.True(!outbound.Any(p => p.Class == 0 && p.Opcode == 2422),
            "WCV exit after already-emitted N2422(state=5) must be idempotent");

        // 3d. 索利达里斯：第 2 次使用共享白海配额 (1/2 -> 0/2)，且 N2424 包含 11 节点、C2132 上限 3 级、通关瞬间推 state=5, subState=1
        outbound.Clear();
        await h.SendAsync(2131, []);
        var solStartN2424 = outbound.Last(p => p.Class == 0 && p.Opcode == 2424);
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(solStartN2424.Body.AsSpan(32, 4))); // node[0].NodeType == 1 (Start)
        for (int i = 0; i < 5; i++)
            await h.SendAsync(2132, [0]);
        var solAfterBuff = outbound.Last(p => p.Class == 0 && p.Opcode == 2424);
        Check.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(solAfterBuff.Body.AsSpan(483 - 44, 4))); // buff[0] capped at 3

        var solBossRoom = new LocalDungeonRoom(0, 3, 100008850u, [new LocalDungeonMonster(109015800u, 110, 3, BlocksRoom: true)]);
        var solDef = new LocalDungeonDefinition(100003318u, 1, 0, 0, 3, solBossRoom) { Difficulty = 0, Rooms = [solBossRoom] };
        await session.SubmitAsync(new SeedStateCommand(new LocalDungeonState(session.Id, 1, 1001, LocalDungeonPhase.Ready, 357, [100003318u])
        { Definition = solDef, Room = solBossRoom, DungeonCleared = true }));
        outbound.Clear();
        deliveredMailKeys.Clear();
        await h.SendAsync(46, []);
        var solClearNotice = outbound.LastOrDefault(p => p.Class == 0 && p.Opcode == 2424)
            ?? throw new InvalidOperationException("Solidaris clear must immediately push N2424(state=5, subState=1)");
        Check.Equal(5, BinaryPrimitives.ReadInt32LittleEndian(solClearNotice.Body.AsSpan(0, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(solClearNotice.Body.AsSpan(4, 4)));
        Check.True(!deliveredMailKeys.Any(k => k.StartsWith("client110:solidaris:", StringComparison.Ordinal)),
            "Solidaris clear rewards now belong to clear cards and must not double-grant background mail");
        outbound.Clear();
        await h.SendAsync(42, []);
        Check.True(!outbound.Any(p => p.Class == 0 && p.Opcode == 2424),
            "Solidaris exit after already-emitted N2424(state=5) must be idempotent");

        // 3d-2. 毁坏的寂静城：通关瞬间推 N2192(state=5, subState=1)，退图幂等不重复发
        outbound.Clear();
        await h.SendAsync(2007, []);
        var dcodClearRoom = new LocalDungeonRoom(0, 5, 100008610u, [new LocalDungeonMonster(109015500u, 110, 3, BlocksRoom: true)]);
        var dcodClearDef = new LocalDungeonDefinition(100002627u, 1, 0, 0, 5, dcodClearRoom) { Difficulty = 0, Rooms = [dcodClearRoom] };
        await session.SubmitAsync(new SeedStateCommand(new LocalDungeonState(session.Id, 1, 1001, LocalDungeonPhase.Ready, 328, [100002627u])
        { Definition = dcodClearDef, Room = dcodClearRoom, DungeonCleared = true }));
        outbound.Clear();
        await h.SendAsync(46, []);
        var dcodClearNotice = outbound.LastOrDefault(p => p.Class == 0 && p.Opcode == 2192)
            ?? throw new InvalidOperationException("DCOD clear must immediately push N2192(state=5, subState=1)");
        Check.Equal(5, BinaryPrimitives.ReadInt32LittleEndian(dcodClearNotice.Body.AsSpan(0, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(dcodClearNotice.Body.AsSpan(4, 4)));
        outbound.Clear();
        await h.SendAsync(42, []);
        Check.True(!outbound.Any(p => p.Class == 0 && p.Opcode == 2192),
            "DCOD exit after already-emitted N2192(state=5) must be idempotent");

        // 3e. 共享每周 2 次配额用尽 -> 第 3 次进白云溪谷必须返回 23B 拒绝 ACK (err=0x155)；跨周四 06:00 后自动恢复！
        outbound.Clear();
        await h.SendAsync(2129, []);
        var quotaFailAck = outbound.Single(p => p.Class == 1 && p.Opcode == 2129);
        Check.Equal((byte)0, quotaFailAck.Body[0]);
        Check.Equal(23, quotaFailAck.Body.Length);
        Check.Equal((ushort)0x155, BinaryPrimitives.ReadUInt16LittleEndian(quotaFailAck.Body.AsSpan(1, 2)));
        currentTime = currentTime.AddDays(7);
        outbound.Clear();
        await h.SendAsync(2129, []);
        Check.True(outbound.Any(p => p.Class == 1 && p.Opcode == 2129 && p.Body[0] == 1),
            "Next Thursday weekly window must reset shared WCV/Solidaris quota");
        await h.SendAsync(1735, []);

        // 3f. 未知之森 (Ch87 / Town 183 / 100003392 & 100003393) 全流程闭环
        await session.SubmitAsync(new SeedStateCommand(
            new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(183, 2, 800, 220, 0))
            { SpecialChannelId = 87 }));
        outbound.Clear();
        await h.SendAsync(2127, []);
        Check.True(outbound.Any(p => p.Class == 1 && p.Opcode == 2127 && p.Body.Length == 1 && p.Body[0] == 1),
            "C2127 UnknownForest start must return 1B ACK [1]");
        var ufStartInfo = outbound.Single(p => p.Class == 0 && p.Opcode == 2418);
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(ufStartInfo.Body.AsSpan(0, 4)));

        var ufBossRoom = new LocalDungeonRoom(0, 2, 100009416u, [new LocalDungeonMonster(109015995u, 140, 3, BlocksRoom: true)]);
        var ufDef = new LocalDungeonDefinition(100003392u, 100, 0, 0, 2, ufBossRoom) { Rooms = [ufBossRoom] };
        await session.SubmitAsync(new SeedStateCommand(new LocalDungeonState(session.Id, 1, 1001, LocalDungeonPhase.Ready, 358, [100003392u])
        { Definition = ufDef, Room = ufBossRoom, DungeonCleared = true }));
        outbound.Clear();
        deliveredMailKeys.Clear();
        await h.SendAsync(46, []);
        var ufRewardN2419 = outbound.Single(p => p.Class == 0 && p.Opcode == 2419);
        Check.Equal(1208, ufRewardN2419.Body.Length);
        Check.Equal(10348851, BinaryPrimitives.ReadInt32LittleEndian(ufRewardN2419.Body.AsSpan(15, 4)));
        var ufClearN2418 = outbound.Single(p => p.Class == 0 && p.Opcode == 2418);
        Check.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(ufClearN2418.Body.AsSpan(0, 4)));
        Check.True(deliveredMailKeys.Any(k => k.StartsWith("client110:unknownforest:", StringComparison.Ordinal)),
            "UnknownForest clear must commit 10348851 box reward");

        outbound.Clear();
        await h.SendAsync(42, []);
        var ufExitN2418 = outbound.Single(p => p.Class == 0 && p.Opcode == 2418);
        Check.Equal(5, BinaryPrimitives.ReadInt32LittleEndian(ufExitN2418.Body.AsSpan(0, 4)));
        Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(ufExitN2418.Body.AsSpan(4, 4)));

        // 3g. 机械七战神 1 阶段 (400001561) 跳过 1 阶段 C2062 -> 过场动画 C1645 -> 必须发 N1660(0B) 关电影窗 + 退图 + N2181(phase=1,state=2)
        await session.SubmitAsync(new SeedStateCommand(
            new LocalChannelState(LocalChannelKind.Town, Ready: true, Position: new LocalTownPoint(140, 2, 500, 200, 0))));
        outbound.Clear();
        await h.SendAsync(1986, []);
        var meisterP1Room = new LocalDungeonRoom(0, 0, 400004250u, []);
        var meisterP1Def = new LocalDungeonDefinition(Client110AdvancedDungeonModule.MeisterPhase1DungeonId, 110, 0, 0, 0, meisterP1Room)
        { Rooms = [meisterP1Room] };
        await session.SubmitAsync(new SeedStateCommand(new LocalDungeonState(session.Id, 1, 1001, LocalDungeonPhase.Ready, 323, [Client110AdvancedDungeonModule.MeisterPhase1DungeonId])
        { Definition = meisterP1Def, Room = meisterP1Room, DungeonCleared = false }));
        outbound.Clear();
        await h.SendAsync(2062, []);
        Check.Equal(2, outbound.Count(p => p.Class == 0 && p.Opcode == 2181));
        outbound.Clear();
        await h.SendAsync(1645, [1]);
        Check.True(outbound.Any(p => p.Class == 0 && p.Opcode == Client110LegionPreBakalPackets.PartyMovieSkipNoticeOpcode && p.Body.Length == 0),
            "Meister P1 C1645 must emit 0B N1660 to close client 0x642 movie overlay");
        var p2Notice = outbound.Last(p => p.Class == 0 && p.Opcode == 2181);
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(p2Notice.Body.AsSpan(0, 4)));
        Check.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(p2Notice.Body.AsSpan(4, 4)));

        // 3g-2. 机械七战神 1 阶段 (400001561) 正常击杀 Boss 通关 -> 抑制普通 N31 / 再挑战、瞬间广播 N2181(phase=0, state=3)
        // 并由过场结束 C1645(1) 关电影窗 N1660 + 退回城镇（含共享队伍已解散兜底）+ 推 N2181(phase=1, state=2)
        Check.True(Client110DungeonModule.SuppressDungeonClearNoticeN31(Client110AdvancedDungeonModule.MeisterPhase1DungeonId),
            "Meister P1 (400001561) must suppress ordinary N31 to avoid Delilah/ordinary result UI lock");
        Check.True(Client110AdvancedClearCards.SupportsReturnToTownOnlyRechallenge(Client110AdvancedDungeonModule.MeisterPhase1DungeonId),
            "Meister P1 (400001561) must disallow ordinary rechallenge");
        await h.SendAsync(1735, []);
        outbound.Clear();
        await h.SendAsync(1986, []);
        currentTime = currentTime.AddSeconds(45);
        await session.SubmitAsync(new SeedStateCommand(new LocalDungeonState(session.Id, 1, 1001, LocalDungeonPhase.Ready, 323, [Client110AdvancedDungeonModule.MeisterPhase1DungeonId])
        {
            Definition = meisterP1Def,
            Room = meisterP1Room,
            DungeonCleared = true,
            SharedPartyGeneration = Guid.NewGuid()
        }));
        outbound.Clear();
        await h.SendAsync(39, []);
        var p1ClearN2181 = outbound.Single(p => p.Class == 0 && p.Opcode == 2181);
        Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(p1ClearN2181.Body.AsSpan(0, 4)));
        Check.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(p1ClearN2181.Body.AsSpan(4, 4)));
        Check.Equal(1755u, BinaryPrimitives.ReadUInt32LittleEndian(p1ClearN2181.Body.AsSpan(12, 4)));
        Check.Equal(45u, BinaryPrimitives.ReadUInt32LittleEndian(p1ClearN2181.Body.AsSpan(16, 4)));
        outbound.Clear();
        await h.SendAsync(117, []);
        Check.Equal(0, outbound.Count(p => p.Class == 0 && p.Opcode == 2181));
        // C1645(1) 在共享句柄返回 null（队伍已解散）时自动兜底 ReturnMeisterPhase1MembersToTownAsync 并切换二阶段
        outbound.Clear();
        await h.SendAsync(1645, [1]);
        Check.True(outbound.Any(p => p.Class == 0 && p.Opcode == Client110LegionPreBakalPackets.PartyMovieSkipNoticeOpcode && p.Body.Length == 0),
            "Meister P1 clear C1645(1) must emit 0B N1660");
        var p1ClearToP2 = outbound.Last(p => p.Class == 0 && p.Opcode == 2181);
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(p1ClearToP2.Body.AsSpan(0, 4)));
        Check.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(p1ClearToP2.Body.AsSpan(4, 4)));

        // 3h. 其余高级本（白云溪谷 / 索利达里斯 / 暮色 / 机械七战神 2 阶段）过场跳过 C1645(1) 均统一回 N1660(0B)
        foreach (uint advDgnId in new[]
        {
            Client110AdvancedDungeonModule.MeisterPhase2DungeonId,
            Client110AdvancedDungeonModule.NoblesseSemiDungeonId,
            Client110AdvancedDungeonModule.WhiteCloudValleyDungeonId,
            Client110AdvancedDungeonModule.SolidarisDungeonId
        })
        {
            var advRoom = new LocalDungeonRoom(0, 0, 1u, []);
            var advDef = new LocalDungeonDefinition(advDgnId, 110, 0, 0, 0, advRoom) { Rooms = [advRoom] };
            await session.SubmitAsync(new SeedStateCommand(new LocalDungeonState(session.Id, 1, 1001, LocalDungeonPhase.Ready, 323, [advDgnId])
            { Definition = advDef, Room = advRoom, DungeonCleared = true }));
            outbound.Clear();
            await h.SendAsync(1645, [1]);
            Check.True(outbound.Any(p => p.Class == 0 && p.Opcode == Client110LegionPreBakalPackets.PartyMovieSkipNoticeOpcode && p.Body.Length == 0),
                $"Advanced dungeon {advDgnId} C1645(1) must emit 0B N1660");
        }
        await session.SubmitAsync(new SeedStateCommand(LocalDungeonState.Empty));
        await h.SendAsync(1735, []);

        // ---------------------------------------------------------------------
        // 4. 贵族机要原版：持久化重启恢复 + 副角色装备 C2006 + 副角色邮件 C2004 + C2002 清空
        // ---------------------------------------------------------------------
        var nobStore = new InMemoryClient110AdvancedDungeonStore();
        var nobMailKeys = new List<string>();
        var subChar = WithFame(MakeTestCharacter(110, 141, 1, charId: 1002, name: "SubChar"), 30000);
        var mainChar = WithFame(MakeTestCharacter(110, 141, 1, charId: 1001, name: "MainChar"), 35000);
        await using var nobSession = new GameSession(64, new Audit20261205Executor(nobMailKeys));
        var nobAcc = new LocalAccountSnapshot("cloud:9001002", nobSession.Id, 1, LocalEntryPhase.TownReady, [mainChar, subChar], mainChar);
        var equipTpl = MakeEquipTpl(100051162u);
        var subAssets = new LocalAssetsSnapshot(Guid.NewGuid(), 1, 1002, 1, [])
        {
            Items = [MakeItemAsset(equipTpl, 1, location: 3, slot: 12)]
        };
        nobStore.SeedCharacterAssets(nobAcc.Account, 1002, subAssets);

        await nobSession.SubmitAsync(new SeedStateCommand(
            nobAcc,
            new LocalAssetsSnapshot(nobSession.Id, 1, 1001, 1, []),
            new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(141, 2, 25, 218, 0))
            { SpecialChannelId = 80 }));
        var nobTemplates = new FakeNoblesseItemTemplates();

        var nobOut = new List<WirePacket>();
        var nobCtx = new RouteContext(nobSession, (raw, _) =>
        {
            nobOut.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        Dictionary<RouteKey, IFrameHandler> BuildNobRoutes() => Client110NoblesseCodeModule.Routes(
            new ushort[] { 4, 35, 36, 42, 72, 120, 143 }
                .Select(op => new KeyValuePair<RouteKey, IFrameHandler>(new(TransportKind.Game, PacketDirection.ClientToServer, 1, op), innerHandler)),
            clock: () => now,
            itemTemplates: nobTemplates,
            equipmentPool: new Client110LegionEquipmentRewardPool([100051162u], [100051162u], [], [], [], []),
            advancedStore: nobStore)
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);

        var nh1 = new Harness(nobSession, nobCtx, BuildNobRoutes(), nobOut);
        // 编队包含主号 1001 + 副号 1002 -> 开局 -> 模拟重启（新建 Routes 实例）-> C1997 断线重连必须成功恢复棋盘！
        var setTeam = new PacketWriter(65).Raw(Garbage13(1)).I32(0)
            .U8(1).U8(0).U8(0).U8(0).U32(0).I32(1001)
            .U8(1).U8(0).U8(0).U8(0).U32(0).I32(1002)
            .U8(0).U8(0).U8(0).U8(0).U32(0).I32(-1)
            .U8(0).U8(0).U8(0).U8(0).U32(0).I32(-1)
            .Bytes();
        await nh1.SendAsync(1992, setTeam);
        await nh1.SendAsync(1996, []);

        // 重启后新实例 Hydrate + C1997
        var nh2 = new Harness(nobSession, nobCtx, BuildNobRoutes(), nobOut);
        nobOut.Clear();
        await nh2.SendAsync(1997, []);
        Check.True(nobOut.Any(p => p.Class == 1 && p.Opcode == 1997 && p.Body[0] == 1),
            "Noblesse persisted board must survive server restart and rejoin cleanly");

        // 通关最终 Boss -> C2006 必须包含副号 1002 的真实装备 -> C2004 将第 2 件战利品分给副号 1002 -> 验证副号真实收到邮件！
        await nobSession.SubmitAsync(new SeedStateCommand(new LocalDungeonState(nobSession.Id, 1, 1001, LocalDungeonPhase.Ready, 325, [400001978u])
        {
            Definition = new LocalDungeonDefinition(400001978u, 1, 0, 0, 0, new LocalDungeonRoom(0, 0, 1, [])),
            DungeonCleared = true
        }));
        await nh2.SendAsync(42, []);
        nobOut.Clear();
        await nh2.SendAsync(2006, []);
        var n2191 = nobOut.Single(p => p.Class == 0 && p.Opcode == 2191);
        Check.True(n2191.Body.Length > 200, "C2006 N2191 must include sub-character 1002 equipped item 188B row");

        var divideBody = new PacketWriter(13 + 48).Raw(Garbage13(2))
            .I32(0).I32(-1).I32(-1) // 主号 1001 领 loot[0]
            .I32(1).I32(-1).I32(-1) // 副号 1002 领 loot[1]
            .I32(-1).I32(-1).I32(-1)
            .I32(-1).I32(-1).I32(-1)
            .Bytes();
        nobOut.Clear();
        await nh2.SendAsync(2004, divideBody);
        Check.True(nobOut.Any(p => p.Class == 1 && p.Opcode == 2004 && p.Body[0] == 1), "C2004 divide must succeed");
        var subMails = nobStore.ReadDeliveredMails(nobAcc.Account, 1002);
        Check.True(subMails.Count >= 1 && subMails[0].Draft.Attachments.Any(a => a.Template.Kind == LocalItemKind.Equipment),
            "C2004 must deliver sub-character's assigned loot to sub-character 1002 mailbox");

        // C2002 彻底清空编队并立即重推 N2184
        nobOut.Clear();
        await nh2.SendAsync(2002, []);
        Check.True(nobOut.Any(p => p.Class == 1 && p.Opcode == 2002 && p.Body[0] == 1), "C2002 clear must succeed");
        Check.True(nobOut.Any(p => p.Class == 0 && p.Opcode == 2184), "C2002 clear must re-push N2184");

        // ---------------------------------------------------------------------
        // 5. 真实 110CN PVF 实证校验：未知之森 Gate 358 + 全部高级本强名望线
        // ---------------------------------------------------------------------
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
            var ch = MakeTestCharacter(110, 183, 2);

            var ufNormal = catalog.GetForCharacter(358, 100003392u, ch, 0, [], 0)
                ?? throw new InvalidOperationException("Real PVF failed to load UnknownForest (100003392)");
            var ufEvil = catalog.GetForCharacter(358, 100003393u, ch, 0, [], 0)
                ?? throw new InvalidOperationException("Real PVF failed to load EvilAuraForest (100003393)");
            Check.Equal((uint?)4176u, ufNormal.Client110FameByDifficulty[0]);
            Check.Equal((uint?)45142u, ufEvil.Client110FameByDifficulty[0]);
            Check.Equal((byte)6, ufNormal.MaximumPartyMembers);

            var dcodDef = catalog.GetForCharacter(328, 100002627u, ch, 0, [], 0)!;
            var meisterP1PvfDef = catalog.GetForCharacter(323, 400001561u, ch, 0, [], 0)!;
            var meisterP2PvfDef = catalog.GetForCharacter(323, 400001392u, ch, 0, [], 0)!;
            var twilightPvfDef = catalog.GetForCharacter(346, 100003315u, ch, 0, [], 0)!;
            var wcvPvfDef = catalog.GetForCharacter(356, 100003312u, ch, 0, [], 0)!;
            var solPvfDef = catalog.GetForCharacter(357, 100003318u, ch, 0, [], 0)!;
            var nobPvfDef = catalog.GetForCharacter(325, 400001978u, ch, 0, [], 0)!;
            Check.Equal((uint?)17612u, dcodDef.Client110FameByDifficulty[0]);
            Check.Equal((uint?)26933u, meisterP1PvfDef.Client110FameByDifficulty[0]);
            Check.Equal((uint?)36132u, wcvPvfDef.Client110FameByDifficulty[0]);
            Check.Equal((uint?)36132u, solPvfDef.Client110FameByDifficulty[0]);
            Check.Equal((uint?)16880u, nobPvfDef.Client110FameByDifficulty[0]);
            // 通病 2：五大周常高级本最终图恢复真实 4 选 1 翻牌 (DisableClearReward=false)，机械七战神 1 阶段过场保持 true
            Check.True(meisterP1PvfDef.DisableClearReward, "Meister P1 movie stage must keep DisableClearReward=true");
            Check.True(!meisterP2PvfDef.DisableClearReward, "Meister P2 must enable clear reward cards");
            Check.True(!dcodDef.DisableClearReward, "DCOD must enable clear reward cards");
            Check.True(!twilightPvfDef.DisableClearReward, "Noblesse Twilight must enable clear reward cards");
            Check.True(!wcvPvfDef.DisableClearReward, "WhiteCloudValley must enable clear reward cards");
            Check.True(!solPvfDef.DisableClearReward, "Solidaris must enable clear reward cards");
        }

        // ---------------------------------------------------------------------
        // 6. 高级本三大通病修复回归：自动进图倒计时 / Boss专属掉落 / 真实翻牌 / N261返回城镇按钮
        // ---------------------------------------------------------------------
        await VerifyAdvancedDungeonAutoEntryCardsDropsAndReturnButtonAsync(currentTime);
    }

    private static async Task VerifyAdvancedDungeonAutoEntryCardsDropsAndReturnButtonAsync(DateTimeOffset now)
    {
        static LocalItemTemplate MakeStackTpl(uint id)
            => new(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 10000, 0, 1, ushort.MaxValue, SampleHash);
        static LocalItemTemplate MakeEquipTpl(uint id)
            => new(id, LocalItemKind.Equipment, 9, 64, 12, 1, 35, 105, ushort.MaxValue, SampleHash) { WornSlotIsNative = true };

        var hero = WithFame(MakeTestCharacter(110, 140, 2, charId: 2001, name: "AdvTester"), 60000);
        var assets = new LocalAssetsSnapshot(Guid.NewGuid(), 1, 2001, 1, []);
        var emptyRoom = new LocalDungeonRoom(0, 0, 1u, []);

        // 6a. 通病 3：全部 110CN 周常/半团本高级本结算必须返回 EntryCostUnavailable (N261([5]) 点亮「返回城镇」按钮)
        foreach (uint advId in new[]
        {
            Client110AdvancedClearCards.MeisterPhase2DungeonId,
            Client110AdvancedClearCards.DcodDungeonId,
            Client110AdvancedClearCards.NoblesseSemiDungeonId,
            Client110AdvancedClearCards.WhiteCloudValleyDungeonId,
            Client110AdvancedClearCards.SolidarisDungeonId,
            Client110AdvancedClearCards.UnknownForestNormalDungeonId,
            Client110AdvancedClearCards.UnknownForestEvilDungeonId,
            100003325u, // 盖波加 F4
            400001978u, // 贵族机要原版最终 Boss
            100003221u  // 风暴逆鳞（每周）
        })
        {
            var def = new LocalDungeonDefinition(advId, 110, 0, 0, 0, emptyRoom) { Rooms = [emptyRoom] };
            var status = LocalDungeonSettlementRules.Rechallenge(hero, assets, def, now);
            var expected = Client110AdvancedClearCards.UsesPvfEplpButtonMap(advId)
                ? LocalDungeonRechallengeStatus.Allowed
                : LocalDungeonRechallengeStatus.EntryCostUnavailable;
            Check.Equal((LocalDungeonRechallengeStatus?)expected, status);
        }

        // 6b. 通病 2a（选项 A）：五大周常高级本普通小怪/绿名零掉落（含世界材料与 105 史诗双通道拦截），仅 Boss 与暮色中路 4 领主掉落
        var fixedEpic = MakeEquipTpl(100051162u);
        var customEpic = MakeEquipTpl(100051163u);
        var epicCatalog = LocalClient110EpicDropCatalog.Parse([fixedEpic], [customEpic]);
        foreach (uint advId in new[]
        {
            Client110AdvancedClearCards.MeisterPhase1DungeonId,
            Client110AdvancedClearCards.MeisterPhase2DungeonId,
            Client110AdvancedClearCards.DcodDungeonId,
            Client110AdvancedClearCards.NoblesseSemiDungeonId,
            Client110AdvancedClearCards.WhiteCloudValleyDungeonId,
            Client110AdvancedClearCards.SolidarisDungeonId
        })
        {
            var trashMob = new LocalDungeonMonster(999001u, 110, 0, BlocksRoom: true);
            var normalElite = new LocalDungeonMonster(999002u, 110, 1, BlocksRoom: true);
            var namedElite = new LocalDungeonMonster(999004u, 110, 2, BlocksRoom: true);
            var finalBoss = new LocalDungeonMonster(999003u, 110, 3, BlocksRoom: true);
            var room = new LocalDungeonRoom(0, 0, 1u, [trashMob, normalElite, namedElite, finalBoss]);
            var def = new LocalDungeonDefinition(advId, 110, 0, 0, 0, room)
            {
                Rooms = [room],
                Difficulty = 2,
                DisableDrops = false,
                UsesOrdinaryMonsterDrops = true,
                ResourceHash = new string('A', 64)
            };
            var run = new LocalDungeonState(Guid.NewGuid(), 1, 2001, LocalDungeonPhase.Ready, 323, [advId])
            {
                RunId = Guid.NewGuid(),
                Seed = 123456u,
                Definition = def,
                Room = room
            };
            Check.True(!LocalAwakeningMaterialDropRules.Eligible(run, trashMob),
                $"World material drop must be disabled for trash mob in advanced dungeon {advId}");
            Check.True(!LocalAwakeningMaterialDropRules.Eligible(run, normalElite),
                $"World material drop must be disabled for elite mob in advanced dungeon {advId}");
            Check.True(!LocalAwakeningMaterialDropRules.Eligible(run, namedElite),
                $"World material drop must be disabled for named mob in advanced dungeon {advId}");
            Check.True(LocalAwakeningMaterialDropRules.Eligible(run, finalBoss),
                $"World material drop must remain eligible for boss in advanced dungeon {advId}");
            Check.Equal(0, epicCatalog.Roll(run, 100, trashMob, isNamed: false).Length);
            Check.Equal(0, epicCatalog.Roll(run, 101, normalElite, isNamed: true).Length);
            if (advId != Client110AdvancedClearCards.MeisterPhase1DungeonId)
            {
                Check.True(epicCatalog.Roll(run, 102, finalBoss, isNamed: false).Length >= 1,
                    $"Boss in advanced dungeon {advId} must still drop 105 epic");
            }
        }

        // 6c. 通病 2b：五大周常高级本专属真实 4 选 1 翻牌规划器（含专属材料 + 保底 105 史诗，通过 ValidateFreePlan）
        var cardTemplateMap = new Dictionary<uint, LocalItemTemplate>
        {
            [10327283u] = MakeStackTpl(10327283u), // 金绿柱石
            [10327281u] = MakeStackTpl(10327281u), // 炉岩核
            [10345004u] = MakeStackTpl(10345004u), // 雾核
            [10327297u] = MakeStackTpl(10327297u), // 黑暗之眼储能器
            [10333151u] = MakeStackTpl(10333151u), // 高能黑暗之眼储能器
            [10344910u] = MakeStackTpl(10344910u), // 稀薄迷雾
            [10344912u] = MakeStackTpl(10344912u), // 迷雾兑换材料
            [100051162u] = fixedEpic,
            [100051163u] = customEpic
        };
        foreach (uint exclId in Client110NoblesseCodeModule.NoblesseExclusiveEpicIds)
            cardTemplateMap.TryAdd(exclId, fixedEpic with { TemplateId = exclId });
        var cardTemplates = new DictItemTemplates(cardTemplateMap);
        var pool = new Client110LegionEquipmentRewardPool([100051162u], [100051163u], [], [], [], []);
        var planner = new Client110AdvancedClearCardPlanner(
            cardTemplates, pool,
            clock: () => now,
            contextResolver: (_, _) => new Client110AdvancedClearCardContext(UsedEnhancedTicket: true, MeisterClearedBossCount: 4, WcvMissionCompleted: true));

        foreach (uint advId in new[]
        {
            Client110AdvancedClearCards.MeisterPhase2DungeonId,
            Client110AdvancedClearCards.DcodDungeonId,
            Client110AdvancedClearCards.NoblesseSemiDungeonId,
            Client110AdvancedClearCards.WhiteCloudValleyDungeonId,
            Client110AdvancedClearCards.SolidarisDungeonId
        })
        {
            var def = new LocalDungeonDefinition(advId, 110, 0, 0, 0, emptyRoom)
            {
                Rooms = [emptyRoom],
                Difficulty = 2,
                DisableClearReward = false,
                ResourceHash = new string('B', 64)
            };
            var run = new LocalDungeonState(Guid.NewGuid(), 1, 2001, LocalDungeonPhase.Ready, 323, [advId])
            {
                RunId = Guid.NewGuid(),
                Seed = 777u,
                Definition = def,
                Room = emptyRoom,
                DungeonCleared = true
            };
            var plan = planner.Plan(run, hero);
            Check.True(plan is not null, $"Clear card plan for {advId} must not be null");
            Check.Equal(LocalDungeonSettlementRules.ZeroGoldFreePolicy, plan!.Policy);
            Check.Equal(0u, plan.Gold);
            Check.True(plan.Items.Any(i => i.Template.Kind == LocalItemKind.Stackable), $"Clear card for {advId} must include materials");
            Check.True(plan.Items.Any(i => i.Template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment), $"Clear card for {advId} must include guaranteed 105 epic");
            LocalDungeonSettlementRules.ValidateFreePlan(plan);
        }

        // 6d. 通病 1：点【开始任务】3秒倒计时 (state=1, remainSec>0) 后自动切 state=2 并带建队难度自动拉入副本；中途 C1735 放弃取消倒计时
        var enteredRecords = new List<(uint DungeonId, byte Difficulty)>();
        var autoExecutor = new AutoEntryTestExecutor(enteredRecords);
        await using var autoSession = new GameSession(64, autoExecutor);
        var partyIdentity = await SeedPartyMemberAsync(autoSession, 2001, 140, 2);
        var seededAcc = autoSession.Snapshot.Get<LocalAccountSnapshot>()!;
        var famedHero = WithFame(seededAcc.Selected!, 60000);
        await autoSession.SubmitAsync(new SeedStateCommand(
            seededAcc with { Characters = [famedHero], Selected = famedHero },
            new LocalAssetsSnapshot(autoSession.Id, 1, 2001, 1, [])));

        await using var parties = new LocalPartyWorld();
        var createPrefs = LocalPartyPreferences.Default with { Difficulty = 2, SemiRaidType = 9, AllowClient110OrdinarySemiRaid = true };
        Check.True((await parties.SetAsync(partyIdentity, createPrefs)).Accepted, "Party create with difficulty 2 must succeed");

        var autoOut = new List<WirePacket>();
        var autoCtx = new RouteContext(autoSession, (raw, _) =>
        {
            lock (autoOut)
                autoOut.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true,
            ChannelId = 1,
            TrySendBatch = (frames, _) =>
            {
                lock (autoOut)
                {
                    foreach (var f in frames)
                        autoOut.Add(PacketCodec.Decode(f, TransportKind.Game, PacketDirection.ServerToClient));
                }
                return true;
            }
        };

        var innerHandler = new DelegateHandler((_, _) => ValueTask.FromResult(new RouteResult("InnerOk", "ok")));
        var autoRoutes = Client110AdvancedDungeonModule.Routes(
            new ushort[] { 15, 16, 35, 36, 42, 46, 72, 1735 }
                .Select(op => new KeyValuePair<RouteKey, IFrameHandler>(new(TransportKind.Game, PacketDirection.ClientToServer, 1, op), innerHandler)),
            clock: () => now,
            parties: parties,
            startCountdownMs: 60)
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
        var autoHarness = new Harness(autoSession, autoCtx, autoRoutes, autoOut);

        // 机械七战神 C1986 -> 立即收到 ACK1986 + N2181(state=1, remainSec=1)，60ms 后自动拉入 400001561 且继承 Difficulty=2
        await autoHarness.SendAsync(1986, []);
        WirePacket firstN2181;
        lock (autoOut)
            firstN2181 = autoOut.Single(p => p.Class == 0 && p.Opcode == 2181);
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(firstN2181.Body.AsSpan(4, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(firstN2181.Body.AsSpan(12, 4))); // 倒计时秒数

        for (int wait = 0; wait < 40 && enteredRecords.Count == 0; wait++)
            await Task.Delay(25);
        Check.Equal(1, enteredRecords.Count);
        Check.Equal(Client110AdvancedClearCards.MeisterPhase1DungeonId, enteredRecords[0].DungeonId);
        Check.Equal((byte)2, enteredRecords[0].Difficulty);
        // 建队托管进图首房 N29 尾字节必须为 0xFF，与 LocalPartyDungeonHost / 军团本首房一致
        WirePacket? autoN29 = null;
        for (int wait = 0; wait < 40 && autoN29 is null; wait++)
        {
            lock (autoOut)
                autoN29 = autoOut.LastOrDefault(p => p.Class == 0 && p.Opcode == 29);
            if (autoN29 is null)
                await Task.Delay(25);
        }
        Check.True(autoN29 is not null, "Advanced countdown auto-entry must publish first-room N29");
        Check.Equal((byte)0xFF, autoN29!.Body[^1]);

        // 倒计时期间 C1735 放弃 -> 必须取消倒计时且绝不自动进图
        await autoSession.SubmitAsync(new SeedStateCommand(LocalDungeonState.Empty));
        enteredRecords.Clear();
        lock (autoOut) autoOut.Clear();
        await autoHarness.SendAsync(2007, []); // 寂静城开始
        await autoHarness.SendAsync(1735, []); // 立即放弃
        await Task.Delay(150);
        Check.Equal(0, enteredRecords.Count);
    }

    private sealed class AutoEntryTestExecutor(List<(uint DungeonId, byte Difficulty)> enteredRecords) : ICommandExecutor
    {
        private readonly SeedExecutor _inner = new();

        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is LocalDungeonSelectCommand sel)
            {
                var acc = context.Snapshot.Get<LocalAccountSnapshot>()!;
                var assets = context.Snapshot.Get<LocalAssetsSnapshot>()!;
                var selecting = new LocalDungeonState(acc.OwnerGuid, acc.Epoch, acc.Selected!.Id, LocalDungeonPhase.Selecting, 323, [sel.Target]);
                return ValueTask.FromResult(new CommandEffect("LocalDungeon",
                    new LocalDungeonOutcome(LocalDungeonStatus.SelectorOpened, acc, selecting, Apply: true) { Assets = assets }));
            }
            if (command is LocalDungeonEnterCommand enter)
            {
                enteredRecords.Add((enter.Dungeon, enter.Difficulty));
                var acc = context.Snapshot.Get<LocalAccountSnapshot>()!;
                var assets = context.Snapshot.Get<LocalAssetsSnapshot>()!;
                var room = new LocalDungeonRoom(0, 0, 1u, []);
                var def = new LocalDungeonDefinition(enter.Dungeon, 110, 0, 0, 0, room)
                {
                    Rooms = [room],
                    Difficulty = enter.Difficulty,
                    ResourceHash = new string('C', 64)
                };
                var run = new LocalDungeonState(acc.OwnerGuid, acc.Epoch, acc.Selected!.Id, LocalDungeonPhase.Loading, 323, [enter.Dungeon])
                {
                    RunId = Guid.NewGuid(),
                    Seed = 42u,
                    Definition = def,
                    Room = room
                };
                return ValueTask.FromResult(new CommandEffect("LocalDungeon",
                    new LocalDungeonOutcome(LocalDungeonStatus.EntryStarted, acc, run, Apply: true) { Assets = assets }));
            }
            if (command is LocalDungeonReturnCommand)
            {
                var acc = context.Snapshot.Get<LocalAccountSnapshot>()!;
                var assets = context.Snapshot.Get<LocalAssetsSnapshot>()!;
                return ValueTask.FromResult(new CommandEffect("LocalRevival",
                    new LocalRevivalOutcome(LocalRevivalStatus.Returned, acc, assets, LocalDungeonState.Empty, Apply: true)));
            }
            return _inner.ExecuteAsync(command, context, token);
        }
    }

    private sealed class DictItemTemplates(IReadOnlyDictionary<uint, LocalItemTemplate> map) : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id) => map.TryGetValue(id, out var tpl) ? tpl : null;
    }

    private sealed class Audit20261205Executor(List<string> deliveredMailKeys) : ICommandExecutor
    {
        private readonly SeedExecutor _inner = new();

        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is LocalSystemMailCommand mail)
            {
                deliveredMailKeys.Add(mail.DeliveryKey);
                var acc = context.Snapshot.Get<LocalAccountSnapshot>()!;
                var assets = context.Snapshot.Get<LocalAssetsSnapshot>()!;
                return ValueTask.FromResult(new CommandEffect(
                    "LocalCommerce",
                    new LocalCommerceOutcome(LocalCommerceStatus.MailDelivered, acc, assets, MailId: 1, Apply: true)));
            }
            if (command is LocalEndgameAdmissionCommand)
            {
                var acc = context.Snapshot.Get<LocalAccountSnapshot>()!;
                var assets = context.Snapshot.Get<LocalAssetsSnapshot>()!;
                return ValueTask.FromResult(new CommandEffect(
                    "LocalCommerce",
                    new LocalCommerceOutcome(LocalCommerceStatus.EndgameAdmitted, acc, assets, Apply: true)));
            }
            if (command is LocalDungeonSpecialRewardCountCommand)
            {
                var outcome = new LocalDungeonSpecialRewardCountOutcome(Day: 20261205, Used: 0, Limit: 0);
                return ValueTask.FromResult(new CommandEffect("LocalDungeonSpecialRewardCount", outcome));
            }
            return _inner.ExecuteAsync(command, context, token);
        }
    }
}
