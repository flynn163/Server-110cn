using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110CloudAuditBatch6Tests
{
    private static readonly string SampleHash = new('A', 64);
    private const string Client110PvfPath = @"C:\Games\110CN\110CN\Script.pvf";
    private const string Client110ProfilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";

    internal static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("P0-1 ContainerCoupon 110CN survives missing stk and parses icon marks + dynamic lookup", ContainerCoupon110Resilience);
        yield return ("P0-2 WhiteSea maze dungeon falls back to top-level warp map condition blocks", WhiteSeaMazeWarpFallback);
        yield return ("P0-3 C34 clear-map quest allows empty-room clear on non-blocking story layer", QuestClearMapNonBlockingLayer);
        yield return ("P0-4 SpecialLobby town scene unlocks AncientHeroLuckyBox and Level100Capsule", SpecialLobbyTownSceneConsumables);
        yield return ("P0-5 C44 potion accepts NativeReference=0 and nonzero Reserved from live 110CN frames", PotionZeroNativeRefAndReserved);
        yield return ("P1-7 C507 communicator Action=236 and 110CN 93-level template compatibility", Communicator110Action236);
        yield return ("P1-8 C36 content guide warp allows AnySourceTown while keeping ordinary warps strict", GuideMoveAnySourceTown);
        yield return ("P1-9a C1934 festival lottery overflows full bag into system mail with ValidatePlan proof", FestivalLotteryFullBagMailFallback);
        yield return ("P1-9b C21 free limited NPC product (0 gold, 0 material, account limit 1) succeeds once then rejects", FreeLimitedNpcPurchase);
        yield return ("P1-9c C22 sale codec allows 110CN emblems and list=7 pet items while preserving 100-cap contract", MultiListSaleAndEmblems);
        yield return ("P1-9d C18 discard encodes non-zero list in ACK18 and removes list=7 SpecialAssets through validation", SpecialListDiscardAndAck18List);
        yield return ("P2-10 C267/C268/C269+N251/N252 item lock lifecycle, C47 (11B) drop, and C338 (9B) limit cube wire & state machine", ItemLockDropAndLimitCubeEndToEnd);
        yield return ("P2-10b Online expired security unlock auto-settles, emits N252, and unblocks inventory move", OnlineExpiredItemLockSettlesAndUnblocksMove);
        yield return ("P2-11 Locked/sort-locked stackable materials stack incoming grants and mail while preserving lock state", LockedMaterialAcquisitionStacksAndPreservesLocks);
        yield return ("P2-12 C1492 other-user buff swap wire/codec & Elvenmere N2201/C2014/ACK2014 wire/codec/rewards", OtherBuffSwap1492AndElvenmereWireCodec);
        yield return ("P2-13 Mall 110CN slot-kit/avatar-520/gold offers, Gate 358/398 split, Gate 350 storm/watcher & C36 unset sentinel", MallAvatar520GatesAndTownSentinelRules);
        yield return ("Real 110CN Script.pvf integration: coupons, WhiteSea warps, mall 103660/dyes/520/gold/cargo2-guard, Elvenmere 163 & town warps", RealClient110PvfVerification);
    }

    private static LocalAccountSnapshot CreateAccount(LocalEntryPhase phase = LocalEntryPhase.TownReady, byte level = 110, LocalSpecialAssetsState? special = null)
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
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261206, 10000, 8000);
        var profile = new LocalGameplayProfile(
            Skills: [new LocalLearnedSkill(1, 1, 0)],
            Progression: progression,
            Quests: new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true)
        {
            SpecialAssets = special ?? LocalSpecialAssetsState.Empty
        };
        var character = new LocalCharacter(
            Id: 1001, StorageSlot: 0, Name: "AuditHero", Job: 0, Level: level,
            Created: 1700000000, Revision: 1, Stats: stats,
            Town: 39, Area: 0, X: 200, Y: 200, Direction: 0, State: 0,
            StoredResourceHash: SampleHash)
        { Gameplay = profile };
        return new LocalAccountSnapshot("audit-acc", Guid.NewGuid(), 1, phase, [character], character)
        {
            AssetRevision = 1
        };
    }

    private static LocalItemTemplate StackableTemplate(uint id, ushort first = 65, ushort last = 120, uint stackLimit = 100, bool common = false, bool petConsumable = false)
        => new(id, LocalItemKind.Stackable, first, last, ushort.MaxValue, stackLimit, 0, 1, ushort.MaxValue, SampleHash)
        {
            PvfGiftItem = true,
            AccountCommonInventory = common,
            PetConsumable = petConsumable
        };

    private static LocalItemAsset StackableAsset(LocalItemTemplate template, byte location, ushort slot, uint count = 1, bool locked = false, long? unlockAt = null)
        => new(Guid.NewGuid(), template, count, location, slot,
            new LocalItemAttributes(0, 0, Locked: locked) { UnlockAt = unlockAt },
            ImmutableArray.CreateRange(new byte[119]), []);

    private static LocalSpecialAsset PetArtifactAsset(uint templateId, ushort slot, bool locked = false, long? unlockAt = null)
    {
        var template = new LocalSpecialTemplate(templateId, LocalSpecialItemKind.PetArtifact, 27, 100, 1, ushort.MaxValue, SampleHash);
        var core = new byte[153];
        core[0] = 1;
        return new LocalSpecialAsset(
            Guid.NewGuid(),
            template,
            7,
            slot,
            new LocalItemAttributes(12345, 100, Locked: locked) { UnlockAt = unlockAt },
            ImmutableArray.CreateRange(core),
            Artifact: new LocalPetArtifactDetail(Guid.NewGuid(), 27));
    }

    private static Task ContainerCoupon110Resilience()
    {
        const string coupon110 = """
            [name]
            `背包扩容券`
            [explain]
            `扩展背包`
            [grade]
            1
            [rarity]
            1
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [icon]
            `item/coupon.img` 0
            [icon marks]
            `item/mark.img` 0
            [/icon marks]
            [stackable type]
            `[etc]` 0
            [move wav]
            `PAPER_TOUCH`
            [stack limit]
            100
            [action type]
            `[upgrade inventory]`
            [/action type]
            [action usable place]
            `[village]`
            `[seria room]`
            [/action usable place]
            [110cn extra tag]
            1
            """;

        var parsed = LocalPvfContainerCouponCatalog.Parse(10006055, coupon110, SampleHash, isClient110: true);
        Check.Equal(10006055u, parsed.Template.TemplateId);
        Check.True(!parsed.Cargo);
        Check.True(parsed.Village);
        Check.True(parsed.Seria);

        // 100-cap strict mode must still reject unknown 110cn extra tag
        Check.Throws<InvalidDataException>(() =>
            LocalPvfContainerCouponCatalog.Parse(10006055, coupon110, SampleHash, isClient110: false));

        return Task.CompletedTask;
    }

    private static Task WhiteSeaMazeWarpFallback()
    {
        const string selectedSlice = """
            [size]
            3 1
            [map specification]
            1 1 1
            [start map]
            0 0
            [boss map]
            2 0
            """;
        const string fullDgn = """
            [name]
            `白海测试图`
            [maze info]
            [size]
            3 1
            [map specification]
            1 1 1
            [start map]
            0 0
            [boss map]
            2 0
            [/maze info]
            [warp map condition]
            [source grid pos]
            0 0
            [dest grid pos]
            2 0
            [/warp map condition]
            """;

        var warps = LocalDungeonCatalog.ParseMazeWarpsOrGlobal(selectedSlice, fullDgn, 3, 1);
        Check.Equal(1, warps.Length);
        Check.Equal((byte)0, warps[0].SourceX);
        Check.Equal((byte)0, warps[0].SourceY);
        Check.Equal((byte)2, warps[0].DestinationX);
        Check.Equal((byte)0, warps[0].DestinationY);
        return Task.CompletedTask;
    }

    private static Task QuestClearMapNonBlockingLayer()
    {
        var nonBlockingMonster = new LocalDungeonMonster(90001, 110, 0, BlocksRoom: false);
        var blockingMonster = new LocalDungeonMonster(90002, 110, 0, BlocksRoom: true);
        var storyLayer = new LocalDungeonRoom(0, 0, 50001, [nonBlockingMonster]);
        var combatLayer = new LocalDungeonRoom(1, 0, 50002, [blockingMonster]);
        var room0 = new LocalDungeonRoom(0, 0, 100, []) { CinematicLayer = storyLayer };
        var room1 = new LocalDungeonRoom(1, 0, 101, [blockingMonster]) { CinematicLayer = combatLayer };
        var definition = new LocalDungeonDefinition(
            Id: 100003306, MinimumLevel: 110, MazeIndex: 0, BossX: 1, BossY: 0, Start: room0)
        {
            Rooms = [room0, room1],
            Client110RelaxedStory = true
        };

        // Wisdom story layer with ONLY non-blocking monsters must match ClearMap objective
        Check.True(LocalQuestsRules.MatchesClearMapRoom(definition, room0, 50001));
        // Wisdom story layer with a blocking monster must NOT match via non-blocking shortcut
        Check.True(!LocalQuestsRules.MatchesClearMapRoom(definition, room1, 50002));
        return Task.CompletedTask;
    }

    private static Task SpecialLobbyTownSceneConsumables()
    {
        var account = CreateAccount(phase: LocalEntryPhase.Selected);
        var ch69 = LocalSpecialChannelRules.Find(69)!;
        var lobbyScene = new LocalChannelTownScene(
            account.OwnerGuid, account.Epoch, account.Selected!.Id, new LocalTownPoint(ch69.Town, ch69.LobbyArea, 200, 200, 0))
        {
            Kind = LocalChannelKind.SpecialLobby,
            ChannelId = 69,
            RelaxedClient110Admission = true
        };

        // Must accept SpecialLobby town scene when character phase is Selected
        Check.True(LocalChannelTownScene.ReadyTownOrClient110Lobby(account, lobbyScene));

        // Must reject Selected phase when townScene is absent
        Check.True(!LocalChannelTownScene.ReadyTownOrClient110Lobby(account, null));
        return Task.CompletedTask;
    }

    private static Task PotionZeroNativeRefAndReserved()
    {
        // Live cloud frame 2026-12-06 15:18:26: 0500 00 00000000 54B43F1D 00000000
        byte[] liveZeroRef = Convert.FromHexString("0500000000000054B43F1D00000000");
        var req1 = LocalPotionPackets.Read(liveZeroRef);
        Check.Equal((ushort)5, req1.Slot);
        Check.Equal((byte)0, req1.List);
        Check.Equal(0u, req1.NativeReference);
        Check.Equal(490714196u, req1.TemplateId);
        Check.Equal(0u, req1.Reserved);

        // Nonzero trailing reserved dword (DNF.exe 0x144694dcb)
        byte[] nonZeroReserved = Convert.FromHexString("0500000100000054B43F1D01000000");
        var req2 = LocalPotionPackets.Read(nonZeroReserved);
        Check.Equal(1u, req2.NativeReference);
        Check.Equal(1u, req2.Reserved);
        return Task.CompletedTask;
    }

    private static Task Communicator110Action236()
    {
        const string comm110 = """
            [name]
            `飞艇通信器`
            [grade]
            1
            [rarity]
            2
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[trade delete]`
            [minimum level]
            93
            [stack limit]
            1
            [cool time]
            3000
            [stackable type]
            `[unlimited waste]` 0
            [action type]
            `[move to airship]`
            [use action packet]
            1
            [action usable place]
            `[village]`
            [disable special channel]
            1
            """;

        Check.True(LocalCommunicatorResources.SupportsItem(10312154, comm110, SampleHash, isClient110: true));
        Check.True(!LocalCommunicatorResources.SupportsItem(10312154, comm110, SampleHash, isClient110: false));

        var req236 = new LocalCommunicatorCommand(65, 0, 0, LocalCommunicatorRules.Client110Action, 0, 0);
        Check.True(LocalCommunicatorRules.ValidRequest(req236));
        var req239 = new LocalCommunicatorCommand(65, 0, 0, LocalCommunicatorRules.Action, 0, 0);
        Check.True(LocalCommunicatorRules.ValidRequest(req239));
        return Task.CompletedTask;
    }

    private static Task GuideMoveAnySourceTown()
    {
        var account = CreateAccount();
        var character = account.Selected!;
        ImmutableArray<SeriaWarpCatalog.Warp> warps =
        [
            new SeriaWarpCatalog.Warp(143, 2, 5, 1, null, 549, 298, 0, 0) { SourceTown = 38, SourceArea = 1, AnySourceTown = true },
            new SeriaWarpCatalog.Warp(39, 0, 5, 1, null, 100, 100, 0, 0) { SourceTown = 2, SourceArea = 0, AnySourceTown = false }
        ];

        // AnySourceTown=true allows warping to (143,2) from any town/area (e.g. 11/0 or 39/0)
        Check.True(SeriaWarpCatalog.Allows(warps, character, new LocalTownPoint(11, 0, 0, 0, 0), new LocalTownPoint(143, 2, 549, 298, 0), 5));
        Check.True(SeriaWarpCatalog.Allows(warps, character, new LocalTownPoint(39, 0, 0, 0, 0), new LocalTownPoint(143, 2, 549, 298, 0), 5));

        // AnySourceTown=false still strictly matches source town/area
        Check.True(SeriaWarpCatalog.Allows(warps, character, new LocalTownPoint(2, 0, 0, 0, 0), new LocalTownPoint(39, 0, 100, 100, 0), 5));
        Check.True(!SeriaWarpCatalog.Allows(warps, character, new LocalTownPoint(11, 0, 0, 0, 0), new LocalTownPoint(39, 0, 100, 100, 0), 5));
        return Task.CompletedTask;
    }

    private sealed class StubMidsummerCatalog(LocalMidsummer2021Definition def) : ILocalMidsummer2021Catalog
    {
        public LocalMidsummer2021Definition Get() => def;
    }

    private static Task FestivalLotteryFullBagMailFallback()
    {
        var account = CreateAccount();
        var ticketTpl = StackableTemplate(490715001, 65, 120, 9999, common: true);
        var rewardTpl = StackableTemplate(490715002, 65, 120, 1);
        var fillerTpl = StackableTemplate(490715099, 65, 120, 1);

        // Fill all quick slots (3..8) and all 56 consumable bag slots (65..120) so bag cannot receive rewardTpl
        var items = ImmutableArray.CreateBuilder<LocalItemAsset>();
        items.Add(StackableAsset(ticketTpl, LocalItemRules.CommonInventoryLocation, 0, 5));
        for (ushort s = 3; s <= 8; s++)
            items.Add(StackableAsset(fillerTpl, 0, s, 1));
        for (ushort s = 65; s <= 120; s++)
            items.Add(StackableAsset(fillerTpl, 0, s, 1));

        var before = new LocalAssetsSnapshot(account.OwnerGuid, account.Epoch, account.Selected!.Id, 1, [])
        {
            Items = items.ToImmutable(),
            BagExpansion = 24,
            AccountRevision = 1
        };

        var def = new LocalMidsummer2021Definition(
            ResourceHash: SampleHash,
            Ticket: ticketTpl,
            TicketCount: 1,
            OrdinaryWeight: 100,
            SpecialWeight: 0,
            GainChanceType: 0,
            ChanceRewardType: 1,
            ChanceLimit: 5,
            Rewards: [new(1, 0, rewardTpl, 1)],
            CompleteReward: rewardTpl,
            CompleteCount: 1)
        {
            IsClient110Event2024 = true,
            CategoryWeights = ImmutableDictionary<byte, uint>.Empty.Add(0, 100),
            ChancePointGains = ImmutableDictionary<byte, byte>.Empty.Add(0, 1),
            CompleteRewards = [new(rewardTpl, 1)],
            ResetLimit = 1
        };

        var catalog = new StubMidsummerCatalog(def);
        var cmd = new LocalMidsummer2021Command(1, 0);
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var plan = LocalMidsummer2021Rules.Plan(account, before, cmd, catalog, nowMs, _ => 0u);

        Check.True(plan.MailDelivered);
        Check.Equal(1, plan.Character.Gameplay.Mailbox.Mails.Length);
        Check.Equal(rewardTpl.TemplateId, plan.Character.Gameplay.Mailbox.Mails[0].Attachments[0].Asset.Template.TemplateId);
        // ValidatePlan must succeed identically for the mail fallback proof
        LocalMidsummer2021Rules.ValidatePlan(account, before, plan);
        return Task.CompletedTask;
    }

    private sealed class FreeShopCommerceCatalog(LocalNpcOffer offer) : ILocalCommerceCatalog
    {
        public bool AllowsAccountCargoPurchaseMaterials => true;
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template) => offer;
        public LocalNpcOffer ResolveDungeonNpc(LocalCharacter character, LocalDungeonDefinition dungeon, LocalDungeonRoom room, uint npc, uint shop, uint template) => throw new NotImplementedException();
        public LocalNpcOffer ResolveSummonedDelilah(LocalCharacter character, LocalDungeonDefinition dungeon, LocalDungeonRoom room, uint template) => throw new NotImplementedException();
        public void RequireNpc(LocalCharacter character, uint npc) { }
        public void RequireSale(LocalCharacter character, uint npc, uint shop) { }
        public void RequireDisassembly(LocalCharacter character, uint npc) { }
        public uint SalePrice(uint template) => 10;
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null) => ImmutableDictionary<uint, uint>.Empty;
        public IReadOnlyDictionary<uint, uint> NpcDisassemblyRewards(uint template) => ImmutableDictionary<uint, uint>.Empty;
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity) => throw new NotImplementedException();
        public LocalCashPackageOffer ResolvePackage(uint template) => throw new NotImplementedException();
        public LocalAccountCargoDefinition? AccountCargo => null;
    }

    private static Task FreeLimitedNpcPurchase()
    {
        var account = CreateAccount();
        var product = StackableTemplate(490713188, 65, 120, 10);
        var limit = new LocalNpcPurchaseLimit(Account: true, LocalCashPurchasePeriod.Lifetime, 1);
        var offer = new LocalNpcOffer(490713188, 0, false)
        {
            Purchase = new LocalNpcPurchaseDefinition(product, [], limit, 1)
        };
        var catalog = new FreeShopCommerceCatalog(offer);
        var before = new LocalAssetsSnapshot(account.OwnerGuid, account.Epoch, account.Selected!.Id, 1, [])
        {
            Gold = 0,
            BagExpansion = 24,
            AccountRevision = 1
        };

        var buy = new LocalNpcBuyCommand(1, 490713188, 1, 400001466, 400000259);
        var now = DateTimeOffset.UtcNow;
        var plan = LocalNpcPurchaseRules.Plan(account, before, new LocalNpcPurchaseProof(buy, now, 0), catalog);
        Check.Equal(1u, LocalItemRules.All(plan.Assets).Single(i => i.Template.TemplateId == 490713188).Count);
        Check.Equal(0L, plan.Assets.Gold);

        // Second purchase must be rejected by account accumulate limit 1
        var afterAccount = LocalAssetsRules.ProposedGameplayAccount(account, before, account.Selected!, plan.Assets);
        var afterAssets = plan.Assets with
        {
            Revision = afterAccount.Selected!.Revision,
            Items = plan.Assets.Items.Select(i => i.InstanceId == Guid.Empty ? i with { InstanceId = Guid.NewGuid() } : i).ToImmutableArray()
        };
        Check.Throws<InvalidDataException>(() =>
            LocalNpcPurchaseRules.Plan(afterAccount, afterAssets, new LocalNpcPurchaseProof(buy, now, 0), catalog));
        return Task.CompletedTask;
    }

    private static Task MultiListSaleAndEmblems()
    {
        // Live cloud C22 frame selling pet artifact (list=7, slot=168, count=1, checksum=353)
        byte[] petArtifactSale = Convert.FromHexString("E8030000E80300000107A8000100000061010000");
        // 100-cap default must reject list=7
        Check.Throws<ProtocolException>(() => LocalCommercePackets.ReadSale(petArtifactSale));

        // 110CN mode must accept list=7 pet artifact (160..215)
        var parsed = LocalCommercePackets.ReadSale(petArtifactSale, allowClient110Lists: true);
        Check.Equal(1, parsed.Rows.Length);
        Check.Equal((byte)7, parsed.Rows[0].List);
        Check.Equal((ushort)168, parsed.Rows[0].Slot);
        Check.Equal(1u, parsed.Rows[0].Count);

        // 110CN mode must also accept emblem slots (list=0, slot=350)
        var w = new PacketWriter(20).U32(1000).U32(1000).U8(1).U8(0).U16(350).U32(2).U32((0u + 350u + 2u) * 2u);
        byte[] emblemSale = w.Bytes();
        Check.Throws<ProtocolException>(() => LocalCommercePackets.ReadSale(emblemSale));
        var parsedEmblem = LocalCommercePackets.ReadSale(emblemSale, allowClient110Lists: true);
        Check.Equal((ushort)350, parsedEmblem.Rows[0].Slot);
        return Task.CompletedTask;
    }

    private sealed class EmptyTemplates : ILocalItemTemplates, ILocalInventoryDiscardCatalog
    {
        public LocalItemTemplate? Get(uint template) => null;
        public LocalInventoryDiscardDefinition? GetDiscard(uint template) => null;
    }

    private static Task SpecialListDiscardAndAck18List()
    {
        // ACK18 must encode list=7 (protobuf field 1 = tag 0x08, val 0x07) instead of hardcoded 0
        byte[] ack7 = LocalInventoryDiscardPackets.Accepted([new LocalDiscardRow(1, 162, 5000001, 1)], list: 7);
        Check.Equal((byte)1, ack7[0]);
        Check.Equal((byte)8, ack7[5]);
        Check.Equal((byte)7, ack7[6]);

        byte[] ack0 = LocalInventoryDiscardPackets.Accepted([new LocalDiscardRow(1, 10, 5000001, 1)]);
        Check.Equal((byte)8, ack0[5]);
        Check.Equal((byte)0, ack0[6]);

        // Discard list=7 pet artifact from SpecialAssets and verify ValidateGameplayPlan(allowSpecialRemoval: true)
        var artifact = PetArtifactAsset(5000001, 162);
        var account = CreateAccount(special: new LocalSpecialAssetsState([artifact]));
        var before = new LocalAssetsSnapshot(account.OwnerGuid, account.Epoch, account.Selected!.Id, 1, [])
        {
            BagExpansion = 24,
            AccountRevision = 1
        };

        var cmd = new LocalInventoryDiscardCommand(1, 7, 0, 0, [new LocalInventoryDiscardLine(1, 162, 5000001, 1)])
        {
            AllowClient110Lists = true
        };
        var next = LocalInventoryDiscardRules.PlanWithCharacter(account, before, cmd, new EmptyTemplates(), out var nextChar);
        Check.Equal(0, nextChar.Gameplay.SpecialAssets.Items.Length);

        // Must pass ValidateGameplayPlan when allowSpecialRemoval=true, and reject when allowSpecialRemoval=false
        LocalAssetsRules.ValidateGameplayPlan(account, before, nextChar, next, allowSpecialRemoval: true);
        Check.Throws<InvalidDataException>(() =>
            LocalAssetsRules.ValidateGameplayPlan(account, before, nextChar, next, allowSpecialRemoval: false));
        return Task.CompletedTask;
    }

    private static Task ItemLockDropAndLimitCubeEndToEnd()
    {
        // 1. Codec Trim verification using live cloud decrypted frames
        byte[] raw47 = Convert.FromHexString("C002680107A200010000000000000000");
        byte[] trimmed47 = Client110PacketCodec.TrimKnownC2SPadding(1, 47, raw47);
        Check.Equal(11, trimmed47.Length);
        var dropReq = Client110ItemLockPackets.ReadDropItem(trimmed47);
        Check.Equal((ushort)0x02C0, dropReq.X);
        Check.Equal((ushort)0x0168, dropReq.Y);
        Check.Equal((byte)7, dropReq.List);
        Check.Equal((ushort)162, dropReq.Slot);
        Check.Equal(1u, dropReq.Count);

        byte[] raw267 = Convert.FromHexString("0031000000000000");
        byte[] trimmed267 = Client110PacketCodec.TrimKnownC2SPadding(1, 267, raw267);
        Check.Equal(3, trimmed267.Length);
        var lockReq = Client110ItemLockPackets.ReadLockRequest(trimmed267);
        Check.Equal((byte)0, lockReq.List);
        Check.Equal((ushort)49, lockReq.Slot);

        byte[] raw338 = Convert.FromHexString("0D00358FDC175F00FF00000000000000");
        byte[] trimmed338 = Client110PacketCodec.TrimKnownC2SPadding(1, 338, raw338);
        Check.Equal(9, trimmed338.Length);
        var cubeReq = Client110ItemLockPackets.ReadUseLimitCube(trimmed338);
        Check.Equal((ushort)13, cubeReq.SourceSlot);
        Check.Equal(400330549u, cubeReq.SourceTemplateId);
        Check.Equal((ushort)95, cubeReq.TargetSlot);
        Check.Equal((byte)0xFF, cubeReq.Flag);

        // 2. Wire layout redlines (ACK267 4B/3B, ACK268 8B/7B asymmetric fail, ACK269 4B/3B, N251, N252, ACK47 8B/3B, ACK338 3B)
        Check.Equal(4, Client110ItemLockPackets.LockAccepted4(0, 49).Length);
        Check.Equal(3, Client110ItemLockPackets.LockRejected3().Length);
        Check.Equal(8, Client110ItemLockPackets.UnlockAccepted8(0, 49, 1796500000).Length);
        Check.Equal(7, Client110ItemLockPackets.UnlockRejected7(0x11, 0).Length);
        Check.Equal(4, Client110ItemLockPackets.UnlockCancelAccepted4(0, 49).Length);
        Check.Equal(3, Client110ItemLockPackets.UnlockCancelRejected3().Length);
        Check.Equal(3, Client110ItemLockPackets.ItemUnlockNotice(0, 49).Length);
        Check.Equal(8, Client110ItemLockPackets.DropItemAccepted8(7, 162, 1).Length);
        Check.Equal(3, Client110ItemLockPackets.DropItemRejected3().Length);
        Check.Equal(3, Client110ItemLockPackets.UseLimitCubeRejected3().Length);

        byte[] n251 = Client110ItemLockPackets.ItemLockListNotice([
            new Client110ItemLockEntry(0, 49, 1),
            new Client110ItemLockEntry(7, 162, 2, 1796500060u)
        ]);
        // 2B count + (1+2+1=4B for state=1) + (1+2+1+4=8B for state=2) = 14B
        Check.Equal(14, n251.Length);
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(n251.AsSpan(0, 2)));
        Check.Equal(1796500060u, BinaryPrimitives.ReadUInt32LittleEndian(n251.AsSpan(10, 4)));

        // 3. Domain state machine + persistence validation guards (ordinary & special)
        var artifact = PetArtifactAsset(5000001, 162);
        var account = CreateAccount(special: new LocalSpecialAssetsState([artifact]));
        var potionTpl = StackableTemplate(490714196, 65, 120, 100);
        var potion = StackableAsset(potionTpl, 0, 65, 10);
        var before = new LocalAssetsSnapshot(account.OwnerGuid, account.Epoch, account.Selected!.Id, 1, [])
        {
            Items = [potion],
            BagExpansion = 24,
            AccountRevision = 1
        };

        long t0 = 1796500000;
        // Lock ordinary item
        var (lockedAssets, _, _) = LocalItemLockRules.PlanOrdinary(account, before, new LocalClient110ItemLockCommand(0, 65, LocalItemLockOperation.Lock, t0));
        Check.True(LocalItemRules.All(lockedAssets).Single().Attributes.Locked);
        Check.True(LocalAssetsRules.ConservesMoveQuantities(account, before, lockedAssets));
        LocalAssetsRules.ValidateGameplayPlan(account, before, account.Selected!, lockedAssets);

        // Request unlock -> UnlockAt = t0 + 60
        var acc1 = LocalAssetsRules.ProposedGameplayAccount(account, before, account.Selected!, lockedAssets);
        var (unlockingAssets, unlockAt, immediate) = LocalItemLockRules.PlanOrdinary(acc1, lockedAssets, new LocalClient110ItemLockCommand(0, 65, LocalItemLockOperation.Unlock, t0));
        Check.True(!immediate);
        Check.Equal(t0 + LocalItemLockRules.UnlockDelaySeconds, unlockAt);
        LocalAssetsRules.ValidateGameplayPlan(acc1, lockedAssets, acc1.Selected!, unlockingAssets);

        // Cancel unlock -> still locked, UnlockAt = null
        var acc2 = LocalAssetsRules.ProposedGameplayAccount(acc1, lockedAssets, acc1.Selected!, unlockingAssets);
        var (canceledAssets, cancelAt, _) = LocalItemLockRules.PlanOrdinary(acc2, unlockingAssets, new LocalClient110ItemLockCommand(0, 65, LocalItemLockOperation.CancelUnlock, t0 + 10));
        Check.True(cancelAt is null);
        Check.True(LocalItemRules.All(canceledAssets).Single().Attributes.Locked);
        LocalAssetsRules.ValidateGameplayPlan(acc2, unlockingAssets, acc2.Selected!, canceledAssets);

        // Lock special pet artifact and expire after unlock delay
        var acc3 = LocalAssetsRules.ProposedGameplayAccount(acc2, unlockingAssets, acc2.Selected!, canceledAssets);
        var (lockedSpecialChar, _, _) = LocalItemLockRules.PlanSpecial(acc3, canceledAssets, new LocalClient110ItemLockCommand(7, 162, LocalItemLockOperation.Lock, t0));
        LocalAssetsRules.ValidateGameplayPlan(acc3, canceledAssets, lockedSpecialChar, canceledAssets);

        var acc4 = LocalAssetsRules.ProposedGameplayAccount(acc3, canceledAssets, lockedSpecialChar, canceledAssets);
        var assets4 = canceledAssets with { Revision = acc4.Selected!.Revision };
        var (unlockingSpecialChar, specialUnlockAt, _) = LocalItemLockRules.PlanSpecial(acc4, assets4, new LocalClient110ItemLockCommand(7, 162, LocalItemLockOperation.Unlock, t0));
        Check.Equal(t0 + LocalItemLockRules.UnlockDelaySeconds, specialUnlockAt);
        LocalAssetsRules.ValidateGameplayPlan(acc4, assets4, unlockingSpecialChar, assets4);

        var acc5 = LocalAssetsRules.ProposedGameplayAccount(acc4, assets4, unlockingSpecialChar, assets4);
        var assets5 = assets4 with { Revision = acc5.Selected!.Revision };
        Check.True(!LocalItemLockRules.HasExpiredUnlock(acc5, assets5, t0 + LocalItemLockRules.UnlockDelaySeconds - 1));
        Check.True(LocalItemLockRules.HasExpiredUnlock(acc5, assets5, t0 + LocalItemLockRules.UnlockDelaySeconds));
        var (expiredChar, expiredAssets, unlockedSlots) = LocalItemLockRules.PlanExpire(acc5, assets5, t0 + LocalItemLockRules.UnlockDelaySeconds + 1);
        Check.Equal(1, unlockedSlots.Length);
        Check.Equal(((byte)7, (ushort)162), unlockedSlots[0]);
        Check.True(!expiredChar.Gameplay.SpecialAssets.Items[0].Attributes.Locked);
        Check.True(!LocalItemLockRules.HasExpiredUnlock(
            acc5 with { Selected = expiredChar, Characters = [expiredChar] }, expiredAssets, t0 + LocalItemLockRules.UnlockDelaySeconds + 1));
        LocalAssetsRules.ValidateGameplayPlan(acc5, assets5, expiredChar, expiredAssets);
        return Task.CompletedTask;
    }

    private static async Task OnlineExpiredItemLockSettlesAndUnblocksMove()
    {
        long nowUnix = 1_798_126_400L;
        int expireCommands = 0;
        var executor = new InlineItemLockExpireExecutor(cmd =>
        {
            if (cmd is LocalClient110ItemLockExpireCommand expire)
            {
                expireCommands++;
                return expire;
            }
            return null;
        });
        await using var session = new GameSession(16, executor);

        var account = CreateAccount() with { OwnerGuid = session.Id };
        var broomTpl = new LocalItemTemplate(106040538, LocalItemKind.Equipment, 9, 64, 12, 1, 0, 95, 1024, SampleHash)
        {
            WornSlotIsNative = true,
            MaximumDurability = 45
        };
        var broom = new LocalItemAsset(
            Guid.NewGuid(),
            broomTpl,
            Count: 1,
            Location: 0,
            Slot: 63,
            Attributes: new LocalItemAttributes(763754184, 45, Locked: true) { UnlockAt = nowUnix - 10 },
            Raw119: new byte[119].ToImmutableArray(),
            Detail: []);
        var before = new LocalAssetsSnapshot(session.Id, account.Epoch, account.Selected!.Id, 1, [])
        {
            Items = [broom],
            BagExpansion = 24,
            AccountRevision = account.AssetRevision
        };
        var moveReq = new LocalAssetMove(1, 0, 62, 0, 0, 0, 63, broomTpl.TemplateId, 0, uint.MaxValue, 0, 0)
        {
            Client110WearMove = true
        };

        // 1. 到期未结算前仍会按 Locked=true 拦截移动
        Check.True(LocalItemLockRules.HasExpiredUnlock(account, before, nowUnix));
        Check.True(!LocalItemLockRules.HasExpiredUnlock(account, before, nowUnix - 11));
        Check.Throws<InvalidDataException>(() => LocalAssetsRules.PlanContainerMove(account, before, moveReq));

        // 2. 通过真实 Session + RouteContext 触发 SettleExpiredItemLocksAsync，验证自动清锁与 N252 推送
        await session.SubmitAsync(new SeedLockTestStates([account, before]));

        var sent = new List<WirePacket>();
        var context = new RouteContext(
            session,
            (raw, _) =>
            {
                sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true
        };

        bool settled = await Client110AssetsSkillsModule.SettleExpiredItemLocksAsync(
            context, 0, DateTimeOffset.FromUnixTimeSeconds(nowUnix), CancellationToken.None);
        Check.True(settled);
        Check.Equal(1, expireCommands);
        Check.Equal(1, sent.Count);
        Check.Equal(Client110ItemLockPackets.ItemUnlockNoticeOpcode, sent[0].Opcode);
        Check.Bytes(Client110ItemLockPackets.ItemUnlockNotice(0, 63), sent[0].Body);

        var updatedAssets = session.Snapshot.Get<LocalAssetsSnapshot>()!;
        var updatedAccount = session.Snapshot.Get<LocalAccountSnapshot>()!;
        var unlockedBroom = LocalItemRules.All(updatedAssets).Single();
        Check.True(!unlockedBroom.Attributes.Locked);
        Check.True(unlockedBroom.Attributes.UnlockAt is null);
        Check.True(!LocalItemLockRules.HasExpiredUnlock(updatedAccount, updatedAssets, nowUnix));

        // 3. 再次结算幂等：无重复提交、无重复发包
        bool settledAgain = await Client110AssetsSkillsModule.SettleExpiredItemLocksAsync(
            context, 0, DateTimeOffset.FromUnixTimeSeconds(nowUnix), CancellationToken.None);
        Check.True(settledAgain);
        Check.Equal(1, expireCommands);
        Check.Equal(1, sent.Count);

        // 4. 结算后背包内换格直接放行
        var moved = LocalAssetsRules.PlanContainerMove(updatedAccount, updatedAssets, moveReq);
        Check.Equal((ushort)62, LocalItemRules.All(moved.Next).Single().Slot);
    }

    private sealed record SeedLockTestStates(ImmutableArray<IModuleState> States) : SessionCommand;
    private sealed record SeedLockOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Seeded";
    }

    private sealed class InlineItemLockExpireExecutor(Func<SessionCommand, LocalClient110ItemLockExpireCommand?> onExpire) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is SeedLockTestStates seed)
                return ValueTask.FromResult(new CommandEffect("Seed", new SeedLockOutcome(seed.States)));

            if (onExpire(command) is { } expire)
            {
                var acc = context.Snapshot.Get<LocalAccountSnapshot>()!;
                var ast = context.Snapshot.Get<LocalAssetsSnapshot>()!;
                var (nextChar, nextAssets, unlocked) = LocalItemLockRules.PlanExpire(acc, ast, expire.NowUnix);
                var nextAcc = unlocked.IsDefaultOrEmpty
                    ? acc
                    : LocalAssetsRules.ProposedGameplayAccount(acc, ast, nextChar, nextAssets);
                var outcome = new LocalAssetsOutcome(LocalAssetsStatus.Projected, nextAcc, nextAssets,
                    Apply: true, ApplyAccount: true)
                {
                    UnlockedItemSlots = unlocked
                };
                return ValueTask.FromResult(new CommandEffect("LocalAssets", outcome));
            }
            throw new InvalidOperationException($"Unexpected command {command.GetType().Name}");
        }
    }

    private static Task LockedMaterialAcquisitionStacksAndPreservesLocks()
    {
        var matTpl = StackableTemplate(10332475, first: 121, last: 176, stackLimit: 100);
        var account = CreateAccount();
        long t0 = 1796500000;

        // 1. 物品安全锁（含解锁倒计时）+ 整理锁双锁材料，再次获取自动堆叠且保留原锁
        var rawSortLocked = new byte[119];
        rawSortLocked[LocalInventorySortRules.Client110BagSortLockOffset] = 1;
        var lockedMat = new LocalItemAsset(
            Guid.NewGuid(),
            matTpl,
            Count: 25,
            Location: 0,
            Slot: 125,
            Attributes: new LocalItemAttributes(0, 0, Locked: true) { UnlockAt = t0 + 60 },
            Raw119: rawSortLocked.ToImmutableArray(),
            Detail: []);
        var before = new LocalAssetsSnapshot(account.OwnerGuid, account.Epoch, account.Selected!.Id, 1, [])
        {
            Items = [lockedMat],
            BagExpansion = 24,
            AccountRevision = 1
        };

        var grant1 = new LocalAssetGrant(matTpl, 30, new LocalItemAttributes(0, 0));
        var after1 = LocalAssetMutations.PlanGrant(account, before, grant1);
        LocalAssetsRules.ValidateGameplayPlan(account, before, account.Selected!, after1);
        var rows1 = LocalItemRules.All(after1);
        Check.Equal(1, rows1.Length);
        Check.Equal(lockedMat.InstanceId, rows1[0].InstanceId);
        Check.Equal((ushort)125, rows1[0].Slot);
        Check.Equal(55u, rows1[0].Count);
        Check.True(rows1[0].Attributes.Locked);
        Check.Equal(t0 + 60, rows1[0].Attributes.UnlockAt);
        Check.Equal((byte)1, rows1[0].Raw119[LocalInventorySortRules.Client110BagSortLockOffset]);

        // 2. 溢出单格上限时，原锁格补满 100，溢出部分落入新空格且不带锁
        var acc2 = LocalAssetsRules.ProposedGameplayAccount(account, before, account.Selected!, after1);
        var assets2 = after1 with { Revision = acc2.Selected!.Revision };
        var after2 = LocalAssetMutations.PlanGrant(acc2, assets2, new LocalAssetGrant(matTpl, 60, new LocalItemAttributes(0, 0)));
        LocalAssetsRules.ValidateGameplayPlan(acc2, assets2, acc2.Selected!, after2);
        var rows2 = LocalItemRules.All(after2).OrderBy(r => r.Slot).ToArray();
        Check.Equal(2, rows2.Length);
        var origRow = rows2.Single(r => r.InstanceId == lockedMat.InstanceId);
        var spillRow = rows2.Single(r => r.InstanceId != lockedMat.InstanceId);
        Check.Equal(100u, origRow.Count);
        Check.True(origRow.Attributes.Locked);
        Check.Equal((byte)1, origRow.Raw119[LocalInventorySortRules.Client110BagSortLockOffset]);
        Check.Equal(15u, spillRow.Count);
        Check.True(!spillRow.Attributes.Locked);
        Check.Equal((byte)0, spillRow.Raw119[LocalInventorySortRules.Client110BagSortLockOffset]);

        // 3. 满包状态下有未满的加锁材料，再次获取不超过余量时可成功堆叠不报满包
        var fillerTpl = StackableTemplate(10332499, first: 121, last: 176, stackLimit: 100);
        var fullItems = new List<LocalItemAsset> { lockedMat };
        for (ushort s = 121; s <= 176; s++)
        {
            if (s == lockedMat.Slot) continue;
            fullItems.Add(StackableAsset(fillerTpl, 0, s, 1));
        }
        var fullBagBefore = before with { Items = fullItems.ToImmutableArray() };
        var fullBagAfter = LocalAssetMutations.PlanGrant(account, fullBagBefore, new LocalAssetGrant(matTpl, 10, new LocalItemAttributes(0, 0)));
        LocalAssetsRules.ValidateGameplayPlan(account, fullBagBefore, account.Selected!, fullBagAfter);
        Check.Equal(35u, LocalItemRules.All(fullBagAfter).Single(r => r.InstanceId == lockedMat.InstanceId).Count);

        // 4. 不同期限的同款材料严格不混叠
        var timedTpl = new LocalItemTemplate(10332476, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, SampleHash)
        {
            PvfGiftItem = true,
            RelativeLifetimeSeconds = 86400
        };
        var rawExp1 = new byte[119];
        BinaryPrimitives.WriteInt32LittleEndian(rawExp1.AsSpan(56, 4), (int)(t0 + 1000));
        var lockedTimed = new LocalItemAsset(
            Guid.NewGuid(), timedTpl, 5, 0, 121,
            new LocalItemAttributes(0, 0, ExpiresAt: (int)(t0 + 1000), Locked: true),
            rawExp1.ToImmutableArray(), []);
        var rawExp2 = new byte[119];
        BinaryPrimitives.WriteInt32LittleEndian(rawExp2.AsSpan(56, 4), (int)(t0 + 5000));
        var timedBefore = before with { Items = [lockedTimed] };
        var timedAfter = LocalAssetMutations.PlanGrant(account, timedBefore,
            new LocalAssetGrant(timedTpl, 3, new LocalItemAttributes(0, 0, ExpiresAt: (int)(t0 + 5000)), rawExp2.ToImmutableArray()));
        LocalAssetsRules.ValidateGameplayPlan(account, timedBefore, account.Selected!, timedAfter);
        Check.Equal(2, LocalItemRules.All(timedAfter).Length);

        // 5. 邮件附件领取：未加锁附件自动堆叠进背包中已加安全锁+整理锁的同款材料并通过完整邮件校验
        var mailAsset = StackableAsset(matTpl, 0, 121, 12);
        var mail = new LocalMail(
            MailId: 9001,
            DeliveryKey: "test-locked-stack-mail:1",
            Fingerprint: SampleHash,
            Sender: "System",
            Title: "Reward",
            Body: "Stack into locked",
            Gold: 0,
            Created: (uint)t0,
            Attachments: [new LocalMailAttachment(ClaimId: 1, Asset: mailAsset, Claimed: false)],
            Read: false,
            Saved: false,
            Deleted: false,
            GoldClaimed: true);
        var mailChar = account.Selected! with
        {
            Gameplay = account.Selected.Gameplay with
            {
                Mailbox = new LocalMailboxState(
                    [mail],
                    ImmutableDictionary<string, LocalMailDeliveryReceipt>.Empty.Add(
                        mail.DeliveryKey, new LocalMailDeliveryReceipt(mail.Fingerprint, mail.MailId)))
            }
        };
        var mailAccount = account with { Characters = [mailChar], Selected = mailChar };
        var (mailAfterAssets, targets) = LocalAssetMutations.PlanMailTransfer(mailAccount, before, mailAsset);
        Check.Equal(1, targets.Length);
        Check.Equal(lockedMat.InstanceId, targets[0].InstanceId);
        Check.Equal(12u, targets[0].Count);
        var claimedMail = mail with { Read = true, Attachments = [mail.Attachments[0] with { Claimed = true }] };
        var claimedChar = mailChar with
        {
            Gameplay = mailChar.Gameplay with
            {
                Mailbox = mailChar.Gameplay.Mailbox with
                {
                    Mails = [claimedMail],
                    ClaimTransfers = ImmutableDictionary<long, LocalMailTransferReceipt>.Empty.Add(
                        1, new LocalMailTransferReceipt(1, mailAsset, targets))
                }
            }
        };
        LocalAssetsRules.ValidateGameplayPlan(mailAccount, before, claimedChar, mailAfterAssets);
        var mergedMailRow = LocalItemRules.All(mailAfterAssets).Single();
        Check.Equal(37u, mergedMailRow.Count);
        Check.True(mergedMailRow.Attributes.Locked);
        Check.Equal((byte)1, mergedMailRow.Raw119[LocalInventorySortRules.Client110BagSortLockOffset]);

        // 6. 特殊保留资产（非 SupportedNew，带 Detail）即使加锁仍严格禁止被增发复制
        var specialLocked = lockedMat with { Detail = [1, 2, 3] };
        var specialBefore = before with { Items = [specialLocked] };
        var forgedAfter = specialBefore with { Items = [specialLocked with { Count = specialLocked.Count + 1 }] };
        Check.Throws<InvalidDataException>(() =>
            LocalAssetsRules.ValidateGameplayPlan(account, specialBefore, account.Selected!, forgedAfter));

        return Task.CompletedTask;
    }

    private static Task OtherBuffSwap1492AndElvenmereWireCodec()
    {
        // 1. C1492 codec trims 8B padded XTEA body to 2B and decodes targetPeerId
        byte[] raw1492 = new byte[8];
        BinaryPrimitives.WriteUInt16LittleEndian(raw1492, 42);
        byte[] trimmed1492 = Client110PacketCodec.TrimKnownC2SPadding(1, LocalBuffRegistrationPackets.OtherUserSwitchInvenListOpcode, raw1492);
        Check.Equal(2, trimmed1492.Length);
        Check.Equal((ushort)42, LocalBuffRegistrationPackets.ReadOtherUserSwitchInvenRequest(trimmed1492));

        // 2. ACK1492 layout: empty, ordinary weapon, and avatar with sockets/colors/cloneOption
        byte[] emptyAck = LocalBuffRegistrationPackets.OtherUserSwitchInvenAccepted(42, 0, []);
        Check.Equal(6, emptyAck.Length);
        Check.Equal((byte)1, emptyAck[0]);
        Check.Equal((ushort)42, BinaryPrimitives.ReadUInt16LittleEndian(emptyAck.AsSpan(1, 2)));
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(emptyAck.AsSpan(3, 2)));
        Check.Equal((byte)0, emptyAck[5]);

        byte[] row188 = new byte[Client110AssetsPackets.ItemRowBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(row188.AsSpan(2, 4), 100100u);
        var entries = new Client110OtherBuffSwapEntry[]
        {
            new(0, 3, 12, row188),
            new(11, 1, 5, row188, IsAvatar: true, Avatar: new LocalAvatarWireDetail([1, 2, 3, 4], [10, 20, 30, 40], 7777u))
        };
        byte[] fullAck = LocalBuffRegistrationPackets.OtherUserSwitchInvenAccepted(42, 315, entries);
        // Header(6) + ord(4+188=192) + avatar(4+188 + 4+4 sockets + 4+4 colors + 4 clone = 212) = 410B
        Check.Equal(410, fullAck.Length);
        Check.Equal((byte)2, fullAck[5]);
        Check.Equal(7777u, BinaryPrimitives.ReadUInt32LittleEndian(fullAck.AsSpan(fullAck.Length - 4, 4)));

        // 3. Elvenmere C2014 (25B trimmed from 32B), ACK2014 (6B), N2201 (203B), N2202 (26B) & weekly reward table
        byte[] raw2014 = new byte[32];
        BinaryPrimitives.WriteUInt32LittleEndian(raw2014.AsSpan(13, 4), Client110ElvenmerePackets.TeleportModeAdvance);
        BinaryPrimitives.WriteUInt32LittleEndian(raw2014.AsSpan(17, 4), uint.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(raw2014.AsSpan(21, 4), uint.MaxValue);
        byte[] trimmed2014 = Client110PacketCodec.TrimKnownC2SPadding(1, Client110ElvenmerePackets.TeleportMapOpcode, raw2014);
        Check.Equal(25, trimmed2014.Length);
        var req2014 = Client110ElvenmerePackets.ReadTeleportRequest(trimmed2014);
        Check.Equal(Client110ElvenmerePackets.TeleportModeAdvance, req2014.Mode);
        Check.Equal(uint.MaxValue, req2014.TargetMapId);
        Check.Equal(uint.MaxValue, req2014.BattleGroupType);

        byte[] ack2014 = Client110ElvenmerePackets.TeleportAccepted();
        Check.Equal(6, ack2014.Length);
        Check.Equal((byte)1, ack2014[0]);
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(ack2014.AsSpan(1, 4)));

        byte[] weekly = new byte[100];
        weekly[0] = 1;
        byte[] n2201Wait = Client110ElvenmerePackets.InfoNotice(86, 0, Client110ElvenmerePackets.WaitingRoomFloor, weekly, new byte[100]);
        Check.Equal(203, n2201Wait.Length);
        Check.Equal((byte)86, n2201Wait[0]);
        Check.Equal((byte)0, n2201Wait[1]);
        Check.Equal((byte)0, n2201Wait[2]);
        Check.Equal((byte)1, n2201Wait[3]);

        byte[] n2201End = Client110ElvenmerePackets.InfoNotice(86, 100, Client110ElvenmerePackets.ChallengeEndFloor, weekly, new byte[100]);
        Check.Equal((byte)0xFF, n2201End[2]);

        byte[] n2202 = Client110ElvenmerePackets.UnassignMonsterAdd(0x7001u, Client110ElvenmereModule.FloorClearDummyMonsterId);
        Check.Equal(26, n2202.Length);
        Check.Equal((byte)1, n2202[0]);
        Check.Equal(ushort.MaxValue, BinaryPrimitives.ReadUInt16LittleEndian(n2202.AsSpan(1, 2)));
        Check.Equal(0x7001u, BinaryPrimitives.ReadUInt32LittleEndian(n2202.AsSpan(3, 4)));
        Check.Equal(Client110ElvenmereModule.FloorClearDummyMonsterId, BinaryPrimitives.ReadUInt32LittleEndian(n2202.AsSpan(7, 4)));
        Check.Equal(100u, BinaryPrimitives.ReadUInt32LittleEndian(n2202.AsSpan(14, 4)));
        Check.Equal(ulong.MaxValue, BinaryPrimitives.ReadUInt64LittleEndian(n2202.AsSpan(18, 8)));

        Check.Equal((Client110ElvenmereModule.LeafRewardItemId, 30u), Client110ElvenmereModule.WeeklyRewardForFloor(35));
        Check.Equal((Client110ElvenmereModule.SeedRewardItemId, 150u), Client110ElvenmereModule.WeeklyRewardForFloor(100));
        Check.Equal((0u, 0u), Client110ElvenmereModule.SeasonRewardForFloor(4));
        Check.Equal((10333027u, 1u), Client110ElvenmereModule.SeasonRewardForFloor(5));
        Check.Equal((10333719u, 5u), Client110ElvenmereModule.SeasonRewardForFloor(25));
        Check.Equal((10333022u, 1u), Client110ElvenmereModule.SeasonRewardForFloor(100));
        for (byte f = 5; f <= 100; f += 5)
            Check.True(Client110ElvenmereModule.SeasonRewardForFloor(f).ItemId != 0, $"Season reward missing at floor {f}");

        // 4. Elvenmere C16 Field5 (start floor 1/36/61/86) admission & ResolveStartFloor
        foreach (ushort startFloor in new ushort[] { 1, 36, 61, 86, 100 })
        {
            var req16 = new EnterDungeonRequest(Client110ElvenmereModule.DungeonId, 2, startFloor, 0, 0, ushort.MaxValue, 0, 0, 0, 0, null);
            Check.True(Client110DungeonModule.SupportedOptions110(req16), $"Elvenmere C16 Field5={startFloor} must be accepted");
        }
        Check.False(Client110DungeonModule.SupportedOptions110(
            new EnterDungeonRequest(Client110ElvenmereModule.DungeonId, 2, 101, 0, 0, ushort.MaxValue, 0, 0, 0, 0, null)));
        Check.False(Client110DungeonModule.SupportedOptions110(
            new EnterDungeonRequest(100003305u, 2, 36, 0, 0, ushort.MaxValue, 0, 0, 0, 0, null)));
        Check.Equal((byte)1, Client110ElvenmereModule.ResolveStartFloor(0, 1));
        Check.Equal((byte)36, Client110ElvenmereModule.ResolveStartFloor(1, 36));
        Check.Equal((byte)61, Client110ElvenmereModule.ResolveStartFloor(2, 61));
        Check.Equal((byte)86, Client110ElvenmereModule.ResolveStartFloor(3, 86));
        Check.Equal((byte)61, Client110ElvenmereModule.ResolveStartFloor(uint.MaxValue, 61));
        Check.Equal((byte)36, Client110ElvenmereModule.ResolveStartFloor(0, 36));
        Check.Equal((byte)86, Client110ElvenmereModule.ResolveStartFloor(3, 0));

        // 5. Elvenmere 完整战斗与奖励持久化闭环验证
        return VerifyElvenmereFullLifecycleAsync();
    }

    private static async Task VerifyElvenmereFullLifecycleAsync()
    {
        var session = new GameSession(16, new SeedOnlyExecutor());
        try
        {
            var currentClock = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.FromHours(8));
            var store = new InMemoryClient110AdvancedDungeonStore();
            var account = CreateAccount(LocalEntryPhase.TownReady, 110);
            var startRoom = new LocalDungeonRoom(0, 0, 100007201u, []);
            var def = new LocalDungeonDefinition(Client110ElvenmereModule.DungeonId, 110, 0, 0, 0, startRoom)
            {
                Rooms = [startRoom],
                ChallengeStage = 99
            };
            var run = new LocalDungeonState(session.Id, account.Epoch, account.Selected!.Id, LocalDungeonPhase.Ready, 163, [def.Id], def, 123)
            {
                RunId = Guid.NewGuid(),
                Room = startRoom
            };
            await session.SubmitAsync(new SeedOnlyCommand([account, run]));

            var sent = new List<WirePacket>();
            var ctx = new RouteContext(session,
                (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
                (_, _) => ValueTask.CompletedTask)
            { Client110Bridge = true };

            RouteRegistry BuildRoutes() => new(Client110ElvenmereModule.Routes(
                [
                    new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 15), new PassThroughHandler()),
                    new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 36), new PassThroughHandler()),
                    new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 37), new PassThroughHandler()),
                    new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 39), new PassThroughHandler()),
                    new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 40), new PassThroughHandler()),
                    new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 46), new PassThroughHandler()),
                    new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 117), new PassThroughHandler())
                ],
                clock: () => currentClock,
                advancedStore: store));

            var routes = BuildRoutes();

            async Task<RouteResult> Send(ushort opcode, byte[] body, ushort seq)
            {
                Check.True(routes.TryGet(new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode), out var h));
                return await h!.HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, []), ctx, CancellationToken.None);
            }

            byte[] BuildC2014(uint mode)
            {
                byte[] b = new byte[25];
                BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(13, 4), mode);
                BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(17, 4), uint.MaxValue);
                BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(21, 4), uint.MaxValue);
                return b;
            }

            byte[] BuildC39(uint actorKey)
            {
                byte[] b = new byte[70];
                BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0, 4), actorKey);
                return b;
            }

            // 1) C37 进等候室：必须下发 N2201(start=99, weekly=0, current=0)，绝不可发 0xFF！
            sent.Clear();
            await Send(37, new byte[8], 1);
            var n2201Wait = sent.Single(p => p.Class == 0 && p.Opcode == 2201);
            Check.Equal((byte)99, n2201Wait.Body[0]);
            Check.Equal((byte)0, n2201Wait.Body[1]);
            Check.Equal((byte)0, n2201Wait.Body[2]);

            // 2) 走近传送门发 C2014(mode=0) -> 严格顺序 N2201(floor=99) -> N2202(109014526) -> ACK2014
            sent.Clear();
            var tp99 = await Send(2014, BuildC2014(Client110ElvenmerePackets.TeleportModeAdvance), 2);
            Check.Equal("Client110ElvenmereTeleported", tp99.Outcome);
            Check.Equal(3, sent.Count);
            Check.Equal((ushort)2201, sent[0].Opcode);
            Check.Equal((byte)99, sent[0].Body[2]);
            Check.Equal((byte)0, sent[0].Body[3 + 98]); // 进层瞬间奖励标志位必须为 0，否则客户端 0x4ad 不显示本层奖励提示
            Check.Equal((ushort)2202, sent[1].Opcode);
            uint dummy99 = BinaryPrimitives.ReadUInt32LittleEndian(sent[1].Body.AsSpan(3, 4));
            Check.True(dummy99 is >= 0x7001u and <= 0x7EFFu);
            Check.Equal(Client110ElvenmereModule.FloorClearDummyMonsterId, BinaryPrimitives.ReadUInt32LittleEndian(sent[1].Body.AsSpan(7, 4)));
            Check.Equal((ushort)2014, sent[2].Opcode);
            Check.Equal((byte)1, sent[2].Class);

            // 3) 击杀普通波次小怪 (actor != dummy99) -> 必须下发 9B 空掉落 N38(deadActor) 驱动客户端销毁小怪
            sent.Clear();
            var mobKill = await Send(39, BuildC39(0x1001u), 3);
            Check.Equal("Client110ElvenmereDynamicKillAccepted", mobKill.Outcome);
            Check.Equal(1, sent.Count);
            Check.Equal((byte)0, sent[0].Class);
            Check.Equal((ushort)38, sent[0].Opcode);
            Check.Equal(9, sent[0].Body.Length);
            Check.Equal((ushort)0x1001, BinaryPrimitives.ReadUInt16LittleEndian(sent[0].Body.AsSpan(0, 2)));

            // 4) 清完 99 层所有波次自动处决 dummy99 (109014526) -> 必须先发 9B N38(dummy99) 销毁假人开启传送门 109084535，再推 N2201(weekly=99, current=99)
            sent.Clear();
            var clear99 = await Send(39, BuildC39(dummy99), 4);
            Check.Equal("Client110ElvenmereFloorCleared", clear99.Outcome);
            Check.Equal(2, sent.Count);
            Check.Equal((ushort)38, sent[0].Opcode);
            Check.Equal((ushort)dummy99, BinaryPrimitives.ReadUInt16LittleEndian(sent[0].Body.AsSpan(0, 2)));
            Check.Equal((ushort)2201, sent[1].Opcode);
            Check.Equal((byte)99, sent[1].Body[1]);
            Check.Equal((byte)99, sent[1].Body[2]);
            Check.Equal((byte)1, sent[1].Body[3 + 98]); // 99 层每周奖励置 1
            Check.Equal((byte)0, sent[1].Body[103 + 98]); // 99 层无赛季奖励

            // 5) 走传送门进 100 层 -> N2201(100, weeklyRewards[99]=0, seasonRewards[99]=0) -> N2202(109014526) -> ACK2014
            sent.Clear();
            await Send(2014, BuildC2014(Client110ElvenmerePackets.TeleportModeAdvance), 5);
            Check.Equal((byte)100, sent[0].Body[2]);
            Check.Equal((byte)0, sent[0].Body[3 + 99]);
            Check.Equal((byte)0, sent[0].Body[103 + 99]);
            uint dummy100 = BinaryPrimitives.ReadUInt32LittleEndian(sent[1].Body.AsSpan(3, 4));

            // 6) 处决第 100 层 dummy100 -> 先发 9B N38(dummy100)，再发 N2201(weekly=100, current=0xFF, 每周+赛季位均置 1) 驱动客户端切 state=2
            sent.Clear();
            var clear100 = await Send(39, BuildC39(dummy100), 6);
            Check.Equal("Client110ElvenmereFloorCleared", clear100.Outcome);
            Check.Equal(2, sent.Count);
            Check.Equal((ushort)38, sent[0].Opcode);
            Check.Equal((ushort)dummy100, BinaryPrimitives.ReadUInt16LittleEndian(sent[0].Body.AsSpan(0, 2)));
            var n2201End = sent[1];
            Check.Equal((ushort)2201, n2201End.Opcode);
            Check.Equal((byte)100, n2201End.Body[1]);
            Check.Equal((byte)0xFF, n2201End.Body[2]);
            Check.Equal((byte)1, n2201End.Body[3 + 99]);
            Check.Equal((byte)1, n2201End.Body[103 + 99]);

            // 7) 客户端切 state=2 发 C2014(mode=1) 回等候室 -> 严格下发 N2202(109014527 FinalClearDummy) + ACK2014
            sent.Clear();
            var retWait = await Send(2014, BuildC2014(Client110ElvenmerePackets.TeleportModeReturnWaitingRoom), 7);
            Check.Equal("Client110ElvenmereReturnWaitingRoom", retWait.Outcome);
            Check.Equal(2, sent.Count);
            Check.Equal((byte)0, sent[0].Class);
            Check.Equal((ushort)2202, sent[0].Opcode);
            uint finalClearDummy = BinaryPrimitives.ReadUInt32LittleEndian(sent[0].Body.AsSpan(3, 4));
            Check.Equal(Client110ElvenmereModule.DungeonClearDummyMonsterId, BinaryPrimitives.ReadUInt32LittleEndian(sent[0].Body.AsSpan(7, 4)));
            Check.Equal((byte)1, sent[1].Class);
            Check.Equal((ushort)2014, sent[1].Opcode);

            // 8) 玩家关闭 0x214 结算窗后客户端自动处决 109014527 上报 C39(finalClearDummy) -> 下发 9B N38 + 0B N31 通关通知
            sent.Clear();
            var bossClear = await Send(39, BuildC39(finalClearDummy), 8);
            Check.Equal("Client110ElvenmereDungeonCleared", bossClear.Outcome);
            Check.Equal(2, sent.Count);
            Check.Equal((ushort)38, sent[0].Opcode);
            Check.Equal((ushort)finalClearDummy, BinaryPrimitives.ReadUInt16LittleEndian(sent[0].Body.AsSpan(0, 2)));
            Check.Equal((ushort)31, sent[1].Opcode);
            Check.Equal(0, sent[1].Body.Length);

            // 9) 模拟服务端重启（重建全新 Routes 实例共享持久化 store）：
            //    - 同周内恢复 WeeklyClearFloor=100、WeeklyRewards[99]=1、SeasonRewards[99]=1；
            //    - 跨过下周四 06:00 后重置每周进度，但 SeasonRewards[99]=1 永久保留，且战斗层 C40 阵亡自动推 N2201(0xFF) 回等候室结算！
            routes = BuildRoutes();
            var townAccount = account with { Selected = account.Selected! with { Town = 38, Area = 7 } };
            await session.SubmitAsync(new SeedOnlyCommand([townAccount, run]));
            sent.Clear();
            await Send(36, new byte[12], 9);
            var n2201Reloaded = sent.Single(p => p.Class == 0 && p.Opcode == 2201);
            Check.Equal((byte)99, n2201Reloaded.Body[0]);
            Check.Equal((byte)100, n2201Reloaded.Body[1]);
            Check.Equal((byte)1, n2201Reloaded.Body[3 + 99]);
            Check.Equal((byte)1, n2201Reloaded.Body[103 + 99]);

            currentClock = currentClock.AddDays(7);
            var nextWeekDef = def with { ChallengeStage = 1 };
            var nextWeekRun = run with { Definition = nextWeekDef };
            await session.SubmitAsync(new SeedOnlyCommand([townAccount, nextWeekRun]));
            sent.Clear();
            await Send(37, new byte[8], 10);
            var n2201NextWeek = sent.Single(p => p.Class == 0 && p.Opcode == 2201);
            Check.Equal((byte)1, n2201NextWeek.Body[0]);
            Check.Equal((byte)0, n2201NextWeek.Body[1]);
            Check.Equal((byte)0, n2201NextWeek.Body[3 + 99]);   // 每周奖励已重置
            Check.Equal((byte)1, n2201NextWeek.Body[103 + 99]); // 赛季奖励跨周保留！

            sent.Clear();
            await Send(2014, BuildC2014(Client110ElvenmerePackets.TeleportModeAdvance), 11);
            Check.Equal((byte)1, sent[0].Body[2]);

            sent.Clear();
            await Send(40, new byte[12], 12);
            var n2201DeathEnd = sent.Single(p => p.Class == 0 && p.Opcode == 2201);
            Check.Equal((byte)0xFF, n2201DeathEnd.Body[2]);
        }
        finally
        {
            await session.DisposeAsync();
        }
    }

    private sealed record SeedOnlyCommand(ImmutableArray<IModuleState> States) : SessionCommand, IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => States;
    }

    private sealed class SeedOnlyExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is SeedOnlyCommand seed
                ? ValueTask.FromResult(new CommandEffect("Seed", seed))
                : ValueTask.FromResult(new CommandEffect("Noop", new SeedOnlyCommand([])));
    }

    private sealed class PassThroughHandler : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => ValueTask.FromResult(new RouteResult("PassThrough"));
    }

    private static Task MallAvatar520GatesAndTownSentinelRules()
    {
        // 1. 110CN character slot kit accepts Client110SourceHash
        var slotOffer = new LocalCashOffer(LocalCharacterSlots.Commodity, LocalCharacterSlots.TemplateId, 1, LocalCharacterSlots.Cera)
        {
            CharacterSlot = new(LocalCharacterSlots.Client110SourceHash)
        };
        LocalCharacterSlots.RequireOffer(slotOffer);

        // 2. Avatar capacity reaches 65 stages / 520 extra slots across Game & Protocol
        Check.Equal((ushort)520, LocalCashAvatarCapacityRules.MaximumExpansion);
        Check.Equal((ushort)368, LocalCashAvatarCapacityRules.Target(106473, 490712533));
        Check.Equal((ushort)520, LocalCashAvatarCapacityRules.Target(106522, 490713186));
        Check.Equal((ushort)639, LocalSpecialAssetsRules.Bag(LocalSpecialItemKind.Avatar, 520).Last);
        Check.Equal(5, Client110MallGiftPackets.AvatarBag188([], 520).Length);

        // 3. NightmareCloister gate split from UnknownForest 358, and StormLane supports Gate 350
        Check.True(LocalDungeonCatalog.NightmareCloisterGate != LocalDungeonCatalog.UnknownForestGate);
        Check.True(LocalStormLaneRules.SupportedGate(182));
        Check.True(LocalStormLaneRules.SupportedGate(350));

        // 4. Town change accepts unset PreviousTown=uint.MaxValue sentinel
        Check.True(LocalTownRules.ValidChangeFields(new LocalTownChangeCommand(166, 1, 100, 100, 5, uint.MaxValue, byte.MaxValue)));

        return Task.CompletedTask;
    }

    private static Task RealClient110PvfVerification()
    {
        if (!File.Exists(Client110PvfPath) || !File.Exists(Client110ProfilePath))
            return Task.CompletedTask;

        using var provider = new PvfResourceProvider(
            Client110PvfPath,
            clientProfilePath: Client110ProfilePath,
            budgetPolicy: ResourceBudgetPolicy.Client110);

        // 1. P0-1: ContainerCouponCatalog must prepare non-empty set despite missing 10007903
        var coupons = new LocalPvfContainerCouponCatalog(provider);
        coupons.Prepare();
        Check.True(coupons.Templates.Any());
        Check.True(coupons.Source(10008055) is not null);

        // 2. P0-2: All 6 White Sea ordinary dungeons (100003306..100003311) must resolve Warps > 0 from top-level blocks
        var dgnIndex = provider.ReadIndex("dungeon", 1024 * 1024).Entries;
        for (uint id = 100003306u; id <= 100003311u; id++)
        {
            Check.True(dgnIndex.TryGetValue(id, out string? relPath));
            string fullText = provider.ReadText(relPath!, 1024 * 1024);
            var warps = LocalDungeonCatalog.ParseMazeWarpsOrGlobal("", fullText, 16, 16);
            Check.True(warps.Length > 0);
        }

        // 3. P1-7: Communicator 10312154 must prepare cleanly in 110CN mode
        var templates = new LocalPvfItemTemplates(provider);
        templates.Prepare([10312154u]);
        var commTemplate = templates.Get(10312154u);
        Check.True(commTemplate is not null);

        // 4. Mall systemic audit on real 110CN Script.pvf:
        //    - 103660 character slot expansion kit prepared
        //    - 105591 [avatar dye] prepared (flag1=0)
        //    - 106522 stage 65 avatar expansion (520) prepared with TargetAvatarExpansion=520
        //    - 106483 gold-only cash item prepared with Gold > 0, Cera == 0
        //    - 106378 cargo-2 upgrade tool MUST NOT degrade into an ordinary bag item
        var commerce = new LocalCommerceCatalog(provider);
        commerce.Prepare();
        var hero = CreateAccount().Selected!;
        var slotCash = commerce.ResolveCash(hero, 103660u);
        Check.True(slotCash.CharacterSlot is not null);
        var dyeCash = commerce.ResolveCash(hero, 105591u);
        Check.Equal(490704737u, dyeCash.TemplateId);
        var avatar65 = commerce.ResolveCash(hero, 106522u);
        Check.Equal((ushort)520, avatar65.TargetAvatarExpansion);
        var goldCash = commerce.ResolveCash(hero, 106483u);
        Check.Equal(0u, goldCash.Cera);
        Check.Equal(2750000u, goldCash.Gold);
        var cargo2Cash = commerce.ResolveCash(hero, 106378u);
        Check.Equal(10333160u, cargo2Cash.TemplateId);
        Check.Equal((ushort)40, cargo2Cash.TargetExtendedPersonalCargoCapacity);

        // 5. Real 110CN town routes: content guide 140/2, Dungeon&Life 136/0, and event NPC 500000036 (Town 127/0)
        var townRoutes = new TownRouteCatalog(provider) { RelaxedClient110QuestGates = true };
        var seriaOrigin = new LocalTownPoint(38, 1, 560, 260, 5);
        var meister = new LocalTownPoint(140, 2, 659, 285, 5);
        Check.True(!townRoutes.AllowsSeriaWarp(hero, seriaOrigin, meister, 5), "Meister guide requires quest 13734 even with relaxed area gates");
        var unlocked = hero with
        {
            Gameplay = hero.Gameplay with
            {
                Quests = hero.Gameplay.Quests with { Cleared = hero.Gameplay.Quests.Cleared.SetItem(13734, 1) }
            }
        };
        Check.True(townRoutes.AllowsSeriaWarp(unlocked, seriaOrigin, meister, 5), "Content guide warp to Meister (140,2) after quest 13734");
        Check.True(townRoutes.AllowsSeriaWarp(hero, seriaOrigin, new(136, 0, 500, 250, 5), 5), "Dungeon & Life farm warp (136,0)");
        var visitor = hero with { Town = seriaOrigin.Town, Area = seriaOrigin.Area, X = seriaOrigin.X, Y = seriaOrigin.Y, Direction = seriaOrigin.Direction };
        var arrival = new LocalTownPoint(127, 0, 467, 257, 5);
        Check.True(townRoutes.AllowsNpcWarp(visitor, seriaOrigin, arrival, 500000036u), "Dumpling House NPC warp to the native arrival point");
        Check.True(!townRoutes.AllowsNpcWarp(hero, seriaOrigin, arrival, 500000036u), "Dumpling House must reject a mismatched source");
        Check.True(!townRoutes.AllowsNpcWarp(visitor, seriaOrigin, new(127, 0, 500, 250, 5), 500000036u), "Dumpling House must reject arbitrary arrival coordinates");

        // 6. Real 110CN Elvenmere (Gate 163 -> 100003126) & shared native gate 336 -> Meister 400001561
        var dungeons = new LocalDungeonCatalog(provider);
        Check.True(dungeons.AvailableForCharacter(163, hero).Contains(100003126u), "Gate 163 must expose Elvenmere 100003126");
        var elvenDef = dungeons.GetForCharacter(163, 100003126u, hero, 0, [], 2);
        Check.True(elvenDef is { Difficulty: 2, EntryFatigueCost: 0, RoomFatigueCost: 0, MaximumPartyMembers: 1 });
        // 艾尔文泪湖仅 100007201_Start.map 含 [phase shift map]，进图 N29 必须始终保留 100007201，由客户端本地切 phase 到选区等候室与全部战斗层
        foreach (ushort stage in new ushort[] { 1, 36, 61, 86 })
        {
            var stageDef = dungeons.GetForCharacter(163, 100003126u, hero, 0, [], 2, 0u, stage);
            Check.True(stageDef is not null, $"Elvenmere stage {stage} must resolve");
            Check.Equal(stage, stageDef!.ChallengeStage);
            Check.Equal(100007201u, stageDef.Start.MapId);
        }
        Check.True(dungeons.GetForCharacter(163, 100003126u, hero, 0, [], 2, 0u, 101) is null);
        // 校验 elvenmere.cos 定义的全部每周奖励(2种)与赛季奖励(20档)在真实 110CN Script.pvf 中 100% 合法可发放
        var elvenmereRewardIds = new HashSet<uint>
        {
            Client110ElvenmereModule.LeafRewardItemId,
            Client110ElvenmereModule.SeedRewardItemId
        };
        for (byte floor = 5; floor <= 100; floor += 5)
        {
            var (seasonItemId, seasonCount) = Client110ElvenmereModule.SeasonRewardForFloor(floor);
            Check.True(seasonItemId != 0 && seasonCount > 0, $"Season reward empty at floor {floor}");
            elvenmereRewardIds.Add(seasonItemId);
        }
        templates.Prepare(elvenmereRewardIds);
        foreach (uint rewardId in elvenmereRewardIds)
        {
            var tpl = templates.Get(rewardId);
            Check.True(tpl is not null && LocalItemRules.ValidTemplate(tpl), $"Elvenmere reward item {rewardId} invalid in real 110CN Script.pvf");
        }
        Check.True(dungeons.AvailableForCharacter(336, hero).Contains(400001561u), "Native Gate 336 must also expose Meister 400001561");

        return Task.CompletedTask;
    }
}
