using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

/// <summary>
/// 110CN 军团/特殊频道（ch80/81/82/83/84/88/91 等）全场景装备修理与日常整备放行回归测试：
/// 1. 等候区/大厅内部一键修理命令、C23 普通修理（含 Epic110Options 词条与 110CN 贴膜装备）及单人/大厅契约自动修理；
/// 2. 等候区个人金库/账号金库存取、整理、金币转存与拍卖行报价/上架/撤单/购买闭环；
/// 3. 等候区品级调整箱、扩容券、神圣祝福药水、武器租赁、宠物时钟与喂食、装扮徽章镶嵌与染色闭环；
/// 4. 100 级特殊频道（RelaxedClient110Admission=false）既有隔离边界零回归。
/// </summary>
internal static class Client110SpecialChannelOperationsTests
{
    private static readonly string Hash = EquipmentRepairTests.Hash;

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Legion lobby & solo dungeon full repair matrix (C23/internal one-click/AutoRepair/Epic110+Fusion/HpMp/SevenBuff)",
            LegionLobbyAndDungeonFullRepairMatrix);
        yield return ("110CN Legion waiting area personal/account cargo move, sort, gold transfer and auction full flow",
            LegionLobbyCargoSortAndAuctionMatrix);
        yield return ("110CN Legion waiting area quality box, coupon, blessing, weapon rental, pet care, emblem and dye",
            LegionLobbyDailyPrepPetEmblemAvatarAndCouponMatrix);
        yield return ("100-cap non-110 special channel isolation boundaries remain intact with zero regression",
            Cap100SpecialChannelIsolationPreserved);
        yield return ("110CN excludes MistGear voucher fake-equips from drops and blocks compass/odd ordinary-bag fallback",
            MistGearVoucherAndWeiyangCompassGuardMatrix);
        yield return ("110CN Boss drops Dark Eye Battery (10333178/10333179) at 10x native quantities across advanced/storm/normal dungeons",
            DarkEyeBatteryTenXDropMatrix);
    }

    private sealed record SeedCommand(params IModuleState[] States) : SessionCommand;

    private sealed record SeedOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Seeded";
    }

    private sealed class FallbackSeedExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is SeedCommand seed
                ? ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(seed.States.ToImmutableArray())))
                : throw new NotSupportedException(command.GetType().Name);
    }

    private sealed class MemoryWrite(LocalAccountSnapshot proposedAccount, LocalAssetsSnapshot proposedAssets, Action onCommit) : IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount { get; } = proposedAccount;
        public LocalAssetsSnapshot ProposedAssets { get; } = proposedAssets;
        public void Commit() => onCommit();
        public void Dispose() { }
    }

    private sealed class MemoryAssetsStore(LocalAccountSnapshot initialAccount, LocalAssetsSnapshot initialAssets) : ILocalAssetsStore
    {
        public LocalAccountSnapshot Account { get; set; } = initialAccount;
        public LocalAssetsSnapshot Assets { get; set; } = initialAssets;

        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
            => Task.FromResult(Assets);

        private ValueTask<IPreparedLocalAssetsWrite> Stage(
            LocalAccountSnapshot expected,
            LocalAssetsSnapshot before,
            LocalCharacter nextCharacter,
            LocalAssetsSnapshot next,
            LocalChannelTownScene? townScene = null,
            bool sharedChanged = false)
        {
            townScene?.RequireTown(expected);
            long rev = checked(before.Revision + 1);
            long accRev = sharedChanged ? checked(before.AccountRevision + 1) : before.AccountRevision;
            var allocated = LocalItemRules.WithItems(next, LocalItemRules.All(next)
                .Select(x => x.InstanceId == Guid.Empty ? x with { InstanceId = Guid.NewGuid() } : x));
            var materialized = LocalReceiptChanges.MapNewReceipts(before, allocated, r => r with { Revision = rev }) with
            {
                Revision = rev,
                AccountRevision = accRev,
                LastMove = next.LastMove
            };
            var charNext = nextCharacter with { Revision = rev, Weapon = materialized.Equipped, Worn = materialized.Worn };
            var proposed = LocalAssetsRules.ProposedGameplayAccount(expected, before, charNext, materialized);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new MemoryWrite(proposed, materialized, () =>
            {
                Account = proposed;
                Assets = materialized;
            }));
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => Stage(expected, before, expected.Selected!, next, sharedChanged: !LocalItemRules.SameSharedAssets(before, next));

        public ValueTask<IPreparedLocalAssetsWrite> PrepareInventoryChangeAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter character, LocalAssetsSnapshot next, LocalInventoryAction action, LocalChannelTownScene? scene, CancellationToken token)
            => Stage(expected, before, character, next, scene, sharedChanged: !LocalItemRules.SameSharedAssets(before, next));

        public ValueTask<IPreparedLocalAssetsWrite> PrepareTownSceneGameplayChangeAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter character, LocalAssetsSnapshot next, LocalChannelTownScene scene, CancellationToken token)
            => Stage(expected, before, character, next, scene);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentRepairAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, ILocalCommerceCatalog catalog, CancellationToken token, LocalChannelTownScene? townScene)
        {
            _ = LocalEquipmentRepairRules.ValidateTransition(expected, before, expected.Selected!, next, catalog);
            return Stage(expected, before, expected.Selected!, next, townScene);
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAutomaticRepairAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAutomaticRepairPlan plan, CancellationToken token)
        {
            LocalAutomaticRepairRules.ValidatePlan(expected, before, plan);
            return Stage(expected, before, plan.Character, plan.Assets, plan.TownScene);
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAccountCargoGoldAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, LocalAccountCargoGoldCommand command, ILocalCommerceCatalog catalog, CancellationToken token, LocalChannelTownScene? townScene)
        {
            LocalAccountCargoGoldRules.Validate(expected, before, next, command, catalog);
            return Stage(expected, before, expected.Selected!, next, townScene, sharedChanged: true);
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareContainerCouponAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalContainerCouponPlan plan, CancellationToken token)
        {
            LocalContainerCouponRules.ValidatePlan(expected, before, plan);
            return Stage(expected, before, plan.Character, plan.Assets, plan.TownScene);
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareWeaponRentalAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalWeaponRentalPlan plan, ILocalWeaponRentalCatalog catalog, CancellationToken token)
        {
            LocalWeaponRentalRules.ValidatePlan(expected, before, plan, catalog);
            return Stage(expected, before, expected.Selected!, plan.Assets, plan.TownScene, sharedChanged: true);
        }

        public ValueTask<IPreparedLocalAssetsWrite> PreparePetCareAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalPetCarePlan plan, CancellationToken token)
        {
            LocalPetCareRules.ValidatePlan(expected, before, plan);
            return Stage(expected, before, plan.Character, plan.Assets, plan.TownScene);
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarEmblemAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalEmblemPlan plan, CancellationToken token)
        {
            LocalEmblemRules.ValidatePlan(expected, before, plan);
            return Stage(expected, before, plan.Character, plan.Assets, plan.TownScene);
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarDyeAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAvatarDyePlan plan, CancellationToken token)
        {
            LocalAvatarDyeRules.ValidatePlan(expected, before, plan);
            return Stage(expected, before, plan.Character, plan.Assets, plan.TownScene);
        }
    }

    private static LocalAssetMove SimpleMove(ushort seq, byte srcList, ushort srcSlot, uint srcTpl, uint count, byte dstList, ushort dstSlot)
        => new(seq, srcList, srcSlot, srcTpl, count, dstList, dstSlot, 0, 0, uint.MaxValue, 0, 0);

    private static async Task<(GameSession Session, LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalChannelState Channel, LocalChannelTownScene Scene)>
        CreateLegionSessionAsync(ICommandExecutor executor, ushort channelId = 81, ushort town = 146, ushort area = 2, bool relaxed110 = true, long gold = 500_000)
    {
        var session = new GameSession(32, executor);
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000,
            ["mp_max"] = 8000
        }.ToImmutableDictionary());
        var now = DateTimeOffset.UtcNow;
        var character = new LocalCharacter(1, 0, "LegionHero", 0, 110, 0, 5, stats, 38, 0, 450, 234, 0, 0, Hash)
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = LocalProgressionState.Empty with { Hp = 9000, Mp = 7000, GrowType = 1 }
            }
        };
        var premium = LocalAccountPremium.Empty with
        {
            Services = LocalServiceDeadlines.Empty
                .With(4, now.AddDays(7).ToUnixTimeSeconds())
                .With(6, now.AddDays(7).ToUnixTimeSeconds())
                .With(LocalSevenBuffService.Slot, now.AddDays(7).ToUnixTimeSeconds())
        };
        var account = new LocalAccountSnapshot("local", session.Id, 1, LocalEntryPhase.Selected, [character], character)
        {
            Premium = premium,
            AccountCargoGold = 100_000
        };
        var assets = new LocalAssetsSnapshot(session.Id, 1, character.Id, character.Revision, [])
        {
            Gold = gold,
            AccountCargoGold = 100_000,
            PersonalCargoCapacity = 24,
            AccountCargoCapacity = 24,
            BagExpansion = 0,
            Premium = premium
        };
        var channel = new LocalChannelState(LocalChannelKind.SpecialLobby, true, new LocalTownPoint(town, area, 562, 234, 0))
        {
            SpecialChannelId = channelId,
            PendingPlacement = false,
            RelaxedClient110Admission = relaxed110
        };
        await session.SubmitAsync(new SeedCommand(account, assets, channel));
        var scene = LocalChannelTownScene.CaptureTown(session.Snapshot, session.Id, account)!;
        return (session, account, assets, channel, scene);
    }

    private static async Task LegionLobbyAndDungeonFullRepairMatrix()
    {
        // 构造带 110CN 仙界词条 + 伊斯大陆贴膜 (Group=5) 的穿戴防具（耐久 0/50）与普通背包装备（耐久 10/45）
        byte[] fusedRaw = new byte[119];
        fusedRaw[0x72] = 1; // 贴膜槽位非零属性
        var epicCoat = new LocalItemAsset(
            Guid.NewGuid(),
            EquipmentRepairTests.Template(30),
            1, 3, 14,
            new LocalItemAttributes(123456, 0)
            {
                Epic110Options = new LocalEpic110OptionState(OptionExp: 65000, Option0: 101, Option1: 102, Option2: 103, Option3: 104),
                Amalgamation = new LocalAmalgamationState(10339001) { Group = 5 }
            },
            fusedRaw.ToImmutableArray(),
            []);
        var bagWeapon = new LocalItemAsset(
            Guid.NewGuid(),
            EquipmentRepairTests.Template(20),
            1, 0, 9,
            new LocalItemAttributes(654321, 10),
            new byte[119].ToImmutableArray(),
            []);

        var catalog = new EquipmentRepairTests.Catalog(town: 39); // 仅旧城镇 39 有旧铁匠，Town=146 无旧铁匠
        var templates = new EquipmentSelectionTests.Templates();
        var seedFallback = new FallbackSeedExecutor();

        // 1) 等候区内部一键全修命令 (OneClick = true)，并非C217诊断线包。
        var (_, baseAcc, baseAssets, channel, scene) = await CreateLegionSessionAsync(seedFallback, channelId: 81, town: 146, area: 2);
        Check.True(scene.IsClient110Scene);
        Check.True(LocalChannelTownScene.ReadyTownOrClient110Lobby(baseAcc, scene));

        var seededAssets = LocalItemRules.WithItems(baseAssets, [epicCoat, bagWeapon]);
        var synced = EquipmentSelectionTests.Match(baseAcc, seededAssets);
        var storeRef = new MemoryAssetsStore(synced.Account, synced.Assets);

        var autoExec = new LocalAutomaticRepairExecutor(storeRef, catalog, seedFallback);
        var commerceExec = new LocalCommerceExecutor(storeRef, catalog, templates, autoExec);
        var liveSession = new GameSession(32, commerceExec);
        var reownedAcc = synced.Account with { OwnerGuid = liveSession.Id };
        var reownedAssets = synced.Assets with { Owner = liveSession.Id };
        storeRef.Account = reownedAcc;
        storeRef.Assets = reownedAssets;
        await liveSession.SubmitAsync(new SeedCommand(reownedAcc, reownedAssets, channel));

        var oneClickRes = await liveSession.SubmitAsync(new LocalEquipmentRepairCommand(1, 0, ushort.MaxValue, ushort.MaxValue, 0, 0) { OneClick = true });
        var oneClickOut = (LocalCommerceOutcome)oneClickRes.Outcome!;
        Check.Equal(LocalCommerceStatus.EquipmentRepaired, oneClickOut.Result);
        Check.True(LocalItemRules.All(oneClickOut.Assets!).All(x => x.Attributes.Durability == x.Template.MaximumDurability));
        var repairedCoat = LocalItemRules.All(oneClickOut.Assets!).Single(x => x.InstanceId == epicCoat.InstanceId);
        Check.Equal(epicCoat.Attributes.Epic110Options, repairedCoat.Attributes.Epic110Options);
        Check.Equal(epicCoat.Attributes.Amalgamation, repairedCoat.Attributes.Amalgamation);

        // 2) 等候区 C23 普通单件修理 (Quick = 0)
        var damagedAgain = LocalItemRules.WithItems(storeRef.Assets,
            LocalItemRules.All(storeRef.Assets).Select(x => x.InstanceId == epicCoat.InstanceId ? x with { Attributes = x.Attributes with { Durability = 10 } } : x));
        var matched2 = EquipmentSelectionTests.Match(storeRef.Account, damagedAgain);
        storeRef.Account = matched2.Account;
        storeRef.Assets = matched2.Assets;
        await liveSession.SubmitAsync(new SeedCommand(matched2.Account, matched2.Assets, channel));

        var ordinaryRes = await liveSession.SubmitAsync(new LocalEquipmentRepairCommand(2, 3, 14, ushort.MaxValue, 0, 0));
        var ordinaryOut = (LocalCommerceOutcome)ordinaryRes.Outcome!;
        Check.Equal(LocalCommerceStatus.EquipmentRepaired, ordinaryOut.Result);
        Check.Equal((ushort)50, LocalItemRules.All(ordinaryOut.Assets!).Single(x => x.InstanceId == epicCoat.InstanceId).Attributes.Durability);

        // 3) 等候区 C23 魔王契约自动修理
        var zeroDur = LocalItemRules.WithItems(storeRef.Assets,
            LocalItemRules.All(storeRef.Assets).Select(x => x.InstanceId == epicCoat.InstanceId ? x with { Attributes = x.Attributes with { Durability = 0 } } : x));
        var matched3 = EquipmentSelectionTests.Match(storeRef.Account, zeroDur);
        storeRef.Account = matched3.Account;
        storeRef.Assets = matched3.Assets;
        await liveSession.SubmitAsync(new SeedCommand(matched3.Account, matched3.Assets, channel));

        var autoLobbyRes = await liveSession.SubmitAsync(new LocalAutomaticRepairCommand(3));
        var autoLobbyOut = (LocalAutomaticRepairOutcome)autoLobbyRes.Outcome!;
        Check.Equal(LocalAutomaticRepairStatus.Repaired, autoLobbyOut.Result);
        Check.Equal((byte)1, autoLobbyOut.Account.Selected!.Gameplay.CharacterServices.Slot6);

        // 4) 单人军团副本内 (Client110SpecialLobbyEntry = true, SharedPartyGeneration = Empty) 自动修理 + 免费回血 + 七重 Buff
        var zeroInDungeon = LocalItemRules.WithItems(storeRef.Assets,
            LocalItemRules.All(storeRef.Assets).Select(x => x.InstanceId == epicCoat.InstanceId ? x with { Attributes = x.Attributes with { Durability = 0 } } : x));
        var matched4 = EquipmentSelectionTests.Match(storeRef.Account, zeroInDungeon);
        var room = new LocalDungeonRoom(0, 0, 100006473u, [new(109014133u, 110, 3, true)]);
        var def = new LocalDungeonDefinition(100002985u, 110, 0, 0, 0, room) { Rooms = [room], ResourceHash = Hash };
        var soloLegionRun = LocalDungeonState.Empty with
        {
            Owner = matched4.Account.OwnerGuid,
            Epoch = matched4.Account.Epoch,
            CharacterId = matched4.Account.Selected!.Id,
            Phase = LocalDungeonPhase.Ready,
            RunId = Guid.NewGuid(),
            Definition = def,
            Room = room,
            InitializedRooms = [(0, 0)],
            Client110SpecialLobbyEntry = true
        };
        storeRef.Account = matched4.Account;
        storeRef.Assets = matched4.Assets;
        await liveSession.SubmitAsync(new SeedCommand(matched4.Account, matched4.Assets, channel, soloLegionRun));

        var autoDungeonRes = await liveSession.SubmitAsync(new LocalAutomaticRepairCommand(4));
        var autoDungeonOut = (LocalAutomaticRepairOutcome)autoDungeonRes.Outcome!;
        Check.Equal(LocalAutomaticRepairStatus.Repaired, autoDungeonOut.Result);
        Check.Equal((byte)2, autoDungeonOut.Account.Selected!.Gameplay.CharacterServices.Slot6);

        var now = DateTimeOffset.UtcNow;
        var hpPlan = LocalHpMpRecoveryRules.Plan(storeRef.Account, storeRef.Assets, soloLegionRun, now);
        Check.Equal(10000u, hpPlan.Character.Gameplay.Progression.Hp);
        var buffPlan = LocalSevenBuffRules.Plan(storeRef.Account, storeRef.Assets, soloLegionRun, now);
        Check.Equal((byte)1, buffPlan.Character.Gameplay.CharacterServices.Slot3);
    }

    private sealed class CargoCommerceCatalog : ILocalCommerceCatalog
    {
        public LocalAccountCargoDefinition? AccountCargo { get; } = new(60, [new(0, 24, 200_000_000, 0, 0, 0, -1)]);
        public LocalEquipmentRepairDefinition? FindRepair(uint id) => null;
        public LocalNpcOffer ResolveNpc(LocalCharacter c, uint n, uint s, uint t) => throw new InvalidDataException();
        public LocalCashOffer ResolveCash(LocalCharacter c, uint id) => throw new InvalidDataException();
        public uint SalePrice(uint t) => 100;
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint t, Random? r = null) => throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c, uint n) => throw new InvalidDataException();
    }

    private sealed class TestAuctionPolicy : ILocalAuctionPolicy
    {
        public long GoldCarryLimit(byte level) => 1_200_000_000;
        public long ItemWeight(uint templateId) => 10;
        public long GoldAmount(uint templateId) => 0;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint templateId)
            => new(templateId, Hash, LocalMailAttachmentRule.Free, false);
    }

    private static async Task LegionLobbyCargoSortAndAuctionMatrix()
    {
        var seedFallback = new FallbackSeedExecutor();
        var (_, baseAcc, baseAssets, channel, _) = await CreateLegionSessionAsync(seedFallback, channelId: 81, town: 146, area: 2);

        var matTemplate = new LocalItemTemplate(910001, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, Hash);
        var mat1 = new LocalItemAsset(Guid.NewGuid(), matTemplate, 10, 0, 121, new(0, 0), new byte[119].ToImmutableArray(), []);
        var mat2 = new LocalItemAsset(Guid.NewGuid(), new LocalItemTemplate(910002, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, Hash), 5, 0, 122, new(0, 0), new byte[119].ToImmutableArray(), []);
        var seeded = LocalItemRules.WithItems(baseAssets, [mat1, mat2]);

        var store = new MemoryAssetsStore(baseAcc, seeded);
        var commerceExec = new LocalCommerceExecutor(store, new CargoCommerceCatalog(), new EquipmentSelectionTests.Templates(), seedFallback);
        var assetsExec = new LocalAssetsExecutor(store, commerceExec);
        var session = new GameSession(32, assetsExec);

        var acc = baseAcc with { OwnerGuid = session.Id };
        var assets = seeded with { Owner = session.Id };
        store.Account = acc;
        store.Assets = assets;
        await session.SubmitAsync(new SeedCommand(acc, assets, channel));

        // 1) 等候区 Area=2 存入个人金库 (List=2, Slot=5) 与账号金库 (List=12, Slot=3)
        var movePersonal = await session.SubmitAsync(new LocalAssetsMoveCommand(SimpleMove(1, 0, 121, 910001, 10, 2, 5)));
        Check.Equal(LocalAssetsStatus.Moved, ((LocalAssetsOutcome)movePersonal.Outcome!).Result);

        var moveAccountCargo = await session.SubmitAsync(new LocalAssetsMoveCommand(SimpleMove(2, 0, 122, 910002, 5, 12, 3)));
        Check.Equal(LocalAssetsStatus.Moved, ((LocalAssetsOutcome)moveAccountCargo.Outcome!).Result);

        // 2) 等候区整理个人金库 (List=2) 与账号金库 (List=12) — 物品自动紧凑到槽位 0
        var sortPersonal = await session.SubmitAsync(new LocalInventorySortCommand(20, 0) { List = 2 });
        var sortPersonalOut = (LocalAssetsOutcome)sortPersonal.Outcome!;
        Check.Equal(LocalAssetsStatus.Sorted, sortPersonalOut.Result);
        Check.Equal((ushort)0, LocalItemRules.All(sortPersonalOut.Assets!).Single(x => x.Location == 2).Slot);

        var sortAccount = await session.SubmitAsync(new LocalInventorySortCommand(20, 0) { List = 12 });
        var sortAccountOut = (LocalAssetsOutcome)sortAccount.Outcome!;
        Check.Equal(LocalAssetsStatus.Sorted, sortAccountOut.Result);
        Check.Equal((ushort)0, LocalItemRules.All(sortAccountOut.Assets!).Single(x => x.Location == 12).Slot);

        // 3) 等候区账号金库金币转存
        var goldTransfer = await session.SubmitAsync(new LocalAccountCargoGoldCommand(3, Deposit: true, Amount: 50_000));
        var goldOut = (LocalCommerceOutcome)goldTransfer.Outcome!;
        Check.Equal(LocalCommerceStatus.AccountCargoGoldTransferred, goldOut.Result);
        Check.Equal(150_000L, goldOut.Assets!.AccountCargoGold);

        // 4) 等候区拍卖行上架 -> 报价签发 -> 另一位处于 ch82 巴卡尔等候区 (Town=152, Area=2) 的玩家购买 -> 校验双向证明
        var backToBag = await session.SubmitAsync(new LocalAssetsMoveCommand(SimpleMove(4, 2, 0, 910001, 10, 0, 121)));
        Check.Equal(LocalAssetsStatus.Moved, ((LocalAssetsOutcome)backToBag.Outcome!).Result);

        long now = 1_750_000_000L;
        var policy = new TestAuctionPolicy();
        var sellerScene = LocalChannelTownScene.CaptureTown(session.Snapshot, session.Id, store.Account)!;
        var listPlan = LocalAuctionRules.List(store.Account, store.Assets, new(0, 0, 121, 910001, 10, 2000), policy, now, sellerScene);
        LocalAuctionRules.ValidatePlan(store.Account, store.Assets, listPlan, policy, now + 1);

        var listedListing = listPlan.Character.Gameplay.Auction.Listings.Single();
        var sellerParticipant = new LocalSocialParticipant(
            store.Account with { Selected = listPlan.Character, Characters = [listPlan.Character] },
            listPlan.Assets);

        // 构造处于 ch82 巴卡尔攻坚战等候区 (Town=152, Area=2, Phase=Selected) 的买家
        var (buyerSession, buyerAcc0, buyerAssets0, buyerCh82, _) = await CreateLegionSessionAsync(seedFallback, channelId: 82, town: 152, area: 2, gold: 800_000);
        var buyerChar = buyerAcc0.Selected! with { Id = 2, Name = "BakalBuyer" };
        var buyerAcc = buyerAcc0 with { Account = "cloud:2", Characters = [buyerChar], Selected = buyerChar };
        var buyerAssets = buyerAssets0 with { CharacterId = 2 };
        await buyerSession.SubmitAsync(new SeedCommand(buyerAcc, buyerAssets, buyerCh82));
        var buyerScene = LocalChannelTownScene.CaptureTown(buyerSession.Snapshot, buyerAcc.OwnerGuid, buyerAcc)!;

        var quotes = LocalAuctionQuoteRules.Issue(buyerAcc, [listedListing], searchSequence: 10, townScene: buyerScene);
        var decision = LocalAuctionQuoteRules.Resolve(quotes, buyerAcc, listedListing, 5, 10_000, 910001, 0, now + 2, requestSequence: 11, isNew: true, townScene: buyerScene);
        Check.Equal(5u, decision.Quantity);

        var purchasePlan = LocalAuctionRules.Purchase(new(buyerAcc, buyerAssets), sellerParticipant, 1, listedListing.Id, 5, 10_000, 910001, 0, policy, now + 2, buyerScene);
        purchasePlan.Proof.Validate(purchasePlan, policy);
        Check.Equal(790_000L, purchasePlan.SenderNext.Assets!.Gold);

        var closePlan = LocalAuctionRules.Close(sellerParticipant.Account, sellerParticipant.Assets!, listedListing.Id, false, policy, now + 3, sellerScene);
        LocalAuctionRules.ValidatePlan(sellerParticipant.Account, sellerParticipant.Assets!, closePlan, policy, now + 4);
    }

    private sealed class TestQualityCatalog(LocalItemTemplate box, LocalItemTemplate target) : ILocalQualityBoxCatalog
    {
        public LocalItemTemplate? Source(uint id) => id == box.TemplateId ? box : null;
        public LocalItemTemplate? Target(uint id) => id == target.TemplateId ? target : null;
    }

    private sealed class TestCouponCatalog(LocalItemTemplate coupon) : ILocalContainerCouponCatalog
    {
        public LocalContainerCouponSource? Source(uint id)
            => id == coupon.TemplateId ? new(coupon, Cargo: false, Village: true, Seria: true, ForbidScene8: true) : null;
    }

    private sealed class TestRentalCatalog(LocalItemTemplate weapon) : ILocalWeaponRentalCatalog
    {
        public uint MaximumPoints => 400;
        public uint GoldPerPoint => 1000;
        public LocalWeaponRentalOffer Resolve(byte job, byte level, uint template)
            => new(job, 1, weapon.TemplateId, 10, 1, 110, 7, 3, weapon);
        public LocalItemTemplate? Template(uint id) => id == weapon.TemplateId ? weapon : null;
    }

    private sealed class TestPetCareCatalog(LocalItemTemplate feed) : ILocalPetCareCatalog
    {
        public bool IsClient110 => true;
        public LocalPetCareDefinition? GetPet(uint template)
            => template == 70001 ? new(70001, Hash, 1, Hash, 1, 50, 1, 1, 60, 60, 100, 20, Hash) : null;
        public LocalPetFeedDefinition? GetFeed(uint template)
            => template == feed.TemplateId ? new(feed, 1, 1000, 20, 60, 0) : null;
    }

    private sealed class TestEmblemCatalog : ILocalEmblemCatalog
    {
        public ImmutableArray<ushort> EquipmentSocketTypes(ushort wornSlot) => [1];
        public int EmblemColor(uint templateId) => templateId == 2609001 ? 1 : 0;
    }

    private sealed class TestDyeCatalog(LocalItemTemplate dye) : ILocalAvatarDyeCatalog
    {
        public LocalAvatarDyeDefinition? GetDye(uint template) => template == dye.TemplateId ? new(dye, 1, 5) : null;
        public LocalAvatarDyeTarget? GetTarget(uint template) => template == 60001 ? new(60001, Hash, 1, true) : null;
    }

    private sealed class DummyTownRoutes : ILocalTownRoutes
    {
        public bool IsRoom(ushort town, ushort area) => false;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => false;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => false;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => null;
    }

    private static async Task LegionLobbyDailyPrepPetEmblemAvatarAndCouponMatrix()
    {
        var seedFallback = new FallbackSeedExecutor();
        var (_, baseAcc, baseAssets, channel, _) = await CreateLegionSessionAsync(seedFallback, channelId: 81, town: 146, area: 2);

        long nowSec = 1_750_000_000L;
        long nowMs = nowSec * 1000;

        var boxTpl = new LocalItemTemplate(15, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, Hash);
        var coatTpl = EquipmentRepairTests.Template(30);
        var couponTpl = new LocalItemTemplate(490001, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 10, 0, 1, ushort.MaxValue, Hash);
        var feedTpl = new LocalItemTemplate(2600900, LocalItemKind.Stackable, LocalItemRules.FirstPetConsumableSlot, LocalItemRules.LastPetConsumableSlot, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, Hash) { PetConsumable = true };
        var emblemTpl = new LocalItemTemplate(2609001, LocalItemKind.Stackable, 289, 360, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, Hash);
        var dyeTpl = new LocalItemTemplate(2600800, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, Hash);
        var rentalWeaponTpl = new LocalItemTemplate(950012, LocalItemKind.Weapon, 9, 64, 12, 1, 45, 1, ushort.MaxValue, Hash)
        {
            RentalWeapon = true,
            PvfGiftItem = true,
            RelativeLifetimeSeconds = 86400,
            DailyDeletion = true,
            WeaponQualification = LocalWeaponQualification.None
        };

        var bagItems = new[]
        {
            new LocalItemAsset(Guid.NewGuid(), coatTpl, 1, 0, 9, new(12345, 50), new byte[119].ToImmutableArray(), []),
            new LocalItemAsset(Guid.NewGuid(), boxTpl, 5, 0, 65, new(0, 0), new byte[119].ToImmutableArray(), []),
            new LocalItemAsset(Guid.NewGuid(), couponTpl, 1, 0, 66, new(0, 0), new byte[119].ToImmutableArray(), []),
            new LocalItemAsset(Guid.NewGuid(), emblemTpl, 2, 0, 289, new(0, 0), new byte[119].ToImmutableArray(), []),
            new LocalItemAsset(Guid.NewGuid(), dyeTpl, 1, 0, 67, new(0, 0), new byte[119].ToImmutableArray(), []),
            new LocalItemAsset(Guid.NewGuid(), feedTpl, 5, 7, LocalItemRules.FirstPetConsumableSlot, new(0, 0), new byte[119].ToImmutableArray(), [])
        };

        // 准备穿戴宠物 (Location=3, Slot=26) 与背包装扮 (Location=1, Slot=0，带 1 个红色徽章孔 type=1)
        var petTpl = SpecialAssetsTests.Template(LocalSpecialItemKind.Pet, id: 70001);
        var petItem = new LocalSpecialAsset(
            Guid.NewGuid(), petTpl, 3, 26, new(0, 0), new byte[153].ToImmutableArray(),
            Pet: new LocalPetDetail(Guid.NewGuid(), 1, "MiniDragon", 10, 0, 50, 0, 0, 0, 0, 0)
            {
                SatietyClock = new LocalPetSatietyClock(baseAcc.OwnerGuid, 1, nowMs - 5000, 50, LocalPetClockMode.Recovering, 60, 60, 100, Hash)
            });

        var avatarTpl = SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar, id: 60001) with
        {
            InitialAvatarSocketCount = 1,
            InitialAvatarSocketLayout = new(1)
        };
        var avatarItem = new LocalSpecialAsset(
            Guid.NewGuid(), avatarTpl, 1, 0, new(1234567u, 37), new byte[153].ToImmutableArray(),
            Avatar: new LocalAvatarDetail(Guid.NewGuid(), LocalSpecialAssetsRules.InitialAvatarSockets(avatarTpl), ImmutableArray<byte>.Empty, 0));

        var store = new MemoryAssetsStore(baseAcc, baseAssets);
        var towns = new DummyTownRoutes();
        var couponExec = new LocalContainerCouponExecutor(store, new TestCouponCatalog(couponTpl), towns, seedFallback, () => nowSec);
        var rentalExec = new LocalWeaponRentalExecutor(store, new TestRentalCatalog(rentalWeaponTpl), couponExec, () => DateTimeOffset.FromUnixTimeSeconds(nowSec));
        var petCareExec = new LocalPetCareExecutor(store, new TestPetCareCatalog(feedTpl), rentalExec, () => nowMs);
        var emblemExec = new LocalEmblemExecutor(store, new TestEmblemCatalog(), petCareExec, () => nowSec);
        var dyeExec = new LocalAvatarDyeExecutor(store, new TestDyeCatalog(dyeTpl), emblemExec, () => nowSec);

        var session = new GameSession(32, dyeExec);
        var petAdjusted = petItem with { Pet = petItem.Pet! with { SatietyClock = petItem.Pet.SatietyClock! with { Owner = session.Id } } };
        var finalChar = baseAcc.Selected! with
        {
            Gameplay = baseAcc.Selected!.Gameplay with { SpecialAssets = new LocalSpecialAssetsState([petAdjusted, avatarItem]) }
        };
        var acc = baseAcc with { OwnerGuid = session.Id, Characters = [finalChar], Selected = finalChar };
        var assets = LocalItemRules.WithItems(baseAssets with { Owner = session.Id }, bagItems);
        store.Account = acc;
        store.Assets = assets;
        await session.SubmitAsync(new SeedCommand(acc, assets, channel));
        var liveScene = LocalChannelTownScene.CaptureTown(session.Snapshot, session.Id, acc)!;

        // 1) 品级调整箱 Plan + ValidatePlan 在特殊频道通过
        var qbPlan = LocalQualityBoxRules.Plan(acc, assets, new(1, 9, 30, 65, 0), new TestQualityCatalog(boxTpl, coatTpl), nowSec, 888888, liveScene);
        LocalQualityBoxRules.ValidatePlan(acc, assets, qbPlan);

        // 2) 神圣祝福药水在特殊频道通过
        var blessed = LocalAlchemistPotionRules.ActivateBlessing(acc, acc.Selected!, null, nowMs, 1200000, liveScene);
        Check.True(blessed.Gameplay.AlchemistBlessing is not null);

        // 3) 背包扩容券在特殊频道通过 (BagExpansion 0 -> 8)
        var couponRes = await session.SubmitAsync(new LocalContainerCouponCommand(2, 66, Cargo: false));
        Check.Equal(LocalContainerCouponStatus.Used, ((LocalContainerCouponOutcome)couponRes.Outcome!).Result);
        Check.Equal((ushort)8, store.Assets.BagExpansion);

        // 4) 武器租赁兑换幸运星在特殊频道通过 (Opcode 994)
        await session.SubmitAsync(new SeedCommand(store.Account, store.Assets, channel));
        var rentalRes = await session.SubmitAsync(new LocalWeaponRentalCommand(994, 1, 20, "legion-rent-1"));
        Check.Equal(LocalWeaponRentalStatus.Accepted, ((LocalWeaponRentalOutcome)rentalRes.Outcome!).Result);
        Check.Equal(20u, store.Assets.RentalPoints);

        // 5) 宠物时钟恢复态与喂食在特殊频道通过 (Satiety 50 -> 70)
        Check.Equal(LocalPetClockMode.Recovering, LocalPetCareRules.Mode(store.Account, null, liveScene));
        await session.SubmitAsync(new SeedCommand(store.Account, store.Assets, channel));
        var feedRes = await session.SubmitAsync(new LocalPotionUseCommand(3, LocalItemRules.FirstPetConsumableSlot, 7, 1, feedTpl.TemplateId));
        Check.Equal(LocalPotionStatus.Used, ((LocalPotionOutcome)feedRes.Outcome!).Result);
        var fedPet = store.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x => x.Location == 3 && x.Slot == 26).Pet!;
        Check.Equal((byte)70, fedPet.Satiety);

        // 6) 装扮镶嵌徽章与装扮染色在特殊频道通过
        await session.SubmitAsync(new SeedCommand(store.Account, store.Assets, channel));
        var emblemRes = await session.SubmitAsync(new LocalEmblemCommand(4, 1, 0, 100, [new LocalEmblemSlot(289, 101, 0)]));
        Check.Equal(LocalEmblemStatus.Used, ((LocalEmblemOutcome)emblemRes.Outcome!).Result);

        await session.SubmitAsync(new SeedCommand(store.Account, store.Assets, channel));
        var dyeRes = await session.SubmitAsync(new LocalAvatarDyeCommand(5, 67, 0));
        Check.Equal(LocalAvatarDyeStatus.Used, ((LocalAvatarDyeOutcome)dyeRes.Outcome!).Result);
    }

    private static async Task Cap100SpecialChannelIsolationPreserved()
    {
        // 构造 100 级模式未央频道大厅 (ChannelId=69, Town=126, Area=1, RelaxedClient110Admission=false)
        var seedFallback = new FallbackSeedExecutor();
        var character = new LocalCharacter(1, 0, "Cap100Weiyang", 0, 100, 0, 1, new(ImmutableDictionary<string, long>.Empty), 38, 0, 450, 234, 0, 0, Hash)
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = LocalProgressionState.Empty with { Hp = 5000 }
            }
        };
        var mat = new LocalItemAsset(Guid.NewGuid(), new LocalItemTemplate(910001, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, Hash), 5, 0, 121, new(0, 0), new byte[119].ToImmutableArray(), []);
        var ch69 = new LocalChannelState(LocalChannelKind.SpecialLobby, true, new LocalTownPoint(126, 1, 562, 234, 0))
        {
            SpecialChannelId = 69,
            PendingPlacement = false,
            RelaxedClient110Admission = false
        };

        var dummyAcc = new LocalAccountSnapshot("local", Guid.NewGuid(), 1, LocalEntryPhase.Selected, [character], character);
        var dummyAssets = LocalItemRules.WithItems(new(dummyAcc.OwnerGuid, 1, 1, 1, []) { Gold = 100_000, PersonalCargoCapacity = 24, AccountCargoCapacity = 24 }, [mat]);
        var store = new MemoryAssetsStore(dummyAcc, dummyAssets);
        var assetsExec = new LocalAssetsExecutor(store, seedFallback);
        var live = new GameSession(16, assetsExec);

        var acc = dummyAcc with { OwnerGuid = live.Id };
        var ast = dummyAssets with { Owner = live.Id };
        store.Account = acc;
        store.Assets = ast;
        await live.SubmitAsync(new SeedCommand(acc, ast, ch69));
        var scene69 = LocalChannelTownScene.CaptureTown(live.Snapshot, live.Id, acc)!;

        // 1) 100 级未央频道不被识别为 110CN 特殊频道
        Check.True(!scene69.IsClient110Scene);
        Check.True(!LocalChannelTownScene.ReadyTownOrClient110Lobby(acc, scene69));

        // 2) 未央 Area=1 访问账号金库 (List=12) 仍被拒绝
        var forbiddenAccCargo = await live.SubmitAsync(new LocalAssetsMoveCommand(SimpleMove(1, 0, 121, 910001, 5, 12, 0)));
        Check.Equal(LocalAssetsStatus.Rejected, ((LocalAssetsOutcome)forbiddenAccCargo.Outcome!).Result);

        // 3) 100 级未央频道上架拍卖行与徽章镶嵌仍严格要求普通城镇 TownReady
        Check.Throws<InvalidDataException>(() =>
            LocalAuctionRules.List(acc, ast, new(0, 0, 121, 910001, 1, 1000), new TestAuctionPolicy(), 1_750_000_000L, scene69));
        Check.Throws<InvalidDataException>(() =>
            LocalEmblemRules.Plan(acc, ast, new(1, 1, 0, 1, [new(289, 1, 0)]), new TestEmblemCatalog(), 1_750_000_000L, scene69));
    }

    private static Task MistGearVoucherAndWeiyangCompassGuardMatrix()
    {
        // 1) 伪百变兑换券装备（100313442）与带静态 [part set index] 16073 的星辰百变镜像模板绝不进入 105 史诗掉落/军团翻牌池
        const string fakeVoucherEquip = """
[name]
`星辰百变手镯兑换券`
[rarity]
4
[minimum level]
105
[part set index]
16073
[equipment type]
`[wrist]` 21
""";
        const string mistGearPartSetMirror = """
[name]
`恩特精灵手镯`
[rarity]
4
[minimum level]
105
[part set index]
16073
[equipment type]
`[wrist]` 21
""";
        const string realCustomEpic = """
[name]
`恩特精灵手镯`
[rarity]
4
[minimum level]
105
[equipment type]
`[wrist]` 21
""";
        Check.True(!LocalClient110EpicDropCatalog.TryClassify105Epic(fakeVoucherEquip, out _));
        Check.True(!LocalClient110EpicDropCatalog.TryClassify105Epic(mistGearPartSetMirror, out _));
        Check.True(LocalClient110EpicDropCatalog.TryClassify105Epic(realCustomEpic, out bool isCustom) && isCustom);

        // 2) 未央司南 [compass] 与辟邪玉/玉荣 [odd] 绝不被 ParseGm 或普通 Parse 降级落入普通背包/装备栏
        const string compassScript = """
[name]
`1阶幻境前殿`
[grade]
1
[rarity]
2
[usable job]
`[all]`
[/usable job]
[attach type]
`[account]`
[minimum level]
1
[stackable type]
`[compass]` 0
[stack limit]
1
""";
        const string oddScript = """
[name]
`稀有玉荣`
[grade]
1
[rarity]
1
[usable job]
`[all]`
[/usable job]
[minimum level]
1
[equipment type]
`[odd]` 16
""";
        Check.True(LocalPvfItemTemplates.ParseGm(490015177, false, compassScript, Hash) is null);
        Check.True(LocalPvfItemTemplates.ParseGm(400410000, true, oddScript, Hash) is null);
        Check.Throws<InvalidDataException>(() => LocalPvfItemTemplates.Parse(490015177, false, compassScript, Hash));
        Check.Throws<InvalidDataException>(() => LocalPvfItemTemplates.Parse(400410000, true, oddScript, Hash));

        return Task.CompletedTask;
    }

    private static Task DarkEyeBatteryTenXDropMatrix()
    {
        var epic = new LocalItemTemplate(100090001u, LocalItemKind.Equipment, 9, 64, 13, 1u, 35, 105, 0xFFFF, Hash);
        var battery = new LocalItemTemplate(LocalClient110EpicDropCatalog.DarkEyeBatteryTemplateId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 999999u, 0, 1, 0xFFFF, Hash) { PvfGiftItem = true };
        var efficient = new LocalItemTemplate(LocalClient110EpicDropCatalog.EfficientDarkEyeBatteryTemplateId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 999999u, 0, 1, 0xFFFF, Hash) { PvfGiftItem = true };
        var catalog = LocalClient110EpicDropCatalog.Parse([epic], [], null, battery, efficient);

        var boss = new LocalDungeonMonster(999999u, 110, 3, true);
        var trash = new LocalDungeonMonster(999998u, 110, 0, true);
        var room = new LocalDungeonRoom(0, 0, 100001u, [boss]);

        LocalDungeonState MakeRun(uint dungeonId, byte difficulty, bool disableClear)
        {
            var def = new LocalDungeonDefinition(dungeonId, 110, 0, 0, 0, room)
            {
                Difficulty = difficulty,
                Rooms = [room],
                HasClient110DropGroups = true,
                DisableClearReward = disableClear,
                ResourceHash = Hash
            };
            return LocalDungeonState.Empty with { RunId = Guid.NewGuid(), Seed = 12345u, Phase = LocalDungeonPhase.Ready, Definition = def, Room = room };
        }

        // 旧剧情图也有 [difficulty dropitem group list]，不能据此追加满级史诗和储能器。
        foreach (var (id, minimum) in new (uint, byte)[] { (14, 17), (26, 28), (35, 32), (100000492, 97), (100002983, 109) })
        {
            var story = MakeRun(id, 0, disableClear: false);
            story = story with { Definition = story.Definition! with { MinimumLevel = minimum } };
            var added = catalog.Roll(story, 1, boss, false);
            Check.True(added.IsEmpty, $"Dungeon {id} level {minimum} received 110 drops: {string.Join(",", added.Select(r => $"{r.Template?.TemplateId} x{r.StackCount}"))}");
        }

        // 1) 毁坏的寂静城普通(diff=0): 30..40 + 30..40（且真实 PvfGiftItem=true 必须通过 ValidateReward）
        var dcodDrops = catalog.Roll(MakeRun(100002627u, 0, disableClear: true), 1, boss, false);
        foreach (var r in dcodDrops) LocalDungeonDropRules.ValidateReward(r);
        var dcodBase = dcodDrops.Single(r => r.Template?.TemplateId == battery.TemplateId);
        var dcodEff = dcodDrops.Single(r => r.Template?.TemplateId == efficient.TemplateId);
        Check.True(dcodBase.StackCount is >= 30 and <= 40 && dcodEff.StackCount is >= 30 and <= 40);

        // 2) 机械七战神勇士(diff=2): 40..50 + 40..50
        var meisterDrops = catalog.Roll(MakeRun(400001392u, 2, disableClear: true), 1, boss, false);
        var mBase = meisterDrops.Single(r => r.Template?.TemplateId == battery.TemplateId);
        var mEff = meisterDrops.Single(r => r.Template?.TemplateId == efficient.TemplateId);
        Check.True(mBase.StackCount is >= 40 and <= 50 && mEff.StackCount is >= 40 and <= 50);

        // 3) 风暴逆鳞: 20..30 + 20..30
        var stormDrops = catalog.Roll(MakeRun(100003221u, 1, disableClear: true), 1, boss, false);
        var sBase = stormDrops.Single(r => r.Template?.TemplateId == battery.TemplateId);
        var sEff = stormDrops.Single(r => r.Template?.TemplateId == efficient.TemplateId);
        Check.True(sBase.StackCount is >= 20 and <= 30 && sEff.StackCount is >= 20 and <= 30);
        foreach (uint castleId in new[] { 400002192u, 400002193u })
        {
            var castleDrops = catalog.Roll(MakeRun(castleId, 0, disableClear: true), 1, boss, false);
            Check.True(!castleDrops.Any(r => r.Template?.TemplateId is 10333178u or 10333179u));
        }

        // 4) 110 普通白图普通(diff=0): 10 个，无高效；非 Boss 小怪不掉落储能器
        var whiteRun = MakeRun(100002950u, 0, disableClear: false);
        var whiteDrops = catalog.Roll(whiteRun, 1, boss, false);
        Check.Equal(10u, whiteDrops.Single(r => r.Template?.TemplateId == battery.TemplateId).StackCount);
        Check.True(!whiteDrops.Any(r => r.Template?.TemplateId == efficient.TemplateId));
        var trashDrops = catalog.Roll(whiteRun, 2, trash, false);
        Check.True(!trashDrops.Any(r => r.Template?.TemplateId is 10333178u or 10333179u));

        // 5) 均衡仲裁者(100003305)仲裁者的天平蓄满(>=100)时，击破深渊柱子(109016039)在地面额外掉落 1 件自定义史诗
        var customEpic = new LocalItemTemplate(100090002u, LocalItemKind.Equipment, 9, 64, 13, 1u, 35, 105, 0xFFFF, Hash);
        var arbCatalog = LocalClient110EpicDropCatalog.Parse([epic], [customEpic], null, battery, efficient);
        var arbPillar = new LocalDungeonMonster(LocalDungeonCombatRules.ArbitratorDropDummyCode, 110, 3, true) { HellPhase = 2 };
        var arbRun = MakeRun(LocalDungeonCombatRules.ArbitratorDungeonId, 0, disableClear: true);
        var normalArbDrops = arbCatalog.Roll(arbRun, 1, arbPillar, false);
        var pityArbDrops = arbCatalog.Roll(arbRun, 1, arbPillar, false, arbitratorBalancePity: true);
        Check.Equal(normalArbDrops.Length + 1, pityArbDrops.Length);
        Check.Equal(customEpic.TemplateId, pityArbDrops[^1].Template?.TemplateId);

        // 6) 神界「稀薄迷雾 (10344910) / 精制迷雾 (10344911) / 雾核 (10345004)」掉落矩阵
        var dimMist = new LocalItemTemplate(LocalClient110EpicDropCatalog.DimMistTemplateId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 999999u, 0, 1, 0xFFFF, Hash) { PvfGiftItem = true };
        var refinedMist = new LocalItemTemplate(LocalClient110EpicDropCatalog.RefinedMistTemplateId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 999999u, 0, 1, 0xFFFF, Hash) { PvfGiftItem = true };
        var mistCore = new LocalItemTemplate(LocalClient110EpicDropCatalog.MistCoreTemplateId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 999999u, 0, 1, 0xFFFF, Hash);
        var seonCatalog = LocalClient110EpicDropCatalog.Parse([epic], [customEpic], null, battery, efficient, null, dimMist, refinedMist, mistCore);

        // 6a) 白海普通地下城(100003306..100003311): 领主掉稀薄迷雾(diff0:8..10 / diff2:10..14 / diff4:14..18)，不掉黑暗之眼储能器
        var seonNormal0 = seonCatalog.Roll(MakeRun(100003306u, 0, disableClear: false), 1, boss, false);
        foreach (var r in seonNormal0) LocalDungeonDropRules.ValidateReward(r);
        Check.True(seonNormal0.Single(r => r.Template?.TemplateId == dimMist.TemplateId).StackCount is >= 8 and <= 10);
        Check.True(!seonNormal0.Any(r => r.Template?.TemplateId is 10333178u or 10333179u));

        var seonNormal2 = seonCatalog.Roll(MakeRun(100003309u, 2, disableClear: false), 1, boss, false);
        Check.True(seonNormal2.Single(r => r.Template?.TemplateId == dimMist.TemplateId).StackCount is >= 10 and <= 14);

        var seonNormal4 = seonCatalog.Roll(MakeRun(100003311u, 4, disableClear: false), 1, boss, false);
        Check.True(seonNormal4.Single(r => r.Template?.TemplateId == dimMist.TemplateId).StackCount is >= 14 and <= 18);

        // 6b) 两个周常高级本仅领主掉落，和 Client110AdvancedClearCards 的限制保持一致。
        var elite = new LocalDungeonMonster(999997u, 110, 2, true);
        foreach (uint weeklyId in new[] { 100003312u, 100003318u })
        {
            var weekly = MakeRun(weeklyId, 1, disableClear: true);
            weekly = weekly with { Definition = weekly.Definition! with { MinimumLevel = 1 } };
            Check.True(seonCatalog.Roll(weekly, 3, elite, true).IsEmpty);
            var weeklyBoss = seonCatalog.Roll(weekly, 1, boss, false);
            foreach (var r in weeklyBoss) LocalDungeonDropRules.ValidateReward(r);
            Check.True(weeklyBoss.Single(r => r.Template?.TemplateId == dimMist.TemplateId).StackCount is >= 79 and <= 81);
            Check.True(weeklyBoss.Single(r => r.Template?.TemplateId == refinedMist.TemplateId).StackCount is >= 10 and <= 12);
        }

        var wcvBoss0 = seonCatalog.Roll(MakeRun(100003312u, 0, disableClear: true), 1, boss, false);
        Check.True(wcvBoss0.Single(r => r.Template?.TemplateId == dimMist.TemplateId).StackCount is >= 38 and <= 40);
        Check.True(wcvBoss0.Single(r => r.Template?.TemplateId == refinedMist.TemplateId).StackCount is >= 4 and <= 6);
        Check.True(!wcvBoss0.Any(r => r.Template?.TemplateId == mistCore.TemplateId));

        var solBoss2 = seonCatalog.Roll(MakeRun(100003318u, 2, disableClear: true), 1, boss, false);
        foreach (var r in solBoss2) LocalDungeonDropRules.ValidateReward(r);
        Check.True(solBoss2.Single(r => r.Template?.TemplateId == dimMist.TemplateId).StackCount is >= 118 and <= 121);
        Check.True(solBoss2.Single(r => r.Template?.TemplateId == refinedMist.TemplateId).StackCount is >= 16 and <= 18);
        Check.True(solBoss2.Single(r => r.Template?.TemplateId == mistCore.TemplateId).StackCount is >= 30 and <= 50);

        // 6c) 均衡仲裁者(100003305)深渊柱子: 必掉 6..9 个稀薄迷雾
        var seonArbDrops = seonCatalog.Roll(arbRun, 1, arbPillar, false);
        foreach (var r in seonArbDrops) LocalDungeonDropRules.ValidateReward(r);
        Check.True(seonArbDrops.Single(r => r.Template?.TemplateId == dimMist.TemplateId).StackCount is >= 6 and <= 9);

        // 6d) 真实 110CN Script.pvf 模板闭环校验：确保 10344910/10344911/10345004 在真实 PVF 上均可加载并通过掉落校验
        const string pvfPath = @"C:\Games\110CN\110CN\Script.pvf";
        const string recoveryRoot = @"C:\Games\110CN\analysis-20261123\startup-recovery";
        if (File.Exists(pvfPath) && Directory.Exists(recoveryRoot))
        {
            string? profilePath = Directory.GetFiles(recoveryRoot, "*profile*.json", SearchOption.AllDirectories).FirstOrDefault();
            if (profilePath is not null)
            {
                string cacheDir = Path.Combine(recoveryRoot, "server-runtime-110", "runtime", "cache");
                using var provider = new PvfResourceProvider(
                    pvfPath,
                    clientProfilePath: profilePath,
                    cacheDirectory: Directory.Exists(cacheDir) ? cacheDir : Path.Combine(Path.GetTempPath(), "serve100-test-cache-110-mist"),
                    sourceSha256: null,
                    stableSource: true,
                    budgetPolicy: ResourceBudgetPolicy.Client110);
                var realItems = new LocalPvfItemTemplates(provider);
                realItems.Prepare([
                    LocalClient110EpicDropCatalog.DimMistTemplateId,
                    LocalClient110EpicDropCatalog.RefinedMistTemplateId,
                    LocalClient110EpicDropCatalog.MistCoreTemplateId
                ]);
                var realDim = realItems.Get(LocalClient110EpicDropCatalog.DimMistTemplateId);
                var realRef = realItems.Get(LocalClient110EpicDropCatalog.RefinedMistTemplateId);
                var realCore = realItems.Get(LocalClient110EpicDropCatalog.MistCoreTemplateId);
                Check.True(realDim is { Kind: LocalItemKind.Stackable } && LocalItemRules.ValidTemplate(realDim),
                    "Real 110CN PVF must load DimMist (10344910) as a valid stackable template");
                Check.True(realRef is { Kind: LocalItemKind.Stackable } && LocalItemRules.ValidTemplate(realRef),
                    "Real 110CN PVF must load RefinedMist (10344911) as a valid stackable template");
                Check.True(realCore is { Kind: LocalItemKind.Stackable } && LocalItemRules.ValidTemplate(realCore),
                    "Real 110CN PVF must load MistCore (10345004) as a valid stackable template");
                LocalDungeonDropRules.ValidateReward(new LocalDungeonDropReward(0, realDim!) { StackCount = 10, PvfDungeonReward = true });
                LocalDungeonDropRules.ValidateReward(new LocalDungeonDropReward(0, realRef!) { StackCount = 5, PvfDungeonReward = true });
                LocalDungeonDropRules.ValidateReward(new LocalDungeonDropReward(0, realCore!) { StackCount = 30, PvfDungeonReward = true });
            }
        }

        return Task.CompletedTask;
    }
}
