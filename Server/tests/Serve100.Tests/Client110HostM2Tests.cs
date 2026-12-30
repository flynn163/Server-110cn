using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

public static class Client110HostM2Tests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN C7 roster return ignores late C120 and C143 without changing selection or blocking re-entry",
            LateSyncAfterRosterReturn);
        yield return ("110CN C36 Seon warp gate accepts only the qualified native sentinel and replays without saving again",
            SeonWarpGateC36);
        yield return ("110CN Host M2 initial town entry projects 1028B N376, N19 skills and 188B N13/N14 bag, cargo and worn",
            EntryProjectionEmits188BagAnd1028CommandLock);
        yield return ("110CN Host M2 initialized town entry emits N2082 and N376/N19 strictly before N124 without duplicating N19",
            InitializedEntryEmitsN2082AndSkillsBeforeN124);
        yield return ("110CN cooldown HUD restores N2314/N2315 after skills and isolates C2077 layouts across characters",
            CooldownLayoutOnEntry);
        yield return ("110CN Host M2 C19 equip/unequip reasserts only affected 188B bag slots before worn restore and rejects invalid moves",
            MoveEquipmentC19Refreshes188BagWornAndRejectsInvalid);
        yield return ("110CN Host M2 equipped lock follows weapon after C19", LockedWeaponSwap);
        yield return ("110CN personal vault 2 keeps the registered weapon on move and direct registration", ExtendedCargoBuff);
        yield return ("110CN Host M2 C19 0->3 Count=1 DestinationTemplate=0 swaps equipped weapon and keeps strict source validation",
            MoveEquipmentC19SwapsEquippedWhenDestinationTemplateZero);
        yield return ("110CN Host M2 C18 discard (action=1) and skill clear cube consume (action=2) emit protobuf ACK18 and 188B N13",
            DiscardAndSkillMaterialConsumeC18EmitsAck18And188Bag);
        yield return ("110CN Host M2 C20 non-protobuf sort refreshes 188B N13 with or without snapshot and handles extended cargo 0x31",
            SortInventoryC20Refreshes188AndHandlesMissingSnapshot);
        yield return ("110CN Host M2 C439 1028B command locks, C331 1B/3B ACK331, C28 slot swap and C778 quick-slot sync",
            CommandLocksC439AndManualCommandsC331AndSkillOps);
        yield return ("110CN Host M2 C96 open mailbox 188B N97, C95 64-bit claim with 188B N13 refresh and C134 mail deletion",
            OpenMailboxC96AndClaimMailC95AndChangeStateC134);
        yield return ("110CN Host M2 C324 recipient lookup 4B tail (no charId) and C94 player mail send with 188B N14 delta",
            RecipientLookupC324AndSendPlayerMailC94);
        yield return ("110CN B82 mail C94 refuses a stack in the first unopened material slot", () => MailSourceSlot(94,153,false));
        yield return ("110CN B82 mail C315 cannot debit crystals and postage for a closed second source", () => MailSourceSlot(315,176,false));
        yield return ("110CN B82 mail cross-account planning cannot use an unopened source", () => MailPlanSlot(true));
        yield return ("110CN B82 mail prepared append rechecks the attachment source against capacity", () => MailPlanSlot(false));
        yield return ("110CN B82 mail C94 permits the last open material slot", () => MailSourceSlot(94,152,true));
        yield return ("110CN B82 mail C315 permits a quick slot and a fixed shared crystal slot together", () => MailSourceSlot(315,8,true));
        yield return ("110CN B70 mail C94 same recipient case change cannot charge twice", () => RecipientCaseRetry(94, false, false));
        yield return ("110CN B70 mail C315 same recipient case change preserves escrow and quota", () => RecipientCaseRetry(315, false, false));
        yield return ("110CN B70 mail different recipient with the same sequence still gets a letter", () => RecipientCaseRetry(94, false, false, changeRecipient: true));
        yield return ("110CN B70 mail changed message remains a new send with the same sequence", () => RecipientCaseRetry(94, true, false));
        yield return ("110CN B70 mail same message with a new sequence remains a new send", () => RecipientCaseRetry(315, false, true));
        yield return ("110CN B55 mail C94 replay restores the remaining shared crystals", () => ReplaySharedCrystalMail(94, 4));
        yield return ("110CN B55 mail C94 replay clears the depleted shared slot", () => ReplaySharedCrystalMail(94, 20));
        yield return ("110CN B55 mail C315 replay restores ordinary and shared source slots together", () => ReplaySharedCrystalMail(315, 20));
        yield return ("110CN B55 mail Space 36 cannot alias ordinary materials or double debit a shared slot", RejectCrystalMailAliases);
        yield return ("110CN Host M2 mailbox regressions: entry unread N97+N99, tab=1 N2345/C2086, common45/pet7/medal38 claims, C134/C95 errors and Epic110 sealed/long-body mail",
            MailboxRegressions110);
        yield return ("110CN Host M2 C19 bag<->cargo/extended-cargo/intra-bag skips full N13 and uses 188B N14 on replay",
            OrdinaryBagCargoMoveSkipsFullN13AndReplaysWithN14);
        yield return ("110CN Host M2 C1421 reuses cached assets and C19 only emits N1360 when registered buff slots change",
            BuffRegistrationCacheAndSelectiveN1360);
        yield return ("110CN Host M2 N19 orders single-key commands before hold-key '&' commands and preserves 1024B N376 tail",
            SkillCommandRegistrationOrderAnd1024Locks);
    }

    private static async Task LateSyncAfterRosterReturn()
    {
        await using var h = new HostHarness();
        h.SeedCharacter(id: 1, name: "RosterHero", job: 0, level: 10, growType: 0, initialized: true);
        await h.EnterTownReadyAsync();
        await h.DispatchAsync(7, []);
        await h.DispatchAsync(7, []);
        var roster = h.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.Equal(LocalEntryPhase.CharacterList, roster.Phase);
        Check.True(roster.Selected is null);
        var persisted = h.Store.Account;
        h.Sent.Clear();

        await h.DispatchAsync(120, []);
        await h.DispatchAsync(143, [0, 31, 0, 0, 0, 1]);
        await Check.ThrowsAsync<ProtocolException>(async () => { await h.DispatchAsync(120, [1]); });
        Check.Equal(0, h.Sent.Count);
        Check.True(ReferenceEquals(roster, h.Session.Snapshot.Get<LocalAccountSnapshot>()));
        Check.True(ReferenceEquals(persisted, h.Store.Account));

        await h.DispatchAsync(8, [255, 255, 2]);
        await h.DispatchAsync(4, [0, 0]);
        await h.DispatchAsync(120, []);
        await h.DispatchAsync(120, []);
        Check.Equal(LocalEntryPhase.TownReady, h.Session.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
        Check.True(h.Sent.Any(p => p.Class == 0 && p.Opcode == 2));
    }

    private static async Task SeonWarpGateC36()
    {
        var store = new InMemoryM2Store();
        var routes = TownRouteCatalogTests.SeonWarpGateRoutes();
        var executor = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), routes);
        await using var session = new GameSession(8, new SeedModuleStateExecutor(executor));
        var actor = TownRouteCatalogTests.Character(110, 21191, 12121, 12122) with
            { Town = 168, Area = 1, X = 980, Y = 300, Direction = 5 };
        await session.SubmitAsync(new LocalLoginCommand());
        var ready = store.Account with { Phase = LocalEntryPhase.TownReady, Selected = actor, Characters = [actor] };
        using (var seed = await store.PrepareSaveAsync(store.Account, ready, false, default))
            seed.Commit();
        await session.SubmitAsync(new SeedModuleStateCommand(ready, new LocalChannelState(LocalChannelKind.Town, true)));

        using var entry = new LocalEntryModule(store, [], () => 0);
        var handler = entry.Routes(client110Bridge: true).Single(r => r.Key == RouteTableBuilder.GameKey(36)).Value;
        var sent = new List<WirePacket>();
        var context = new RouteContext(session, (raw, _) =>
        {
            sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        byte[] Body() => Convert.FromHexString("4E00000000000000AC03360105260000000100000000000005");
        async Task<RouteResult> Send(byte[] body, ushort sequence)
        {
            sent.Clear();
            return await handler.HandleAsync(MakeC2SPacket(36, body, sequence), context, default);
        }

        ushort sequence = 10;
        foreach (var (offset, value) in new (int, byte)[] { (8, 0xAD), (12, 6), (19, 1), (23, 1), (24, 6) })
        {
            byte[] rejected = Body();
            rejected[offset] = value;
            await Send(rejected, sequence++);
            var ack = sent.Single();
            Check.Equal((ushort)36, ack.Opcode);
            Check.Equal((byte)1, ack.Class);
            Check.Equal(11, ack.Body.Length);
            Check.Equal(actor.Revision, store.Account.Selected!.Revision);
        }

        Check.Equal("LocalEntryTownAreaChanged", (await Send(Body(), sequence++)).Outcome);
        Check.True(sent.Any(frame => frame.Opcode == 23) && sent.Any(frame => frame.Opcode == 24));
        var arrived = store.Account.Selected!;
        Check.Equal(new LocalTownPoint(78, 0, 940, 310, 5), LocalTownRules.Point(arrived));
        Check.Equal(actor.Revision + 1, arrived.Revision);

        Check.Equal("LocalEntryTownAreaReplay", (await Send(Body(), sequence)).Outcome);
        Check.Equal(arrived.Revision, store.Account.Selected!.Revision);
    }

    private static readonly string ResourceHashA = new('A', 64);
    private static readonly string ResourceHashB = new('B', 64);

    private static readonly LocalItemTemplate WeaponTemplate = new(
        100100, LocalItemKind.Weapon, 9, 64, 12, 1, 35, 1, 0xFFFF, ResourceHashA)
    {
        WeaponQualification = LocalWeaponQualification.None
    };

    private static readonly LocalItemTemplate WornWeaponTemplate = new(
        100200, LocalItemKind.Weapon, 9, 64, 12, 1, 35, 1, 0xFFFF, ResourceHashA)
    {
        WeaponQualification = LocalWeaponQualification.None
    };

    private static readonly LocalItemTemplate MaterialTemplate = new(
        2600001, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, ResourceHashA);

    private static readonly LocalItemTemplate ClearCubeTemplate = new(
        3037, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 100000, 0, 1, 0xFFFF, ResourceHashA);

    private static async Task EntryProjectionEmits188BagAnd1028CommandLock()
    {
        await using var h = new HostHarness();
        var wornWeapon = MakeWeaponAsset(WornWeaponTemplate, location: 3, slot: 12, quality: 55555);
        var bagWeapon = MakeWeaponAsset(WeaponTemplate, location: 0, slot: 9, quality: 77777);
        var bagMat = MakeStackAsset(MaterialTemplate, location: 0, slot: 121, count: 15);
        var personalCargoItem = MakeStackAsset(MaterialTemplate, location: 2, slot: 0, count: 7);
        var accountCargoItem = MakeStackAsset(MaterialTemplate, location: 12, slot: 0, count: 3);

        h.SeedCharacter(
            id: 1, name: "Hero110", job: 0, level: 10, growType: 0, initialized: false,
            gold: 25000, coin: 8, personalCargoCap: 16, accountCargoCap: 8, accountCargoGold: 4000,
            weapons: [wornWeapon, bagWeapon],
            items: [bagMat, personalCargoItem, accountCargoItem]);

        await h.LoginAndSelectAsync(0);
        h.Sent.Clear();

        // First C120: Selected -> TownLoading triggers initial 110CN skills + 188B inventory projection.
        await h.DispatchAsync(120, []);

        var account = h.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.True(account.Selected!.Gameplay.Initialized, "C120 must initialize gameplay profile");

        // Verify 1028B N376 command locks
        var n376 = h.Sent.Single(p => p.Class == 0 && p.Opcode == Client110SkillsMailPackets.CommandLockNoticeOpcode);
        Check.Equal(Client110SkillsMailPackets.CommandLockPacketBytes, n376.Body.Length);
        Check.Equal(1024u, BinaryPrimitives.ReadUInt32LittleEndian(n376.Body.AsSpan(0)));
        Check.Equal((byte)0xFF, n376.Body[4]);
        Check.Equal((byte)0, n376.Body[4 + 186]);
        Check.Equal((byte)0, n376.Body[4 + 187]);
        Check.True(n376.Body.AsSpan(516, 512).IndexOfAnyExcept((byte)0) < 0, "N376 legacy zero-extension tail must be zero");

        // Verify N19 skills notice follows N376
        var n19 = h.Sent.Single(p => p.Class == 0 && p.Opcode == 19);
        Check.True(n19.Body.Length > 4, "N19 skill protobuf must be non-empty");
        Check.True(h.Sent.IndexOf(n376) < h.Sent.IndexOf(n19), "N376 must precede N19");

        // Verify N13 ordinary bag (list=0, 2 wallets + 2 items = 4 rows * 188B + 5B header)
        var bag0 = h.Sent.Last(p => p.Class == 0 && p.Opcode == 13 && p.Body.Length >= 5 && p.Body[0] == 0);
        Check.Equal(5 + 4 * Client110AssetsPackets.ItemRowBytes, bag0.Body.Length);
        Check.Equal((ushort)4, BinaryPrimitives.ReadUInt16LittleEndian(bag0.Body.AsSpan(3)));
        Check.Equal(25000u, BinaryPrimitives.ReadUInt32LittleEndian(bag0.Body.AsSpan(5 + 6)));
        Check.Equal(8u, BinaryPrimitives.ReadUInt32LittleEndian(bag0.Body.AsSpan(5 + 188 + 6)));
        Check.Equal((ushort)9, BinaryPrimitives.ReadUInt16LittleEndian(bag0.Body.AsSpan(5 + 2 * 188)));
        Check.Equal(100100u, BinaryPrimitives.ReadUInt32LittleEndian(bag0.Body.AsSpan(5 + 2 * 188 + 2)));
        Check.True(bag0.Body.AsSpan(5 + 2 * 188 + 153, 35).IndexOfAnyExcept((byte)0) < 0, "188B item row tail must be zero");
        Check.Equal((ushort)121, BinaryPrimitives.ReadUInt16LittleEndian(bag0.Body.AsSpan(5 + 3 * 188)));
        Check.Equal(15u, BinaryPrimitives.ReadUInt32LittleEndian(bag0.Body.AsSpan(5 + 3 * 188 + 6)));

        // Verify N13 personal cargo (list=2, 1 item * 188B + 5B header + 1B tail=0)
        var cargo2 = h.Sent.Last(p => p.Class == 0 && p.Opcode == 13 && p.Body.Length >= 6 && p.Body[0] == 2);
        Check.Equal(6 + Client110AssetsPackets.ItemRowBytes, cargo2.Body.Length);
        Check.Equal((ushort)16, BinaryPrimitives.ReadUInt16LittleEndian(cargo2.Body.AsSpan(1)));
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(cargo2.Body.AsSpan(3)));
        Check.Equal((byte)0, cargo2.Body[^1]);

        // Verify N13 extended personal cargo (list=0x31, 5B empty)
        var cargo49 = h.Sent.Last(p => p.Class == 0 && p.Opcode == 13 && p.Body.Length >= 5 && p.Body[0] == 0x31);
        Check.Equal(5, cargo49.Body.Length);

        // Verify N13 account cargo (list=12, 9B header + 1 item * 188B)
        var cargo12 = h.Sent.Last(p => p.Class == 0 && p.Opcode == 13 && p.Body.Length >= 9 && p.Body[0] == 12);
        Check.Equal(9 + Client110AssetsPackets.ItemRowBytes, cargo12.Body.Length);
        Check.Equal((ushort)8, BinaryPrimitives.ReadUInt16LittleEndian(cargo12.Body.AsSpan(1)));
        Check.Equal(4000u, BinaryPrimitives.ReadUInt32LittleEndian(cargo12.Body.AsSpan(3)));
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(cargo12.Body.AsSpan(7)));

        // N14 must leave the account flag installed by Mode1/N1331 in place.
        var worn14 = h.Sent.Single(p => p.Class == 0 && p.Opcode == 14);
        Client110M2Tests.AssertOrdinaryWornRestore(worn14.Body);
        Check.Equal((ushort)12, BinaryPrimitives.ReadUInt16LittleEndian(worn14.Body.AsSpan(3)));
        Check.Equal(100200u, BinaryPrimitives.ReadUInt32LittleEndian(worn14.Body.AsSpan(3 + 2)));
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(worn14.Body.AsSpan(3 + 188 + 2)));

        // The second actor Mode1 refresh restores worn rows without repeating bag or skill initialization.
        h.Sent.Clear();
        await h.DispatchAsync(120, []);
        Check.Equal(LocalEntryPhase.TownReady, h.Session.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
        var readyActor = h.Sent.Single(p => p.Class == 0 && p.Opcode == 2 && p.Body.Length > 0 && p.Body[0] == 1);
        var readyWorn = h.Sent.Single(p => p.Class == 0 && p.Opcode == 14);
        Check.True(h.Sent.IndexOf(readyActor) < h.Sent.IndexOf(readyWorn), "TownReady must restore worn rows after actor Mode1");
        Check.Bytes(worn14.Body, readyWorn.Body);
        Check.True(h.Sent.All(p => p.Class != 0 || p.Opcode is not (13 or 19 or Client110SkillsMailPackets.CommandLockNoticeOpcode)),
            "TownReady must not repeat bag or skill initialization for this character");
    }

    private static async Task InitializedEntryEmitsN2082AndSkillsBeforeN124()
    {
        await using var h = new HostHarness();
        var wornWeapon = MakeWeaponAsset(WornWeaponTemplate, location: 3, slot: 12, quality: 55555);
        h.SeedCharacter(
            id: 1, name: "LiveHero110", job: 0, level: 110, growType: 51, initialized: true,
            gold: 25000, coin: 8, personalCargoCap: 16, accountCargoCap: 8, accountCargoGold: 4000,
            weapons: [wornWeapon]);

        await h.LoginAndSelectAsync(0);
        h.Sent.Clear();

        await h.DispatchAsync(120, []);

        var n124 = h.Sent.Single(p => p.Class == 0 && p.Opcode == LocalEntryPackets.SceneCompleteOpcode);
        var n2082 = h.Sent.Single(p => p.Class == 0 && p.Opcode == Client110PreferencePackets.DungeonAndLifeNpcStateNoticeOpcode);
        var n376 = h.Sent.Single(p => p.Class == 0 && p.Opcode == Client110SkillsMailPackets.CommandLockNoticeOpcode);
        var n19 = h.Sent.Single(p => p.Class == 0 && p.Opcode == 19);
        var n2Mode0 = h.Sent.First(p => p.Class == 0 && p.Opcode == 2 && p.Body.Length > 0 && p.Body[0] == 0);
        var n2Mode1 = h.Sent.First(p => p.Class == 0 && p.Opcode == 2 && p.Body.Length > 0 && p.Body[0] == 1);

        Check.True(h.Sent.IndexOf(n2Mode0) < h.Sent.IndexOf(n376), "N2 Mode0 must precede N376/N19 so local actor exists before skills arrive");
        Check.True(h.Sent.IndexOf(n376) < h.Sent.IndexOf(n19), "N376 must precede N19");
        Check.True(h.Sent.IndexOf(n19) < h.Sent.IndexOf(n2Mode1), "N19 must precede N2 Mode1 so weapon mastery passives exist before slot 12 weapon is equipped");
        Check.True(h.Sent.IndexOf(n2Mode1) < h.Sent.IndexOf(n124), "N2 Mode1 must precede N124");
        Check.True(h.Sent.IndexOf(n2082) < h.Sent.IndexOf(n124), "N2082 must precede N124 so DungeonAndLife tutorialMap is populated before town entry");
        Check.True(h.Sent.IndexOf(n19) < h.Sent.IndexOf(n124), "N19 must precede N124 so armor mastery flags are computed before town entry check");
        Check.Equal(25, n2082.Body.Length);
        Check.Equal((byte)1, n2082.Body[0]);
        Check.Equal(Client110PreferencePackets.DungeonAndLifeOpeningTutorialId, BinaryPrimitives.ReadUInt32LittleEndian(n2082.Body.AsSpan(1, 4)));
        Check.Equal((byte)1, n2082.Body[24]);
    }

    private static WirePacket CheckWeaponMove(HostHarness h, ushort bagSlot, params uint[] expectedRows)
    {
        Check.True(h.Sent.All(p => p.Class != 0 || p.Opcode != 13), "C19 must not rebuild the bag on equipment moves");
        var bag = h.Sent.Where(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0).ToArray();
        Check.Equal(expectedRows.Length, bag.Length);
        for (int i = 0; i < bag.Length; i++)
        {
            Check.Equal(3 + 188, bag[i].Body.Length);
            Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(bag[i].Body.AsSpan(1)));
            Check.Equal(bagSlot, BinaryPrimitives.ReadUInt16LittleEndian(bag[i].Body.AsSpan(3)));
            Check.Equal(expectedRows[i], BinaryPrimitives.ReadUInt32LittleEndian(bag[i].Body.AsSpan(5)));
        }
        var worn = h.Sent.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 3);
        var mode0 = h.Sent.Single(p => p.Class == 0 && p.Opcode == 2 && p.Body[0] == 0);
        var mode1 = h.Sent.Single(p => p.Class == 0 && p.Opcode == 2 && p.Body[0] == 1);
        var fame = h.Sent.Single(p => p.Class == 0 && p.Opcode == 2265);
        var specificity = h.Sent.Single(p => p.Class == 0 && p.Opcode == 2432);
        int ack = h.Sent.FindIndex(p => p.Class == 1 && p.Opcode == 19);
        Check.True(ack >= 0 && ack < h.Sent.IndexOf(bag[0]) && h.Sent.IndexOf(bag[^1]) < h.Sent.IndexOf(mode0)
            && h.Sent.IndexOf(mode0) < h.Sent.IndexOf(mode1) && h.Sent.IndexOf(mode1) < h.Sent.IndexOf(worn)
            && h.Sent.IndexOf(worn) < h.Sent.IndexOf(fame) && h.Sent.IndexOf(fame) < h.Sent.IndexOf(specificity));
        return worn;
    }

    private static async Task MoveEquipmentC19Refreshes188BagWornAndRejectsInvalid()
    {
        await using var h = new HostHarness();
        var bagWeapon = MakeWeaponAsset(WeaponTemplate, location: 0, slot: 9, quality: 88888);
        h.SeedCharacter(id: 1, name: "EquipHero", job: 0, level: 10, growType: 0, initialized: true,
            gold: 10000, coin: 2, weapons: [bagWeapon]);

        await h.EnterTownReadyAsync();
        h.Sent.Clear();

        // Equip weapon from bag (list=0, slot=9) to worn slot 12 (list=3, slot=12)
        await h.DispatchAsync(19, MoveBody(0, 9, WeaponTemplate.TemplateId, 1, 3, 12, 0, 0));

        var ackEquip = h.Sent.Single(p => p.Class == 1 && p.Opcode == 19);
        Check.Bytes(LocalAssetsPackets.MoveAccepted(0, 9, 1, 3, 12), ackEquip.Body);

        var wornAfterEquip = CheckWeaponMove(h, 9, uint.MaxValue);
        Client110M2Tests.AssertOrdinaryWornRestore(wornAfterEquip.Body);
        Check.Equal((ushort)12, BinaryPrimitives.ReadUInt16LittleEndian(wornAfterEquip.Body.AsSpan(3)));
        Check.Equal(WeaponTemplate.TemplateId, BinaryPrimitives.ReadUInt32LittleEndian(wornAfterEquip.Body.AsSpan(3 + 2)));

        // Verify 110CN Mode 1 and Mode 0 appearance refresh (Mode 0 carries 35B equipment summary)
        // and that Mode 1 precedes N14(list=3) so wornCount=0 does not wipe worn slots.
        var actorNotices = h.Sent.Where(p => p.Class == 0 && p.Opcode == 2).ToArray();
        var mode1 = actorNotices.Single(p => p.Body[0] == 1);
        Check.True(h.Sent.IndexOf(mode1) < h.Sent.IndexOf(wornAfterEquip),
            "110CN Mode 1 (wornCount=0) must precede N14(list=3) OrdinaryWornDelta");
        var mode0 = actorNotices.Single(p => p.Body[0] == 0);
        Check.Equal((byte)1, mode0.Body[3]); // ServerGroup=1

        // Unequip weapon back to bag slot 9 (native unequip: empty source bag slot 9, target worn slot 12, count=1)
        h.Sent.Clear();
        await h.DispatchAsync(19, MoveBody(0, 9, 0, 1, 3, 12, WeaponTemplate.TemplateId, 0));

        var ackUnequip = h.Sent.Single(p => p.Class == 1 && p.Opcode == 19);
        Check.Bytes(LocalAssetsPackets.MoveAccepted(0, 9, 1, 3, 12), ackUnequip.Body);

        var wornAfterUnequip = CheckWeaponMove(h, 9, WeaponTemplate.TemplateId);
        Client110M2Tests.AssertOrdinaryWornRestore(wornAfterUnequip.Body);
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(wornAfterUnequip.Body.AsSpan(3 + 2)));

        // Invalid C19 (mismatched source template) -> MoveRejected + 188B slot reassertion (no 153B frame)
        h.Sent.Clear();
        await h.DispatchAsync(19, MoveBody(0, 9, 999999, 1, 3, 12, 0, 0));

        var ackReject = h.Sent.Single(p => p.Class == 1 && p.Opcode == 19);
        Check.Bytes(LocalAssetsPackets.MoveRejected110(0, 3), ackReject.Body);
        foreach (var n14 in h.Sent.Where(p => p.Class == 0 && p.Opcode == 14))
        {
            ushort count = BinaryPrimitives.ReadUInt16LittleEndian(n14.Body.AsSpan(1));
            Check.Equal(3 + count * Client110AssetsPackets.ItemRowBytes, n14.Body.Length);
        }

        // Dragging directly from worn to bag uses the resolved destination in ACK19.
        h.Sent.Clear();
        await h.DispatchAsync(19, MoveBody(0, 9, WeaponTemplate.TemplateId, 1, 3, 12, 0, 0));
        h.Sent.Clear();
        await h.DispatchAsync(19, MoveBody(3, 12, WeaponTemplate.TemplateId, 1, 0, 11, 0, 0));
        CheckWeaponMove(h, 11, WeaponTemplate.TemplateId);

        // In a loaded room, both slot corrections must avoid actor recreation.
        var account = h.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var room = new LocalDungeonRoom(0, 0, 901, [new(11, 1, 0)]);
        var definition = new LocalDungeonDefinition(3, 1, 0, 0, 0, room) { ResourceHash = ResourceHashA };
        var run = new LocalDungeonState(account.OwnerGuid, account.Epoch, account.Selected!.Id,
            LocalDungeonPhase.Ready, 2, [3], definition) { RunId = Guid.NewGuid(), Room = room,
            InitializedRooms = ImmutableHashSet.Create(((byte)0, (byte)0)) };
        await h.SeedStateAsync(run);
        h.Sent.Clear();
        await h.DispatchAsync(19, MoveBody(0, 11, WeaponTemplate.TemplateId, 1, 3, 12, 0, 0));
        Check.True(h.Sent.Select(p => p.Opcode).SequenceEqual(new ushort[] { 19, 14, 14 }));
        Check.Equal((byte)0, h.Sent[1].Body[0]);
        Check.Equal((ushort)11, BinaryPrimitives.ReadUInt16LittleEndian(h.Sent[1].Body.AsSpan(3)));
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(h.Sent[1].Body.AsSpan(5)));
        Check.Equal((byte)3, h.Sent[2].Body[0]);
        Check.Equal(WeaponTemplate.TemplateId, BinaryPrimitives.ReadUInt32LittleEndian(h.Sent[2].Body.AsSpan(5)));
        Check.Equal(run.RunId, h.Session.Snapshot.Get<LocalDungeonState>()!.RunId);
    }

    private static async Task ExtendedCargoBuff()
    {
        await using var h = new HostHarness(withBuffRegistration: true);
        var bag = MakeWeaponAsset(WeaponTemplate, 0, 9, 77777);
        h.SeedCharacter(1, "BuffVault", 0, 110, 0, true, weapons: [bag]);
        await h.EnterTownReadyAsync();
        await h.DispatchAsync(1421, [10, 0, 38, 50, 255, 255]);
        await h.DispatchAsync(1421, [10, 0, 12, 0, 9, 0]);
        h.Sent.Clear();
        await h.DispatchAsync(19, MoveBody(0, 9, WeaponTemplate.TemplateId, 1, 49, 4, 0, 0));
        Check.Equal((byte)1, h.Sent.Single(p => p.Opcode == 19).Body[0]);
        Check.False(h.Sent.Any(p => p.Opcode is 13 or 1361));
        Check.Bytes([1, 12, 49, 4, 0], h.Sent.Single(p => p.Opcode == 1360).Body[61..66]);
        Check.Bytes([1, 12, 49, 4, 0], LocalBuffRegistrationModule.EntryEquipment(h.Store.Account, h.Session, client110: true)![61..66]);
        Check.Bytes([0, 12, 49, 255, 255], LocalBuffRegistrationModule.EntryEquipment(h.Store.Account, h.Session)![61..66]);
        Check.Throws<ProtocolException>(() => LocalBuffRegistrationPackets.Equipment([new(12, 49, 4)]));
        async Task Register(byte list, ushort slot, bool accepted, bool active)
        {
            h.Sent.Clear();
            await h.DispatchAsync(1421, new PacketWriter(6).U16(10).U8(12).U8(list).U16(slot).Bytes());
            Check.Bytes(accepted ? [1] : [0, 0, 0], h.Sent.Single(p => p.Opcode == 1421).Body);
            var restored = h.Sent.Where(p => p.Opcode == 1361).ToArray();
            Check.Equal(2, restored.Length);
            Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(restored[0].Body));
            Check.Equal((ushort)10, BinaryPrimitives.ReadUInt16LittleEndian(restored[1].Body));
            Check.Bytes(active ? [1, 12, 49, 4, 0] : [0, 12, 50, 255, 255], restored[1].Body[63..68]);
        }
        await Register(49, ushort.MaxValue, false, true);
        await Register(50, ushort.MaxValue, true, false);
        await Register(49, 4, true, true);
        await Register(12, 4, false, true);
        await Register(49, 5, false, true);
        Check.Equal(bag.Weapon.InstanceId, h.Store.Account.Selected!.Gameplay.BuffRegistration!.Items[12]);
        h.Sent.Clear();
        await h.DispatchAsync(1492, [1, 0]);
        var preview = h.Sent.Single(p => p.Class == 1 && p.Opcode == 1492);
        Check.Bytes([1, 1, 0, 10, 0, 1, 12, 49, 4, 0], preview.Body[..10]);

        await h.DispatchAsync(7, []);
        await h.DispatchAsync(8, [255, 255, 2]);
        await h.DispatchAsync(4, [0, 0]);
        h.Sent.Clear();
        await h.DispatchAsync(120, []);
        await h.DispatchAsync(120, []);
        var restored = h.Sent.Last(p => p.Opcode == 1361);
        Check.Equal((ushort)10, BinaryPrimitives.ReadUInt16LittleEndian(restored.Body));
        Check.Bytes([1, 12, 49, 4, 0], restored.Body[63..68]);
    }

    private static async Task LockedWeaponSwap()
    {
        await using var h = new HostHarness();
        var worn = MakeWeaponAsset(WornWeaponTemplate, 3, 12, 55555);
        worn = worn with { Attributes = worn.Attributes! with { Locked = true } };
        var bag = MakeWeaponAsset(WeaponTemplate, 0, 9, 88888);
        h.SeedCharacter(id: 1, name: "LockHero", job: 0, level: 10, growType: 0, initialized: true,
            gold: 10000, coin: 2, weapons: [worn, bag]);
        await h.EnterTownReadyAsync();
        foreach (var (id, oldBag, oldSlot, newBag, newSlot) in new[]
            { (WeaponTemplate.TemplateId, (byte)3, (ushort)12, (byte)0, (ushort)9),
              (WornWeaponTemplate.TemplateId, (byte)0, (ushort)9, (byte)3, (ushort)12) })
        {
            h.Sent.Clear();
            await h.DispatchAsync(19, MoveBody(0, 9, id, 1, 3, 12, 0, 0));
            var rows = h.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Weapons;
            Check.Equal(newBag, rows.Single(w => w.Attributes!.Locked).Location);
            Check.Equal(WornWeaponTemplate.TemplateId, rows.Single(w => w.Attributes!.Locked).Weapon.TemplateId);
            var locks = h.Sent.Where(p => p.Class == 0 && p.Opcode is 251 or 252).ToArray();
            Check.Equal(2, locks.Length);
            Check.Bytes(Client110ItemLockPackets.ItemUnlockNotice(oldBag, oldSlot), locks[0].Body);
            Check.Bytes(Client110ItemLockPackets.ItemLockListNotice([new(newBag, newSlot, 1, 0)]), locks[1].Body);
        }
    }

    private static async Task MoveEquipmentC19SwapsEquippedWhenDestinationTemplateZero()
    {
        await using var h = new HostHarness();
        var wornWeapon = MakeWeaponAsset(WornWeaponTemplate, location: 3, slot: 12, quality: 55555);
        var bagWeapon = MakeWeaponAsset(WeaponTemplate, location: 0, slot: 9, quality: 88888);
        h.SeedCharacter(id: 1, name: "SwapHero", job: 0, level: 10, growType: 0, initialized: true,
            gold: 10000, coin: 2, weapons: [wornWeapon, bagWeapon]);

        await h.EnterTownReadyAsync();
        h.Sent.Clear();

        // 110CN client sends 0->3 Count=1 DestinationTemplate=0 DestinationStack=0 even when 3:12 already holds a weapon.
        byte[] swap = MoveBody(0, 9, WeaponTemplate.TemplateId, 1, 3, 12, 0, 0);
        ushort sequence = await h.DispatchAsync(19, swap);
        var ackSwap = h.Sent.Single(p => p.Class == 1 && p.Opcode == 19);
        Check.Bytes(LocalAssetsPackets.MoveAccepted(0, 9, 1, 3, 12), ackSwap.Body);

        // On 0 <-> 3 equipment swaps, ACK19 already swapped the slot on the client;
        // send the replacement N14 directly without a preceding delete N14 so the client does not pop an acquire toast.
        var wornAfterSwap = CheckWeaponMove(h, 9, WornWeaponTemplate.TemplateId);
        Client110M2Tests.AssertOrdinaryWornRestore(wornAfterSwap.Body);
        Check.Equal((ushort)12, BinaryPrimitives.ReadUInt16LittleEndian(wornAfterSwap.Body.AsSpan(3)));
        Check.Equal(WeaponTemplate.TemplateId, BinaryPrimitives.ReadUInt32LittleEndian(wornAfterSwap.Body.AsSpan(3 + 2)));

        long revision = h.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Revision;
        h.Sent.Clear();
        await h.DispatchWithSeqAsync(19, swap, sequence);
        Check.Bytes(wornAfterSwap.Body, CheckWeaponMove(h, 9, WornWeaponTemplate.TemplateId).Body);
        Check.Equal(revision, h.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);

        // Strict source template validation must remain enforced (wrong SourceTemplate is still rejected).
        h.Sent.Clear();
        await h.DispatchAsync(19, MoveBody(0, 9, 999999, 1, 3, 12, 0, 0));
        var ackReject = h.Sent.Single(p => p.Class == 1 && p.Opcode == 19);
        Check.Bytes(LocalAssetsPackets.MoveRejected110(0, 3), ackReject.Body);

        // The requested empty slot is in fact occupied. The owner selects 10
        // for unequip, and the projection must preserve the original slot 9.
        h.Sent.Clear();
        await h.DispatchAsync(19, MoveBody(0, 9, 0, 1, 3, 12, WeaponTemplate.TemplateId, 0));
        Check.Bytes(Convert.FromHexString("01000A0001000000030C00"), h.Sent.Single(p => p.Class == 1 && p.Opcode == 19).Body);
        var redirect = h.Sent.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0).Body;
        Check.Equal(3 + 2 * 188, redirect.Length);
        Check.Equal((ushort)9, BinaryPrimitives.ReadUInt16LittleEndian(redirect.AsSpan(3)));
        Check.Equal(WornWeaponTemplate.TemplateId, BinaryPrimitives.ReadUInt32LittleEndian(redirect.AsSpan(5)));
        Check.Equal((ushort)10, BinaryPrimitives.ReadUInt16LittleEndian(redirect.AsSpan(3 + 188)));
        Check.Equal(WeaponTemplate.TemplateId, BinaryPrimitives.ReadUInt32LittleEndian(redirect.AsSpan(5 + 188)));
    }

    private static async Task DiscardAndSkillMaterialConsumeC18EmitsAck18And188Bag()
    {
        await using var h = new HostHarness();
        var bagMat = MakeStackAsset(MaterialTemplate, location: 0, slot: 121, count: 10);
        var clearCube = MakeStackAsset(ClearCubeTemplate, location: 0, slot: 367, count: 20);
        var bagWeapon = MakeWeaponAsset(WeaponTemplate, location: 0, slot: 9, quality: 77777);
        h.SeedCharacter(id: 1, name: "DiscardHero", job: 0, level: 10, growType: 0, initialized: true,
            gold: 5000, coin: 1, weapons: [bagWeapon], items: [bagMat, clearCube]);

        await h.EnterTownReadyAsync();
        h.Sent.Clear();

        // 1) Action=1 ordinary discard (4 units of 2600001 at slot 121) -> protobuf ACK18 + 188B N13
        byte[] discardBody = BuildC18Body(list: 0, context: 0, state: 0,
            new LocalDiscardRow(Action: 1, Slot: 121, Template: MaterialTemplate.TemplateId, Count: 4));

        // Also verify 110CN PacketCodec 16B zero-padding round-trip for C18 before dispatch
        byte[] material = Enumerable.Range(0, LocalChannelInformationPackets.CodecMaterialLength)
            .Select(i => (byte)((i * 13 + 7) & 0xFF)).ToArray();
        using (var crypto = new Client110PacketCrypto(material))
        {
            byte[] wire = Client110PacketCodec.EncodeGameC2S(1, Client110AssetsPackets.DiscardCommandOpcode, 1, discardBody, crypto);
            var decoded = Client110PacketCodec.DecodeGameC2S(wire, crypto);
            Check.Bytes(discardBody, decoded.Body);
        }

        await h.DispatchAsync(Client110AssetsPackets.DiscardCommandOpcode, discardBody);

        var ack18 = h.Sent.Single(p => p.Class == 1 && p.Opcode == 18);
        Check.Bytes(LocalInventoryDiscardPackets.Accepted([new LocalDiscardRow(1, 121, MaterialTemplate.TemplateId, 4)]), ack18.Body);

        var bagAfterDiscard = h.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 0);
        // 2 wallet rows + weapon(9) + material(121, count=6) + clearCube(367, count=20) = 5 rows * 188B + 5B header
        Check.Equal(5 + 5 * Client110AssetsPackets.ItemRowBytes, bagAfterDiscard.Body.Length);
        ushort rowCount = BinaryPrimitives.ReadUInt16LittleEndian(bagAfterDiscard.Body.AsSpan(3));
        Check.Equal((ushort)5, rowCount);
        Check.Equal((ushort)121, BinaryPrimitives.ReadUInt16LittleEndian(bagAfterDiscard.Body.AsSpan(5 + 3 * 188)));
        Check.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(bagAfterDiscard.Body.AsSpan(5 + 3 * 188 + 6)));

        // 2) Unauthorized discard (weapon 100100 not in discard catalog) -> Rejected ACK18 + announcement, no N13
        h.Sent.Clear();
        byte[] forbiddenBody = BuildC18Body(list: 0, context: 0, state: 0,
            new LocalDiscardRow(Action: 1, Slot: 9, Template: WeaponTemplate.TemplateId, Count: 1));
        await h.DispatchAsync(Client110AssetsPackets.DiscardCommandOpcode, forbiddenBody);

        var ackReject = h.Sent.Single(p => p.Class == 1 && p.Opcode == 18);
        Check.Bytes(LocalInventoryDiscardPackets.Rejected(), ackReject.Body);
        Check.True(h.Sent.All(p => p.Opcode != 13), "Rejected C18 must not emit N13");

        // 3) Action=2 colorless clear cube skill material consumption in a ready dungeon room -> SkillMaterialAccepted + 188B N13
        var account = h.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var room = new LocalDungeonRoom(0, 0, 100001, []);
        var def = new LocalDungeonDefinition(100001, 10, 0, 0, 0, room) { ResourceHash = ResourceHashA };
        var dungeonRun = new LocalDungeonState(h.Session.Id, account.Epoch, account.Selected!.Id, LocalDungeonPhase.Ready, 1, [100001], def, 1)
        {
            RunId = Guid.NewGuid(),
            Room = room,
            InitializedRooms = ImmutableHashSet.Create((room.X, room.Y))
        };
        await h.SeedStateAsync(dungeonRun);
        h.Sent.Clear();

        byte[] skillCubeBody = BuildC18Body(list: 0, context: 0, state: 1,
            new LocalDiscardRow(Action: 2, Slot: 367, Template: ClearCubeTemplate.TemplateId, Count: 2));
        await h.DispatchAsync(Client110AssetsPackets.DiscardCommandOpcode, skillCubeBody);

        var ackSkill = h.Sent.Single(p => p.Class == 1 && p.Opcode == 18);
        Check.Bytes(LocalInventoryDiscardPackets.SkillMaterialAccepted([new LocalDiscardRow(2, 367, 3037, 2)]), ackSkill.Body);

        var bagAfterSkill = h.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 0);
        Check.Equal(5 + 5 * Client110AssetsPackets.ItemRowBytes, bagAfterSkill.Body.Length);
        Check.Equal((ushort)367, BinaryPrimitives.ReadUInt16LittleEndian(bagAfterSkill.Body.AsSpan(5 + 4 * 188)));
        Check.Equal(18u, BinaryPrimitives.ReadUInt32LittleEndian(bagAfterSkill.Body.AsSpan(5 + 4 * 188 + 6)));
    }

    private static byte[] BuildC18Body(uint list, uint context, byte state, params LocalDiscardRow[] rows)
    {
        var message = new List<byte>();
        static void WriteVarint(List<byte> buf, uint value)
        {
            while (value >= 128)
            {
                buf.Add((byte)((value & 127) | 128));
                value >>= 7;
            }
            buf.Add((byte)value);
        }

        message.Add(16); WriteVarint(message, list);
        foreach (var row in rows)
        {
            var entry = new List<byte>();
            entry.Add(8); WriteVarint(entry, row.Action);
            entry.Add(16); WriteVarint(entry, row.Slot);
            entry.Add(24); WriteVarint(entry, row.Template);
            entry.Add(32); WriteVarint(entry, row.Count);
            message.Add(26); WriteVarint(message, (uint)entry.Count);
            message.AddRange(entry);
        }
        message.Add(32); WriteVarint(message, context);

        byte[] body = new byte[5 + message.Count];
        BinaryPrimitives.WriteUInt32LittleEndian(body, (uint)message.Count);
        message.CopyTo(body, 4);
        body[^1] = state;
        return body;
    }

    private static async Task SortInventoryC20Refreshes188AndHandlesMissingSnapshot()
    {
        await using var h = new HostHarness();
        var bagMat = MakeStackAsset(MaterialTemplate, location: 0, slot: 121, count: 42);
        h.SeedCharacter(id: 1, name: "SortHero", job: 0, level: 10, growType: 0, initialized: true,
            gold: 12345, coin: 3, items: [bagMat]);

        await h.EnterTownReadyAsync();
        h.Sent.Clear();

        // Case A: Non-protobuf C20 on ordinary bag (list=0) with real snapshot and real slot permutation
        // Put material at slot 125 and sort it forward to slot 121 (positions[121]=125, positions[125]=121)
        var bagMat2 = MakeStackAsset(MaterialTemplate, location: 0, slot: 125, count: 7);
        var cargoMat = MakeStackAsset(MaterialTemplate, location: 2, slot: 5, count: 9);
        var acctCargoMat = MakeStackAsset(MaterialTemplate, location: 12, slot: 6, count: 11);
        await using var sortHarness = new HostHarness();
        sortHarness.SeedCharacter(id: 2, name: "PermSort", job: 0, level: 10, growType: 0, initialized: true,
            gold: 1000, coin: 1, personalCargoCap: 8, accountCargoCap: 8, items: [bagMat2, cargoMat, acctCargoMat]);
        await sortHarness.EnterTownReadyAsync();
        sortHarness.Sent.Clear();

        var permBag = Enumerable.Range(0, 128).Select(i => (ushort)i).ToArray();
        permBag[121] = 125;
        permBag[125] = 121;
        var bagWriter = new PacketWriter(4 + permBag.Length * 2).U8(0).U8(3).U16((ushort)permBag.Length);
        foreach (ushort p in permBag) bagWriter.U16(p);
        await sortHarness.DispatchAsync(20, bagWriter.Bytes());
        var afterBag = sortHarness.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal((ushort)121, afterBag.Items.Single(r => r.Location == 0).Slot);

        // Personal cargo (list=2) sort: move slot 5 -> slot 0
        sortHarness.Sent.Clear();
        var permCargo = Enumerable.Range(0, 8).Select(i => (ushort)i).ToArray();
        permCargo[0] = 5;
        permCargo[5] = 0;
        var cargoWriter = new PacketWriter(4 + permCargo.Length * 2).U8(2).U8(20).U16((ushort)permCargo.Length);
        foreach (ushort p in permCargo) cargoWriter.U16(p);
        await sortHarness.DispatchAsync(20, cargoWriter.Bytes());
        var afterCargo = sortHarness.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal((ushort)0, afterCargo.Items.Single(r => r.Location == 2).Slot);

        // Account cargo (list=12) sort: move slot 6 -> slot 1
        sortHarness.Sent.Clear();
        var permAcct = Enumerable.Range(0, 8).Select(i => (ushort)i).ToArray();
        permAcct[1] = 6;
        permAcct[6] = 1;
        var acctWriter = new PacketWriter(4 + permAcct.Length * 2).U8(12).U8(20).U16((ushort)permAcct.Length);
        foreach (ushort p in permAcct) acctWriter.U16(p);
        await sortHarness.DispatchAsync(20, acctWriter.Bytes());
        var afterAcct = sortHarness.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal((ushort)1, afterAcct.Items.Single(r => r.Location == 12).Slot);

        byte[] c20Bag = new PacketWriter(10).U8(0).U8(1).U16(3).U16(2).U16(0).U16(1).Bytes();
        await h.DispatchAsync(20, c20Bag);

        Check.Equal(2, h.Sent.Count);
        Check.Equal((byte)0, h.Sent[0].Class);
        Check.Equal((ushort)13, h.Sent[0].Opcode);
        Check.Equal(5 + 3 * Client110AssetsPackets.ItemRowBytes, h.Sent[0].Body.Length);
        Check.Equal(12345u, BinaryPrimitives.ReadUInt32LittleEndian(h.Sent[0].Body.AsSpan(5 + 6)));
        Check.Equal((ushort)121, BinaryPrimitives.ReadUInt16LittleEndian(h.Sent[0].Body.AsSpan(5 + 2 * 188)));
        Check.Equal((byte)1, h.Sent[1].Class);
        Check.Equal((ushort)20, h.Sent[1].Opcode);
        Check.Bytes(LocalInventorySortPackets.Accepted(0), h.Sent[1].Body);

        // Case B: Non-protobuf C20 on extended cargo (list=0x31) emits 188B N13(0x31) and valid ACK20
        h.Sent.Clear();
        byte[] c20Ext = new PacketWriter(8).U8(0x31).U8(0).U16(2).U16(1).U16(0).Bytes();
        await h.DispatchAsync(20, c20Ext);

        Check.Equal(2, h.Sent.Count);
        Check.Equal((ushort)13, h.Sent[0].Opcode);
        Check.Equal((byte)0x31, h.Sent[0].Body[0]);
        Check.Equal((ushort)20, h.Sent[1].Opcode);
        Check.Bytes(LocalInventorySortPackets.Accepted(2), h.Sent[1].Body);

        // Case C: Missing LocalAssetsSnapshot still replies with valid empty 188B N13 + ACK20 without throwing
        await using var emptySession = new GameSession(8, new NoOpExecutor());
        var frames = new List<WirePacket>();
        var ctx = new RouteContext(emptySession, (raw, _) =>
        {
            frames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };
        var sortHandler = Client110AssetsSkillsModule.Routes([]).Single(r => r.Key.Opcode == 20).Value;
        var packet = MakeC2SPacket(20, c20Bag, sequence: 7);
        await sortHandler.HandleAsync(packet, ctx, CancellationToken.None);

        Check.Equal(2, frames.Count);
        Check.Equal((ushort)13, frames[0].Opcode);
        Check.Equal(5 + 2 * Client110AssetsPackets.ItemRowBytes, frames[0].Body.Length);
        Check.Equal((ushort)20, frames[1].Opcode);
        Check.Bytes(LocalInventorySortPackets.Accepted(0), frames[1].Body);
    }

    private static async Task CooldownLayoutOnEntry()
    {
        await using var h = new HostHarness();
        h.SeedCharacter(1, "CooldownA", 0, 10, 0, false);
        h.SeedCharacter(2, "CooldownB", 0, 10, 0, true);
        await h.EnterTownReadyAsync();

        WirePacket Notice(ushort opcode) => h.Sent.Single(p => p.Class == 0 && p.Opcode == opcode);
        int settings = h.Sent.FindLastIndex(p => p.Class == 0 && p.Opcode == 173);
        Check.True(settings >= 0 && settings < h.Sent.IndexOf(Notice(2314)), "N173 must not replace the cooldown widget options");
        Check.True(h.Sent.IndexOf(Notice(19)) < h.Sent.IndexOf(Notice(2314)));
        Check.True(h.Sent.IndexOf(Notice(2314)) < h.Sent.IndexOf(Notice(2315)));
        Check.Bytes(new byte[30], Notice(2314).Body);
        Check.Bytes([0, 0, 0, 0], Notice(2315).Body);

        byte[] shared = new PacketWriter(14).U16(0).U16(1).U16(1).U16(0).U16(3500).U16(8500).U16(1).Bytes();
        byte[] personal = new PacketWriter(14).U16(1).U16(2).U16(0).U16(1).U16(3000).U16(8000).U16(0).Bytes();
        static byte[] Save(byte scope, byte[] layout) => new PacketWriter(48)
            .Raw(Enumerable.Repeat((byte)0xa5, 29).ToArray()).Raw(layout).U8(scope).U32(2).Bytes();
        h.Sent.Clear();
        var seq = await h.DispatchAsync(2077, Save(1, shared));
        var ack = h.Sent.Single(p => p.Class == 1 && p.Opcode == 2077 && p.Sequence == seq);
        Check.Bytes(new PacketWriter(49).U8(1).Raw(new byte[29]).Raw(shared).U8(1).U32(2).Bytes(), ack.Body);
        await h.DispatchAsync(2077, Save(0, personal));
        var saved = h.Store.Account;
        await h.DispatchAsync(2077, Save(0, personal));
        Check.True(ReferenceEquals(saved, h.Store.Account), "replaying a layout must not write again");
        Check.Bytes(shared, saved.KeyProfiles110.AccountCooldown.ToArray());
        Check.Bytes(personal, saved.KeyProfiles110.CharacterCooldowns[1].ToArray());
        var json = System.Text.Json.JsonSerializer.Serialize(saved.KeyProfiles110);
        Check.True(saved.KeyProfiles110.Same(System.Text.Json.JsonSerializer.Deserialize<Client110KeyProfiles>(json)!));
        Check.True(Client110KeyProfiles.Empty.Same(System.Text.Json.JsonSerializer.Deserialize<Client110KeyProfiles>(
            """{"Layout":0,"Characters":{}}""")!));
        var rebound = Client110KeyProfiles.Apply(saved, new LocalSaveHotkeysCommand([9]) { Layout110 = 1 });
        Check.Bytes(personal, rebound.KeyProfiles110.CharacterCooldowns[1].ToArray());
        h.Sent.Clear();
        await h.DispatchAsync(2077, new byte[48]);
        await h.DispatchAsync(2077, Save(2, personal));
        await h.DispatchAsync(2077, Save(0, personal)[..47]);
        await h.DispatchAsync(2077, Save(0, Enumerable.Repeat((byte)255, 14).ToArray()));
        Check.True(h.Sent.Count == 0 && ReferenceEquals(saved, h.Store.Account));

        var locks = new byte[1024];
        locks[4] = 10;
        locks[700] = 0x5a;
        await h.DispatchAsync(439, Client110SkillsMailPackets.CommandLockNotice(locks));
        Check.True(h.Sent.All(p => p.Opcode is not (2314 or 2315)));
        async Task SelectAgain(ushort slot)
        {
            await h.DispatchAsync(7, []);
            await h.DispatchAsync(8, [255, 255, 2]);
            await h.DispatchAsync(4, new PacketWriter(2).U16(slot).Bytes());
            h.Sent.Clear();
            await h.DispatchAsync(120, []);
            await h.DispatchAsync(120, []);
        }
        await SelectAgain(0);
        Check.Bytes([0, 0, 1, 0], Notice(2315).Body);
        Check.Bytes(shared, Notice(2314).Body[16..]);
        var expected = Client110SkillsMailPackets.CommandLockNotice(locks);
        personal.CopyTo(expected, 4 + 512);
        Check.Bytes(expected, Notice(376).Body);
        Check.Bytes(locks, h.Store.Account.Selected!.Gameplay.CommandLocks!.Value.ToArray());
        await SelectAgain(1);
        Check.Bytes([0, 0, 0, 0], Notice(2315).Body);
        Check.Bytes(shared, Notice(2314).Body[16..]);
        Check.Bytes(new byte[14], Notice(376).Body[516..530]);
        h.Sent.Clear();
        await h.DispatchAsync(120, []);
        Check.True(h.Sent.All(p => p.Opcode is not (2314 or 2315)));
        await SelectAgain(0);
        await h.DispatchAsync(2077, Save(1, shared));
        Check.True(h.Store.Account.KeyProfiles110.CharacterCooldowns.IsEmpty);

        var options = new byte[506];
        options[0xdb * 2] = 8;
        shared.CopyTo(options, 0xe8 * 2);
        personal.CopyTo(locks, 512);
        var legacy = Client110PreferencePackets.RestoreUiLayout(options, locks, [], false);
        Check.Bytes(shared, legacy.Account[16..]);
        Check.Equal((byte)8, legacy.Account[0]);
        Check.Equal((byte)0, legacy.Scope[2]);
        options[0xe7 * 2] = 1;
        Check.Equal((byte)1, Client110PreferencePackets.RestoreUiLayout(options, locks, [], false).Scope[2]);
        Check.Equal((byte)0, Client110PreferencePackets.RestoreUiLayout([], locks[..512], [], false).Scope[2]);
    }

    private static async Task CommandLocksC439AndManualCommandsC331AndSkillOps()
    {
        await using var h = new HostHarness();
        h.SeedCharacter(id: 1, name: "SkillHero", job: 0, level: 10, growType: 0, initialized: false);

        await h.EnterTownReadyAsync();
        h.Sent.Clear();

        // 1. C439 1028B command lock save -> stores first 512B, replies 1028B N376 + ACK439 [1]
        byte[] flags1024 = new byte[1024];
        Array.Fill(flags1024, (byte)0xFF);
        flags1024[186] = 0;
        flags1024[187] = 0;
        flags1024[42] = 0x5A;
        flags1024[700] = 0xA5;
        byte[] c439Body = Client110SkillsMailPackets.CommandLockNotice(flags1024);

        await h.DispatchAsync(Client110SkillsMailPackets.CommandLockSaveOpcode, c439Body);

        var n376 = h.Sent.Single(p => p.Class == 0 && p.Opcode == Client110SkillsMailPackets.CommandLockNoticeOpcode);
        Check.Equal(Client110SkillsMailPackets.CommandLockPacketBytes, n376.Body.Length);
        Check.Bytes(c439Body, n376.Body);

        var ack439 = h.Sent.Single(p => p.Class == 1 && p.Opcode == Client110SkillsMailPackets.CommandLockSaveOpcode);
        Check.Bytes([1], ack439.Body);

        var savedLocks = h.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.CommandLocks;
        Check.True(savedLocks.HasValue, "C439 must persist full 1024B command lock snapshot");
        Check.Equal(Client110SkillsMailPackets.CommandLockBytes, savedLocks!.Value.Length);
        Check.Bytes(flags1024, savedLocks.Value.ToArray());

        // 2. C331 valid manual command save -> strict 1B ACK331 [1] (not 100-cap normalized list!)
        h.Sent.Clear();
        byte[] c331Valid = Convert.FromHexString("010A0003080808"); // count=1, skillId=10, keys=[8,8,8]
        await h.DispatchAsync(Client110SkillsMailPackets.ManualCommandSaveOpcode, c331Valid);

        var ack331Ok = h.Sent.Single(p => p.Class == 1 && p.Opcode == Client110SkillsMailPackets.ManualCommandSaveOpcode);
        Check.Bytes(Client110SkillsMailPackets.ManualCommandAccepted(), ack331Ok.Body);
        var savedCommands = h.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SkillCommands!;
        Check.Bytes([8, 8, 8], savedCommands[10].ToArray());

        // 3. C331 unlearned skill -> strict 3B ACK331 [0, errLo, errHi]
        h.Sent.Clear();
        byte[] c331Bad = Convert.FromHexString("016300020102"); // skillId=99 (unlearned)
        await h.DispatchAsync(Client110SkillsMailPackets.ManualCommandSaveOpcode, c331Bad);

        var ack331Err = h.Sent.Single(p => p.Class == 1 && p.Opcode == Client110SkillsMailPackets.ManualCommandSaveOpcode);
        Check.Equal(3, ack331Err.Body.Length);
        Check.Equal((byte)0, ack331Err.Body[0]);
        Check.Equal((ushort)7, BinaryPrimitives.ReadUInt16LittleEndian(ack331Err.Body.AsSpan(1)));

        // 4. C28 skill slot swap (slot 0 <-> slot 1) -> ACK28 only (no N19)
        h.Sent.Clear();
        byte[] c28Body = new PacketWriter(12).U8(0).U8(0).U8(1).I32(-1).U8(0).U32(0).Bytes();
        await h.DispatchAsync(28, c28Body);

        Check.Equal(1, h.Sent.Count);
        Check.Equal((byte)1, h.Sent[0].Class);
        Check.Equal((ushort)28, h.Sent[0].Opcode);
        Check.Bytes(LocalSkillsPackets.SlotAccepted(0, 0, 1), h.Sent[0].Body);

        // 5. C778 post-reset quick-slot sync -> N19 + ACK778
        h.Sent.Clear();
        byte[] c778Body = new byte[28];
        c778Body[26] = 1; // context=1 read-only sync
        await h.DispatchAsync(778, c778Body);

        Check.True(h.Sent.Any(p => p.Class == 0 && p.Opcode == 19), "C778 emits N19");
        var ack778 = h.Sent.Single(p => p.Class == 1 && p.Opcode == 778);
        Check.Bytes(LocalSkillQuickSlotSortPackets.Accepted(), ack778.Body);
    }

    private static async Task OpenMailboxC96AndClaimMailC95AndChangeStateC134()
    {
        await using var h = new HostHarness();
        var attachedMat = MakeStackAsset(MaterialTemplate, location: 0, slot: 121, count: 5);
        var mail = new LocalMail(
            MailId: 700,
            DeliveryKey: "test-mail-700",
            Fingerprint: "fp-700",
            Sender: "Seria",
            Title: "Reward",
            Body: "Enjoy 110CN",
            Gold: 5000,
            Created: 1700000100,
            Attachments: [new LocalMailAttachment(7001, attachedMat, Claimed: false)]);
        var mailbox = new LocalMailboxState([mail], ImmutableDictionary<string, LocalMailDeliveryReceipt>.Empty);

        h.SeedCharacter(id: 1, name: "MailHero", job: 0, level: 10, growType: 0, initialized: true,
            gold: 1000, coin: 1, mailbox: mailbox);

        await h.EnterTownReadyAsync();
        h.Sent.Clear();

        // 1. C96 open mailbox (1B tab=0) -> 4B ACK96 + 188B N97
        await h.DispatchAsync(Client110SkillsMailPackets.OpenMailboxOpcode, [0]);

        var ack96 = h.Sent.Single(p => p.Class == 1 && p.Opcode == Client110SkillsMailPackets.OpenMailboxOpcode);
        Check.Bytes(Client110SkillsMailPackets.OpenMailboxAccepted(0, notLoaded: 0), ack96.Body);

        var n97 = h.Sent.Single(p => p.Class == 0 && p.Opcode == Client110SkillsMailPackets.MailListNoticeOpcode);
        var r = new PacketReader(n97.Body);
        Check.Equal((byte)1, r.U8()); // summaryCount
        Check.Equal((byte)0, r.U8()); // continuation
        Check.Equal(7001L, r.I64());  // claimId
        Check.Equal(0, r.I32());      // senderCharacterId
        Check.Equal("Seria", Encoding.ASCII.GetString(r.Block(29)));
        Check.Equal(5000u, r.U32());  // gold
        Check.Equal(MaterialTemplate.TemplateId, r.U32());
        Check.Equal((byte)1, r.U8()); // hasItem
        Check.Equal(5u, r.U32());     // stack count
        _ = r.U16(); _ = r.U8(); _ = r.U32(); _ = r.U8(); _ = r.U8(); _ = r.U16();
        byte[] core188 = r.Raw(Client110AssetsPackets.ItemRowBytes).ToArray();
        Check.Equal(MaterialTemplate.TemplateId, BinaryPrimitives.ReadUInt32LittleEndian(core188.AsSpan(2)));
        Check.Equal(5u, BinaryPrimitives.ReadUInt32LittleEndian(core188.AsSpan(6)));
        Check.True(core188.AsSpan(153, 35).IndexOfAnyExcept((byte)0) < 0, "N97 188B item row tail must be zero");
        Check.Equal(0u, r.U32());
        Check.Equal(700L, r.I64());   // mailId
        Check.Equal((byte)0, r.U8());
        Check.Equal((ushort)0, r.U16()); // notLoaded
        Check.Equal((ushort)1, r.U16()); // letterCount
        Check.Equal(700L, r.I64());
        Check.Equal(0, r.I32());
        Check.Equal("Seria", Encoding.ASCII.GetString(r.Block(29)));
        Check.Equal("Enjoy 110CN", Encoding.ASCII.GetString(r.Block(511)));
        Check.Equal(1700000100u, r.U32());
        Check.Equal((ushort)1, r.U16()); // unread
        Check.Equal((byte)0, r.U8());
        r.End();

        // 2. C95 64-bit claim (tab=0, count=1, claimId=7001) -> ACK95 + 188B N14 bag delta (gold + claimed item) + N97 refresh
        h.Sent.Clear();
        byte[] c95Body = new PacketWriter(13).U8(0).U32(1).I64(7001).Bytes();
        await h.DispatchAsync(Client110SkillsMailPackets.ReceiveMailOpcode, c95Body);

        var ack95 = h.Sent.Single(p => p.Class == 1 && p.Opcode == Client110SkillsMailPackets.ReceiveMailOpcode);
        Check.Bytes(Client110SkillsMailPackets.ReceiveMailAccepted(0, [(700L, 7001L)]), ack95.Body);

        var bagAfterClaim = h.Sent.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0);
        ushort deltaCount = BinaryPrimitives.ReadUInt16LittleEndian(bagAfterClaim.Body.AsSpan(1));
        Check.Equal((ushort)2, deltaCount); // wallet gold row (slot 0) + claimed material row
        Check.Equal(3 + 2 * Client110AssetsPackets.ItemRowBytes, bagAfterClaim.Body.Length);
        Check.Equal(6000u, BinaryPrimitives.ReadUInt32LittleEndian(bagAfterClaim.Body.AsSpan(3 + 6))); // 1000 + 5000 gold
        Check.Equal(MaterialTemplate.TemplateId, BinaryPrimitives.ReadUInt32LittleEndian(bagAfterClaim.Body.AsSpan(3 + 188 + 2)));
        Check.Equal(5u, BinaryPrimitives.ReadUInt32LittleEndian(bagAfterClaim.Body.AsSpan(3 + 188 + 6)));

        var n97AfterClaim = h.Sent.Single(p => p.Class == 0 && p.Opcode == Client110SkillsMailPackets.MailListNoticeOpcode);
        Check.Equal((byte)0, n97AfterClaim.Body[0]); // summaryCount=0 (fully claimed)

        // 3. C134 delete claimed letter (state=0) -> ACK134 + empty N97
        h.Sent.Clear();
        byte[] c134Body = new PacketWriter(14).U32(1).I64(700).U16(0).Bytes();
        await h.DispatchAsync(Client110SkillsMailPackets.MailStateChangeOpcode, c134Body);

        var ack134 = h.Sent.Single(p => p.Class == 1 && p.Opcode == Client110SkillsMailPackets.MailStateChangeOpcode);
        Check.Bytes(LocalCommercePackets.MailChanged([700L], 0), ack134.Body);
        var n97AfterDelete = h.Sent.Single(p => p.Class == 0 && p.Opcode == Client110SkillsMailPackets.MailListNoticeOpcode);
        Check.Equal((byte)0, n97AfterDelete.Body[0]);
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(n97AfterDelete.Body.AsSpan(4)));
    }

    private static async Task RecipientLookupC324AndSendPlayerMailC94()
    {
        await using var h = new HostHarness();
        var stackForSend = MakeStackAsset(MaterialTemplate, location: 0, slot: 121, count: 10);
        h.SeedCharacter(id: 1, name: "Sender110", job: 0, level: 10, growType: 0, initialized: true,
            gold: 100000, coin: 1, items: [stackForSend]);
        h.SeedCharacter(id: 2, name: "Recv110", job: 2, level: 85, growType: 3, initialized: true,
            gold: 5000, coin: 0);

        await h.EnterTownReadyAsync();
        h.Sent.Clear();

        // 1. C324 recipient lookup (exact native fields) -> 110CN ACK324 with 4B zero tail and no charId
        byte[] c324Body = new PacketWriter(16).Block(Encoding.ASCII.GetBytes("Recv110")).U8(1).Bytes();
        await h.DispatchAsync(Client110SkillsMailPackets.RecipientLookupOpcode, c324Body);

        var ack324 = h.Sent.Single(p => p.Class == 1 && p.Opcode == Client110SkillsMailPackets.RecipientLookupOpcode);
        byte[] expectedAck324 = Client110SkillsMailPackets.RecipientFound("Recv110", group: 1, level: 85, job: 2, growType: 3);
        Check.Bytes(expectedAck324, ack324.Body);
        Check.Bytes([0, 0, 0, 0], ack324.Body.AsSpan(ack324.Body.Length - 4, 4).ToArray());

        // 1b. C324 with 16B zero block padding (simulating decrypted 110CN slot-2 frame) succeeds identically
        h.Sent.Clear();
        byte[] c324Padded = new byte[16];
        c324Body.CopyTo(c324Padded, 0);
        await h.DispatchAsync(Client110SkillsMailPackets.RecipientLookupOpcode, c324Padded);
        var ack324Padded = h.Sent.Single(p => p.Class == 1 && p.Opcode == Client110SkillsMailPackets.RecipientLookupOpcode);
        Check.Bytes(expectedAck324, ack324Padded.Body);

        // 1c. C324 missing recipient -> rejected with native error 21
        h.Sent.Clear();
        byte[] c324Missing = new PacketWriter(16).Block(Encoding.ASCII.GetBytes("Nobody")).U8(0).Bytes();
        await h.DispatchAsync(Client110SkillsMailPackets.RecipientLookupOpcode, c324Missing);
        var ack324Miss = h.Sent.Single(p => p.Class == 1 && p.Opcode == Client110SkillsMailPackets.RecipientLookupOpcode);
        Check.Bytes(LocalCommercePackets.Rejected(21), ack324Miss.Body);

        // 2. C94 ordinary player mail send (gold=1000 + attachment slot 121 count=4) -> ACK94 [1] + N14 containing only the changed rows
        h.Sent.Clear();
        byte[] c94Body = new PacketWriter(64)
            .Block(Encoding.ASCII.GetBytes("Recv110"))
            .U32(1000)                      // gold
            .U8(0).U16(121).U32(MaterialTemplate.TemplateId).U32(4) // 1 attachment
            .Block(Encoding.ASCII.GetBytes("Hello 110CN"))
            .U32(0)                         // specialRecipient
            .U8(1)                          // recipientServer = mailServerGroup
            .Bytes();
        await h.DispatchAsync(94, c94Body);

        var ack94 = h.Sent.Single(p => p.Class == 1 && p.Opcode == 94);
        Check.Bytes(LocalPlayerMailPackets.Accepted(), ack94.Body);

        // Fee for 1 attachment + 1000 gold = 1000 + (1000 * 5 / 100) = 1050; total debit = 2050 -> remaining gold = 97950
        Check.True(!h.Sent.Any(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 0));
        var bagDelta = h.Sent.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0);
        Check.True(h.Sent.IndexOf(ack94) < h.Sent.IndexOf(bagDelta));
        Check.Equal(3 + 2 * Client110AssetsPackets.ItemRowBytes, bagDelta.Body.Length);
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(bagDelta.Body.AsSpan(1)));
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(bagDelta.Body.AsSpan(3)));
        Check.Equal(97950u, BinaryPrimitives.ReadUInt32LittleEndian(bagDelta.Body.AsSpan(3 + 6)));
        int attachmentRow = 3 + Client110AssetsPackets.ItemRowBytes;
        Check.Equal((ushort)121, BinaryPrimitives.ReadUInt16LittleEndian(bagDelta.Body.AsSpan(attachmentRow)));
        Check.Equal(MaterialTemplate.TemplateId, BinaryPrimitives.ReadUInt32LittleEndian(bagDelta.Body.AsSpan(attachmentRow + 2)));
        Check.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(bagDelta.Body.AsSpan(attachmentRow + 6)));

        // Recipient received the mail with gold=1000 and 4 attached items
        var recipient = h.Store.Account.Characters.Single(c => c.Id == 2);
        var delivered = recipient.Gameplay.Mailbox.Mails.Single();
        Check.Equal("Sender110", delivered.Sender);
        Check.Equal("Hello 110CN", delivered.Body);
        Check.Equal(1000u, delivered.Gold);
        Check.Equal(4u, delivered.Attachments.Single().Asset.Count);
    }

    private static async Task MailSourceSlot(ushort opcode, ushort slot, bool open)
    {
        await using var h = new HostHarness();
        var material = MakeStackAsset(MaterialTemplate, 0, slot, 10);
        var crystal = MakeStackAsset(ClearCubeTemplate, 0, 367, 20);
        h.SeedCharacter(1, "Sender110", 0, 110, 0, true, gold: 100000, items: [material, crystal]);
        h.SeedCharacter(2, "Recv110", 2, 85, 3, true);
        await h.EnterTownReadyAsync();
        h.Sent.Clear();
        var before = h.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        var quota = h.Store.Account.Selected!.Gameplay.MailSendQuota;
        var request = new PacketWriter(64).Block("Recv110"u8).U32(1000);
        if (opcode == 315) request.U8(2).U8(36).U16(367).U32(ClearCubeTemplate.TemplateId).U32(2);
        request.U8(0).U16(slot).U32(MaterialTemplate.TemplateId).U32(4);
        ushort seq = await h.DispatchAsync(opcode, request.Block("parcel"u8).U32(0).U8(1).Bytes());
        var ack = h.Sent.Single(p => p.Class == 1 && p.Opcode == opcode && p.Sequence == seq);
        var after = h.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        var mailbox = h.Store.Account.Characters.Single(c => c.Id == 2).Gameplay.Mailbox;
        if (!open)
        {
            Check.True(ack.Body is [0, _, _]);
            Check.Equal(1, h.Sent.Count);
            Check.True(LocalItemRules.SameAssets(before, after));
            Check.True(mailbox.Mails.IsEmpty && h.Session.Snapshot.Get<LocalPlayerMailReplay>() is null);
            Check.Equal(quota, h.Store.Account.Selected!.Gameplay.MailSendQuota);
            return;
        }
        Check.Bytes([1], ack.Body);
        Check.Equal(opcode == 315 ? 96950L : 97950L, after.Gold);
        Check.Equal(6u, after.Items.Single(r => r.InstanceId == material.InstanceId).Count);
        Check.Equal(opcode == 315 ? 18u : 20u, after.Items.Single(r => r.InstanceId == crystal.InstanceId).Count);
        Check.Equal(opcode == 315 ? 2 : 1, mailbox.Mails.Single().Attachments.Length);
    }

    private static async Task MailPlanSlot(bool crossAccount)
    {
        await using var h = new HostHarness();
        h.SeedCharacter(1, "Sender110", 0, 110, 0, true, gold: 100000,
            items: [MakeStackAsset(MaterialTemplate, 0, 153, 10)]);
        h.SeedCharacter(2, "Recv110", 2, 85, 3, true);
        await h.EnterTownReadyAsync();
        var account = h.Store.Account;
        var assets = h.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        var command = new LocalPlayerMailSendCommand(33, "Recv110", 0, [new(0,153,MaterialTemplate.TemplateId,4)], "parcel");
        var policy = new TestPlayerMailPolicy();
        var opened = assets with { BagExpansion = 8 };
        var id = Guid.NewGuid();
        if (crossAccount)
        {
            var other = new LocalAccountSnapshot("cloud:92", Guid.NewGuid(), 1, LocalEntryPhase.CharacterList,
                [account.Characters.Single(c => c.Id == 2)], null);
            LocalPlayerMailPlan Plan(LocalAssetsSnapshot source) =>
                LocalPlayerMailRules.PlanToRecipient(account, source, other, 2, command, policy, 1770000000, id);
            Check.Equal(6u, Plan(opened).Assets.Items.Single().Count);
            Check.Throws<LocalPlayerMailRejectedException>(() => Plan(assets));
            return;
        }
        var plan = LocalPlayerMailRules.Plan(account, opened, command, policy, 1770000000, id);
        LocalPlayerMailValidation.ValidatePlan(account, opened, plan);
        // Keep the proposed capacity equal to the actual one so only source eligibility differs.
        var closed = plan with { Assets = plan.Assets with { BagExpansion = assets.BagExpansion } };
        Check.Throws<InvalidDataException>(() => LocalPlayerMailValidation.ValidatePlan(account, assets, closed));
    }

    private static async Task RecipientCaseRetry(ushort opcode, bool changeBody, bool changeSequence, bool changeRecipient = false)
    {
        await using var h = new HostHarness();
        h.SeedCharacter(1, "Sender110", 0, 110, 0, true, gold: 100000,
            items: [MakeStackAsset(MaterialTemplate, 0, 121, 10)]);
        h.SeedCharacter(2, "Recv110", 2, 85, 3, true);
        if (changeRecipient) h.SeedCharacter(3, "Recv111", 2, 85, 3, true);
        await h.EnterTownReadyAsync();
        h.Sent.Clear();
        byte[] Body(string name, string text)
        {
            var builder = new PacketWriter(64).Block(Encoding.ASCII.GetBytes(name)).U32(1000);
            if (opcode == 315) builder.U8(1);
            return builder.U8(0).U16(121).U32(MaterialTemplate.TemplateId).U32(4)
                .Block(Encoding.ASCII.GetBytes(text)).U32(0).U8(1).Bytes();
        }
        ushort seq = await h.DispatchAsync(opcode, Body("Recv110", "hello"));
        Check.Bytes([1], h.Sent.Single(p => p.Class == 1 && p.Opcode == opcode).Body);
        var before = h.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        var first = h.Store.Account.Characters.Single(c => c.Id == 2).Gameplay.Mailbox.Mails.Single();
        h.Sent.Clear();
        ushort second = changeSequence ? (ushort)(seq + 1) : seq;
        var result = await h.DispatchWithSeqAsync(opcode, Body(changeRecipient ? "Recv111" : "rECV110", changeBody ? "Hello" : "hello"), second);
        bool replay = !changeSequence && !changeBody && !changeRecipient;
        Check.Equal(replay ? "Client110PlayerMailReplayed" : "Client110PlayerMailSent", result.Outcome);
        var assets = h.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        var letters = h.Store.Account.Characters.Single(c => c.Id == 2).Gameplay.Mailbox.Mails;
        Check.Equal(replay || changeRecipient ? 1 : 2, letters.Length);
        if (changeRecipient)
            Check.Equal(4u, h.Store.Account.Characters.Single(c => c.Id == 3).Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.Count);
        Check.Equal(first.Attachments.Single().Asset.InstanceId,
            letters.Single(m => m.MailId == first.MailId).Attachments.Single().Asset.InstanceId);
        Check.Equal(replay ? 97950L : 95900L, assets.Gold);
        Check.Equal(replay ? 6u : 2u, assets.Items.Single(row => row.Slot == 121).Count);
        Check.Equal(replay, LocalItemRules.SameAssets(before, assets));
        Check.Equal(replay ? 1000L : 2000L, (long)h.Store.Account.Selected!.Gameplay.MailSendQuota.SentGold);
        Check.Bytes([1], h.Sent.Single(p => p.Class == 1 && p.Opcode == opcode && p.Sequence == second).Body);
        Check.Equal(1, h.Sent.Count(p => p.Class == 0 && p.Opcode == 14));
    }

    private static async Task ReplaySharedCrystalMail(ushort opcode, uint sent)
    {
        await using var h = new HostHarness();
        var crystal = MakeStackAsset(ClearCubeTemplate, 0, 367, 20);
        var material = MakeStackAsset(MaterialTemplate, 0, 121, 10);
        h.SeedCharacter(1, "Sender110", 0, 110, 0, true, gold: 100000, items: [crystal, material]);
        h.SeedCharacter(2, "Recv110", 2, 85, 3, true);
        await h.EnterTownReadyAsync();
        h.Sent.Clear();
        bool batch = opcode == 315;
        var request = new PacketWriter(64).Block("Recv110"u8).U32(0);
        if (batch) request.U8(2);
        request.U8(36).U16(367).U32(ClearCubeTemplate.TemplateId).U32(sent);
        if (batch) request.U8(0).U16(121).U32(MaterialTemplate.TemplateId).U32(3);
        byte[] body = request.Block("crystals"u8).U32(0).U8(1).Bytes();

        ushort sequence = await h.DispatchAsync(opcode, body);
        var first = h.Sent.Single(p => p.Class == 0 && p.Opcode == 14).Body;
        int rows = batch ? 3 : 2;
        Check.Equal(3 + rows * Client110AssetsPackets.ItemRowBytes, first.Length);
        Check.Equal(batch ? 98000u : 99000u, BinaryPrimitives.ReadUInt32LittleEndian(first.AsSpan(9)));
        int crystalRow = 3 + (rows - 1) * Client110AssetsPackets.ItemRowBytes;
        Check.Equal((ushort)367, BinaryPrimitives.ReadUInt16LittleEndian(first.AsSpan(crystalRow)));
        Check.Equal(sent == 20 ? uint.MaxValue : ClearCubeTemplate.TemplateId,
            BinaryPrimitives.ReadUInt32LittleEndian(first.AsSpan(crystalRow + 2)));
        Check.Equal(20u - sent, BinaryPrimitives.ReadUInt32LittleEndian(first.AsSpan(crystalRow + 6)));
        if (batch)
        {
            int materialRow = 3 + Client110AssetsPackets.ItemRowBytes;
            Check.Equal((ushort)121, BinaryPrimitives.ReadUInt16LittleEndian(first.AsSpan(materialRow)));
            Check.Equal(7u, BinaryPrimitives.ReadUInt32LittleEndian(first.AsSpan(materialRow + 6)));
        }

        // Drop the first response and retry the exact command through the same session owner.
        var committed = h.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        var receipt = h.Session.Snapshot.Get<LocalPlayerMailReplay>()!;
        h.Sent.Clear();
        var result = await h.DispatchWithSeqAsync(opcode, body, sequence);
        Check.Equal("Client110PlayerMailReplayed", result.Outcome);
        Check.Equal(2, h.Sent.Count);
        Check.True(h.Sent[0].Class == 1 && h.Sent[0].Opcode == opcode && h.Sent[0].Sequence == sequence);
        Check.Bytes([1], h.Sent[0].Body);
        Check.True(h.Sent[1] is { Class: 0, Opcode: 14 });
        Check.Bytes(first, h.Sent[1].Body);
        Check.True(LocalItemRules.SameAssets(committed, h.Session.Snapshot.Get<LocalAssetsSnapshot>()!));
        var mail = h.Store.Account.Characters.Single(c => c.Id == 2).Gameplay.Mailbox.Mails.Single();
        Check.Equal(receipt.Result.MailId, mail.MailId);
        Check.Equal(sent, mail.Attachments.Single(a => a.Asset.Slot == 367).Asset.Count);
    }

    private static async Task RejectCrystalMailAliases()
    {
        await using var h = new HostHarness();
        h.SeedCharacter(1, "Sender110", 0, 110, 0, true, gold: 100000,
            items: [MakeStackAsset(ClearCubeTemplate, 0, 367, 20), MakeStackAsset(MaterialTemplate, 0, 121, 10)]);
        h.SeedCharacter(2, "Recv110", 2, 85, 3, true);
        await h.EnterTownReadyAsync();
        var before = h.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        foreach (bool duplicate in new[] { false, true })
        {
            h.Sent.Clear();
            var request = new PacketWriter(64).Block("Recv110"u8).U32(0).U8(2)
                .U8(36).U16(367).U32(ClearCubeTemplate.TemplateId).U32(1);
            if (duplicate) request.U8(0).U16(367).U32(ClearCubeTemplate.TemplateId).U32(1);
            else request.U8(36).U16(121).U32(MaterialTemplate.TemplateId).U32(1);
            await h.DispatchAsync(315, request.Block("invalid"u8).U32(0).U8(1).Bytes());
            Check.True(h.Sent.Single() is { Class: 1, Opcode: 315, Body: [0, _, _] });
            Check.True(LocalItemRules.SameAssets(before, h.Session.Snapshot.Get<LocalAssetsSnapshot>()!));
            Check.True(h.Store.Account.Characters.Single(c => c.Id == 2).Gameplay.Mailbox.Mails.IsEmpty);
        }
    }

    private static async Task MailboxRegressions110()
    {
        // 1. M2 进城未读红点 (N97+N99) + M3 tab=1 快递邮包发 N2345 不清 N97 + C2086 安全拒绝 + M1/M4 共用库存45/宠物7/勋章38 领取刷新 + M6 C134/C95 错误码
        var commonTemplate = new LocalItemTemplate(10345004, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, ResourceHashA)
        {
            AccountCommonInventory = true
        };
        var petConsumableTemplate = new LocalItemTemplate(2600099, LocalItemKind.Stackable, LocalItemRules.FirstPetConsumableSlot, LocalItemRules.LastPetConsumableSlot, ushort.MaxValue, 1000, 0, 1, 0xFFFF, ResourceHashA)
        {
            PetConsumable = true
        };
        var medalTemplate = new LocalItemTemplate(900001, LocalItemKind.Equipment, 9, 64, 32, 1, 0, 1, 0xFFFF, ResourceHashA)
        {
            WornSlotIsNative = true
        };

        var commonAsset = MakeStackAsset(commonTemplate, location: LocalItemRules.CommonInventoryLocation, slot: 0, count: 12);
        var petAsset = MakeStackAsset(petConsumableTemplate, location: LocalItemRules.PetConsumableLocation, slot: LocalItemRules.FirstPetConsumableSlot, count: 3);
        var medalAsset = new LocalItemAsset(Guid.NewGuid(), medalTemplate, 1, LocalMedalInventory.Location, 0,
            new LocalItemAttributes(54321, 0), ImmutableArray.Create(new byte[119]), []);

        var mailCommon = new LocalMail(801, "m-801", "fp-801", "Seria", "Common", "Common45", 0, 1700000201,
            [new LocalMailAttachment(8001, commonAsset)]);
        var mailPetMedal = new LocalMail(802, "m-802", "fp-802", "Seria", "PetMedal", "Pet7AndMedal38", 0, 1700000202,
            [new LocalMailAttachment(8002, petAsset), new LocalMailAttachment(8003, medalAsset)]);
        // 额外 11 封纯文本邮件用于验证 C134 保存第 11 封返回原生错误码 105
        var extraTextMails = Enumerable.Range(1, 11).Select(i =>
            new LocalMail(810 + i, $"m-text-{i}", $"fp-text-{i}", "Seria", "Note", $"Text {i}", 0, (uint)(1700000210 + i), [])).ToArray();
        var mailbox = new LocalMailboxState([mailCommon, mailPetMedal, .. extraTextMails], ImmutableDictionary<string, LocalMailDeliveryReceipt>.Empty);

        await using (var h = new HostHarness())
        {
            h.SeedCharacter(id: 1, name: "MailHero110", job: 0, level: 110, growType: 0, initialized: true,
                gold: 1000, coin: 1, mailbox: mailbox);

            // 首次 C120 进城即下发 188B N97 + N99 (未读=13)
            await h.LoginAndSelectAsync(0);
            h.Sent.Clear();
            await h.DispatchAsync(120, []);
            Check.True(h.Sent.Any(p => p.Class == 0 && p.Opcode == Client110SkillsMailPackets.MailListNoticeOpcode), "110CN entry must emit initial N97");
            var entryN99 = h.Sent.Single(p => p.Class == 0 && p.Opcode == 99);
            Check.Bytes([(byte)13, 0], entryN99.Body);
            await h.DispatchAsync(120, []); // -> TownReady

            // M3: C96(tab=1) 发 ACK96(tab=1, 0) + 5B 空 N2345，绝不发空 N97！
            h.Sent.Clear();
            await h.DispatchAsync(Client110SkillsMailPackets.OpenMailboxOpcode, [1]);
            Check.Bytes(Client110SkillsMailPackets.OpenMailboxAccepted(1, 0),
                h.Sent.Single(p => p.Class == 1 && p.Opcode == Client110SkillsMailPackets.OpenMailboxOpcode).Body);
            Check.True(!h.Sent.Any(p => p.Class == 0 && p.Opcode == Client110SkillsMailPackets.MailListNoticeOpcode),
                "C96(tab=1) must NEVER emit empty N97");
            var n2345 = h.Sent.Single(p => p.Class == 0 && p.Opcode == Client110SkillsMailPackets.FedExMailListNoticeOpcode);
            Check.Bytes([0, 0, 0, 0, 0], n2345.Body);

            // M3: C2086 (FedEx 状态变更) 走协议路由并安全返回 ACK2086(err=22) + 空 N2345；且 Codec 正确裁剪 16B 块加密尾零
            byte[] c2086 = new PacketWriter(14).U32(1).I64(9999).U16(0).Bytes();
            byte[] c2086Padded = new byte[16];
            c2086.CopyTo(c2086Padded, 0);
            Check.Equal(14, Client110PacketCodec.TrimKnownC2SPadding(1, Client110SkillsMailPackets.FedExMailStateChangeOpcode, c2086Padded).Length);
            h.Sent.Clear();
            await h.DispatchAsync(Client110SkillsMailPackets.FedExMailStateChangeOpcode, c2086);
            Check.Bytes(LocalCommercePackets.Rejected(22),
                h.Sent.Single(p => p.Class == 1 && p.Opcode == Client110SkillsMailPackets.FedExMailStateChangeOpcode).Body);
            Check.Bytes([0, 0, 0, 0, 0],
                h.Sent.Single(p => p.Class == 0 && p.Opcode == Client110SkillsMailPackets.FedExMailListNoticeOpcode).Body);

            // M6: C134 删除尚有未领附件的邮件返回原生错误码 22 (0x16)
            h.Sent.Clear();
            await h.DispatchAsync(Client110SkillsMailPackets.MailStateChangeOpcode, new PacketWriter(14).U32(1).I64(801).U16(0).Bytes());
            Check.Bytes(LocalCommercePackets.Rejected(22), h.Sent.Single(p => p.Class == 1 && p.Opcode == 134).Body);

            // M1: C95 领取共用库存材料 (AccountCommonInventory -> location=45, slot=0) 并推送 188B N13(list=45)
            h.Sent.Clear();
            await h.DispatchAsync(Client110SkillsMailPackets.ReceiveMailOpcode, new PacketWriter(13).U8(0).U32(1).I64(8001).Bytes());
            Check.Bytes(Client110SkillsMailPackets.ReceiveMailAccepted(0, [(801L, 8001L)]),
                h.Sent.Single(p => p.Class == 1 && p.Opcode == Client110SkillsMailPackets.ReceiveMailOpcode).Body);
            var n13Common = h.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body.Length >= 3 && p.Body[0] == LocalItemRules.CommonInventoryLocation);
            Check.Equal(3 + Client110AssetsPackets.ItemRowBytes, n13Common.Body.Length);
            var storedCommon = h.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single(r => r.Location == LocalItemRules.CommonInventoryLocation);
            Check.Equal((ushort)0, storedCommon.Slot);
            Check.Equal(12u, storedCommon.Count);

            // M4: C95 领取宠物消耗品 (location=7) 与勋章 (location=38)，分别刷新 188B N13(list=7) 与 N13(list=38)
            h.Sent.Clear();
            await h.DispatchAsync(Client110SkillsMailPackets.ReceiveMailOpcode, new PacketWriter(21).U8(0).U32(2).I64(8002).I64(8003).Bytes());
            Check.True(h.Sent.Any(p => p.Class == 0 && p.Opcode == 13 && p.Body.Length >= 3 && p.Body[0] == LocalItemRules.PetConsumableLocation),
                "Claiming pet consumable must refresh N13(list=7)");
            Check.True(h.Sent.Any(p => p.Class == 0 && p.Opcode == 13 && p.Body.Length >= 3 && p.Body[0] == LocalMedalInventory.Location),
                "Claiming medal must refresh N13(list=38)");

            // M6: C134 保存前 10 封成功，保存第 11 封返回客户端原生错误码 105 (0x69)；删含未领附件邮件返回 22 (0x16)
            h.Sent.Clear();
            var save10 = new PacketWriter();
            save10.U32(10);
            for (int i = 1; i <= 10; i++) save10.I64(810 + i);
            save10.U16(3);
            await h.DispatchAsync(Client110SkillsMailPackets.MailStateChangeOpcode, save10.Bytes());
            Check.Equal((byte)1, h.Sent.Single(p => p.Class == 1 && p.Opcode == 134).Body[0]);

            h.Sent.Clear();
            await h.DispatchAsync(Client110SkillsMailPackets.MailStateChangeOpcode, new PacketWriter(14).U32(1).I64(821).U16(3).Bytes());
            Check.Bytes(LocalCommercePackets.Rejected(105), h.Sent.Single(p => p.Class == 1 && p.Opcode == 134).Body);

            // M2 兜底: LocalCommerceModule.ProjectMailboxAsync 在 Client110Bridge=true 下必须自动转发 188B N97
            h.Sent.Clear();
            await LocalCommerceModule.ProjectMailboxAsync(h.Context, 77, h.Session.Snapshot.Get<LocalAccountSnapshot>()!, CancellationToken.None, opening: true);
            var bridgedN97 = h.Sent.Single(p => p.Class == 0 && p.Opcode == Client110SkillsMailPackets.MailListNoticeOpcode);
            Check.True(bridgedN97.Body.Length > 0);
        }

        // 2. M5 + M6: 带 Epic110Options 封装装备邮寄 + 110CN 超过 255 字符(300B<=510B)正文 + 收件人邮箱满 100 封返回中文提示
        var sealed110Template = new LocalItemTemplate(10040099, LocalItemKind.Equipment, 9, 64, 14, 1, 35, 105, 0xFFFF, ResourceHashA)
        {
            WornSlotIsNative = true, PvfGiftItem = true, InitialSealed = true
        };
        var epic110 = new LocalEpic110OptionState(OptionExp: 0x0A0B0C0D0E0F1011UL, Option0: 111, Option1: 222, IsMistGear: true, ExtraFlags: 3);
        var sealedRaw = new byte[119];
        sealedRaw[13] = 1;
        sealedRaw[114] = 0x12; // 模拟 110CN 尾字节
        var sealed110 = new LocalItemAsset(Guid.NewGuid(), sealed110Template, 1, 0, 9,
            new LocalItemAttributes(77777, 35, Binding: 1) { Epic110Options = epic110 }, sealedRaw.ToImmutableArray(), []);

        await using (var h = new HostHarness())
        {
            h.SeedCharacter(id: 1, name: "Sender110B", job: 0, level: 110, growType: 0, initialized: true,
                gold: 100000, coin: 1, items: [sealed110]);
            h.SeedCharacter(id: 2, name: "Recv110B", job: 2, level: 110, growType: 3, initialized: true,
                gold: 5000, coin: 0);
            var fullMails = Enumerable.Range(1, 100).Select(i =>
                new LocalMail(9000 + i, $"full-{i}", $"fp-full-{i}", "Sys", "Full", "Body", 0, (uint)(1700001000 + i), [])).ToImmutableArray();
            h.SeedCharacter(id: 3, name: "FullBox110", job: 2, level: 110, growType: 3, initialized: true,
                gold: 5000, coin: 0, mailbox: new LocalMailboxState(fullMails, ImmutableDictionary<string, LocalMailDeliveryReceipt>.Empty));

            await h.EnterTownReadyAsync();
            h.Sent.Clear();

            string longBody300 = new('A', 300); // > 255 字符，但 <= 510 字节，110CN 合法
            byte[] c94Epic = new PacketWriter(400)
                .Block(Encoding.ASCII.GetBytes("Recv110B"))
                .U32(0)
                .U8(0).U16(9).U32(sealed110Template.TemplateId).U32(1)
                .Block(Encoding.ASCII.GetBytes(longBody300))
                .U32(0).U8(1).Bytes();
            await h.DispatchAsync(94, c94Epic);
            Check.Bytes(LocalPlayerMailPackets.Accepted(), h.Sent.Single(p => p.Class == 1 && p.Opcode == 94).Body);
            var mailed = h.Store.Account.Characters.Single(c => c.Id == 2).Gameplay.Mailbox.Mails.Single();
            Check.Equal(longBody300, mailed.Body);
            Check.Equal(epic110, mailed.Attachments.Single().Asset.Attributes.Epic110Options);

            // 收件人邮箱满 100 封时，返回拒绝 ACK + 中文提示 N488
            h.Sent.Clear();
            byte[] c94Full = new PacketWriter(64)
                .Block(Encoding.ASCII.GetBytes("FullBox110"))
                .U32(0).U8(0).U16(0).U32(0).U32(0)
                .Block(Encoding.ASCII.GetBytes("hi"))
                .U32(0).U8(1).Bytes();
            await h.DispatchAsync(94, c94Full);
            Check.Equal((byte)0, h.Sent.Single(p => p.Class == 1 && p.Opcode == 94).Body[0]);
            Check.Bytes(LocalServerNoticePackets.Announcement("对方邮箱已满，无法发送邮件。"),
                h.Sent.Single(p => p.Class == 0 && p.Opcode == LocalServerNoticePackets.Opcode).Body);
        }
    }

    private static async Task OrdinaryBagCargoMoveSkipsFullN13AndReplaysWithN14()
    {
        await using var h = new HostHarness();
        var bagWeapon = MakeWeaponAsset(WeaponTemplate, location: 0, slot: 9, quality: 77777);
        var bagMat = MakeStackAsset(MaterialTemplate, location: 0, slot: 121, count: 10);
        h.SeedCharacter(
            id: 1, name: "FastMove110", job: 0, level: 110, growType: 0, initialized: true,
            gold: 50000, personalCargoCap: 24, accountCargoCap: 16,
            weapons: [bagWeapon], items: [bagMat]);
        await h.EnterTownReadyAsync();

        // 1. 背包(0:9) -> 个人仓库(2:0)：首次成功仅发 11B ACK19，不发全量 N13
        h.Sent.Clear();
        byte[] bagToCargo = MoveBody(0, 9, WeaponTemplate.TemplateId, 1, 2, 0, 0, 0);
        ushort seq1 = await h.DispatchAsync(19, bagToCargo);
        var ack1 = h.Sent.Single(p => p.Class == 1 && p.Opcode == 19);
        Check.Equal(11, ack1.Body.Length);
        Check.Equal((byte)1, ack1.Body[0]);
        Check.Equal(0, h.Sent.Count(p => p.Class == 0 && p.Opcode == 13));
        Check.Equal(0, h.Sent.Count(p => p.Class == 0 && p.Opcode == 14));

        // 2. 同 seq 重传 (Replayed)：发 9B ACK19 + 轻量 188B N14 增量，依然 0 帧全量 N13
        h.Sent.Clear();
        await h.DispatchWithSeqAsync(19, bagToCargo, seq1);
        Check.Equal(1, h.Sent.Count(p => p.Class == 1 && p.Opcode == 19));
        Check.Equal(0, h.Sent.Count(p => p.Class == 0 && p.Opcode == 13));
        var replayN14 = h.Sent.Where(p => p.Class == 0 && p.Opcode == 14).ToArray();
        Check.Equal(2, replayN14.Length);
        Check.True(replayN14.Any(p => p.Body[0] == 0), "应包含源容器 list=0 的 N14 清槽");
        Check.True(replayN14.Any(p => p.Body[0] == 2), "应包含目标容器 list=2 的 N14 槽位增量");

        // 3. 个人仓库(2:0) -> 账号金库(12:0)：0 帧全量 N13
        h.Sent.Clear();
        await h.DispatchAsync(19, MoveBody(2, 0, WeaponTemplate.TemplateId, 1, 12, 0, 0, 0));
        Check.Equal(1, h.Sent.Count(p => p.Class == 1 && p.Opcode == 19));
        Check.Equal(0, h.Sent.Count(p => p.Class == 0 && p.Opcode == 13));

        // 4. 账号金库(12:0) -> 扩展个人仓库(0x31:0)：0 帧全量 N13
        h.Sent.Clear();
        await h.DispatchAsync(19, MoveBody(12, 0, WeaponTemplate.TemplateId, 1, LocalItemRules.ExtendedPersonalCargoLocation, 0, 0, 0));
        Check.Equal(1, h.Sent.Count(p => p.Class == 1 && p.Opcode == 19));
        Check.Equal(0, h.Sent.Count(p => p.Class == 0 && p.Opcode == 13));

        // 5. 背包同容器移动(0:121 -> 0:122)：0 帧全量 N13
        h.Sent.Clear();
        await h.DispatchAsync(19, MoveBody(0, 121, MaterialTemplate.TemplateId, 10, 0, 122, 0, 0));
        Check.Equal(1, h.Sent.Count(p => p.Class == 1 && p.Opcode == 19));
        Check.Equal(0, h.Sent.Count(p => p.Class == 0 && p.Opcode == 13));
    }

    private static async Task BuffRegistrationCacheAndSelectiveN1360()
    {
        await using var h = new HostHarness(withBuffRegistration: true);
        var buffWeapon = MakeWeaponAsset(WeaponTemplate, location: 0, slot: 9, quality: 88888);
        var otherMat = MakeStackAsset(MaterialTemplate, location: 0, slot: 121, count: 5);
        h.SeedCharacter(
            id: 1, name: "BuffOpt110", job: 0, level: 110, growType: 0, initialized: true,
            gold: 50000, personalCargoCap: 24,
            weapons: [buffWeapon], items: [otherMat]);
        await h.EnterTownReadyAsync();

        // 1. 连点 C1421 选技能 + 登记武器：均命中会话缓存 LocalAssetsSnapshot，0 次冗余 ReadAssetsAsync
        int readsBefore = h.Store.ReadAssetsCalls;
        h.Sent.Clear();
        byte[] selectSkill = new PacketWriter(6).U16(10).U8(38).U8(LocalBuffRegistrationPackets.Client110NoList).U16(ushort.MaxValue).Bytes();
        await h.DispatchAsync(1421, selectSkill);
        byte[] registerWeapon = new PacketWriter(6).U16(10).U8(12).U8(0).U16(9).Bytes();
        await h.DispatchAsync(1421, registerWeapon);
        Check.Equal(readsBefore, h.Store.ReadAssetsCalls);
        Check.Equal(2, h.Sent.Count(p => p.Class == 1 && p.Opcode == 1421 && p.Body.Length == 1 && p.Body[0] == 1));

        // 2. 移动普通非换装物品 (0:121 -> 2:1)：既不发全量 N13，也不发冗余 191B N1360
        h.Sent.Clear();
        await h.DispatchAsync(19, MoveBody(0, 121, MaterialTemplate.TemplateId, 5, 2, 1, 0, 0));
        Check.Equal(1, h.Sent.Count(p => p.Class == 1 && p.Opcode == 19));
        Check.Equal(0, h.Sent.Count(p => p.Class == 0 && p.Opcode == 13));
        Check.Equal(0, h.Sent.Count(p => p.Class == 0 && p.Opcode is 1360 or 1361));

        // 3. 移动已登记的 BUFF 换装武器 (0:9 -> 2:0)：依然不发 N13，但精准下发 1 帧 191B N1360 且 part=12 更新为 list=2, slot=0
        h.Sent.Clear();
        await h.DispatchAsync(19, MoveBody(0, 9, WeaponTemplate.TemplateId, 1, 2, 0, 0, 0));
        Check.Equal(1, h.Sent.Count(p => p.Class == 1 && p.Opcode == 19));
        Check.Equal(0, h.Sent.Count(p => p.Class == 0 && p.Opcode == 13));
        Check.Equal(0, h.Sent.Count(p => p.Class == 0 && p.Opcode == 1361));
        var n1360 = h.Sent.Single(p => p.Class == 0 && p.Opcode == 1360);
        Check.Equal(191, n1360.Body.Length);
        int part12Offset = 1 + 12 * 5;
        Check.Equal((byte)1, n1360.Body[part12Offset]);
        Check.Equal((byte)12, n1360.Body[part12Offset + 1]);
        Check.Equal((byte)2, n1360.Body[part12Offset + 2]);
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(n1360.Body.AsSpan(part12Offset + 3)));

        // 4. 随后再移动普通物品 (2:1 -> 0:121)：N1360 槽位缓存已更新，继续 0 帧 N1360
        h.Sent.Clear();
        await h.DispatchAsync(19, MoveBody(2, 1, MaterialTemplate.TemplateId, 5, 0, 121, 0, 0));
        Check.Equal(0, h.Sent.Count(p => p.Class == 0 && p.Opcode == 13));
        Check.Equal(0, h.Sent.Count(p => p.Class == 0 && p.Opcode is 1360 or 1361));
    }

    private static byte[] MoveBody(byte srcList, ushort srcSlot, uint srcTemplate, uint count,
        byte dstList, ushort dstSlot, uint dstTemplate, uint dstStack)
        => new PacketWriter(28)
            .U8(srcList).U16(srcSlot).U32(srcTemplate).U32(count)
            .U8(dstList).U16(dstSlot).U32(dstTemplate).U32(dstStack)
            .U32(uint.MaxValue).U8(0).U8(0)
            .Bytes();

    private static WirePacket MakeC2SPacket(ushort opcode, byte[] body, ushort sequence)
        => PacketCodec.Decode(
            PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, opcode, sequence, body),
            TransportKind.Game, PacketDirection.ClientToServer);

    private static LocalWeaponAsset MakeWeaponAsset(LocalItemTemplate template, byte location, ushort slot, uint quality)
    {
        var weapon = new LocalEquippedWeapon(
            Guid.NewGuid(), template.TemplateId, quality, template.MaximumDurability,
            template.MaximumDurability, template.MinimumLevel, template.UsableJobs, template.ResourceHash)
        {
            Qualification = template.WeaponQualification
        };
        return new LocalWeaponAsset(weapon, location, slot, ImmutableArray.Create(new byte[119]),
            new LocalItemAttributes(quality, template.MaximumDurability));
    }

    private static LocalItemAsset MakeStackAsset(LocalItemTemplate template, byte location, ushort slot, uint count)
        => new(Guid.NewGuid(), template, count, location, slot,
            new LocalItemAttributes(0, 0), ImmutableArray.Create(new byte[119]), []);

    private sealed class HostHarness : IAsyncDisposable
    {
        private readonly LocalEntryModule _entry;
        private readonly RouteRegistry _registry;
        private ushort _seq = 1;

        public InMemoryM2Store Store { get; } = new();
        public GameSession Session { get; }
        public RouteContext Context { get; }
        public List<WirePacket> Sent { get; } = [];

        public HostHarness(bool withBuffRegistration = false)
        {
            byte[] script = Encoding.ASCII.GetBytes("[server]\n0\n19 `#ch.19` 22 `local` 0 0 0 0 0 0 0 0 0 0 0 ``\n[/server]\n");
            _entry = new LocalEntryModule(Store, script, () => 28019);
            var routes = Client110AssetsSkillsModule.Routes(_entry.Routes(), mailServerGroup: 1);
            if (withBuffRegistration)
                routes = LocalBuffRegistrationModule.Routes(routes);
            _registry = new RouteRegistry(routes);

            var skills = new TestSkillCatalog();
            var progression = new TestProgressionCatalog();
            var templates = new TestItemTemplates();
            var commerce = new TestCommerceCatalog();
            var mailPolicy = new TestPlayerMailPolicy();

            ICommandExecutor chain = new LocalEntryExecutor(Store, new LocalEntryTests.SyntheticTemplates());
            chain = new LocalAssetsExecutor(Store, chain, templates);
            if (withBuffRegistration)
                chain = new LocalBuffRegistrationExecutor(Store, skills, chain);
            chain = new LocalSkillsExecutor(Store, skills, progression, chain);
            chain = new LocalCommerceExecutor(Store, commerce, templates, chain, skills: skills);
            chain = new LocalPlayerMailExecutor(Store, mailPolicy, chain);
            chain = new LocalMailboxPresentationExecutor(chain);
            chain = new ChannelEntryExecutor(chain);
            chain = new SeedModuleStateExecutor(chain);

            Session = new GameSession(32, chain);
            Context = new RouteContext(Session, (raw, _) =>
            {
                Sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask)
            {
                Client110Bridge = true,
                NativeChannelInformation = true,
                SkillCatalog = skills
            };
        }

        public void SeedCharacter(
            ushort id, string name, byte job, byte level, byte growType, bool initialized,
            long gold = 0, long coin = 0, ushort personalCargoCap = 16, ushort accountCargoCap = 8, long accountCargoGold = 0,
            LocalWeaponAsset[]? weapons = null, LocalItemAsset[]? items = null, LocalMailboxState? mailbox = null)
        {
            var stats = new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats;
            var values = stats.Values.SetItem("inventory_limit", 50000);
            var fullStats = new LocalCharacterStats(values);

            var weaponList = weapons is null ? ImmutableArray<LocalWeaponAsset>.Empty : weapons.ToImmutableArray();
            var itemList = items is null ? ImmutableArray<LocalItemAsset>.Empty : items.ToImmutableArray();
            var snapshot = new LocalAssetsSnapshot(Guid.Empty, 0, id, 0, weaponList)
            {
                Items = itemList,
                Gold = gold,
                Coin = coin,
                PersonalCargoCapacity = personalCargoCap,
                AccountCargoCapacity = accountCargoCap,
                AccountCargoGold = accountCargoGold,
                BagExpansion = 0
            };

            var gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = initialized,
                Skills = initialized ? [new LocalLearnedSkill(10, 1, 0), new LocalLearnedSkill(11, 1, 1)] : [],
                Progression = new LocalProgressionState(0, 200, 0, growType, 156, 156, LocalProgressionRules.DayKey(DateTimeOffset.UtcNow), 100, 80),
                Mailbox = mailbox ?? LocalMailboxState.Empty
            };

            var character = new LocalCharacter(
                id, (byte)Store.Characters.Count, name, job, level, 1700000000, 0,
                fullStats, 38, 1, 450, 234, 5, 3, ResourceHashA, Weapon: snapshot.Equipped)
            {
                Gameplay = gameplay,
                Worn = snapshot.Worn
            };

            Store.Seed(character, snapshot, accountCargoGold);
        }

        public async Task LoginAndSelectAsync(ushort index)
        {
            await _entry.OpenedAsync(TransportKind.Game, Context, CancellationToken.None);
            await DispatchAsync(1, [1, 2, 3, 4]);
            await DispatchAsync(8, [255, 255, 2]);
            await DispatchAsync(4, new PacketWriter(2).U16(index).Bytes());
        }

        public async Task EnterTownReadyAsync(ushort index = 0)
        {
            await LoginAndSelectAsync(index);
            await DispatchAsync(120, []);
            await DispatchAsync(120, []);
            Check.Equal(LocalEntryPhase.TownReady, Session.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
        }

        public async Task SeedStateAsync(params IModuleState[] states)
            => await Session.SubmitAsync(new SeedModuleStateCommand(states));

        public async Task<ushort> DispatchAsync(ushort opcode, byte[] body)
        {
            ushort seq = _seq++;
            await DispatchWithSeqAsync(opcode, body, seq);
            return seq;
        }

        public async Task<RouteResult> DispatchWithSeqAsync(ushort opcode, byte[] body, ushort seq)
        {
            var key = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode);
            Check.True(_registry.TryGet(key, out var handler), $"Route op={opcode} must be registered");
            return await handler.HandleAsync(MakeC2SPacket(opcode, body, seq), Context, CancellationToken.None);
        }

        public async ValueTask DisposeAsync()
        {
            await _entry.ClosedAsync(TransportKind.Game, Session);
            await Session.DisposeAsync();
            _entry.Dispose();
        }
    }

    private sealed class InMemoryM2Store : ILocalEntryStore, ILocalAssetsStore, ILocalPlayerMailStore
    {
        private long _epoch;
        private long _accountCargoGold;
        private readonly Dictionary<ushort, LocalAssetsSnapshot> _assetsByChar = [];

        public List<LocalCharacter> Characters { get; } = [];
        public LocalAccountSnapshot Account { get; private set; } = null!;
        public int ReadAssetsCalls { get; private set; }

        public void Seed(LocalCharacter character, LocalAssetsSnapshot assets, long accountCargoGold)
        {
            Characters.Add(character);
            _assetsByChar[character.Id] = assets;
            if (accountCargoGold > 0) _accountCargoGold = accountCargoGold;
        }

        public Task InitializeLocalEntryAsync(CancellationToken token) => Task.CompletedTask;

        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner, long epoch, CancellationToken token)
            => Task.FromResult(Account);

        public Task<bool> IsLocalNameAvailableAsync(LocalAccountSnapshot expected, string name, CancellationToken token)
            => Task.FromResult(!Account.Characters.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)));

        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner, CancellationToken token)
        {
            long nextEpoch = ++_epoch;
            var chars = Account?.Characters ?? Characters.ToImmutableArray();
            var next = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, owner, nextEpoch, LocalEntryPhase.Authenticated, chars, null)
            {
                AccountCargoGold = _accountCargoGold
            };
            return ValueTask.FromResult<IPreparedLocalEntryWrite>(new EntryWrite(this, next));
        }

        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(
            LocalAccountSnapshot expected, string name, LocalCharacterTemplate template, uint created, CancellationToken token)
            => throw new NotSupportedException();

        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(
            LocalAccountSnapshot expected, LocalAccountSnapshot next, bool release, CancellationToken token)
            => ValueTask.FromResult<IPreparedLocalEntryWrite>(new EntryWrite(this, next));

        public Task ReleaseOwnerAsync(Guid owner, CancellationToken token) => Task.CompletedTask;

        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
        {
            ReadAssetsCalls++;
            var selected = expected.Selected ?? throw new LocalEntryLeaseException();
            var stored = _assetsByChar[selected.Id];
            var bound = stored with
            {
                Owner = expected.OwnerGuid,
                Epoch = expected.Epoch,
                CharacterId = selected.Id,
                Revision = selected.Revision,
                AccountRevision = expected.AssetRevision,
                Cera = expected.Cera,
                AccountCargoGold = expected.AccountCargoGold,
                Premium = expected.Premium
            };
            return Task.FromResult(bound);
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(
            LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
        {
            var actualAssets = MaterializeAssets(before, next);
            var actualAccount = LocalAssetsRules.ProposedGameplayAccount(expected, before, expected.Selected!, actualAssets);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new AssetsWrite(this, actualAccount, actualAssets));
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareSkillMaterialConsumeAsync(
            LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalSkillMaterialConsumePlan plan, ILocalItemTemplates templates, CancellationToken token)
            => PrepareAssetsAsync(expected, before, plan.Assets, token);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(
            LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, CancellationToken token)
        {
            var actualAssets = MaterializeAssets(before, next);
            var materializedCharacter = MaterializeMailbox(nextCharacter);
            var actualAccount = LocalAssetsRules.ProposedGameplayAccount(expected, before, materializedCharacter, actualAssets);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new AssetsWrite(this, actualAccount, actualAssets));
        }

        public async Task<LocalPlayerMailContext> ReadPlayerMailContextAsync(LocalAccountSnapshot expected, CancellationToken token)
        {
            var assets = await ReadAssetsAsync(expected, token);
            return new LocalPlayerMailContext(Account, assets);
        }

        public ValueTask<IPreparedLocalAssetsWrite> PreparePlayerMailAsync(
            LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalPlayerMailPlan plan, CancellationToken token)
        {
            var actualAssets = MaterializeAssets(before, plan.Assets);
            var actualRecipient = MaterializeMailbox(plan.Recipient) with { Revision = checked(plan.Recipient.Revision + 1) };
            var actualAccount = LocalAssetsRules.ProposedGameplayAccount(expected, before, plan.Sender, actualAssets);
            actualAccount = actualAccount with
            {
                Characters = actualAccount.Characters.Select(c => c.Id == actualRecipient.Id ? actualRecipient : c).ToImmutableArray()
            };
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new AssetsWrite(this, actualAccount, actualAssets));
        }

        private static LocalAssetsSnapshot MaterializeAssets(LocalAssetsSnapshot before, LocalAssetsSnapshot planned)
        {
            var all = LocalItemRules.All(planned);
            var materialized = all.Any(r => r.InstanceId == Guid.Empty)
                ? LocalItemRules.WithItems(planned, all.Select(r => r.InstanceId == Guid.Empty ? r with { InstanceId = Guid.NewGuid() } : r)) with { LastMove = planned.LastMove }
                : planned;
            bool sharedChanged = before.AccountCargoGold != planned.AccountCargoGold || before.Cera != planned.Cera
                || before.AccountCargoCapacity != planned.AccountCargoCapacity
                || !LocalItemRules.SameSharedAssets(before, planned);
            long accountRev = before.AccountRevision + (sharedChanged ? 1 : 0);
            return materialized with { Revision = checked(before.Revision + 1), AccountRevision = accountRev };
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

        private sealed class EntryWrite(InMemoryM2Store store, LocalAccountSnapshot proposed) : IPreparedLocalEntryWrite
        {
            public LocalAccountSnapshot Proposed => proposed;
            public void Commit() => store.Account = proposed;
            public void Dispose() { }
        }

        private sealed class AssetsWrite(InMemoryM2Store store, LocalAccountSnapshot account, LocalAssetsSnapshot assets) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount => account;
            public LocalAssetsSnapshot ProposedAssets => assets;
            public void Commit()
            {
                store.Account = account;
                store._assetsByChar[assets.CharacterId] = assets;
                store._accountCargoGold = account.AccountCargoGold;
            }
            public void Dispose() { }
        }
    }

    private sealed class NoOpExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => ValueTask.FromResult(new CommandEffect("NoOp"));
    }

    private sealed class TestSkillCatalog : ILocalSkillCatalog
    {
        private static readonly LocalSkillDefinition Skill10 = MakeSkill(10);
        private static readonly LocalSkillDefinition Skill11 = MakeSkill(11);

        private static LocalSkillDefinition MakeSkill(ushort id) => new(
            id, Active: true, RequiredLevel: 1, Interval: 1,
            Maximum: [20], GrowMaximum: [20], Fitness: [0], SecondFitness: [0], SecondMaximum: [20],
            Costs: [10], Prerequisites: [], FreeLevel: 0, SourceHash: ResourceHashB);

        public LocalSkillDefinition? Get(byte job, ushort id) => (job, id) switch
        {
            (0, 10) => Skill10,
            (0, 11) => Skill11,
            _ => null
        };

        public ImmutableArray<LocalLearnedSkill> Initial(byte job)
            => [new LocalLearnedSkill(10, 1, 0), new LocalLearnedSkill(11, 1, 1)];
    }

    private sealed class TestProgressionCatalog : ILocalProgressionCatalog
    {
        public long ThresholdForNext(byte level) => 1000L * level;
        public ushort SkillPointsAtLevel(byte level) => 200;
        public LocalCharacterStats Growth(byte job, byte level, byte growType, LocalCharacterStats saved) => saved;
    }

    private sealed record SeedModuleStateCommand(params IModuleState[] States) : SessionCommand;

    private sealed record SeedModuleStateOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Seeded";
    }

    private sealed class SeedModuleStateExecutor(ICommandExecutor inner) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is SeedModuleStateCommand seed
                ? ValueTask.FromResult(new CommandEffect("Seed", new SeedModuleStateOutcome(seed.States.ToImmutableArray())))
                : inner.ExecuteAsync(command, context, token);
    }

    private sealed class TestItemTemplates : ILocalItemTemplates, ILocalInventoryDiscardCatalog
    {
        public LocalItemTemplate? Get(uint template) => template switch
        {
            100100 => WeaponTemplate,
            100200 => WornWeaponTemplate,
            2600001 => MaterialTemplate,
            3037 => ClearCubeTemplate,
            _ => null
        };

        public LocalInventoryDiscardDefinition? GetDiscard(uint template) => template switch
        {
            2600001 => new LocalInventoryDiscardDefinition(2600001, ResourceHashA),
            _ => null
        };
    }

    private sealed class TestCommerceCatalog : ILocalCommerceCatalog
    {
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template)
            => throw new InvalidDataException("Unused in M2 mail tests");
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity)
            => throw new InvalidDataException("Unused in M2 mail tests");
        public uint SalePrice(uint template) => 0;
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null)
            => ImmutableDictionary<uint, uint>.Empty;
        public void RequireNpc(LocalCharacter character, uint npc)
            => throw new InvalidDataException("Unused in M2 mail tests");
    }

    private sealed class TestPlayerMailPolicy : ILocalPlayerMailPolicy
    {
        public bool AllowClient110ExtendedMail => true;
        public long GoldCarryLimit(byte level) => 100_000_000L;
        public long ItemWeight(uint templateId) => 1;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint templateId) => templateId switch
        {
            3037 => new LocalPlayerMailAttachmentPolicy(3037, ResourceHashA, LocalMailAttachmentRule.Free),
            2600001 => new LocalPlayerMailAttachmentPolicy(2600001, ResourceHashA, LocalMailAttachmentRule.Free),
            100100 => new LocalPlayerMailAttachmentPolicy(100100, ResourceHashA, LocalMailAttachmentRule.Free),
            10040099 => new LocalPlayerMailAttachmentPolicy(10040099, ResourceHashA, LocalMailAttachmentRule.Sealed),
            _ => null
        };
    }

    private static async Task SkillCommandRegistrationOrderAnd1024Locks()
    {
        // 1. Verify binary 5B PVF token classification matches client CCommandChecker priority buckets:
        //    plain single-step (0) < hold-key '&' single-step (1) < multi-step/passive (2).
        static byte[] BuildBinarySkl(params (byte Token, string Text)[] tokens)
        {
            var raw = new byte[tokens.Length * 5];
            for (int i = 0; i < tokens.Length; i++)
            {
                raw[i * 5] = tokens[i].Token;
                BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(i * 5 + 1), i);
            }
            return raw;
        }
        static byte Classify(params (byte Token, string Text)[] tokens) =>
            Serve100.Infrastructure.Resources.PvfResourceProvider.DecodeSkillCommandRegistrationOrder(
                BuildBinarySkl(tokens), id => tokens[id].Text);

        Check.Equal((byte)0, Classify((3, "[command]"), (5, "(SKILL)"), (3, "[/command]")));
        Check.Equal((byte)1, Classify((3, "[command]"), (5, "(RIGHT)"), (7, "&"), (5, "(SKILL)"), (3, "[/command]")));
        Check.Equal((byte)1, Classify((3, "[command]"), (5, "(DOWN)"), (7, "&"), (5, "(JUMP)"), (3, "[/command]")));
        Check.Equal((byte)2, Classify((3, "[command]"), (5, "(LEFT)"), (7, ","), (5, "(RIGHT)"), (7, ","), (5, "(SKILL)"), (3, "[/command]")));
        Check.Equal((byte)2, Classify((3, "[type]"), (6, "[passive]")));

        // 2. Verify N19 emits plain single-step skills (11, 46, 190) before hold-key '&' skills (5, 8, 169),
        //    and multi-step/passive skills (68) last, preventing single-key r8b=1 preemption.
        var catalog = new CommandOrderSkillCatalog();
        var skills = ImmutableArray.Create(
            new LocalLearnedSkill(5, 1, 18),   // HardAttack: (UP) & (SKILL) -> tier 1
            new LocalLearnedSkill(8, 1, 45),   // TripleSlash: (RIGHT) & (SKILL) -> tier 1
            new LocalLearnedSkill(11, 1, 19),  // DashAttackMultiHit: (ATTACK) -> tier 0
            new LocalLearnedSkill(46, 1, 42),  // UpperSlash: (SKILL) -> tier 0
            new LocalLearnedSkill(68, 1, 7),   // ChargeCrash: multi-step -> tier 2
            new LocalLearnedSkill(169, 1, 20), // BackStep: (DOWN) & (JUMP) -> tier 1
            new LocalLearnedSkill(190, 1, 21)  // QuickStanding: (JUMP) -> tier 0
        );
        await using var h = new HostHarness();
        h.SeedCharacter(id: 1, name: "SwordMaster", job: 0, level: 110, growType: 1, initialized: true);
        await h.EnterTownReadyAsync();
        var baseChar = h.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        var character = baseChar with { Gameplay = baseChar.Gameplay with { Skills = skills } };

        byte[] n19 = LocalSkillsModule.SkillsBody(character, catalog);
        ushort[] wireIds = ReadFirstTreeSkillIds(n19);
        Check.Equal("11,46,190,5,8,169,68", string.Join(",", wireIds));

        // 3. Verify 1024B stored locks preserve bytes 512..1023 verbatim, while 512B legacy snapshots still zero-extend.
        byte[] stored1024 = new byte[1024];
        stored1024[186] = 0;
        stored1024[530] = 0x34;
        stored1024[531] = 0x12;
        byte[] notice1024 = Client110SkillsMailPackets.CommandLockNoticeFromStored(stored1024);
        Check.Equal(1028, notice1024.Length);
        Check.Equal((byte)0x34, notice1024[4 + 530]);
        Check.Equal((byte)0x12, notice1024[4 + 531]);

        byte[] stored512 = new byte[512];
        stored512[256] = 46;
        byte[] notice512 = Client110SkillsMailPackets.CommandLockNoticeFromStored(stored512);
        Check.Equal(1028, notice512.Length);
        Check.Equal((byte)46, notice512[4 + 256]);
        Check.Equal((byte)0, notice512[4 + 530]);
    }

    private static ushort[] ReadFirstTreeSkillIds(byte[] n19Body)
    {
        // Skip 4-byte length prefix; decode outer message field 2 (first tree) -> repeated field 3 -> field 2 (skillId).
        var ids = new List<ushort>();
        int at = 4;
        static ulong ReadVarint(byte[] buf, ref int p)
        {
            ulong v = 0; int shift = 0;
            while (true) { byte b = buf[p++]; v |= (ulong)(b & 0x7F) << shift; if ((b & 0x80) == 0) return v; shift += 7; }
        }
        while (at < n19Body.Length)
        {
            ulong tag = ReadVarint(n19Body, ref at);
            int field = (int)(tag >> 3), wire = (int)(tag & 7);
            if (wire == 0) { ReadVarint(n19Body, ref at); continue; }
            int len = (int)ReadVarint(n19Body, ref at);
            if (field == 2 && ids.Count == 0)
            {
                int end = at + len;
                while (at < end)
                {
                    ulong t2 = ReadVarint(n19Body, ref at);
                    int f2 = (int)(t2 >> 3), w2 = (int)(t2 & 7);
                    if (w2 == 0) { ReadVarint(n19Body, ref at); continue; }
                    int l2 = (int)ReadVarint(n19Body, ref at);
                    int e2 = at + l2;
                    if (f2 == 3)
                    {
                        while (at < e2)
                        {
                            ulong t3 = ReadVarint(n19Body, ref at);
                            int f3 = (int)(t3 >> 3), w3 = (int)(t3 & 7);
                            if (w3 == 0)
                            {
                                ulong val = ReadVarint(n19Body, ref at);
                                if (f3 == 2) ids.Add((ushort)val);
                            }
                            else { int l3 = (int)ReadVarint(n19Body, ref at); at += l3; }
                        }
                    }
                    else at = e2;
                }
                break;
            }
            at += len;
        }
        return [.. ids];
    }

    private sealed class CommandOrderSkillCatalog : ILocalSkillCatalog
    {
        private static LocalSkillDefinition Def(ushort id, byte order) => new(
            id, true, 1, 1, [10], [], [], [], [], [10], [], 0, ResourceHashA)
        { CommandRegistrationOrder = order };

        public LocalSkillDefinition? Get(byte job, ushort id) => id switch
        {
            11 or 46 or 190 => Def(id, 0),
            5 or 8 or 169 => Def(id, 1),
            68 => Def(id, 2),
            _ => null
        };

        public ImmutableArray<LocalLearnedSkill> Initial(byte job) => [];
    }
}
