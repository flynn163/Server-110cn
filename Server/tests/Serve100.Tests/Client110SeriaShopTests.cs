using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110SeriaShopTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Seria event switch, empty shelf and invalid rows", Config);
        yield return ("Seria N108 menu, N2242 rows and C21 purchase shape", Wire);
        yield return ("Seria scene, account quota, payment and N2243 refresh", Purchase);
        yield return ("110CN B26 shop rejects a non-box or unparseable box without publishing a partial shelf", RejectInvalidShelf);
        yield return ("110CN B26 shop sells the prepared gift box with its source template and account quota", PreparedPurchase);
    }

    private const string ConfigJson = """
        {"schemaVersion":1,"enabledEvents":[{"eventId":521,"code":"seria","name":"Seria","enabled":true}],
         "seriaSpecialShop":[{"templateId":101,"gold":37},{"templateId":102,"gold":0}]}
        """;

    private static Task Config()
    {
        Check.True(Client110FestivalCatalog.Empty.SeriaProducts.IsEmpty);
        Check.True(Client110FestivalCatalog.Parse(ConfigJson.Replace("true", "false")).SeriaProducts.IsEmpty);
        var empty = Client110FestivalCatalog.Parse(ConfigJson[..ConfigJson.IndexOf(']')] + "]}");
        Check.True(empty.SeriaProducts.IsEmpty && !empty.GetActiveEventIds().Contains((ushort)521));
        Check.Throws<InvalidDataException>(() => Client110FestivalCatalog.Parse(ConfigJson.Replace("102", "101")));
        Check.Throws<InvalidDataException>(() => Client110FestivalCatalog.Parse(ConfigJson.Replace("101", "0")));
        Check.Throws<InvalidDataException>(() => Client110FestivalCatalog.Parse(ConfigJson.Replace(",\"gold\":37", "")));
        return Task.CompletedTask;
    }

    private static LocalItemTemplate Product(uint item)
        => new(item, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1, 0, 1, ushort.MaxValue, new string('A', 64));

    private static LocalCommerceCatalog GiftCatalog(uint? second = null)
    {
        const uint box = CashGiftCatalogTests.Box;
        var texts = new Dictionary<string, string>();
        var stackable = new Dictionary<long, string>();
        foreach (uint id in new[] { box, CashGiftCatalogTests.OtherBox, CashGiftCatalogTests.Permanent, CashGiftCatalogTests.Timed })
        {
            string path = $"stackable/{id}.stk";
            stackable[id] = path;
            var body = CashGiftCatalogTests.Definition(id);
            texts[path] = id == CashGiftCatalogTests.OtherBox ? body[..body.IndexOf("[booster info]", StringComparison.Ordinal)] : body;
        }
        var indices = new Dictionary<string, IReadOnlyDictionary<long, string>>
        {
            ["stackable"] = stackable, ["equipment"] = new Dictionary<long, string>()
        };
        var catalog = LocalCommerceCatalog.Parse(texts, indices, ResourceBudgetPolicy.Client110);
        // 合成资源通过 Parse 创建，故仅在测试中补入宿主构造时设置的 init 属性。
        ImmutableArray<Client110SeriaProduct> rows = [new(box, 37)];
        if (second is uint id2) rows = rows.Add(new(id2, 0));
        typeof(LocalCommerceCatalog).GetProperty(nameof(LocalCommerceCatalog.SeriaProducts))!.SetValue(catalog, rows);
        return catalog;
    }

    private static Task RejectInvalidShelf()
    {
        foreach (uint invalid in new[] { CashGiftCatalogTests.Permanent, CashGiftCatalogTests.OtherBox })
        {
            var catalog = GiftCatalog(invalid);
            Check.Throws<InvalidDataException>(catalog.PrepareSeriaShop);
            Check.True(catalog.SeriaOffers.IsEmpty);
        }
        return Task.CompletedTask;
    }

    private static async Task PreparedPurchase()
    {
        const uint id = CashGiftCatalogTests.Box;
        var catalog = GiftCatalog();
        catalog.PrepareSeriaShop();
        var offer = catalog.SeriaOffers.Single();
        var box = catalog.FindGiftBox(id) ?? throw new InvalidDataException("Seria box definition missing");
        Check.True(ReferenceEquals(box.Template, offer.Purchase!.Product));
        await using var f = await QuestCinematicTests.Fixture.Create("seria-prepared-box");
        var buyer = f.Account.Selected! with { Town = 38, Area = 1 };
        var account = f.Account with { Selected = buyer, Characters = [buyer] };
        var before = LocalAssetsRules.PlanChange(account, f.Assets, [], [], new(Gold: 37 - f.Assets.Gold));
        var proof = new LocalNpcPurchaseProof(new(7, id, 1, 2, uint.MaxValue), DateTimeOffset.UnixEpoch.AddDays(20000), 0);
        var shop = new Shop(catalog.SeriaOffers);
        var plan = LocalNpcPurchaseRules.Plan(account, before, proof, shop);
        Check.Equal(0L, plan.Assets.Gold);
        Check.True(LocalItemRules.All(plan.Assets).Any(x => x.Template == box.Template && x.Count == 1));
        Check.Throws<InvalidDataException>(() => LocalNpcPurchaseRules.Plan(account, before with
            { CashPurchases = plan.Assets.CashPurchases }, proof, shop));
    }

    private static ImmutableArray<LocalNpcOffer> Shelf()
        => Client110FestivalCatalog.Parse(ConfigJson).SeriaProducts
            .Select(row => Client110SeriaStore.Offer(row, Product(row.TemplateId))).ToImmutableArray();

    private static Task Wire()
    {
        var shelf = Shelf();
        Check.Equal(2, shelf.Length);
        var menu = Client110FestivalItemsPackets.EventVisibility108([521, 123], seriaShopYear: 2026);
        Check.Equal((byte)1, menu[16]);
        Check.True(Encoding.ASCII.GetString(menu).Contains("[menu icon image] 12"));
        var ordinary = Client110FestivalItemsPackets.EventVisibility108([123]);
        Check.True(menu.AsSpan(menu.Length - ordinary.Length + 2).SequenceEqual(ordinary.AsSpan(2)));
        var goods = Client110SeriaShelf.Goods(shelf);
        Check.Equal(48, goods.Length);
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(goods.AsSpan(2)));
        Check.Equal(101u, BinaryPrimitives.ReadUInt32LittleEndian(goods.AsSpan(8)));
        Check.Equal(37u, BinaryPrimitives.ReadUInt32LittleEndian(goods.AsSpan(20)));
        Check.Equal(102u, BinaryPrimitives.ReadUInt32LittleEndian(goods.AsSpan(28)));
        static byte[] Buy(uint count) => new PacketWriter().U32(101).U32(count).U32(uint.MaxValue).U32(2).U8(0).Bytes();
        Check.True(Client110SeriaShelf.Matches(Client110CommercePackets.ReadBuy110(Buy(1))));
        Check.Throws<ProtocolException>(() => Client110CommercePackets.ReadBuy110(Buy(2)));
        Check.Throws<ProtocolException>(() => Client110CommercePackets.ReadMaterialBuy742(Buy(1).AsSpan(0, 16)));
        return Task.CompletedTask;
    }

    private sealed class Shop(ImmutableArray<LocalNpcOffer> shelf) : ILocalCommerceCatalog
    {
        public LocalNpcOffer ResolveNpc(LocalCharacter buyer, uint npc, uint shop, uint item)
            => Client110SeriaStore.Matches(npc, shop) ? Client110SeriaStore.Resolve(shelf, buyer, item)
                : throw new InvalidDataException();
        public LocalCashOffer ResolveCash(LocalCharacter buyer, uint item) => throw new NotSupportedException();
        public uint SalePrice(uint item) => 0;
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint item, Random? random = null) => throw new NotSupportedException();
        public void RequireNpc(LocalCharacter buyer, uint npc) => throw new NotSupportedException();
    }

    private static async Task Purchase()
    {
        var now = DateTimeOffset.UnixEpoch.AddDays(20000);
        var shelf = Shelf();
        var shop = new Shop(shelf);
        await using var f = await QuestCinematicTests.Fixture.Create("seria-event-shelf");
        var buyer = f.Account.Selected! with { Town = 38, Area = 1 };
        var account = f.Account with { Selected = buyer, Characters = [buyer] };
        var before = LocalAssetsRules.PlanChange(account, f.Assets, [], [], new(Gold: 2000 - f.Assets.Gold));
        var proof = new LocalNpcPurchaseProof(new(7, 101, 1, 2, uint.MaxValue), now, 0);
        Check.Throws<InvalidDataException>(() => Client110SeriaStore.Resolve([], buyer, 101));
        Check.Throws<InvalidDataException>(() => Client110SeriaStore.Resolve(shelf, buyer with { Area = 2 }, 101));
        Check.Throws<InvalidDataException>(() => Client110SeriaStore.Resolve(shelf, buyer, 103));
        Check.Throws<InvalidDataException>(() => LocalNpcPurchaseRules.Plan(account, before with { Gold = 0 }, proof, shop));
        var plan = LocalNpcPurchaseRules.Plan(account, before, proof, shop);
        Check.Equal(before.Gold - 37, plan.Assets.Gold);
        Check.True(LocalItemRules.All(plan.Assets).Any(x => x.Template.TemplateId == 101 && x.Count == 1));
        LocalNpcPurchaseRules.Validate(account, before, plan.Character, plan.Assets, proof, shop);
        var counts = Client110SeriaShelf.Counts(shelf, plan.Character, plan.Assets, now);
        Check.Equal(18, counts.Length);
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(counts.AsSpan(6)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(counts.AsSpan(14)));
        var shared = before with { CashPurchases = plan.Assets.CashPurchases };
        Check.Throws<InvalidDataException>(() => LocalNpcPurchaseRules.Plan(account, shared, proof, shop));
    }
}
