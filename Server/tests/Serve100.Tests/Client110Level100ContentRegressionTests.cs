using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>
/// 110CN 客户端下全部 100 级内容（特殊频道/团本/洞察/未央准入豁免与 N342 正交性、黑鸦/流放 C72 撤退预查询、
/// 常规 100 级深渊/风暴/切斯特/根特/代号希望/冥灵之塔/卢克普通选图门、490026614 光环礼盒与 490034094/限时道具丢弃、
/// 百级毕业装备打造 C1734/C1847/C1854/C1855/C1856/C1902/C1931/C1946/C1947/C507(136) 协议桥接及 188B 包序）回归测试。
/// </summary>
internal static class Client110Level100ContentRegressionTests
{
    private static readonly string SampleHash = new('D', 64);

    private static (string PvfPath, string ProfilePath)? ResolveReal110Pvf()
    {
        string cloudPvf = Path.GetFullPath(Path.Combine(Program.Root, "..", "artifacts", "CloudRelease110", "latest", "CloudServer110", "game", "Data", "Pvf", "Script.pvf"));
        string cloudProfile = Path.GetFullPath(Path.Combine(Program.Root, "..", "artifacts", "CloudRelease110", "latest", "CloudServer110", "game", "Data", "Client110Profile.json"));
        if (File.Exists(cloudPvf) && File.Exists(cloudProfile))
            return (cloudPvf, cloudProfile);

        const string localPvf = @"C:\Games\110CN\110CN\Script.pvf";
        const string localProfile = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (File.Exists(localPvf) && File.Exists(localProfile))
            return (localPvf, localProfile);

        return null;
    }

    internal static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN level-100 special channels, raids, Oculus & Weiyang admit Lv110 without legacy quests while keeping N342 free of synthetic prereqs and 100-cap strict",
            SpecialChannelRaidOculusWeiyangRelaxedAdmissionAndN342Orthogonality);
        yield return ("110CN Black Purgatory (73) & Exile Mountains (72) accept 3B C72 [2,2,0] retreat preview with 3B ExitRejected110 while 100-cap stays 2B/1B",
            BlackPurgatoryAndExileRetreatPreviewC72UnderBridge);
        yield return ("110CN level-100 endgame craft codec padding, opcode shifts (C1931/C1946/C1947), 37B ACK1734, C507(136) 10B reject & 188B frame order",
            Level100EquipmentCraftCodecPaddingShiftAnd188ByteOrder);
        yield return ("Real 110CN Script.pvf: Gates 350/162/184/183/77/100/42(Luke normal), Storm/Abaddon/PartyWisdom, 490026614 aura box & 490034094/timed discard",
            RealClient110PvfLevel100DungeonsLukeNormalGiftBoxAndDiscard);
    }

    // -------------------------------------------------------------------------
    // Case 1: 特殊频道 / 团本 / 洞察 / 未央准入豁免与 N342 正交性
    // -------------------------------------------------------------------------

    private static Task SpecialChannelRaidOculusWeiyangRelaxedAdmissionAndN342Orthogonality()
    {
        var lv110NoQuests = CreateCharacter(level: 110);

        // 1) 所有 100 级/经典特殊频道在 relaxedClient110=true 下免前置任务放行，在 false (100-cap) 下严格拒绝
        ushort[] legacySpecialChannels = [32, 45, 50, 54, 66, 67, 69, 71, 72, 73, 74, 75, 76];
        foreach (ushort chId in legacySpecialChannels)
        {
            var def = LocalSpecialChannelRules.Find(chId)!;
            Check.True(LocalSpecialChannelRules.Eligible(def, lv110NoQuests, relaxedClient110: true),
                $"110CN relaxed admission must admit Lv110 to special channel {chId}");
            if (def.RequiredQuest != 0)
            {
                Check.True(!LocalSpecialChannelRules.Eligible(def, lv110NoQuests, relaxedClient110: false),
                    $"100-cap strict admission must keep rejecting unqualified Lv110 on special channel {chId}");
            }
        }

        // 2) 团本大厅 (希洛克/奥兹玛) 与 洞察之眼大厅
        var ozmaDef = new LocalRaidLobbyDefinition(7, 76, 100, 12829, new(98, 1, 100, 100, 5), new(98, 2, 100, 100, 5),
            1, 2, 1, 12, false, false, SampleHash);
        Check.True(LocalRaidLobbyRules.Eligible(lv110NoQuests, ozmaDef, relaxedClient110: true));
        Check.True(!LocalRaidLobbyRules.Eligible(lv110NoQuests, ozmaDef, relaxedClient110: false));
        Check.True(LocalOculusLobbyRules.Eligible(lv110NoQuests, relaxedClient110: true));
        Check.True(!LocalOculusLobbyRules.Eligible(lv110NoQuests, relaxedClient110: false));

        // 3) 正交铁律：N342 完成任务列表绝不向未清任务角色伪造任何真实存在于任务目录中的特殊频道前置任务 ID，保证任务手册 C31 可接取
        ushort[] protectedIds = [8718, 8721, 12167, 12312, 12361, 12380, 12392, 12422, 12829];
        var realQuests = protectedIds
            .Select(id => new LocalQuestDefinition(id, LocalQuestKind.Seeking, -1, [], SampleHash, 100, 255, -1, -1, 0, "episode", 0, [], [], [], [], [], [], [], [], null))
            .ToImmutableArray();
        var questCatalog = new StubQuestCatalog(realQuests);
        var clearedInN342 = Client110QuestsCommerceModule.BuildClearedQuestIds(
            lv110NoQuests,
            unlockSpecialChannelQuests: true,
            quests: questCatalog);
        foreach (ushort pid in protectedIds)
        {
            Check.True(!clearedInN342.Contains((uint)pid),
                $"N342 must NOT synthesize real PVF quest {pid} so manual C31 quest accept remains unblocked");
        }

        return Task.CompletedTask;
    }

    // -------------------------------------------------------------------------
    // Case 2: 黑鸦之境 (73) / 流放者山脉 (72) 3B C72 [2,2,0] 撤退预查询与 3B 拒绝编码
    // -------------------------------------------------------------------------

    private static async Task BlackPurgatoryAndExileRetreatPreviewC72UnderBridge()
    {
        var clock = new LocalPartyDungeonCoordinatorTests.ManualClock();
        await using var f = await ExileCoordinatorTests.Fixture.Create(0, 1, combat: true, timeProvider: clock);
        var player = f.Players[0];
        await BlackExileHostTests.WirePlayer(player, f.Memory);

        var blackCatalog = new BlackExileHostTests.EmptyBlackCatalog();
        var black = new LocalBlackPurgatoryCoordinator(f.World, f.Memory, f.Memory, new EmptyBlackStore(), blackCatalog);
        var module = new LocalBlackExileModule(f.World, f.Coordinator, black, f.Catalog, blackCatalog,
            new BlackExileHostTests.Quests(), f.Memory, clock);

        // 1) 110CN Bridge = true: 未开局时收到 3B C72 [2, 2, 0] 由 ReadExit110 正常解析，回复 3B ExitRejected110 绝不抛异常断线
        var sent110 = new List<WirePacket>();
        var ctx110 = new RouteContext(player.Session, (raw, _) =>
        {
            sent110.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = 72,
            Client110Bridge = true,
            NativeChannelInformation = true,
            NativePartyNotices = true
        };
        var c72Preview110 = PacketCodec.Decode(
            PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 72, 9, [2, 2, 0]),
            TransportKind.Game, PacketDirection.ClientToServer);
        var res110 = await module.HandleAsync(c72Preview110, ctx110, CancellationToken.None);
        Check.True(res110 is not null);
        var ack110 = sent110.Single(p => p.Class == 1 && p.Opcode == 72);
        Check.Bytes(Client110DungeonPackets.ExitRejected110(2), ack110.Body);
        Check.Equal(4, ack110.Body.Length);

        // 2) 100-cap Bridge = false: 3B C72 严格抛 ProtocolException，2B C72 [1, 0] 未开局回复 1B ExitRejected
        var sent100 = new List<WirePacket>();
        var ctx100 = new RouteContext(player.Session, (raw, _) =>
        {
            sent100.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = 72,
            Client110Bridge = false,
            NativeChannelInformation = true,
            NativePartyNotices = true
        };
        await Check.ThrowsAsync<ProtocolException>(async () =>
            await module.HandleAsync(c72Preview110, ctx100, CancellationToken.None));

        var c72Legacy = PacketCodec.Decode(
            PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 72, 10, [1, 0]),
            TransportKind.Game, PacketDirection.ClientToServer);
        await module.HandleAsync(c72Legacy, ctx100, CancellationToken.None);
        Check.Bytes(LocalDungeonSettlementPackets.ExitRejected(0), sent100.Single(p => p.Class == 1 && p.Opcode == 72).Body);
    }

    // -------------------------------------------------------------------------
    // Case 3: 百级毕业装备打造 C2S 零填充裁剪、Opcode 顺移与 188B 容器同步包序铁律
    // -------------------------------------------------------------------------

    private static async Task Level100EquipmentCraftCodecPaddingShiftAnd188ByteOrder()
    {
        // 1) Client110PacketCodec 块加密零填充裁剪验证
        byte[] material = Enumerable.Range(0, LocalChannelInformationPackets.CodecMaterialLength)
            .Select(i => (byte)((i * 17 + 11) & 0xFF))
            .ToArray();
        using var crypto = new Client110PacketCrypto(material);

        void VerifyTrim(ushort opcode, byte[] logical, ushort seq)
        {
            byte[] wire = Client110PacketCodec.EncodeGameC2S(1, opcode, seq, logical, crypto);
            var decoded = Client110PacketCodec.DecodeGameC2S(wire, crypto);
            Check.Equal(opcode, decoded.Opcode);
            Check.Bytes(logical, decoded.Body);
        }

        byte[] c1734 = new PacketWriter(9).U8(0).U16(9).U32(100100u).U16(121).Bytes();
        byte[] c1847 = new byte[23];
        BinaryPrimitives.WriteUInt16LittleEndian(c1847.AsSpan(13), 9);
        BinaryPrimitives.WriteUInt16LittleEndian(c1847.AsSpan(15), 10);
        BinaryPrimitives.WriteUInt16LittleEndian(c1847.AsSpan(17), 11);
        BinaryPrimitives.WriteUInt16LittleEndian(c1847.AsSpan(19), 65);
        BinaryPrimitives.WriteUInt16LittleEndian(c1847.AsSpan(21), 2);

        byte[] c1902 = new byte[25];
        BinaryPrimitives.WriteUInt16LittleEndian(c1902.AsSpan(13), 9);
        BinaryPrimitives.WriteUInt16LittleEndian(c1902.AsSpan(15), 10);
        BinaryPrimitives.WriteUInt16LittleEndian(c1902.AsSpan(17), 11);
        BinaryPrimitives.WriteUInt16LittleEndian(c1902.AsSpan(23), 66);

        byte[] c1854 = new PacketWriter(11).U8(3).U16(12).U32(100100u).I32(0).Bytes();
        byte[] c1855 = new PacketWriter(6).U16(12).U32(100100u).Bytes();
        byte[] c1856 = new PacketWriter(16).U8(0).U16(9).U32(100100u).U8(1).U16(121).U32(490001u).U16(0).Bytes();
        byte[] c1931 = new PacketWriter(9).U8(0).U16(9).U32(100200u).U16(122).Bytes();
        byte[] c1946 = new PacketWriter(6).U8(3).U16(12).U16(123).U8(2).Bytes();
        byte[] c1947 = new PacketWriter(6).U8(0).U16(9).U8(3).U16(12).Bytes();

        VerifyTrim(1734, c1734, 1);
        VerifyTrim(1847, c1847, 2);
        VerifyTrim(1854, c1854, 3);
        VerifyTrim(1855, c1855, 4);
        VerifyTrim(1856, c1856, 5);
        VerifyTrim(1902, c1902, 6);
        VerifyTrim(1931, c1931, 7);
        VerifyTrim(1946, c1946, 8);
        VerifyTrim(1947, c1947, 9);

        // 2) Host Handler 路由与 188B 容器同步包序验证
        var weaponTpl = new LocalItemTemplate(100100u, LocalItemKind.Weapon, 9, 64, 12, 1, 50, 100, ushort.MaxValue, SampleHash);
        var armorTpl = new LocalItemTemplate(100200u, LocalItemKind.Equipment, 9, 64, 14, 1, 50, 100, ushort.MaxValue, SampleHash) { WornSlotIsNative = true };
        var designTpl = new LocalItemTemplate(4900999u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 10, 0, 1, ushort.MaxValue, SampleHash);
        var matTpl = new LocalItemTemplate(4900111u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, SampleHash);

        var wornWeapon = MakeItem(weaponTpl, 3, 12);
        var bagEquip = MakeItem(armorTpl, 0, 9);
        var designItem = MakeItem(designTpl, 0, 65);
        var matItem = MakeItem(matTpl, 0, 121, count: 10);

        var hero = CreateCharacter(level: 110) with { Worn = [wornWeapon] };
        var account = new LocalAccountSnapshot("cloud:craft100", Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [hero], hero);
        var beforeAssets = LocalItemRules.WithItems(
            new LocalAssetsSnapshot(account.OwnerGuid, 1, hero.Id, hero.Revision, []) { Gold = 10_000_000 },
            [wornWeapon, bagEquip, designItem, matItem]);

        LocalEquipmentCraftCommand? lastCraftCmd = null;
        Func<LocalEquipmentCraftCommand, LocalEquipmentCraftOutcome>? onCraft = null;
        Func<LocalEpicDesignCommand, LocalEpicDesignOutcome>? onDesign = null;

        await using var session = new GameSession(16, new CraftStubExecutor(
            () => (account, beforeAssets),
            cmd => { lastCraftCmd = cmd; return onCraft!(cmd); },
            cmd => onDesign!(cmd)));
        account = account with { OwnerGuid = session.Id };
        beforeAssets = beforeAssets with { Owner = session.Id };
        await session.SubmitAsync(new SeedOnlyCommand(account, new LocalChannelState(LocalChannelKind.Town, true, new(39, 0, 200, 200, 0)), beforeAssets));

        var handlers = Client110FestivalItemsModule.BuildCommandHandlers(
            catalog: Client110FestivalCatalog.Empty, collectBoxes: null, clock: () => DateTimeOffset.UtcNow, battlePass: null);

        var sent = new List<WirePacket>();
        var ctx = new RouteContext(session, (raw, _) =>
        {
            sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true,
            ChannelId = 11
        };

        async Task<RouteResult> DispatchAsync(ushort opcode, byte[] body, ushort seq)
        {
            sent.Clear();
            var pkt = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, opcode, seq, body),
                TransportKind.Game, PacketDirection.ClientToServer);
            return await handlers[opcode].HandleAsync(pkt, ctx, CancellationToken.None);
        }

        // 2a) C1734 改造：必须【先发 37B ACK1734 (含 10B VisualEffect10)】，【再发 188B N14】
        var afterRemodelMat = matItem with { Count = 9 };
        var afterRemodelEquip = bagEquip with { Attributes = bagEquip.Attributes with { Reinforcement = 2 } };
        var afterRemodelAssets = LocalItemRules.WithItems(beforeAssets, [wornWeapon, afterRemodelEquip, designItem, afterRemodelMat]) with { Revision = 2 };
        onCraft = cmd => new LocalEquipmentCraftOutcome(
            account, afterRemodelAssets,
            new LocalEquipmentCraftResult(true, 1, 2, 1, 121, 9, matTpl.TemplateId),
            Apply: true) { BeforeAssets = beforeAssets };

        var r1734 = await DispatchAsync(1734, c1734, 10);
        Check.Equal("Client110RemodelCrafted", r1734.Outcome);
        Check.Equal(LocalEquipmentCraftMethod.Remodel, lastCraftCmd!.Method);
        int ack1734Idx = sent.FindIndex(p => p.Class == 1 && p.Opcode == 1734);
        int n14RemodelIdx = sent.FindIndex(p => p.Class == 0 && p.Opcode == 14);
        Check.True(ack1734Idx >= 0 && n14RemodelIdx > ack1734Idx, "C1734 must emit 37B ACK1734 before 188B N14 delta");
        Check.Equal(37, sent[ack1734Idx].Body.Length);

        // 2b) C1847 希洛克转换 / C1902 奥兹玛转换 / C1931 神话转换(100级为1908)：必须【先发 188B N13】，【再发 ACK】
        onCraft = cmd => new LocalEquipmentCraftOutcome(
            account, afterRemodelAssets,
            new LocalEquipmentCraftResult(true, 0, 0, 1, 9, 0, 100300u),
            Apply: true) { BeforeAssets = beforeAssets };

        var r1847 = await DispatchAsync(1847, c1847, 11);
        Check.Equal("Client110RaidItemConverted", r1847.Outcome);
        int n13SirocoIdx = sent.FindIndex(p => p.Class == 0 && p.Opcode == 13);
        int ack1847Idx = sent.FindIndex(p => p.Class == 1 && p.Opcode == 1847);
        Check.True(n13SirocoIdx >= 0 && ack1847Idx > n13SirocoIdx, "C1847 must emit 188B N13 before 9B ACK1847");
        Check.Equal(9, sent[ack1847Idx].Body.Length);

        var r1902 = await DispatchAsync(1902, c1902, 12);
        Check.Equal("Client110RaidItemConverted", r1902.Outcome);
        int n13OzmaIdx = sent.FindIndex(p => p.Class == 0 && p.Opcode == 13);
        int ack1902Idx = sent.FindIndex(p => p.Class == 1 && p.Opcode == 1902);
        Check.True(n13OzmaIdx >= 0 && ack1902Idx > n13OzmaIdx, "C1902 must emit 188B N13 before 8B ACK1902");
        Check.Equal(8, sent[ack1902Idx].Body.Length);

        var r1931 = await DispatchAsync(1931, c1931, 13);
        Check.Equal("Client110MythologyTransformCompleted", r1931.Outcome);
        Check.Equal(LocalEquipmentCraftMethod.MythologyTransform, lastCraftCmd.Method);
        int n13MythIdx = sent.FindIndex(p => p.Class == 0 && p.Opcode == 13);
        int ack1931Idx = sent.FindIndex(p => p.Class == 1 && p.Opcode == 1931);
        Check.True(n13MythIdx >= 0 && ack1931Idx > n13MythIdx, "C1931 must emit 188B N13 before 4B ACK1931");
        Check.Equal(4, sent[ack1931Idx].Body.Length);

        // 2c) C1854 / C1855 / C1946(+25) / C1947(+25) 黑鸦圣者遴选：必须【先发 188B N14 增量】，【再发 9B/1B/5B/5B ACK】
        var candidateState = new LocalEquipmentSelectionState(2, 5, 0, 1, SampleHash);
        var wornChanged = wornWeapon with { Attributes = wornWeapon.Attributes with { Selection = candidateState } };
        var afterSelAssets = LocalItemRules.WithItems(beforeAssets, [wornChanged, bagEquip, designItem, afterRemodelMat]) with { Revision = 3 };
        var afterSelHero = hero with { Worn = [wornChanged] };
        var afterSelAccount = account with { Selected = afterSelHero, Characters = [afterSelHero] };
        onCraft = cmd => new LocalEquipmentCraftOutcome(
            afterSelAccount, afterSelAssets,
            new LocalEquipmentCraftResult(true, 0, 0, 1, 121, 9, matTpl.TemplateId)
            {
                SelectionResult = new LocalEquipmentSelectionResult(wornWeapon.InstanceId, Guid.Empty, candidateState, candidateState, false, null)
            },
            Apply: true) { BeforeAssets = beforeAssets };

        foreach (var (op, body, expectedAckLen, expectedSelOp) in new (ushort, byte[], int, byte)[]
        {
            (1854, c1854, 9, 0),
            (1855, c1855, 1, 1),
            (1946, c1946, 5, 2),
            (1947, c1947, 5, 3)
        })
        {
            var rSel = await DispatchAsync(op, body, (ushort)(20 + expectedSelOp));
            Check.Equal("Client110EquipmentSelectionCompleted", rSel.Outcome);
            Check.Equal(expectedSelOp, lastCraftCmd.SelectionOperation);
            int n14Idx = sent.FindIndex(p => p.Class == 0 && p.Opcode == 14);
            int ackIdx = sent.FindIndex(p => p.Class == 1 && p.Opcode == op);
            Check.True(n14Idx >= 0 && ackIdx > n14Idx, $"C{op} must emit 188B N14 delta before {expectedAckLen}B ACK{op}");
            Check.Equal(expectedAckLen, sent[ackIdx].Body.Length);
            Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 2), $"Worn selection C{op} must sync N2 Mode1");
        }

        // 2d) C507 Action=136 (100级工作服升级设计图)：成功先发 188B N13 再发 8B ACK507；失败必须发 10B ACK507 (严禁 3B)
        byte[] c507Design = new PacketWriter(19)
            .U16(65)    // design slot
            .U8(0)      // list = 0
            .U32(0)     // reserved = 0
            .U32(136)   // action = 136 (0x88)
            .U32(0)     // targetList = 0 (bag)
            .U32(9)     // targetSlot = 9
            .Bytes();

        onDesign = cmd => new LocalEpicDesignOutcome(LocalEpicDesignStatus.Used, account, afterRemodelAssets);
        var r507Ok = await DispatchAsync(507, c507Design, 30);
        Check.Equal("Client110EpicDesignUsed", r507Ok.Outcome);
        int n13DesignIdx = sent.FindIndex(p => p.Class == 0 && p.Opcode == 13);
        int ack507OkIdx = sent.FindIndex(p => p.Class == 1 && p.Opcode == 507);
        Check.True(n13DesignIdx >= 0 && ack507OkIdx > n13DesignIdx, "C507(136) must emit 188B N13 before 8B ACK507");
        Check.Equal(8, sent[ack507OkIdx].Body.Length);

        onDesign = cmd => new LocalEpicDesignOutcome(LocalEpicDesignStatus.Rejected, account, beforeAssets, "Epic design does not list the selected equipment");
        var r507Fail = await DispatchAsync(507, c507Design, 31);
        Check.Equal("Client110EpicDesignRejected", r507Fail.Outcome);
        var ack507Fail = sent.Single(p => p.Class == 1 && p.Opcode == 507);
        Check.Equal(10, ack507Fail.Body.Length); // 10B failure ACK507!
    }

    // -------------------------------------------------------------------------
    // Case 4: 真实 110CN Script.pvf 下 100 级选图门、卢克普通、490026614 光环礼盒与 490034094/限时丢弃验证
    // -------------------------------------------------------------------------

    private static Task RealClient110PvfLevel100DungeonsLukeNormalGiftBoxAndDiscard()
    {
        if (ResolveReal110Pvf() is not var (pvfPath, profilePath))
            return Task.CompletedTask;

        using var pvf = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var heroNoLegacyQuests = CreateCharacter(level: 110);

        // 1) Storm Lane, Abaddon & Party Wisdom rules under 110CN vs 100-cap
        Check.True(LocalStormLaneRules.Allowed(heroNoLegacyQuests, isClient110: true));
        Check.True(!LocalStormLaneRules.Allowed(heroNoLegacyQuests, isClient110: false));
        Check.True(LocalAbaddonRules.Allowed(heroNoLegacyQuests, 100000157u, isClient110: true));
        Check.True(!LocalAbaddonRules.Allowed(heroNoLegacyQuests, 100000157u, isClient110: false));

        // 2) 真实 110CN PVF 选图门：未清旧主线任务的 Lv110 角色可看到全部经典 100 级与卢克普通副本
        var itemTemplates = new LocalPvfItemTemplates(pvf);
        var quests = new LocalQuestCatalog(pvf);
        var dungeons = new LocalDungeonCatalog(pvf, quests, wisdomEquipment: new StubWisdomEquipmentCatalog(), itemTemplates: itemTemplates);

        var gate350 = dungeons.AvailableForCharacter(350, heroNoLegacyQuests);
        Check.True(gate350.Contains(LocalWisdomRules.Dungeon), "Gate 350 must expose Wisdom's Guidance without Q12177");
        Check.True(gate350.Any(LocalStormLaneRules.Supported), "Gate 350 must expose Storm Lane without Q12172");
        Check.True(gate350.Contains(100002511u) || gate350.Contains(100002512u), "Gate 350 must expose Rift Watcher (100002511) / Guide of Doom (100002512) without Q12483");

        var gate162 = dungeons.AvailableForCharacter(162, heroNoLegacyQuests);
        Check.True(!gate162.IsEmpty, "Gate 162 (Land of Memories / Bottomless Tunnel) must be unlocked at Lv110");

        var gate184 = dungeons.AvailableForCharacter(184, heroNoLegacyQuests);
        Check.True(!gate184.IsEmpty, "Gate 184 (Basement of Pain / Black Shrine / Black Purgatory Daily) must be unlocked at Lv110");

        var gate183 = dungeons.AvailableForCharacter(183, heroNoLegacyQuests);
        Check.True(!gate183.IsEmpty, "Gate 183 (Ghent Palace) must be unlocked at Lv110");

        var gate77 = dungeons.AvailableForCharacter(LocalOperationHopeLayout.Gate, heroNoLegacyQuests);
        Check.True(gate77.Contains(LocalOperationHopeLayout.Dungeon), "Gate 77 (Operation: Hope) must be unlocked at Lv110");

        var gate100 = dungeons.AvailableForCharacter(LocalAbaddonRules.Gate, heroNoLegacyQuests);
        Check.True(!gate100.IsEmpty, "Gate 100 (Pit of Incarceration / Abaddon) must be unlocked at Lv110");

        var gate42 = dungeons.AvailableForCharacter(42, heroNoLegacyQuests);
        Check.True(gate42.Any(id => id is >= 5054u and <= 5065u), "Gate 42 (Cronus Island) must include Luke Normal 5054..5065 under 110CN");

        // 3) 490026614 (回归专属光环礼盒) 真实 PVF 解析：Client110Verified=true 且开启后发放 401590167 光环装扮
        var gifts = new LocalPvfGiftBoxCatalog(pvf);
        gifts.Prepare([490026614u]);
        var auraBoxDef = gifts.Get(490026614u);
        Check.True(auraBoxDef is not null,
            $"490026614 aura gift box failed to parse: {gifts.UnavailableReasons.GetValueOrDefault(490026614u)}");
        Check.True(auraBoxDef!.Client110Verified);

        var now = DateTimeOffset.UtcNow;
        var account = new LocalAccountSnapshot("cloud:box", Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [heroNoLegacyQuests], heroNoLegacyQuests);
        var emptyAssets = new LocalAssetsSnapshot(account.OwnerGuid, 1, heroNoLegacyQuests.Id, heroNoLegacyQuests.Revision, []) { BagExpansion = 24 };
        var assetsWithBox = LocalAssetMutations.PlanChange(
            account, emptyAssets, [],
            [LocalGiftBoxRules.Grant(auraBoxDef.Template, 1, now, 1u)],
            new(), new("seed:490026614", "seed", "seed"), preferQuickSlots: false);
        ushort boxSlot = LocalItemRules.All(assetsWithBox).Single().Slot;
        var openPlan = LocalGiftBoxRules.Plan(account, assetsWithBox, boxSlot, [], auraBoxDef, now, random: _ => 0);
        Check.True(openPlan.Character.Gameplay.SpecialAssets.Items.Any(a => a.Template.TemplateId == 401590167u),
            "Opening 490026614 must grant 401590167 return aura avatar into SpecialAssets");

        // 4) 490034094 (均衡之痕, 含 [linking quest index]) 与带期限/契约标签的普通背包道具在 110CN 下允许丢弃，任务栏(177)仍禁丢
        var discard490034094 = itemTemplates.GetDiscard(490034094u);
        Check.True(discard490034094 is not null, "490034094 (Balance Trace with [linking quest index]) must be discardable in 110CN");

        var matSampleTpl = new LocalItemTemplate(990001u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, SampleHash);
        const string questLinkedScript = "[name]\n`活动余料`\n[attach type]\n`[account]`\n[linking quest index]\n12345\n[/linking quest index]\n[expiration date]\n2025 1 1 6 0\n";
        Check.True(LocalPvfInventoryDiscard.Parse(matSampleTpl, questLinkedScript, isClient110: true) is not null);
        Check.True(LocalPvfInventoryDiscard.Parse(matSampleTpl, questLinkedScript, isClient110: false) is null);

        var questBagTpl = matSampleTpl with { FirstBagSlot = 177, LastBagSlot = 215 };
        Check.True(LocalPvfInventoryDiscard.Parse(questBagTpl, questLinkedScript, isClient110: true) is null,
            "Quest bag (slot 177..215) items must remain non-discardable even in 110CN");

        return Task.CompletedTask;
    }

    // -------------------------------------------------------------------------
    // Helpers & Stubs
    // -------------------------------------------------------------------------

    private static LocalCharacter CreateCharacter(byte level = 110, ushort town = 39, ushort area = 0)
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
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261210, 10000, 8000);
        var profile = new LocalGameplayProfile(
            Skills: [new LocalLearnedSkill(12, 10, 0)],
            Progression: progression,
            Quests: LocalQuestState.Empty,
            Initialized: true);
        return new LocalCharacter(
            Id: 101, StorageSlot: 0, Name: "Reg100In110", Job: 0, Level: level,
            Created: 1700000000, Revision: 1, Stats: stats,
            Town: town, Area: area, X: 200, Y: 200, Direction: 0, State: 0,
            StoredResourceHash: SampleHash)
        { Gameplay = profile };
    }

    private static LocalItemAsset MakeItem(LocalItemTemplate template, byte location, ushort slot, uint count = 1)
    {
        var raw = new byte[119];
        BinaryPrimitives.WriteUInt16LittleEndian(raw, slot);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), template.TemplateId);
        return new LocalItemAsset(
            Guid.NewGuid(), template, count, location, slot,
            new LocalItemAttributes(template.Kind == LocalItemKind.Stackable ? 0u : 12345u, template.MaximumDurability),
            raw.ToImmutableArray(), ImmutableArray<byte>.Empty);
    }

    private sealed class StubQuestCatalog(ImmutableArray<LocalQuestDefinition> all) : ILocalQuestCatalog
    {
        private readonly Dictionary<ushort, LocalQuestDefinition> _map = all.ToDictionary(q => q.Id);
        public LocalQuestDefinition? Get(ushort id) => _map.GetValueOrDefault(id);
        public ImmutableArray<LocalQuestDefinition> All => all;
        public uint ExperienceReward(LocalQuestDefinition quest, byte level) => 0;
    }

    private sealed class StubWisdomEquipmentCatalog : ILocalWisdomEquipmentCatalog
    {
        public string Hash => SampleHash;
        public LocalWisdomReward Plan(uint seed) => throw new NotSupportedException();
        public LocalWisdomReward Plan(uint seed, bool potionBoost) => throw new NotSupportedException();
        public LocalWisdomReward PlanForMember(uint seed, ushort characterId) => throw new NotSupportedException();
    }

    private sealed class EmptyBlackStore : ILocalBlackPurgatoryStore
    {
        public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareBlackPurgatoryAsync(
            ImmutableArray<LocalBlackPurgatoryMemberCommit> members, CancellationToken token)
            => throw new NotSupportedException();
    }

    private sealed record SeedOnlyCommand(params IModuleState[] States) : SessionCommand;
    private sealed record SeedOnlyOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Seeded";
    }

    private sealed class CraftStubExecutor(
        Func<(LocalAccountSnapshot, LocalAssetsSnapshot)> state,
        Func<LocalEquipmentCraftCommand, LocalEquipmentCraftOutcome> craftHandler,
        Func<LocalEpicDesignCommand, LocalEpicDesignOutcome> designHandler) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command switch
            {
                SeedOnlyCommand seed => ValueTask.FromResult(new CommandEffect("Seed", new SeedOnlyOutcome(seed.States.ToImmutableArray()))),
                LocalEquipmentCraftCommand craft => ValueTask.FromResult(new CommandEffect("LocalEquipmentCraft", craftHandler(craft))),
                LocalEpicDesignCommand design => ValueTask.FromResult(new CommandEffect("LocalEpicDesign", designHandler(design))),
                LocalAssetsReadCommand => ValueTask.FromResult(new CommandEffect("LocalAssets",
                    new LocalAssetsOutcome(LocalAssetsStatus.Projected, state().Item1, state().Item2))),
                _ => throw new InvalidOperationException("Unexpected command in CraftStubExecutor: " + command.GetType().Name)
            };
    }
}
