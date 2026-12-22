using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110OwlCargoTests
{
    private static readonly string SampleHash = new('B', 64);
    private static readonly DateTimeOffset FixedNow = new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
    private const uint ContractTestTemplateId = 990706833u;
    private const uint ContractTestCommodityId = 990105770u;

    private const string OwlDefinition = """
        [name]
        `Unlimited Owl`
        [explain]
        `Remote personal and account cargo.`
        [grade]
        1
        [attach type]
        `[trade]`
        [rarity]
        2
        [usable job]
        `[all]`
        [/usable job]
        [minimum level]
        1
        [icon]
        `Item/test.img` 5
        [field image]
        `Item/test.img` 22
        [stackable type]
        `[unlimited waste]` 0
        [cool time]
        3000
        [cooltime group]
        70
        [move wav]
        `FOOD_TOUCH`
        [item category]
        [/item category]
        [impossible contents]
        `gift`
        [/impossible contents]
        """;

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Owl O-1: template admission and C44 use in town/dungeon emit ACK44 + 188B N14 preserving stack, enforce cooldown and reject death/settlement/cleared",
            OwlTemplateAndC44TownAndDungeonUsePreservesStackAndRejectsCooldownDeathSettlement);
        yield return ("110CN Owl O-2: dungeon C19 transfers and C20 sort require owl authorization and reject death or pending settlement",
            DungeonCargoMoveC19AndSortC20RequireOwlAuthorizationAndRejectDeathOrSettlement);
        yield return ("110CN Owl O-4: post-clear C19 stores gear in personal cargo only after the current result and before exit",
            () => PostClearCargoMove(specialLobby: false));
        yield return ("110CN Owl O-5: selected special-lobby run verifies post-clear cargo access before and after asset read",
            () => PostClearCargoMove(specialLobby: true));
        yield return ("110CN vault 2 first quote opens at 24 and C64 upgrades to 40 once with no item loss",
            ExtendedCargoFirstQuote);
        yield return ("110CN Owl O-3: dungeon C307/C308 account cargo gold transfer requires owl authorization, conserves gold and binds replay scene to run+room",
            DungeonAccountCargoGoldC307C308RequiresOwlAuthorizationAndConservesGold);
        yield return ("110CN M-2: cash buy C64 with purchase mileage and direct system mail (PreferDirectBag=true) auto-activate registered contracts and extend Premium",
            CashBuyWithMileageAndDirectSystemMailAutoActivateContracts);
    }

    private static async Task OwlTemplateAndC44TownAndDungeonUsePreservesStackAndRejectsCooldownDeathSettlement()
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(OwlDefinition)));
        var owl51 = LocalPvfItemTemplates.Parse(LocalDungeonOwlSummons.UnlimitedOwlItem, false, OwlDefinition, hash);
        var owl266 = LocalPvfItemTemplates.Parse(LocalDungeonOwlSummons.UnlimitedOwlAltItem, false, OwlDefinition, hash);
        var gift51 = LocalPvfGiftItemTemplates.Parse(LocalDungeonOwlSummons.UnlimitedOwlItem, false, OwlDefinition, hash);
        Check.True(LocalItemRules.SameBoxSourceTemplate(owl51, gift51));
        Check.True(owl51.PvfGiftItem && owl51.FirstBagSlot == 65 && owl51.LastBagSlot == 120);
        Check.True(owl266.PvfGiftItem && owl266.FirstBagSlot == 65 && owl266.LastBagSlot == 120);

        var def51 = LocalPvfPotionCatalog.Parse(owl51, OwlDefinition, isClient110: true);
        var def266 = LocalPvfPotionCatalog.Parse(owl266, OwlDefinition, isClient110: true);
        Check.True(def51.NativeOwlSummon && def51.PreserveStack && def51.CooldownGroup == 70 && def51.CooldownMilliseconds == 3000);
        Check.True(def266.NativeOwlSummon && def266.PreserveStack && def266.CooldownGroup == 70 && def266.CooldownMilliseconds == 3000);

        long nowMs = FixedNow.ToUnixTimeMilliseconds();
        var item51 = MakeItem(owl51, location: 0, slot: 3, count: 1);
        var item266 = MakeItem(owl266, location: 0, slot: 65, count: 1);
        var potionCatalog = new SimplePotionCatalog(def51, def266);

        var store = new InMemoryOwlStore();
        var executor = new LocalPotionExecutor(store, potionCatalog, new SeedableExecutor(), clock: () => nowMs);
        await using var session = new GameSession(16, executor);
        var account = MakeAccount(session.Id, LocalEntryPhase.TownReady);
        var assets = MakeAssets(session.Id, account.Selected!.Id, [item51, item266]);
        store.Seed(assets);
        await session.SubmitAsync(new SeedStatesCommand(account, assets, new LocalChannelState(LocalChannelKind.Town, true) { RelaxedClient110Admission = true }));

        var routes = new RouteRegistry(Client110FestivalItemsModule.Routes([], null, null, clock: () => DateTimeOffset.FromUnixTimeMilliseconds(nowMs)));
        var sent = new List<WirePacket>();
        RouteContext MakeCtx() => new(session, (raw, _) =>
        {
            sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true
        };

        // 1) Town quick-slot C44 with unlimited owl 51 -> ACK 44 + 188B N14 preserving count=1 & UID
        byte[] req51 = BuildC44(slot: 3, list: 0, nativeRef: 9001u, templateId: 51u);
        var resTown = await DispatchC44Async(routes, MakeCtx(), req51, seq: 1);
        Check.Equal("Client110PotionUsed", resTown.Outcome);
        Check.Equal(2, sent.Count);
        Check.True(sent[0].Class == 1 && sent[0].Opcode == 44 && sent[0].Body[0] == 1);
        Check.True(sent[1].Class == 0 && sent[1].Opcode == 14 && sent[1].Body.Length == 3 + 188);
        Check.Equal((byte)0, sent[1].Body[0]);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(sent[1].Body.AsSpan(1, 2)));
        var afterTown = session.Snapshot.Get<LocalAssetsSnapshot>()!;
        var kept51 = afterTown.Items.Single(r => r.Location == 0 && r.Slot == 3);
        Check.Equal(item51.InstanceId, kept51.InstanceId);
        Check.Equal(1u, kept51.Count);

        // 2) Cooldown group 70 blocks another owl (2660234) within 3000ms
        sent.Clear();
        nowMs += 1500;
        byte[] req266 = BuildC44(slot: 65, list: 0, nativeRef: 9002u, templateId: 2660234u);
        var resCd = await DispatchC44Async(routes, MakeCtx(), req266, seq: 2);
        Check.Equal("Client110PotionRejected", resCd.Outcome);
        Check.Equal(1, sent.Count);
        Check.True(sent[0].Class == 1 && sent[0].Opcode == 44 && sent[0].Body[0] == 0);

        // 3) Advance past 3000ms and enter loaded living dungeon room -> C44 succeeds & publishes LocalDungeonOwlSummonState
        nowMs += 2000;
        var run = MakeLoadedRun(session.Id, account.Selected!.Id);
        await session.SubmitAsync(new SeedStatesCommand(run));
        sent.Clear();
        var resDungeon = await DispatchC44Async(routes, MakeCtx(), req266, seq: 3);
        Check.Equal("Client110PotionUsed", resDungeon.Outcome);
        Check.Equal(2, sent.Count);
        Check.True(sent[0].Class == 1 && sent[0].Opcode == 44 && sent[0].Body[0] == 1);
        Check.True(sent[1].Class == 0 && sent[1].Opcode == 14 && sent[1].Body.Length == 3 + 188);
        var kept266 = session.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single(r => r.Location == 0 && r.Slot == 65);
        Check.Equal(item266.InstanceId, kept266.InstanceId);
        Check.Equal(1u, kept266.Count);
        var summon = session.Snapshot.Get<LocalDungeonOwlSummonState>();
        Check.True(summon is not null && summon.Matches(session.Snapshot.Get<LocalAccountSnapshot>()!, run, run.Room!));

        // 4) Reject when dead, settling, or dungeon cleared
        nowMs += 5000;
        var currentAcc = session.Snapshot.Get<LocalAccountSnapshot>()!;
        var deadChar = currentAcc.Selected! with { Gameplay = currentAcc.Selected.Gameplay with { Progression = currentAcc.Selected.Gameplay.Progression with { Hp = 0 } } };
        var deadAcc = currentAcc with { Selected = deadChar, Characters = [deadChar] };
        var deadRun = run with { Death = new LocalPlayerDeath(100, 100, 1, 1, "{}") };
        await session.SubmitAsync(new SeedStatesCommand(deadAcc, deadRun));
        sent.Clear();
        var resDead = await DispatchC44Async(routes, MakeCtx(), req51, seq: 4);
        Check.Equal("Client110PotionRejected", resDead.Outcome);

        var settlement = new LocalDungeonSettlementState(session.Id, 1, currentAcc.Selected.Id, run.RunId, 402);
        await session.SubmitAsync(new SeedStatesCommand(currentAcc, run, settlement));
        sent.Clear();
        var resSettling = await DispatchC44Async(routes, MakeCtx(), req51, seq: 5);
        Check.Equal("Client110PotionRejected", resSettling.Outcome);

        var clearedRun = run with { DungeonCleared = true };
        await session.SubmitAsync(new SeedStatesCommand(currentAcc, clearedRun, LocalDungeonSettlementState.Empty));
        sent.Clear();
        var resCleared = await DispatchC44Async(routes, MakeCtx(), req51, seq: 6);
        Check.Equal("Client110PotionRejected", resCleared.Outcome);
    }

    private static async Task DungeonCargoMoveC19AndSortC20RequireOwlAuthorizationAndRejectDeathOrSettlement()
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(OwlDefinition)));
        var owl51 = LocalPvfItemTemplates.Parse(LocalDungeonOwlSummons.UnlimitedOwlItem, false, OwlDefinition, hash);
        var matA = MakeStackableTemplate(100001u);
        var matB = MakeStackableTemplate(100002u);

        var store = new InMemoryOwlStore();
        var assetsExec = new LocalAssetsExecutor(store, new SeedableExecutor());
        await using var session = new GameSession(16, assetsExec);

        var account = MakeAccount(session.Id, LocalEntryPhase.TownReady);
        var bagItem = MakeItem(matA, location: 0, slot: 65, count: 5);
        var personalCargoItem = MakeItem(matB, location: 2, slot: 1, count: 3);
        var accountCargoItem = MakeItem(matB, location: 12, slot: 1, count: 2);
        var assets = MakeAssets(session.Id, account.Selected!.Id, [bagItem, personalCargoItem, accountCargoItem],
            personalCargoCapacity: 152, accountCargoCapacity: 24);
        var run = MakeLoadedRun(session.Id, account.Selected.Id);
        store.Seed(assets);
        await session.SubmitAsync(new SeedStatesCommand(account, assets, run));

        // 1) Without owl authorization in ordinary dungeon: C19 to cargo and C20 cargo sort are rejected
        var move0To2 = new LocalAssetMove(1, 0, 65, matA.TemplateId, 5, 2, 0, 0, 0, uint.MaxValue, 0, 0);
        var rejMove = (LocalAssetsOutcome)(await session.SubmitAsync(new LocalAssetsMoveCommand(move0To2))).Outcome!;
        Check.Equal(LocalAssetsStatus.Rejected, rejMove.Result);

        var rejSort2 = (LocalAssetsOutcome)(await session.SubmitAsync(
            new LocalClient110PermutationSortCommand(2, 0, [1, 0]))).Outcome!;
        Check.Equal(LocalAssetsStatus.Rejected, rejSort2.Result);

        var rejSort12 = (LocalAssetsOutcome)(await session.SubmitAsync(
            new LocalInventorySortCommand(20, 0) { List = 12 })).Outcome!;
        Check.Equal(LocalAssetsStatus.Rejected, rejSort12.Result);

        // 2) Grant owl summon authorization for current room -> 0<->2, 0<->0x31, 0<->12 and C20 sort 2/12 succeed
        var owlState = new LocalDungeonOwlSummonState(session.Id, 1, account.Selected.Id, run.RunId, run.Room!.X, run.Room.Y, run.Room.MapId, FixedNow.ToUnixTimeMilliseconds());
        await session.SubmitAsync(new SeedStatesCommand(owlState));

        // 0 -> 2
        var ok0To2 = (LocalAssetsOutcome)(await session.SubmitAsync(new LocalAssetsMoveCommand(move0To2 with { Sequence = 2 }))).Outcome!;
        Check.True(ok0To2.Result == LocalAssetsStatus.Moved, $"Expected Moved, got {ok0To2.Result} (reason={ok0To2.Reason})");
        Check.True(ok0To2.Assets!.Items.Any(r => r.Location == 2 && r.Slot == 0 && r.Template.TemplateId == matA.TemplateId));

        // 2 -> 0
        var move2To0 = new LocalAssetMove(3, 2, 0, matA.TemplateId, 5, 0, 65, 0, 0, uint.MaxValue, 0, 0);
        var ok2To0 = (LocalAssetsOutcome)(await session.SubmitAsync(new LocalAssetsMoveCommand(move2To0))).Outcome!;
        Check.Equal(LocalAssetsStatus.Moved, ok2To0.Result);

        // 0 -> 0x31 (extended personal cargo) -> 0
        var move0To49 = new LocalAssetMove(4, 0, 65, matA.TemplateId, 5, LocalItemRules.ExtendedPersonalCargoLocation, 0, 0, 0, uint.MaxValue, 0, 0);
        var ok0To49 = (LocalAssetsOutcome)(await session.SubmitAsync(new LocalAssetsMoveCommand(move0To49))).Outcome!;
        Check.Equal(LocalAssetsStatus.Moved, ok0To49.Result);
        Check.True(ok0To49.Assets!.Items.Any(r => r.Location == LocalItemRules.ExtendedPersonalCargoLocation && r.Slot == 0));

        var move49To0 = new LocalAssetMove(5, LocalItemRules.ExtendedPersonalCargoLocation, 0, matA.TemplateId, 5, 0, 65, 0, 0, uint.MaxValue, 0, 0);
        var ok49To0 = (LocalAssetsOutcome)(await session.SubmitAsync(new LocalAssetsMoveCommand(move49To0))).Outcome!;
        Check.Equal(LocalAssetsStatus.Moved, ok49To0.Result);

        // 0 -> 12 (account cargo) -> 0
        var move0To12 = new LocalAssetMove(6, 0, 65, matA.TemplateId, 5, 12, 0, 0, 0, uint.MaxValue, 0, 0);
        var ok0To12 = (LocalAssetsOutcome)(await session.SubmitAsync(new LocalAssetsMoveCommand(move0To12))).Outcome!;
        Check.Equal(LocalAssetsStatus.Moved, ok0To12.Result);
        Check.True(ok0To12.Assets!.Items.Any(r => r.Location == 12 && r.Slot == 0));

        var move12To0 = new LocalAssetMove(7, 12, 0, matA.TemplateId, 5, 0, 65, 0, 0, uint.MaxValue, 0, 0);
        var ok12To0 = (LocalAssetsOutcome)(await session.SubmitAsync(new LocalAssetsMoveCommand(move12To0))).Outcome!;
        Check.Equal(LocalAssetsStatus.Moved, ok12To0.Result);

        // C20 sort list=2 (permutation) & list=12 (classic sort)
        var okSort2 = (LocalAssetsOutcome)(await session.SubmitAsync(
            new LocalClient110PermutationSortCommand(2, 0, [1, 0]))).Outcome!;
        Check.Equal(LocalAssetsStatus.Sorted, okSort2.Result);
        Check.True(okSort2.Assets!.Items.Any(r => r.Location == 2 && r.Slot == 0 && r.Template.TemplateId == matB.TemplateId));

        var okSort12 = (LocalAssetsOutcome)(await session.SubmitAsync(
            new LocalInventorySortCommand(20, 0) { List = 12 })).Outcome!;
        Check.Equal(LocalAssetsStatus.Sorted, okSort12.Result);
        Check.True(okSort12.Assets!.Items.Any(r => r.Location == 12 && r.Slot == 0 && r.Template.TemplateId == matB.TemplateId));

        // 3) 110CN character holding valid unlimited owl in bag works even without prior C44 state (Selected phase special lobby run)
        var acc110 = session.Snapshot.Get<LocalAccountSnapshot>()! with { Phase = LocalEntryPhase.Selected };
        var assetsWithOwl = session.Snapshot.Get<LocalAssetsSnapshot>()! with
        {
            Items = session.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Add(MakeItem(owl51, location: 0, slot: 3, count: 1))
        };
        var run110 = run with { Client110SpecialLobbyEntry = true };
        var staleOwl = new LocalDungeonOwlSummonState(Guid.Empty, 0, 0, Guid.Empty, 0, 0, 0, 0);
        store.Seed(assetsWithOwl);
        await session.SubmitAsync(new SeedStatesCommand(acc110, assetsWithOwl, run110, staleOwl,
            new LocalChannelState(LocalChannelKind.SpecialLobby, true) { SpecialChannelId = 69, RelaxedClient110Admission = true }));

        var ok110Move = (LocalAssetsOutcome)(await session.SubmitAsync(
            new LocalAssetsMoveCommand(new LocalAssetMove(8, 0, 65, matA.TemplateId, 5, 2, 2, 0, 0, uint.MaxValue, 0, 0)))).Outcome!;
        Check.Equal(LocalAssetsStatus.Moved, ok110Move.Result);

        // 4) Death & settlement still reject cargo moves/sorts even with owl
        var deadRun = run110 with { Death = new LocalPlayerDeath(10, 10, 1, 1, "{}") };
        await session.SubmitAsync(new SeedStatesCommand(deadRun));
        var rejDead = (LocalAssetsOutcome)(await session.SubmitAsync(
            new LocalAssetsMoveCommand(new LocalAssetMove(9, 2, 2, matA.TemplateId, 5, 0, 65, 0, 0, uint.MaxValue, 0, 0)))).Outcome!;
        Check.Equal(LocalAssetsStatus.Rejected, rejDead.Result);

        var settlement = new LocalDungeonSettlementState(session.Id, 1, acc110.Selected!.Id, run110.RunId, 402);
        await session.SubmitAsync(new SeedStatesCommand(run110, settlement));
        var rejSettling = (LocalAssetsOutcome)(await session.SubmitAsync(
            new LocalInventorySortCommand(20, 0) { List = 2 })).Outcome!;
        Check.Equal(LocalAssetsStatus.Rejected, rejSettling.Result);
    }

    private static async Task ExtendedCargoFirstQuote()
    {
        var first = LocalCashCargoRules.ExtendedStages[0];
        Check.Equal((ushort)8, LocalCashCargoRules.ExtendedCapacityFromStorage(8, false));
        foreach (var stage in LocalCashCargoRules.ExtendedStages)
            Check.Equal(stage.Capacity, LocalCashCargoRules.ExtendedCapacityFromStorage(stage.Capacity, true));
        var capacity = LocalCashCargoRules.ExtendedCapacityFromStorage(8, true);
        Check.Equal((ushort)24, capacity);
        Check.Equal(first.PreviousCapacity, capacity);
        var offer = new LocalCashOffer(first.Commodity, first.TemplateId, 1, 9000) { TargetExtendedPersonalCargoCapacity = 40 };
        var store = new InMemoryOwlStore();
        var catalog = new SimpleCommerceCatalog(offer, mileagePerPurchase: 90);
        await using var session = new GameSession(16, new LocalCommerceExecutor(store, catalog, new SimpleTemplateCatalog(),
            new SeedableExecutor(), clock: () => FixedNow));
        var account = MakeAccount(session.Id, LocalEntryPhase.TownReady, cera: 20000);
        var item = MakeItem(MakeStackableTemplate(100001), 49, 7, 3);
        var assets = MakeAssets(session.Id, account.Selected!.Id, [item], cera: account.Cera, personalCargoCapacity: 264)
            with { ExtendedPersonalCargoCapacity = capacity };
        store.Seed(assets);
        await session.SubmitAsync(new SeedStatesCommand(account, assets));
        var initial = Client110AssetsSkillsModule.BuildCargoChangePacket110(null, assets, 49, force: true)!;
        Check.Equal((byte)49, initial[0]);
        Check.Equal((ushort)24, BinaryPrimitives.ReadUInt16LittleEndian(initial.AsSpan(1)));
        var buy = new LocalCashBuyCommand(13, first.Commodity);
        var bought = (LocalCommerceOutcome)(await session.SubmitAsync(buy)).Outcome!;
        Check.True(bought.Result == LocalCommerceStatus.CashBought, $"Vault 2 C64 failed: {bought.Reason}");
        Check.True(bought.RefreshExtendedPersonalCargo && !bought.RefreshPersonalCargo);
        var next = bought.Assets!;
        Check.Equal(11000L, next.Cera);
        Check.Equal((ushort)264, next.PersonalCargoCapacity);
        Check.Equal((ushort)40, next.ExtendedPersonalCargoCapacity);
        Check.Equal(item.InstanceId, next.Items.Single().InstanceId);
        var updated = Client110AssetsSkillsModule.BuildCargoChangePacket110(assets, next, 49)!;
        Check.Equal((ushort)40, BinaryPrimitives.ReadUInt16LittleEndian(updated.AsSpan(1)));
        Check.True(!LocalAssetsRules.MatchesMaterialization(assets, next, next with { ExtendedPersonalCargoCapacity = 24 }));
        var replay = (LocalCommerceOutcome)(await session.SubmitAsync(buy)).Outcome!;
        Check.Equal(LocalCommerceStatus.Replayed, replay.Result);
        Check.Equal(11000L, replay.Assets!.Cera);
        var repeated = (LocalCommerceOutcome)(await session.SubmitAsync(new LocalCashBuyCommand(14, first.Commodity))).Outcome!;
        Check.Equal(LocalCommerceStatus.Rejected, repeated.Result);
        Check.Equal(11000L, session.Snapshot.Get<LocalAssetsSnapshot>()!.Cera);
    }

    private static async Task PostClearCargoMove(bool specialLobby)
    {
        var store = new InMemoryOwlStore();
        await using var session = new GameSession(16,
            new LocalPartyDungeonGuardExecutor(new LocalAssetsExecutor(store, new SeedableExecutor())));
        var account = MakeAccount(session.Id, specialLobby ? LocalEntryPhase.Selected : LocalEntryPhase.TownReady);
        ushort id = account.Selected!.Id;
        var gear = MakeItem(new LocalItemTemplate(100323280, LocalItemKind.Equipment, 9, 64, 16, 1, 35, 1, ushort.MaxValue, SampleHash)
            { WornSlotIsNative = true }, 0, 56, 1) with { Attributes = new LocalItemAttributes(12345, 35) };
        var owl = LocalPvfItemTemplates.Parse(51, false, OwlDefinition,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(OwlDefinition))));
        var assets = MakeAssets(session.Id, id, [gear], personalCargoCapacity: 264, accountCargoCapacity: 24)
            with { ExtendedPersonalCargoCapacity = 24 };
        var run = MakeLoadedRun(session.Id, id) with { DungeonCleared = true, Client110SpecialLobbyEntry = specialLobby };
        LocalAssetsRules.Validate(assets, account);
        var result = new LocalDungeonSettlementState(session.Id, 1, id, run.RunId, 402, ResultSent: true, LayoutSent: true);
        var move = new LocalAssetMove(41, 0, 56, gear.Template.TemplateId, 1, 2, 155, 0, 0, uint.MaxValue, 0, 0)
            { Client110WearMove = true };
        async Task<LocalAssetsOutcome> Move(LocalAssetMove request)
            => (LocalAssetsOutcome)(await session.SubmitAsync(new LocalAssetsMoveCommand(request))).Outcome!;
        store.Seed(assets);
        var channel = specialLobby
            ? new LocalChannelState(LocalChannelKind.SpecialLobby, true) { SpecialChannelId = 69, RelaxedClient110Admission = true }
            : new LocalChannelState(LocalChannelKind.Town, true);
        await session.SubmitAsync(new SeedStatesCommand(account, assets, run, result, channel));
        Check.Equal(LocalAssetsStatus.Rejected, (await Move(move)).Result);
        assets = assets with { Items = assets.Items.Add(MakeItem(owl, 0, 3, 1)) };
        store.Seed(assets);
        await session.SubmitAsync(new SeedStatesCommand(assets));
        foreach (var invalid in new[] { result with { ResultSent = false }, result with { RunId = Guid.NewGuid() },
                     result with { ExitOption = 1 }, result with { Epoch = 2 } })
        {
            await session.SubmitAsync(new SeedStatesCommand(invalid));
            Check.Equal(LocalAssetsStatus.Rejected, (await Move(move)).Result);
        }
        await session.SubmitAsync(new SeedStatesCommand(result, run with { Death = new LocalPlayerDeath(10, 10, 1, 1, "{}") }));
        Check.Equal(LocalAssetsStatus.Rejected, (await Move(move)).Result);
        await session.SubmitAsync(new SeedStatesCommand(run));
        Check.Equal(LocalAssetsStatus.Rejected, (await Move(move with { Client110WearMove = false })).Result);
        Check.Equal(LocalAssetsStatus.Rejected, (await Move(move with { DestinationList = 12, DestinationSlot = 0 })).Result);
        Check.Equal(LocalAssetsStatus.Rejected, (await Move(move with { DestinationSlot = 264 })).Result);
        Check.Equal(LocalAssetsStatus.Rejected, (await Move(move with { DestinationList = 49, DestinationSlot = 24 })).Result);
        var saved = await Move(move);
        Check.True(saved.Result == LocalAssetsStatus.Moved, $"Post-clear C19 failed: {saved.Reason}");
        Check.True(saved.Assets!.Items.Any(i => i.Location == 2 && i.Slot == 155 && i.InstanceId == gear.InstanceId));
        Check.Equal(LocalAssetsStatus.Replayed, (await Move(move)).Result);
        var back = move with { Sequence = 42, SourceList = 2, SourceSlot = 155, DestinationList = 0, DestinationSlot = 56 };
        Check.Equal(LocalAssetsStatus.Moved, (await Move(back)).Result);
        if (!specialLobby)
            await session.SubmitAsync(new SeedStatesCommand(run with { SharedPartyGeneration = Guid.NewGuid() }));
        var second = await Move(move with { Sequence = 43, DestinationList = 49, DestinationSlot = 23 });
        Check.Equal(LocalAssetsStatus.Moved, second.Result);
        Check.True(second.Assets!.Items.Any(i => i.Location == 49 && i.Slot == 23 && i.InstanceId == gear.InstanceId));
        Check.Equal(result, session.Snapshot.Get<LocalDungeonSettlementState>()!);
    }

    private static async Task DungeonAccountCargoGoldC307C308RequiresOwlAuthorizationAndConservesGold()
    {
        var store = new InMemoryOwlStore();
        var catalog = new SimpleCommerceCatalog();
        var templates = new SimpleTemplateCatalog();
        var executor = new LocalCommerceExecutor(store, catalog, templates, new SeedableExecutor(), clock: () => FixedNow);
        await using var session = new GameSession(16, executor);

        var account = MakeAccount(session.Id, LocalEntryPhase.TownReady, accountCargoGold: 1000);
        var assets = MakeAssets(session.Id, account.Selected!.Id, [], gold: 50000, accountCargoCapacity: 24, accountCargoGold: 1000);
        var run = MakeLoadedRun(session.Id, account.Selected.Id);
        store.Seed(assets);
        await session.SubmitAsync(new SeedStatesCommand(account, assets, run));

        // 1) Without owl authorization -> rejected
        var rejDeposit = (LocalCommerceOutcome)(await session.SubmitAsync(new LocalAccountCargoGoldCommand(1, Deposit: true, Amount: 5000))).Outcome!;
        Check.Equal(LocalCommerceStatus.Rejected, rejDeposit.Result);
        Check.Equal((ushort)10, rejDeposit.Error);

        // 2) With owl summon authorization -> C307 deposit & C308 withdraw succeed and conserve gold
        var owlState = new LocalDungeonOwlSummonState(session.Id, 1, account.Selected.Id, run.RunId, run.Room!.X, run.Room.Y, run.Room.MapId, FixedNow.ToUnixTimeMilliseconds());
        await session.SubmitAsync(new SeedStatesCommand(owlState));

        var deposit = (LocalCommerceOutcome)(await session.SubmitAsync(new LocalAccountCargoGoldCommand(2, Deposit: true, Amount: 12000))).Outcome!;
        Check.True(deposit.Result == LocalCommerceStatus.AccountCargoGoldTransferred, $"Expected AccountCargoGoldTransferred, got {deposit.Result} (reason={deposit.Reason})");
        Check.Equal(38000L, deposit.Assets!.Gold);
        Check.Equal(13000L, deposit.Assets.AccountCargoGold);
        Check.Equal(51000L, deposit.Assets.Gold + deposit.Assets.AccountCargoGold);
        Check.True(deposit.Replay is not null && deposit.Replay.Scene.Contains(run.RunId.ToString("N"), StringComparison.Ordinal));

        var withdraw = (LocalCommerceOutcome)(await session.SubmitAsync(new LocalAccountCargoGoldCommand(3, Deposit: false, Amount: 4000))).Outcome!;
        Check.Equal(LocalCommerceStatus.AccountCargoGoldTransferred, withdraw.Result);
        Check.Equal(42000L, withdraw.Assets!.Gold);
        Check.Equal(9000L, withdraw.Assets.AccountCargoGold);
        Check.Equal(51000L, withdraw.Assets.Gold + withdraw.Assets.AccountCargoGold);

        // 3) Settlement or death rejects C307/C308 even with owl state
        var settlement = new LocalDungeonSettlementState(session.Id, 1, account.Selected.Id, run.RunId, 402);
        await session.SubmitAsync(new SeedStatesCommand(settlement));
        var rejSettlement = (LocalCommerceOutcome)(await session.SubmitAsync(new LocalAccountCargoGoldCommand(4, Deposit: true, Amount: 1000))).Outcome!;
        Check.Equal(LocalCommerceStatus.Rejected, rejSettlement.Result);
    }

    private static async Task CashBuyWithMileageAndDirectSystemMailAutoActivateContracts()
    {
        LocalContractRegistry.Register(ContractTestTemplateId, new LocalContractRegistry.ContractGrant(LocalPremiumRules.Conqueror, 7));
        var contractTemplate = MakeStackableTemplate(ContractTestTemplateId);
        var templates = new SimpleTemplateCatalog(contractTemplate);
        var catalog = new SimpleCommerceCatalog(
            cashOffer: new LocalCashOffer(ContractTestCommodityId, ContractTestTemplateId, 1, 1000),
            mileagePerPurchase: 10);

        var store = new InMemoryOwlStore();
        var executor = new LocalCommerceExecutor(store, catalog, templates, new SeedableExecutor(), clock: () => FixedNow);
        await using var session = new GameSession(16, executor);

        var account = MakeAccount(session.Id, LocalEntryPhase.TownReady, cera: 10000);
        var assets = MakeAssets(session.Id, account.Selected!.Id, [], cera: 10000);
        store.Seed(assets);
        await session.SubmitAsync(new SeedStatesCommand(account, assets));

        long expectedFirstDeadline = FixedNow.ToUnixTimeSeconds() + 7L * 86400L;

        // 1) LocalCashBuyCommand with purchase mileage (triggers premiumPurchase != null) auto-activates contract
        var bought = (LocalCommerceOutcome)(await session.SubmitAsync(new LocalCashBuyCommand(10, ContractTestCommodityId))).Outcome!;
        Check.True(bought.Result == LocalCommerceStatus.CashBought, $"Expected CashBought, got {bought.Result} (reason={bought.Reason})");
        Check.True(bought.PremiumChanged, "Cash buy with mileage must auto-activate contract and raise PremiumChanged");
        Check.Equal(expectedFirstDeadline, bought.Account.Premium.ConquerorExpiresAt);
        Check.Equal(9000L, bought.Assets!.Cera);
        Check.Equal(10, bought.Assets.Mileage.Balance);
        Check.True(!bought.Assets.Items.Any(r => r.Template.TemplateId == ContractTestTemplateId),
            "Activated contract item must be removed from bag");

        // 2) LocalSystemMailCommand(PreferDirectBag: true) with registered contract item extends Premium by another 7 days
        var directMail = new LocalSystemMailCommand(
            DeliveryKey: "test-direct-contract-mail-1",
            Draft: new LocalSystemMailDraft("GM", "Contract", "Direct grant", 0, [new LocalAssetGrant(contractTemplate, 1, new LocalItemAttributes(0, 0))]),
            Created: checked((uint)FixedNow.ToUnixTimeSeconds()),
            PreferDirectBag: true);
        var delivered = (LocalCommerceOutcome)(await session.SubmitAsync(directMail)).Outcome!;
        Check.Equal(LocalCommerceStatus.MailDelivered, delivered.Result);
        Check.True(delivered.PremiumChanged, "Direct system mail with contract item must auto-activate and raise PremiumChanged");
        Check.Equal(expectedFirstDeadline + 7L * 86400L, delivered.Account.Premium.ConquerorExpiresAt);
        Check.True(!delivered.Assets!.Items.Any(r => r.Template.TemplateId == ContractTestTemplateId),
            "Direct-mailed contract item must be consumed upon activation");
        Check.True(delivered.Assets.Receipts.ContainsKey("direct-reward:test-direct-contract-mail-1"));
    }

    private static byte[] BuildC44(ushort slot, byte list, uint nativeRef, uint templateId)
        => new PacketWriter(15).U16(slot).U8(list).U32(nativeRef).U32(templateId).U32(0).Bytes();

    private static async Task<RouteResult> DispatchC44Async(RouteRegistry routes, RouteContext ctx, byte[] body, ushort seq)
    {
        var key = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, 44);
        Check.True(routes.TryGet(key, out var handler), "C44 route must exist");
        return await handler.HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 44, seq, false, body, body), ctx, CancellationToken.None);
    }

    private static LocalItemTemplate MakeStackableTemplate(uint id)
        => new(id, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, SampleHash);

    private static LocalItemAsset MakeItem(LocalItemTemplate template, byte location, ushort slot, uint count)
        => new(Guid.NewGuid(), template, count, location, slot, new LocalItemAttributes(0, 0), new byte[119].ToImmutableArray(), []);

    private static LocalAccountSnapshot MakeAccount(Guid owner, LocalEntryPhase phase, long cera = 0, long accountCargoGold = 0)
    {
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 1000,
            ["mp_max"] = 800,
            ["inventory_limit"] = 50000
        }.ToImmutableDictionary());
        var progression = new LocalProgressionState(0, 0, 0, 0, 156, 156, 20261127, 1000, 800);
        var profile = new LocalGameplayProfile([], progression, new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty), Initialized: true);
        var character = new LocalCharacter(101, 0, "OwlTester", 0, 100, 1700000000, 1, stats, 38, 1, 300, 200, 0, 0, SampleHash)
        {
            Gameplay = profile
        };
        return new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, owner, 1, phase, [character], character, Cera: cera)
        {
            AccountCargoGold = accountCargoGold
        };
    }

    private static LocalAssetsSnapshot MakeAssets(Guid owner, ushort characterId, IEnumerable<LocalItemAsset> items,
        long gold = 10000, long cera = 0, ushort personalCargoCapacity = 152, ushort accountCargoCapacity = 0, long accountCargoGold = 0)
        => new(owner, 1, characterId, 1, [])
        {
            Items = items.ToImmutableArray(),
            Gold = gold,
            Cera = cera,
            PersonalCargoCapacity = personalCargoCapacity,
            AccountCargoCapacity = accountCargoCapacity,
            AccountCargoGold = accountCargoGold,
            BagExpansion = 24
        };

    private static LocalDungeonState MakeLoadedRun(Guid owner, ushort characterId)
    {
        var startRoom = new LocalDungeonRoom(0, 0, 1001, []);
        var definition = new LocalDungeonDefinition(9001, 1, 0, 0, 0, startRoom)
        {
            ResourceHash = SampleHash,
            Rooms = [startRoom]
        };
        return new LocalDungeonState(owner, 1, characterId, LocalDungeonPhase.Ready, 0, [9001], definition, Seed: 7)
        {
            RunId = Guid.NewGuid(),
            Room = startRoom,
            InitializedRooms = ImmutableHashSet.Create((startRoom.X, startRoom.Y)),
            Visited = ImmutableHashSet.Create((startRoom.X, startRoom.Y))
        };
    }

    private sealed record SeedStatesCommand(params IModuleState[] States) : SessionCommand;
    private sealed record SeedStatesOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Seeded";
    }

    private sealed class SeedableExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is SeedStatesCommand seed
                ? ValueTask.FromResult(new CommandEffect("Seed", new SeedStatesOutcome(seed.States.ToImmutableArray())))
                : throw new InvalidOperationException("Unexpected command: " + command.GetType().Name);
    }

    private sealed class SimplePotionCatalog(params LocalPotionDefinition[] defs) : ILocalPotionCatalog
    {
        private readonly Dictionary<uint, LocalPotionDefinition> _map = defs.ToDictionary(d => d.TemplateId);
        public LocalPotionDefinition? GetPotion(uint template) => _map.GetValueOrDefault(template);
    }

    private sealed class SimpleTemplateCatalog(params LocalItemTemplate[] templates) : ILocalItemTemplates
    {
        private readonly Dictionary<uint, LocalItemTemplate> _map = templates.ToDictionary(t => t.TemplateId);
        public LocalItemTemplate? Get(uint template) => _map.GetValueOrDefault(template);
    }

    private sealed class SimpleCommerceCatalog(LocalCashOffer? cashOffer = null, uint mileagePerPurchase = 0) : ILocalCommerceCatalog
    {
        public uint MileagePurchaseLimit => 20000;
        public uint PurchaseMileage(uint commodity, uint cera)
            => cashOffer is not null && commodity == cashOffer.Commodity ? mileagePerPurchase : 0u;
        public LocalAccountCargoDefinition? AccountCargo { get; } = new(60,
        [
            new LocalAccountCargoStage(0, 8, 10_000_000, 0, 0, 0, -1),
            new LocalAccountCargoStage(8, 16, 50_000_000, 0, 0, 0, -1),
            new LocalAccountCargoStage(16, 24, 100_000_000, 0, 0, 0, -1)
        ]);
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template) => throw new InvalidDataException("Unused");
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity)
            => cashOffer is not null && cashOffer.Commodity == commodity ? cashOffer : throw new InvalidDataException("Unknown cash commodity");
        public uint SalePrice(uint template) => 1;
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null) => ImmutableDictionary<uint, uint>.Empty;
        public void RequireNpc(LocalCharacter character, uint npc) { }
    }

    private sealed class InMemoryOwlStore : ILocalAssetsStore
    {
        private LocalAssetsSnapshot? _current;

        public void Seed(LocalAssetsSnapshot assets) => _current = assets;

        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
            => Task.FromResult(_current ?? throw new InvalidOperationException("Store not seeded"));

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
        {
            if (!LocalAssetsRules.ConservesMoveQuantities(expected, before, next))
                throw new InvalidDataException("Move must conserve quantities");
            var character = expected.Selected! with { Weapon = next.Equipped, Worn = next.Worn };
            return PrepareCore(expected, before, character, next);
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before,
            LocalCharacter nextCharacter, LocalAssetsSnapshot next, CancellationToken token)
        {
            LocalAssetsRules.ValidateGameplayPlan(expected, before, nextCharacter, next);
            return PrepareCore(expected, before, nextCharacter, next);
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareTownSceneGameplayChangeAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before,
            LocalCharacter nextCharacter, LocalAssetsSnapshot next, LocalChannelTownScene scene, CancellationToken token)
        {
            scene.RequireTown(expected);
            LocalAssetsRules.ValidateGameplayPlan(expected, before, nextCharacter, next, townScene: scene);
            return PrepareCore(expected, before, nextCharacter, next);
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareContractGrantAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before,
            LocalCharacter nextCharacter, LocalAssetsSnapshot next, LocalContractGrantProof proof, CancellationToken token)
        {
            LocalAssetsRules.ValidateGameplayPlan(expected, before, nextCharacter, next, contractGrant: proof);
            return PrepareCore(expected, before, nextCharacter, next);
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAccountCargoGoldAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before,
            LocalAssetsSnapshot next, LocalAccountCargoGoldCommand command, ILocalCommerceCatalog catalog, CancellationToken token)
        {
            LocalAccountCargoGoldRules.Validate(expected, before, next, command, catalog);
            return PrepareCore(expected, before, expected.Selected!, next);
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAccountCargoGoldAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before,
            LocalAssetsSnapshot next, LocalAccountCargoGoldCommand command, ILocalCommerceCatalog catalog, CancellationToken token, LocalChannelTownScene? townScene)
            => PrepareAccountCargoGoldAsync(expected, before, next, command, catalog, token);

        public ValueTask<IPreparedLocalAssetsWrite> PreparePremiumCartAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before,
            LocalCharacter character, LocalAssetsSnapshot next, LocalPremiumPurchase purchase, ILocalCommerceCatalog catalog,
            ILocalItemTemplates templates, ILocalCashAvatarCatalog? avatars, CancellationToken token)
        {
            LocalPremiumRules.ValidatePlan(expected, before, character, next, purchase, catalog, avatars, templates);
            return PrepareCore(expected, before, character, next);
        }

        private ValueTask<IPreparedLocalAssetsWrite> PrepareCore(LocalAccountSnapshot account, LocalAssetsSnapshot before,
            LocalCharacter character, LocalAssetsSnapshot planned)
        {
            var materializedItems = LocalItemRules.All(planned)
                .Select(r => r.InstanceId == Guid.Empty ? r with { InstanceId = Guid.NewGuid() } : r)
                .ToArray();
            bool shared = before.RentalPoints != planned.RentalPoints || before.AccountCargoGold != planned.AccountCargoGold
                || before.UniqueAvatarGauge != planned.UniqueAvatarGauge || before.Cera != planned.Cera
                || before.Mileage != planned.Mileage || before.Summer2021 != planned.Summer2021
                || !LocalBackgroundRules.Same(before.Backgrounds, planned.Backgrounds)
                || before.Premium != planned.Premium || before.TreasureGauge != planned.TreasureGauge
                || before.AccountCargoCapacity != planned.AccountCargoCapacity
                || !LocalItemRules.SameCashPurchases(before, planned)
                || !LocalOculusGuideBindingRules.Same(before, planned)
                || !LocalEpicBookRules.Same(before, planned)
                || !LocalItemRules.SameSharedAssets(before, planned);
            var actual = LocalItemRules.WithItems(planned, materializedItems) with
            {
                Revision = checked(before.Revision + 1),
                AccountRevision = checked(before.AccountRevision + (shared ? 1 : 0)),
                LastMove = planned.LastMove,
                Receipts = planned.Receipts.ToImmutableDictionary(
                    p => p.Key,
                    p => p.Value.Revision == 0 ? p.Value with { Revision = checked(before.Revision + 1) } : p.Value)
            };
            var proposed = LocalAssetsRules.ProposedGameplayAccount(account, before, character, actual);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Write(proposed, actual, () => _current = actual));
        }

        private sealed class Write(LocalAccountSnapshot account, LocalAssetsSnapshot assets, Action onCommit) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount => account;
            public LocalAssetsSnapshot ProposedAssets => assets;
            public void Commit() => onCommit();
            public void Dispose() { }
        }
    }
}
