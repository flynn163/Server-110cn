using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110GrowthSupportTests
{
    private const string ValidHash = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
    private const uint CoinId = 490033894u;

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN GrowthSupport wire packets N1588/N1589/N2100(809B)/N2214(256B) and C681 16B/32B", WirePacketLayoutsAndAsymmetricAcks);
        yield return ("110CN GrowthSupport 851 GB18030 names, existing-character selection and one slot per type", BladeSlotsAndNames);
        yield return ("110CN GrowthSupport 851 legacy slot inference preserves claims and explicit normal selection", LegacyBladeSlotRecovery);
        yield return ("110CN GrowthSupport 368 designate, first-login box, level tiers, duplicate reject and full-bag mail", Levelup368FullLifecycle);
        yield return ("110CN GrowthSupport 851 weekly mission 21 accepts five committed C2012 feeds, excluding transfers and failures", WeeklyOptionGrowth);
        yield return ("110CN GrowthSupport 851 max-2 chars, Blade/regular slot rewards, fame/dungeon/trigger progress and daily/weekly reset", SongOfBlade851DualTrackAndProgress);
        yield return ("110CN GrowthSupport 851 character-list designate by DisplayIndex, N2100(3) ServerGroup=1/DisplayIndex and 368 auto-link", CharacterListDesignateByDisplayIndexAndN2100WireMapping);
        yield return ("110CN GrowthSupport 518 roadmap prerequisites, 490033894 coin debit, purchase limits and designated Blade double reward", Roadmap619PrereqAndCoinExchange);
        yield return ("110CN GrowthSupport 368 town entry auto-mails first-login + reached tiers once and suppresses repeat UI 0x978", ProjectEntry368AutoClaimFirstLoginAndSuppressRepeatPopup);
        yield return ("110CN GrowthSupport 368 WrapLevelUp auto-mails newly reached level tiers and pushes N1588/N1589/N99", WrapLevelUpAutoMailsNewlyReached368Tiers);
        yield return ("110CN Mode1/Mode3 8B pocket counts encode gold, avatars and hatched creatures (excluding eggs/expired)", Mode1AndMode3PocketCountsEncodeGoldAvatarsAndHatchedCreatures);
        yield return ("110CN GrowthSupport RosterSyncHandler emits N108/N1588/N2100(3) before N2 character list", RosterSyncFramesPrecedingCharacterListN2);
        yield return ("110CN GrowthSupport C5 event create (options[9]=1/2) auto-designates 368/851 before N2", EventCreateCharacterAutoDesignates368And851BeforeN2);
        yield return ("110CN GrowthSupport Ispins/Cloister/PreBakal/BakalRaid full-clear matching and half-clear guard", LegionPreBakalAndBakalRaidFullClearMatching);
        yield return ("110CN GrowthSupport real Script.pvf (368/851/518) and festival_catalog_110.json (2660/10011/131/368/851/518) probe", RealPvfAndFestivalCatalogProbe);
    }

    private static Task WirePacketLayoutsAndAsymmetricAcks()
    {
        // N1588 未指定 (-1) 与指定角色名
        byte[] n1588Empty = Client110GrowthSupportPackets.LevelupCharacterNotice1588(new(-1, 0, false, false, false, ""));
        Check.Equal(14, n1588Empty.Length);
        Check.Equal((byte)0, n1588Empty[0]);
        Check.Equal(-1, BinaryPrimitives.ReadInt32LittleEndian(n1588Empty.AsSpan(1, 4)));
        Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(n1588Empty.AsSpan(10, 4)));

        byte[] n1588Set = Client110GrowthSupportPackets.LevelupCharacterNotice1588(new(42, 110, true, true, false, "BladeHero"));
        Check.Equal(14 + 9, n1588Set.Length);
        Check.Equal(42, BinaryPrimitives.ReadInt32LittleEndian(n1588Set.AsSpan(1, 4)));
        Check.Equal((short)110, BinaryPrimitives.ReadInt16LittleEndian(n1588Set.AsSpan(5, 2)));
        Check.Equal((byte)1, n1588Set[7]);
        Check.Equal(9, BinaryPrimitives.ReadInt32LittleEndian(n1588Set.AsSpan(10, 4)));
        Check.Equal("BladeHero", Encoding.UTF8.GetString(n1588Set, 14, 9));

        // N1589 未启用 1B [0]，启用后含 2 档位
        byte[] n1589Off = Client110GrowthSupportPackets.LevelupInfoNotice1589(new(false, 0, [], false));
        Check.Equal(1, n1589Off.Length);
        Check.Equal((byte)0, n1589Off[0]);

        byte[] n1589On = Client110GrowthSupportPackets.LevelupInfoNotice1589(new(
            true, 110, [new(10, true, true), new(110, true, false)], FirstLoginClaimed: true));
        Check.Equal(1 + 2 + 1 + 2 * 5 + 1 + 4 + 1 + 1 + 32, n1589On.Length);
        Check.Equal((byte)1, n1589On[0]);
        Check.Equal((short)110, BinaryPrimitives.ReadInt16LittleEndian(n1589On.AsSpan(1, 2)));
        Check.Equal((byte)2, n1589On[3]);
        Check.Equal((short)10, BinaryPrimitives.ReadInt16LittleEndian(n1589On.AsSpan(4, 2)));
        Check.Equal((byte)1, n1589On[6]); // achieved
        Check.Equal((byte)1, n1589On[7]); // claimed

        // N2100 subType=3 (角色列表) 与 subType=0 (严格 809B)
        byte[] n2100Chars = Client110GrowthSupportPackets.SongOfBladeCharactersNotice2100(
            [new(1, 1001, false, "Priest"), new(1, 1002, true, "Slayer")]);
        Check.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(n2100Chars.AsSpan(0, 4)));
        Check.Equal((byte)2, n2100Chars[4]);
        Check.Equal((byte)1, n2100Chars[5]);
        Check.Equal(1001, BinaryPrimitives.ReadInt32LittleEndian(n2100Chars.AsSpan(6, 4)));
        Check.Equal((byte)0, n2100Chars[10]);

        var slots = new Dictionary<int, Client110SongOfBladeMissionSlot>
        {
            [0] = new(35000, 1),
            [23] = new(4, 0)
        };
        byte[] n2100Prog = Client110GrowthSupportPackets.SongOfBladeProgressNotice2100(5, slots, completedFlag: true);
        Check.Equal(809, n2100Prog.Length);
        Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(n2100Prog.AsSpan(0, 4)));
        Check.Equal(5, BinaryPrimitives.ReadInt32LittleEndian(n2100Prog.AsSpan(4, 4)));
        Check.Equal(35000, BinaryPrimitives.ReadInt32LittleEndian(n2100Prog.AsSpan(8, 4)));
        Check.Equal((byte)1, n2100Prog[12]);
        Check.Equal(4, BinaryPrimitives.ReadInt32LittleEndian(n2100Prog.AsSpan(8 + 23 * 8, 4)));
        Check.Equal((byte)1, n2100Prog[808]);

        // N2214 严格 256B
        byte[] n2214 = Client110GrowthSupportPackets.NewRoadmapInfoNotice2214(new Dictionary<int, int> { [0] = 1, [30] = 3 });
        Check.Equal(256, n2214.Length);
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(n2214.AsSpan(0, 4)));
        Check.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(n2214.AsSpan(30 * 4, 4)));

        // C681 兼容 16B 与 32B (851 指定角色 5*I32=20B 对齐 32B)
        byte[] c681Padded = new byte[32];
        BinaryPrimitives.WriteInt32LittleEndian(c681Padded.AsSpan(0, 4), 851);
        BinaryPrimitives.WriteInt32LittleEndian(c681Padded.AsSpan(4, 4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(c681Padded.AsSpan(8, 4), 1001);
        BinaryPrimitives.WriteInt32LittleEndian(c681Padded.AsSpan(12, 4), 0);
        BinaryPrimitives.WriteInt32LittleEndian(c681Padded.AsSpan(16, 4), 1);
        var req681 = Client110AttendanceEventPackets.ReadEventSpecialReward681(c681Padded);
        Check.Equal(851, req681.EventId);
        Check.Equal(1, req681.Param0);
        Check.Equal(1001, req681.Param1);
        Check.Equal(0, req681.Param2);
        Check.Equal(1, req681.Param3);

        // 非对称 ACK 红线：ACK680 (45B/7B), ACK681 (45B/47B)
        Check.Equal(45, Client110FestivalItemsPackets.EventRewardAccepted45(851, [1]).Length);
        Check.Equal(7, Client110FestivalItemsPackets.EventRewardRejected7(851, 0).Length);
        Check.Equal(45, Client110AttendanceEventPackets.EventSpecialReward681Accepted45(368, [1001]).Length);
        Check.Equal(47, Client110AttendanceEventPackets.EventSpecialReward681Rejected47(368).Length);

        return Task.CompletedTask;
    }

    private static async Task BladeSlotsAndNames()
    {
        var now = DateTimeOffset.UnixEpoch;
        var (actor, assets, templates) = BuildSampleActor(110, 0, 0x33);
        var catalog = BuildSampleCatalog();
        var store = new InMemoryClient110GrowthSupportStore();
        var festival = LoadTestFestivalCatalog();
        await using var session = new GameSession(16, new TestGrowthSupportSessionExecutor(store, catalog, templates, () => now));
        var slayer = actor.Selected! with { Id = 19, Name = "剑心归来" };
        var priest = slayer with { Id = 20, Name = "天使", Job = 13 };
        var second = slayer with { Id = 21, Name = "第二剑" };
        var account = actor with
        {
            OwnerGuid = session.Id, Epoch = Math.Max(1L, actor.Epoch), Phase = LocalEntryPhase.CharacterList,
            Characters = [slayer, priest, second], Selected = null
        };
        await session.SubmitAsync(new SeedSnapshotCommand(account, assets), default);
        var frames = new List<WirePacket>();
        var ctx = new RouteContext(session,
            (raw, _) => { frames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        ushort seq = 0;
        async Task Designate(int index, int slot, bool accepted)
        {
            frames.Clear();
            var body = new PacketWriter(20).I32(851).I32(1).I32(index).I32(0).I32(slot).Bytes();
            Check.Throws<ProtocolException>(() => Client110AttendanceEventPackets.ReadEventSpecialReward681(body[..16]));
            var req = Client110AttendanceEventPackets.ReadEventSpecialReward681(body);
            await Client110GrowthSupportModule.HandleEventSpecialReward681Async(req, ++seq, ctx, catalog, festival, () => now, default);
            var ack = frames.Single(f => f.Class == 1 && f.Opcode == 681);
            Check.Equal(accepted ? 45 : 47, ack.Body.Length);
            Check.Equal(accepted ? (byte)1 : (byte)0, ack.Body[0]);
        }

        await Designate(1, 1, false); // 非利剑职业
        await Designate(0, 2, false);
        await Designate(19, 1, false); // 不能把数据库 ID 当作下标
        await Designate(0, 1, true);
        var list = frames.Single(f => f.Class == 0 && f.Opcode == 2100).Body;
        Check.Equal((byte)1, list[10]);
        byte[] expected = LocalEntryPackets.EncodeCharacterName(slayer.Name);
        Check.Equal(8, expected.Length);
        Check.Equal(expected.Length, BinaryPrimitives.ReadInt32LittleEndian(list.AsSpan(11)));
        Check.True(list.AsSpan(15).SequenceEqual(expected));
        var level = Client110GrowthSupportPackets.LevelupCharacterNotice1588(new(19, 110, true, false, false, slayer.Name));
        Check.True(level.AsSpan(14).SequenceEqual(expected));
        string prefix = new string('A', 27);
        var bounded = Client110GrowthSupportPackets.SongOfBladeCharactersNotice2100([new(1, 0, true, prefix + "剑")]);
        Check.True(bounded.AsSpan(15).SequenceEqual(Encoding.ASCII.GetBytes(prefix)));

        await Designate(0, 1, true); // 重发幂等
        await Designate(0, 0, false);
        await Designate(2, 1, false);
        await Designate(1, 0, true);
        var saved = (await store.ReadClient110GrowthSupportAsync(account, default))!;
        Check.Equal(2, saved.SongOfBlade851.Characters.Length);
        Check.True(saved.SongOfBlade851.FindCharacter(priest.Id)!.IsBlade == false);
        Check.Equal(19u, saved.Levelup368.DesignatedCharacterId);
    }

    private static Task LegacyBladeSlotRecovery()
    {
        var now = DateTimeOffset.UnixEpoch;
        var (actor, _, templates) = BuildSampleActor(110, 0, 0x33);
        var sword = actor.Selected! with { Id = 19, Name = "新名字" };
        var knight = sword with
        {
            Id = 20, Name = "暗影", Job = 9,
            Gameplay = sword.Gameplay with { Progression = sword.Gameplay.Progression with { GrowType = 0x30 } }
        };
        var roster = actor with { Phase = LocalEntryPhase.CharacterList, Selected = null, Characters = [sword, knight] };
        var catalog = BuildSampleCatalog();
        var old = System.Text.Json.JsonSerializer.Deserialize<Client110GrowthSupportState>("""
            {"Levelup368":{"DesignatedCharacterId":19,"FirstLoginClaimed":true},
             "SongOfBlade851":{"Characters":[{"SlotIndex":0,"CharacterId":19,"IsBuffer":false,"CharacterName":"旧名字"}],
              "ProgressByCharacter":{"19":{"MissionProgress":{"1":1},"ClaimedMissions":[0,2,14]}}},
             "Roadmap619":{"BoughtCounts":{"1":1}},"OperationSequence":35}
            """)!;
        Client110GrowthSupportState Apply(Client110GrowthSupportState? state, int index = -1, int slot = 0)
            => Client110GrowthSupportRules.Plan(roster, null, state,
                new Client110GrowthSupportCommand(1, index < 0 ? Client110GrowthSupportOperation.Sync
                    : Client110GrowthSupportOperation.SongOfBlade851Designate, index, slot), catalog, templates, now).Next;

        var migrated = Apply(old);
        var row = migrated.SongOfBlade851.Characters.Single();
        Check.True(row.IsBlade == true);
        Check.Equal("新名字", row.CharacterName);
        Check.Equal(1, migrated.SongOfBlade851.GetProgress(19).GetProgress(1));
        Check.True(migrated.SongOfBlade851.GetProgress(19).ClaimedMissions.SequenceEqual(new[] { 0, 2, 14 }));
        Check.True(migrated.Levelup368.FirstLoginClaimed);
        Check.Equal(1, migrated.Roadmap619.GetBoughtCount(1));
        var saved = System.Text.Json.JsonSerializer.Deserialize<Client110GrowthSupportState>(
            System.Text.Json.JsonSerializer.Serialize(migrated))!;
        Check.True(Client110GrowthSupportRules.SameState(migrated, Apply(saved)));
        var moved = Client110GrowthSupportModule.ToSongOfBladeCharacters2100(saved, roster with { Characters = [knight, sword] });
        Check.True(moved.Single().IsBlade);
        Check.Equal(1, moved.Single().CharacterId);
        Check.Equal(sword.Name, moved.Single().CharacterName);
        Check.True(Apply(migrated, 1, 0).SongOfBlade851.FindCharacter(20)!.IsBlade == false);
        var both = old with { SongOfBlade851 = old.SongOfBlade851 with
            { Characters = old.SongOfBlade851.Characters.Add(new(1, 20, knight.Name)) } };
        Check.True(Apply(both).SongOfBlade851.FindCharacter(20)!.IsBlade == false);
        var priest = sword with { Job = 13 };
        var mixed = Client110GrowthSupportRules.Plan(roster with { Characters = [knight, priest] }, null, both,
            new Client110GrowthSupportCommand(1, Client110GrowthSupportOperation.Sync), catalog, templates, now).Next;
        Check.True(mixed.SongOfBlade851.FindCharacter(19)!.IsBlade == false);
        Check.True(mixed.SongOfBlade851.FindCharacter(20)!.IsBlade == true);

        // 符合职业条件也允许主动选一般栏，读档后不能再次按职业推断。
        var normal = Apply(null, 0, 0);
        var reloaded = System.Text.Json.JsonSerializer.Deserialize<Client110GrowthSupportState>(
            System.Text.Json.JsonSerializer.Serialize(normal))!;
        Check.True(Apply(reloaded).SongOfBlade851.FindCharacter(19)!.IsBlade == false);
        Check.Throws<InvalidDataException>(() => Apply(reloaded, 1, 0));
        Check.True(Apply(reloaded, 1, 1).SongOfBlade851.FindCharacter(20)!.IsBlade == true);
        return Task.CompletedTask;
    }

    private static Task Levelup368FullLifecycle()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.FromHours(8));
        var (account, assets, templates) = BuildSampleActor(level: 50, job: 0, growType: 1);
        var rosterAccount = account with { Phase = LocalEntryPhase.CharacterList, Selected = null };
        var catalog = BuildSampleCatalog();

        // 1. 选角界面指定角色（无选中角色时仅落库指定关系，不立即发邮）
        var designate = Client110GrowthSupportRules.Plan(
            rosterAccount, null, null,
            new Client110GrowthSupportCommand(1, Client110GrowthSupportOperation.Levelup368Designate, Arg0: account.Selected!.Id),
            catalog, templates, now);
        Check.Equal((uint)account.Selected!.Id, designate.Next.Levelup368.DesignatedCharacterId);
        Check.True(!designate.MailDelivered);

        // 2. 领取首登指定礼盒 -> 368 统一直发邮件箱（不占背包）
        var first = Client110GrowthSupportRules.Plan(
            account, assets, designate.Next,
            new Client110GrowthSupportCommand(2, Client110GrowthSupportOperation.Levelup368ClaimFirstLogin),
            catalog, templates, now);
        Check.True(first.Next.Levelup368.FirstLoginClaimed);
        Check.True(!first.AssetsChanged, "Event 368 rewards must deliver directly to mailbox");
        Check.True(first.MailDelivered);
        Check.True(first.Character!.Gameplay.Mailbox.Mails.Any(m => m.Attachments.Any(a => a.Asset.Template.TemplateId == 490033767u && a.Asset.Count == 1)));

        // 重复领取首登礼盒必须拒绝
        var accAfterFirst = account with { Selected = first.Character, Characters = [first.Character!] };
        Check.Throws<InvalidDataException>(() => Client110GrowthSupportRules.Plan(
            accAfterFirst, assets, first.Next,
            new Client110GrowthSupportCommand(3, Client110GrowthSupportOperation.Levelup368ClaimFirstLogin),
            catalog, templates, now));

        // 3. 领取已达成的 Lv.50 礼盒 -> 直发邮件箱
        var lv50 = Client110GrowthSupportRules.Plan(
            accAfterFirst, assets, first.Next,
            new Client110GrowthSupportCommand(4, Client110GrowthSupportOperation.Levelup368ClaimLevel, Arg0: 50),
            catalog, templates, now);
        Check.True(lv50.Next.Levelup368.ClaimedLevels.Contains((short)50));
        Check.True(lv50.MailDelivered);
        Check.True(lv50.Character!.Gameplay.Mailbox.Mails.Any(m => m.Attachments.Any(a => a.Asset.Template.TemplateId == 490033776u)));

        // 4. 未达 Lv.110 拒绝
        var accAfterLv50 = account with { Selected = lv50.Character, Characters = [lv50.Character!] };
        Check.Throws<InvalidDataException>(() => Client110GrowthSupportRules.Plan(
            accAfterLv50, assets, lv50.Next,
            new Client110GrowthSupportCommand(5, Client110GrowthSupportOperation.Levelup368ClaimLevel, Arg0: 110),
            catalog, templates, now));

        // 5. 升到 Lv.110 且背包占满 -> Sync 自动补发 Lv.110 礼盒直达邮件箱，且二次 Sync 幂等防重
        var ch110 = lv50.Character! with { Level = 110 };
        var acc110 = account with { Selected = ch110, Characters = [ch110] };
        var fullBagAssets = FillOrdinaryConsumableSlots(acc110, assets, now);
        var lv110Mail = Client110GrowthSupportRules.Plan(
            acc110, fullBagAssets, lv50.Next,
            new Client110GrowthSupportCommand(6, Client110GrowthSupportOperation.Sync, AutoClaimFirstLogin368: true),
            catalog, templates, now);
        Check.True(lv110Mail.Next.Levelup368.ClaimedLevels.Contains((short)110));
        Check.True(lv110Mail.MailDelivered, "Sync must auto-deliver newly reached 368 level tiers to mailbox");
        Check.True(lv110Mail.Character!.Gameplay.Mailbox.Mails.Any(m => m.Attachments.Any(a => a.Asset.Template.TemplateId == 490033794u)));

        var accAfter110 = acc110 with { Selected = lv110Mail.Character, Characters = [lv110Mail.Character!] };
        var replay = Client110GrowthSupportRules.Plan(
            accAfter110, fullBagAssets, lv110Mail.Next,
            new Client110GrowthSupportCommand(7, Client110GrowthSupportOperation.Sync, AutoClaimFirstLogin368: true),
            catalog, templates, now);
        Check.True(!replay.MailDelivered, "Repeated Sync must not duplicate 368 level reward mails");

        return Task.CompletedTask;
    }

    private static async Task WeeklyOptionGrowth()
    {
        const int mission = 21;
        const uint reward = 490033897, coat = 10510001, other = 10510002;
        var now = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.FromHours(8));
        var sample = BuildSampleCatalog();
        var catalog = sample with
        {
            Levelup368 = null,
            SongOfBlade851 = sample.SongOfBlade851! with
            {
                Missions = [new(mission, 3, "growth random option", [], 5, new(reward, 1), new(reward, 1), "进行装备属性等级成长")]
            },
            RewardTemplates = sample.RewardTemplates.Add(reward, MakeStackableTemplate(reward))
        };
        var support = new InMemoryClient110GrowthSupportStore();
        var next = new TestGrowthSupportSessionExecutor(support, catalog, new StubItemTemplates(), () => now);
        var store = new Client110ItemsAndGrowthTests.InMemoryGrowthStore();
        var executor = new LocalClient110GrowthExecutor(store, new Client110ItemsAndGrowthTests.StubGrowthCatalog(), next,
            clock: () => now.ToUnixTimeSeconds(), seedGenerator: () => 777);
        await using var session = new GameSession(64, executor);
        var worn = Client110ItemsAndGrowthTests.MakeEquipment(3, 14, coat, 14, 105, new(5000, 101, 102, 103, 104));
        var materials = Enumerable.Range(9, 7).Select(slot => Client110ItemsAndGrowthTests.MakeEquipment(
            0, (ushort)slot, slot is 10 or 11 ? other : coat, 14, 105, new(slot == 11 ? 100000UL : 10000UL, 101, 102, 103, 104)));
        var (account, assets) = Client110ItemsAndGrowthTests.BuildTownSessionState(session.Id,
            [worn, .. materials, Client110ItemsAndGrowthTests.MakeStackable(65, 3600001, 1), .. Client110ItemsAndGrowthTests.OptionFees()],
            gold: 5000000);
        store.Seed(account, assets);
        await session.SubmitAsync(new SeedSnapshotCommand(account, assets), default);
        ushort id = account.Selected!.Id;
        async Task<Client110GrowthSupportOutcome> Submit(ushort seq, Client110GrowthSupportOperation op, int arg)
            => (Client110GrowthSupportOutcome)(await session.SubmitAsync(new Client110GrowthSupportCommand(seq, op, Arg0: arg), default)).Outcome!;
        Check.True((await Submit(1, Client110GrowthSupportOperation.SongOfBlade851Designate, 0)).Accepted);
        var sent = new List<WirePacket>();
        var ctx = new RouteContext(session,
            (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        const ushort op = Client110GrowthPackets.OptionGrowthOpcode;
        var handler = Client110GrowthSupportModule.WrapGameplayAction(
            Client110GrowthModule.BuildCommandHandlers()[op], catalog, LoadTestFestivalCatalog(), () => now);
        async Task Feed(ushort seq, ushort slot, int expected, bool accepted = true)
        {
            sent.Clear();
            bool transfer = slot == 11;
            var body = new PacketWriter(37).Raw(new byte[13]).U8(3).U16(14).U32(coat)
                .U16(slot).U32(slot is 10 or 11 ? other : coat).U8(transfer ? (byte)2 : (byte)0)
                .U16(slot == 10 ? (ushort)65 : (ushort)0).U32(0).U32(transfer ? 1u : 0u).Bytes();
            var result = await handler.HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer,
                1, op, seq, false, body, body), ctx, default);
            Check.Equal(accepted ? "Client110OptionGrowthSucceeded" : "Client110OptionGrowthRejected", result.Outcome);
            var state = await support.ReadClient110GrowthSupportAsync(account, default);
            Check.Equal(expected, state!.SongOfBlade851.GetProgress(id).GetProgress(mission));
            var notices = sent.Where(f => f.Class == 0 && f.Opcode == Client110GrowthSupportPackets.SongOfBladeInfoNoticeOpcode).ToArray();
            if (!accepted || transfer) Check.Equal(0, notices.Length);
            else Check.Equal(expected, BinaryPrimitives.ReadInt32LittleEndian(notices.Single().Body.AsSpan(8 + mission * 8)));
        }
        await Feed(2, 9, 1);
        await Feed(3, 9, 1, accepted: false); // consumed material
        await Feed(4, 10, 2); // perfect ticket
        await Feed(5, 11, 2); // transfer
        store.FailNextCommit = true;
        await Feed(6, 12, 2, accepted: false);
        await Feed(7, 12, 3);
        await Feed(8, 13, 4);
        const Client110GrowthSupportOperation claim = Client110GrowthSupportOperation.SongOfBlade851ClaimMission;
        Check.True(!(await Submit(9, claim, mission)).Accepted);
        await Feed(10, 14, 5);
        await Feed(11, 15, 5);
        var paid = await Submit(12, claim, mission);
        Check.True(paid.Accepted, paid.Reason ?? "Weekly growth reward rejected");
        Check.True(paid.State.SongOfBlade851.GetProgress(id).IsClaimed(mission));
        Check.Equal(1u, paid.Assets!.Items.Single(i => i.Template.TemplateId == reward).Count);
        Check.True(!(await Submit(13, claim, mission)).Accepted);
        Check.Equal(1u, session.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single(i => i.Template.TemplateId == reward).Count);
    }

    private static Task SongOfBlade851DualTrackAndProgress()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.FromHours(8));
        var (baseAcc, assets, templates) = BuildSampleActor(level: 110, job: 0, growType: 1);
        var dpsChar = baseAcc.Selected! with { Id = 1, Name = "DpsSlayer" };
        var bufferChar = baseAcc.Selected! with
        {
            Id = 102,
            Name = "BufferPriest",
            Job = 4,
            Gameplay = baseAcc.Selected.Gameplay with { Progression = baseAcc.Selected.Gameplay.Progression with { GrowType = 1 } }
        };
        var thirdChar = baseAcc.Selected! with { Id = 103, Name = "ThirdChar" };
        var accDps = baseAcc with { Characters = [dpsChar, bufferChar, thirdChar], Selected = dpsChar };
        var assetsDps = assets with { CharacterId = dpsChar.Id };
        var assetsBuf = assets with { CharacterId = bufferChar.Id };
        var catalog = BuildSampleCatalog();

        // 1. 指定第 1 名角色（输出）与第 2 名角色（奶爸）
        var d1 = Client110GrowthSupportRules.Plan(
            accDps, assetsDps, null,
            new Client110GrowthSupportCommand(1, Client110GrowthSupportOperation.SongOfBlade851Designate, Arg0: 0, Arg1: 1, CurrentFame: 35000),
            catalog, templates, now);
        Check.Equal(1, d1.Next.SongOfBlade851.Characters.Length);
        Check.True(d1.Next.SongOfBlade851.Characters[0].IsBlade == true);
        // 名望自动同步 + 每日登录自动达标
        var dpsProg = d1.Next.SongOfBlade851.GetProgress(dpsChar.Id);
        Check.Equal(1, dpsProg.GetProgress(0));  // achieved fame value 30000 -> goal 1
        Check.Equal(1, dpsProg.GetProgress(10)); // daily login -> goal 1

        var d2 = Client110GrowthSupportRules.Plan(
            accDps, assetsDps, d1.Next,
            new Client110GrowthSupportCommand(2, Client110GrowthSupportOperation.SongOfBlade851Designate, Arg0: 1),
            catalog, templates, now);
        Check.Equal(2, d2.Next.SongOfBlade851.Characters.Length);
        Check.True(d2.Next.SongOfBlade851.Characters[1].IsBlade == false);
        Check.Equal(102u, d2.Next.SongOfBlade851.Characters[1].CharacterId);

        // 指定第 3 名角色必须拒绝
        Check.Throws<InvalidDataException>(() => Client110GrowthSupportRules.Plan(
            accDps, assetsDps, d2.Next,
            new Client110GrowthSupportCommand(3, Client110GrowthSupportOperation.SongOfBlade851Designate, Arg0: 2),
            catalog, templates, now));

        // 2. 利剑角色领取名望任务 -> 发专属奖励 490033852
        var claimDps = Client110GrowthSupportRules.Plan(
            accDps, assetsDps, d2.Next,
            new Client110GrowthSupportCommand(4, Client110GrowthSupportOperation.SongOfBlade851ClaimMission, Arg0: 0, CurrentFame: 35000),
            catalog, templates, now);
        Check.True(claimDps.Assets!.Items.Any(i => i.Template.TemplateId == 490033852u));
        Check.True(claimDps.Next.SongOfBlade851.GetProgress(dpsChar.Id).IsClaimed(0));

        // 3. 奶爸指定为一般角色 -> 发一般奖励 490033851
        var accBuf = accDps with { Selected = bufferChar };
        var claimBuf = Client110GrowthSupportRules.Plan(
            accBuf, assetsBuf, claimDps.Next,
            new Client110GrowthSupportCommand(5, Client110GrowthSupportOperation.SongOfBlade851ClaimMission, Arg0: 0, CurrentFame: 35000),
            catalog, templates, now);
        Check.True(claimBuf.Assets!.Items.Any(i => i.Template.TemplateId == 490033851u));

        // 4. 副本通关（伊斯大陆全通 100003223）+ 魔法书融合触发 + 在线时长推进
        var dung = Client110GrowthSupportRules.Plan(
            accDps, assetsDps, claimBuf.Next,
            new Client110GrowthSupportCommand(6, Client110GrowthSupportOperation.SongOfBlade851GameplayProgress,
                AddOnlineSeconds: 1800, CurrentFame: 35000, ProgressKind: Client110GrowthProgressKind.DungeonClear, ProgressTargetId: 100003223u, ProgressDelta: 1),
            catalog, templates, now);
        var pAfterDung = dung.Next.SongOfBlade851.GetProgress(dpsChar.Id);
        Check.Equal(1, pAfterDung.GetProgress(1));     // clear ispins
        Check.Equal(1800, pAfterDung.GetProgress(20)); // weekly play time 1800 sec

        var trigger = Client110GrowthSupportRules.Plan(
            accDps, assetsDps, dung.Next,
            new Client110GrowthSupportCommand(7, Client110GrowthSupportOperation.SongOfBlade851ClientTrigger, Arg0: 16),
            catalog, templates, now);
        Check.Equal(1, trigger.Next.SongOfBlade851.GetProgress(dpsChar.Id).GetProgress(2)); // open magical book amalgamation tab

        // 5. 领取每日登录任务，次日 06:00 后自动重置每日任务，但不清空核心任务
        var claimDaily = Client110GrowthSupportRules.Plan(
            accDps, assetsDps, trigger.Next,
            new Client110GrowthSupportCommand(8, Client110GrowthSupportOperation.SongOfBlade851ClaimMission, Arg0: 10, CurrentFame: 35000),
            catalog, templates, now);
        Check.True(claimDaily.Next.SongOfBlade851.GetProgress(dpsChar.Id).IsClaimed(10));

        var nextDay = now.AddDays(1);
        var afterDailyReset = Client110GrowthSupportRules.NormalizeForCharacter(claimDaily.Next, dpsChar, catalog, nextDay, 35000);
        var resetProg = afterDailyReset.SongOfBlade851.GetProgress(dpsChar.Id);
        Check.True(resetProg.IsClaimed(0), "Core mission must survive daily reset");
        Check.True(!resetProg.IsClaimed(10), "Daily mission must reset next day after 06:00");
        Check.Equal(1, resetProg.GetProgress(10));

        return Task.CompletedTask;
    }

    private static Task CharacterListDesignateByDisplayIndexAndN2100WireMapping()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.FromHours(8));
        var (baseAcc, assets, templates) = BuildSampleActor(level: 110, job: 0, growType: 1);
        var char0 = baseAcc.Selected! with { Id = 19, StorageSlot = 0, Name = "Saber" };
        var char1 = baseAcc.Selected! with { Id = 21, StorageSlot = 1, Name = "Vagabond" };
        var char2 = baseAcc.Selected! with
        {
            Id = 9,
            StorageSlot = 2,
            Name = "Seraph",
            Job = 13,
            Gameplay = baseAcc.Selected.Gameplay with { Progression = baseAcc.Selected.Gameplay.Progression with { GrowType = 1 } }
        };
        var rosterAccount = baseAcc with
        {
            Phase = LocalEntryPhase.CharacterList,
            Characters = [char0, char1, char2],
            Selected = null
        };
        var catalog = BuildSampleCatalog();

        // 1. 选角界面 (Selected == null) 按 DisplayIndex=0 指定利剑角色 (id=19)
        var d0 = Client110GrowthSupportRules.Plan(
            rosterAccount, null, null,
            new Client110GrowthSupportCommand(1, Client110GrowthSupportOperation.SongOfBlade851Designate, Arg0: 0, Arg1: 1),
            catalog, templates, now);
        Check.Equal(1, d0.Next.SongOfBlade851.Characters.Length);
        Check.Equal(19u, d0.Next.SongOfBlade851.Characters[0].CharacterId);
        Check.True(d0.Next.SongOfBlade851.Characters[0].IsBlade == true);
        // 368 双开自动联动绑定首个指定角色
        Check.Equal(19u, d0.Next.Levelup368.DesignatedCharacterId);
        Check.Equal("Saber", d0.Next.Levelup368.DesignatedCharacterName);

        // 2. 选角界面再按 DisplayIndex=2 指定一般活动角色 (奶妈 id=9)，不覆盖 368 首位角色
        var d2 = Client110GrowthSupportRules.Plan(
            rosterAccount, null, d0.Next,
            new Client110GrowthSupportCommand(2, Client110GrowthSupportOperation.SongOfBlade851Designate, Arg0: 2, Arg1: 0),
            catalog, templates, now);
        Check.Equal(2, d2.Next.SongOfBlade851.Characters.Length);
        Check.Equal(9u, d2.Next.SongOfBlade851.Characters[1].CharacterId);
        Check.True(d2.Next.SongOfBlade851.Characters[1].IsBlade == false);
        Check.Equal(19u, d2.Next.Levelup368.DesignatedCharacterId);

        // 3. 验证 N2100(subType=3) 映射：byte[0] = DefaultServerGroup (1)，I32 = DisplayIndex (0 与 2)
        var entries = Client110GrowthSupportModule.ToSongOfBladeCharacters2100(d2.Next, rosterAccount);
        Check.Equal(2, entries.Length);
        Check.Equal(Client110ChannelDirectoryPackets.DefaultServerGroup, entries[0].SlotIndex);
        Check.Equal(0, entries[0].CharacterId);
        Check.Equal("Saber", entries[0].CharacterName);
        Check.Equal(Client110ChannelDirectoryPackets.DefaultServerGroup, entries[1].SlotIndex);
        Check.Equal(2, entries[1].CharacterId);
        Check.True(entries[0].IsBlade && !entries[1].IsBlade);
        Check.Equal("Seraph", entries[1].CharacterName);

        // 角色删号重排后（删除 char1），char2 变为 DisplayIndex=1，N2100(3) 自动反映新下标
        var afterDelete = rosterAccount with { Characters = [char0, char2] };
        var entriesAfterDelete = Client110GrowthSupportModule.ToSongOfBladeCharacters2100(d2.Next, afterDelete);
        Check.Equal(2, entriesAfterDelete.Length);
        Check.Equal(0, entriesAfterDelete[0].CharacterId);
        Check.Equal(1, entriesAfterDelete[1].CharacterId);

        // 4. 选角进城后：同步名望与每日登录 -> 851 领奖 + 368 首登礼盒 490033767 全部可正常发放
        var townAccount = rosterAccount with { Phase = LocalEntryPhase.TownReady, Selected = char0 };
        var townAssets = assets with { CharacterId = char0.Id };
        var claim851 = Client110GrowthSupportRules.Plan(
            townAccount, townAssets, d2.Next,
            new Client110GrowthSupportCommand(3, Client110GrowthSupportOperation.SongOfBlade851ClaimMission, Arg0: 0, CurrentFame: 35000),
            catalog, templates, now);
        Check.True(claim851.AssetsChanged);
        Check.True(claim851.Assets!.Items.Any(i => i.Template.TemplateId == 490033852u));

        var claim368First = Client110GrowthSupportRules.Plan(
            townAccount, Materialize(claim851.Assets!), claim851.Next,
            new Client110GrowthSupportCommand(4, Client110GrowthSupportOperation.Levelup368ClaimFirstLogin),
            catalog, templates, now);
        Check.True(claim368First.Next.Levelup368.FirstLoginClaimed);
        Check.True(claim368First.MailDelivered);
        Check.True(claim368First.Character!.Gameplay.Mailbox.Mails.Any(m => m.Attachments.Any(a => a.Asset.Template.TemplateId == 490033767u)));

        return Task.CompletedTask;
    }

    private static Task Roadmap619PrereqAndCoinExchange()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.FromHours(8));
        var (account, assets, templates) = BuildSampleActor(level: 110, job: 0, growType: 1);
        var catalog = BuildSampleCatalog();

        // 给角色 250 个利剑出鞘硬币 490033894
        var coinTpl = MakeStackableTemplate(CoinId);
        var withCoins = Materialize(LocalAssetMutations.PlanGrant(account, assets, [LocalGiftBoxRules.Grant(coinTpl, 250, now)]));

        // 未买前置节点 0 时，直接买节点 1 必须拒绝
        Check.Throws<InvalidDataException>(() => Client110GrowthSupportRules.Plan(
            account, withCoins, null,
            new Client110GrowthSupportCommand(1, Client110GrowthSupportOperation.Roadmap619Buy, Arg0: 1),
            catalog, templates, now));

        // 买节点 0（消耗 100 硬币，得奖励 490033900 x 1）
        var buy0 = Client110GrowthSupportRules.Plan(
            account, withCoins, null,
            new Client110GrowthSupportCommand(2, Client110GrowthSupportOperation.Roadmap619Buy, Arg0: 0),
            catalog, templates, now);
        Check.Equal(1, buy0.Next.Roadmap619.GetBoughtCount(0));
        Check.Equal(150u, buy0.Assets!.Items.Single(i => i.Template.TemplateId == CoinId).Count);
        Check.Equal(1u, buy0.Assets!.Items.Single(i => i.Template.TemplateId == 490033900u).Count);

        // 超过上限 (limit=1) 再次购买节点 0 拒绝
        Check.Throws<InvalidDataException>(() => Client110GrowthSupportRules.Plan(
            account, Materialize(buy0.Assets!), buy0.Next,
            new Client110GrowthSupportCommand(3, Client110GrowthSupportOperation.Roadmap619Buy, Arg0: 0),
            catalog, templates, now));

        // 只有实际指定为利剑角色才能获得专属双倍，职业符合但未指定时仍是普通数量。
        var ordinary = Client110GrowthSupportRules.Plan(
            account, Materialize(buy0.Assets!), buy0.Next,
            new Client110GrowthSupportCommand(4, Client110GrowthSupportOperation.Roadmap619Buy, Arg0: 1),
            catalog, templates, now);
        Check.Equal(1u, ordinary.Assets!.Items.Single(i => i.Template.TemplateId == 490033901u).Count);
        var blade = Client110GrowthSupportRules.Plan(
            account with { Selected = null, Phase = LocalEntryPhase.CharacterList }, null, buy0.Next,
            new Client110GrowthSupportCommand(5, Client110GrowthSupportOperation.SongOfBlade851Designate, Arg0: 0, Arg1: 1),
            catalog, templates, now);
        var buy1 = Client110GrowthSupportRules.Plan(
            account, Materialize(buy0.Assets!), blade.Next,
            new Client110GrowthSupportCommand(4, Client110GrowthSupportOperation.Roadmap619Buy, Arg0: 1),
            catalog, templates, now);
        Check.Equal(1, buy1.Next.Roadmap619.GetBoughtCount(1));
        Check.Equal(50u, buy1.Assets!.Items.Single(i => i.Template.TemplateId == CoinId).Count);
        Check.Equal(2u, buy1.Assets!.Items.Single(i => i.Template.TemplateId == 490033901u).Count);

        // 硬币不足（剩余 50 < 100）购买节点 2 拒绝
        Check.Throws<InvalidDataException>(() => Client110GrowthSupportRules.Plan(
            account, Materialize(buy1.Assets!), buy1.Next,
            new Client110GrowthSupportCommand(5, Client110GrowthSupportOperation.Roadmap619Buy, Arg0: 2),
            catalog, templates, now));

        return Task.CompletedTask;
    }

    private static async Task ProjectEntry368AutoClaimFirstLoginAndSuppressRepeatPopup()
    {
        var now = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.FromHours(8));
        var (baseAccount, baseAssets, templates) = BuildSampleActor(level: 50, job: 0, growType: 1);
        var catalog = BuildSampleCatalog();
        var festival = LoadTestFestivalCatalog();

        var growthStore = new InMemoryClient110GrowthSupportStore();
        var executor = new TestGrowthSupportSessionExecutor(growthStore, catalog, templates, () => now);
        await using var session = new GameSession(16, executor);

        long epoch = Math.Max(1L, baseAccount.Epoch);
        var readyChar = baseAccount.Selected! with
        {
            Gameplay = baseAccount.Selected.Gameplay with { Initialized = true }
        };
        var rosterAccount = baseAccount with
        {
            OwnerGuid = session.Id,
            Epoch = epoch,
            Phase = LocalEntryPhase.CharacterList,
            Characters = [readyChar],
            Selected = null
        };
        var ownedAccount = rosterAccount with
        {
            Phase = LocalEntryPhase.TownReady,
            Selected = readyChar
        };
        var ownedAssets = baseAssets with
        {
            Owner = session.Id,
            Epoch = epoch,
            CharacterId = readyChar.Id,
            Revision = readyChar.Revision
        };
        await session.SubmitAsync(new SeedSnapshotCommand(rosterAccount, ownedAssets), default);

        // 先在选角界面指定 368 活动角色（此时尚未进城，不发奖）
        var designateEffect = await session.SubmitAsync(
            new Client110GrowthSupportCommand(1, Client110GrowthSupportOperation.Levelup368Designate, Arg0: (int)readyChar.Id),
            default);
        var designateOutcome = (Client110GrowthSupportOutcome)designateEffect.Outcome!;
        Check.True(designateOutcome.Accepted, "368 designate must succeed");
        Check.True(!designateOutcome.State.Levelup368.FirstLoginClaimed, "FirstLoginClaimed must stay false before first town entry");

        // 切入城镇后第 1 次进城：服务端自动将首登礼盒 490033767 与已达标的 Lv.50 礼盒 490033776 全部直发邮件箱；
        // 当次 N1589 传 FirstLoginClaimed=0 触发一次性 UI 0x978 弹窗提示。
        await session.SubmitAsync(new SeedSnapshotCommand(ownedAccount, ownedAssets), default);
        var firstFrames = new List<WirePacket>();
        var ctx1 = new RouteContext(
            session,
            (raw, _) => { firstFrames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true
        };
        await Client110GrowthSupportModule.ProjectEntryAsync(ctx1, 10, catalog, festival, () => now, default);

        var persistedAfterFirst = await growthStore.ReadClient110GrowthSupportAsync(ownedAccount, default);
        Check.True(persistedAfterFirst?.Levelup368.FirstLoginClaimed == true, "First town entry must persist FirstLoginClaimed=true");
        Check.True(persistedAfterFirst!.Levelup368.ClaimedLevels.Contains((short)50), "First town entry must auto-claim reached Lv.50 tier");
        Check.True(!persistedAfterFirst.Levelup368.ClaimedLevels.Contains((short)110), "Unreached Lv.110 tier must remain unclaimed");

        var charAfterFirst = session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        var mailsAfterFirst = charAfterFirst.Gameplay.Mailbox.Mails;
        Check.True(mailsAfterFirst.Any(m => m.Attachments.Any(a => a.Asset.Template.TemplateId == 490033767u && a.Asset.Count == 1)),
            "First login reward 490033767 must be delivered to mailbox");
        Check.True(mailsAfterFirst.Any(m => m.Attachments.Any(a => a.Asset.Template.TemplateId == 490033776u && a.Asset.Count == 1)),
            "Reached Lv.50 reward 490033776 must be auto-delivered to mailbox");
        int mailCountAfterFirst = mailsAfterFirst.Length;

        var firstN1589 = firstFrames.Single(f => f.Class == 0 && f.Opcode == Client110GrowthSupportPackets.LevelupInfoNoticeOpcode);
        Check.Equal((byte)0, ReadN1589FirstLoginClaimed(firstN1589.Body));

        // 第 2 次进城（模拟切频道 / 重选角色进城）：不再重复发邮件，且 N1589 的 FirstLoginClaimed=1 彻底不再弹 UI 0x978
        var secondFrames = new List<WirePacket>();
        var ctx2 = new RouteContext(
            session,
            (raw, _) => { secondFrames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true
        };
        await Client110GrowthSupportModule.ProjectEntryAsync(ctx2, 11, catalog, festival, () => now.AddSeconds(5), default);

        var charAfterSecond = session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        Check.Equal(mailCountAfterFirst, charAfterSecond.Gameplay.Mailbox.Mails.Length);

        var secondN1589 = secondFrames.Single(f => f.Class == 0 && f.Opcode == Client110GrowthSupportPackets.LevelupInfoNoticeOpcode);
        Check.Equal((byte)1, ReadN1589FirstLoginClaimed(secondN1589.Body));
    }

    private static async Task WrapLevelUpAutoMailsNewlyReached368Tiers()
    {
        var now = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.FromHours(8));
        var (baseAccount, baseAssets, templates) = BuildSampleActor(level: 9, job: 0, growType: 1);
        var catalog = BuildSampleCatalog();
        var festival = LoadTestFestivalCatalog();

        var growthStore = new InMemoryClient110GrowthSupportStore();
        var executor = new TestGrowthSupportSessionExecutor(growthStore, catalog, templates, () => now);
        await using var session = new GameSession(16, executor);

        long epoch = Math.Max(1L, baseAccount.Epoch);
        var readyChar = baseAccount.Selected! with
        {
            Gameplay = baseAccount.Selected.Gameplay with { Initialized = true }
        };
        var ownedAccount = baseAccount with
        {
            OwnerGuid = session.Id,
            Epoch = epoch,
            Phase = LocalEntryPhase.TownReady,
            Characters = [readyChar],
            Selected = readyChar
        };
        var ownedAssets = baseAssets with
        {
            Owner = session.Id,
            Epoch = epoch,
            CharacterId = readyChar.Id,
            Revision = readyChar.Revision
        };
        await session.SubmitAsync(new SeedSnapshotCommand(ownedAccount, ownedAssets), default);

        // 城镇内指定 Lv.9 角色 -> 立即通过邮件发放首登礼盒 490033767，Lv.50/110 均未达成
        var designate = (Client110GrowthSupportOutcome)(await session.SubmitAsync(
            new Client110GrowthSupportCommand(1, Client110GrowthSupportOperation.Levelup368Designate, Arg0: (int)readyChar.Id),
            default)).Outcome!;
        Check.True(designate.Accepted && designate.MailDelivered);
        Check.True(designate.State.Levelup368.FirstLoginClaimed);
        Check.Equal(0, designate.State.Levelup368.ClaimedLevels.Length);

        var sentFrames = new List<WirePacket>();
        var ctx = new RouteContext(
            session,
            (raw, _) => { sentFrames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true
        };

        // 场景 A：未升级时 WrapLevelUp 零额外发包
        var noopHandler = Client110GrowthSupportModule.WrapLevelUp(
            new DelegateFrameHandler((_, _, _) => ValueTask.FromResult(new RouteResult("Noop"))),
            catalog, festival, () => now);
        var reqPkt = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 34, 30, []),
            TransportKind.Game, PacketDirection.ClientToServer);
        await noopHandler.HandleAsync(reqPkt, ctx, default);
        Check.Equal(0, sentFrames.Count);

        // 场景 B：交任务/吃升级券从 Lv.9 升至 Lv.50 -> 立刻自动发放 Lv.50 礼盒 490033776 至邮件箱并推送 N1588+N1589
        var levelUpTo50Handler = Client110GrowthSupportModule.WrapLevelUp(
            new DelegateFrameHandler(async (_, c, ct) =>
            {
                var curAcc = c.Session.Snapshot.Get<LocalAccountSnapshot>()!;
                var curAssets = c.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
                var nextChar = curAcc.Selected! with { Level = 50 };
                var nextAcc = curAcc with { Selected = nextChar, Characters = [nextChar] };
                await c.Session.SubmitAsync(new SeedSnapshotCommand(nextAcc, curAssets), ct);
                return new RouteResult("QuestCompleted");
            }),
            catalog, festival, () => now);
        await levelUpTo50Handler.HandleAsync(reqPkt, ctx, default);

        var state50 = await growthStore.ReadClient110GrowthSupportAsync(ownedAccount, default);
        Check.True(state50!.Levelup368.ClaimedLevels.Contains((short)50), "WrapLevelUp must auto-claim Lv.50 tier");
        var char50 = session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        Check.True(char50.Gameplay.Mailbox.Mails.Any(m => m.Attachments.Any(a => a.Asset.Template.TemplateId == 490033776u)),
            "WrapLevelUp must deliver Lv.50 reward 490033776 to mailbox");
        Check.True(sentFrames.Any(f => f.Class == 0 && f.Opcode == Client110GrowthSupportPackets.LevelupCharacterNoticeOpcode),
            "WrapLevelUp must emit N1588");
        Check.True(sentFrames.Any(f => f.Class == 0 && f.Opcode == Client110GrowthSupportPackets.LevelupInfoNoticeOpcode),
            "WrapLevelUp must emit N1589");

        // 场景 C：再升到 Lv.110 -> 立刻自动发放 Lv.110 礼盒 490033794 至邮件箱
        sentFrames.Clear();
        var levelUpTo110Handler = Client110GrowthSupportModule.WrapLevelUp(
            new DelegateFrameHandler(async (_, c, ct) =>
            {
                var curAcc = c.Session.Snapshot.Get<LocalAccountSnapshot>()!;
                var curAssets = c.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
                var nextChar = curAcc.Selected! with { Level = 110 };
                var nextAcc = curAcc with { Selected = nextChar, Characters = [nextChar] };
                await c.Session.SubmitAsync(new SeedSnapshotCommand(nextAcc, curAssets), ct);
                return new RouteResult("LevelTicketUsed");
            }),
            catalog, festival, () => now);
        await levelUpTo110Handler.HandleAsync(reqPkt, ctx, default);

        var state110 = await growthStore.ReadClient110GrowthSupportAsync(ownedAccount, default);
        Check.True(state110!.Levelup368.ClaimedLevels.Contains((short)110), "WrapLevelUp must auto-claim Lv.110 tier");
        var char110 = session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        Check.True(char110.Gameplay.Mailbox.Mails.Any(m => m.Attachments.Any(a => a.Asset.Template.TemplateId == 490033794u)),
            "WrapLevelUp must deliver Lv.110 reward 490033794 to mailbox");
    }

    private static Task Mode1AndMode3PocketCountsEncodeGoldAvatarsAndHatchedCreatures()
    {
        const long nowSec = 1_765_000_000L;
        var (account, assets, _) = BuildSampleActor(level: 110, job: 0, growType: 1);
        var core153 = Enumerable.Repeat((byte)0, 153).ToImmutableArray();

        LocalSpecialAsset MakeAvatar(byte location, ushort slot, uint templateId, long? expiresAt = null)
        {
            var tpl = new LocalSpecialTemplate(templateId, LocalSpecialItemKind.Avatar, slot, 0, 1, ushort.MaxValue, ValidHash);
            return new LocalSpecialAsset(Guid.NewGuid(), tpl, location, slot,
                new LocalItemAttributes(0, 0, 0, 0, 0, 0, 0, ExpiresAt: expiresAt),
                core153,
                Avatar: new LocalAvatarDetail(Guid.NewGuid(), ImmutableArray<byte>.Empty, ImmutableArray<byte>.Empty, 0));
        }

        LocalSpecialAsset MakePet(byte location, ushort slot, uint templateId, uint serial, long? expiresAt = null)
        {
            var tpl = new LocalSpecialTemplate(templateId, LocalSpecialItemKind.Pet, 26, 0, 1, ushort.MaxValue, ValidHash);
            return new LocalSpecialAsset(Guid.NewGuid(), tpl, location, slot,
                new LocalItemAttributes(0, 0, 0, 0, 0, 0, 0, ExpiresAt: expiresAt),
                core153,
                Pet: new LocalPetDetail(Guid.NewGuid(), serial, "Pet", 50, 0, 100, 0, 0, 0, 0, 0));
        }

        const uint eggTemplateId = 6900001u;
        var items = ImmutableArray.CreateBuilder<LocalSpecialAsset>();
        // 3 件未过期装扮 + 1 件过期装扮 -> 应计 3
        items.Add(MakeAvatar(3, 0, 10001u));
        items.Add(MakeAvatar(1, 0, 10002u));
        items.Add(MakeAvatar(1, 1, 10003u));
        items.Add(MakeAvatar(1, 2, 10004u, expiresAt: nowSec - 10));
        // 穿戴槽 26 + 皮肤槽 33 + 18 只宠物栏已孵化宠物 = 20 只；另有 1 只宠物蛋与 1 只过期宠物应排除
        items.Add(MakePet(3, 26, 20001u, 1));
        items.Add(MakePet(3, 33, 20002u, 2));
        for (ushort i = 0; i < 18; i++)
            items.Add(MakePet(7, i, 20100u + i, 10u + i));
        items.Add(MakePet(7, 18, eggTemplateId, 99));
        items.Add(MakePet(7, 19, 20200u, 100, expiresAt: nowSec - 1));

        var ch = account.Selected! with
        {
            Gameplay = account.Selected.Gameplay with
            {
                SpecialAssets = new LocalSpecialAssetsState(items.ToImmutable())
            }
        };
        var richAssets = assets with { Gold = 123_456_789, AccountCargoGold = 50_000_000 };
        var stubEggs = new StubPetHatchCatalog(eggTemplateId);

        var (pocketGold, pocketAvatars, pocketCreatures) = LocalActorProjection.ComputeClient110PocketCounts(
            account, ch, richAssets, stubEggs, nowSec);
        Check.Equal(173_456_789u, pocketGold);
        Check.Equal((ushort)3, pocketAvatars);
        Check.Equal((ushort)20, pocketCreatures);
        bool original = LocalFixedExpirationPolicy.DisableAllItemExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableAllItemExpirations = true;
            var counts = LocalActorProjection.ComputeClient110PocketCounts(account, ch, richAssets, stubEggs, nowSec);
            Check.Equal((ushort)4, counts.AvatarCount);
            Check.Equal((ushort)21, counts.CreatureCount);
        }
        finally { LocalFixedExpirationPolicy.DisableAllItemExpirations = original; }

        // 验证 N2 Mode 1 与 Mode 3 真实线包均精确写入 [gold(4B), avatars(2B), creatures(2B)]
        byte[] expected8 = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(expected8.AsSpan(0, 4), pocketGold);
        BinaryPrimitives.WriteUInt16LittleEndian(expected8.AsSpan(4, 2), pocketAvatars);
        BinaryPrimitives.WriteUInt16LittleEndian(expected8.AsSpan(6, 2), pocketCreatures);

        var view = new LocalCharacterView(
            ch.Id, ch.Name, ch.Job, ch.Level, 1, 1, new byte[LocalEntryPackets.StatsBytes], true)
        {
            PocketGold = pocketGold,
            PocketAvatarCount = pocketAvatars,
            PocketCreatureCount = pocketCreatures
        };
        byte[] mode1 = Client110EntryPackets.Mode1(view);
        byte[] mode3 = Client110EntryPackets.Mode3(view);
        Check.True(mode1.AsSpan().IndexOf(expected8) >= 0, "N2 Mode 1 must encode 8B pocket counts at 0x143fca5c4");
        Check.True(mode3.AsSpan().IndexOf(expected8) >= 0, "N2 Mode 3 must encode 8B pocket counts at 0x143fca5c4");

        return Task.CompletedTask;
    }

    private sealed class StubPetHatchCatalog(uint eggTemplateId) : ILocalPetHatchCatalog
    {
        public LocalPetHatchDefinition? Get(uint egg) => egg == eggTemplateId
            ? new LocalPetHatchDefinition(
                new LocalSpecialTemplate(eggTemplateId, LocalSpecialItemKind.Pet, 26, 0, 1, ushort.MaxValue, ValidHash),
                new LocalSpecialTemplate(eggTemplateId + 1, LocalSpecialItemKind.Pet, 26, 0, 1, ushort.MaxValue, ValidHash),
                "HatchedPet")
            : null;
    }

    private static async Task RosterSyncFramesPrecedingCharacterListN2()
    {
        var now = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.FromHours(8));
        var (baseAccount, baseAssets, templates) = BuildSampleActor(level: 110, job: 0, growType: 1);
        var catalog = BuildSampleCatalog();
        var festival = LoadTestFestivalCatalog();

        var growthStore = new InMemoryClient110GrowthSupportStore();
        var executor = new TestGrowthSupportSessionExecutor(growthStore, catalog, templates, () => now);
        await using var session = new GameSession(16, executor);

        long epoch = Math.Max(1L, baseAccount.Epoch);
        var ch1 = baseAccount.Selected! with { Id = 101, Name = "HeroA" };
        var ch2 = baseAccount.Selected! with { Id = 102, Name = "HeroB", Job = 13 };
        var rosterAccount = baseAccount with
        {
            OwnerGuid = session.Id,
            Epoch = epoch,
            Phase = LocalEntryPhase.CharacterList,
            Characters = [ch1, ch2],
            Selected = null
        };
        await session.SubmitAsync(new SeedSnapshotCommand(rosterAccount, baseAssets), default);

        // 预先将 2 名角色都指定为 851 活动角色（选满 2 名额）
        var d1 = (Client110GrowthSupportOutcome)(await session.SubmitAsync(
            new Client110GrowthSupportCommand(1, Client110GrowthSupportOperation.SongOfBlade851Designate, Arg0: 0, Arg1: 1), default)).Outcome!;
        var d2 = (Client110GrowthSupportOutcome)(await session.SubmitAsync(
            new Client110GrowthSupportCommand(2, Client110GrowthSupportOperation.SongOfBlade851Designate, Arg0: 1), default)).Outcome!;
        Check.True(d1.Accepted && d2.Accepted);
        Check.Equal(2, d2.State.SongOfBlade851.Characters.Length);

        // 场景 A：模拟 C8 返回角色选择（inner 发出 N2 角色列表 + N200 冒险团名）
        var c8Inner = new DelegateFrameHandler(async (pkt, ctx, ct) =>
        {
            await ctx.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 2, pkt.Sequence, [0, 0, 0, 0]), ct);
            await ctx.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 200, pkt.Sequence, [1, 2, 3, 4]), ct);
            return new RouteResult("LocalEntryReturned", "Returned");
        });
        var c8Wrapped = Client110GrowthSupportModule.WrapRosterSync(c8Inner, catalog, festival, null, () => now);
        var c8Frames = new List<WirePacket>();
        var c8Ctx = new RouteContext(
            session,
            (raw, _) => { c8Frames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true
        };
        var c8Pkt = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 8, 20, []), TransportKind.Game, PacketDirection.ClientToServer);
        await c8Wrapped.HandleAsync(c8Pkt, c8Ctx, default);

        int idxN108 = c8Frames.FindIndex(f => f.Class == 0 && f.Opcode == Client110FestivalItemsPackets.EventVisibilityOpcode);
        int idxN1588 = c8Frames.FindIndex(f => f.Class == 0 && f.Opcode == Client110GrowthSupportPackets.LevelupCharacterNoticeOpcode);
        int idxN2100 = c8Frames.FindIndex(f => f.Class == 0 && f.Opcode == Client110GrowthSupportPackets.SongOfBladeInfoNoticeOpcode);
        int idxN2 = c8Frames.FindIndex(f => f.Class == 0 && f.Opcode == 2);
        int idxN200 = c8Frames.FindIndex(f => f.Class == 0 && f.Opcode == 200);
        Check.True(idxN108 >= 0 && idxN1588 >= 0 && idxN2100 >= 0 && idxN2 >= 0 && idxN200 >= 0, "All C8 roster frames must be emitted");
        Check.True(idxN108 < idxN2 && idxN1588 < idxN2 && idxN2100 < idxN2, "N108/N1588/N2100(3) must all precede N2 character list");
        Check.True(idxN2 < idxN200, "Trailing N200 must stay after N2");
        Check.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(c8Frames[idxN2100].Body.AsSpan(0, 4)));
        Check.Equal((byte)2, c8Frames[idxN2100].Body[4]);

        // 场景 B：模拟 C5 建角返回（inner 发出 ACK5 + N2），ACK5 必须保持最前，N108/N1588/N2100(3) 插在 ACK5 与 N2 之间
        var c5Inner = new DelegateFrameHandler(async (pkt, ctx, ct) =>
        {
            await ctx.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, 5, pkt.Sequence, [0, 0, 0, 0]), ct);
            await ctx.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 2, pkt.Sequence, [0, 0, 0, 0]), ct);
            return new RouteResult("LocalEntryCreated", "Created");
        });
        var c5Wrapped = Client110GrowthSupportModule.WrapRosterSync(c5Inner, catalog, festival, null, () => now);
        var c5Frames = new List<WirePacket>();
        var c5Ctx = new RouteContext(
            session,
            (raw, _) => { c5Frames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true
        };
        var c5Pkt = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 5, 21, []), TransportKind.Game, PacketDirection.ClientToServer);
        await c5Wrapped.HandleAsync(c5Pkt, c5Ctx, default);

        Check.Equal((byte)1, c5Frames[0].Class);
        Check.Equal((ushort)5, c5Frames[0].Opcode);
        int c5N2100 = c5Frames.FindIndex(f => f.Class == 0 && f.Opcode == Client110GrowthSupportPackets.SongOfBladeInfoNoticeOpcode);
        int c5N2 = c5Frames.FindIndex(f => f.Class == 0 && f.Opcode == 2);
        Check.True(c5N2100 > 0 && c5N2100 < c5N2, "C5 ACK5 must remain first and N2100(3) must precede N2");
    }

    private static async Task EventCreateCharacterAutoDesignates368And851BeforeN2()
    {
        var now = new DateTimeOffset(2026, 12, 7, 12, 30, 0, TimeSpan.FromHours(8));
        var (baseAccount, baseAssets, templates) = BuildSampleActor(level: 1, job: 0, growType: 1);
        var catalog = BuildSampleCatalog();
        var festival = LoadTestFestivalCatalog();

        static byte[] BuildC5Body(byte job, string name, byte growType, byte eventMode)
            => new PacketWriter(48)
                .U8(job)
                .Block(LocalEntryPackets.EncodeCharacterName(name))
                .Raw([0, 0, 0, 0, 0, 0, 255, 0, growType, eventMode, 0, 0])
                .Bytes();

        var growthStore = new InMemoryClient110GrowthSupportStore();
        var executor = new TestGrowthSupportSessionExecutor(growthStore, catalog, templates, () => now);
        await using var session = new GameSession(32, executor);

        long epoch = Math.Max(1L, baseAccount.Epoch);
        var chOrdinary = baseAccount.Selected! with { Id = 201, Name = "NormalChar" };
        var chEvent368 = baseAccount.Selected! with { Id = 202, Name = "Event368Char" };
        var chEvent851 = baseAccount.Selected! with { Id = 203, Name = "Blade851Char" };
        var currentAccount = baseAccount with
        {
            OwnerGuid = session.Id,
            Epoch = epoch,
            Phase = LocalEntryPhase.CharacterList,
            Characters = [],
            Selected = null
        };
        await session.SubmitAsync(new SeedSnapshotCommand(currentAccount, baseAssets), default);

        async Task<List<WirePacket>> RunCreateAsync(LocalCharacter createdChar, byte eventMode, ushort seq)
        {
            var c5Inner = new DelegateFrameHandler(async (pkt, ctx, ct) =>
            {
                currentAccount = currentAccount with { Characters = [.. currentAccount.Characters, createdChar] };
                await session.SubmitAsync(new SeedSnapshotCommand(currentAccount, baseAssets), ct);
                await ctx.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, 5, pkt.Sequence, [1]), ct);
                await ctx.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 2, pkt.Sequence, [0, 0, 0, 0]), ct);
                return new RouteResult("LocalEntryCreated", "Created");
            });
            var wrapped = Client110GrowthSupportModule.WrapRosterSync(c5Inner, catalog, festival, null, () => now);
            var frames = new List<WirePacket>();
            var ctx = new RouteContext(
                session,
                (raw, _) => { frames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
                (_, _) => ValueTask.CompletedTask)
            {
                Client110Bridge = true
            };
            byte[] body = BuildC5Body(createdChar.Job, createdChar.Name, createdChar.Gameplay.Progression.GrowType, eventMode);
            var pkt = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 5, seq, body), TransportKind.Game, PacketDirection.ClientToServer);
            await wrapped.HandleAsync(pkt, ctx, default);
            return frames;
        }

        // 1. 普通创建 (options[9]=0)：不自动绑定 368/851
        await RunCreateAsync(chOrdinary, eventMode: 0, seq: 30);
        var state0 = await growthStore.ReadClient110GrowthSupportAsync(currentAccount, default);
        Check.Equal(0u, state0?.Levelup368.DesignatedCharacterId ?? 0u);
        Check.Equal(0, state0?.SongOfBlade851.Characters.Length ?? 0);

        // 2. 一般入口创建 (options[9]=1)：绑定 368 到 202，占 851 一般名额
        var frames1 = await RunCreateAsync(chEvent368, eventMode: 1, seq: 31);
        var state1 = (await growthStore.ReadClient110GrowthSupportAsync(currentAccount, default))!;
        Check.Equal(202u, state1.Levelup368.DesignatedCharacterId);
        Check.True(state1.SongOfBlade851.Characters.Single().IsBlade == false);
        var n1588_1 = frames1.Single(f => f.Class == 0 && f.Opcode == Client110GrowthSupportPackets.LevelupCharacterNoticeOpcode);
        Check.Equal(202, BinaryPrimitives.ReadInt32LittleEndian(n1588_1.Body.AsSpan(1, 4)));

        // 3. 利刃出鞘入口创建 (options[9]=2，displayIndex=2)：368 已有绑定安全保持 202，851 精确绑定到 203（不误绑下标 0）
        var frames2 = await RunCreateAsync(chEvent851, eventMode: 2, seq: 32);
        var state2 = (await growthStore.ReadClient110GrowthSupportAsync(currentAccount, default))!;
        Check.Equal(202u, state2.Levelup368.DesignatedCharacterId);
        Check.Equal(2, state2.SongOfBlade851.Characters.Length);
        Check.Equal(203u, state2.SongOfBlade851.Characters[1].CharacterId);
        Check.True(state2.SongOfBlade851.Characters[1].IsBlade == true);
        var n2100_2 = frames2.Single(f => f.Class == 0 && f.Opcode == Client110GrowthSupportPackets.SongOfBladeInfoNoticeOpcode);
        Check.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(n2100_2.Body.AsSpan(0, 4)));
        Check.Equal((byte)2, n2100_2.Body[4]);
        Check.Equal((byte)0, n2100_2.Body[10]);
        int second = 15 + BinaryPrimitives.ReadInt32LittleEndian(n2100_2.Body.AsSpan(11));
        Check.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(n2100_2.Body.AsSpan(second + 1)));
        Check.Equal((byte)1, n2100_2.Body[second + 5]);

        // 4. 空账号直接通过利刃出鞘入口创建 (options[9]=2)：同时自动绑定 368 与 851
        var freshStore = new InMemoryClient110GrowthSupportStore();
        var freshExec = new TestGrowthSupportSessionExecutor(freshStore, catalog, templates, () => now);
        await using var freshSession = new GameSession(16, freshExec);
        var freshChar = baseAccount.Selected! with { Id = 301, Name = "FreshBlade" };
        var freshAcc = baseAccount with
        {
            OwnerGuid = freshSession.Id,
            Epoch = epoch,
            Phase = LocalEntryPhase.CharacterList,
            Characters = [],
            Selected = null
        };
        await freshSession.SubmitAsync(new SeedSnapshotCommand(freshAcc, baseAssets), default);
        var freshInner = new DelegateFrameHandler(async (pkt, ctx, ct) =>
        {
            freshAcc = freshAcc with { Characters = [freshChar] };
            await freshSession.SubmitAsync(new SeedSnapshotCommand(freshAcc, baseAssets), ct);
            await ctx.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, 5, pkt.Sequence, [1]), ct);
            await ctx.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 2, pkt.Sequence, [0, 0, 0, 0]), ct);
            return new RouteResult("LocalEntryCreated", "Created");
        });
        var freshWrapped = Client110GrowthSupportModule.WrapRosterSync(freshInner, catalog, festival, null, () => now);
        var freshCtx = new RouteContext(freshSession, (_, _) => ValueTask.CompletedTask, (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true
        };
        byte[] freshBody = BuildC5Body(freshChar.Job, freshChar.Name, freshChar.Gameplay.Progression.GrowType, eventMode: 2);
        var freshPkt = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 5, 33, freshBody), TransportKind.Game, PacketDirection.ClientToServer);
        await freshWrapped.HandleAsync(freshPkt, freshCtx, default);

        var freshState = (await freshStore.ReadClient110GrowthSupportAsync(freshAcc, default))!;
        Check.Equal(301u, freshState.Levelup368.DesignatedCharacterId);
        Check.Equal(1, freshState.SongOfBlade851.Characters.Length);
        Check.Equal(301u, freshState.SongOfBlade851.Characters[0].CharacterId);
    }

    private static async Task LegionPreBakalAndBakalRaidFullClearMatching()
    {
        var now = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.FromHours(8));
        var (baseAccount, baseAssets, templates) = BuildSampleActor(level: 110, job: 0, growType: 1);
        var festival = LoadTestFestivalCatalog();
        var baseCatalog = BuildSampleCatalog();
        var richSong851 = baseCatalog.SongOfBlade851! with
        {
            Missions =
            [
                new(3, 2, "clear ispins", [], 1, new(CoinId, 50), new(CoinId, 50), "通关伊斯大陆"),
                new(5, 2, "clear bakal", [], 1, new(CoinId, 50), new(CoinId, 50), "通关开战或巴卡尔"),
                new(10, 2, "clear dimension cloister", [], 1, new(CoinId, 50), new(CoinId, 50), "通关次元回廊"),
                new(12, 2, "dungeon clear", [100003305], 1, new(CoinId, 50), new(CoinId, 50), "通关均衡仲裁者"),
                new(13, 2, "clear raid", [8], 1, new(CoinId, 50), new(CoinId, 50), "通关巴卡尔攻坚战"),
                new(17, 4, "clear proper dungeon", [], 4, new(CoinId, 10), new(CoinId, 10), "通关推荐地下城")
            ]
        };
        var catalog = baseCatalog with { SongOfBlade851 = richSong851 };

        var growthStore = new InMemoryClient110GrowthSupportStore();
        var executor = new TestGrowthSupportSessionExecutor(growthStore, catalog, templates, () => now);
        await using var session = new GameSession(32, executor);

        long epoch = Math.Max(1L, baseAccount.Epoch);
        var readyChar = baseAccount.Selected! with
        {
            Gameplay = baseAccount.Selected.Gameplay with { Initialized = true }
        };
        var ownedAccount = baseAccount with
        {
            OwnerGuid = session.Id,
            Epoch = epoch,
            Phase = LocalEntryPhase.TownReady,
            Characters = [readyChar],
            Selected = readyChar
        };
        var ownedAssets = baseAssets with
        {
            Owner = session.Id,
            Epoch = epoch,
            CharacterId = readyChar.Id,
            Revision = readyChar.Revision
        };
        await session.SubmitAsync(new SeedSnapshotCommand(ownedAccount, ownedAssets), default);
        var des = (Client110GrowthSupportOutcome)(await session.SubmitAsync(
            new Client110GrowthSupportCommand(1, Client110GrowthSupportOperation.SongOfBlade851Designate, Arg0: 0), default)).Outcome!;
        Check.True(des.Accepted);

        var sentFrames = new List<WirePacket>();
        var ctx = new RouteContext(
            session,
            (raw, _) => { sentFrames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true
        };

        // 1. 半途击杀单龙/单Boss/巴卡尔守门将均不触发全通任务，也不误算推荐地下城
        foreach (uint midId in new[] { 100002985u, 100003180u, 100003150u, 100003154u })
        {
            await Client110GrowthSupportModule.RecordDungeonClearAsync(
                ctx, 10, midId, catalog, festival, () => now, includeProperMonsterKills: false, default);
        }
        var midState = (await growthStore.ReadClient110GrowthSupportAsync(ownedAccount, default))!.SongOfBlade851.GetProgress(readyChar.Id);
        Check.Equal(0, midState.GetProgress(3));
        Check.Equal(0, midState.GetProgress(5));
        Check.Equal(0, midState.GetProgress(10));
        Check.Equal(0, midState.GetProgress(13));
        Check.Equal(0, midState.GetProgress(17));

        // 2. 伊斯大陆 4 龙全通 (100003223) + 次元回廊 3 Boss 全通 (100003213)
        sentFrames.Clear();
        await Client110GrowthSupportModule.RecordDungeonClearAsync(
            ctx, 11, 100003223u, catalog, festival, () => now, includeProperMonsterKills: false, default);
        await Client110GrowthSupportModule.RecordDungeonClearAsync(
            ctx, 12, 100003213u, catalog, festival, () => now, includeProperMonsterKills: false, default);
        var legionState = (await growthStore.ReadClient110GrowthSupportAsync(ownedAccount, default))!.SongOfBlade851.GetProgress(readyChar.Id);
        Check.Equal(1, legionState.GetProgress(3));
        Check.Equal(1, legionState.GetProgress(10));
        Check.Equal(0, legionState.GetProgress(5));
        Check.Equal(0, legionState.GetProgress(13));
        Check.Equal(0, legionState.GetProgress(17));
        Check.True(sentFrames.Count >= 2 && sentFrames.All(f => f.Class == 0 && f.Opcode == Client110GrowthSupportPackets.SongOfBladeInfoNoticeOpcode),
            "Legion full clear must immediately push N2100(0) progress update");

        // 3. 机械崛起：开战全通 (100003219) -> 仅点亮 idx=5 (clear bakal)，不点亮 idx=13 (clear raid [8])
        await Client110GrowthSupportModule.RecordDungeonClearAsync(
            ctx, 13, 100003219u, catalog, festival, () => now, includeProperMonsterKills: false, default);
        var preBakalState = (await growthStore.ReadClient110GrowthSupportAsync(ownedAccount, default))!.SongOfBlade851.GetProgress(readyChar.Id);
        Check.Equal(1, preBakalState.GetProgress(5));
        Check.Equal(0, preBakalState.GetProgress(13));

        // 4. 巴卡尔攻坚战全团通关 (100003165) -> 点亮 idx=13 (clear raid [8])
        await Client110GrowthSupportModule.RecordDungeonClearAsync(
            ctx, 14, 100003165u, catalog, festival, () => now, includeProperMonsterKills: false, default);
        var raidState = (await growthStore.ReadClient110GrowthSupportAsync(ownedAccount, default))!.SongOfBlade851.GetProgress(readyChar.Id);
        Check.Equal(1, raidState.GetProgress(5));
        Check.Equal(1, raidState.GetProgress(13));
        Check.Equal(0, raidState.GetProgress(17));

        // 5. 常规推荐本均衡仲裁者 (100003305) -> 点亮 idx=12 且推进 idx=17 (clear proper dungeon)
        await Client110GrowthSupportModule.RecordDungeonClearAsync(
            ctx, 15, 100003305u, catalog, festival, () => now, includeProperMonsterKills: true, default);
        var normalState = (await growthStore.ReadClient110GrowthSupportAsync(ownedAccount, default))!.SongOfBlade851.GetProgress(readyChar.Id);
        Check.Equal(1, normalState.GetProgress(12));
        Check.Equal(1, normalState.GetProgress(17));
    }

    private static byte ReadN1589FirstLoginClaimed(byte[] body)
    {
        Check.Equal((byte)1, body[0]);
        byte tierCount = body[3];
        int firstLoginOffset = 1 + 2 + 1 + tierCount * 5;
        return body[firstLoginOffset];
    }

    private static Client110FestivalCatalog LoadTestFestivalCatalog()
    {
        string dataDir = Path.Combine(Program.Root, "Data", "110CN");
        if (!Directory.Exists(dataDir))
            dataDir = Path.Combine(AppContext.BaseDirectory, "Data", "110CN");
        return Client110FestivalCatalog.LoadFromDirectory(dataDir);
    }

    private sealed record SeedSnapshotCommand(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : SessionCommand;

    private sealed record SeedSnapshotOutcome(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => [Account, Assets];
    }

    private sealed class DelegateFrameHandler(
        Func<WirePacket, RouteContext, CancellationToken, ValueTask<RouteResult>> handle) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => handle(packet, context, token);
    }

    private sealed class TestGrowthSupportSessionExecutor(
        InMemoryClient110GrowthSupportStore growthStore,
        Client110GrowthSupportCatalogData catalog,
        ILocalItemTemplates templates,
        Func<DateTimeOffset> clock) : ICommandExecutor
    {
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is SeedSnapshotCommand seed)
                return new CommandEffect("Seed", new SeedSnapshotOutcome(seed.Account, seed.Assets));

            if (command is not Client110GrowthSupportCommand req)
                throw new NotSupportedException($"Unsupported test command {command.GetType().Name}");

            var account = context.Snapshot.Get<LocalAccountSnapshot>()!;
            var before = account.Selected is not null ? context.Snapshot.Get<LocalAssetsSnapshot>() : null;
            var currentState = await growthStore.ReadClient110GrowthSupportAsync(account, token);
            Client110GrowthSupportPlan plan;
            try
            {
                plan = Client110GrowthSupportRules.Plan(account, before, currentState, req, catalog, templates, clock());
            }
            catch (InvalidDataException ex)
            {
                return new CommandEffect("Client110GrowthSupport",
                    new Client110GrowthSupportOutcome(false, currentState ?? Client110GrowthSupportState.Empty, Reason: ex.Message));
            }

            if (Client110GrowthSupportRules.SameState(plan.Previous, plan.Next) && !plan.AssetsChanged && !plan.MailDelivered)
            {
                return new CommandEffect("Client110GrowthSupport",
                    new Client110GrowthSupportOutcome(true, plan.Next, Account: account, Before: before, Assets: before, AckValue0: plan.AckValue0));
            }

            using var write = await growthStore.PrepareClient110GrowthSupportAsync(account, before, plan, token);
            var materializedAssets = before is not null ? Materialize(write.ProposedAssets) : null;
            write.Commit();
            return new CommandEffect("Client110GrowthSupport",
                new Client110GrowthSupportOutcome(
                    true,
                    plan.Next,
                    Account: write.ProposedAccount,
                    Before: before,
                    Assets: materializedAssets,
                    AssetsChanged: plan.AssetsChanged,
                    MailDelivered: plan.MailDelivered,
                    AckValue0: plan.AckValue0));
        }
    }

    private static Task RealPvfAndFestivalCatalogProbe()
    {
        var festival = LoadTestFestivalCatalog();
        var active = festival.GetActiveEventIds();
        Check.Equal((ushort)518, Client110GrowthSupportPackets.NewRoadmapEventId);
        Check.True(Client110GrowthSupportModule.IsGrowthSupportEventId(518), "Event 518 must route to GrowthSupport");
        Check.True(!Client110GrowthSupportModule.IsGrowthSupportEventId(619), "Legacy KOR event 619 must not route to GrowthSupport");
        foreach (ushort id in new ushort[] { 2660, 10011, 131, 368, 851, 518 })
            Check.True(active.Contains(id), $"festival_catalog_110.json must enable event {id}");
        Check.True(!active.Contains(619), "festival_catalog_110.json must NOT enable legacy KOR missing-art event 619");

        // 2. 真实 Script.pvf 探针：验证 368/851/518 全量解析和全部奖励模板预热
        string pvfPath = Environment.GetEnvironmentVariable("PRIVATE110_PVF") ?? Environment.GetEnvironmentVariable("DNF110_PVF_PATH") ?? @"C:\Games\110CN\110CN\Script.pvf";
        if (!File.Exists(pvfPath))
            return Task.CompletedTask;

        string[] profileCandidates =
        [
            Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH") ?? Path.Combine(Program.Root, "Data", "Client110Profile.json"),
            Path.Combine(AppContext.BaseDirectory, "Data", "Client110Profile.json"),
        ];
        string? profilePath = profileCandidates.FirstOrDefault(File.Exists);
        if (profilePath is null)
            return Task.CompletedTask;

        using var pvf = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var templates = new LocalPvfItemTemplates(pvf);
        var catalog = Client110GrowthSupportCatalog.Load(pvf, templates);

        // 368: 首登礼盒 490033767 + 12 档等级礼盒 = 13 个礼盒全预热
        Check.True(catalog.Levelup368 is not null, "Levelup 368 must load from real PVF");
        Check.True(catalog.Levelup368!.FirstLoginReward is { TemplateId: 490033767u });
        Check.Equal(12, catalog.Levelup368.LevelRewards.Length);
        Check.True(catalog.GetRewardTemplate(490033767u) is not null);
        foreach (var tier in catalog.Levelup368.LevelRewards)
            Check.True(catalog.GetRewardTemplate(tier.Reward.TemplateId) is not null, $"368 tier Lv.{tier.RequiredLevel} item {tier.Reward.TemplateId} missing");

        // 851: 最多 2 人，24 项成长任务，男鬼剑士 5 转职及黑暗武士，所有任务奖励全预热
        Check.True(catalog.SongOfBlade851 is not null, "SongOfBlade 851 must load from real PVF");
        Check.Equal(2, catalog.SongOfBlade851!.MaxCharacters);
        Check.Equal(24, catalog.SongOfBlade851.Missions.Length);
        var feed = catalog.SongOfBlade851.Missions.Single(m => m.Index == 21);
        Check.Equal("growth random option", feed.MissionType);
        Check.Equal(3, feed.Category);
        Check.Equal(5, feed.GoalCount);
        Check.Equal(490033897u, feed.NormalReward.TemplateId);
        Check.Equal(feed.NormalReward, feed.BladeReward);
        Check.True(catalog.SongOfBlade851.BladeJobs.SetEquals(BuildSampleCatalog().SongOfBlade851!.BladeJobs));
        var stage2 = catalog.SongOfBlade851.Missions.Single(m => m.Index == 2);
        Check.Equal(490033838u, stage2.BladeReward.TemplateId);
        Check.Equal(490033839u, stage2.NormalReward.TemplateId);
        foreach (var m in catalog.SongOfBlade851.Missions)
        {
            Check.True(catalog.GetRewardTemplate(m.NormalReward.TemplateId) is not null, $"851 mission {m.Index} normal reward {m.NormalReward.TemplateId} missing");
            Check.True(catalog.GetRewardTemplate(m.BladeReward.TemplateId) is not null, $"851 mission {m.Index} blade reward {m.BladeReward.TemplateId} missing");
        }

        // 619: 硬币 490033894，31 个路线图节点，所有兑换奖励全预热
        Check.True(catalog.Roadmap619 is not null, "Roadmap 619 must load from real PVF");
        Check.Equal(CoinId, catalog.Roadmap619!.PayItemId);
        Check.Equal(31, catalog.Roadmap619.Nodes.Length);
        foreach (var node in catalog.Roadmap619.Nodes)
            Check.True(catalog.GetRewardTemplate(node.Reward.TemplateId) is not null, $"619 node {node.Index} item {node.Reward.TemplateId} missing");

        return Task.CompletedTask;
    }

    private static Client110GrowthSupportCatalogData BuildSampleCatalog()
    {
        var rewardMap = new Dictionary<uint, LocalItemTemplate>();
        foreach (uint id in new uint[]
        {
            490033767u, 490033776u, 490033794u,
            490033851u, 490033852u, CoinId,
            490033900u, 490033901u, 490033902u
        })
        {
            rewardMap[id] = MakeStackableTemplate(id);
        }

        var lv368 = new Client110Levelup368Config(
            FirstLoginReward: new(490033767u, 1),
            LevelRewards:
            [
                new(50, new(490033776u, 1)),
                new(110, new(490033794u, 1))
            ]);

        var song851 = new Client110SongOfBlade851Config(
            MaxCharacters: 2,
            MinSelectLevel: 1,
            MaxSelectLevel: 110,
            RewardLevel: 110,
            BladeJobs:
            [
                new(0, 1), new(0, 2), new(0, 3), new(0, 4), new(0, 5), new(9, 0)
            ],
            Missions:
            [
                new(0, 2, "achieved fame value", [30000], 1, new(490033851u, 1), new(490033852u, 1), "达成名望"),
                new(1, 2, "clear ispins", [], 1, new(CoinId, 50), new(CoinId, 50), "通关伊斯大陆"),
                new(2, 2, "open magical book store amalgamation tab", [], 1, new(CoinId, 30), new(CoinId, 30), "打开魔法书融合"),
                new(10, 4, "daily login", [], 1, new(CoinId, 10), new(CoinId, 10), "每日登录"),
                new(20, 3, "play time", [], 1800, new(CoinId, 20), new(CoinId, 20), "每周在线30分")
            ]);

        var roadmap619 = new Client110Roadmap619Config(
            PayItemId: CoinId,
            Nodes:
            [
                new(0, 1, 100, [], new(490033900u, 1), false),
                new(1, 1, 100, [0], new(490033901u, 1), true),
                new(2, 1, 100, [1], new(490033902u, 1), false)
            ]);

        return new Client110GrowthSupportCatalogData(lv368, song851, roadmap619, rewardMap.ToImmutableDictionary());
    }

    private static (LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, ILocalItemTemplates Templates) BuildSampleActor(
        byte level, byte job, byte growType)
    {
        var (account, assets, _) = LocalDamageFontTests.Seed();
        var stats = account.Selected!.Stats.Values
            .SetItem("hp_max", 10000)
            .SetItem("mp_max", 10000);
        var upgraded = account.Selected! with
        {
            Level = level,
            Job = job,
            Stats = new LocalCharacterStats(stats),
            Gameplay = account.Selected.Gameplay with
            {
                Progression = account.Selected.Gameplay.Progression with { GrowType = growType }
            }
        };
        var readyAccount = account with
        {
            Phase = LocalEntryPhase.TownReady,
            Characters = [upgraded],
            Selected = upgraded
        };
        return (readyAccount, assets, new StubItemTemplates());
    }

    private static LocalAssetsSnapshot FillOrdinaryConsumableSlots(LocalAccountSnapshot account, LocalAssetsSnapshot assets, DateTimeOffset now)
    {
        var filler = MakeStackableTemplate(9900001u) with { NativeStackLimit = 1 };
        var current = assets;
        for (int i = 0; i < 200; i++)
        {
            try
            {
                current = Materialize(LocalAssetMutations.PlanGrant(account, current, [LocalGiftBoxRules.Grant(filler, 1, now)]));
            }
            catch (InvalidDataException)
            {
                break;
            }
        }
        return current;
    }

    private static LocalItemTemplate MakeStackableTemplate(uint templateId) => new(
        TemplateId: templateId,
        Kind: LocalItemKind.Stackable,
        FirstBagSlot: 65,
        LastBagSlot: 120,
        WornSlot: ushort.MaxValue,
        NativeStackLimit: 1000,
        MaximumDurability: 0,
        MinimumLevel: 1,
        UsableJobs: ushort.MaxValue,
        ResourceHash: ValidHash);

    private static LocalAssetsSnapshot Materialize(LocalAssetsSnapshot assets) => assets with
    {
        Items = assets.Items.Select(i => i.InstanceId == Guid.Empty ? i with { InstanceId = Guid.NewGuid() } : i).ToImmutableArray()
    };

    private sealed class StubItemTemplates : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id) => MakeStackableTemplate(id);
    }
}
