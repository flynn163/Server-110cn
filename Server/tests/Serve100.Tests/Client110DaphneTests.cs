using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110DaphneTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Daphne weekly shop 5+2+1 deterministic weighted goods and Thursday reset", Goods);
        yield return ("Daphne native C21 N2466 N2467 and event N108", Wire);
        yield return ("Daphne account quota debit grant validation and weekly reset", Purchase);
    }

    public static IEnumerable<(string, Func<Task>)> FullCases()
    {
        yield return ("Daphne ready town publishes the shelf once and rejects a purchase across reset", Town);
        yield return ("Daphne real PVF validates all 119 products and their inventory templates", RealPvf);
        yield return ("Daphne real PVF all 19 platinum boxes can be bought by all 17 jobs, opened by PVF recipients", Platinum);
    }

    private static readonly DateTimeOffset Thursday = new(2026, 12, 17, 6, 0, 0, TimeSpan.FromHours(8));

    private static string Example()
    {
        var raw = new StringBuilder("[weekly item count]\n8\n[npc index]\n30\n[item show count list]\n0 5 2 1 1000000\n[/item show count list]\n[item show count total prob]\n1000000\n");
        for (int group = 1; group <= 3; group++)
        {
            raw.AppendLine($"[shop item list {group} total prob]").AppendLine("10").AppendLine($"[shop item list {group} table]");
            for (int j = 0; j < 10; j++)
                raw.AppendLine($"{group * 1000 + j} 1 1 0 {group * 100} 1");
            raw.AppendLine($"[/shop item list {group} table]");
        }
        return raw.AppendLine("[price discount total prob]\n3\n[price discount prob table]\n0 10 1 0 0 1 1 10 1\n[/price discount prob table]").ToString();
    }

    private static LocalItemTemplate Product(uint item)
        => new(item, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1, 0, 1, ushort.MaxValue, new string('A', 64));

    private static Task Goods()
    {
        var catalog = Client110DaphneStore.Parse(Example(), Product);
        var rolls = catalog.Offers(Thursday);
        Check.Equal(8, rolls.Select(x => x.TemplateId).Distinct().Count());
        Check.True(rolls.Select(x => (int)x.TemplateId / 1000).SequenceEqual(new[] { 1, 1, 1, 1, 1, 2, 2, 3 }));
        Check.True(rolls.All(x => x.UnitPrice / (x.TemplateId / 1000) is 90 or 100 or 110));
        var bytes = Client110DaphneShelf.Goods(rolls);
        Check.True(bytes.SequenceEqual(Client110DaphneShelf.Goods(
            Client110DaphneStore.Parse(Example(), Product).Offers(Thursday.AddDays(7).AddSeconds(-1)))));
        Check.False(bytes.SequenceEqual(Client110DaphneShelf.Goods(catalog.Offers(Thursday.AddSeconds(-1)))));
        Check.Equal(Thursday.ToUnixTimeSeconds(), Client110DaphneStore.Week(Thursday));
        Check.Throws<InvalidDataException>(() => catalog.Resolve(111111, Thursday));
        Check.Throws<InvalidDataException>(() => Client110DaphneStore.Parse(Example().Replace("0 5 2 1", "0 4 3 1"), Product));
        Check.Throws<InvalidDataException>(() => Client110DaphneStore.Parse(Example().Replace("1001 1 1", "1000 1 1"), Product));
        return Task.CompletedTask;
    }

    private static Task Wire()
    {
        static byte[] Buy(uint count, uint npc, byte kind)
            => new PacketWriter(17).U32(490713887).U32(count).U32(0).U32(npc).U8(kind).Bytes();
        var req = Client110CommercePackets.ReadBuy110(Buy(1, 30, 6));
        Check.Equal(30u, req.Npc);
        Check.Equal(0u, req.Shop);
        Check.Throws<ProtocolException>(() => Client110CommercePackets.ReadBuy110(Buy(1, 30, 0)));
        Check.Throws<ProtocolException>(() => Client110CommercePackets.ReadBuy110(Buy(1, 2, 6)));
        Check.Throws<ProtocolException>(() => Client110CommercePackets.ReadBuy110(Buy(2, 30, 6)));
        var catalog = Client110DaphneStore.Parse(Example(), Product);
        var rolls = catalog.Offers(Thursday);
        var bytes = Client110DaphneShelf.Goods(rolls);
        Check.Equal(66, bytes.Length);
        Check.Equal((ushort)8, BinaryPrimitives.ReadUInt16LittleEndian(bytes));
        for (int i = 0; i < 8; i++)
        {
            Check.Equal(rolls[i].TemplateId, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(2 + 8 * i)));
            Check.Equal(rolls[i].UnitPrice, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(6 + 8 * i)));
        }
        var activation = Client110FestivalItemsPackets.EventVisibility108([Client110DaphneStore.EventId]);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(activation));
        Check.Equal(Client110DaphneStore.EventId, BinaryPrimitives.ReadUInt16LittleEndian(activation.AsSpan(2)));
        return Task.CompletedTask;
    }

    internal static ILocalCommerceCatalog SyntheticShop() => new Shop(Client110DaphneStore.Parse(Example(), Product));

    private sealed class Shop(Client110DaphneStore catalog, DateTimeOffset? week = null) : ILocalCommerceCatalog
    {
        public bool IsDaphneQuota(uint product) => catalog.IsQuota(product);
        public LocalNpcOffer ResolveNpc(LocalCharacter buyer, uint npc, uint shop, uint item)
            => npc == 30 && shop == 0 ? catalog.Resolve(item, week ?? Thursday) : throw new InvalidDataException();
        public LocalCashOffer ResolveCash(LocalCharacter buyer, uint item) => throw new NotSupportedException();
        public uint SalePrice(uint item) => 0;
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint item, Random? random = null) => throw new NotSupportedException();
        public void RequireNpc(LocalCharacter buyer, uint npc) => throw new NotSupportedException();
    }

    private static async Task Purchase()
    {
        var catalog = Client110DaphneStore.Parse(Example(), Product);
        var shop = new Shop(catalog);
        await using var f = await QuestCinematicTests.Fixture.Create("daphne-weekly-gold");
        var rolls = catalog.Offers(Thursday);
        var item = rolls[0];
        var before = LocalAssetsRules.PlanChange(f.Account, f.Assets, [], [], new(Gold: 2000 - f.Assets.Gold));
        var proof = new LocalNpcPurchaseProof(new(7, item.TemplateId, 1, 30, 0) { DisplayedWeek = Client110DaphneStore.Week(Thursday) }, Thursday, 0);
        Check.Throws<InvalidDataException>(() => LocalNpcPurchaseRules.Plan(f.Account, before,
            proof with { Request = proof.Request with { DisplayedWeek = null } }, shop));
        Check.Throws<InvalidDataException>(() => LocalNpcPurchaseRules.Plan(f.Account, before,
            proof with { Request = proof.Request with { DisplayedWeek = Client110DaphneStore.Week(Thursday.AddTicks(-1)) } }, shop));
        Check.Throws<InvalidDataException>(() => LocalNpcPurchaseRules.Plan(f.Account, before,
            proof with { PurchasedAt = Thursday.AddDays(7) }, shop));
        var plan = LocalNpcPurchaseRules.Plan(f.Account, before, proof, shop);
        Check.Equal(before.Gold - item.UnitPrice, plan.Assets.Gold);
        Check.True(LocalItemRules.All(plan.Assets).Any(x => x.Template.TemplateId == item.TemplateId && x.Count == 1));
        LocalNpcPurchaseRules.Validate(f.Account, before, plan.Character, plan.Assets, proof, shop);
        var rows = Client110DaphneShelf.Counts(rolls, plan.Character, plan.Assets, Thursday);
        Check.Equal(64, rows.Length);
        Check.Equal(item.TemplateId, BinaryPrimitives.ReadUInt32LittleEndian(rows));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(rows.AsSpan(4)));
        var quotaOnly = before with { CashPurchases = plan.Assets.CashPurchases };
        Check.Throws<InvalidDataException>(() => LocalNpcPurchaseRules.Plan(f.Account, quotaOnly, proof, shop));
        Check.Throws<InvalidDataException>(() => LocalNpcPurchaseRules.Plan(f.Account, before, proof with { Request = proof.Request with { Count = 2 } }, shop));
        Check.Throws<InvalidDataException>(() => LocalNpcPurchaseRules.Plan(f.Account, before with { Gold = 0 }, proof, shop));
        Check.Equal(0u, LocalNpcPurchaseRules.Window(plan.Character, plan.Assets, Client110DaphneStore.Quota(item.TemplateId),
            Client110DaphneStore.Limit, Thursday.AddDays(7)).Used);
    }

    private static Task Platinum()
    {
        using var config = EffectiveConfiguration.Load(Program.Root);
        using var provider = new PvfResourceProvider(config.PvfPath, config.ClientProfilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var catalog = new LocalCommerceCatalog(provider) { DaphneEnabled = true };
        catalog.PrepareDaphne();
        var store = catalog.Daphne ?? throw new InvalidDataException("Daphne shelf is unavailable");

        // Sample real weekly rotations, preserving all three draw groups and prices.
        const uint first = 490713887, byAdvancement = 490713904, selectable = 490713905;
        byte[] jobs = [0,11,7,1,2,5,8,3,4,14,6,12,13,15,16,9,10];
        var weeks = new Dictionary<uint, DateTimeOffset>();
        for (int i = 0; i < 1024 && weeks.Count < 19; i++)
        {
            var week = Thursday.AddDays(i * 7);
            weeks.TryAdd(store.Offers(week)[7].TemplateId, week);
        }
        Check.Equal(19, weeks.Count);
        var gifts = new LocalPvfGiftBoxCatalog(provider);
        gifts.Prepare(weeks.Keys);
        var (original, before) = Client110ItemsAndGrowthTests.BuildTownSessionState(Guid.NewGuid(), [], gold: 100_000_000);
        for (uint id = first; id <= selectable; id++)
        {
            var week = weeks[id];
            var shop = new Shop(store, week);
            var offer = store.Resolve(id, week);
            var proof = new LocalNpcPurchaseProof(new(77, id, 1, 30, 0) { DisplayedWeek = Client110DaphneStore.Week(week) }, week, 0);
            var box = gifts.Get(id) ?? throw new InvalidDataException($"Platinum {id}: {gifts.UnavailableReasons.GetValueOrDefault(id)}");
            if (id == byAdvancement) Check.Equal(80, box.RandomPools.Length);
            if (id == selectable) Check.Equal(65, box.Categories.Count(c => !c.Rewards.IsDefaultOrEmpty));
            for (byte job = 0; job < 17; job++)
            {
                var buyer = original.Selected! with { Job = job };
                var account = original with { Selected = buyer, Characters = [buyer] };
                var sale = LocalNpcPurchaseRules.Plan(account, before, proof, shop);
                LocalNpcPurchaseRules.Validate(account, before, sale.Character, sale.Assets, proof, shop);
                Check.Equal(before.Gold - offer.UnitPrice, sale.Assets.Gold);
                var bag = LocalItemRules.WithItems(sale.Assets, LocalItemRules.All(sale.Assets)
                    .Select(row => row.InstanceId == Guid.Empty ? row with { InstanceId = Guid.NewGuid() } : row));
                var source = LocalItemRules.All(bag).Single(x => x.Template.TemplateId == id);
                Check.Equal(1u, source.Count);
                Check.Equal(1u, LocalNpcPurchaseRules.Window(buyer, bag, Client110DaphneStore.Quota(id),
                    Client110DaphneStore.Limit, week).Used);
                Check.Throws<InvalidDataException>(() => LocalNpcPurchaseRules.Plan(account, bag, proof, shop));
                if (id < byAdvancement && job != jobs[id - first])
                {
                    try
                    {
                        LocalGiftBoxRules.Plan(account, bag, source.Slot, [], box, week, random: _ => 0);
                        throw new InvalidOperationException($"Platinum {id} opened by unrelated job {job}");
                    }
                    catch (InvalidDataException error) { Check.Equal(LocalGiftFailure.Job, LocalGiftBoxRules.FailureOf(error)); }
                    continue;
                }

                if (id == selectable)
                {
                    // The dream box allows explicit choices. Blank PVF tabs carry no rewards.
                    var choices = box.Categories.Where(c => !c.Rewards.IsDefaultOrEmpty);
                    foreach (var category in job == 0 ? choices : choices.Take(1))
                    {
                        var choice = category.Rewards.First().TemplateId;
                        var opened = LocalGiftBoxRules.Plan(account, bag, source.Slot, [new(choice, 0)], box, week,
                            category.Index, category.SubIndex);
                        Check.Equal(choice, opened.Rewards.Single().TemplateId);
                        Check.True(LocalItemRules.All(opened.Assets).All(x => x.Template.TemplateId != id));
                    }
                    Check.Throws<InvalidDataException>(() => LocalGiftBoxRules.Plan(account, bag, source.Slot, [], box, week));
                }
                else
                {
                    var pools = box.RandomPools.Where(p => p.PermitsJob(job)).ToArray();
                    Check.True(pools.Length > 0);
                    foreach (var pool in pools)
                    {
                        var recipient = buyer with { Gameplay = buyer.Gameplay with
                            { Progression = buyer.Gameplay.Progression with { GrowType = pool.GrowType ?? 0 } } };
                        var opened = LocalGiftBoxRules.Plan(account with { Selected = recipient, Characters = [recipient] },
                            bag, source.Slot, [], box, week, random: _ => 0);
                        Check.Equal(pool.Entries.First(e => e.Weight > 0).Reward.TemplateId, opened.Rewards.Single().TemplateId);
                        Check.True(LocalItemRules.All(opened.Assets).All(x => x.Template.TemplateId != id));
                    }
                }
            }
        }
        return Task.CompletedTask;
    }

    private sealed record Seed(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : SessionCommand;
    private sealed record Seeded(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => [Account, Assets];
    }

    private sealed class SeedOnly : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command switch
            {
                Seed seed => ValueTask.FromResult(new CommandEffect("Seed", new Seeded(seed.Account, seed.Assets))),
                Client110CardLotteryCommand { Action: Client110CardLotteryCommand.ProjectAction } projection =>
                    ValueTask.FromResult(new CommandEffect("CardLottery",
                        new Client110CardLotteryOutcome(true, Client110CardLotteryState.Empty, projection.Action, projection.Param))),
                _ => throw new InvalidOperationException($"Unexpected command on stale shelf: {command.GetType().Name}")
            };
    }

    private static async Task Town()
    {
        var festival = Client110FestivalCatalog.LoadFromDirectory(Path.Combine(Program.Root, "Data", "110CN"));
        Check.True(festival.DaphneEnabled);
        Check.False(festival.GetActiveEventIds().Contains(Client110DaphneStore.EventId));
        using var config = EffectiveConfiguration.Load(Program.Root);
        using var provider = new PvfResourceProvider(config.PvfPath, config.ClientProfilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var disabled = new LocalCommerceCatalog(provider);
        disabled.PrepareDaphne();
        Check.True(disabled.Daphne is null);
        var commerce = new LocalCommerceCatalog(provider) { DaphneEnabled = festival.DaphneEnabled };
        commerce.PrepareDaphne();
        var now = Thursday.AddSeconds(-1);
        var shelf = new Client110DaphneShelf(commerce, () => now);
        var project = Client110FestivalItemsModule.CreateEntryProjector(festival, null, () => now, daphne: shelf);
        await using var session = new GameSession(64, new SeedOnly());
        var (account, assets) = Client110ItemsAndGrowthTests.BuildTownSessionState(session.Id, []);
        await session.SubmitAsync(new Seed(account, assets));
        var sent = new List<WirePacket>();
        var context = new RouteContext(session, (raw, _) =>
        {
            sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        var entry = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 120, 1, false, [], []);
        await project(entry, context, new("LocalEntryTownReady"), default);
        await project(entry, context, new("LocalEntryTownReady"), default);
        var visibility = sent.Single(p => p.Opcode == 108).Body;
        Check.True(Enumerable.Range(0, BinaryPrimitives.ReadUInt16LittleEndian(visibility))
            .Any(i => BinaryPrimitives.ReadUInt16LittleEndian(visibility.AsSpan(2 + 15 * i)) == Client110DaphneStore.EventId));
        var goods = sent.Single(p => p.Opcode == 2466).Body;
        Check.Equal(64, sent.Single(p => p.Opcode == 2467).Body.Length);
        Check.True(shelf.CurrentWeek(context) == Client110DaphneStore.Week(now));
        sent.Clear();
        now = Thursday;
        var body = new PacketWriter(17).U32(BinaryPrimitives.ReadUInt32LittleEndian(goods.AsSpan(2)))
            .U32(1).U32(0).U32(30).U8(6).Bytes();
        var buy = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 21, 2, false, body, body);
        var handlers = Client110QuestsCommerceModule.BuildCommandHandlers(new LocalGameplayRulesTests.QuestCatalog(), daphne: shelf);
        var result = await handlers[21].HandleAsync(buy, context, default);
        Check.Equal("Client110CommerceRejected", result.Outcome);
        Check.True(sent.Select(p => (int)p.Opcode).SequenceEqual(new[] { 21, 2466, 2467 }));
        Check.True(sent[1].Body.SequenceEqual(Client110DaphneShelf.Goods(commerce.Daphne!.Offers(now))));
        Check.True(shelf.CurrentWeek(context) == Client110DaphneStore.Week(now));
    }

    private static Task RealPvf()
    {
        using var config = EffectiveConfiguration.Load(Program.Root);
        using var provider = new PvfResourceProvider(config.PvfPath, config.ClientProfilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var catalog = new LocalCommerceCatalog(provider) { DaphneEnabled = true };
        catalog.PrepareDaphne();
        Check.True(catalog.Daphne is not null, string.Join(", ", catalog.ProductGaps.Select(x => x.Reason)));
        Check.Equal(119, catalog.Daphne!.Templates.Count());
        var items = new LocalPvfItemTemplates(provider);
        items.RegisterGiftTemplates(catalog.Daphne.Templates);
        for (int i = 0; i < 52; i++)
        {
            var offers = catalog.Daphne.Offers(Thursday.AddDays(i * 7));
            Check.Equal(8, offers.Select(x => x.TemplateId).Distinct().Count());
            Check.True(offers.Take(5).All(x => x.UnitPrice is >= 225000 and <= 825000));
            Check.True(offers.Skip(5).Take(2).All(x => x.UnitPrice is >= 900000 and <= 5500000));
            Check.True(offers[7].UnitPrice is >= 7200000 and <= 8800000 or >= 36000000 and <= 44000000);
        }

        // A non-priest buys the intact, account-bound box and cannot open it as that job.
        var week = DateTimeOffset.FromUnixTimeSeconds(1796853600);
        var shelf = catalog.Daphne.Offers(week);
        var shop = new Shop(catalog.Daphne, week);
        var request = Client110CommercePackets.ReadBuy110(
            new PacketWriter(17).U32(490713895).U32(1).U32(0).U32(30).U8(6).Bytes());
        Check.Equal(490713895u, request.TemplateId);
        Check.Equal(request.TemplateId, shelf[7].TemplateId);
        Check.Equal(8_800_000u, shelf[7].UnitPrice);
        var proof = new LocalNpcPurchaseProof(new(7, request.TemplateId, request.Count, request.Npc, request.Shop) { DisplayedWeek = Client110DaphneStore.Week(week) }, week, 0);
        var (original, before) = Client110ItemsAndGrowthTests.BuildTownSessionState(Guid.NewGuid(), [], gold: 10_000_000);
        var buyer = original.Selected! with { Job = 11, Level = 110 };
        var account = original with { Selected = buyer, Characters = [buyer] };
        var plan = LocalNpcPurchaseRules.Plan(account, before, proof, shop);
        LocalNpcPurchaseRules.Validate(account, before, plan.Character, plan.Assets, proof, shop);
        Check.Equal(before.Gold - 8_800_000, plan.Assets.Gold);
        var bag = LocalItemRules.WithItems(plan.Assets, LocalItemRules.All(plan.Assets)
            .Select(row => row.InstanceId == Guid.Empty ? row with { InstanceId = Guid.NewGuid() } : row));
        var source = LocalItemRules.All(bag).Single(x => x.Template.TemplateId == request.TemplateId);
        Check.Equal(1u, source.Count);
        Check.Equal((ushort)(1 << 4), source.Template.UsableJobs);
        Check.Throws<InvalidDataException>(() => LocalGiftBoxRules.CheckSource(source, plan.Character, week.ToUnixTimeSeconds()));
        var gifts = new LocalPvfGiftBoxCatalog(provider);
        gifts.Prepare([request.TemplateId]);
        var box = gifts.Get(request.TemplateId) ?? throw new Exception(gifts.UnavailableReasons.GetValueOrDefault(request.TemplateId));
        var priest = buyer with { Job = 4 };
        var opened = LocalGiftBoxRules.Plan(account with { Selected = priest, Characters = [priest] }, bag,
            source.Slot, [], box, week, random: _ => 0);
        Check.Equal(2540069u, opened.Rewards.Single().TemplateId);
        Check.True(LocalItemRules.All(opened.Assets).All(i => i.Template.TemplateId != request.TemplateId));
        var counts = Client110DaphneShelf.Counts(shelf, plan.Character, plan.Assets, week);
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(counts.AsSpan(60)));
        Check.Throws<InvalidDataException>(() => LocalNpcPurchaseRules.Plan(account, bag, proof, shop));
        Check.Throws<InvalidDataException>(() => LocalNpcPurchaseRules.Plan(account, before with { Gold = 8_799_999 }, proof, shop));
        return Task.CompletedTask;
    }
}
