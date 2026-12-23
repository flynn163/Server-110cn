using System.Buffers.Binary;
using System.Collections.Immutable;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110ContractAndDevilServiceTests
{
    private static readonly string SampleHash = new('B', 64);
    private static readonly DateTimeOffset FixedNow = DateTimeOffset.UtcNow;

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN B105 contract refuses direct activation in an unopened slot",()=>ContractSlot(97,0));
        yield return ("110CN B105 contract refuses a modified source even with a registered template",()=>ContractSlot(65,0,true));
        yield return ("110CN B105 contract extends time by the requested quantity after expansion",()=>ContractSlot(97,8));
        yield return ("110CN B105 contract can be used directly from a quick slot",()=>ContractSlot(3,0));
        yield return ("110CN entry & cash buy emit 77B ACK 897 and C897 Slot 3 Seven-Buff routes cleanly with 76B/80B body",
            EntryAndCashBuyEmit77BAck897AndC897Slot3SevenBuffRoutes);
        yield return ("110CN cash catalog admits registered [contract] items and packages containing contracts",
            Client110CashCatalogAdmitsRegisteredContractItemAndPackage);
        yield return ("110CN duel channel clears 22/27/84, ACK 4 includes growth 84, C527 rejection emits N488, crystal restores N889 and SkillMaster triggers zero-SP awakening recovery",
            DuelChannelAck4C527CrystalN889AndAwakeningRecovery);
        yield return ("GM SetContract online pushes N66/N1755/N889/ACK897 and //item auto-activates registered contract items",
            GmSetContractOnlinePushAndGmItemContractActivation);
    }

    // -------------------------------------------------------------------------
    // Case 1: 110CN 进城与购买魔王契约下发 77B ACK 897，C897 Slot 3 七大 Buff 路由扣次并回发 77B ACK 897
    // -------------------------------------------------------------------------

    private static async Task EntryAndCashBuyEmit77BAck897AndC897Slot3SevenBuffRoutes()
    {
        long sevenBuffExpiry = FixedNow.AddDays(7).ToUnixTimeSeconds();
        long autoRepairExpiry = FixedNow.AddDays(7).ToUnixTimeSeconds();
        var initialServices = LocalServiceDeadlines.Empty
            .With(LocalSevenBuffService.Slot, sevenBuffExpiry);

        await using var harness = await TestHarness.CreateAsync(
            premium: new LocalAccountPremium { Services = initialServices });

        // 1) 首次进城 C120 下发 77B ACK 897（Slot 3 有过期时间戳、used=0）
        var entry1 = await harness.DispatchMallAsync(120, [], seq: 1);
        Check.Equal("LocalEntryTownReady", entry1.Outcome);
        var ack897Entry = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 897);
        Check.Equal(77, ack897Entry.Body.Length);
        Check.Equal((uint)sevenBuffExpiry, BinaryPrimitives.ReadUInt32LittleEndian(ack897Entry.Body.AsSpan(5 + 3 * 9 + 4, 4)));
        Check.Equal((byte)0, ack897Entry.Body[5 + 3 * 9 + 8]);

        // 2) 快照未变时再次 C120 不重复下发 ACK 897
        harness.ClearSent();
        await harness.DispatchMallAsync(120, [], seq: 2);
        Check.True(!harness.Sent.Any(p => p.Class == 1 && p.Opcode == 897),
            "Unchanged devil services snapshot must not emit duplicate ACK 897");

        // 3) 商城购买 C64 开通 Slot 6 自动修理后，立即下发最新 77B ACK 897
        harness.ClearSent();
        harness.NextCashBuyServices = initialServices.With(LocalCharacterServiceRules.AutoRepairSlot, autoRepairExpiry);
        byte[] c64 = new PacketWriter(19)
            .U8(0).U8(0).U8(1).U8(0)
            .U8(0).U8(255).U8(255)
            .U32(LocalCharacterServiceRules.AutoRepairCommodity)
            .U8(0).U8(0).U32(0).U16(0)
            .Bytes();
        var buyRes = await harness.DispatchMallAsync(Client110MallGiftPackets.CashBuyOpcode, c64, seq: 3);
        Check.Equal("Client110CashBuyCashBought", buyRes.Outcome);
        var ack897Buy = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 897);
        Check.Equal(77, ack897Buy.Body.Length);
        Check.Equal((uint)autoRepairExpiry, BinaryPrimitives.ReadUInt32LittleEndian(ack897Buy.Body.AsSpan(5 + 6 * 9 + 4, 4)));

        // 4) C897 Slot 3（七大 Buff）76B 报告路由到 LocalSevenBuffCommand，扣减日使用次数并回发 77B ACK 897
        harness.ClearSent();
        byte[] sevenBuff76 = new byte[76];
        sevenBuff76[0] = 1; // action=1
        sevenBuff76[2] = LocalSevenBuffService.Slot; // slot=3
        var buffRes = await harness.DispatchDungeonAsync(897, sevenBuff76, seq: 4);
        Check.Equal("LocalSevenBuffUsed", buffRes.Outcome);
        var ack897Buff = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 897);
        Check.Equal(77, ack897Buff.Body.Length);
        Check.Equal((byte)1, ack897Buff.Body[5 + 3 * 9 + 8]);

        // 5) 80B 零填充（未裁剪块填充）C897 Slot 3 同样正常识别并走 Replay
        harness.ClearSent();
        byte[] sevenBuff80 = new byte[80];
        sevenBuff76.CopyTo(sevenBuff80, 0);
        var replayRes = await harness.DispatchDungeonAsync(897, sevenBuff80, seq: 5);
        Check.Equal("LocalSevenBuffReplay", replayRes.Outcome);
        var ack897Replay = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 897);
        Check.Equal(77, ack897Replay.Body.Length);
        Check.Equal((byte)1, ack897Replay.Body[5 + 3 * 9 + 8]);

        // 6) 未知槽位回 4B Unsupported
        harness.ClearSent();
        byte[] unknown76 = new byte[76];
        unknown76[0] = 1;
        unknown76[2] = 7;
        var badRes = await harness.DispatchDungeonAsync(897, unknown76, seq: 6);
        Check.Equal("LocalCharacterServiceUnsupported", badRes.Outcome);
        Check.Bytes([0, 0, 0, 0], harness.Sent.Single(p => p.Class == 1 && p.Opcode == 897).Body);
    }

    // -------------------------------------------------------------------------
    // Case 2: 110CN 商城加载 [contract] 道具与含契约礼包不再返回 null
    // -------------------------------------------------------------------------

    private static Task Client110CashCatalogAdmitsRegisteredContractItemAndPackage()
    {
        const uint growthSku = 499001u;
        const uint growthTemplateId = 499990001u;
        const uint unknownContractSku = 499002u;
        const uint unknownContractId = 499990002u;
        const uint packageSku = 499003u;
        const uint packageId = 499990003u;
        const uint ordinaryPotionId = 499990004u;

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
            ["etc/(r)cerashop.etc"] =
                "[recoveryitem]\n" +
                $"900001 {ordinaryPotionId} 1 0 0 100 `potion` 0 0\n" +
                "[/recoveryitem]\n" +
                "[premium]\n" +
                $"{growthSku} {growthTemplateId} 1 0 0 990 `growth30` 0 0\n" +
                $"{unknownContractSku} {unknownContractId} 1 0 0 500 `unknown_contract` 0 0\n" +
                "[/premium]\n" +
                "[package]\n" +
                $"{packageSku} {packageId} 1 0 1880 `contract_bundle` 0 0 -1 -1 0\n" +
                "[/package]\n",
            ["etc/chn_coupon.etc"] = "",
            ["etc/chn_cerashop_multibonus.etc"] = "",
            ["etc/accountcargo.etc"] = "",
            ["etc/mileage.etc"] = "",
            ["etc/package.etc"] = "",
            ["stackable/growth30.stk"] =
                "[name]\n`成长之契约 (30天)`\n[rarity]\n0\n[stackable type]\n`[contract]` 0\n[minimum level]\n1\n[usable job]\n`[all]`\n[attach type]\n`[account]`\n[stack limit]\n10\n",
            ["stackable/unknown_contract.stk"] =
                "[name]\n`神秘系统特权`\n[rarity]\n0\n[stackable type]\n`[contract]` 0\n[minimum level]\n1\n[usable job]\n`[all]`\n[attach type]\n`[account]`\n[stack limit]\n1\n",
            ["stackable/potion.stk"] =
                "[name]\n`测试药剂`\n[rarity]\n0\n[stackable type]\n`[waste]` 0\n[minimum level]\n1\n[usable job]\n`[all]`\n[attach type]\n`[free]`\n[stack limit]\n1000\n",
            ["stackable/contract_bundle.stk"] =
                "[name]\n`契约组合礼包`\n[rarity]\n2\n[stackable type]\n`[usable cera package]` 0\n[minimum level]\n1\n[usable job]\n`[all]`\n[attach type]\n`[account]`\n[stack limit]\n1\n" +
                $"[package data]\n{growthTemplateId} 1 {ordinaryPotionId} 10\n[/package data]\n"
        };
        var indices = new Dictionary<string, IReadOnlyDictionary<long, string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["town"] = new Dictionary<long, string>(),
            ["npc"] = new Dictionary<long, string>(),
            ["itemshop"] = new Dictionary<long, string>(),
            ["equipment"] = new Dictionary<long, string>(),
            ["stackable"] = new Dictionary<long, string>
            {
                [growthTemplateId] = "stackable/growth30.stk",
                [unknownContractId] = "stackable/unknown_contract.stk",
                [ordinaryPotionId] = "stackable/potion.stk",
                [packageId] = "stackable/contract_bundle.stk"
            }
        };

        var catalog = LocalCommerceCatalog.Parse(texts, indices, ResourceBudgetPolicy.Client110);
        catalog.Prepare();

        var buyer = MakeCharacter(101, level: 110);

        // 1) 已识别并登记到 LocalContractRegistry 的 [contract] 道具可直购
        Check.True(LocalContractRegistry.TryGet(growthTemplateId, out var registeredGrant),
            "Growth contract item should be auto-registered during 110CN cash catalog preparation");
        Check.Equal(LocalPremiumRules.Growth, registeredGrant.PremiumType);
        Check.Equal(30, registeredGrant.Days);
        var growthOffer = catalog.ResolveCash(buyer, growthSku);
        Check.Equal(growthTemplateId, growthOffer.TemplateId);
        Check.Equal(990u, growthOffer.Cera);

        // 2) 包含 [contract] 道具的点券礼包不再返回 null，且完整保留契约子项
        var packageOffer = catalog.EnsureCashPackage(packageId);
        Check.True(packageOffer is not null, "Cash package containing a registered [contract] item must not return null");
        Check.Equal(2, packageOffer!.Contents.Length);
        Check.True(packageOffer.Contents.Any(c => c.Template.TemplateId == growthTemplateId && c.Count == 1),
            "Cash package contents must include the registered contract item");
        var resolvedPkgSku = catalog.ResolveCash(buyer, packageSku);
        Check.Equal(packageId, resolvedPkgSku.TemplateId);

        // 3) 未登记且名称无法解析的未知 [contract] 道具仍安全过滤
        Check.Throws<InvalidDataException>(() => catalog.ResolveCash(buyer, unknownContractSku));

        return Task.CompletedTask;
    }

    // -------------------------------------------------------------------------
    // Case 3: 决斗频道清零 22/27/84、ACK 4 含 84、C527 拒绝发 N488、晶之契约开通/回城推 N889、达人契约触发零 SP 二觉恢复
    // -------------------------------------------------------------------------

    private static async Task DuelChannelAck4C527CrystalN889AndAwakeningRecovery()
    {
        // 1) 选角 ACK 4 补入成长契约 84（且 growthRemaining == 0 时向后兼容不写入）
        var charView = LocalEntryModule.View(MakeCharacter(101, level: 100));
        byte[] ack4With84 = Client110EntryPackets.Select(charView, initialTown: 38,
            conquerorRemaining: 100, skillMasterRemaining: 200, crystalRemaining: 300, growthRemaining: 400);
        // Header: U8(1)+U32(0)+U32(created)+U16(id)+U16(fatigueUsed)+U16(fatigueLimit)+U16(0) = 17B, then U8(count) at [17]
        Check.Equal((byte)4, ack4With84[17]);
        var ack4Types = new Dictionary<byte, ulong>();
        for (int i = 0; i < 4; i++)
        {
            int offset = 18 + i * 9;
            ack4Types[ack4With84[offset]] = BinaryPrimitives.ReadUInt64LittleEndian(ack4With84.AsSpan(offset + 1, 8));
        }
        Check.Equal(100UL, ack4Types[LocalPremiumRules.Conqueror]);
        Check.Equal(200UL, ack4Types[LocalPremiumRules.SkillMaster]);
        Check.Equal(400UL, ack4Types[LocalPremiumRules.Growth]);
        Check.Equal(300UL, ack4Types[LocalPremiumRules.Crystal]);

        byte[] ack4No84 = Client110EntryPackets.Select(charView, initialTown: 38,
            conquerorRemaining: 100, skillMasterRemaining: 0, crystalRemaining: 300);
        Check.Equal((byte)2, ack4No84[17]);

        // 2) 决斗频道 ProjectPremiumContractsAsync 对 22/27/84 下发剩余 0，仅保留晶之契约 97
        var allContracts = new LocalAccountPremium(
            ConquerorExpiresAt: FixedNow.AddDays(5).ToUnixTimeSeconds(),
            SkillMasterExpiresAt: FixedNow.AddDays(6).ToUnixTimeSeconds())
        {
            CrystalExpiresAt = FixedNow.AddDays(7).ToUnixTimeSeconds(),
            GrowthExpiresAt = FixedNow.AddDays(8).ToUnixTimeSeconds()
        };
        await using (var duelHarness = await TestHarness.CreateAsync(
            premium: allContracts,
            channel: new LocalChannelState(LocalChannelKind.FreeDuel, Ready: true)))
        {
            await Client110MallGiftModule.ProjectPremiumContractsAsync(
                duelHarness.Context, seq: 10, allContracts, FixedNow, includeZeroCharSlots: false, CancellationToken.None);

            var n66ByType = duelHarness.Sent
                .Where(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.PremiumNoticeOpcode && p.Body.Length == 11)
                .ToDictionary(p => p.Body[2], p => BinaryPrimitives.ReadUInt64LittleEndian(p.Body.AsSpan(3, 8)));
            Check.Equal(0UL, n66ByType[LocalPremiumRules.Conqueror]);
            Check.Equal(0UL, n66ByType[LocalPremiumRules.SkillMaster]);
            Check.Equal(0UL, n66ByType[LocalPremiumRules.Growth]);
            Check.True(n66ByType[LocalPremiumRules.Crystal] > 0, "Crystal contract (97) must stay active in duel channel");

            var n1755 = duelHarness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.PremiumBatchNoticeOpcode);
            Check.Equal((byte)1, n1755.Body[0]);
            Check.Equal(LocalPremiumRules.Crystal, n1755.Body[1]);
        }

        // 3) C527 拒绝时补发 N488 中文提示公告
        await using (var crystalHarness = await TestHarness.CreateAsync(premium: LocalAccountPremium.Empty, crystalSelection: 2))
        {
            crystalHarness.CrystalRejectReason = "Crystal contract is inactive";
            var res527 = await crystalHarness.DispatchMallAsync(Client110MallGiftPackets.CrystalContractOpcode, [0, 3], seq: 20);
            Check.Equal("Client110CrystalSelectionRejected", res527.Outcome);
            Check.Bytes(LocalCrystalContractPackets.Rejected(0),
                crystalHarness.Sent.Single(p => p.Class == 1 && p.Opcode == 527).Body);
            var n488 = crystalHarness.Sent.Single(p => p.Class == 0 && p.Opcode == LocalServerNoticePackets.Opcode);
            Check.Bytes(LocalServerNoticePackets.Announcement("晶之契约未生效，无法更改晶块选择。"), n488.Body);

            // 4) 首次进城时无晶之契约 -> 随后开通晶之契约自动补发 N889；续费不重复发 N889
            crystalHarness.ClearSent();
            await crystalHarness.DispatchMallAsync(120, [], seq: 21);
            Check.Equal(1, crystalHarness.Sent.Count(p => p.Class == 0 && p.Opcode == 889));

            crystalHarness.ClearSent();
            var activatedCrystal = new LocalAccountPremium { CrystalExpiresAt = FixedNow.AddDays(7).ToUnixTimeSeconds() };
            await Client110MallGiftModule.ProjectPremiumContractsAsync(
                crystalHarness.Context, seq: 22, activatedCrystal, FixedNow, includeZeroCharSlots: false, CancellationToken.None);
            Check.Equal(1, crystalHarness.Sent.Count(p => p.Class == 0 && p.Opcode == 889));
            Check.Bytes([0, 2], crystalHarness.Sent.Single(p => p.Class == 0 && p.Opcode == 889).Body);

            crystalHarness.ClearSent();
            var renewedCrystal = new LocalAccountPremium { CrystalExpiresAt = FixedNow.AddDays(14).ToUnixTimeSeconds() };
            await Client110MallGiftModule.ProjectPremiumContractsAsync(
                crystalHarness.Context, seq: 23, renewedCrystal, FixedNow, includeZeroCharSlots: false, CancellationToken.None);
            Check.Equal(0, crystalHarness.Sent.Count(p => p.Class == 0 && p.Opcode == 889));

            // 5) 进副本后再回城（即使 state.Last == stamp）也会补发 N889
            await crystalHarness.UpdatePremiumAndDungeonAsync(renewedCrystal, inDungeon: true);
            await crystalHarness.DispatchMallAsync(120, [], seq: 24); // marks InTown = false

            crystalHarness.ClearSent();
            await crystalHarness.UpdatePremiumAndDungeonAsync(renewedCrystal, inDungeon: false);
            await crystalHarness.DispatchMallAsync(120, [], seq: 25); // back in town with same stamp
            Check.Equal(1, crystalHarness.Sent.Count(p => p.Class == 0 && p.Opcode == 889));
            Check.Bytes([0, 2], crystalHarness.Sent.Single(p => p.Class == 0 && p.Opcode == 889).Body);

            // 6) 开通达人契约自动触发 LocalAutomaticAwakeningRecoverCommand 并刷新 110CN 技能树
            crystalHarness.ClearSent();
            crystalHarness.AwakeningRecoverCount = 0;
            var withSkillMaster = renewedCrystal with { SkillMasterExpiresAt = FixedNow.AddDays(7).ToUnixTimeSeconds() };
            await Client110MallGiftModule.ProjectPremiumContractsAsync(
                crystalHarness.Context, seq: 26, withSkillMaster, FixedNow, includeZeroCharSlots: false, CancellationToken.None,
                previousSkillMasterExpiresAt: 0);
            Check.Equal(1, crystalHarness.AwakeningRecoverCount);
            Check.True(crystalHarness.Sent.Any(p => p.Class == 0 && p.Opcode == Client110SkillsMailPackets.CommandLockNoticeOpcode),
                "SkillMaster activation should trigger 110CN skill tree refresh");
        }
    }

    // -------------------------------------------------------------------------
    // Case 4: GM SetContract 在线实时推送 N66/N1755/ACK897 与 //item 契约自动激活
    // -------------------------------------------------------------------------

    private static async Task GmSetContractOnlinePushAndGmItemContractActivation()
    {
        // 1) BuildOnlineContractPushFrames 单元测试（含 N66 / N1755 / N889 / 77B ACK 897 / 100端不发 N1755）
        var character = MakeCharacter(101, level: 100) with
        {
            Gameplay = MakeCharacter(101, level: 100).Gameplay with { CrystalContractSelection = 3 }
        };
        var before = LocalAccountPremium.Empty;
        var after = new LocalAccountPremium
        {
            GrowthExpiresAt = FixedNow.AddDays(30).ToUnixTimeSeconds(),
            CrystalExpiresAt = FixedNow.AddDays(7).ToUnixTimeSeconds(),
            Services = LocalServiceDeadlines.Empty.With(LocalSevenBuffService.Slot, FixedNow.AddDays(7).ToUnixTimeSeconds())
        };
        var frames110 = LocalGmOperatorService.BuildOnlineContractPushFrames(
            before, after, LocalPremiumRules.Crystal, character,
            new LocalChannelState(LocalChannelKind.Town, Ready: true), FixedNow, client110Bridge: true);
        var decoded110 = frames110.Select(f => PacketCodec.Decode(f, TransportKind.Game, PacketDirection.ServerToClient)).ToArray();
        Check.True(decoded110.Any(p => p.Class == 0 && p.Opcode == 66 && p.Body[2] == LocalPremiumRules.Growth),
            "Must push N66 for Growth contract");
        Check.True(decoded110.Any(p => p.Class == 0 && p.Opcode == 66 && p.Body[2] == LocalPremiumRules.Crystal),
            "Must push N66 for Crystal contract");
        var batch1755 = decoded110.Single(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.PremiumBatchNoticeOpcode);
        Check.Equal((byte)2, batch1755.Body[0]);
        Check.Bytes([0, 3], decoded110.Single(p => p.Class == 0 && p.Opcode == 889).Body);
        Check.Equal(77, decoded110.Single(p => p.Class == 1 && p.Opcode == 897).Body.Length);

        var frames100 = LocalGmOperatorService.BuildOnlineContractPushFrames(
            before, after, LocalPremiumRules.Crystal, character,
            new LocalChannelState(LocalChannelKind.Town, Ready: true), FixedNow, client110Bridge: false);
        var decoded100 = frames100.Select(f => PacketCodec.Decode(f, TransportKind.Game, PacketDirection.ServerToClient)).ToArray();
        Check.True(!decoded100.Any(p => p.Opcode == Client110MallGiftPackets.PremiumBatchNoticeOpcode),
            "100-cap connection must not receive 110CN N1755");

        // 2) 通过 LocalGmOperatorService 在线执行 SetContract，验证向在线玩家实时推送 N66 + N1755 + N488
        const uint gmContractTemplateId = 499990010u;
        LocalContractRegistry.Register(gmContractTemplateId, new LocalContractRegistry.ContractGrant(LocalPremiumRules.Growth, 15));
        var gmContractTemplate = new LocalItemTemplate(gmContractTemplateId, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 10, 0, 1, ushort.MaxValue, SampleHash);

        var store = new InMemoryContractAssetsStore();
        var baseExecutor = new TestSeedExecutor();
        var gmExecutor = new LocalGmExecutor(
            store,
            EmptyQuestCatalog.Instance,
            id => id == gmContractTemplateId ? gmContractTemplate : null,
            new LocalGmPolicy(["local"], operatorAllAccounts: true),
            baseExecutor,
            clock: () => FixedNow);
        await using var session = new GameSession(16, gmExecutor);

        var seededChar = MakeCharacter(101, level: 100);
        var seededAccount = new LocalAccountSnapshot(
            LocalAccountSnapshot.LocalAccount, session.Id, Epoch: 1, LocalEntryPhase.TownReady,
            [seededChar], seededChar, Cera: 1000);
        var seededAssets = new LocalAssetsSnapshot(session.Id, Epoch: 1, seededChar.Id, Revision: 1, Weapons: [])
        {
            Cera = 1000,
            Gold = 50000
        };
        store.Seed(seededAccount, seededAssets);
        await session.SubmitAsync(new SeedSnapshotCommand(seededAccount, seededAssets, new LocalChannelState(LocalChannelKind.Town, Ready: true)));

        var pushedFrames = new List<WirePacket>();
        var onlineContext = new RouteContext(
            session,
            (bytes, _) => { pushedFrames.Add(PacketCodec.Decode(bytes, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true,
            TrySendBatch = (batch, guard) =>
            {
                if (!guard()) return false;
                foreach (var raw in batch) pushedFrames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return true;
            }
        };

        string pipeRoot = Path.Combine(Path.GetTempPath(), "serve100-gm-contract-" + Guid.NewGuid().ToString("N"));
        using var operatorService = new LocalGmOperatorService(
            pipeRoot,
            new LocalGmPolicy(["local"], operatorAllAccounts: true),
            NullLogger<LocalGmOperatorService>.Instance,
            findOnlineContext: id => id == session.Id ? onlineContext : null);
        operatorService.Register(session);
        await operatorService.StartAsync(CancellationToken.None);
        try
        {
            var maintCmd = new LocalGmMaintenanceCommand(
                LocalAccountSnapshot.LocalAccount,
                seededChar.Id,
                LocalGmMaintenanceKind.SetContract,
                Guid.NewGuid(),
                "test online set growth contract")
            {
                ContractType = LocalPremiumRules.Growth,
                ContractDays = 30
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var reply = await LocalGmOperatorService.CallAdminAsync(
                pipeRoot,
                new LocalGmAdminRequest("maintenance") { OperationId = maintCmd.OperationId, Maintenance = maintCmd },
                timeout.Token);

            Check.Equal("Granted", reply.Status);
            Check.True(reply.ReadBack);
            Check.True(pushedFrames.Any(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.PremiumNoticeOpcode
                && p.Body.Length == 11 && p.Body[2] == LocalPremiumRules.Growth
                && BinaryPrimitives.ReadUInt64LittleEndian(p.Body.AsSpan(3, 8)) > 0),
                "Online SetContract must push N66 for updated Growth contract");
            Check.True(pushedFrames.Any(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.PremiumBatchNoticeOpcode
                && p.Body.Length >= 10 && p.Body[0] >= 1),
                "Online SetContract must push N1755 batch notice");
            Check.True(pushedFrames.Any(p => p.Class == 0 && p.Opcode == LocalServerNoticePackets.Opcode),
                "Online SetContract must push N488 announcement");
        }
        finally
        {
            await operatorService.StopAsync(CancellationToken.None);
        }

        // 3) //item 发放已登记契约道具时自动调用 ActivateNewInventoryContracts 并累加到 Premium（不残留背包）
        long beforeGrowth = session.Snapshot.Get<LocalAccountSnapshot>()!.Premium.GrowthExpiresAt;
        var gmItemEffect = await session.SubmitAsync(
            new LocalGmCommand($"//item {gmContractTemplateId} 1", Guid.NewGuid().ToString("N")));
        var gmItemOutcome = gmItemEffect.Outcome as LocalGmOutcome
            ?? throw new InvalidOperationException("Expected LocalGmOutcome");
        Check.True(gmItemOutcome.Result == LocalGmStatus.Granted,
            $"Expected Granted, got {gmItemOutcome.Result} (reason={gmItemOutcome.Reason})");
        Check.True(store.ContractGrantCalls == 1, "//item for registered contract must commit via PrepareContractGrantAsync");
        Check.True(gmItemOutcome.Assets!.Premium.GrowthExpiresAt >= beforeGrowth + 15L * 86400L,
            "//item contract grant must extend GrowthExpiresAt by 15 days");
        Check.True(!gmItemOutcome.Assets.Items.Any(i => i.Template.TemplateId == gmContractTemplateId),
            "Auto-activated contract item must not remain in ordinary inventory");
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static Task ContractSlot(ushort slot,ushort expansion,bool modified=false)
    {
        const uint templateId=499990010u;
        LocalContractRegistry.Register(templateId,new(LocalPremiumRules.Growth,15));
        var template=new LocalItemTemplate(templateId,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,SampleHash);
        var character=MakeCharacter(1,110);
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var core=new byte[119];
        if(modified)core[50]=1;
        var row=new LocalItemAsset(Guid.NewGuid(),template,3,0,slot,new(0,0),core.ToImmutableArray(),[]);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Items=[row],BagExpansion=expansion};
        LocalAssetsRules.Validate(before,account);
        if(modified||slot==97&&expansion==0)
            Check.Throws<InvalidDataException>(()=>LocalContractActivation.ActivateDirectSlot(account,before,slot,2,FixedNow));
        else
        {
            var (assets,proof)=LocalContractActivation.ActivateDirectSlot(account,before,slot,2,FixedNow);
            Check.True(LocalItemRules.Same(row with{Count=1},assets.Items.Single()));
            Check.Equal(2u,proof.ConsumedItems[row.InstanceId]);
            Check.Equal(FixedNow.AddDays(30).ToUnixTimeSeconds(),assets.Premium.GrowthExpiresAt);
        }
        return Task.CompletedTask;
    }

    private static LocalCharacter MakeCharacter(ushort id, byte level)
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
        var prog = new LocalProgressionState(0, 50, 0, 0, 156, 156, 20261127, 1000, 800);
        var profile = new LocalGameplayProfile(
            Skills: [new LocalLearnedSkill(1, 1, 0)],
            Progression: prog,
            Quests: new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true);
        return new LocalCharacter(
            Id: id, StorageSlot: 0, Name: "ContractHero", Job: 0, Level: level, Created: 1700000000,
            Revision: 1, Stats: stats, Town: 38, Area: 1, X: 300, Y: 200, Direction: 0, State: 0,
            StoredResourceHash: SampleHash)
        {
            Gameplay = profile
        };
    }

    private sealed record SeedSnapshotCommand(
        LocalAccountSnapshot Account,
        LocalAssetsSnapshot Assets,
        LocalChannelState? Channel = null,
        LocalDungeonState? Dungeon = null) : SessionCommand;

    private sealed record SeedSnapshotOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Seeded";
    }

    private sealed class TestSeedExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is SeedSnapshotCommand seed)
            {
                var changes = ImmutableArray.CreateBuilder<IModuleState>();
                changes.Add(seed.Account);
                changes.Add(seed.Assets);
                if (seed.Channel is not null) changes.Add(seed.Channel);
                if (seed.Dungeon is not null) changes.Add(seed.Dungeon);
                return ValueTask.FromResult(new CommandEffect("Seed", new SeedSnapshotOutcome(changes.ToImmutable())));
            }
            return ValueTask.FromResult(new CommandEffect("Noop"));
        }
    }

    private sealed class EmptyQuestCatalog : ILocalQuestCatalog
    {
        public static EmptyQuestCatalog Instance { get; } = new();
        public ImmutableArray<LocalQuestDefinition> All => [];
        public LocalQuestDefinition? Get(ushort id) => null;
        public uint ExperienceReward(LocalQuestDefinition quest, byte level) => 0;
    }

    private sealed class InMemoryContractAssetsStore : ILocalAssetsStore
    {
        private LocalAccountSnapshot _account = null!;
        private LocalAssetsSnapshot _assets = null!;
        public int ContractGrantCalls { get; private set; }

        public void Seed(LocalAccountSnapshot account, LocalAssetsSnapshot assets)
        {
            _account = account;
            _assets = assets;
        }

        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
            => Task.FromResult(_assets);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => PrepareCore(expected, before, expected.Selected!, next, contractGrant: null);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, CancellationToken token)
            => PrepareCore(expected, before, nextCharacter, next, contractGrant: null);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareContractGrantAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next,
            LocalContractGrantProof proof, CancellationToken token)
        {
            ContractGrantCalls++;
            return PrepareCore(expected, before, nextCharacter, next, contractGrant: proof);
        }

        private ValueTask<IPreparedLocalAssetsWrite> PrepareCore(
            LocalAccountSnapshot expected,
            LocalAssetsSnapshot before,
            LocalCharacter nextCharacter,
            LocalAssetsSnapshot planned,
            LocalContractGrantProof? contractGrant)
        {
            LocalAssetsRules.ValidateGameplayPlan(expected, before, nextCharacter, planned, contractGrant: contractGrant);
            long nextRev = checked(before.Revision + 1);
            var materializedItems = planned.Items
                .Select(i => i.InstanceId == Guid.Empty ? i with { InstanceId = Guid.NewGuid() } : i)
                .ToImmutableArray();
            var nextReceipts = planned.Receipts.ToImmutableDictionary(
                p => p.Key,
                p => p.Value.Revision == 0 ? p.Value with { Revision = nextRev } : p.Value);
            var proposedAssets = planned with
            {
                Revision = nextRev,
                AccountRevision = planned.Premium != before.Premium ? checked(before.AccountRevision + 1) : before.AccountRevision,
                Items = materializedItems,
                Receipts = nextReceipts
            };
            var proposedAccount = LocalAssetsRules.ProposedGameplayAccount(expected, before, nextCharacter, proposedAssets);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new PreparedWrite(this, proposedAccount, proposedAssets));
        }

        private sealed class PreparedWrite(
            InMemoryContractAssetsStore store,
            LocalAccountSnapshot proposedAccount,
            LocalAssetsSnapshot proposedAssets) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount => proposedAccount;
            public LocalAssetsSnapshot ProposedAssets => proposedAssets;
            public void Commit()
            {
                store._account = proposedAccount;
                store._assets = proposedAssets;
            }
            public void Dispose() { }
        }
    }

    private sealed class TestHarness : IAsyncDisposable
    {
        private readonly GameSession _session;
        private readonly RouteRegistry _mallRoutes;
        private readonly RouteRegistry _dungeonRoutes;
        private readonly HarnessExecutor _executor;

        public List<WirePacket> Sent { get; } = [];
        public RouteContext Context { get; }
        public LocalServiceDeadlines? NextCashBuyServices
        {
            get => _executor.NextCashBuyServices;
            set => _executor.NextCashBuyServices = value;
        }
        public string? CrystalRejectReason
        {
            get => _executor.CrystalRejectReason;
            set => _executor.CrystalRejectReason = value;
        }
        public int AwakeningRecoverCount
        {
            get => _executor.AwakeningRecoverCount;
            set => _executor.AwakeningRecoverCount = value;
        }

        private TestHarness(GameSession session, RouteRegistry mallRoutes, RouteRegistry dungeonRoutes, HarnessExecutor executor)
        {
            _session = session;
            _mallRoutes = mallRoutes;
            _dungeonRoutes = dungeonRoutes;
            _executor = executor;
            Context = new RouteContext(
                session,
                (raw, _) => { Sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
                (_, _) => ValueTask.CompletedTask)
            {
                Client110Bridge = true
            };
        }

        public static async Task<TestHarness> CreateAsync(
            LocalAccountPremium? premium = null,
            byte crystalSelection = 0,
            LocalChannelState? channel = null)
        {
            var executor = new HarnessExecutor();
            var session = new GameSession(16, executor);
            KeyValuePair<RouteKey, IFrameHandler>[] entryRoutes =
            [
                new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 120),
                    new DelegateHandler((_, _, _) => ValueTask.FromResult(new RouteResult("LocalEntryTownReady"))))
            ];
            var mallRoutes = new RouteRegistry(Client110MallGiftModule.Routes(entryRoutes, clock: () => FixedNow));
            var dungeonRoutes = new RouteRegistry(Client110DungeonModule.CommandRoutes());

            var character = MakeCharacter(101, level: 100);
            character = character with { Gameplay = character.Gameplay with { CrystalContractSelection = crystalSelection } };
            var resolvedPremium = premium ?? LocalAccountPremium.Empty;
            var account = new LocalAccountSnapshot(
                LocalAccountSnapshot.LocalAccount, session.Id, Epoch: 1, LocalEntryPhase.TownReady,
                [character], character, Cera: 5000)
            {
                Premium = resolvedPremium
            };
            var assets = new LocalAssetsSnapshot(session.Id, Epoch: 1, character.Id, Revision: 1, Weapons: [])
            {
                Cera = 5000,
                Gold = 100000,
                Premium = resolvedPremium
            };

            await session.SubmitAsync(new SeedSnapshotCommand(account, assets,
                channel ?? new LocalChannelState(LocalChannelKind.Town, Ready: true)));
            return new TestHarness(session, mallRoutes, dungeonRoutes, executor);
        }

        public async Task UpdatePremiumAndDungeonAsync(LocalAccountPremium premium, bool inDungeon)
        {
            var account = _session.Snapshot.Get<LocalAccountSnapshot>()! with { Premium = premium };
            var assets = _session.Snapshot.Get<LocalAssetsSnapshot>()! with { Premium = premium };
            var dungeon = inDungeon
                ? new LocalDungeonState(account.OwnerGuid, account.Epoch, account.Selected!.Id, LocalDungeonPhase.Ready, 1, []) { RunId = Guid.NewGuid() }
                : LocalDungeonState.Empty;
            await _session.SubmitAsync(new SeedSnapshotCommand(account, assets, Dungeon: dungeon));
        }

        public void ClearSent() => Sent.Clear();

        public async Task<RouteResult> DispatchMallAsync(ushort opcode, byte[] body, ushort seq)
        {
            var key = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode);
            if (!_mallRoutes.TryGet(key, out var handler)) throw new InvalidOperationException($"Missing mall route {opcode}");
            var packet = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, opcode, seq, body), TransportKind.Game, PacketDirection.ClientToServer);
            return await handler.HandleAsync(packet, Context, CancellationToken.None);
        }

        public async Task<RouteResult> DispatchDungeonAsync(ushort opcode, byte[] body, ushort seq)
        {
            var key = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode);
            if (!_dungeonRoutes.TryGet(key, out var handler)) throw new InvalidOperationException($"Missing dungeon route {opcode}");
            var packet = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, opcode, seq, body), TransportKind.Game, PacketDirection.ClientToServer);
            return await handler.HandleAsync(packet, Context, CancellationToken.None);
        }

        public ValueTask DisposeAsync() => _session.DisposeAsync();

        private sealed class DelegateHandler(Func<WirePacket, RouteContext, CancellationToken, ValueTask<RouteResult>> fn) : IFrameHandler
        {
            public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
                => fn(packet, context, token);
        }

        private sealed class HarnessExecutor : ICommandExecutor
        {
            private bool _sevenBuffUsed;
            public LocalServiceDeadlines? NextCashBuyServices { get; set; }
            public string? CrystalRejectReason { get; set; }
            public int AwakeningRecoverCount { get; set; }

            public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            {
                if (command is SeedSnapshotCommand seed)
                {
                    var changes = ImmutableArray.CreateBuilder<IModuleState>();
                    changes.Add(seed.Account);
                    changes.Add(seed.Assets);
                    if (seed.Channel is not null) changes.Add(seed.Channel);
                    if (seed.Dungeon is not null) changes.Add(seed.Dungeon);
                    return ValueTask.FromResult(new CommandEffect("Seed", new SeedSnapshotOutcome(changes.ToImmutable())));
                }

                var account = context.Snapshot.Get<LocalAccountSnapshot>()!;
                var assets = context.Snapshot.Get<LocalAssetsSnapshot>()!;

                if (command is LocalAssetsReadCommand)
                {
                    return ValueTask.FromResult(new CommandEffect("LocalAssets",
                        new LocalAssetsOutcome(LocalAssetsStatus.Projected, account, assets)));
                }

                if (command is LocalCashBuyCommand)
                {
                    var nextPremium = NextCashBuyServices is { } svcs
                        ? assets.Premium with { Services = svcs }
                        : assets.Premium;
                    var nextAssets = assets with { Cera = Math.Max(0, assets.Cera - 200), Premium = nextPremium, Revision = assets.Revision + 1 };
                    var nextAccount = account with { Cera = nextAssets.Cera, Premium = nextPremium };
                    return ValueTask.FromResult(new CommandEffect("LocalCommerce",
                        new LocalCommerceOutcome(LocalCommerceStatus.CashBought, nextAccount, nextAssets, Apply: true)
                        {
                            PremiumChanged = nextPremium != assets.Premium
                        }));
                }

                if (command is LocalSevenBuffCommand)
                {
                    if (_sevenBuffUsed)
                    {
                        return ValueTask.FromResult(new CommandEffect("LocalSevenBuff",
                            new LocalSevenBuffOutcome(LocalSevenBuffStatus.Replay, account, assets)));
                    }
                    _sevenBuffUsed = true;
                    long day = LocalProgressionRules.DayKey(DateTimeOffset.UtcNow);
                    var usage = new LocalServiceUsage(day).With(LocalSevenBuffService.Slot, 1);
                    var nextChar = account.Selected! with
                    {
                        Gameplay = account.Selected.Gameplay with { CharacterServices = usage }
                    };
                    var nextAccount = account with
                    {
                        Selected = nextChar,
                        Characters = [nextChar]
                    };
                    return ValueTask.FromResult(new CommandEffect("LocalSevenBuff",
                        new LocalSevenBuffOutcome(LocalSevenBuffStatus.Used, nextAccount, assets,
                            new LocalSevenBuffReceipt(nextAccount.OwnerGuid, nextAccount.Epoch, nextChar.Id, Guid.NewGuid()))));
                }

                if (command is LocalCrystalSelectionCommand)
                {
                    if (CrystalRejectReason is { } reason)
                    {
                        return ValueTask.FromResult(new CommandEffect("LocalCrystalSelection",
                            new LocalCrystalSelectionOutcome(LocalCrystalSelectionStatus.Rejected, account, assets, reason)));
                    }
                    return ValueTask.FromResult(new CommandEffect("LocalCrystalSelection",
                        new LocalCrystalSelectionOutcome(LocalCrystalSelectionStatus.Selected, account, assets)));
                }

                if (command is LocalAutomaticAwakeningRecoverCommand)
                {
                    AwakeningRecoverCount++;
                    return ValueTask.FromResult(new CommandEffect("LocalGameplay",
                        new LocalGameplayOutcome(LocalGameplayStatus.Initialized, account, assets, Apply: true)));
                }

                return ValueTask.FromResult(new CommandEffect("Noop"));
            }
        }
    }
}
