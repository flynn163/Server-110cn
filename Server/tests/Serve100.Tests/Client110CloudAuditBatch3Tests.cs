using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110CloudAuditBatch3Tests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN C549: 9B/16B Twofish256 block-padded request decoding and 10B/3B ACK549 wire vectors",
            CargoTransport110WireVectors);
        yield return ("110CN C549: Host module commits transfer, emits ACK549 before 188B N13(list=12) preserving Epic110Options, handles replay and rejections",
            CargoTransport110HostFlow);
        yield return ("110CN C549: LocalCargoTransportCatalog admits 110CN stone/equipment metadata while preserving 100-cap strictness",
            CargoTransport110CatalogCompatibility);
        yield return ("110CN C27: LocalPvfLotteryCatalog admits 110CN metadata (set trade limit/broadcast 0/bidding/confirm/monthly/duplicate fix upgrade/stacked count) with 100-cap zero regression",
            Lottery110CatalogExpansionAndZeroRegression);
        yield return ("110CN gift box and lottery source scripts allow purchase minimum level and use custom buy confirm msg",
            GiftAndLotteryShopPurchaseFieldsAllowed);
    }

    private static Task GiftAndLotteryShopPurchaseFieldsAllowed()
    {
        const string shopFields = "[purchase minimum level]\n105\n[use custom buy confirm msg]\n`confirm`\n";
        var boxTemplate = new LocalItemTemplate(990010u, LocalItemKind.Stackable, 1, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, new string('A', 64))
        { PvfGiftItem = true, WeaponQualification = LocalWeaponQualification.None };
        var rewardTemplate = new LocalItemTemplate(990011u, LocalItemKind.Stackable, 1, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, new string('B', 64))
        { PvfGiftItem = true, WeaponQualification = LocalWeaponQualification.None };
        LocalGiftBoxReward Resolve(uint id, uint count, string? reason) => new(id, count, rewardTemplate);
        const string boxSource = "[stackable type]\n`[booster selection]` 0\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[stack limit]\n10\n[booster selection num]\n2\n[booster category num]\n2 1 1\n";
        const string boxCategory = "[booster select category]\n0 0\n[default select]\n1 990011\n[etc]\n990011 1 990011 1\n[/etc]\n[/booster select category]\n";
        Check.Equal(2, LocalPvfGiftBoxCatalog.Parse(boxTemplate, boxSource + boxCategory + shopFields, Resolve).SelectionCount);
        Check.Equal(1, LocalPvfGiftBoxCatalog.Parse(boxTemplate, boxSource + boxCategory + shopFields, Resolve, null, isClient110: true).Categories.Length);

        // 袖珍罐源脚本携带商店购买元数据字段时，100 与 110 两种模式均应通过白名单解析。
        const string potBody = "[name]\n`Shop Field Pot`\n[grade]\n1\n[rarity]\n4\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[trade]`\n[minimum level]\n1\n[stackable type]\n`[upgradable legacy]` 1\n"
            + shopFields + "[int data]\n990011 100 1\n[/int data]\n";
        const string rewardMatText = "[name]\n`Reward Mat`\n[grade]\n1\n[rarity]\n2\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[trade]`\n[minimum level]\n1\n[stackable type]\n`[material]` 0\n[stack limit]\n1000\n";
        var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["stackable/990010.stk"] = potBody,
            ["stackable/990011.stk"] = rewardMatText
        };
        var indices = new Dictionary<string, IReadOnlyDictionary<long, string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["stackable"] = new Dictionary<long, string> { [990010] = "stackable/990010.stk", [990011] = "stackable/990011.stk" },
            ["equipment"] = new Dictionary<long, string>()
        };
        var catalog100 = new LocalPvfLotteryCatalog(new CommerceResourceTexts(texts, indices, ResourceBudgetPolicy.Default100));
        Check.Equal(1, catalog100.Prepare([990010u]));
        Check.True(catalog100.FindLottery(990010u) is not null);
        var catalog110 = new LocalPvfLotteryCatalog(new CommerceResourceTexts(texts, indices, ResourceBudgetPolicy.Client110));
        Check.Equal(1, catalog110.Prepare([990010u]));
        Check.True(catalog110.FindLottery(990010u) is not null);
        return Task.CompletedTask;
    }

    private static Task CargoTransport110WireVectors()
    {
        // Native 9B payload: stoneSlot=65 (0x0041), equipSlot=9 (0x0009), mode=0, charSlot=0.
        byte[] raw9 = Convert.FromHexString("410009000000000000");
        var parsed9 = Client110CargoTransportPackets.Read(raw9);
        Check.Equal((ushort)65, parsed9.StoneSlot);
        Check.Equal((ushort)9, parsed9.EquipmentSlot);
        Check.True(!parsed9.Creature);
        Check.Equal(0u, parsed9.CharacterSlot);
        Check.Equal((byte)0, parsed9.Mode);

        // Slot 3 (Twofish256, BS=16): 9B logical body + 7B zero padding = 16B on wire.
        byte[] padded16 = new byte[16];
        raw9.CopyTo(padded16, 0);
        var parsed16 = Client110CargoTransportPackets.Read(padded16);
        Check.Equal(parsed9, parsed16);

        // NPC mode=2 vector observed at DNF.exe RVA 0x30a2003..0x30a2059 (stone=0, equip=12, mode=2, charSlot=0xFFFFFFFE).
        byte[] npc16 = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(npc16.AsSpan(0, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(npc16.AsSpan(2, 2), 12);
        npc16[4] = 2;
        BinaryPrimitives.WriteUInt32LittleEndian(npc16.AsSpan(5, 4), 0xFFFFFFFEu);
        var parsedNpc = Client110CargoTransportPackets.Read(npc16);
        Check.Equal((ushort)0, parsedNpc.StoneSlot);
        Check.Equal((ushort)12, parsedNpc.EquipmentSlot);
        Check.Equal((byte)2, parsedNpc.Mode);
        Check.Equal(0xFFFFFFFEu, parsedNpc.CharacterSlot);

        // Non-zero trailing byte in block padding, over-padded (>= 9 + 16), truncated, or mode > 2 must throw.
        byte[] badPad = (byte[])padded16.Clone();
        badPad[15] = 1;
        Check.Throws<ProtocolException>(() => Client110CargoTransportPackets.Read(badPad));
        Check.Throws<ProtocolException>(() => Client110CargoTransportPackets.Read(new byte[25]));
        Check.Throws<ProtocolException>(() => Client110CargoTransportPackets.Read(new byte[8]));
        byte[] badMode = (byte[])raw9.Clone();
        badMode[4] = 3;
        Check.Throws<ProtocolException>(() => Client110CargoTransportPackets.Read(badMode));

        // ACK549 vectors verified against DNF.exe RVA 0x40f2ac0.
        Check.Bytes(Convert.FromHexString("01410009000400020000"), Client110CargoTransportPackets.Accepted(65, 9, 4, 2, 0));
        Check.Bytes(Convert.FromHexString("0100000C000000000002"), Client110CargoTransportPackets.Accepted(0, 12, 0, 0, 2));
        Check.Bytes([0, 4, 0], Client110CargoTransportPackets.Rejected(4));
        Check.Bytes([0, 22, 0], Client110CargoTransportPackets.Rejected(22));
        Check.Bytes([0, 214, 0], Client110CargoTransportPackets.Rejected(214));
        return Task.CompletedTask;
    }

    private static async Task CargoTransport110HostFlow()
    {
        var catalog = new CargoTransportTests.Catalog { DailyLimit = 1 };
        var (account, empty) = AvatarServiceTestSeed.Empty();
        var seeded = LocalAssetsRules.PlanGrant(
            account,
            empty,
            LocalGiftBoxRules.Grant(catalog.Stone, 10, FixedNow),
            LocalGiftBoxRules.Grant(catalog.Target, 1, FixedNow));

        var epicOptions = new LocalEpic110OptionState(
            OptionExp: 0x0000_0000_0001_2345UL,
            Option0: 101,
            Option1: 202,
            Option2: 303,
            Option3: 404,
            TransferredMask: 0x02,
            IsMistGear: false,
            ExtraFlags: 0x01);

        seeded = LocalItemRules.WithItems(seeded, LocalItemRules.All(seeded).Select(row =>
        {
            var id = Guid.NewGuid();
            if (row.Template.TemplateId == 400)
                return row with { InstanceId = id, Slot = 65 };
            byte[] raw = row.Raw119.ToArray();
            raw[10] = 12;
            return row with
            {
                InstanceId = id,
                Slot = 9,
                Raw119 = raw.ToImmutableArray(),
                Attributes = row.Attributes with { Reinforcement = 12, Epic110Options = epicOptions }
            };
        })) with
        {
            AccountCargoCapacity = 8,
            AccountCargoGold = 5000,
            Gold = 12345
        };

        var store = new InMemoryCargoTransportStore(seeded);
        var executor = new SeedableExecutor(
            new LocalCargoTransportExecutor(store, catalog, new SimpleTowns(), new FoundationExecutor(), clock: () => FixedNow));
        await using var session = new GameSession(16, executor);
        account = account with { OwnerGuid = session.Id, AccountCargoGold = 5000 };
        seeded = seeded with { Owner = session.Id };
        store.Reset(seeded);

        await session.SubmitAsync(new SeedCommand(account, seeded, new LocalChannelState(LocalChannelKind.Town, Ready: true)));

        int prepareCalls = 0;
        uint[]? preparedIds = null;
        var handler = Client110CargoTransportModule.BuildCommandHandler(ids =>
        {
            prepareCalls++;
            preparedIds = ids.ToArray();
        }, () => FixedNow);

        var frames = new List<WirePacket>();
        var context = new RouteContext(
            session,
            (raw, _) =>
            {
                frames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };

        // 1) Normal 16B padded C549 transfer: ACK549 (10B) MUST precede 188B N13(list=12).
        byte[] body16 = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(body16.AsSpan(0, 2), 65);
        BinaryPrimitives.WriteUInt16LittleEndian(body16.AsSpan(2, 2), 9);
        var packet = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 549, 77, false, body16, body16);

        var res = await handler.HandleAsync(packet, context, default);
        Check.True(res.Outcome == "Client110CargoTransportTransferred", $"Expected Client110CargoTransportTransferred, got {res.Outcome}: {res.Detail}");
        Check.Equal(1, prepareCalls);
        Check.True(preparedIds is not null && preparedIds.Contains(400u) && preparedIds.Contains(500u));
        Check.Equal(3, frames.Count);
        Check.Equal((ushort)528, frames[2].Opcode);
        Check.Equal((byte)0, frames[2].Class);
        Check.Bytes([1, 0x90, 1, 0, 0, 1, 0, 0], frames[2].Body);

        // Frame 0: ACK549 (10B), remaining = 10 - 6 = 4, destSlot = 0, reason = 0.
        Check.Equal((byte)1, frames[0].Class);
        Check.Equal((ushort)549, frames[0].Opcode);
        Check.Equal((ushort)77, frames[0].Sequence);
        Check.Bytes(Client110CargoTransportPackets.Accepted(65, 9, 4, 0, 0), frames[0].Body);

        // Frame 1: N13 list=12 (Account Cargo), 9B header + 1 * 188B = 197B.
        Check.Equal((byte)0, frames[1].Class);
        Check.Equal((ushort)13, frames[1].Opcode);
        Check.Equal(9 + 188, frames[1].Body.Length);
        Check.Equal((byte)12, frames[1].Body[0]);
        Check.Equal((ushort)8, BinaryPrimitives.ReadUInt16LittleEndian(frames[1].Body.AsSpan(1, 2)));
        Check.Equal(5000u, BinaryPrimitives.ReadUInt32LittleEndian(frames[1].Body.AsSpan(3, 4)));
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(frames[1].Body.AsSpan(7, 2)));

        // Verify moved equipment row preserves template, slot=0, and 110CN 35B extension bytes.
        var row188 = frames[1].Body.AsSpan(9, 188);
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(row188.Slice(0, 2)));
        Check.Equal(500u, BinaryPrimitives.ReadUInt32LittleEndian(row188.Slice(2, 4)));
        Check.Equal((ushort)101, BinaryPrimitives.ReadUInt16LittleEndian(row188.Slice(154, 2)));
        Check.Equal((ushort)202, BinaryPrimitives.ReadUInt16LittleEndian(row188.Slice(156, 2)));
        Check.Equal((ushort)303, BinaryPrimitives.ReadUInt16LittleEndian(row188.Slice(158, 2)));
        Check.Equal((ushort)404, BinaryPrimitives.ReadUInt16LittleEndian(row188.Slice(160, 2)));
        Check.Equal((byte)0x02, row188[166]);
        Check.Equal(0x0000_0000_0001_2345UL, BinaryPrimitives.ReadUInt64LittleEndian(row188.Slice(167, 8)));
        Check.Equal((byte)0x01, row188[187]);

        var committed = session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(4u, LocalItemRules.All(committed).Single(r => r.Template.TemplateId == 400).Count);
        var moved = LocalItemRules.All(committed).Single(r => r.Template.TemplateId == 500);
        Check.Equal((byte)12, moved.Location);
        Check.Equal((ushort)0, moved.Slot);

        // 2) Replay of exact same packet: ACK549 + 188B N13(list=0) + 188B N13(list=12), no second debit.
        frames.Clear();
        var replayRes = await handler.HandleAsync(packet, context, default);
        Check.Equal("Client110CargoTransportReplay", replayRes.Outcome);
        Check.Equal(4, frames.Count);
        Check.Equal((ushort)528, frames[3].Opcode);
        Check.Bytes([1, 0x90, 1, 0, 0, 1, 0, 0], frames[3].Body);
        Check.Equal((byte)1, frames[0].Class);
        Check.Equal((ushort)549, frames[0].Opcode);
        Check.Bytes(Client110CargoTransportPackets.Accepted(65, 9, 4, 0, 0), frames[0].Body);
        Check.Equal((byte)0, frames[1].Class);
        Check.Equal((ushort)13, frames[1].Opcode);
        Check.Equal((byte)0, frames[1].Body[0]);   // list=0 ordinary bag (188B rows)
        Check.Equal((byte)0, frames[2].Class);
        Check.Equal((ushort)13, frames[2].Opcode);
        Check.Equal((byte)12, frames[2].Body[0]);  // list=12 account cargo (188B rows)
        Check.Equal(4u, LocalItemRules.All(session.Snapshot.Get<LocalAssetsSnapshot>()!).Single(r => r.Template.TemplateId == 400).Count);

        // 3) Malformed body rejects gracefully with 3B ACK549(error=7) and no N13.
        frames.Clear();
        var badPacket = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 549, 78, false, [1, 2, 3], [1, 2, 3]);
        var badRes = await handler.HandleAsync(badPacket, context, default);
        Check.Equal("Client110CargoTransportRejected", badRes.Outcome);
        Check.Equal(1, frames.Count);
        Check.Bytes([0, 7, 0], frames[0].Body);

        // 4) Missing stone slot rejects with 3B ACK549(error=22) and no N13.
        frames.Clear();
        byte[] missingStone = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(missingStone.AsSpan(0, 2), 99);
        BinaryPrimitives.WriteUInt16LittleEndian(missingStone.AsSpan(2, 2), 9);
        var missPacket = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 549, 79, false, missingStone, missingStone);
        var missRes = await handler.HandleAsync(missPacket, context, default);
        Check.Equal("Client110CargoTransportRejected", missRes.Outcome);
        Check.Equal(1, frames.Count);
        Check.Bytes([0, 22, 0], frames[0].Body);
    }

    private static Task CargoTransport110CatalogCompatibility()
    {
        string hash = new('A', 64);
        const string stoneBase = """
            [name]
            `110CN Epic Cargo Stone`
            [stackable type]
            `[etc]` 0
            [minimum level]
            1
            [usable job]
            `[all]`
            [/usable job]
            [stack limit]
            1000
            [attach type]
            `[account]`
            [icon marks]
            `Item/IconMark.img` 406
            [action type]
            `[cargo transport stone]` 15
            [/action type]
            [action usable place]
            `[seria room]`
            [/action usable place]
            [Rarity possible explain]
            0 0 1 1 1 1 1 0
            [/Rarity possible explain]
            """;

        // [icon marks] is pure display metadata across 56 110CN stones.
        var basic = LocalCargoTransportCatalog.ReadSource(10335231, stoneBase, hash, isClient110: true)!;
        Check.Equal(15, basic.StoneType);
        Check.True(basic.Seria && !basic.Village);

        // [impossible contents] `gift` + [fatiguetime monthly delete] allowed under 110CN, rejected under 100-cap.
        string stone110 = stoneBase + "\n[impossible contents]\n`gift`\n[/impossible contents]\n[fatiguetime monthly delete]\n";
        var parsed110 = LocalCargoTransportCatalog.ReadSource(490031617, stone110, hash, isClient110: true)!;
        Check.Equal(15, parsed110.StoneType);
        Check.Throws<InvalidDataException>(() => LocalCargoTransportCatalog.ReadSource(490031617, stone110, hash, isClient110: false));

        // Unknown impossible contents restriction on stone must still reject even in 110CN.
        string badStone = stoneBase + "\n[impossible contents]\n`unknown restriction`\n[/impossible contents]\n";
        Check.Throws<InvalidDataException>(() => LocalCargoTransportCatalog.ReadSource(490031618, badStone, hash, isClient110: true));

        // Lv105+ equipment: `cargo transport stone unserviceability` marks Disabled=true instead of throwing.
        const string equipBase = "[equipment type]\n`[coat]` 20\n[rarity]\n4\n[minimum level]\n105\n";
        var unserviceable = LocalCargoTransportCatalog.ReadEquipment(
            100400001,
            equipBase + "[impossible contents]\n`cargo transport stone unserviceability`\n[/impossible contents]\n",
            hash,
            isClient110: true);
        Check.True(unserviceable.Disabled);

        // Lv105+ equipment: `new random option exception growth` / `new random option only growth` allowed in 110CN, rejected in 100-cap.
        string optGrowthEquip = equipBase + "[new random option exception growth]\n1\n[new random option only growth]\n0\n";
        var eligible = LocalCargoTransportCatalog.ReadEquipment(100400002, optGrowthEquip, hash, isClient110: true);
        Check.True(!eligible.Disabled && !eligible.Growth && eligible.MinimumLevel == 105);
        Check.Throws<InvalidDataException>(() => LocalCargoTransportCatalog.ReadEquipment(100400002, optGrowthEquip, hash, isClient110: false));

        // Definition with 110CN [option level cost] in stone type 7 admitted in 110CN, rejected in 100-cap.
        const string def110 = """
            [stone type]
            7
            [cargo transport stone grade]
            101 105 1 106 110 1
            [/cargo transport stone grade]
            [cargo transport stone rarity weight]
            4 1
            [/cargo transport stone rarity weight]
            [cargo transport stone enable equip type]
            `[coat]`
            [/cargo transport stone enable equip type]
            [option level cost]
            110 1 0 0 0 2 0 0 0
            [/option level cost]
            [/stone type]
            """;
        var defs110 = LocalCargoTransportCatalog.ReadDefinitions(def110, hash, isClient110: true);
        Check.True(defs110.ContainsKey(7));
        var defs100 = LocalCargoTransportCatalog.ReadDefinitions(def110, hash, isClient110: false);
        Check.True(!defs100.ContainsKey(7));
        return Task.CompletedTask;
    }

    private static Task Lottery110CatalogExpansionAndZeroRegression()
    {
        const string rewardMatText = """
            [name]
            `110CN Material`
            [grade]
            1
            [rarity]
            2
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[trade]`
            [minimum level]
            1
            [stackable type]
            `[material]` 0
            [stack limit]
            1000
            """;

        const string lottery110Text = """
            [name]
            `110CN Expanded Pot`
            [grade]
            1
            [rarity]
            4
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [icon marks]
            `Item/IconMark.img` 508
            [stackable type]
            `[upgradable legacy]` 1
            [move wav]
            `BONE_TOUCH`
            [fix upgrade]
            0
            [fix upgrade]
            0
            [broadcast type]
            0
            [bidding start price]
            3000000
            [add price]
            0
            [confirm to use]
            `<20::Confirm>`
            [fatiguetime monthly delete]
            [set trade limit]
            [int data]
            900002 100 5
            [/int data]
            """;

        var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["stackable/900001.stk"] = lottery110Text,
            ["stackable/900002.stk"] = rewardMatText
        };
        var indices = new Dictionary<string, IReadOnlyDictionary<long, string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["stackable"] = new Dictionary<long, string>
            {
                [900001] = "stackable/900001.stk",
                [900002] = "stackable/900002.stk"
            },
            ["equipment"] = new Dictionary<long, string>()
        };

        // 110CN mode admits the pot and allows opening a stacked material reward (count=5).
        var catalog110 = new LocalPvfLotteryCatalog(new CommerceResourceTexts(texts, indices, ResourceBudgetPolicy.Client110));
        Check.Equal(1, catalog110.Prepare([900001u]));
        var def = catalog110.FindLottery(900001u);
        Check.True(def is not null);
        Check.Equal(5u, def!.Gift.RandomPools.Single().Entries.Single().Reward.Count);

        var (account, empty) = AvatarServiceTestSeed.Empty();
        var before = LocalAssetsRules.PlanGrant(account, empty, LocalGiftBoxRules.Grant(def.Gift.Template, 2, FixedNow));
        before = LocalItemRules.WithItems(before, LocalItemRules.All(before).Select(r => r with { InstanceId = Guid.NewGuid() }));
        ushort slot = LocalItemRules.All(before).Single().Slot;
        var plan = LocalLotteryRules.Plan(account, before, new LocalLotteryOpenCommand(1, slot), catalog110, FixedNow, _ => 0);
        Check.Equal(1u, LocalItemRules.All(plan.Assets).Single(r => r.Template.TemplateId == 900001u).Count);
        Check.Equal(5u, LocalItemRules.All(plan.Assets).Single(r => r.Template.TemplateId == 900002u).Count);

        // 100-cap default mode strictly rejects the exact same pot (zero regression).
        var catalog100 = new LocalPvfLotteryCatalog(new CommerceResourceTexts(texts, indices, ResourceBudgetPolicy.Default100));
        Check.Equal(0, catalog100.Prepare([900001u]));
        Check.True(catalog100.FindLottery(900001u) is null);
        Check.True(catalog100.Unavailable.ContainsKey(900001u));

        // 100-cap static helper contracts remain unchanged.
        Check.Throws<InvalidDataException>(() => LocalPvfLotteryCatalog.RequireDefaultBroadcast(new("[broadcast type]\n0\n")));
        Check.Throws<InvalidDataException>(() => LocalPvfLotteryCatalog.RequireDefaultFixedUpgrade(new("[fix upgrade]\n0\n[fix upgrade]\n0\n")));
        LocalPvfLotteryCatalog.RequireDefaultBroadcast(new("[broadcast type]\n0\n"), isClient110: true);
        LocalPvfLotteryCatalog.RequireDefaultFixedUpgrade(new("[fix upgrade]\n0\n[fix upgrade]\n0\n"), isClient110: true);
        return Task.CompletedTask;
    }

    private sealed record SeedCommand(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalChannelState Channel) : SessionCommand;

    private sealed record SeedOutcome(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalChannelState Channel) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => [Account, Assets, Channel];
    }

    private sealed class SeedableExecutor(ICommandExecutor inner) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is SeedCommand seed
                ? ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(seed.Account, seed.Assets, seed.Channel)))
                : inner.ExecuteAsync(command, context, token);
    }

    private sealed class SimpleTowns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town, ushort area) => false;
        public bool AllowsPosition(ushort town, ushort area, byte layer, ushort x, ushort y) => true;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte layer) => false;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte layer) => null;
    }

    private sealed class InMemoryCargoTransportStore(LocalAssetsSnapshot initial) : ILocalAssetsStore
    {
        private LocalAssetsSnapshot _current = initial;

        public void Reset(LocalAssetsSnapshot snapshot) => _current = snapshot;

        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account, CancellationToken token)
            => Task.FromResult(_current);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(
            LocalAccountSnapshot account, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => throw new NotSupportedException();

        public ValueTask<IPreparedLocalAssetsWrite> PrepareCargoTransportAsync(
            LocalAccountSnapshot account, LocalAssetsSnapshot before, LocalCargoTransportPlan plan, CancellationToken token)
        {
            LocalCargoTransportRules.ValidatePlan(account, before, plan);
            long nextRev = checked(before.Revision + 1);
            long nextAccRev = checked(before.AccountRevision + 1);
            var materialized = plan.Assets with
            {
                Revision = nextRev,
                AccountRevision = nextAccRev,
                Receipts = plan.Assets.Receipts.ToImmutableDictionary(
                    p => p.Key,
                    p => p.Value.Revision == 0 ? p.Value with { Revision = nextRev } : p.Value)
            };
            var nextAccount = LocalAssetsRules.ProposedGameplayAccount(account, before, plan.Character, materialized);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Write(this, nextAccount, materialized));
        }

        private sealed class Write(InMemoryCargoTransportStore store, LocalAccountSnapshot account, LocalAssetsSnapshot assets)
            : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount => account;
            public LocalAssetsSnapshot ProposedAssets => assets;
            public void Commit() => store._current = assets;
            public void Dispose() { }
        }
    }
}
